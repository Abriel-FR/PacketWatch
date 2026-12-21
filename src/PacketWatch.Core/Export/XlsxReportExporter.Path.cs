using PacketWatch.Core.Export.Xlsx;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Session;

namespace PacketWatch.Core.Export;

public sealed partial class XlsxReportExporter
{
    /// <summary>Colonnes du tableau des sauts (plan V2.1 §F1, onglet 2).</summary>
    internal static readonly string[] HopColumns =
    [
        "n°", "IP", "Nom (DNS inverse)", "Fabricant", "Rôle", "Profil", "Envoyés", "Perdus", "Perte cumulée",
        "Perte dernière minute", "Latence min (ms)", "Latence moy. (ms)", "Latence max (ms)", "État", "Répondants successifs",
    ];

    private const int HopHeaderRow = 4;

    private static XlsxSheetOptions PathOptions() => new()
    {
        Columns =
        [
            new(1, 10), new(2, 30), new(3, 32), new(4, 22), new(5, 14), new(6, 10), new(7, 10), new(8, 9),
            new(9, 11), new(10, 12), new(11, 10), new(12, 10), new(13, 10), new(14, 18), new(15, 70),
        ],
        FreezeRows = HopHeaderRow,
        TabColor = XlsxColors.Medium,
    };

    private void WritePath(XlsxWriter w, ReportContext ctx, RowCounter counter)
    {
        var sheet = w.AddSheet(PathSheet, PathOptions());
        var path = ctx.Source.Path;
        sheet.BeginRow(22).String("Chemin réseau", XlsxStyle.Title);
        counter.Add();

        if (path is null)
        {
            sheet.BeginRow().String("Relevé du chemin désactivé pour ce test (option --no-path).", XlsxStyle.Muted);
            counter.Add();
            return;
        }

        sheet.BeginRow().String(PathSummary(ctx, path));
        sheet.BeginRow().String("Un relevé par seconde : un ping par saut (TTL = numéro du saut). Statistiques cumulées sur tout le test ; "
                                + "« Perte dernière minute » : fenêtre d'analyse à l'instant de l'export.", XlsxStyle.Muted);
        counter.Add(2);

        sheet.BeginRow(30);
        foreach (var h in HopColumns) sheet.String(h, XlsxStyle.Header);
        counter.Add();

        foreach (var hop in path.Hops)
        {
            var responder = hop.Current ?? LastResponder(hop);
            var st = hop.Statistics;
            var hasStats = !hop.IsSilent || st.Received > 0;
            sheet.BeginRow()
                 .Number(hop.Number)
                 .String(responder?.Address.ToString() ?? "Ne répond pas", responder is null ? XlsxStyle.Muted : XlsxStyle.Default)
                 .String(hop.IsSilent ? "Aucune réponse ICMP : routeur muet, trafic transmis" : responder?.HostName,
                         hop.IsSilent ? XlsxStyle.Muted : XlsxStyle.Default)
                 .String(responder?.Vendor)
                 .String(PathText.RoleName(hop))
                 .String(hop.Profile.DisplayName)
                 .Number(st.Sent, XlsxStyle.Integer)
                 .Number(hasStats ? st.Lost : null, XlsxStyle.Integer)
                 .Number(hop.IsSilent ? null : st.LossPercent / 100, XlsxStyle.Percent2)
                 .Number(hop.IsSilent ? null : hop.RecentLossPercent / 100, XlsxStyle.Percent2)
                 .Number(hasStats ? st.MinRttMs : null, XlsxStyle.Integer)
                 .Number(hasStats ? st.AvgRttMs : null, XlsxStyle.Decimal1)
                 .Number(hasStats ? st.MaxRttMs : null, XlsxStyle.Integer)
                 .String(HopState(hop, path), hop.IsSilent ? XlsxStyle.Muted : XlsxStyle.Default)
                 .String(Responders(hop));
            counter.Add();
        }

        if (path.Hops.Count == 0)
        {
            sheet.BeginRow().SkipCells(1).String(EmptyPathText(path.State), XlsxStyle.Muted);
            counter.Add();
        }

        // ── Analyse ──
        sheet.SkipRows(1);
        sheet.BeginRow(18).String("Analyse", XlsxStyle.Bold).String("mêmes explications que l'encart de l'appli (dernière minute)", XlsxStyle.Muted);
        counter.Add(2);
        if (path.Findings.Count == 0)
        {
            sheet.BeginRow().String(path.Hops.Count > 0 ? PathText.NoFinding : EmptyPathText(path.State));
            counter.Add();
        }
        else
        {
            foreach (var f in path.Findings)
            {
                sheet.BeginRow().String(PathText.FindingTitle(f), f.Kind == PathFindingKind.NotPropagated ? XlsxStyle.Default : XlsxStyle.BadText);
                counter.Add();
            }

            sheet.BeginRow().String(PathText.Findings(path).Detail, XlsxStyle.Muted);
            counter.Add();
        }

        sheet.BeginRow().String("Stable depuis : " + (path.StableSinceOffsetMs is { } stable ? ctx.Clock(stable) : ReportFormat.None));
        sheet.BeginRow().String("Dernière découverte complète : "
                                + (path.LastDiscoveryOffsetMs is { } d ? ctx.Clock(d) : ReportFormat.None));
        sheet.BeginRow().String($"Redécouvertes : {ReportFormat.Count(path.Rediscoveries)} "
                                + "(toutes les 30 s, à chaque changement de route, au retour du réseau et sur « Relancer »)");
        sheet.BeginRow().String($"Tours de suivi : {ReportFormat.Count(path.Rounds)}");
        counter.Add(4);

        // ── Changements de chemin ──
        sheet.SkipRows(1);
        sheet.BeginRow(18).String("Changements de chemin", XlsxStyle.Bold);
        if (ctx.IsPartial) sheet.String("sur la période exportée", XlsxStyle.Muted);
        sheet.BeginRow().String("Heure", XlsxStyle.Header).String("Saut", XlsxStyle.Header)
             .String("Ancien répondant", XlsxStyle.Header).String("Nouveau répondant", XlsxStyle.Header)
             .String("Explication", XlsxStyle.Header);
        counter.Add(3);
        var any = false;
        for (var i = ctx.MarkerStart; i < ctx.MarkerEnd; i++)
        {
            var m = ctx.Source.Markers[i];
            if (m.Kind != MarkerKind.PathChanged) continue;
            any = true;
            var change = m.PathChange;
            sheet.BeginRow().Date(ctx.Local(m.OffsetMs), XlsxStyle.Time)
                 .Number(change?.Hop)
                 .String(change?.Previous?.ToString() ?? "∅")
                 .String(change?.Current?.ToString() ?? "∅")
                 .String(MarkerLabels.PathChangeDetail(change), XlsxStyle.Muted);
            counter.Add();
        }

        if (!any)
        {
            sheet.BeginRow().SkipCells(1).String("Aucun changement de chemin.", XlsxStyle.Muted);
            counter.Add();
        }
    }

    private static string PathSummary(ReportContext ctx, PathSnapshot path)
    {
        var parts = new List<string>(4);
        if (path.Hops.Count > 0)
        {
            parts.Add(path.Hops.Count == 1 ? "1 saut" : $"{path.Hops.Count} sauts");
            parts.Add(path.DestinationReached ? "destination atteinte" : "la destination ne répond pas au ping");
        }

        if (PathText.StateName(path.State) is { } state) parts.Add(state);
        if (path.StableSinceOffsetMs is { } stable && path.Hops.Count > 0) parts.Add("stable depuis " + ctx.Clock(stable));
        return parts.Count == 0 ? "Aucun saut découvert" : string.Join(" · ", parts);
    }

    private static string EmptyPathText(PathState state) => state switch
    {
        PathState.Idle or PathState.Discovering => "Découverte du chemin en cours au moment de l'export.",
        PathState.NetworkUnavailable => "Réseau indisponible : aucun saut relevé.",
        _ => "Aucun équipement du chemin n'a répondu.",
    };

    private static HopResponder? LastResponder(PathHop hop)
    {
        HopResponder? best = null;
        foreach (var r in hop.Responders)
            if (best is null || r.LastRound > best.LastRound) best = r;
        return best;
    }

    private static string? HopState(PathHop hop, PathSnapshot path)
    {
        if (hop.IsSilent) return "Muet";
        if (hop.IsAlternating && hop.Responders.Count > 1) return $"{hop.Responders.Count} adresses";
        if (hop.Role == HopRole.Destination && !path.DestinationReached) return "Destination muette";
        return null;
    }

    /// <summary>« 198.51.100.42 (a.example) · 120 réponses → 198.51.100.77 · 3 480 réponses ».</summary>
    private static string? Responders(PathHop hop)
    {
        if (hop.Responders.Count == 0) return null;
        return string.Join(" → ", hop.Responders.Select(r =>
            $"{r.Address}{(string.IsNullOrEmpty(r.HostName) ? "" : " (" + r.HostName + ")")} · "
            + $"{ReportFormat.Count(r.Replies)} réponse{(r.Replies > 1 ? "s" : "")}"));
    }
}

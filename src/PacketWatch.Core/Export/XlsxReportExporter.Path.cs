using PacketWatch.Core.Export.Xlsx;
using PacketWatch.Core.Localization;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Session;

namespace PacketWatch.Core.Export;

public sealed partial class XlsxReportExporter
{
    /// <summary>Colonnes du tableau des sauts (plan V2.1 §F1, onglet 2).</summary>
    internal static string[] HopColumns =>
    [
        "n°", Lang.T("IP", "No."), Lang.T("Nom (DNS inverse)", "Name (reverse DNS)"), Lang.T("Fabricant", "Vendor"), Lang.T("Rôle", "Role"), Lang.T("Profil", "Profile"), Lang.T("Envoyés", "Sent"), Lang.T("Perdus", "Lost"), Lang.T("Perte cumulée", "Total loss"),
        Lang.T("Perte dernière minute", "Loss last minute"), Lang.T("Latence min (ms)", "Min latency (ms)"), Lang.T("Latence moy. (ms)", "Avg latency (ms)"), Lang.T("Latence max (ms)", "Max latency (ms)"), Lang.T("État", "Status"), Lang.T("Répondants successifs", "Successive responders"),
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
        sheet.BeginRow(22).String(Lang.T("Chemin réseau", "Network path"), XlsxStyle.Title);
        counter.Add();

        if (path is null)
        {
            sheet.BeginRow().String(Lang.T("Relevé du chemin désactivé pour ce test (option --no-path).",
                "Path readings disabled for this test (--no-path option)."), XlsxStyle.Muted);
            counter.Add();
            return;
        }

        sheet.BeginRow().String(PathSummary(ctx, path));
        sheet.BeginRow().String(Lang.T("Un relevé par seconde : un ping par saut (TTL = numéro du saut). Statistiques cumulées sur tout le test ; ",
            "One reading per second: one ping per hop (TTL = hop number). Statistics cover the whole test; ")
                                + Lang.T("« Perte dernière minute » : fenêtre d'analyse à l'instant de l'export.",
                                    "“Loss last minute”: analysis window at export time."), XlsxStyle.Muted);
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
                 .String(responder?.Address.ToString() ?? Lang.T("Ne répond pas",
                     "Does not reply"), responder is null ? XlsxStyle.Muted : XlsxStyle.Default)
                 .String(hop.IsSilent ? Lang.T("Aucune réponse ICMP : routeur muet, trafic transmis",
                     "No ICMP reply: silent router, traffic forwarded") : responder?.HostName,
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
        sheet.BeginRow(18).String(Lang.T("Analyse", "Analysis"), XlsxStyle.Bold).String(Lang.T("mêmes explications que l'encart de l'appli (dernière minute)", "same explanations as the panel in the application (last minute)"), XlsxStyle.Muted);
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

        sheet.BeginRow().String(Lang.T("Stable depuis : ",
            "Stable since: ") + (path.StableSinceOffsetMs is { } stable ? ctx.Clock(stable) : ReportFormat.None));
        sheet.BeginRow().String(Lang.T("Dernière découverte complète : ", "Last full discovery: ")
                                + (path.LastDiscoveryOffsetMs is { } d ? ctx.Clock(d) : ReportFormat.None));
        sheet.BeginRow().String(Lang.T($"Redécouvertes : {ReportFormat.Count(path.Rediscoveries)} ",
            $"New discoveries: {ReportFormat.Count(path.Rediscoveries)} ")
                                + Lang.T("(toutes les 30 s, à chaque changement de route, au retour du réseau et sur « Relancer »)",
                                    "(every 30 s, at each route change, when the network is back and when you click “Restart”)"));
        sheet.BeginRow().String(Lang.T($"Tours de suivi : {ReportFormat.Count(path.Rounds)}",
            $"Monitoring rounds: {ReportFormat.Count(path.Rounds)}"));
        counter.Add(4);

        // ── Changements de chemin ──
        sheet.SkipRows(1);
        sheet.BeginRow(18).String(Lang.T("Changements de chemin", "Path changes"), XlsxStyle.Bold);
        if (ctx.IsPartial) sheet.String(Lang.T("sur la période exportée", "over the exported period"), XlsxStyle.Muted);
        sheet.BeginRow().String(Lang.T("Heure", "Time"), XlsxStyle.Header).String(Lang.T("Saut", "Hop"), XlsxStyle.Header)
             .String(Lang.T("Ancien répondant", "Previous responder"), XlsxStyle.Header).String(Lang.T("Nouveau répondant", "New responder"), XlsxStyle.Header)
             .String(Lang.T("Explication", "Explanation"), XlsxStyle.Header);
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
            sheet.BeginRow().SkipCells(1).String(Lang.T("Aucun changement de chemin.", "No path change."), XlsxStyle.Muted);
            counter.Add();
        }
    }

    private static string PathSummary(ReportContext ctx, PathSnapshot path)
    {
        var parts = new List<string>(4);
        if (path.Hops.Count > 0)
        {
            parts.Add(path.Hops.Count == 1 ? Lang.T("1 saut", "1 hop") : Lang.T($"{path.Hops.Count} sauts", $"{path.Hops.Count} hops"));
            parts.Add(path.DestinationReached ? Lang.T("destination atteinte", "destination reached") : Lang.T("la destination ne répond pas au ping", "the destination does not reply to pings"));
        }

        if (PathText.StateName(path.State) is { } state) parts.Add(state);
        if (path.StableSinceOffsetMs is { } stable && path.Hops.Count > 0) parts.Add(Lang.T("stable depuis ",
            "stable since ") + ctx.Clock(stable));
        return parts.Count == 0 ? Lang.T("Aucun saut découvert", "No hop found") : string.Join(" · ", parts);
    }

    private static string EmptyPathText(PathState state) => state switch
    {
        PathState.Idle or PathState.Discovering => Lang.T("Découverte du chemin en cours au moment de l'export.",
            "Path discovery was in progress at export time."),
        PathState.NetworkUnavailable => Lang.T("Réseau indisponible : aucun saut relevé.", "Network unavailable: no hop found."),
        _ => Lang.T("Aucun équipement du chemin n'a répondu.", "No device on the path replied."),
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
        if (hop.IsSilent) return Lang.T("Muet", "Silent");
        if (hop.IsAlternating && hop.Responders.Count > 1) return Lang.T($"{hop.Responders.Count} adresses",
            $"{hop.Responders.Count} addresses");
        if (hop.Role == HopRole.Destination && !path.DestinationReached) return Lang.T("Destination muette", "Silent destination");
        return null;
    }

    /// <summary>« 198.51.100.42 (a.example) · 120 réponses → 198.51.100.77 · 3 480 réponses ».</summary>
    private static string? Responders(PathHop hop)
    {
        if (hop.Responders.Count == 0) return null;
        return string.Join(" → ", hop.Responders.Select(r =>
            $"{r.Address}{(string.IsNullOrEmpty(r.HostName) ? "" : " (" + r.HostName + ")")} · "
            + Lang.T($"{ReportFormat.Count(r.Replies)} réponse{(r.Replies > 1 ? "s" : "")}",
                $"{ReportFormat.Count(r.Replies)} {(r.Replies > 1 ? "replies" : "reply")}")));
    }
}

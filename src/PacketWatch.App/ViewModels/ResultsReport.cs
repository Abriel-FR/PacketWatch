using System.Reflection;
using System.Text;
using PacketWatch.App.Controls;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Export;
using PacketWatch.Core.Localization;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.App.ViewModels;

/// <summary>
/// Résumé <c>.txt</c> de l'export (§V2.3.1, ancien « Copier les résultats » §6.6) : en-tête, statistiques, grille horodatée
/// en symboles prête à coller dans un ticket, puis section « Chemin réseau ». Même découpe que la grille affichée (60 pings par ligne,
/// groupes de 10, ligne coupée à chaque marquage) et mêmes formats que la fenêtre.
/// </summary>
internal static class ResultsReport
{
    /// <summary>Symbole d'un ping encore en vol (la grille affiche une case vide, illisible une fois collée).</summary>
    private const char PendingSymbol = '.';

    /// <param name="session">Test exporté.</param>
    /// <param name="classifier">Catégories de la grille.</param>
    /// <param name="thresholds">Seuils de l'indicateur.</param>
    /// <param name="path">Chemin à l'instantané de l'export ; <c>null</c> si relevé désactivé.</param>
    public static string Build(IMonitoringSession session, ISignalClassifier classifier, StabilityThresholds thresholds,
                               PathSnapshot? path = null)
    {
        var info = session.Info ?? throw new InvalidOperationException("Aucun test démarré.");
        var state = session.State;
        var options = session.Options;
        var intervalMs = options.Probe.IntervalMs;
        var profile = info.Profile;

        // Même ordre de lecture que SignalGrid : Count avant les marquages.
        var results = session.Results;
        var count = results.Count;
        var markers = session.GetMarkers();
        var stats = session.Statistics;
        var stability = session.Stability;

        var layout = new SignalGridLayout();
        layout.Update(results, count, markers, profile, classifier);

        var sb = new StringBuilder(256 + layout.RowCount * 80);
        var nl = Environment.NewLine;
        const string rule = "==========================================================================";

        // ── En-tête ──
        sb.Append(rule).Append(nl);
        sb.Append("  PACKETWATCH — NETWORK SIGNAL MONITOR").Append(nl);
        sb.Append(rule).Append(nl);
        Field(sb, "Destination", info.Destination);
        Field(sb, Lang.T("IP cible", "Target IP"), info.TargetAddress.ToString());
        if (info.Route is { } route)
        {
            Field(sb, Lang.T("IP source", "Source IP"), route.SourceAddress.ToString());
            Field(sb, "Interface", DisplayFormat.InterfaceLabel(route)
                + (string.IsNullOrWhiteSpace(route.InterfaceDescription)
                   || string.Equals(route.InterfaceDescription, route.InterfaceName, StringComparison.OrdinalIgnoreCase)
                    ? "" : $" — {route.InterfaceDescription}"));
        }
        else
        {
            Field(sb, Lang.T("IP source", "Source IP"), Lang.T("Réseau indisponible", "Network unavailable"));
            Field(sb, "Interface", DisplayFormat.None);
        }

        Field(sb, Lang.T("Profil", "Profile"), Lang.T($"{profile.DisplayName} (bon < {profile.MediumFromMs} ms, mauvais ≥ {profile.BadFromMs} ms)", $"{profile.DisplayName} (good < {profile.MediumFromMs} ms, poor ≥ {profile.BadFromMs} ms)"));
        var probe = $"{intervalMs} ms, timeout {options.Probe.TimeoutMs} ms" + options.Family switch
        {
            AddressFamilyPreference.IPv4Only => Lang.T(", IPv4 forcé", ", IPv4 forced"),
            AddressFamilyPreference.IPv6Only => Lang.T(", IPv6 forcé", ", IPv6 forced"),
            _ => "",
        };
        Field(sb, Lang.T("Intervalle", "Interval"), probe);
        Field(sb, Lang.T("Début", "Start"), DisplayFormat.StartedAt(info));
        Field(sb, Lang.T("Durée",
            "Duration"), SignalGridText.Duration(EndOffsetMs(results, count, markers, intervalMs)) + StateSuffix(state));

        // ── Statistiques ──
        sb.Append(nl);
        sb.Append(Lang.T($"Envoyés : {DisplayFormat.Count(stats.Sent)}   Réponses : {DisplayFormat.Count(stats.Received)}   ",
            $"Sent: {DisplayFormat.Count(stats.Sent)}   Replies: {DisplayFormat.Count(stats.Received)}   "))
          .Append(Lang.T($"Perdus : {DisplayFormat.Count(stats.Lost)}   Perte : {DisplayFormat.Percent(stats.LossPercent)}",
              $"Lost: {DisplayFormat.Count(stats.Lost)}   Loss: {DisplayFormat.Percent(stats.LossPercent)}")).Append(nl);
        sb.Append(Lang.T($"Min : {DisplayFormat.Rtt(stats.MinRttMs)}   Moy : {DisplayFormat.AvgRtt(stats.AvgRttMs)}   ",
            $"Min: {DisplayFormat.Rtt(stats.MinRttMs)}   Avg: {DisplayFormat.AvgRtt(stats.AvgRttMs)}   "))
          .Append(Lang.T($"Max : {DisplayFormat.Rtt(stats.MaxRttMs)}   Gigue : {DisplayFormat.Jitter(stats.JitterMs)}   ",
              $"Max: {DisplayFormat.Rtt(stats.MaxRttMs)}   Jitter: {DisplayFormat.Jitter(stats.JitterMs)}   "))
          .Append(Lang.T($"Pire série : {DisplayFormat.WorstStreak(stats, info)}",
              $"Worst streak: {DisplayFormat.WorstStreak(stats, info)}")).Append(nl);

        var window = StabilityExplainer.Analyze(results, profile, classifier, thresholds);
        var detail = StabilityExplainer.Detail(stability, window, profile, thresholds, intervalMs);
        sb.Append(Lang.T($"Indicateur : {DisplayFormat.StabilityLabel(stability)}",
            $"Indicator: {DisplayFormat.StabilityLabel(stability)}"))
          .Append(detail.Length > 0 ? $" ({detail})" : "").Append(nl);

        // ── Grille ──
        sb.Append(nl);
        var hasPending = stats.Sent > stats.Completed;
        sb.Append(Lang.T($"Grille : 1 symbole = 1 ping, 1 ligne = {SignalGridText.Duration(SignalGridLayout.SymbolsPerRow * intervalMs)}",
            $"Grid: 1 symbol = 1 ping, 1 line = {SignalGridText.Duration(SignalGridLayout.SymbolsPerRow * intervalMs)}"))
          .Append(Lang.T($"   | bon  : moyen  - mauvais  X perdu{(hasPending ? $"  {PendingSymbol} en attente" : "")}",
              $"   | good  : fair  - poor  X lost{(hasPending ? $"  {PendingSymbol} pending" : "")}")).Append(nl);
        sb.Append(new string('-', rule.Length)).Append(nl);

        Span<ProbeResult> buffer = stackalloc ProbeResult[SignalGridLayout.SymbolsPerRow];
        for (var r = 0; r < layout.RowCount; r++)
        {
            ref readonly var row = ref layout[r];
            if (row.Kind == GridRowKind.Data)
            {
                var n = results.CopyTo(row.Start, buffer[..row.Length]);
                if (n == 0) continue;
                sb.Append(SignalGridText.Clock(SignalGridText.At(info, buffer[0].OffsetMs))).Append(' ');
                for (var i = 0; i < n; i++)
                {
                    if (i > 0 && i % SignalGridLayout.GroupSize == 0) sb.Append(' ');
                    var level = classifier.Classify(buffer[i], profile);
                    sb.Append(level == SignalLevel.Pending ? PendingSymbol : SignalSymbols.ToTextChar(level));
                }
                sb.Append(nl);
            }
            else
            {
                var marker = layout.Markers[row.MarkerIndex];
                sb.Append(SignalGridText.Clock(SignalGridText.At(info, marker.OffsetMs)))
                  .Append(" >> ").Append(SignalGridText.MarkerLabel(layout, row, info, state)).Append(nl);
            }
        }

        if (layout.RowCount == 0) sb.Append(Lang.T("(aucun ping envoyé)", "(no ping sent)")).Append(nl);

        sb.Append(new string('-', rule.Length)).Append(nl);

        if (path is not null)
        {
            AppendPath(sb, path, info);
            sb.Append(new string('-', rule.Length)).Append(nl);
        }

        sb.Append(Lang.T($"Exporté le {DateTime.Now.ToString("dd/MM/yyyy HH:mm:ss", DisplayFormat.Culture)} — PacketWatch {Version()}",
            $"Exported on {DateTime.Now.ToString(ReportFormat.DatePattern + " HH:mm:ss", DisplayFormat.Culture)} — PacketWatch {Version()}")).Append(nl);
        return sb.ToString();
    }

    /// <summary>Section « Chemin réseau » : un saut par ligne (n°, IP, nom, moyenne, perte cumulée).</summary>
    internal static void AppendPath(StringBuilder sb, PathSnapshot path, SessionInfo info)
    {
        var nl = Environment.NewLine;
        var head = new StringBuilder(Lang.T("Chemin réseau : ", "Network path: "));
        if (path.Hops.Count == 0)
        {
            head.Append(path.State == PathState.NetworkUnavailable ? Lang.T("réseau indisponible", "network unavailable") : Lang.T("aucun saut découvert", "no hop found"));
        }
        else
        {
            head.Append(path.Hops.Count == 1 ? Lang.T("1 saut", "1 hop") : Lang.T($"{path.Hops.Count} sauts", $"{path.Hops.Count} hops"));
            head.Append(path.DestinationReached ? Lang.T(", destination atteinte", ", destination reached") : Lang.T(", la destination ne répond pas au ping", ", the destination does not reply to pings"));
            if (path.StableSinceOffsetMs is { } stable)
            {
                head.Append(Lang.T(", stable depuis ",
                    ", stable since ")).Append(SignalGridText.Clock(SignalGridText.At(info, stable)));
            }
        }

        sb.Append(head).Append(nl);
        if (path.Hops.Count == 0) return;

        sb.Append(" n°  ").Append("IP".PadRight(40)).Append(' ').Append(Lang.T("Nom", "Name").PadRight(36)).Append(' ')
          .Append(Lang.T("Moy.", "Avg.").PadRight(9)).Append(' ').Append(Lang.T("Perte", "Loss")).Append(nl);
        foreach (var hop in path.Hops)
        {
            var responder = hop.Current ?? (hop.Responders.Count > 0 ? hop.Responders[^1] : null);
            string ip, name, avg, loss;
            if (hop.IsSilent)
            {
                ip = responder?.Address.ToString() ?? DisplayFormat.None;
                name = Lang.T("(ne répond pas)", "(does not reply)");
                avg = loss = DisplayFormat.None;
            }
            else
            {
                ip = responder?.Address.ToString() ?? DisplayFormat.None;
                if (hop.IsAlternating && hop.Responders.Count > 1) ip += Lang.T($" (+{hop.Responders.Count - 1} adresse(s))",
                    $" (+{hop.Responders.Count - 1} more)");
                name = responder?.HostName ?? responder?.Vendor ?? "";
                avg = DisplayFormat.AvgRtt(hop.Statistics.AvgRttMs);
                loss = PathPanelViewModel.LossPercent(hop.Statistics.LossPercent);
            }

            if (hop.Role == HopRole.Destination && name.Length == 0) name = "(destination)";
            sb.Append(hop.Number.ToString(DisplayFormat.Culture).PadLeft(3)).Append("  ")
              .Append(ip.PadRight(40)).Append(' ').Append(name.PadRight(36)).Append(' ')
              .Append(avg.PadRight(9)).Append(' ').Append(loss).Append(nl);
        }
    }

    private static void Field(StringBuilder sb, string label, string value) =>
        sb.Append(label.PadRight(12)).Append(": ").Append(value).Append(Environment.NewLine);

    /// <summary>Durée couverte : dernier envoi + un intervalle, ou dernier marquage (arrêt pendant une pause).</summary>
    private static int EndOffsetMs(IResultStore results, int count, IReadOnlyList<SessionMarker> markers, int intervalMs)
    {
        var end = count > 0 ? results[count - 1].OffsetMs + intervalMs : 0;
        if (markers.Count > 0) end = Math.Max(end, markers[^1].OffsetMs);
        return end;
    }

    private static string StateSuffix(SessionState state) => state switch
    {
        SessionState.Running => Lang.T(" (test en cours)", " (test running)"),
        SessionState.Paused => Lang.T(" (test en pause)", " (test paused)"),
        _ => "",
    };

    private static string Version()
    {
        var v = typeof(ResultsReport).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrEmpty(v)) return "";
        var plus = v.IndexOf('+');   // retire le hachage de source ajouté par le SDK
        return plus > 0 ? v[..plus] : v;
    }
}

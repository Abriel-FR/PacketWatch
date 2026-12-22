using PacketWatch.Core.Classification;
using PacketWatch.Core.Host;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Export;

/// <summary>Chiffres de la fenêtre glissante de l'indicateur (dossier §6.5).</summary>
/// <param name="Completed">Pings terminés dans la fenêtre.</param>
/// <param name="Lost">Échecs dans la fenêtre.</param>
/// <param name="Bad">Latences « mauvaises » dans la fenêtre.</param>
/// <param name="MaxStreak">Plus longue série d'échecs consécutifs dans la fenêtre.</param>
/// <param name="TrailingFailures">Échecs consécutifs sur les derniers pings terminés (bornés à la fenêtre).</param>
/// <param name="TrailingSinceOffsetMs">Envoi du premier échec de cette série en cours, ou -1.</param>
/// <param name="FirstOffsetMs">Envoi du plus ancien ping de la fenêtre.</param>
/// <param name="NowOffsetMs">Envoi du dernier ping : fin de la fenêtre (figée en pause et à l'arrêt, comme dans le Core).</param>
public readonly record struct StabilityWindow(
    int Completed, int Lost, int Bad, int MaxStreak,
    int TrailingFailures, int TrailingSinceOffsetMs,
    int FirstOffsetMs, int NowOffsetMs)
{
    public double LossPercent => Completed == 0 ? 0 : Lost * 100.0 / Completed;
    public double BadPercent => Completed == 0 ? 0 : Bad * 100.0 / Completed;
}

/// <summary>
/// Explique l'état de l'indicateur (lot 8) : courte précision affichée à côté du voyant, infobulle détaillée et règles.
/// L'état lui-même reste celui calculé par le Core ; ce calcul ne sert qu'à le justifier en chiffres.
/// Déplacé de <c>StabilityExplainer</c> (App) au lot 21 pour le rapport Excel ; l'App y délègue.
/// </summary>
public static class StabilityExplanation
{
    private const int ChunkSize = 512;

    /// <summary>Relit la fenêtre sur tous les résultats (<see cref="IResultStore.Count"/> lu ici).</summary>
    public static StabilityWindow Analyze(IResultStore results, ThresholdProfile profile, ISignalClassifier classifier,
                                          StabilityThresholds thresholds) =>
        Analyze(results, results.Count, profile, classifier, thresholds);

    /// <summary>
    /// Relit les résultats de la fenêtre (<c>now − 60 s &lt; OffsetMs ≤ now</c>, now = envoi du dernier ping retenu).
    /// Coût borné par la taille de la fenêtre (600 pings à 100 ms), quelle que soit la durée du test.
    /// </summary>
    /// <param name="results">Résultats du test.</param>
    /// <param name="count">Séquences prises en compte (instantané d'export).</param>
    /// <param name="profile">Seuils de la destination.</param>
    /// <param name="classifier">Classement des pings.</param>
    /// <param name="thresholds">Seuils de l'indicateur.</param>
    public static StabilityWindow Analyze(IResultStore results, int count, ThresholdProfile profile, ISignalClassifier classifier,
                                          StabilityThresholds thresholds)
    {
        ArgumentNullException.ThrowIfNull(results);
        count = Math.Min(count, results.Count);
        if (count <= 0) return new StabilityWindow(0, 0, 0, 0, 0, -1, 0, 0);

        var now = results[count - 1].OffsetMs;
        var limit = (long)now - (long)thresholds.Window.TotalMilliseconds;

        // Premier ping de la fenêtre : les instants d'envoi croissent avec la séquence.
        int lo = 0, hi = count - 1;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (results[mid].OffsetMs > limit) hi = mid;
            else lo = mid + 1;
        }

        int completed = 0, lost = 0, bad = 0, streak = 0, maxStreak = 0, streakSince = -1;
        var first = -1;
        Span<ProbeResult> buffer = stackalloc ProbeResult[ChunkSize];
        for (var start = lo; start < count; start += ChunkSize)
        {
            var n = results.CopyTo(start, buffer[..Math.Min(ChunkSize, count - start)]);
            for (var i = 0; i < n; i++)
            {
                ref readonly var r = ref buffer[i];
                if (first < 0) first = r.OffsetMs;

                var level = classifier.Classify(r, profile);
                if (level == SignalLevel.Pending) continue;   // en vol : ni succès ni échec

                completed++;
                if (level == SignalLevel.Lost)
                {
                    if (streak == 0) streakSince = r.OffsetMs;
                    maxStreak = Math.Max(maxStreak, ++streak);
                    lost++;
                }
                else
                {
                    streak = 0;
                    streakSince = -1;
                    if (level == SignalLevel.Bad) bad++;
                }
            }
        }

        return new StabilityWindow(completed, lost, bad, maxStreak, streak, streakSince, Math.Max(first, 0), now);
    }

    /// <summary>Précision courte affichée après le libellé de l'état (« 2 pertes sur 60 s »).</summary>
    public static string Detail(StabilityState state, in StabilityWindow w, ThresholdProfile profile,
                                StabilityThresholds thresholds, int intervalMs)
    {
        var span = SpanText(w, thresholds, intervalMs);
        switch (state)
        {
            case StabilityState.Stable:
                return Lang.T($"aucune perte sur {span}", $"no loss over {span}");

            case StabilityState.MinorInstability:
                var parts = new List<string>(2);
                if (w.Lost > 0) parts.Add(w.Lost == 1 ? Lang.T("1 perte isolée", "1 isolated loss") : Lang.T($"{w.Lost} pertes", $"{w.Lost} losses"));
                if (w.Bad > 0) parts.Add(w.Bad == 1 ? Lang.T($"1 latence ≥ {profile.BadFromMs} ms", $"1 latency ≥ {profile.BadFromMs} ms") : Lang.T($"{w.Bad} latences ≥ {profile.BadFromMs} ms", $"{w.Bad} latencies ≥ {profile.BadFromMs} ms"));
                return parts.Count == 0 ? "" : Lang.T($"{string.Join(", ", parts)} sur {span}",
                    $"{string.Join(", ", parts)} over {span}");

            case StabilityState.MajorInstability:
                var reasons = new List<string>(2);
                if (w.MaxStreak >= thresholds.MajorLossStreak) reasons.Add(Lang.T($"série de {w.MaxStreak} pertes",
                    $"streak of {w.MaxStreak} losses"));
                if (w.Lost >= 2 && w.LossPercent > thresholds.MajorLossPercent) reasons.Add(Lang.T($"{ReportFormat.Percent(w.LossPercent)} de pertes",
                    $"{ReportFormat.Percent(w.LossPercent)} loss"));
                if (w.Bad >= thresholds.MajorBadLatencyMinCount && w.BadPercent > thresholds.MajorBadLatencyPercent)
                    reasons.Add(Lang.T($"{w.Bad} latences ≥ {profile.BadFromMs} ms ({w.BadPercent.ToString("0", ReportFormat.Culture)} %)",
                        $"{w.Bad} latencies ≥ {profile.BadFromMs} ms ({w.BadPercent.ToString("0", ReportFormat.Culture)}%)"));
                return reasons.Count == 0 ? "" : Lang.T($"{string.Join(", ", reasons)} sur {span}",
                    $"{string.Join(", ", reasons)} over {span}");

            case StabilityState.Outage:
                if (w.TrailingFailures <= 0) return "";
                var since = w.TrailingSinceOffsetMs >= 0
                    ? ReportFormat.Duration(w.NowOffsetMs - w.TrailingSinceOffsetMs + intervalMs)
                    : null;
                var capped = w.TrailingFailures == w.Completed && w.NowOffsetMs - w.FirstOffsetMs + intervalMs >= thresholds.Window.TotalMilliseconds;
                return since is null ? Lang.T($"{w.TrailingFailures} échecs consécutifs",
                    $"{w.TrailingFailures} consecutive failures")
                    : capped ? Lang.T($"aucune réponse depuis plus de {span}", $"no reply for more than {span}")
                    : Lang.T($"aucune réponse depuis {since}", $"no reply for {since}");

            default:
                return "";
        }
    }

    /// <summary>
    /// Idem, suivi de la cause probable du poste (lot 27) : « 3 pertes sur 60 s · cause probable : lien réseau ».
    /// Sans cause probable (ou sans corrélation), texte identique à <see cref="Detail(StabilityState, in StabilityWindow, ThresholdProfile, StabilityThresholds, int)"/>.
    /// </summary>
    public static string Detail(StabilityState state, in StabilityWindow w, ThresholdProfile profile,
                                StabilityThresholds thresholds, int intervalMs, HostCorrelation? correlation)
    {
        var detail = Detail(state, w, profile, thresholds, intervalMs);
        if (state == StabilityState.Stable || correlation?.ProbableCause is not { } cause) return detail;
        var suffix = Lang.T("cause probable : ", "probable cause: ") + HostText.Category(cause);
        return detail.Length == 0 ? suffix : $"{detail} · {suffix}";
    }

    /// <summary>
    /// Lignes de la cause probable (lot 27) : « Cause probable : lien réseau » puis le bilan des séries ;
    /// vide sans cause probable.
    /// </summary>
    public static IReadOnlyList<string> ProbableCause(HostCorrelation? correlation, HostOptions? options = null)
    {
        if (HostText.ProbableCause(correlation) is not { } line) return [];
        return HostText.CorrelationSummary(correlation, options) is { } summary ? [line, "• " + summary] : [line];
    }

    /// <summary>Chiffres de la fenêtre (lignes du haut de l'infobulle), sans les règles.</summary>
    public static IReadOnlyList<string> Figures(in StabilityWindow w, ThresholdProfile profile, StabilityThresholds thresholds,
                                                int intervalMs, SessionState sessionState)
    {
        var lines = new List<string>();
        if (w.Completed == 0)
        {
            lines.Add(Lang.T("Aucun ping terminé pour l'instant.", "No ping completed yet."));
        }
        else
        {
            lines.Add(Lang.T($"Période analysée : {SpanText(w, thresholds, intervalMs)} ({w.Completed} pings terminés)",
                $"Period analyzed: {SpanText(w, thresholds, intervalMs)} ({w.Completed} pings completed)"));
            lines.Add(Lang.T($"• pertes : {w.Lost} ({ReportFormat.Percent(w.LossPercent)})",
                $"• losses: {w.Lost} ({ReportFormat.Percent(w.LossPercent)})"));
            lines.Add(Lang.T($"• plus longue série de pertes : {w.MaxStreak}", $"• longest loss streak: {w.MaxStreak}"));
            lines.Add(Lang.T($"• latences mauvaises (≥ {profile.BadFromMs} ms) : {w.Bad} ({w.BadPercent.ToString("0", ReportFormat.Culture)} %)",
                $"• poor latencies (≥ {profile.BadFromMs} ms): {w.Bad} ({w.BadPercent.ToString("0", ReportFormat.Culture)}%)"));
            if (w.TrailingFailures > 0)
                lines.Add(Lang.T($"• échecs consécutifs en cours : {w.TrailingFailures}",
                    $"• consecutive failures in progress: {w.TrailingFailures}"));
        }

        if (sessionState == SessionState.Paused) lines.Add(Lang.T("Indicateur figé pendant la pause.",
            "Indicator frozen while paused."));
        else if (sessionState == SessionState.Stopped) lines.Add(Lang.T("Indicateur figé à l'arrêt du test.",
            "Indicator frozen when the test stopped."));
        return lines;
    }

    /// <summary>Règles de l'indicateur (bas de l'infobulle).</summary>
    public static IReadOnlyList<string> Rules(StabilityThresholds thresholds)
    {
        var pct = thresholds.MajorLossPercent.ToString("0.##", ReportFormat.Culture);
        var badPct = thresholds.MajorBadLatencyPercent.ToString("0.##", ReportFormat.Culture);
        return
        [
            Lang.T("Stable : aucune perte ni latence mauvaise.", "Stable: no loss and no poor latency."),
            Lang.T("Légère : pertes isolées ou latences mauvaises ponctuelles.",
                "Slight: isolated losses or occasional poor latencies."),
            Lang.T($"Forte : plus de {pct} % de pertes, {thresholds.MajorLossStreak} pertes consécutives ou plus, ",
                $"Severe: more than {pct}% loss, {thresholds.MajorLossStreak} consecutive losses or more, ")
            + Lang.T($"ou plus de {badPct} % de latences mauvaises.", $"or more than {badPct}% poor latencies."),
            Lang.T($"Coupure : {thresholds.OutageStreak} échecs consécutifs ou plus.",
                $"Outage: {thresholds.OutageStreak} consecutive failures or more."),
            Lang.T($"Fenêtre glissante de {ReportFormat.Duration((int)thresholds.Window.TotalMilliseconds)}.",
                $"Sliding window of {ReportFormat.Duration((int)thresholds.Window.TotalMilliseconds)}."),
        ];
    }

    /// <summary>Infobulle du voyant : chiffres de la fenêtre et règles de l'indicateur.</summary>
    public static string Tooltip(StabilityState state, in StabilityWindow w, ThresholdProfile profile,
                                 StabilityThresholds thresholds, int intervalMs, SessionState sessionState)
    {
        var lines = new List<string>(Figures(w, profile, thresholds, intervalMs, sessionState)) { "" };
        lines.AddRange(Rules(thresholds));
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>
    /// Infobulle avec la cause probable du poste (lot 27), insérée après les chiffres ; sans cause probable, texte identique à
    /// <see cref="Tooltip(StabilityState, in StabilityWindow, ThresholdProfile, StabilityThresholds, int, SessionState)"/>.
    /// </summary>
    public static string Tooltip(StabilityState state, in StabilityWindow w, ThresholdProfile profile,
                                 StabilityThresholds thresholds, int intervalMs, SessionState sessionState,
                                 HostCorrelation? correlation, HostOptions? options = null)
    {
        var cause = ProbableCause(correlation, options);
        if (cause.Count == 0) return Tooltip(state, w, profile, thresholds, intervalMs, sessionState);
        var lines = new List<string>(Figures(w, profile, thresholds, intervalMs, sessionState)) { "" };
        lines.AddRange(cause);
        lines.Add("");
        lines.AddRange(Rules(thresholds));
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>« 60 s », ou la durée réellement couverte si le test est plus court que la fenêtre.</summary>
    private static string SpanText(in StabilityWindow w, StabilityThresholds thresholds, int intervalMs)
    {
        var windowMs = (int)thresholds.Window.TotalMilliseconds;
        var covered = Math.Clamp(w.NowOffsetMs - w.FirstOffsetMs + intervalMs, 0, windowMs);
        return ReportFormat.Duration(covered < 1000 ? 1000 : covered);
    }
}

using System.Text;
using PacketWatch.Core.Export;
using PacketWatch.Core.Localization;

namespace PacketWatch.Core.Analysis;

/// <summary>Conclusion d'une comparaison avant / après.</summary>
public enum ComparisonVerdict
{
    /// <summary>Un des tests est trop court, ou la destination n'a jamais répondu.</summary>
    NotEnoughData,
    Same,
    Better,
    Worse,

    /// <summary>Des mesures s'améliorent, d'autres se dégradent.</summary>
    Mixed,

    /// <summary>Un écart se voit, mais il repose sur trop peu d'événements.</summary>
    Unconfirmed,
}

/// <summary>Évolution d'une mesure.</summary>
public enum ComparisonTrend
{
    /// <summary>Non évaluée.</summary>
    None,
    Same,
    Better,
    Worse,

    /// <summary>Écart visible, mais trop peu d'événements pour conclure.</summary>
    Unconfirmed,
}

/// <summary>Une ligne du tableau, prête à afficher.</summary>
public sealed record ComparisonRow(string Label, string Before, string After, string Change, ComparisonTrend Trend);

/// <summary>Comparaison prête à afficher ; <c>Warnings</c> : différences entre les deux tests qui limitent la comparaison.</summary>
public sealed record ComparisonResult(ComparisonVerdict Verdict, string Headline, string Text, string? Note,
                                      IReadOnlyList<string> Warnings, IReadOnlyList<ComparisonRow> Rows)
{
    public bool HasWarnings => Warnings.Count > 0;

    public RecapTone Tone => Verdict switch
    {
        ComparisonVerdict.Better => RecapTone.Good,
        ComparisonVerdict.Worse => RecapTone.Bad,
        ComparisonVerdict.Mixed or ComparisonVerdict.Unconfirmed => RecapTone.Warning,
        _ => RecapTone.Neutral,
    };
}

/// <summary>
/// Compare deux tests de la même connexion, avant et après un changement. Textes produits par des règles fixes, à partir des
/// seules mesures. Un écart ne compte que s'il est net et repose sur assez d'événements dans les deux tests : une coupure
/// rare absente d'un test court n'est pas une amélioration.
/// </summary>
public static class TestComparison
{
    /// <summary>Durée mesurée et pings terminés nécessaires dans chaque test.</summary>
    public const int MinMeasuredMs = 60_000;

    public const int MinPings = 60;

    /// <summary>Écart de perte et de réponses lentes, en points, en dessous duquel les tests sont jugés équivalents.</summary>
    private const double MinLossPoints = 0.2, MinSlowPoints = 1;

    /// <summary>Écart de latence et de gigue : au moins 5 ms et un quart de plus.</summary>
    private const double MinLatencyMs = 5, MinRatio = 1.25;

    /// <summary>Pings, puis séries ou coupures, qui doivent séparer les deux tests.</summary>
    private const int MinPingMargin = 5, MinEvents = 3;

    /// <summary>Au-delà de cet écart en points, une seule série suffit : la destination ne répond plus, ou répond de nouveau.</summary>
    private const double ObviousPoints = 50;

    public static ComparisonResult Compare(TestMeasures before, TestMeasures after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var warnings = Warnings(before, after);

        if (new[] { before, after }.Any(IsTooShort))
        {
            var which = (IsTooShort(before), IsTooShort(after)) switch
            {
                (true, true) => Lang.T("Les deux tests sont trop courts", "Both tests are too short"),
                (true, _) => Lang.T("Le test « avant » est trop court", "The “before” test is too short"),
                _ => Lang.T("Le test « après » est trop court", "The “after” test is too short"),
            };
            return new ComparisonResult(ComparisonVerdict.NotEnoughData, Lang.T("Pas assez de données pour conclure.", "Not enough data to conclude."),
                which + Lang.T(". Il faut au moins une minute de mesures dans chacun ; 5 à 10 minutes donnent un résultat plus sûr.",
                    ". Each one needs at least one minute of measurements; 5 to 10 minutes give a more reliable result."),
                null, warnings, Rows(before, after, new Trends()));
        }

        if (before.Statistics.Received == 0 && after.Statistics.Received == 0)
        {
            return new ComparisonResult(ComparisonVerdict.NotEnoughData, Lang.T("Aucune réponse dans les deux tests.", "No reply in either test."),
                Lang.T("La destination ne répond pas au ping, avant comme après : il n'y a rien à comparer. Refaites les tests vers une autre destination, la box par exemple.",
                    "The destination does not reply to pings, before or after: there is nothing to compare. Run the tests again to another destination, the router for example."),
                null, warnings, Rows(before, after, new Trends()));
        }

        var trends = Evaluate(before, after);
        var verdict = Conclude(trends);
        var changes = string.Join(" ", Changes(before, after, trends));
        var (headline, text) = verdict switch
        {
            ComparisonVerdict.Better => (Lang.T("La connexion est meilleure après.", "The connection is better after."), changes),
            ComparisonVerdict.Worse => (Lang.T("La connexion est moins bonne après.", "The connection is worse after."), changes),
            ComparisonVerdict.Mixed => (Lang.T("Des mesures s'améliorent, d'autres se dégradent.", "Some measurements improve, others get worse."), changes),
            ComparisonVerdict.Unconfirmed => (Lang.T("Un écart, mais trop peu d'événements pour conclure.", "A difference, but too few events to conclude."), Doubt(before, after)),
            _ => (Lang.T("Pas de différence nette.", "No clear difference."),
                Lang.T("Perte, coupures et latence sont comparables dans les deux tests.", "Loss, outages and latency are comparable in both tests.")),
        };
        return new ComparisonResult(verdict, headline, text, Note(before, after, trends, verdict), warnings, Rows(before, after, trends));
    }

    private static bool IsTooShort(TestMeasures m) => m.MeasuredMs < MinMeasuredMs || m.Statistics.Completed < MinPings;

    // ── Règles ───────────────────────────────────────────────────────────

    private readonly record struct Trends(ComparisonTrend Loss, ComparisonTrend Outages, ComparisonTrend Slow, ComparisonTrend Latency, ComparisonTrend Jitter)
    {
        public ComparisonTrend[] All => [Loss, Outages, Slow, Latency, Jitter];
    }

    private static Trends Evaluate(TestMeasures b, TestMeasures a)
    {
        var loss = Share(b.Statistics.Lost, b.LossRuns, b.Statistics.Completed, a.Statistics.Lost, a.LossRuns, a.Statistics.Completed, MinLossPoints);
        var outages = Rate(b.Outages, b.MeasuredMs, a.Outages, a.MeasuredMs);

        // Une longue coupure compte pour une seule : quand la perte dit clairement l'inverse, c'est elle qui a raison.
        if ((loss, outages) is (ComparisonTrend.Better, ComparisonTrend.Worse) or (ComparisonTrend.Worse, ComparisonTrend.Better)) outages = ComparisonTrend.None;

        var slow = b.Profile.BadFromMs == a.Profile.BadFromMs
            ? Share(b.Slow, b.SlowRuns, b.Statistics.Received, a.Slow, a.SlowRuns, a.Statistics.Received, MinSlowPoints)
            : ComparisonTrend.None;
        if (slow == ComparisonTrend.Unconfirmed) slow = ComparisonTrend.Same;   // un ralentissement isolé (téléchargement) est banal

        return new Trends(loss, outages, slow,
            Latency(b, a, m => m.Statistics.AvgRttMs),
            Latency(b, a, m => m.Statistics.JitterMs));
    }

    /// <summary>Part des pings touchés (en points), à condition que l'écart ne vienne pas d'une ou deux séries.</summary>
    private static ComparisonTrend Share(long beforeCount, int beforeRuns, long beforeTotal, long afterCount, int afterRuns, long afterTotal, double minPoints)
    {
        if (beforeTotal == 0 || afterTotal == 0) return ComparisonTrend.None;
        double before = (double)beforeCount / beforeTotal, after = (double)afterCount / afterTotal;
        var points = Math.Abs(after - before) * 100;
        var better = after < before;
        var (high, highCount, highRuns, highTotal) = better ? (before, beforeCount, beforeRuns, beforeTotal) : (after, afterCount, afterRuns, afterTotal);
        var (low, lowCount, lowTotal) = better ? (after, afterCount, afterTotal) : (before, beforeCount, beforeTotal);
        if (points < minPoints || high < low * MinRatio) return ComparisonTrend.Same;

        var pings = highCount - low * highTotal >= MinPingMargin && high * lowTotal - lowCount >= MinPingMargin;
        var runs = highRuns >= MinEvents && (double)highRuns * lowTotal / highTotal >= MinEvents;
        return pings && (runs || points >= ObviousPoints) ? (better ? ComparisonTrend.Better : ComparisonTrend.Worse) : ComparisonTrend.Unconfirmed;
    }

    /// <summary>Coupures par heure : au moins trois de plus que ce que l'autre test laissait attendre, dans les deux sens.</summary>
    private static ComparisonTrend Rate(int beforeCount, long beforeMs, int afterCount, long afterMs)
    {
        double before = (double)beforeCount / beforeMs, after = (double)afterCount / afterMs;
        if (beforeCount == 0 && afterCount == 0) return ComparisonTrend.Same;
        var better = after < before;
        var (high, highCount, highMs) = better ? (before, beforeCount, beforeMs) : (after, afterCount, afterMs);
        var (low, lowCount, lowMs) = better ? (after, afterCount, afterMs) : (before, beforeCount, beforeMs);
        if (high < low * MinRatio) return ComparisonTrend.Same;
        if (highCount - low * highMs >= MinEvents && high * lowMs - lowCount >= MinEvents) return better ? ComparisonTrend.Better : ComparisonTrend.Worse;
        return high >= 2 * low ? ComparisonTrend.Unconfirmed : ComparisonTrend.Same;
    }

    private static ComparisonTrend Latency(TestMeasures b, TestMeasures a, Func<TestMeasures, double?> value)
    {
        if (b.Statistics.Received < MinPings / 2 || a.Statistics.Received < MinPings / 2) return ComparisonTrend.None;
        if (value(b) is not { } before || value(a) is not { } after) return ComparisonTrend.None;
        if (Math.Abs(after - before) < MinLatencyMs || Math.Max(after, before) < Math.Min(after, before) * MinRatio) return ComparisonTrend.Same;
        return after < before ? ComparisonTrend.Better : ComparisonTrend.Worse;
    }

    private static ComparisonVerdict Conclude(Trends trends) =>
        (trends.All.Contains(ComparisonTrend.Better), trends.All.Contains(ComparisonTrend.Worse)) switch
        {
            (true, true) => ComparisonVerdict.Mixed,
            (true, _) => ComparisonVerdict.Better,
            (_, true) => ComparisonVerdict.Worse,
            _ => trends.All.Contains(ComparisonTrend.Unconfirmed) ? ComparisonVerdict.Unconfirmed : ComparisonVerdict.Same,
        };

    // ── Textes ───────────────────────────────────────────────────────────

    private static IEnumerable<string> Changes(TestMeasures b, TestMeasures a, Trends t)
    {
        if (IsClear(t.Loss))
            yield return Lang.T($"La perte passe de {Loss(b)} à {Loss(a)}.", $"Loss goes from {Loss(b)} to {Loss(a)}.");
        if (IsClear(t.Outages))
            yield return Lang.T($"Les coupures passent de {Number(b.OutagesPerHour)} à {Number(a.OutagesPerHour)} par heure.",
                $"Outages go from {Number(b.OutagesPerHour)} to {Number(a.OutagesPerHour)} per hour.");
        if (IsClear(t.Slow))
            yield return Lang.T($"Les réponses lentes passent de {ReportFormat.Percent(b.SlowPercent)} à {ReportFormat.Percent(a.SlowPercent)}.",
                $"Slow replies go from {ReportFormat.Percent(b.SlowPercent)} to {ReportFormat.Percent(a.SlowPercent)}.");
        if (IsClear(t.Latency))
            yield return Lang.T($"La latence moyenne passe de {Ms(b.Statistics.AvgRttMs)} à {Ms(a.Statistics.AvgRttMs)}.",
                $"Average latency goes from {Ms(b.Statistics.AvgRttMs)} to {Ms(a.Statistics.AvgRttMs)}.");
        if (IsClear(t.Jitter))
            yield return Lang.T($"La gigue passe de {Ms(b.Statistics.JitterMs)} à {Ms(a.Statistics.JitterMs)}.",
                $"Jitter goes from {Ms(b.Statistics.JitterMs)} to {Ms(a.Statistics.JitterMs)}.");
    }

    private static bool IsClear(ComparisonTrend trend) => trend is ComparisonTrend.Better or ComparisonTrend.Worse;

    /// <summary>« Avant : 2 coupures en 1 h 00 min. Après : aucune en 5 min. »</summary>
    private static string Doubt(TestMeasures b, TestMeasures a) =>
        Lang.T($"Avant : {Events(b)}. Après : {Events(a)}. Refaites les deux tests plus longtemps, si possible à la même heure.",
            $"Before: {Events(b)}. After: {Events(a)}. Run both tests again for longer, if possible at the same time of day.");

    private static string Events(TestMeasures m)
    {
        var outages = m.Outages switch
        {
            0 => Lang.T("aucune coupure", "no outage"),
            1 => Lang.T("1 coupure", "1 outage"),
            _ => Lang.T($"{m.Outages} coupures", $"{m.Outages} outages"),
        };
        return Lang.T($"{outages} et {Loss(m)} de perte en {Duration(m.MeasuredMs)}", $"{outages} and {Loss(m)} loss in {Duration(m.MeasuredMs)}");
    }

    private static string? Note(TestMeasures b, TestMeasures a, Trends t, ComparisonVerdict verdict)
    {
        // Amélioration réelle, mais le test « après » montre encore un problème.
        if (verdict is ComparisonVerdict.Better or ComparisonVerdict.Same && a.Synthesis.Tone == RecapTone.Bad)
            return Lang.T($"Le problème n'a pas disparu. Synthèse du test « après » : {a.Synthesis.Headline}",
                $"The problem has not gone away. Summary of the “after” test: {a.Synthesis.Headline}");
        return verdict != ComparisonVerdict.Unconfirmed && t.All.Contains(ComparisonTrend.Unconfirmed)
            ? Lang.T("Les écarts « à confirmer » reposent sur trop peu d'événements : ils ne comptent pas dans la conclusion.",
                "Differences marked “to confirm” rely on too few events: they do not count in the conclusion.")
            : null;
    }

    private static List<string> Warnings(TestMeasures b, TestMeasures a)
    {
        var warnings = new List<string>();
        if (b.StartedAt == a.StartedAt && b.Target.Equals(a.Target))
        {
            warnings.Add(Lang.T("Les deux fichiers contiennent le même test.", "Both files contain the same test."));
            return warnings;
        }

        if (b.StartedAt > a.StartedAt)
            warnings.Add(Lang.T("Le test « avant » est plus récent que le test « après ». Inversez-les si ce n'est pas voulu.",
                "The “before” test is more recent than the “after” test. Swap them if this is not intended."));
        if (!string.Equals(b.Destination.Trim(), a.Destination.Trim(), StringComparison.OrdinalIgnoreCase) && !b.Target.Equals(a.Target))
            warnings.Add(Lang.T($"Destinations différentes ({b.Destination} et {a.Destination}) : l'écart peut venir de la destination, pas de votre changement.",
                $"Different destinations ({b.Destination} and {a.Destination}): the difference may come from the destination, not from your change."));
        if (b.Profile.BadFromMs != a.Profile.BadFromMs)
            warnings.Add(Lang.T("Un test est sur le réseau local, l'autre sur Internet : les réponses lentes ne sont pas comparées, leurs seuils diffèrent.",
                "One test is on the local network, the other on the Internet: slow replies are not compared, their thresholds differ."));
        if (Math.Max(b.MeasuredMs, a.MeasuredMs) >= 2 * Math.Min(b.MeasuredMs, a.MeasuredMs))
            warnings.Add(Lang.T($"Durées différentes ({Duration(b.MeasuredMs)} et {Duration(a.MeasuredMs)}) : la comparaison porte sur des pourcentages et des coupures par heure.",
                $"Different durations ({Duration(b.MeasuredMs)} and {Duration(a.MeasuredMs)}): the comparison uses percentages and outages per hour."));
        if (b.IntervalMs != a.IntervalMs)
            warnings.Add(Lang.T($"Intervalles différents ({b.IntervalMs} et {a.IntervalMs} ms) : le test le plus lent voit moins les coupures brèves.",
                $"Different intervals ({b.IntervalMs} and {a.IntervalMs} ms): the slower test sees fewer short outages."));
        if (b.Card is { } from && a.Card is { } to && !string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
            warnings.Add(Lang.T($"Cartes réseau différentes ({from} et {to}).", $"Different network cards ({from} and {to})."));
        return warnings;
    }

    private static ComparisonRow[] Rows(TestMeasures b, TestMeasures a, Trends t) =>
        [
            new(Lang.T("Perte", "Loss"), Loss(b), Loss(a),
                Change(b.Statistics.LossPercent, a.Statistics.LossPercent, "0.00", " pt", t.Loss), t.Loss),
            new(Lang.T("Coupures (3 pertes d'affilée ou plus)", "Outages (3 losses in a row or more)"), OutagesOf(b), OutagesOf(a),
                Change(b.OutagesPerHour, a.OutagesPerHour, "0.#", " / h", t.Outages), t.Outages),
            new(Lang.T("Plus longue coupure", "Longest outage"), LongestOf(b), LongestOf(a), "", ComparisonTrend.None),
            new(Lang.T("Réponses lentes", "Slow replies"), SlowOf(b), SlowOf(a),
                b.Profile.BadFromMs == a.Profile.BadFromMs ? Change(b.SlowPercent, a.SlowPercent, "0.00", " pt", t.Slow) : "", t.Slow),
            new(Lang.T("Latence moyenne", "Average latency"), Ms(b.Statistics.AvgRttMs), Ms(a.Statistics.AvgRttMs),
                Change(b.Statistics.AvgRttMs, a.Statistics.AvgRttMs, "0.#", " ms", t.Latency), t.Latency),
            new(Lang.T("Gigue", "Jitter"), Ms(b.Statistics.JitterMs), Ms(a.Statistics.JitterMs),
                Change(b.Statistics.JitterMs, a.Statistics.JitterMs, "0.#", " ms", t.Jitter), t.Jitter),
        ];

    private static string OutagesOf(TestMeasures m) =>
        m.Outages == 0 ? "0" : Lang.T($"{m.Outages} ({Number(m.OutagesPerHour)} par heure)", $"{m.Outages} ({Number(m.OutagesPerHour)} per hour)");

    private static string LongestOf(TestMeasures m) =>
        m.Outages == 0 ? ReportFormat.None : m.LongestOutageMs < 1000 ? "< 1 s" : Duration(m.LongestOutageMs);

    private static string SlowOf(TestMeasures m) => m.Statistics.Received == 0 ? ReportFormat.None : ReportFormat.Percent(m.SlowPercent);

    /// <summary>« −4,10 pt · mieux ». L'évolution est écrite, pas seulement en couleur.</summary>
    private static string Change(double? before, double? after, string format, string unit, ComparisonTrend trend)
    {
        if (before is not { } b || after is not { } a) return "";
        var change = (a - b).ToString($"+{format};−{format};0", ReportFormat.Culture);
        var word = trend switch
        {
            ComparisonTrend.Better => Lang.T(" · mieux", " · better"),
            ComparisonTrend.Worse => Lang.T(" · moins bien", " · worse"),
            ComparisonTrend.Unconfirmed => Lang.T(" · à confirmer", " · to confirm"),
            _ => "",
        };
        return change + unit + word;
    }

    private static string Loss(TestMeasures m) => ReportFormat.Percent(m.Statistics.LossPercent);

    private static string Number(double value) => value.ToString("0.#", ReportFormat.Culture);

    private static string Ms(double? value) => ReportFormat.AvgRtt(value);

    /// <summary>Durée mesurée d'un test : « 10 min », « 1 h 02 min ».</summary>
    public static string Duration(long ms) => ReportFormat.Duration((int)Math.Min(ms, int.MaxValue));

    // ── Texte à copier ───────────────────────────────────────────────────

    /// <summary>Comparaison en texte, à coller dans un ticket ou un message.</summary>
    public static string ToText(TestMeasures before, TestMeasures after, ComparisonResult result)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(result);
        var sb = new StringBuilder();
        sb.AppendLine(Lang.T("PacketWatch · comparaison avant / après", "PacketWatch · before / after comparison"));
        sb.AppendLine(Lang.T("Avant : ", "Before: ") + Describe(before));
        sb.AppendLine(Lang.T("Après : ", "After: ") + Describe(after));
        sb.AppendLine();
        sb.AppendLine(result.Headline);
        sb.AppendLine(result.Text);
        if (result.Note is { } note) sb.AppendLine(note);
        sb.AppendLine();
        foreach (var row in result.Rows)
        {
            sb.Append(row.Label).Append(Lang.T(" : ", ": ")).Append(row.Before).Append(" → ").Append(row.After);
            sb.AppendLine(row.Change.Length > 0 ? $" ({row.Change})" : "");
        }

        if (result.Warnings.Count > 0) sb.AppendLine();
        foreach (var warning in result.Warnings) sb.Append("! ").AppendLine(warning);
        return sb.ToString();
    }

    private static string Describe(TestMeasures m) => $"{m.Destination}, {Details(m)}. {m.Synthesis.Headline}";

    /// <summary>« 22/12/2026 14:02:00 · 10 min · 3000 pings ».</summary>
    public static string Details(TestMeasures m)
    {
        ArgumentNullException.ThrowIfNull(m);
        return $"{m.StartedAt.ToLocalTime().ToString(ReportFormat.DatePattern + " HH:mm:ss", ReportFormat.Culture)} · {Duration(m.MeasuredMs)} · {ReportFormat.Count(m.Statistics.Completed)} pings";
    }
}

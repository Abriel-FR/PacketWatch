using System.Text;
using PacketWatch.Core.Export;
using PacketWatch.Core.Localization;

namespace PacketWatch.Core.Analysis;

/// <summary>Conclusion d'une comparaison.</summary>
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
public sealed record ComparisonRow(string Label, string Reference, string Compared, string Change, ComparisonTrend Trend);

/// <summary>Comparaison prête à afficher ; <c>Warnings</c> : différences entre les deux tests qui limitent la comparaison.</summary>
public sealed record ComparisonResult(ComparisonVerdict Verdict, string Headline, string Text, string? Note,
                                      IReadOnlyList<string> Warnings, IReadOnlyList<ComparisonRow> Rows)
{
    /// <summary>« Où ça change » : box, opérateur, Internet et destination ; vide si seule la destination a été mesurée.</summary>
    public IReadOnlyList<ComparisonPoint> Points { get; init; } = [];

    public bool HasPoints => Points.Count > 0;

    /// <summary>Chemins côte à côte ; <c>null</c> s'il manque le relevé d'un des tests.</summary>
    public ComparisonRoute? Route { get; init; }

    public TestCurve ReferenceCurve { get; init; } = TestCurve.Empty;
    public TestCurve ComparedCurve { get; init; } = TestCurve.Empty;

    /// <summary>Période comparée ; <c>null</c> : les deux tests entiers.</summary>
    public TimeWindow? Window { get; init; }

    /// <summary>« Période : de 3:20 à 5:40, depuis le début de chaque test » ; <c>null</c> pour les tests entiers.</summary>
    public string? Period => Window is not { } w ? null
        : Lang.T($"Période : de {ElapsedTime.Format(w.StartMs)} à {ElapsedTime.Format(w.EndMs)}, depuis le début de chaque test",
            $"Period: from {ElapsedTime.Format(w.StartMs)} to {ElapsedTime.Format(w.EndMs)}, from the start of each test");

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
/// Compare un test à un test de référence, sur la même connexion. Textes produits par des règles fixes, à partir des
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

    public static ComparisonResult Compare(TestMeasures reference, TestMeasures compared)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(compared);
        var result = Conclusion(reference, compared);
        var (points, place) = PointComparison.Compare(reference, compared, result.Verdict);
        if (place is not null) result = result with { Headline = place.Headline ?? result.Headline, Text = $"{result.Text} {place.Text}" };
        return result with
        {
            Points = points,
            Route = RouteComparison.Compare(reference, compared),
            Window = reference.Window,
            ReferenceCurve = reference.Curve,
            ComparedCurve = compared.Curve,
        };
    }

    /// <summary>Conclusion sur la destination seule.</summary>
    private static ComparisonResult Conclusion(TestMeasures reference, TestMeasures compared)
    {
        var warnings = Warnings(reference, compared);

        if (new[] { reference, compared }.Any(IsTooShort))
        {
            if (reference.Window is { } window)
            {
                return new ComparisonResult(ComparisonVerdict.NotEnoughData, Lang.T("Pas assez de données pour conclure.", "Not enough data to conclude."),
                    (window.LengthMs < MinMeasuredMs ? Lang.T("La période choisie est courte", "The chosen period is short")
                        : IsTooShort(reference) && IsTooShort(compared) ? Lang.T("Les deux tests ont trop peu de mesures sur cette période", "Both tests have too few measurements in this period")
                        : IsTooShort(reference) ? Lang.T("Le test de référence a trop peu de mesures sur cette période", "The reference test has too few measurements in this period")
                        : Lang.T("Le test comparé a trop peu de mesures sur cette période", "The compared test has too few measurements in this period"))
                    + Lang.T(". Les chiffres sont justes, mais il faut au moins une minute de mesures dans chaque test pour en tirer une conclusion.",
                        ". The figures are correct, but each test needs at least one minute of measurements to draw a conclusion."),
                    null, warnings, Rows(reference, compared, new Trends()));
            }

            var which = (IsTooShort(reference), IsTooShort(compared)) switch
            {
                (true, true) => Lang.T("Les deux tests sont trop courts", "Both tests are too short"),
                (true, _) => Lang.T("Le test de référence est trop court", "The reference test is too short"),
                _ => Lang.T("Le test comparé est trop court", "The compared test is too short"),
            };
            return new ComparisonResult(ComparisonVerdict.NotEnoughData, Lang.T("Pas assez de données pour conclure.", "Not enough data to conclude."),
                which + Lang.T(". Il faut au moins une minute de mesures dans chacun ; 5 à 10 minutes donnent un résultat plus sûr.",
                    ". Each one needs at least one minute of measurements; 5 to 10 minutes give a more reliable result."),
                null, warnings, Rows(reference, compared, new Trends()));
        }

        if (reference.Statistics.Received == 0 && compared.Statistics.Received == 0)
        {
            if (reference.Window is not null)
            {
                return new ComparisonResult(ComparisonVerdict.NotEnoughData, Lang.T("Aucune réponse sur cette période.", "No reply in this period."),
                    Lang.T("La destination n'a répondu dans aucun des deux tests : choisissez une autre période.",
                        "The destination did not reply in either test: choose another period."),
                    null, warnings, Rows(reference, compared, new Trends()));
            }

            return new ComparisonResult(ComparisonVerdict.NotEnoughData, Lang.T("Aucune réponse dans les deux tests.", "No reply in either test."),
                Lang.T("La destination ne répond pas au ping : il n'y a rien à comparer. Refaites les tests vers une autre destination, la box par exemple.",
                    "The destination does not reply to pings: there is nothing to compare. Run the tests again to another destination, the router for example."),
                null, warnings, Rows(reference, compared, new Trends()));
        }

        var trends = Evaluate(reference.AsPoint(), compared.AsPoint());
        var verdict = Conclude(trends);
        var changes = string.Join(" ", Changes(reference, compared, trends));
        var (headline, text) = verdict switch
        {
            ComparisonVerdict.Better => (Lang.T("Le test comparé est meilleur.", "The compared test is better."), changes),
            ComparisonVerdict.Worse => (Lang.T("Le test comparé est moins bon.", "The compared test is worse."), changes),
            ComparisonVerdict.Mixed => (Lang.T("Des mesures s'améliorent, d'autres se dégradent.", "Some measurements improve, others get worse."), changes),
            ComparisonVerdict.Unconfirmed => (Lang.T("Un écart, mais trop peu d'événements pour conclure.", "A difference, but too few events to conclude."), Doubt(reference, compared)),
            _ => (Lang.T("Pas de différence nette.", "No clear difference."),
                Lang.T("Perte, coupures et latence sont comparables dans les deux tests.", "Loss, outages and latency are comparable in both tests.")),
        };
        return new ComparisonResult(verdict, headline, text, Note(reference, compared, trends, verdict), warnings, Rows(reference, compared, trends));
    }

    internal static bool IsTooShort(PointMeasures m) => m.MeasuredMs < MinMeasuredMs || m.Statistics.Completed < MinPings;

    private static bool IsTooShort(TestMeasures m) => m.MeasuredMs < MinMeasuredMs || m.Statistics.Completed < MinPings;

    // ── Règles ───────────────────────────────────────────────────────────

    internal readonly record struct Trends(ComparisonTrend Loss, ComparisonTrend Outages, ComparisonTrend Slow, ComparisonTrend Latency, ComparisonTrend Jitter)
    {
        public ComparisonTrend[] All => [Loss, Outages, Slow, Latency, Jitter];
    }

    internal static Trends Evaluate(PointMeasures b, PointMeasures a)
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
    private static ComparisonTrend Share(long referenceCount, int referenceRuns, long referenceTotal, long comparedCount, int comparedRuns, long comparedTotal, double minPoints)
    {
        if (referenceTotal == 0 || comparedTotal == 0) return ComparisonTrend.None;
        double reference = (double)referenceCount / referenceTotal, compared = (double)comparedCount / comparedTotal;
        var points = Math.Abs(compared - reference) * 100;
        var better = compared < reference;
        var (high, highCount, highRuns, highTotal) = better ? (reference, referenceCount, referenceRuns, referenceTotal) : (compared, comparedCount, comparedRuns, comparedTotal);
        var (low, lowCount, lowTotal) = better ? (compared, comparedCount, comparedTotal) : (reference, referenceCount, referenceTotal);
        if (points < minPoints || high < low * MinRatio) return ComparisonTrend.Same;

        var pings = highCount - low * highTotal >= MinPingMargin && high * lowTotal - lowCount >= MinPingMargin;
        var runs = highRuns >= MinEvents && (double)highRuns * lowTotal / highTotal >= MinEvents;
        return pings && (runs || points >= ObviousPoints) ? (better ? ComparisonTrend.Better : ComparisonTrend.Worse) : ComparisonTrend.Unconfirmed;
    }

    /// <summary>Coupures par heure : au moins trois de plus que ce que l'autre test laissait attendre, dans les deux sens.</summary>
    private static ComparisonTrend Rate(int referenceCount, long referenceMs, int comparedCount, long comparedMs)
    {
        double reference = (double)referenceCount / referenceMs, compared = (double)comparedCount / comparedMs;
        if (referenceCount == 0 && comparedCount == 0) return ComparisonTrend.Same;
        var better = compared < reference;
        var (high, highCount, highMs) = better ? (reference, referenceCount, referenceMs) : (compared, comparedCount, comparedMs);
        var (low, lowCount, lowMs) = better ? (compared, comparedCount, comparedMs) : (reference, referenceCount, referenceMs);
        if (high < low * MinRatio) return ComparisonTrend.Same;
        if (highCount - low * highMs >= MinEvents && high * lowMs - lowCount >= MinEvents) return better ? ComparisonTrend.Better : ComparisonTrend.Worse;
        return high >= 2 * low ? ComparisonTrend.Unconfirmed : ComparisonTrend.Same;
    }

    private static ComparisonTrend Latency(PointMeasures b, PointMeasures a, Func<PointMeasures, double?> value)
    {
        if (b.Statistics.Received < MinPings / 2 || a.Statistics.Received < MinPings / 2) return ComparisonTrend.None;
        if (value(b) is not { } reference || value(a) is not { } compared) return ComparisonTrend.None;
        return LatencyTrend(reference, compared);
    }

    internal static ComparisonTrend LatencyTrend(double reference, double compared)
    {
        if (Math.Abs(compared - reference) < MinLatencyMs || Math.Max(compared, reference) < Math.Min(compared, reference) * MinRatio) return ComparisonTrend.Same;
        return compared < reference ? ComparisonTrend.Better : ComparisonTrend.Worse;
    }

    internal static ComparisonVerdict Conclude(Trends trends) =>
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

    internal static bool IsClear(ComparisonTrend trend) => trend is ComparisonTrend.Better or ComparisonTrend.Worse;

    /// <summary>« Référence : 2 coupures en 1 h 00 min. Comparé : aucune en 5 min. »</summary>
    private static string Doubt(TestMeasures b, TestMeasures a) =>
        Lang.T($"Référence : {Events(b)}. Comparé : {Events(a)}. Refaites les deux tests plus longtemps, si possible à la même heure.",
            $"Reference: {Events(b)}. Compared: {Events(a)}. Run both tests again for longer, if possible at the same time of day.");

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
        // Amélioration réelle, mais le test comparé montre encore un problème.
        if (verdict is ComparisonVerdict.Better or ComparisonVerdict.Same && a.Synthesis.Tone == RecapTone.Bad)
            return Lang.T($"Le problème n'a pas disparu. Synthèse du test comparé : {a.Synthesis.Headline}",
                $"The problem has not gone away. Summary of the compared test: {a.Synthesis.Headline}");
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
            warnings.Add(Lang.T("Le test de référence est plus récent que le test comparé. Inversez-les si ce n'est pas voulu.",
                "The reference test is more recent than the compared test. Swap them if this is not intended."));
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
                Change(LossOf(b), LossOf(a), "0.00", " pt", t.Loss), t.Loss),
            new(Lang.T("Coupures", "Outages"), OutagesOf(b), OutagesOf(a),
                Change(b.MeasuredMs == 0 ? null : b.OutagesPerHour, a.MeasuredMs == 0 ? null : a.OutagesPerHour, "0.#", " / h", t.Outages), t.Outages),
            new(Lang.T("Plus longue coupure", "Longest outage"), LongestOf(b), LongestOf(a), "", ComparisonTrend.None),
            new(Lang.T("Réponses lentes", "Slow replies"), SlowOf(b), SlowOf(a),
                b.Profile.BadFromMs == a.Profile.BadFromMs ? Change(b.Statistics.Received == 0 ? null : b.SlowPercent, a.Statistics.Received == 0 ? null : a.SlowPercent, "0.00", " pt", t.Slow) : "", t.Slow),
            new(Lang.T("Latence moyenne", "Average latency"), Ms(b.Statistics.AvgRttMs), Ms(a.Statistics.AvgRttMs),
                Change(b.Statistics.AvgRttMs, a.Statistics.AvgRttMs, "0.#", " ms", t.Latency), t.Latency),
            new(Lang.T("Gigue", "Jitter"), Ms(b.Statistics.JitterMs), Ms(a.Statistics.JitterMs),
                Change(b.Statistics.JitterMs, a.Statistics.JitterMs, "0.#", " ms", t.Jitter), t.Jitter),
        ];

    private static string OutagesOf(TestMeasures m) =>
        m.Outages == 0 ? (m.MeasuredMs == 0 ? ReportFormat.None : "0")
        : m.MeasuredMs == 0 ? ReportFormat.Count(m.Outages)
        : Lang.T($"{m.Outages} ({Number(m.OutagesPerHour)} par heure)", $"{m.Outages} ({Number(m.OutagesPerHour)} per hour)");

    private static string LongestOf(TestMeasures m) =>
        m.Outages == 0 ? ReportFormat.None : m.LongestOutageMs < 1000 ? "< 1 s" : Duration(m.LongestOutageMs);

    private static string SlowOf(TestMeasures m) => m.Statistics.Received == 0 ? ReportFormat.None : ReportFormat.Percent(m.SlowPercent);

    /// <summary>« −4,10 pt · mieux ». L'évolution est écrite, pas seulement en couleur.</summary>
    private static string Change(double? reference, double? compared, string format, string unit, ComparisonTrend trend)
    {
        if (reference is not { } b || compared is not { } a) return "";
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

    private static string Loss(TestMeasures m) => LossOf(m) is { } loss ? ReportFormat.Percent(loss) : ReportFormat.None;

    private static double? LossOf(TestMeasures m) => m.Statistics.Completed == 0 ? null : m.Statistics.LossPercent;

    internal static string Number(double value) => value.ToString("0.#", ReportFormat.Culture);

    internal static string Ms(double? value) => ReportFormat.AvgRtt(value);

    /// <summary>Durée mesurée d'un test : « 10 min », « 1 h 02 min ».</summary>
    public static string Duration(long ms) => ReportFormat.Duration((int)Math.Min(ms, int.MaxValue));

    // ── Texte à copier ───────────────────────────────────────────────────

    /// <summary>Comparaison en texte, à coller dans un ticket ou un message.</summary>
    public static string ToText(TestMeasures reference, TestMeasures compared, ComparisonResult result)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(compared);
        ArgumentNullException.ThrowIfNull(result);
        var sb = new StringBuilder();
        sb.AppendLine(Lang.T("PacketWatch · comparaison de deux tests", "PacketWatch · comparison of two tests"));
        sb.AppendLine(Lang.T("Référence : ", "Reference: ") + Describe(reference));
        sb.AppendLine(Lang.T("Comparé : ", "Compared: ") + Describe(compared));
        if (result.Period is { } period) sb.AppendLine(period);
        sb.AppendLine();
        sb.AppendLine(result.Headline);
        sb.AppendLine(result.Text);
        if (result.Note is { } note) sb.AppendLine(note);
        sb.AppendLine();
        foreach (var row in result.Rows)
        {
            sb.Append(row.Label).Append(Lang.T(" : ", ": ")).Append(row.Reference).Append(" → ").Append(row.Compared);
            sb.AppendLine(row.Change.Length > 0 ? $" ({row.Change})" : "");
        }

        if (result.HasPoints) sb.AppendLine().AppendLine(Lang.T("Où ça change", "Where it changes"));
        foreach (var point in result.Points)
        {
            sb.Append("- ").Append(point.Name).Append(" (").Append(point.Address).Append(')').Append(Lang.T(" : perte ", ": loss "))
                .Append(point.ReferenceLoss).Append(" → ").Append(point.ComparedLoss).Append(Lang.T(", latence ", ", latency "))
                .Append(point.ReferenceLatency).Append(" → ").Append(point.ComparedLatency).Append(" · ").AppendLine(point.Status);
        }

        if (result.Route is { } route)
        {
            sb.AppendLine().AppendLine(Lang.T("Chemins", "Paths")).AppendLine(route.Hint);
            foreach (var row in route.Rows)
            {
                sb.Append("- ").Append(Describe(row.Reference)).Append(" | ").Append(Describe(row.Compared));
                sb.AppendLine(row.Change.Length > 0 ? $" · {row.Change}" : "");
            }
        }

        if (result.Warnings.Count > 0) sb.AppendLine();
        foreach (var warning in result.Warnings) sb.Append("! ").AppendLine(warning);
        return sb.ToString();
    }

    private static string Describe(ComparisonHop? hop) =>
        hop is null ? ReportFormat.None : string.Join(' ', new[] { $"{hop.Number}.", hop.Name, hop.Address }.Where(t => t.Length > 0));

    private static string Describe(TestMeasures m) => $"{m.Destination}, {Details(m)}. {m.Synthesis.Headline}";

    /// <summary>« 22/12/2026 14:02:00 · 10 min · 3000 pings ».</summary>
    public static string Details(TestMeasures m)
    {
        ArgumentNullException.ThrowIfNull(m);
        return $"{m.StartedAt.AddMilliseconds(m.Window?.StartMs ?? 0).ToLocalTime().ToString(ReportFormat.DatePattern + " HH:mm:ss", ReportFormat.Culture)} · {Duration(m.MeasuredMs)} · {ReportFormat.Count(m.Statistics.Completed)} pings";
    }
}

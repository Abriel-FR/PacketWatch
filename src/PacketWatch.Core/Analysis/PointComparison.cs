using PacketWatch.Core.Classification;
using PacketWatch.Core.Export;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Session;

namespace PacketWatch.Core.Analysis;

/// <summary>Un point de « Où ça change », prêt à afficher.</summary>
/// <param name="Name">Box, opérateur, Internet ou destination.</param>
/// <param name="Address">Adresse, ou les deux si elle diffère d'un test à l'autre.</param>
/// <param name="ReferenceLoss">Perte dans le test de référence.</param>
/// <param name="ComparedLoss">Perte dans le test comparé.</param>
/// <param name="ReferenceLatency">Latence moyenne dans le test de référence.</param>
/// <param name="ComparedLatency">Latence moyenne dans le test comparé.</param>
/// <param name="Status">« Le changement est ici », « même écart », « sans changement net »…</param>
/// <param name="Trend">Évolution de ce point.</param>
/// <param name="IsSource">Premier point qui montre l'écart de la destination.</param>
/// <param name="IsLast">Dernier point de la ligne.</param>
public sealed record ComparisonPoint(string Name, string Address, string ReferenceLoss, string ComparedLoss, string ReferenceLatency, string ComparedLatency,
                                     string Status, ComparisonTrend Trend, bool IsSource, bool IsLast);

/// <summary>Lieu du changement. <c>Headline</c> est <c>null</c> quand un point manque pour l'affirmer.</summary>
internal sealed record ChangePlace(string? Headline, string Text);

/// <summary>
/// Situe le changement : le premier point, en partant du poste, qui montre le même écart que la destination. Un point plus proche
/// qui n'a pas pu être comparé empêche de conclure, et le texte le dit.
/// </summary>
internal static class PointComparison
{
    private const TestPointRole Destination = (TestPointRole)int.MaxValue;

    /// <summary>Part de l'écart de la destination qu'un point doit montrer pour l'expliquer.</summary>
    private const double MinShare = 0.5;

    /// <summary>Une mesure : son évolution, sa valeur et son écriture.</summary>
    private sealed record Metric(string Name, Func<TestComparison.Trends, ComparisonTrend> Trend, Func<PointMeasures, double?> Value, Func<double, string> Format);

    private sealed record Pair(TestPointRole Role, PointMeasures? Reference, PointMeasures? Compared)
    {
        public TestComparison.Trends? Trends { get; } =
            Reference is { HasReplied: true } r && Compared is { HasReplied: true } c && !TestComparison.IsTooShort(r) && !TestComparison.IsTooShort(c)
                ? TestComparison.Evaluate(r, c)
                : null;

        public string Name => Role == Destination ? PointText.Destination : PointText.Name(Role);
    }

    public static (IReadOnlyList<ComparisonPoint> Points, ChangePlace? Place) Compare(TestMeasures reference, TestMeasures compared, ComparisonVerdict verdict)
    {
        var pairs = new[] { TestPointRole.Gateway, TestPointRole.Operator, TestPointRole.Internet }
            .Select(role => new Pair(role, reference.Points.FirstOrDefault(p => p.Role == role), compared.Points.FirstOrDefault(p => p.Role == role)))
            .Where(p => p.Reference is not null || p.Compared is not null)
            .ToList();
        if (pairs.Count == 0) return ([], null);

        var destination = new Pair(Destination, reference.AsPoint(), compared.AsPoint());
        var metric = verdict is ComparisonVerdict.Better or ComparisonVerdict.Worse && destination.Trends is { } trends
            ? Metrics().FirstOrDefault(m => TestComparison.IsClear(m.Trend(trends)))
            : null;
        var source = metric is null || pairs.All(p => p.Trends is null) ? null : pairs.Find(p => Shows(p, destination, metric)) ?? destination;

        // Vers deux destinations différentes, un écart propre à la destination n'apprend rien.
        if (source == destination && !reference.Target.Equals(compared.Target)) source = null;

        pairs.Add(destination);
        var isSure = source is not null && IsSure(source, pairs, reference.Profile.Kind == ThresholdProfileKind.Internet);
        var points = pairs.Select(p => ToPoint(p, p == source, isSure, source is not null && p != source && Shows(p, destination, metric!), p == destination)).ToArray();
        return (points, source is null ? null : Place(source, pairs, metric!, verdict, isSure));
    }

    /// <summary>De la plus parlante à la moins parlante.</summary>
    private static Metric[] Metrics() =>
    [
        new(Lang.T("perte", "loss"), t => t.Loss, p => p.Statistics.LossPercent, ReportFormat.Percent),
        new(Lang.T("coupures par heure", "outages per hour"), t => t.Outages, p => p.OutagesPerHour, TestComparison.Number),
        new(Lang.T("réponses lentes", "slow replies"), t => t.Slow, p => p.SlowPercent, ReportFormat.Percent),
        new(Lang.T("latence", "latency"), t => t.Latency, p => p.Statistics.AvgRttMs, v => TestComparison.Ms(v)),
        new(Lang.T("gigue", "jitter"), t => t.Jitter, p => p.Statistics.JitterMs, v => TestComparison.Ms(v)),
    ];

    /// <summary>Même évolution que la destination, d'une ampleur suffisante pour l'expliquer.</summary>
    private static bool Shows(Pair point, Pair destination, Metric metric) =>
        point.Trends is { } trends && metric.Trend(trends) == metric.Trend(destination.Trends!.Value)
        && Math.Abs(Change(point, metric)) >= MinShare * Math.Abs(Change(destination, metric));

    private static double Change(Pair pair, Metric metric) =>
        (metric.Value(pair.Compared!) ?? 0) - (metric.Value(pair.Reference!) ?? 0);

    /// <summary>Internet, plus loin que la box et l'opérateur, les met tous deux hors de cause quand il ne change pas.</summary>
    private static bool IsSure(Pair source, List<Pair> pairs, bool isPublic)
    {
        bool Compared(TestPointRole role) => pairs.Exists(p => p.Role == role && p.Trends is not null);
        return source.Role switch
        {
            TestPointRole.Gateway => true,
            TestPointRole.Operator => Compared(TestPointRole.Gateway),
            TestPointRole.Internet => Compared(TestPointRole.Gateway) && Compared(TestPointRole.Operator),
            _ => Compared(isPublic ? TestPointRole.Internet : TestPointRole.Gateway),
        };
    }

    private static ChangePlace Place(Pair source, List<Pair> pairs, Metric metric, ComparisonVerdict verdict, bool isSure)
    {
        var change = Lang.T($"{metric.Name} : {Value(source.Reference!)}, puis {Value(source.Compared!)}", $"{metric.Name}: {Value(source.Reference!)}, then {Value(source.Compared!)}");
        if (!isSure)
        {
            return new ChangePlace(null, Lang.T(
                $"Premier point qui montre cet écart : {source.Name} ({change}). Un point plus proche n'a pas pu être comparé, le lieu exact reste incertain.",
                $"First point that shows this difference: {source.Name} ({change}). A closer point could not be compared, so the exact place remains uncertain."));
        }

        var (where, text) = source.Role switch
        {
            TestPointRole.Gateway => (Lang.T("chez vous", "on your side"),
                Lang.T($"La box montre déjà cet écart ({change}) : cela se joue entre ce poste et la box.",
                    $"The router already shows this difference ({change}): it happens between this computer and the router.")),
            TestPointRole.Operator => (Lang.T("chez l'opérateur", "at your provider"),
                Lang.T($"La box ne montre pas cet écart, l'opérateur si ({change}) : cela se joue entre la box et l'opérateur.",
                    $"The router does not show this difference, the provider does ({change}): it happens between the router and the provider.")),
            TestPointRole.Internet => (Lang.T("après l'opérateur", "beyond your provider"),
                Lang.T($"La box et l'opérateur ne montrent pas cet écart, Internet si ({change}).",
                    $"The router and the provider do not show this difference, the Internet does ({change}).")),
            _ => (Lang.T("du côté de la destination", "on the destination's side"),
                Lang.T("Les autres points comparés ne montrent pas cet écart : cela se joue près de la destination ou sur la route qui y mène.",
                    "The other compared points do not show this difference: it happens near the destination or on the route to it.")),
        };
        return new ChangePlace(verdict == ComparisonVerdict.Better
            ? Lang.T($"Le test comparé est meilleur, et le changement est {where}.", $"The compared test is better, and the change is {where}.")
            : Lang.T($"Le test comparé est moins bon, et le changement est {where}.", $"The compared test is worse, and the change is {where}."), text);

        string Value(PointMeasures m) => metric.Value(m) is { } v ? metric.Format(v) : ReportFormat.None;
    }

    private static ComparisonPoint ToPoint(Pair p, bool isSource, bool isSure, bool follows, bool isLast)
    {
        var (status, trend) = p.Trends is { } trends ? Evolution(TestComparison.Conclude(trends)) : (Missing(p), ComparisonTrend.None);
        if (isSource) status = isSure ? Lang.T("Le changement est ici", "The change is here") : Lang.T("premier point qui change", "first point that changes");
        else if (follows) status = Lang.T("même écart", "same difference");
        var (from, to) = (p.Reference?.Address, p.Compared?.Address);
        return new ComparisonPoint(p.Name, from is null || to is null || from.Equals(to) ? (from ?? to)!.ToString() : $"{from} / {to}",
            Loss(p.Reference), Loss(p.Compared), Latency(p.Reference), Latency(p.Compared), status, trend, isSource, isLast);
    }

    private static (string, ComparisonTrend) Evolution(ComparisonVerdict verdict) => verdict switch
    {
        ComparisonVerdict.Better => (Lang.T("mieux", "better"), ComparisonTrend.Better),
        ComparisonVerdict.Worse => (Lang.T("moins bien", "worse"), ComparisonTrend.Worse),
        ComparisonVerdict.Mixed => (Lang.T("mieux et moins bien", "better and worse"), ComparisonTrend.Unconfirmed),
        ComparisonVerdict.Unconfirmed => (Lang.T("à confirmer", "to confirm"), ComparisonTrend.Unconfirmed),
        _ => (Lang.T("sans changement net", "no clear change"), ComparisonTrend.Same),
    };

    private static string Missing(Pair p) =>
        p.Reference is null || p.Compared is null ? Lang.T("absent d'un des tests", "missing from one test")
        : !p.Reference.HasReplied || !p.Compared.HasReplied ? Lang.T("ne répond pas au ping", "does not reply to pings")
        : Lang.T("trop peu de mesures", "too few measurements");

    private static string Loss(PointMeasures? m) =>
        m is null || m.Statistics.Completed == 0 || (m.Role is not null && !m.HasReplied) ? ReportFormat.None : ReportFormat.Percent(m.Statistics.LossPercent);

    private static string Latency(PointMeasures? m) => TestComparison.Ms(m?.Statistics.AvgRttMs);
}

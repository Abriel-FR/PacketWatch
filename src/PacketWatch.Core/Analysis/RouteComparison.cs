using System.Net;
using PacketWatch.Core.Export;
using PacketWatch.Core.Localization;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Session;

namespace PacketWatch.Core.Analysis;

/// <summary>Un équipement d'une des deux routes, prêt à afficher.</summary>
public sealed record ComparisonHop(int Number, string Name, string Address, string Detail);

/// <summary>Une ligne des chemins côte à côte ; un côté <c>null</c> : équipement absent de ce test.</summary>
public sealed record ComparisonHopPair(ComparisonHop? Reference, ComparisonHop? Compared, string Change, ComparisonTrend Trend);

/// <summary>Les deux routes, alignées équipement par équipement.</summary>
public sealed record ComparisonRoute(string Hint, string ReferenceTitle, string ComparedTitle, IReadOnlyList<ComparisonHopPair> Rows);

/// <summary>
/// Aligne deux routes : les équipements communs se font face (plus longue suite commune), les autres sont remplacés, disparus ou
/// apparus. Un équipement muet n'est jamais compté comme une différence face à un autre.
/// </summary>
internal static class RouteComparison
{
    /// <summary>Réponses nécessaires de chaque côté pour comparer deux latences.</summary>
    private const int MinReplies = 10;

    public static ComparisonRoute? Compare(TestMeasures reference, TestMeasures compared)
    {
        if (reference.Path is not { } from || compared.Path is not { } to) return null;
        var isComplete = from.DestinationReached && to.DestinationReached;
        var (left, right) = (from.Hops, to.Hops);
        var common = CommonSuffixes(left, right);
        var rows = new List<ComparisonHopPair>();
        var differences = 0;
        int i = 0, j = 0;
        while (i < left.Count || j < right.Count)
        {
            // Équipements propres à chaque route, jusqu'au prochain équipement commun.
            int a = i, b = j;
            while ((a < left.Count || b < right.Count) && !IsPair(a, b))
            {
                if (b >= right.Count || (a < left.Count && common[a + 1, b] >= common[a, b + 1])) a++;
                else b++;
            }

            var isEnd = a >= left.Count && b >= right.Count;
            while (i < a || j < b)
            {
                var (hop, other) = (i < a ? left[i++] : null, j < b ? right[j++] : null);
                var isUnknown = (isEnd && !isComplete) || (hop is not null && other is not null && (hop.IsSilent || other.IsSilent));
                var change = isUnknown ? "" : hop is null ? Lang.T("apparu", "added") : other is null ? Lang.T("disparu", "gone") : Lang.T("remplacé", "replaced");
                if (!isUnknown) differences++;
                rows.Add(new ComparisonHopPair(ToHop(hop, reference), ToHop(other, compared), change, isUnknown ? ComparisonTrend.None : ComparisonTrend.Unconfirmed));
            }

            if (isEnd) break;
            var (x, y) = (left[i++], right[j++]);
            var isReplaced = !x.IsSilent && !y.IsSilent && !SharesAddress(x, y);
            if (isReplaced) differences++;
            var trend = isReplaced ? ComparisonTrend.Unconfirmed : x.IsSilent || y.IsSilent ? ComparisonTrend.None : Latency(x, y);
            rows.Add(new ComparisonHopPair(ToHop(x, reference), ToHop(y, compared), trend switch
            {
                ComparisonTrend.Unconfirmed => Lang.T("remplacé", "replaced"),
                ComparisonTrend.Better => Lang.T("plus rapide", "faster"),
                ComparisonTrend.Worse => Lang.T("plus lent", "slower"),
                ComparisonTrend.Same => Lang.T("identique", "same"),
                _ => "",
            }, trend));
        }

        return new ComparisonRoute(Hint(differences, isComplete), Title(Lang.T("Référence", "Reference"), left.Count), Title(Lang.T("Comparé", "Compared"), right.Count), rows);

        bool IsPair(int a, int b) =>
            a < left.Count && b < right.Count && Weight(left[a], right[b]) is > 0 and var w && common[a, b] == common[a + 1, b + 1] + w;
    }

    private static string Hint(int differences, bool isComplete)
    {
        var text = differences switch
        {
            0 => Lang.T("Même route dans les deux tests.", "Same route in both tests."),
            1 => Lang.T("1 équipement différent.", "1 different device."),
            _ => Lang.T($"{differences} équipements différents.", $"{differences} different devices."),
        };
        if (differences > 0)
            text += Lang.T(" L'opérateur change parfois de route sans que vous ayez rien modifié.", " The provider sometimes changes the route without any change on your side.");
        return isComplete ? text
            : text + Lang.T(" Un relevé s'arrête avant la destination : la fin de la route n'est pas comparée.", " One path stops before the destination: the end of the route is not compared.");
    }

    private static string Title(string name, int count) =>
        count == 1 ? Lang.T($"{name} · 1 équipement", $"{name} · 1 device") : Lang.T($"{name} · {count} équipements", $"{name} · {count} devices");

    /// <summary>Poids de la meilleure suite commune à partir de chaque couple d'équipements.</summary>
    private static int[,] CommonSuffixes(IReadOnlyList<PathHop> left, IReadOnlyList<PathHop> right)
    {
        var best = new int[left.Count + 2, right.Count + 2];
        for (var i = left.Count - 1; i >= 0; i--)
        {
            for (var j = right.Count - 1; j >= 0; j--)
            {
                var weight = Weight(left[i], right[j]);
                best[i, j] = Math.Max(Math.Max(best[i + 1, j], best[i, j + 1]), weight == 0 ? 0 : weight + best[i + 1, j + 1]);
            }
        }

        return best;
    }

    /// <summary>Box face à box, destination face à destination, même adresse face à face ; deux muets seulement à défaut.</summary>
    private static int Weight(PathHop a, PathHop b)
    {
        if (a.Role != b.Role && (a.Role == HopRole.Destination || b.Role == HopRole.Destination)) return 0;
        if (a.Role == b.Role && a.Role is HopRole.Gateway or HopRole.Destination) return 100;
        if (a.IsSilent || b.IsSilent) return a.IsSilent && b.IsSilent ? 1 : 0;
        return SharesAddress(a, b) ? 100 : 0;
    }

    private static bool SharesAddress(PathHop a, PathHop b) => Addresses(a).Intersect(Addresses(b)).Any();

    private static IEnumerable<IPAddress> Addresses(PathHop hop) =>
        hop is { Current: { } current, IsAlternating: false } ? [current.Address] : hop.Responders.Select(r => r.Address);

    private static ComparisonTrend Latency(PathHop a, PathHop b) =>
        a.Statistics is { Received: >= MinReplies, AvgRttMs: { } from } && b.Statistics is { Received: >= MinReplies, AvgRttMs: { } to }
            ? TestComparison.LatencyTrend(from, to)
            : ComparisonTrend.None;

    private static ComparisonHop? ToHop(PathHop? hop, TestMeasures test)
    {
        if (hop is null) return null;
        if (hop.IsSilent) return new ComparisonHop(hop.Number, Lang.T("Muet", "Silent"), "", Lang.T("ne répond pas", "does not reply"));
        var address = (hop.Current ?? hop.Responders.FirstOrDefault())?.Address;
        var name = hop.Role switch
        {
            HopRole.Gateway => PointText.Name(TestPointRole.Gateway),
            HopRole.Destination => PointText.Destination,
            _ when address is not null && test.Points.Any(p => p.Role == TestPointRole.Operator && p.Address.Equals(address)) => PointText.Name(TestPointRole.Operator),
            HopRole.PrivateNetwork => Lang.T("Réseau privé", "Private network"),
            _ => Lang.T("Relais", "Relay"),
        };
        return new ComparisonHop(hop.Number, name, address?.ToString() ?? "", hop.Statistics.Completed == 0
            ? Lang.T("aucune mesure", "no measurement")
            : Lang.T($"{ReportFormat.AvgRtt(hop.Statistics.AvgRttMs)} · perte {ReportFormat.ShortPercent(hop.Statistics.LossPercent)}",
                $"{ReportFormat.AvgRtt(hop.Statistics.AvgRttMs)} · loss {ReportFormat.ShortPercent(hop.Statistics.LossPercent)}"));
    }
}

using PacketWatch.Core.Probing;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Analysis;

/// <summary>Un point de la courbe : les pings d'une courte tranche de temps.</summary>
/// <param name="OffsetMs">Début de la tranche, en ms depuis le démarrage du test.</param>
/// <param name="AvgMs">Latence moyenne des réponses ; <c>null</c> si tout est perdu.</param>
/// <param name="Lost">Pings perdus.</param>
public readonly record struct CurvePoint(int OffsetMs, double? AvgMs, int Lost);

/// <summary>Latence et pertes d'un test, réduites à <see cref="MaxPoints"/> points au plus, quelle que soit sa durée.</summary>
/// <param name="StepMs">Durée d'une tranche.</param>
/// <param name="DurationMs">Fin du dernier ping mesuré.</param>
/// <param name="Points">Tranches mesurées, dans l'ordre ; une pause n'en a pas.</param>
/// <param name="Outages">Coupures, y compris quand le poste n'avait plus de réseau et n'envoyait plus de pings.</param>
public sealed record TestCurve(int StepMs, int DurationMs, IReadOnlyList<CurvePoint> Points, IReadOnlyList<(long Start, long End)> Outages)
{
    public const int MaxPoints = 600;

    /// <summary>Au moins trois pings par tranche : un envoi légèrement décalé ne laisse pas de tranche vide.</summary>
    private const int MinPingsPerStep = 3;

    private const int MaxGapMs = 5000;

    public static TestCurve Empty { get; } = new(1, 0, [], []);

    public static TestCurve From(IResultStore results, int intervalMs, IReadOnlyList<(long Start, long End)> outages)
    {
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(outages);
        var count = results.Count;
        if (count == 0) return Empty;
        var all = new ProbeResult[count];
        var n = results.CopyTo(0, all);
        if (n == 0) return Empty;

        var span = (long)all[n - 1].OffsetMs - all[0].OffsetMs + intervalMs;
        var step = (int)Math.Max((span + MaxPoints - 1) / MaxPoints, (long)MinPingsPerStep * intervalMs);
        var points = new List<CurvePoint>();
        for (var i = 0; i < n;)
        {
            var slot = all[i].OffsetMs / step;
            long sum = 0;
            int received = 0, lost = 0;
            for (; i < n && all[i].OffsetMs / step == slot; i++)
            {
                if (all[i].IsFailure) lost++;
                if (!all[i].IsSuccess) continue;
                received++;
                sum += all[i].RttMs;
            }

            if (received + lost > 0) points.Add(new CurvePoint(slot * step, received == 0 ? null : (double)sum / received, lost));
        }

        if (points.Count == 0) return Empty;
        var end = Math.Min(points[^1].OffsetMs + step, all[n - 1].OffsetMs + intervalMs);   // la dernière tranche est rarement pleine
        return new TestCurve(step, end, points, [.. outages]);
    }

    /// <summary>Vrai si la ligne relie ces deux tranches qui se suivent : ni perte totale, ni pause entre elles.</summary>
    public bool Connects(int index) =>
        index > 0 && Points[index - 1].AvgMs is not null && Points[index].AvgMs is not null
        && Points[index].OffsetMs - Points[index - 1].OffsetMs <= Math.Max(MaxGapMs, 2 * StepMs);

    /// <summary>Tranche qui contient cet instant ; <c>null</c> pendant une pause ou après la fin.</summary>
    public CurvePoint? At(double offsetMs)
    {
        foreach (var point in Points)
        {
            if (offsetMs >= point.OffsetMs && offsetMs < point.OffsetMs + StepMs) return point;
        }

        return null;
    }

    public bool IsOutage(double offsetMs) => Outages.Any(o => offsetMs >= o.Start && offsetMs <= o.End);
}

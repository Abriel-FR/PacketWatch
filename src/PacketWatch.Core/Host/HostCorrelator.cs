using PacketWatch.Core.Probing;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Host;

/// <summary>
/// Rapprochement pertes ↔ événements du poste (plan V3 §A3, lot 27), logique pure.
/// <list type="bullet">
/// <item>Série : au moins <see cref="HostOptions.MinLossSeries"/> échecs consécutifs (ou une coupure, <c>OutageStreak</c> échecs) ;
/// les pings en vol ne coupent pas une série.</item>
/// <item>Série « liée » : un événement l'a précédée d'au plus <see cref="HostOptions.CorrelationWindow"/> — ou est détecté au plus
/// <see cref="HostOptions.DetectionTolerance"/> après sa première perte (une carte désactivée fait échouer le ping avant d'être
/// relevée : +1,14 s mesuré au lot 28). Cause = le dernier événement « lien » de cette fenêtre s'il y en a un (un lien coupé
/// explique la perte d'adresse, jamais l'inverse), sinon le dernier événement.</item>
/// <item>Cause probable : au moins <see cref="HostOptions.MinSeriesForCause"/> séries et
/// <see cref="HostOptions.LinkedSeriesPercent"/> % liées ; catégorie la plus fréquente parmi les causes (égalité : la plus récente).</item>
/// <item>Impact d'un événement : échecs envoyés dans la même fenêtre (même tolérance de relevé avant l'événement).</item>
/// </list>
/// </summary>
public sealed class HostCorrelator : IHostCorrelator
{
    private const int ChunkSize = 512;

    private readonly int _outageStreak;

    /// <param name="thresholds">Seuils de l'indicateur (coupure) ; <see cref="StabilityThresholds.Default"/> si <c>null</c>.</param>
    public HostCorrelator(StabilityThresholds? thresholds = null)
    {
        _outageStreak = (thresholds ?? StabilityThresholds.Default).OutageStreak;
    }

    public static HostCorrelator Instance { get; } = new();

    public HostCorrelation Correlate(IResultStore results, int count, IReadOnlyList<HostEvent> events, DateTimeOffset startedAt, HostOptions options)
    {
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(options);

        count = Math.Clamp(count, 0, results.Count);
        var minLength = Math.Max(1, Math.Min(options.MinLossSeries, _outageStreak));
        var windowMs = (long)options.CorrelationWindow.TotalMilliseconds;
        var toleranceMs = (long)options.DetectionTolerance.TotalMilliseconds;

        var timeline = events
            .Select(e => (Event: e, OffsetMs: (long)(e.Timestamp - startedAt).TotalMilliseconds))
            .OrderBy(t => t.OffsetMs)
            .ToArray();

        // Échecs (séquence, envoi) et séries, en une passe.
        var failures = new List<long>();
        var runs = new List<(int Start, int Length, int OffsetMs)>();
        int runStart = -1, runLength = 0, runOffset = 0;
        Span<ProbeResult> buffer = new ProbeResult[ChunkSize];
        for (var start = 0; start < count; start += ChunkSize)
        {
            var n = results.CopyTo(start, buffer[..Math.Min(ChunkSize, count - start)]);
            for (var i = 0; i < n; i++)
            {
                var r = buffer[i];
                if (r.Status == ProbeStatus.Pending)
                {
                    continue;
                }

                if (r.IsFailure)
                {
                    failures.Add(r.OffsetMs);
                    if (runLength++ == 0)
                    {
                        runStart = r.Sequence;
                        runOffset = r.OffsetMs;
                    }
                }
                else
                {
                    Close();
                }
            }
        }

        Close();

        var series = new List<LossSeries>(runs.Count);
        foreach (var (s, length, offset) in runs)
        {
            series.Add(new LossSeries(s, length, offset, CauseOf(timeline, offset, windowMs, toleranceMs)));
        }

        var impacts = new List<HostEventImpact>(timeline.Length);
        foreach (var (e, at) in timeline)
        {
            if (at < 0)
            {
                continue; // avant le démarrage du test
            }

            var from = at - toleranceMs;
            var to = at + windowMs;
            var losses = CountBetween(failures, from, to);
            impacts.Add(new HostEventImpact(e, losses));
        }

        HostEventCategory? probable = null;
        var linked = series.Where(s => s.IsLinked).ToArray();
        if (series.Count >= options.MinSeriesForCause && linked.Length > 0
            && linked.Length * 100.0 / series.Count >= options.LinkedSeriesPercent)
        {
            probable = linked
                .Select((s, index) => (s.Cause!.Category, index))
                .GroupBy(t => t.Category)
                .OrderByDescending(g => g.Count())
                .ThenByDescending(g => g.Max(t => t.index))
                .First().Key;
        }

        return new HostCorrelation(series, impacts, probable);

        void Close()
        {
            if (runLength >= minLength)
            {
                runs.Add((runStart, runLength, runOffset));
            }

            runLength = 0;
        }
    }

    /// <summary>
    /// Cause d'une série commençant à <paramref name="offsetMs"/> : événements de [début − fenêtre ; début + tolérance] (chronologie
    /// triée) ; le dernier de catégorie « lien » s'il y en a un, sinon le dernier.
    /// </summary>
    public static HostEvent? CauseOf(IReadOnlyList<(HostEvent Event, long OffsetMs)> timeline, long offsetMs, long windowMs, long toleranceMs)
    {
        HostEvent? last = null, lastLink = null;
        foreach (var (e, at) in timeline)
        {
            if (at > offsetMs + toleranceMs) break;
            if (at < offsetMs - windowMs) continue;
            last = e;
            if (e.Category == HostEventCategory.Link) lastLink = e;
        }

        return lastLink ?? last;
    }

    /// <summary>Échecs dont l'envoi tombe dans [from, to] (liste triée).</summary>
    private static int CountBetween(List<long> sorted, long from, long to)
    {
        var lo = LowerBound(sorted, from);
        var hi = LowerBound(sorted, to + 1);
        return Math.Max(0, hi - lo);
    }

    private static int LowerBound(List<long> sorted, long value)
    {
        int lo = 0, hi = sorted.Count;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (sorted[mid] < value) lo = mid + 1;
            else hi = mid;
        }

        return lo;
    }
}

using PacketWatch.Core.Host;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Statistics;

namespace PacketWatch.App.ViewModels;

/// <summary>
/// Lot 28 : corrélation pertes ↔ événements du poste tenue à jour sans relire tout le test. Mêmes règles que
/// <see cref="HostCorrelator"/> (Core, lot 27 : séries, fenêtre de 5 s, tolérance d'un relevé, cause probable) ; seuls les
/// résultats arrivés depuis l'appel précédent sont lus (lecture arrêtée au premier ping en vol, reprise au suivant).
/// Échecs et séries sont gardés en mémoire ; le rapprochement avec les événements est refait à chaque appel
/// (quelques dizaines d'événements au plus).
/// </summary>
internal sealed class HostCorrelationTracker
{
    private const int ChunkSize = 512;

    private readonly int _outageStreak;
    private readonly List<long> _failures = [];
    private readonly List<(int Start, int Length, int OffsetMs)> _runs = [];
    private IResultStore? _store;
    private int _next;          // prochaine séquence à lire
    private int _minLength = -1;
    private int _runStart, _runLength, _runOffset;

    public HostCorrelationTracker(StabilityThresholds? thresholds = null)
    {
        _outageStreak = (thresholds ?? StabilityThresholds.Default).OutageStreak;
    }

    /// <summary>Résultats lus jusqu'ici (test : lecture bornée).</summary>
    internal int Scanned => _next;

    /// <summary>Nouveau test (ou aucun) : tout est oublié.</summary>
    public void Reset(IResultStore? store)
    {
        _store = store;
        _next = 0;
        _minLength = -1;
        _failures.Clear();
        _runs.Clear();
        _runLength = 0;
    }

    /// <summary>Lit les nouveaux résultats (jusqu'à <paramref name="count"/>) puis rapproche séries et événements.</summary>
    public HostCorrelation Update(int count, IReadOnlyList<HostEvent> events, DateTimeOffset startedAt, HostOptions options)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(options);
        if (_minLength < 0) _minLength = Math.Max(1, Math.Min(options.MinLossSeries, _outageStreak));

        Scan(count);
        return Build(events, startedAt, options);
    }

    private void Scan(int count)
    {
        if (_store is not { } store) return;
        count = Math.Clamp(count, 0, store.Count);
        Span<ProbeResult> buffer = new ProbeResult[ChunkSize];
        while (_next < count)
        {
            var n = store.CopyTo(_next, buffer[..Math.Min(ChunkSize, count - _next)]);
            if (n <= 0) return;
            for (var i = 0; i < n; i++)
            {
                var r = buffer[i];
                if (r.Status == ProbeStatus.Pending) return;   // en vol : relu au prochain appel
                _next++;
                if (r.IsFailure)
                {
                    _failures.Add(r.OffsetMs);
                    if (_runLength++ == 0)
                    {
                        _runStart = r.Sequence;
                        _runOffset = r.OffsetMs;
                    }
                }
                else
                {
                    if (_runLength >= _minLength) _runs.Add((_runStart, _runLength, _runOffset));
                    _runLength = 0;
                }
            }
        }
    }

    private HostCorrelation Build(IReadOnlyList<HostEvent> events, DateTimeOffset startedAt, HostOptions options)
    {
        var windowMs = (long)options.CorrelationWindow.TotalMilliseconds;
        var toleranceMs = (long)options.DetectionTolerance.TotalMilliseconds;
        var timeline = events
            .Select(e => (Event: e, OffsetMs: (long)(e.Timestamp - startedAt).TotalMilliseconds))
            .OrderBy(t => t.OffsetMs)
            .ToArray();

        var runs = new List<(int Start, int Length, int OffsetMs)>(_runs.Count + 1);
        runs.AddRange(_runs);
        if (_runLength >= _minLength) runs.Add((_runStart, _runLength, _runOffset));   // série en cours

        var series = new List<LossSeries>(runs.Count);
        foreach (var (start, length, offset) in runs)
        {
            series.Add(new LossSeries(start, length, offset, HostCorrelator.CauseOf(timeline, offset, windowMs, toleranceMs)));
        }

        var impacts = new List<HostEventImpact>(timeline.Length);
        foreach (var (e, at) in timeline)
        {
            if (at < 0) continue;   // avant le démarrage du test
            impacts.Add(new HostEventImpact(e, CountBetween(at - toleranceMs, at + windowMs)));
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
    }

    private int CountBetween(long from, long to) => Math.Max(0, LowerBound(to + 1) - LowerBound(from));

    private int LowerBound(long value)
    {
        int lo = 0, hi = _failures.Count;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (_failures[mid] < value) lo = mid + 1;
            else hi = mid;
        }

        return lo;
    }
}

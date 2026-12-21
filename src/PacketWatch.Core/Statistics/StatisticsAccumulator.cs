using PacketWatch.Core.Probing;

namespace PacketWatch.Core.Statistics;

/// <summary>
/// Statistiques cumulées, calculées de façon incrémentale (dossier §5.6). Thread-safe.
/// </summary>
/// <remarks>
/// Compteurs et latences sont mis à jour dès l'arrivée du résultat. La pire série est calculée
/// dans l'ordre des séquences : un échec n'y est intégré qu'une fois les séquences précédentes terminées.
/// Lot 25 : gigue (plan V3 §A3) = moyenne des écarts absolus entre RTT successifs reçus, dans l'ordre des séquences
/// (les pertes intercalées sont sautées : l'écart est pris avec la réponse précédente) ; <c>null</c> avant deux réponses.
/// </remarks>
public sealed class StatisticsAccumulator : IStatisticsAccumulator
{
    private readonly object _gate = new();
    private readonly SequenceReorderBuffer<ProbeResult> _order = new();
    private readonly Action<ProbeResult> _fold;

    private long _sent;
    private long _received;
    private long _lost;
    private long _rttSum;
    private int _minRtt = int.MaxValue;
    private int _maxRtt;

    private int _currentStreak;
    private int _currentStreakStart;
    private int _worstStreak;
    private int _worstStreakStart;

    private int _previousRtt = -1;
    private long _jitterSum;
    private long _jitterCount;

    public StatisticsAccumulator() => _fold = Fold;

    public void OnSent(in ProbeResult pending)
    {
        lock (_gate)
        {
            _sent++;
        }
    }

    public void OnCompleted(in ProbeResult result)
    {
        if (result.Status == ProbeStatus.Pending)
        {
            return;
        }

        lock (_gate)
        {
            if (!_order.Add(result.Sequence, result, _fold))
            {
                return;
            }

            if (result.IsSuccess)
            {
                _received++;
                _rttSum += result.RttMs;
                _minRtt = Math.Min(_minRtt, result.RttMs);
                _maxRtt = Math.Max(_maxRtt, result.RttMs);
            }
            else
            {
                _lost++;
            }
        }
    }

    public StatisticsSnapshot Snapshot()
    {
        lock (_gate)
        {
            var hasRtt = _received > 0;
            return new StatisticsSnapshot(
                _sent,
                _received,
                _lost,
                hasRtt ? _minRtt : null,
                hasRtt ? (double)_rttSum / _received : null,
                hasRtt ? _maxRtt : null,
                _worstStreak,
                _worstStreak > 0 ? _worstStreakStart : null,
                _jitterCount > 0 ? (double)_jitterSum / _jitterCount : null);
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _order.Reset();
            _sent = _received = _lost = _rttSum = 0;
            _minRtt = int.MaxValue;
            _maxRtt = 0;
            _currentStreak = _currentStreakStart = _worstStreak = _worstStreakStart = 0;
            _previousRtt = -1;
            _jitterSum = _jitterCount = 0;
        }
    }

    /// <summary>Intègre un résultat dans l'ordre des séquences (appelé sous verrou).</summary>
    private void Fold(ProbeResult result)
    {
        if (result.IsSuccess)
        {
            if (_previousRtt >= 0)
            {
                _jitterSum += Math.Abs(result.RttMs - _previousRtt);
                _jitterCount++;
            }

            _previousRtt = result.RttMs;
        }

        if (!result.IsFailure)
        {
            _currentStreak = 0;
            return;
        }

        if (_currentStreak == 0)
        {
            _currentStreakStart = result.OffsetMs;
        }

        _currentStreak++;
        if (_currentStreak > _worstStreak)
        {
            _worstStreak = _currentStreak;
            _worstStreakStart = _currentStreakStart;
        }
    }
}

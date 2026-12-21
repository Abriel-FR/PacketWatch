using PacketWatch.Core.Classification;
using PacketWatch.Core.Probing;

namespace PacketWatch.Core.Statistics;

/// <summary>
/// Indicateur d'état sur fenêtre glissante (dossier §6.5). Thread-safe.
/// </summary>
/// <remarks>
/// <para>Les pings sont intégrés dans l'ordre des séquences ; la fenêtre porte sur l'instant d'envoi
/// (<see cref="ProbeResult.OffsetMs"/>) : un ping appartient à la fenêtre si <c>now - Window &lt; OffsetMs ≤ now</c>.</para>
/// <para>Règles, par priorité :</para>
/// <list type="number">
/// <item>Coupure : au moins <see cref="StabilityThresholds.OutageStreak"/> échecs consécutifs sur les derniers pings terminés.</item>
/// <item>Aucun ping terminé dans la fenêtre : inconnu.</item>
/// <item>Instabilité forte : série ≥ <see cref="StabilityThresholds.MajorLossStreak"/> dans la fenêtre,
/// ou taux &gt; <see cref="StabilityThresholds.MajorLossPercent"/> avec au moins 2 pertes
/// (une perte unique reste une « perte isolée »), ou latences « mauvaises » &gt; <see cref="StabilityThresholds.MajorBadLatencyPercent"/>
/// des pings terminés avec au moins <see cref="StabilityThresholds.MajorBadLatencyMinCount"/> d'entre elles (lot 8).</item>
/// <item>Instabilité légère : au moins une perte ou une latence « mauvaise ».</item>
/// <item>Sinon stable.</item>
/// </list>
/// </remarks>
public sealed class StabilityTracker : IStabilityTracker
{
    private readonly record struct Entry(int OffsetMs, bool IsLost, bool IsBad);

    private readonly object _gate = new();
    private readonly StabilityThresholds _thresholds;
    private readonly int _windowMs;
    private readonly SequenceReorderBuffer<Entry> _order = new();
    private readonly Action<Entry> _fold;
    private readonly List<Entry> _window = [];
    private int _head;
    private int _trailingFailures;
    private StabilityState _current = StabilityState.Unknown;

    public StabilityTracker(StabilityThresholds? thresholds = null)
    {
        _thresholds = thresholds ?? StabilityThresholds.Default;
        _windowMs = (int)Math.Clamp(_thresholds.Window.TotalMilliseconds, 1, int.MaxValue);
        _fold = Fold;
    }

    public StabilityState Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public void OnCompleted(in ProbeResult result, SignalLevel level)
    {
        if (result.Status == ProbeStatus.Pending || level == SignalLevel.Pending)
        {
            return;
        }

        var entry = new Entry(result.OffsetMs, level == SignalLevel.Lost || result.IsFailure, level == SignalLevel.Bad);
        lock (_gate)
        {
            _order.Add(result.Sequence, entry, _fold);
        }
    }

    public StabilityState Evaluate(int nowOffsetMs)
    {
        lock (_gate)
        {
            Trim(nowOffsetMs);
            _current = Compute(nowOffsetMs);
            return _current;
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _order.Reset();
            _window.Clear();
            _head = 0;
            _trailingFailures = 0;
            _current = StabilityState.Unknown;
        }
    }

    private void Fold(Entry entry)
    {
        _trailingFailures = entry.IsLost ? _trailingFailures + 1 : 0;
        _window.Add(entry);
    }

    private void Trim(int nowOffsetMs)
    {
        var limit = (long)nowOffsetMs - _windowMs;
        while (_head < _window.Count && _window[_head].OffsetMs <= limit)
        {
            _head++;
        }

        // Compactage différé : amorti O(1) par entrée.
        if (_head > 1024 && _head * 2 > _window.Count)
        {
            _window.RemoveRange(0, _head);
            _head = 0;
        }
    }

    private StabilityState Compute(int nowOffsetMs)
    {
        if (_trailingFailures >= _thresholds.OutageStreak)
        {
            return StabilityState.Outage;
        }

        int completed = 0, lost = 0, bad = 0, streak = 0, maxStreak = 0;
        for (var i = _head; i < _window.Count; i++)
        {
            var e = _window[i];
            if (e.OffsetMs > nowOffsetMs)
            {
                continue;
            }

            completed++;
            if (e.IsLost)
            {
                lost++;
                maxStreak = Math.Max(maxStreak, ++streak);
            }
            else
            {
                streak = 0;
                if (e.IsBad)
                {
                    bad++;
                }
            }
        }

        if (completed == 0)
        {
            return StabilityState.Unknown;
        }

        var lossPercent = lost * 100.0 / completed;
        var badPercent = bad * 100.0 / completed;
        if (maxStreak >= _thresholds.MajorLossStreak
            || (lost >= 2 && lossPercent > _thresholds.MajorLossPercent)
            || (bad >= _thresholds.MajorBadLatencyMinCount && badPercent > _thresholds.MajorBadLatencyPercent))
        {
            return StabilityState.MajorInstability;
        }

        return lost > 0 || bad > 0 ? StabilityState.MinorInstability : StabilityState.Stable;
    }
}

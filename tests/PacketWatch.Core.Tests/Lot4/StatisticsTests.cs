using PacketWatch.Core.Classification;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Tests.Lot4;

public class ResultStoreTests
{
    private static ProbeResult P(int seq) => new(seq, seq * 200, 0, ProbeStatus.Pending);

    [Fact]
    public void Append_then_Complete_replaces_slot()
    {
        var store = new ResultStore();
        store.Append(P(0));
        store.Append(P(1));
        store.Complete(new ProbeResult(1, 200, 12, ProbeStatus.Success));

        Assert.Equal(2, store.Count);
        Assert.Equal(ProbeStatus.Pending, store[0].Status);
        Assert.Equal((ushort)12, store[1].RttMs);
    }

    [Fact]
    public void Append_out_of_order_throws()
    {
        var store = new ResultStore();
        store.Append(P(0));
        Assert.Throws<ArgumentException>(() => store.Append(P(2)));
        Assert.Equal(1, store.Count);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void Indexer_out_of_range_throws(int seq)
    {
        var store = new ResultStore();
        store.Append(P(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => store[seq]);
    }

    [Fact]
    public void Complete_unknown_sequence_throws()
    {
        var store = new ResultStore();
        Assert.Throws<ArgumentOutOfRangeException>(() => store.Complete(new ProbeResult(0, 0, 1, ProbeStatus.Success)));
    }

    [Fact]
    public void CopyTo_spans_chunks_and_clamps()
    {
        var store = new ResultStore();
        var n = ResultStore.ChunkSize * 2 + 10;
        for (var i = 0; i < n; i++) store.Append(P(i));

        var buffer = new ProbeResult[60];
        var start = ResultStore.ChunkSize - 30;
        Assert.Equal(60, store.CopyTo(start, buffer));
        for (var i = 0; i < 60; i++) Assert.Equal(start + i, buffer[i].Sequence);

        Assert.Equal(10, store.CopyTo(n - 10, buffer));
        Assert.Equal(0, store.CopyTo(n, buffer));
        Assert.Equal(0, store.CopyTo(n + 5, buffer));
        Assert.Throws<ArgumentOutOfRangeException>(() => store.CopyTo(-1, buffer));
    }

    [Fact]
    public void Clear_resets()
    {
        var store = new ResultStore();
        store.Append(P(0));
        store.Clear();
        Assert.Equal(0, store.Count);
        store.Append(P(0));
        Assert.Equal(1, store.Count);
    }

    [Fact]
    public async Task Concurrent_reads_while_writing_are_consistent()
    {
        var store = new ResultStore();
        const int n = 20_000;
        var writer = Task.Run(() =>
        {
            for (var i = 0; i < n; i++)
            {
                store.Append(P(i));
                store.Complete(new ProbeResult(i, i * 200, (ushort)(i % 500), ProbeStatus.Success));
            }
        });

        var buffer = new ProbeResult[60];
        while (!writer.IsCompleted)
        {
            var count = store.Count;
            if (count == 0) continue;
            var start = Math.Max(0, count - 60);
            var copied = store.CopyTo(start, buffer);
            for (var i = 0; i < copied; i++)
            {
                Assert.Equal(start + i, buffer[i].Sequence);
                Assert.Equal((start + i) * 200, buffer[i].OffsetMs);
            }
        }

        await writer;
        Assert.Equal(n, store.Count);
    }
}

public class SequenceReorderBufferTests
{
    [Fact]
    public void Releases_in_order_and_rejects_duplicates()
    {
        var buffer = new SequenceReorderBuffer<int>();
        var output = new List<int>();

        Assert.True(buffer.Add(2, 2, output.Add));
        Assert.True(buffer.Add(1, 1, output.Add));
        Assert.Empty(output);
        Assert.False(buffer.Add(2, 2, output.Add));
        Assert.True(buffer.Add(0, 0, output.Add));
        Assert.Equal([0, 1, 2], output);
        Assert.False(buffer.Add(1, 1, output.Add));
        Assert.Equal(3, buffer.Next);
        Assert.Equal(0, buffer.WaitingCount);
    }
}

public class StatisticsAccumulatorTests
{
    private static ProbeResult Ok(int seq, ushort rtt) => new(seq, seq * 200, rtt, ProbeStatus.Success);
    private static ProbeResult Ko(int seq, ProbeStatus status = ProbeStatus.Timeout) => new(seq, seq * 200, 0, status);
    private static ProbeResult Sent(int seq) => new(seq, seq * 200, 0, ProbeStatus.Pending);

    [Fact]
    public void Empty_snapshot()
    {
        Assert.Equal(StatisticsSnapshot.Empty, new StatisticsAccumulator().Snapshot());
    }

    [Fact]
    public void Counts_latencies_and_loss()
    {
        var acc = new StatisticsAccumulator();
        for (var i = 0; i < 5; i++) acc.OnSent(Sent(i));
        acc.OnCompleted(Ok(0, 4));
        acc.OnCompleted(Ok(1, 20));
        acc.OnCompleted(Ko(2, ProbeStatus.Unreachable));
        acc.OnCompleted(Ok(3, 9));

        var s = acc.Snapshot();
        Assert.Equal(5, s.Sent);
        Assert.Equal(3, s.Received);
        Assert.Equal(1, s.Lost);
        Assert.Equal(4, s.Completed); // le 5e est en vol
        Assert.Equal(25.0, s.LossPercent);
        Assert.Equal(4, s.MinRttMs);
        Assert.Equal(11.0, s.AvgRttMs);
        Assert.Equal(20, s.MaxRttMs);
    }

    [Fact]
    public void Only_failures_have_no_latency()
    {
        var acc = new StatisticsAccumulator();
        acc.OnCompleted(Ko(0));
        var s = acc.Snapshot();
        Assert.Null(s.MinRttMs);
        Assert.Null(s.AvgRttMs);
        Assert.Null(s.MaxRttMs);
        Assert.Equal(100.0, s.LossPercent);
    }

    [Fact]
    public void Pending_and_duplicates_are_ignored()
    {
        var acc = new StatisticsAccumulator();
        acc.OnCompleted(Sent(0));
        acc.OnCompleted(Ok(0, 5));
        acc.OnCompleted(Ok(0, 5));
        acc.OnCompleted(Ko(2));
        acc.OnCompleted(Ko(2));

        var s = acc.Snapshot();
        Assert.Equal(1, s.Received);
        Assert.Equal(1, s.Lost);
    }

    [Theory]
    [InlineData(ProbeStatus.Timeout)]
    [InlineData(ProbeStatus.Unreachable)]
    [InlineData(ProbeStatus.NetworkUnavailable)]
    [InlineData(ProbeStatus.Error)]
    public void Every_failure_status_counts_as_lost(ProbeStatus status)
    {
        var acc = new StatisticsAccumulator();
        acc.OnCompleted(Ko(0, status));
        Assert.Equal(1, acc.Snapshot().Lost);
    }

    [Fact]
    public void Worst_streak_uses_sequence_order_even_out_of_order()
    {
        var acc = new StatisticsAccumulator();
        // Séquences : 0 ok, 1 X, 2 X, 3 X, 4 ok, 5 X, 6 X — arrivées dans le désordre.
        acc.OnCompleted(Ko(3));
        acc.OnCompleted(Ko(1));
        acc.OnCompleted(Ok(4, 3));
        acc.OnCompleted(Ko(2));
        Assert.Equal(0, acc.Snapshot().WorstLossStreak); // 0 encore en vol : rien d'intégré

        acc.OnCompleted(Ok(0, 3));
        var s = acc.Snapshot();
        Assert.Equal(3, s.WorstLossStreak);
        Assert.Equal(200, s.WorstLossStreakStartOffsetMs);

        acc.OnCompleted(Ko(6));
        acc.OnCompleted(Ko(5));
        Assert.Equal(3, acc.Snapshot().WorstLossStreak); // 2 < 3, la première série reste la pire
    }

    [Fact]
    public void Worst_streak_keeps_first_on_tie_and_updates_when_longer()
    {
        var acc = new StatisticsAccumulator();
        var seq = 0;
        void Run(int fails) { for (var i = 0; i < fails; i++) acc.OnCompleted(Ko(seq++)); acc.OnCompleted(Ok(seq++, 1)); }

        Run(2); // départ à 0 ms
        Run(2); // égalité : on garde la première
        Assert.Equal((2, 0), (acc.Snapshot().WorstLossStreak, acc.Snapshot().WorstLossStreakStartOffsetMs!.Value));
        Run(4); // séquences 6..9
        Assert.Equal((4, 1200), (acc.Snapshot().WorstLossStreak, acc.Snapshot().WorstLossStreakStartOffsetMs!.Value));
    }

    [Fact]
    public void Reset_clears_everything()
    {
        var acc = new StatisticsAccumulator();
        acc.OnSent(Sent(0));
        acc.OnCompleted(Ko(0));
        acc.Reset();
        Assert.Equal(StatisticsSnapshot.Empty, acc.Snapshot());
        acc.OnCompleted(Ok(0, 7)); // la séquence 0 est de nouveau acceptée
        Assert.Equal(1, acc.Snapshot().Received);
    }

    [Fact]
    public async Task Thread_safe_under_concurrent_completions()
    {
        var acc = new StatisticsAccumulator();
        const int n = 10_000;
        for (var i = 0; i < n; i++) acc.OnSent(Sent(i));

        await Task.WhenAll(Enumerable.Range(0, 4).Select(t => Task.Run(() =>
        {
            for (var i = t; i < n; i += 4)
            {
                acc.OnCompleted(i % 10 == 0 ? Ko(i) : Ok(i, (ushort)(i % 100)));
            }
        })));

        var s = acc.Snapshot();
        Assert.Equal(n, s.Sent);
        Assert.Equal(n / 10, s.Lost);
        Assert.Equal(n - n / 10, s.Received);
        Assert.Equal(1, s.WorstLossStreak);
    }
}

public class StabilityTrackerTests
{
    private const int Interval = 200;

    private sealed class Feed(StabilityTracker tracker)
    {
        public int Seq;
        public int Now => Seq * Interval;
        public StabilityState Push(SignalLevel level, int count = 1)
        {
            StabilityState state = StabilityState.Unknown;
            for (var i = 0; i < count; i++)
            {
                var status = level == SignalLevel.Lost ? ProbeStatus.Timeout : ProbeStatus.Success;
                tracker.OnCompleted(new ProbeResult(Seq, Seq * Interval, 5, status), level);
                state = tracker.Evaluate(Seq * Interval);
                Seq++;
            }
            return state;
        }
    }

    [Fact]
    public void Unknown_without_data()
    {
        var tracker = new StabilityTracker();
        Assert.Equal(StabilityState.Unknown, tracker.Current);
        Assert.Equal(StabilityState.Unknown, tracker.Evaluate(10_000));
    }

    [Fact]
    public void Stable_with_good_and_medium_only()
    {
        var feed = new Feed(new StabilityTracker());
        feed.Push(SignalLevel.Good, 50);
        Assert.Equal(StabilityState.Stable, feed.Push(SignalLevel.Medium, 10));
    }

    [Fact]
    public void Single_loss_is_minor()
    {
        var feed = new Feed(new StabilityTracker());
        feed.Push(SignalLevel.Good, 3);
        feed.Push(SignalLevel.Lost);
        Assert.Equal(StabilityState.MinorInstability, feed.Push(SignalLevel.Good, 3));
    }

    [Fact]
    public void Bad_latency_is_minor()
    {
        var feed = new Feed(new StabilityTracker());
        feed.Push(SignalLevel.Good, 100);
        feed.Push(SignalLevel.Bad);
        Assert.Equal(StabilityState.MinorInstability, feed.Push(SignalLevel.Good));
    }

    [Fact]
    public void Three_consecutive_losses_is_major()
    {
        var feed = new Feed(new StabilityTracker());
        feed.Push(SignalLevel.Good, 100);
        feed.Push(SignalLevel.Lost, 3);
        Assert.Equal(StabilityState.MajorInstability, feed.Push(SignalLevel.Good, 10));
    }

    [Fact]
    public void Loss_rate_above_two_percent_is_major()
    {
        var feed = new Feed(new StabilityTracker());
        // 3 pertes isolées sur 100 = 3 % > 2 %
        for (var i = 0; i < 3; i++) { feed.Push(SignalLevel.Good, 32); feed.Push(SignalLevel.Lost); }
        Assert.Equal(StabilityState.MajorInstability, feed.Push(SignalLevel.Good));
    }

    [Fact]
    public void Loss_rate_at_or_below_two_percent_with_isolated_losses_is_minor()
    {
        var feed = new Feed(new StabilityTracker());
        // 2 pertes isolées sur 100 = 2 % : pas strictement supérieur
        StabilityState state = StabilityState.Unknown;
        for (var i = 0; i < 2; i++) { feed.Push(SignalLevel.Good, 49); state = feed.Push(SignalLevel.Lost); }
        Assert.Equal(StabilityState.MinorInstability, state);
    }

    [Fact]
    public void Five_trailing_failures_is_outage_then_recovers()
    {
        var feed = new Feed(new StabilityTracker());
        feed.Push(SignalLevel.Good, 10);
        Assert.Equal(StabilityState.MajorInstability, feed.Push(SignalLevel.Lost, 4));
        Assert.Equal(StabilityState.Outage, feed.Push(SignalLevel.Lost));
        Assert.Equal(StabilityState.MajorInstability, feed.Push(SignalLevel.Good)); // la série reste dans la fenêtre
    }

    [Fact]
    public void Old_losses_leave_the_window()
    {
        var tracker = new StabilityTracker();
        var feed = new Feed(tracker);
        feed.Push(SignalLevel.Lost, 3);
        // dernier envoi à 59 800 ms : les pertes (0 à 400 ms) sont encore dans la fenêtre
        Assert.Equal(StabilityState.MajorInstability, feed.Push(SignalLevel.Good, 297));
        // à 60 400 ms, tout envoi ≤ 400 ms est sorti
        Assert.Equal(StabilityState.Stable, feed.Push(SignalLevel.Good, 3));
    }

    [Fact]
    public void Evaluate_without_new_data_slides_to_unknown()
    {
        var tracker = new StabilityTracker();
        var feed = new Feed(tracker);
        feed.Push(SignalLevel.Lost);
        Assert.Equal(StabilityState.Unknown, tracker.Evaluate(feed.Now + 70_000));
        Assert.Equal(StabilityState.Unknown, tracker.Current);
    }

    [Fact]
    public void Out_of_order_results_are_folded_in_sequence_order()
    {
        var tracker = new StabilityTracker();
        void Done(int seq, SignalLevel level) => tracker.OnCompleted(
            new ProbeResult(seq, seq * Interval, 1, level == SignalLevel.Lost ? ProbeStatus.Timeout : ProbeStatus.Success), level);

        // séquence : X X X | X X  — mais la 2 arrive en dernier
        Done(0, SignalLevel.Lost); Done(1, SignalLevel.Lost); Done(3, SignalLevel.Lost); Done(4, SignalLevel.Lost);
        Assert.Equal(StabilityState.MajorInstability, tracker.Evaluate(4 * Interval)); // 2 en vol : seules 0 et 1 intégrées (série 2 < 3, mais 2 pertes à 100 %)
        Done(2, SignalLevel.Lost);
        Assert.Equal(StabilityState.Outage, tracker.Evaluate(4 * Interval));
    }

    [Fact]
    public void Custom_thresholds_are_honoured()
    {
        var tracker = new StabilityTracker(new StabilityThresholds { OutageStreak = 2, Window = TimeSpan.FromSeconds(1) });
        var feed = new Feed(tracker);
        Assert.Equal(StabilityState.Outage, feed.Push(SignalLevel.Lost, 2));
        feed.Push(SignalLevel.Good, 6); // > 1 s plus tard
        Assert.Equal(StabilityState.Stable, tracker.Evaluate(feed.Now - Interval));
    }

    [Fact]
    public void Reset_returns_to_unknown()
    {
        var tracker = new StabilityTracker();
        var feed = new Feed(tracker);
        feed.Push(SignalLevel.Lost, 5);
        tracker.Reset();
        Assert.Equal(StabilityState.Unknown, tracker.Current);
        Assert.Equal(StabilityState.Unknown, tracker.Evaluate(0));
    }

    [Fact]
    public void Long_run_compacts_without_losing_window()
    {
        var tracker = new StabilityTracker();
        var feed = new Feed(tracker);
        feed.Push(SignalLevel.Good, 20_000);
        feed.Push(SignalLevel.Lost);
        Assert.Equal(StabilityState.MinorInstability, feed.Push(SignalLevel.Good, 299));
        Assert.Equal(StabilityState.Stable, feed.Push(SignalLevel.Good, 2));
    }

    // ── Lot 8 : latences « mauvaises » fréquentes (recette du 22/10/2026) ──

    [Fact]
    public void Frequent_bad_latency_without_loss_is_major()
    {
        var feed = new Feed(new StabilityTracker());
        StabilityState state = StabilityState.Unknown;
        // 30 % de latences mauvaises, aucune perte
        for (var i = 0; i < 10; i++) { feed.Push(SignalLevel.Good, 7); state = feed.Push(SignalLevel.Bad, 3); }
        Assert.Equal(StabilityState.MajorInstability, state);
    }

    [Fact]
    public void Bad_latency_at_or_below_threshold_is_minor()
    {
        var feed = new Feed(new StabilityTracker());
        StabilityState state = StabilityState.Unknown;
        // 20 % exactement : pas strictement supérieur
        for (var i = 0; i < 10; i++) { feed.Push(SignalLevel.Good, 8); state = feed.Push(SignalLevel.Bad, 2); }
        Assert.Equal(StabilityState.MinorInstability, state);
    }

    [Fact]
    public void Few_bad_latencies_at_start_need_minimum_count()
    {
        var feed = new Feed(new StabilityTracker());
        // 4 sur 4 = 100 %, mais moins de 5 latences mauvaises : pic de début de test
        Assert.Equal(StabilityState.MinorInstability, feed.Push(SignalLevel.Bad, 4));
        Assert.Equal(StabilityState.MajorInstability, feed.Push(SignalLevel.Bad));
    }

    [Fact]
    public void Bad_latencies_leave_the_window()
    {
        var feed = new Feed(new StabilityTracker());
        feed.Push(SignalLevel.Bad, 10);
        Assert.Equal(StabilityState.MajorInstability, feed.Push(SignalLevel.Good, 30));
        // 300 envois plus tard (60 s à 200 ms), les 10 latences mauvaises sont sorties de la fenêtre
        Assert.Equal(StabilityState.Stable, feed.Push(SignalLevel.Good, 300));
    }

    [Fact]
    public void Custom_bad_latency_thresholds_are_honoured()
    {
        var tracker = new StabilityTracker(new StabilityThresholds { MajorBadLatencyPercent = 50, MajorBadLatencyMinCount = 1 });
        var feed = new Feed(tracker);
        feed.Push(SignalLevel.Good, 6);
        Assert.Equal(StabilityState.MinorInstability, feed.Push(SignalLevel.Bad, 4));   // 40 %
        Assert.Equal(StabilityState.MajorInstability, feed.Push(SignalLevel.Bad, 3));   // 7 / 13 ≈ 54 %
    }
}

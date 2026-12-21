using System.Net;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using PacketWatch.Core.Probing;

namespace PacketWatch.Core.Tests.Probing;

/// <summary>Hors parallélisme : le test temps réel ne doit pas subir la charge des autres tests.</summary>
[CollectionDefinition(nameof(ProbeSchedulerTests), DisableParallelization = true)]
public class ProbeSchedulerCollection;

[Collection(nameof(ProbeSchedulerTests))]
public class ProbeSchedulerTests
{
    private static readonly IPAddress Target = IPAddress.Loopback;
    private static readonly PingOutcome Ok5 = new(ProbeStatus.Success, 5);

    private static ProbeOptions Options(int interval = 100, int timeout = 1000) =>
        new() { IntervalMs = interval, TimeoutMs = timeout };

    [Fact]
    public async Task Sequences_start_at_zero_and_offsets_follow_interval()
    {
        var time = new FakeTimeProvider();
        var sender = new ManualPingSender();
        await using var scheduler = new ProbeScheduler(sender, time);
        var log = new ProbeLog();
        log.Attach(scheduler);

        scheduler.Start(Target, Options(100));
        Wait.For(() => log.Sent.Count == 1);
        for (var i = 1; i < 5; i++)
        {
            Wait.Advance(time, TimeSpan.FromMilliseconds(100));
            Wait.For(() => log.Sent.Count == i + 1);
        }

        Assert.Equal([0, 1, 2, 3, 4], log.Sent.Select(r => r.Sequence));
        Assert.Equal([0, 100, 200, 300, 400], log.Sent.Select(r => r.OffsetMs));
        Assert.All(log.Sent, r => Assert.Equal(ProbeStatus.Pending, r.Status));
        Assert.Equal(5, scheduler.NextSequence);

        sender.CompleteAll(Ok5);
        await scheduler.StopAsync();
    }

    [Fact]
    public async Task Out_of_order_completions_keep_their_sequence_and_follow_their_ProbeSent()
    {
        var time = new FakeTimeProvider();
        var sender = new ManualPingSender();
        await using var scheduler = new ProbeScheduler(sender, time);
        var log = new ProbeLog();
        log.Attach(scheduler);

        scheduler.Start(Target, Options(100));
        Wait.For(() => sender.CallCount == 1);
        Wait.Advance(time, TimeSpan.FromMilliseconds(100));
        Wait.For(() => sender.CallCount == 2);
        Wait.Advance(time, TimeSpan.FromMilliseconds(100));
        Wait.For(() => sender.CallCount == 3);

        sender.Complete(2, new PingOutcome(ProbeStatus.Success, 7));
        Wait.For(() => log.Completed.Count == 1);
        sender.Complete(0, new PingOutcome(ProbeStatus.Timeout, 0));
        Wait.For(() => log.Completed.Count == 2);
        sender.Complete(1, new PingOutcome(ProbeStatus.Success, 300));
        Wait.For(() => log.Completed.Count == 3);
        await scheduler.StopAsync();

        Assert.Equal(
            [new ProbeResult(2, 200, 7, ProbeStatus.Success), new ProbeResult(0, 0, 0, ProbeStatus.Timeout), new ProbeResult(1, 100, 300, ProbeStatus.Success)],
            log.Completed);

        var events = log.Events;
        foreach (var done in log.Completed)
        {
            var sentAt = events.FindIndex(e => e.Kind == "sent" && e.Result.Sequence == done.Sequence);
            var doneAt = events.FindIndex(e => e.Kind == "done" && e.Result.Sequence == done.Sequence);
            Assert.InRange(sentAt, 0, doneAt - 1);
        }
    }

    [Fact]
    public async Task Pause_stops_sending_and_resume_continues_sequence_and_clock()
    {
        var time = new FakeTimeProvider();
        var sender = new ManualPingSender();
        await using var scheduler = new ProbeScheduler(sender, time);
        var log = new ProbeLog();
        log.Attach(scheduler);

        scheduler.Start(Target, Options(100));
        Wait.For(() => log.Sent.Count == 1);
        Wait.Advance(time, TimeSpan.FromMilliseconds(100));
        Wait.For(() => log.Sent.Count == 2);

        scheduler.Pause();
        Assert.True(scheduler.IsPaused);
        Assert.True(scheduler.IsRunning);
        Assert.Equal(2, scheduler.NextSequence);

        for (var i = 0; i < 10; i++)
        {
            Wait.Advance(time, TimeSpan.FromMilliseconds(100));
        }

        Wait.Settle();
        Assert.Equal(2, log.Sent.Count);

        scheduler.Resume();
        Wait.For(() => log.Sent.Count == 3);
        Assert.Equal(new ProbeResult(2, 1100, 0, ProbeStatus.Pending), log.Sent[2]);

        Wait.Advance(time, TimeSpan.FromMilliseconds(100));
        Wait.For(() => log.Sent.Count == 4);
        Assert.Equal(1200, log.Sent[3].OffsetMs);

        sender.CompleteAll(Ok5);
        await scheduler.StopAsync();
    }

    [Fact]
    public async Task Stop_waits_for_in_flight_pings_then_sends_nothing_more()
    {
        var time = new FakeTimeProvider();
        var sender = new ManualPingSender();
        await using var scheduler = new ProbeScheduler(sender, time);
        var log = new ProbeLog();
        log.Attach(scheduler);

        scheduler.Start(Target, Options(100));
        Wait.For(() => sender.CallCount == 1);
        Wait.Advance(time, TimeSpan.FromMilliseconds(100));
        Wait.For(() => sender.CallCount == 2);

        var stop = scheduler.StopAsync();
        Assert.Same(stop, scheduler.StopAsync());
        Wait.Settle();
        Assert.False(stop.IsCompleted);
        Assert.True(scheduler.IsRunning);

        sender.CompleteAll(Ok5);
        await stop.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(scheduler.IsRunning);
        Assert.Equal(2, log.Completed.Count);

        Wait.Advance(time, TimeSpan.FromSeconds(1));
        Wait.Settle();
        Assert.Equal(2, log.Sent.Count);
        await scheduler.StopAsync();
    }

    [Fact]
    public async Task Start_twice_throws_and_restart_after_stop_begins_at_zero()
    {
        var time = new FakeTimeProvider();
        var sender = new DelegatePingSender((_, _) => ValueTask.FromResult(Ok5));
        await using var scheduler = new ProbeScheduler(sender, time);
        var log = new ProbeLog();
        log.Attach(scheduler);

        scheduler.Start(Target, Options(100));
        Assert.Throws<InvalidOperationException>(() => scheduler.Start(Target, Options(100)));
        Wait.For(() => log.Completed.Count == 1);
        Wait.Advance(time, TimeSpan.FromMilliseconds(100));
        Wait.For(() => log.Completed.Count == 2);
        await scheduler.StopAsync();

        Wait.Advance(time, TimeSpan.FromSeconds(10));
        scheduler.Start(Target, Options(200));
        Wait.For(() => log.Completed.Count == 3);

        Assert.Equal(new ProbeResult(0, 0, 5, ProbeStatus.Success), log.Completed[2]);
        await scheduler.StopAsync();
    }

    [Fact]
    public async Task Missed_slots_are_skipped_without_burst_and_phase_is_kept()
    {
        var time = new FakeTimeProvider();
        var sender = new DelegatePingSender((_, _) => ValueTask.FromResult(Ok5));
        await using var scheduler = new ProbeScheduler(sender, time);
        var log = new ProbeLog();
        log.Attach(scheduler);

        scheduler.Start(Target, Options(100));
        Wait.For(() => log.Sent.Count == 1);

        // Réveil tardif (250 ms) : un seul envoi, le créneau 200 est abandonné, prochain à 300.
        Wait.Advance(time, TimeSpan.FromMilliseconds(250));
        Wait.For(() => log.Sent.Count == 2);
        Wait.Advance(time, TimeSpan.FromMilliseconds(50));
        Wait.For(() => log.Sent.Count == 3);

        // Sortie de veille (5 s) : un seul envoi, puis la cadence reprend sur la même phase.
        Wait.Advance(time, TimeSpan.FromMilliseconds(5020));
        Wait.For(() => log.Sent.Count == 4);
        Wait.Settle();
        Assert.Equal(4, log.Sent.Count);
        Wait.Advance(time, TimeSpan.FromMilliseconds(80));
        Wait.For(() => log.Sent.Count == 5);

        Assert.Equal([0, 250, 300, 5320, 5400], log.Sent.Select(r => r.OffsetMs));
        Assert.Equal([0, 1, 2, 3, 4], log.Sent.Select(r => r.Sequence));
        await scheduler.StopAsync();
    }

    [Theory]
    [InlineData(0, 100, 50, 100)]
    [InlineData(0, 100, 100, 200)]
    [InlineData(0, 100, 250, 300)]
    [InlineData(300, 100, 5320, 5400)]
    [InlineData(0, 1000, 999, 1000)]
    public void NextDeadline_is_the_first_slot_after_now(int current, int interval, int now, int expected)
    {
        var next = ProbeScheduler.NextDeadline(
            TimeSpan.FromMilliseconds(current), TimeSpan.FromMilliseconds(interval), TimeSpan.FromMilliseconds(now));
        Assert.Equal(TimeSpan.FromMilliseconds(expected), next);
    }

    [Fact]
    public async Task Faulty_handler_and_invalid_outcomes_do_not_break_the_stream()
    {
        var time = new FakeTimeProvider();
        var sender = new DelegatePingSender((i, _) => i switch
        {
            0 => ValueTask.FromResult(new PingOutcome(ProbeStatus.Pending, 9)),
            1 => ValueTask.FromResult(new PingOutcome(ProbeStatus.Timeout, 42)),
            _ => throw new InvalidOperationException("boom"),
        });
        await using var scheduler = new ProbeScheduler(sender, time);
        scheduler.ProbeSent += _ => throw new InvalidOperationException("handler");
        var log = new ProbeLog();
        log.Attach(scheduler);

        scheduler.Start(Target, Options(100));
        for (var i = 1; i < 3; i++)
        {
            Wait.For(() => log.Completed.Count == i);
            Wait.Advance(time, TimeSpan.FromMilliseconds(100));
        }

        Wait.For(() => log.Completed.Count == 3);
        await scheduler.StopAsync();

        var byCall = log.Completed.OrderBy(r => r.Sequence).ToList();
        Assert.Equal(new ProbeResult(0, 0, 0, ProbeStatus.Error), byCall[0]);
        Assert.Equal(new ProbeResult(1, 100, 0, ProbeStatus.Timeout), byCall[1]);
        Assert.Equal(new ProbeResult(2, 200, 0, ProbeStatus.Error), byCall[2]);
    }

    [Fact]
    public async Task Dispose_cancels_in_flight_pings_without_reporting_them()
    {
        var time = new FakeTimeProvider();
        var sender = new ManualPingSender();
        var scheduler = new ProbeScheduler(sender, time);
        var log = new ProbeLog();
        log.Attach(scheduler);

        scheduler.Start(Target, Options(100));
        Wait.For(() => sender.CallCount == 1);

        await scheduler.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(scheduler.IsRunning);
        Assert.Empty(log.Completed);
        Assert.Throws<ObjectDisposedException>(() => scheduler.Start(Target, Options()));
    }

    [Theory]
    [InlineData(150, 1000, 32)]
    [InlineData(100, 0, 32)]
    [InlineData(100, 1000, -1)]
    public async Task Invalid_options_are_rejected(int interval, int timeout, int size)
    {
        await using var scheduler = new ProbeScheduler(new ManualPingSender());
        var options = new ProbeOptions { IntervalMs = interval, TimeoutMs = timeout, PacketSize = size };

        Assert.Throws<ArgumentOutOfRangeException>(() => scheduler.Start(Target, options));
        Assert.False(scheduler.IsRunning);
    }

    [Fact]
    public async Task Pause_resume_and_stop_are_no_ops_when_not_running()
    {
        await using var scheduler = new ProbeScheduler(new ManualPingSender());
        scheduler.Pause();
        scheduler.Resume();
        await scheduler.StopAsync();
        Assert.False(scheduler.IsPaused);
        Assert.False(scheduler.IsRunning);
    }

    /// <summary>
    /// Livrable du lot 3 : à 100 ms, en temps réel, avec des réponses qui arrivent dans le désordre,
    /// chaque séquence est envoyée une fois, dans l'ordre, sans dérive de cadence.
    /// </summary>
    [Fact]
    public async Task Real_time_100ms_keeps_sequences_contiguous_and_cadence_steady()
    {
        var random = new Random(12345);
        var sender = new DelegatePingSender(async (_, ct) =>
        {
            int delay;
            lock (random) { delay = random.Next(0, 400); }
            await Task.Delay(delay, ct);
            return new PingOutcome(ProbeStatus.Success, (ushort)delay);
        });
        await using var scheduler = new ProbeScheduler(sender);
        var log = new ProbeLog();
        log.Attach(scheduler);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        scheduler.Start(Target, Options(100));
        await Task.Delay(3000);
        var stopRequestedMs = clock.ElapsedMilliseconds;
        await scheduler.StopAsync();

        var sent = log.Sent;
        var completed = log.Completed;

        // Jamais de surplus (pas de rafale) ; un créneau peut sauter si la machine de test sature.
        Assert.InRange(sent.Count, (int)(stopRequestedMs / 200), (int)(stopRequestedMs / 100) + 2);
        Assert.Equal(Enumerable.Range(0, sent.Count), sent.Select(r => r.Sequence));
        Assert.Equal(sent.Select(r => r.Sequence).Order(), completed.Select(r => r.Sequence).Order());
        Assert.False(completed.Select(r => r.Sequence).SequenceEqual(sent.Select(r => r.Sequence)), "Les réponses devaient arriver dans le désordre.");

        var offsets = sent.Select(r => r.OffsetMs).ToList();
        Assert.True(offsets.Zip(offsets.Skip(1)).All(p => p.Second > p.First));

        // Échéances absolues : les envois restent calés sur les multiples de 100 ms (pas de dérive cumulée).
        var lateness = offsets.Select(o => o % 100).Order().ToList();
        Assert.True(lateness[lateness.Count / 2] < 30, $"Retard médian {lateness[lateness.Count / 2]} ms");
    }

    [Theory]
    [InlineData(100, 1000, 11)]
    [InlineData(200, 1000, 6)]
    [InlineData(1000, 1000, 2)]
    public void MaxInFlight_covers_timeout_window(int interval, int timeout, int expected)
    {
        Assert.Equal(expected, new ProbeOptions { IntervalMs = interval, TimeoutMs = timeout }.MaxInFlight);
    }
}

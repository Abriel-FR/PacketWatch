using System.Net;
using Microsoft.Extensions.Time.Testing;
using PacketWatch.Core.Classification;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Session;

namespace PacketWatch.Core.Tests.NetworkPath;

public class PathTrackerTests
{
    private static readonly IPAddress Target = IPAddress.Parse("8.8.8.8");

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 10, 24, 14, 0, 0, TimeSpan.FromHours(2)));
    private readonly FakeNames _names = new();
    private readonly List<PathChangedEventArgs> _changes = [];
    private readonly List<PathRoundEventArgs> _rounds = [];
    private FakeTtlNetwork _net = new(Target, "192.168.1.1", "10.10.0.1", "80.10.20.30");
    private PathTracker? _tracker;

    private PathTracker Tracker => _tracker!;

    private PathTracker Create(PathOptions? options = null, params string?[]? routers)
    {
        if (routers is { Length: > 0 })
        {
            _net = new FakeTtlNetwork(Target, routers);
        }

        _tracker = new PathTracker(options ?? new PathOptions(), _net, _names, SignalClassifier.Instance, _time, ownsSender: true, autoRun: false);
        _tracker.PathChanged += (_, e) => _changes.Add(e);
        _tracker.RoundCompleted += (_, e) => _rounds.Add(e);
        _tracker.Start(Target, _time.GetTimestamp());
        return _tracker;
    }

    private async Task<PathTracker> Discovered(params string?[] routers)
    {
        Create(null, routers);
        await Tracker.RunDiscoveryAsync();
        return Tracker;
    }

    private async Task Rounds(int count, Action<int>? before = null)
    {
        for (var i = 0; i < count; i++)
        {
            before?.Invoke(i);
            _time.Advance(TimeSpan.FromSeconds(1));
            await Tracker.RunStepAsync();
        }
    }

    private PathHop Hop(int number) => Tracker.Snapshot().Hops[number - 1];

    private SignalLevel[] Levels(int hop)
    {
        var store = Tracker.GetSamples(hop)!;
        return Enumerable.Range(store.FirstRound, store.EndRound - store.FirstRound).Select(r => store[r].Level).ToArray();
    }

    // ------------------------------------------------------------------ Découverte

    [Fact]
    public async Task Discovery_sends_all_ttls_and_stops_at_destination()
    {
        Create();
        Assert.Equal(PathState.Discovering, Tracker.State);

        await Tracker.RunDiscoveryAsync();

        var s = Tracker.Snapshot();
        Assert.Equal(PathState.Tracking, s.State);
        Assert.Equal(30, _net.Calls);
        Assert.Equal(Enumerable.Range(1, 30), _net.SentTtls.Order());
        Assert.Equal(4, s.Hops.Count);
        Assert.True(s.DestinationReached);
        Assert.Equal([HopRole.Gateway, HopRole.PrivateNetwork, HopRole.None, HopRole.Destination], s.Hops.Select(h => h.Role));
        Assert.Equal([ThresholdProfileKind.Lan, ThresholdProfileKind.Lan, ThresholdProfileKind.Internet, ThresholdProfileKind.Internet],
            s.Hops.Select(h => h.Profile.Kind));
        Assert.Equal(IPAddress.Parse("80.10.20.30"), s.Hops[2].Current!.Address);
        Assert.Equal(Target, s.Hops[3].Current!.Address);
        Assert.Equal((0, 0), (s.StableSinceOffsetMs, s.LastDiscoveryOffsetMs));
        Assert.Empty(s.Findings);
        Assert.Equal(0, s.Rounds);
    }

    [Fact]
    public async Task Silent_destination_stops_path_at_last_responder()
    {
        Create();
        _net.DestinationSilent = true;
        await Tracker.RunDiscoveryAsync();

        var s = Tracker.Snapshot();
        Assert.Equal(3, s.Hops.Count);
        Assert.False(s.DestinationReached);
        Assert.Equal(HopRole.None, s.Hops[2].Role);
        var finding = Assert.Single(s.Findings);
        Assert.Equal((PathFindingKind.DestinationSilent, 3), (finding.Kind, finding.Hop));
        Assert.Null(finding.DestinationLossPercent);
    }

    [Fact]
    public async Task Single_hop_destination_is_destination_not_gateway()
    {
        Create();
        _net.Routers = [];
        await Tracker.RunDiscoveryAsync();

        var hop = Assert.Single(Tracker.Snapshot().Hops);
        Assert.Equal(HopRole.Destination, hop.Role);
    }

    [Fact]
    public async Task Reverse_names_are_requested_once_and_shown()
    {
        _names.Names["192.168.1.1"] = "box.lan";
        await Discovered();
        await Rounds(2);

        Assert.Equal(4, _names.Requested.Count);
        Assert.Equal("box.lan", Hop(1).Current!.HostName);
        Assert.Null(Hop(2).Current!.HostName);
        Assert.Null(Hop(1).Current!.Vendor); // lot 16
    }

    // ------------------------------------------------------------------ Tours

    [Fact]
    public async Task Round_pings_each_hop_once_with_common_round_number()
    {
        await Discovered();
        await Rounds(1);

        Assert.Equal([1, 2, 3, 4], _net.SentTtls.Skip(30).Order());
        for (var h = 1; h <= 4; h++)
        {
            var store = Tracker.GetSamples(h)!;
            Assert.Equal((0, 1), (store.FirstRound, store.EndRound));
            Assert.Equal(new HopSample(0, 1000, 5, ProbeStatus.Success, SignalLevel.Good, 0), store[0]);
        }

        var round = Assert.Single(_rounds);
        Assert.Equal(0, round.Round);
        Assert.Equal(1, round.Snapshot.Rounds);
        Assert.Equal((1L, 1L, 0L), (Hop(4).Statistics.Sent, Hop(4).Statistics.Received, Hop(4).Statistics.Lost));
        Assert.Null(Tracker.GetSamples(5));
    }

    [Fact]
    public async Task Latency_is_classified_with_the_hop_profile()
    {
        await Discovered();
        _net.RttMs = 30; // LAN : moyen (10–50) ; Internet : bon (< 50)
        await Rounds(1);

        Assert.Equal(SignalLevel.Medium, Levels(1)[0]);
        Assert.Equal(SignalLevel.Good, Levels(3)[0]);
    }

    // ------------------------------------------------------------------ Sauts muets

    [Fact]
    public async Task Router_never_answering_is_silent_and_not_counted()
    {
        await Discovered("192.168.1.1", null, "80.1.1.1");
        await Rounds(5);

        var hop = Hop(2);
        Assert.True(hop.IsSilent);
        Assert.Null(hop.Current);
        Assert.Empty(hop.Responders);
        Assert.All(Levels(2), l => Assert.Equal(SignalLevel.Silent, l));
        Assert.Equal((0L, 0L), (hop.Statistics.Sent, hop.Statistics.Lost));
        Assert.Equal(0, hop.RecentLossPercent);
        Assert.False(Hop(3).IsSilent);
    }

    [Fact]
    public async Task Router_going_mute_is_requalified_after_three_rounds()
    {
        await Discovered();
        await Rounds(2);
        _net.Routers[1] = null;
        await Rounds(2);

        Assert.False(Hop(2).IsSilent);
        Assert.Equal(2L, Hop(2).Statistics.Lost);

        await Rounds(1);

        var hop = Hop(2);
        Assert.True(hop.IsSilent);
        Assert.Null(hop.Current);
        Assert.Equal([SignalLevel.Good, SignalLevel.Good, SignalLevel.Silent, SignalLevel.Silent, SignalLevel.Silent], Levels(2));
        Assert.Equal((2L, 2L, 0L, 0), (hop.Statistics.Sent, hop.Statistics.Received, hop.Statistics.Lost, hop.Statistics.WorstLossStreak));
        Assert.Empty(_changes);
    }

    [Fact]
    public async Task Outage_is_loss_never_silent()
    {
        await Discovered();
        await Rounds(1);
        _net.Override = _ => FakeTtlNetwork.Timeout;
        await Rounds(5);

        Assert.All(Tracker.Snapshot().Hops, h => Assert.False(h.IsSilent));
        Assert.All(Levels(4).Skip(1), l => Assert.Equal(SignalLevel.Lost, l));
        Assert.Equal(5L, Hop(4).Statistics.Lost);
        Assert.Equal(5, Hop(2).Statistics.WorstLossStreak);
        Assert.Equal(2000, Hop(4).Statistics.WorstLossStreakStartOffsetMs);
    }

    [Fact]
    public async Task Silent_router_starting_to_answer_is_not_a_path_change()
    {
        await Discovered("192.168.1.1", null, "80.1.1.1");
        await Rounds(2);
        _net.Routers[1] = IPAddress.Parse("10.0.0.9");
        await Rounds(1);

        var hop = Hop(2);
        Assert.False(hop.IsSilent);
        Assert.Equal(IPAddress.Parse("10.0.0.9"), hop.Current!.Address);
        Assert.Equal(HopRole.PrivateNetwork, hop.Role);
        Assert.Empty(_changes);
    }

    // ------------------------------------------------------------------ Changement de chemin

    [Fact]
    public async Task Responder_change_is_confirmed_after_three_rounds()
    {
        await Discovered();
        await Rounds(1);
        _net.Routers[2] = IPAddress.Parse("80.9.9.9");
        await Rounds(2);
        Assert.Empty(_changes);
        Assert.Equal(IPAddress.Parse("80.10.20.30"), Hop(3).Current!.Address);

        await Rounds(1);

        var e = Assert.Single(_changes);
        Assert.Equal(new PathChange(3, IPAddress.Parse("80.10.20.30"), IPAddress.Parse("80.9.9.9")), e.Change);
        Assert.Equal(4000, e.OffsetMs);
        var hop = Hop(3);
        Assert.Equal(IPAddress.Parse("80.9.9.9"), hop.Current!.Address);
        Assert.Equal(2, hop.Responders.Count);
        Assert.Equal((1L, 3L), (hop.Responders[0].Replies, hop.Responders[1].Replies));
        Assert.Equal([0, 1, 1, 1], Enumerable.Range(0, 4).Select(r => (int)Tracker.GetSamples(3)![r].ResponderIndex));
        Assert.False(hop.IsAlternating);
        Assert.Equal(4000, Tracker.Snapshot().StableSinceOffsetMs);
    }

    [Fact]
    public async Task Alternating_responders_show_two_addresses_without_marker()
    {
        await Discovered();
        var a = IPAddress.Parse("80.10.20.30");
        var b = IPAddress.Parse("80.10.20.31");
        await Rounds(8, i => _net.Routers[2] = i % 2 == 0 ? b : a);

        Assert.Empty(_changes);
        var hop = Hop(3);
        Assert.True(hop.IsAlternating);
        Assert.Equal(a, hop.Current!.Address);
        Assert.Equal(2, hop.Responders.Count);

        _net.Routers[2] = a;
        await Rounds(10);
        Assert.False(Hop(3).IsAlternating);
    }

    // ------------------------------------------------------------------ Explications

    [Fact]
    public async Task Rate_limited_router_is_explained_as_not_propagated()
    {
        await Discovered();
        await Rounds(20, i => { _net.Drop.Clear(); if (i % 5 == 0) _net.Drop.Add(2); });

        var s = Tracker.Snapshot();
        Assert.Equal(20, s.Hops[1].RecentLossPercent);
        Assert.False(s.Hops[1].IsSilent);
        var f = Assert.Single(s.Findings);
        Assert.Equal(new PathFinding(PathFindingKind.NotPropagated, 2, 20, 0), f);
    }

    [Fact]
    public async Task Loss_persisting_to_destination_starts_at_first_lossy_hop()
    {
        await Discovered();
        await Rounds(20, i => { _net.Drop.Clear(); if (i % 4 == 0) { _net.Drop.Add(3); _net.Drop.Add(4); } });

        var f = Assert.Single(Tracker.Snapshot().Findings);
        Assert.Equal(new PathFinding(PathFindingKind.LossFromHop, 3, 25, 25), f);
    }

    [Fact]
    public async Task No_explanation_before_enough_samples_or_outside_window()
    {
        await Discovered();
        await Rounds(5, i => { _net.Drop.Clear(); if (i % 2 == 0) _net.Drop.Add(2); });
        Assert.Empty(Tracker.Snapshot().Findings);

        _net.Drop.Clear();
        await Rounds(70); // les pertes sortent de la fenêtre de 60 s
        Assert.Equal(0, Hop(2).RecentLossPercent);
        Assert.Empty(Tracker.Snapshot().Findings);
        Assert.Equal(3L, Hop(2).Statistics.Lost); // cumul conservé
    }

    // ------------------------------------------------------------------ Redécouverte

    [Fact]
    public async Task Rediscovery_is_periodic()
    {
        await Discovered();
        await Rounds(1);
        var before = _net.Calls;

        _time.Advance(TimeSpan.FromSeconds(28));
        await Tracker.RunStepAsync(); // 29 s : tour seul
        Assert.Equal(before + 4, _net.Calls);

        await Rounds(1); // 30 s : redécouverte puis tour
        Assert.Equal(before + 4 + 30 + 4, _net.Calls);
        Assert.Equal(30_000, Tracker.Snapshot().LastDiscoveryOffsetMs);
    }

    [Fact]
    public async Task Requested_rediscovery_runs_on_next_step()
    {
        await Discovered();
        await Rounds(1);
        var before = _net.Calls;

        Tracker.Rediscover();
        await Rounds(1);

        Assert.Equal(before + 30 + 4, _net.Calls);
    }

    [Fact]
    public async Task Longer_path_seen_in_a_round_triggers_rediscovery_and_marker()
    {
        await Discovered();
        await Rounds(1);
        _net.Routers.Add(IPAddress.Parse("80.50.50.50")); // la destination passe au TTL 5
        await Rounds(1);
        Assert.Equal(4, Tracker.Snapshot().Hops.Count);

        await Rounds(1);

        var s = Tracker.Snapshot();
        Assert.Equal(5, s.Hops.Count);
        Assert.Equal(HopRole.Destination, s.Hops[4].Role);
        Assert.Equal(HopRole.None, s.Hops[3].Role);
        Assert.Equal(new PathChange(5, null, Target), _changes[0].Change);
        Assert.Equal(2, Tracker.GetSamples(5)!.FirstRound);
        Assert.Equal(3, Tracker.GetSamples(5)!.EndRound);
    }

    [Fact]
    public async Task Shorter_path_keeps_old_hop_samples()
    {
        await Discovered();
        await Rounds(1);
        _net.Routers.RemoveAt(2); // destination au TTL 3
        await Rounds(2);

        var s = Tracker.Snapshot();
        Assert.Equal(3, s.Hops.Count);
        Assert.Contains(_changes, c => c.Change == new PathChange(4, Target, null));
        Assert.NotNull(Tracker.GetSamples(4)); // le saut a existé : ses échantillons restent lisibles
    }

    [Fact]
    public async Task Silent_destination_during_rediscovery_removes_nothing()
    {
        await Discovered();
        await Rounds(1);
        _net.DestinationSilent = true;
        Tracker.Rediscover();
        await Rounds(1);

        var s = Tracker.Snapshot();
        Assert.Equal(4, s.Hops.Count);
        Assert.True(s.DestinationReached);
        Assert.Empty(_changes);
    }

    // ------------------------------------------------------------------ Réseau, pause, arrêt

    [Fact]
    public async Task Network_unavailable_suspends_rounds_until_rediscovery()
    {
        await Discovered();
        await Rounds(1);
        _net.NetworkDown = true;
        await Rounds(1);

        Assert.Equal(PathState.NetworkUnavailable, Tracker.State);
        Assert.Equal(ProbeStatus.NetworkUnavailable, Tracker.GetSamples(1)![1].Status);
        Assert.Empty(Tracker.Snapshot().Findings);
        var calls = _net.Calls;

        await Rounds(1); // nouvelle tentative seulement après 5 s
        Assert.Equal(calls, _net.Calls);

        _time.Advance(TimeSpan.FromSeconds(4));
        await Tracker.RunStepAsync();
        Assert.Equal(calls + 30, _net.Calls);
        Assert.Equal(PathState.NetworkUnavailable, Tracker.State);

        _net.NetworkDown = false;
        Tracker.Rediscover();
        await Rounds(1);
        Assert.Equal(PathState.Tracking, Tracker.State);
        Assert.Equal(calls + 30 + 30 + 4, _net.Calls);
        Assert.Equal(4, Tracker.Snapshot().Hops.Count);
    }

    [Fact]
    public async Task Pause_suspends_rounds_and_resume_continues_numbering()
    {
        await Discovered();
        await Rounds(1);
        Tracker.Pause();
        Assert.Equal(PathState.Paused, Tracker.State);
        var calls = _net.Calls;

        await Rounds(3);
        Assert.Equal(calls, _net.Calls);

        Tracker.Resume();
        Assert.Equal(PathState.Tracking, Tracker.State);
        await Rounds(1);
        Assert.Equal(2, Tracker.GetSamples(1)!.EndRound);
        Assert.Equal(5000, Tracker.GetSamples(1)![1].OffsetMs);
    }

    [Fact]
    public async Task Rediscovery_requested_while_paused_runs_after_resume()
    {
        await Discovered();
        Tracker.Pause();
        Tracker.Rediscover();
        Tracker.Resume();
        var calls = _net.Calls;
        await Rounds(1);
        Assert.Equal(calls + 30 + 4, _net.Calls);
    }

    [Fact]
    public async Task Stop_is_idempotent_and_dispose_releases_sender()
    {
        await Discovered();
        var stop = Tracker.StopAsync();
        Assert.Same(stop, Tracker.StopAsync());
        await stop;
        Assert.Equal(PathState.Stopped, Tracker.State);

        var calls = _net.Calls;
        await Rounds(1);
        Assert.Equal(calls, _net.Calls);
        Assert.Throws<InvalidOperationException>(() => Tracker.Start(Target, 0));

        await Tracker.DisposeAsync();
        Assert.True(_net.Disposed);
    }

    [Fact]
    public void Start_twice_throws_and_snapshot_before_start_is_empty()
    {
        var tracker = new PathTracker(new PathOptions(), _net, null, null, _time, ownsSender: false, autoRun: false);
        Assert.Equal(PathState.Idle, tracker.State);
        Assert.Empty(tracker.Snapshot().Hops);
        Assert.Null(tracker.GetSamples(1));

        tracker.Start(Target, 0);
        Assert.Throws<InvalidOperationException>(() => tracker.Start(Target, 0));
    }

    [Fact]
    public async Task Real_loop_runs_rounds_until_stopped()
    {
        var net = new FakeTtlNetwork(Target, "192.168.1.1");
        var rounds = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        await using var tracker = new PathTracker(new PathOptions { RoundIntervalMs = 20 }, net, timeProvider: TimeProvider.System);
        tracker.RoundCompleted += (_, e) => { if (Interlocked.Increment(ref count) == 3) rounds.TrySetResult(); };

        tracker.Start(Target, TimeProvider.System.GetTimestamp());
        await rounds.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(PathState.Tracking, tracker.State);

        tracker.Pause();
        await Task.Delay(50);
        var paused = net.Calls;
        await Task.Delay(100);
        Assert.Equal(paused, net.Calls);
        tracker.Resume();

        await tracker.StopAsync();
        var stopped = net.Calls;
        await Task.Delay(100);
        Assert.Equal(stopped, net.Calls);
        Assert.Equal(PathState.Stopped, tracker.State);
    }
}

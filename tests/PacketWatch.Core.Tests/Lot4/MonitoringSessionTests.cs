using System.Net;
using Microsoft.Extensions.Time.Testing;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Tests.Lot4;

public class MonitoringSessionTests
{
    private readonly FakeScheduler _scheduler = new();
    private readonly FakeDestinationResolver _resolver = new();
    private readonly FakeRouteResolver _routes = new();
    private readonly FakeNetworkMonitor _monitor = new();
    private readonly FakePingSender _sender = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 10, 22, 8, 15, 32, TimeSpan.FromHours(2)));
    private readonly List<SessionStateChangedEventArgs> _states = [];
    private readonly List<ProbeResultEventArgs> _results = [];
    private readonly List<SessionMarkerEventArgs> _markers = [];
    private readonly List<string> _errors = [];

    private MonitoringSession Create(string destination = "srv.local", ProbeOptions? probe = null, AddressFamilyPreference family = AddressFamilyPreference.Any)
    {
        var options = new SessionOptions(destination) { Probe = probe ?? new ProbeOptions(), Family = family };
        var session = new MonitoringSession(options, new SessionComponents(
            _resolver, _routes, new FakeClassifier(), _scheduler, _monitor,
            new ResultStore(), new StatisticsAccumulator(), new StabilityTracker(), _time, _sender));
        session.StateChanged += (_, e) => _states.Add(e);
        session.ResultAvailable += (_, e) => _results.Add(e);
        session.MarkerAdded += (_, e) => _markers.Add(e);
        session.ErrorOccurred += (_, e) => _errors.Add(e.Message);
        return session;
    }

    private async Task<MonitoringSession> Started()
    {
        var session = Create();
        Assert.Equal(StartError.None, await session.StartAsync());
        return session;
    }

    // ------------------------------------------------------------------ Démarrage

    [Fact]
    public async Task Start_resolves_routes_and_runs()
    {
        var session = Create(" srv.local ", family: AddressFamilyPreference.IPv6Only);

        Assert.Equal(StartError.None, await session.StartAsync());

        Assert.Equal(SessionState.Running, session.State);
        Assert.Equal([SessionState.Starting, SessionState.Running], _states.Select(s => s.Current));
        Assert.Equal("srv.local", _resolver.LastInput);
        Assert.Equal(AddressFamilyPreference.IPv6Only, _resolver.LastFamily);
        var info = session.Info!;
        Assert.Equal(" srv.local ", info.Destination);
        Assert.Equal(IPAddress.Parse("192.168.1.1"), info.TargetAddress);
        Assert.Same(ThresholdProfile.Lan, info.Profile);
        Assert.Equal(_time.GetLocalNow(), info.StartedAt);
        Assert.Equal(Routes.Ethernet, info.Route);
        Assert.Equal(info.TargetAddress, _scheduler.Target);
        Assert.Same(session.Options.Probe, _scheduler.Options);
        Assert.True(_monitor.HasSubscribers);
    }

    [Fact]
    public async Task Start_without_route_still_runs()
    {
        _routes.Route = null;
        var session = Create();
        Assert.Equal(StartError.None, await session.StartAsync());
        Assert.Null(session.Info!.Route);
        Assert.Equal(SessionState.Running, session.State);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Empty_destination_is_refused_without_resolving(string destination)
    {
        var session = Create(destination);
        Assert.Equal(StartError.EmptyDestination, await session.StartAsync());
        Assert.Equal(SessionState.Idle, session.State);
        Assert.Equal(0, _resolver.Calls);
        Assert.Null(session.Info);
    }

    [Theory]
    [InlineData(ResolutionError.Empty, StartError.EmptyDestination)]
    [InlineData(ResolutionError.InvalidInput, StartError.InvalidDestination)]
    [InlineData(ResolutionError.NotFound, StartError.ResolutionFailed)]
    [InlineData(ResolutionError.Failed, StartError.ResolutionFailed)]
    [InlineData(ResolutionError.NoAddressForFamily, StartError.NoAddressForFamily)]
    public async Task Resolution_errors_are_mapped(ResolutionError error, StartError expected)
    {
        _resolver.Result = ResolutionResult.Fail(error);
        var session = Create();

        Assert.Equal(expected, await session.StartAsync());
        Assert.Equal(SessionState.Idle, session.State);
        Assert.Equal([SessionState.Starting, SessionState.Idle], _states.Select(s => s.Current));
        Assert.Null(_scheduler.Target);
        Assert.False(_monitor.HasSubscribers);
    }

    [Theory]
    [InlineData(150, 1000, 32)]
    [InlineData(200, 0, 32)]
    [InlineData(200, 60_001, 32)]
    [InlineData(200, 1000, -1)]
    [InlineData(200, 1000, 65_501)]
    public async Task Invalid_options_are_refused(int interval, int timeout, int size)
    {
        var session = Create(probe: new ProbeOptions { IntervalMs = interval, TimeoutMs = timeout, PacketSize = size });
        Assert.Equal(StartError.InvalidOptions, await session.StartAsync());
        Assert.Equal(SessionState.Idle, session.State);
        Assert.Equal(0, _resolver.Calls);
    }

    [Fact]
    public async Task Caller_cancellation_returns_cancelled()
    {
        _resolver.Gate = new TaskCompletionSource();
        var session = Create();
        using var cts = new CancellationTokenSource();

        var start = session.StartAsync(cts.Token);
        Assert.Equal(SessionState.Starting, session.State);
        cts.Cancel();

        Assert.Equal(StartError.Cancelled, await start);
        Assert.Equal(SessionState.Idle, session.State);
    }

    [Fact]
    public async Task Stop_during_start_cancels_and_stops()
    {
        _resolver.Gate = new TaskCompletionSource();
        var session = Create();

        var start = session.StartAsync();
        await session.StopAsync();

        Assert.Equal(StartError.Cancelled, await start);
        Assert.Equal(SessionState.Stopped, session.State);
        Assert.Null(_scheduler.Target);
    }

    [Fact]
    public async Task Second_start_is_refused()
    {
        var session = await Started();
        Assert.Equal(StartError.InvalidState, await session.StartAsync());
        await session.StopAsync();
        Assert.Equal(StartError.InvalidState, await session.StartAsync());
    }

    [Fact]
    public async Task Scheduler_start_failure_is_reported_and_session_stays_idle()
    {
        _scheduler.StartThrows = new InvalidOperationException("boom");
        var session = Create();

        Assert.Equal(StartError.InvalidState, await session.StartAsync());
        Assert.Equal(SessionState.Idle, session.State);
        Assert.Null(session.Info);
        Assert.Single(_errors);
        Assert.False(_scheduler.HasSubscribers);
    }

    // ------------------------------------------------------------------ Résultats

    [Fact]
    public async Task Results_flow_into_store_statistics_and_events()
    {
        var session = await Started();

        var s0 = _scheduler.Send(0);
        var s1 = _scheduler.Send(200);
        _scheduler.Complete(s1, 200, ProbeStatus.Success, 60); // LAN : ≥ 50 → mauvais
        _scheduler.Complete(s0, 0, ProbeStatus.Success, 3);

        Assert.Equal(2, session.Results.Count);
        Assert.Equal((ushort)3, session.Results[0].RttMs);
        Assert.Equal(ProbeStatus.Success, session.Results[1].Status);

        Assert.Equal(
            [SignalLevel.Pending, SignalLevel.Pending, SignalLevel.Bad, SignalLevel.Good],
            _results.Select(r => r.Level));
        var last = _results[^1];
        Assert.Equal(2, last.Statistics.Received);
        Assert.Equal(StabilityState.MinorInstability, last.Stability);
        Assert.Equal(last.Statistics, session.Statistics);
        Assert.Equal(StabilityState.MinorInstability, session.Stability);
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task Pending_event_carries_sent_count()
    {
        var session = await Started();
        _scheduler.Send(0);
        Assert.Equal(1, _results[0].Statistics.Sent);
        Assert.Equal(0, _results[0].Statistics.Completed);
        Assert.Equal(StabilityState.Unknown, _results[0].Stability);
    }

    [Fact]
    public async Task Failure_is_lost_and_outage_is_detected()
    {
        var session = await Started();
        for (var i = 0; i < 5; i++)
        {
            var seq = _scheduler.Send(i * 200);
            _scheduler.Complete(seq, i * 200, ProbeStatus.Timeout);
        }

        Assert.All(_results.Where(r => r.Result.Status != ProbeStatus.Pending), r => Assert.Equal(SignalLevel.Lost, r.Level));
        Assert.Equal(StabilityState.Outage, session.Stability);
        Assert.Equal(5, session.Statistics.WorstLossStreak);
    }

    [Fact]
    public async Task Subscriber_exception_is_reported_and_flow_continues()
    {
        var session = await Started();
        var calls = 0;
        session.ResultAvailable += (_, _) => { if (++calls == 1) throw new InvalidOperationException("abonné"); };

        _scheduler.Send(0);
        _scheduler.Send(200);

        Assert.Single(_errors);
        Assert.Equal(2, session.Results.Count);
        Assert.Equal(2, calls);
    }

    // ------------------------------------------------------------------ Pause / reprise

    [Fact]
    public async Task Pause_and_resume_add_markers_at_sequence_position()
    {
        var session = await Started();
        _scheduler.Send(0);
        _scheduler.Send(200);
        _time.Advance(TimeSpan.FromMilliseconds(500));

        session.Pause();
        Assert.Equal(SessionState.Paused, session.State);
        Assert.Equal(1, _scheduler.PauseCalls);

        _time.Advance(TimeSpan.FromSeconds(2));
        session.Resume();
        Assert.Equal(SessionState.Running, session.State);
        Assert.Equal(1, _scheduler.ResumeCalls);

        var markers = session.GetMarkers();
        Assert.Equal(
            [new SessionMarker(2, 500, MarkerKind.Paused), new SessionMarker(2, 2500, MarkerKind.Resumed)],
            markers);
        Assert.Equal(markers, _markers.Select(m => m.Marker));
        Assert.Equal(
            [SessionState.Starting, SessionState.Running, SessionState.Paused, SessionState.Running],
            _states.Select(s => s.Current));
    }

    [Fact]
    public async Task Pause_resume_are_no_ops_in_wrong_state()
    {
        var idle = Create();
        idle.Pause();
        idle.Resume();
        Assert.Equal(SessionState.Idle, idle.State);

        var session = await Started();
        session.Resume(); // pas en pause
        session.Pause();
        session.Pause(); // déjà en pause
        Assert.Equal(1, _scheduler.PauseCalls);
        Assert.Equal(0, _scheduler.ResumeCalls);
        Assert.Single(session.GetMarkers());
    }

    [Fact]
    public async Task Markers_returns_a_copy()
    {
        var session = await Started();
        var before = session.GetMarkers();
        session.Pause();
        Assert.Empty(before);
        Assert.Single(session.GetMarkers());
    }

    // ------------------------------------------------------------------ Arrêt

    [Fact]
    public async Task Stop_waits_for_scheduler_and_is_idempotent()
    {
        var session = await Started();
        _scheduler.BlockStop = true;
        var seq = _scheduler.Send(0);

        var stop1 = session.StopAsync();
        var stop2 = session.StopAsync();
        Assert.Same(stop1, stop2);
        Assert.False(stop1.IsCompleted);
        Assert.False(_monitor.HasSubscribers);

        session.Pause(); // ignoré pendant l'arrêt
        Assert.Equal(0, _scheduler.PauseCalls);

        _scheduler.Complete(seq, 0, ProbeStatus.Success, 4); // ping en vol qui termine pendant l'arrêt
        _scheduler.StopGate.SetResult();
        await stop1;

        Assert.Equal(SessionState.Stopped, session.State);
        Assert.Equal(1, _scheduler.StopCalls);
        Assert.Equal(1, session.Statistics.Received);
        Assert.Same(stop1, session.StopAsync());
    }

    [Fact]
    public async Task Stop_from_paused_works()
    {
        var session = await Started();
        session.Pause();
        await session.StopAsync();
        Assert.Equal(SessionState.Stopped, session.State);
        Assert.Equal(SessionState.Paused, _states[^1].Previous);
    }

    [Fact]
    public async Task Stop_from_idle_marks_stopped()
    {
        var session = Create();
        await session.StopAsync();
        Assert.Equal(SessionState.Stopped, session.State);
        Assert.Equal(StartError.InvalidState, await session.StartAsync());
    }

    // ------------------------------------------------------------------ Changements réseau

    [Fact]
    public async Task Route_change_adds_marker_and_updates_info()
    {
        var session = await Started();
        _scheduler.Send(0);
        _routes.Route = Routes.Vpn;
        _time.Advance(TimeSpan.FromMilliseconds(300));

        _monitor.Raise();

        var marker = Assert.Single(session.GetMarkers());
        Assert.Equal(new SessionMarker(1, 300, MarkerKind.RouteChanged, Routes.Vpn), marker);
        Assert.Equal(Routes.Vpn, session.Info!.Route);
        Assert.Equal(Routes.Vpn, _markers[0].Info.Route);
    }

    [Fact]
    public async Task Network_lost_then_restored()
    {
        var session = await Started();
        _routes.Route = null;
        _monitor.Raise();
        _routes.Route = Routes.Ethernet;
        _monitor.Raise();

        Assert.Equal(
            [MarkerKind.NetworkLost, MarkerKind.NetworkRestored],
            session.GetMarkers().Select(m => m.Kind));
        Assert.Null(session.GetMarkers()[0].Route);
        Assert.Equal(Routes.Ethernet, session.GetMarkers()[1].Route);
        Assert.Equal(Routes.Ethernet, session.Info!.Route);
    }

    [Fact]
    public async Task Unchanged_route_adds_no_marker()
    {
        var session = await Started();
        _routes.Route = Routes.Ethernet with { InterfaceDescription = "Autre pilote" };
        _monitor.Raise();

        Assert.Empty(session.GetMarkers());
        Assert.Equal("Autre pilote", session.Info!.Route!.InterfaceDescription);
    }

    [Fact]
    public async Task Network_change_is_tracked_while_paused()
    {
        var session = await Started();
        session.Pause();
        _routes.Route = Routes.Vpn;
        _monitor.Raise();
        Assert.Equal([MarkerKind.Paused, MarkerKind.RouteChanged], session.GetMarkers().Select(m => m.Kind));
        Assert.Equal(SessionState.Paused, session.State);
    }

    [Fact]
    public async Task Network_unavailable_result_triggers_throttled_route_check()
    {
        var session = await Started();
        var callsAfterStart = _routes.Calls;
        _routes.Route = null;

        var s0 = _scheduler.Send(0);
        _scheduler.Complete(s0, 0, ProbeStatus.NetworkUnavailable);
        Assert.Equal(callsAfterStart + 1, _routes.Calls);
        Assert.Equal(MarkerKind.NetworkLost, Assert.Single(session.GetMarkers()).Kind);

        // Route désormais nulle : plus de revérification à chaque échec.
        var s1 = _scheduler.Send(2000);
        _scheduler.Complete(s1, 2000, ProbeStatus.NetworkUnavailable);
        Assert.Equal(callsAfterStart + 1, _routes.Calls);
    }

    [Fact]
    public async Task Network_unavailable_recheck_is_throttled_when_route_persists()
    {
        var session = await Started();
        var callsAfterStart = _routes.Calls;

        for (var i = 0; i < 10; i++) // 10 échecs sur 1 s
        {
            var seq = _scheduler.Send(i * 100);
            _scheduler.Complete(seq, i * 100, ProbeStatus.NetworkUnavailable);
        }

        Assert.Equal(callsAfterStart + 1, _routes.Calls);
        Assert.Empty(session.GetMarkers());
    }

    // ------------------------------------------------------------------ Sauvegarde

    [Fact]
    public async Task IsSaved_tracks_modifications()
    {
        var session = await Started();
        Assert.True(session.IsSaved); // rien à perdre

        var seq = _scheduler.Send(0);
        Assert.False(session.IsSaved);
        session.MarkSaved();
        Assert.True(session.IsSaved);

        _scheduler.Complete(seq, 0, ProbeStatus.Success, 2);
        Assert.False(session.IsSaved);
        session.MarkSaved();
        session.Pause();
        Assert.False(session.IsSaved);
    }

    // ------------------------------------------------------------------ Libération

    [Fact]
    public async Task Dispose_releases_owned_resources_and_silences_events()
    {
        var session = await Started();
        await session.DisposeAsync();

        Assert.True(_scheduler.Disposed);
        Assert.True(_sender.Disposed);
        Assert.True(_monitor.Disposed);
        Assert.False(_monitor.HasSubscribers);
        Assert.False(_scheduler.HasSubscribers);
        Assert.Equal(SessionState.Stopped, session.State);
        Assert.Equal(StartError.InvalidState, await session.StartAsync());

        await session.DisposeAsync(); // idempotent
    }

    [Fact]
    public async Task Dispose_during_start_returns_cancelled()
    {
        _resolver.Gate = new TaskCompletionSource();
        var session = Create();
        var start = session.StartAsync();

        await session.DisposeAsync();

        Assert.Equal(StartError.Cancelled, await start);
        Assert.Null(_scheduler.Target);
    }

    [Fact]
    public async Task Dispose_while_stopping_completes_stop()
    {
        var session = await Started();
        _scheduler.BlockStop = true;
        var stop = session.StopAsync();

        await session.DisposeAsync(); // annule les pings en vol (débloque StopAsync)
        await stop;
        Assert.Equal(SessionState.Stopped, session.State);
    }
}

public class MonitoringSessionFactoryTests
{
    [Fact]
    public async Task Create_builds_independent_sessions_and_owns_per_session_resources()
    {
        var senders = new List<FakePingSender>();
        var schedulers = new List<FakeScheduler>();
        var monitors = new List<FakeNetworkMonitor>();
        IPingSender? passedToScheduler = null;

        var factory = new MonitoringSessionFactory(
            new FakeDestinationResolver(),
            new FakeRouteResolver(),
            new FakeClassifier(),
            () => { var s = new FakePingSender(); senders.Add(s); return s; },
            sender => { passedToScheduler = sender; var s = new FakeScheduler(); schedulers.Add(s); return s; },
            () => { var m = new FakeNetworkMonitor(); monitors.Add(m); return m; });

        var a = factory.Create(new SessionOptions("a"));
        var b = factory.Create(new SessionOptions("b"));

        Assert.NotSame(a.Results, b.Results);
        Assert.Equal(2, senders.Count);
        Assert.Same(senders[1], passedToScheduler);
        Assert.Equal("a", a.Options.Destination);

        Assert.Equal(StartError.None, await a.StartAsync());
        schedulers[0].Send(0);
        Assert.Equal(1, a.Results.Count);
        Assert.Equal(0, b.Results.Count);

        await a.DisposeAsync();
        Assert.True(senders[0].Disposed);
        Assert.True(monitors[0].Disposed);
        Assert.False(senders[1].Disposed);
        await b.DisposeAsync();
    }

    [Fact]
    public void Create_releases_partial_resources_on_failure()
    {
        var sender = new FakePingSender();
        var factory = new MonitoringSessionFactory(
            new FakeDestinationResolver(), new FakeRouteResolver(), new FakeClassifier(),
            () => sender,
            _ => throw new InvalidOperationException("planificateur"));

        Assert.Throws<InvalidOperationException>(() => factory.Create(new SessionOptions("x")));
        Assert.True(sender.Disposed);
    }

    [Fact]
    public async Task Monitor_is_optional()
    {
        var scheduler = new FakeScheduler();
        var factory = new MonitoringSessionFactory(
            new FakeDestinationResolver(), new FakeRouteResolver(), new FakeClassifier(),
            () => new FakePingSender(), _ => scheduler);

        await using var session = factory.Create(new SessionOptions("x"));
        Assert.Equal(StartError.None, await session.StartAsync());
    }
}

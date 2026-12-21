using System.Net;
using Microsoft.Extensions.Time.Testing;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;
using PacketWatch.Core.Tests.Lot4;

namespace PacketWatch.Core.Tests.NetworkPath;

/// <summary>Intégration du relevé du chemin au cycle de vie de la session (lot 13).</summary>
public class SessionPathTests
{
    private readonly FakeScheduler _scheduler = new();
    private readonly FakeDestinationResolver _resolver = new();
    private readonly FakeRouteResolver _routes = new();
    private readonly FakeNetworkMonitor _monitor = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 10, 24, 14, 0, 0, TimeSpan.FromHours(2)));
    private readonly FakePathTracker _path = new();
    private readonly List<SessionMarkerEventArgs> _markers = [];
    private readonly List<string> _errors = [];
    private PathOptions? _factoryOptions;
    private int _factoryCalls;

    private MonitoringSession Create(PathOptions? path = null, Func<PathOptions, IPathTracker>? factory = null)
    {
        var options = new SessionOptions("srv.local") { Path = path ?? new PathOptions() };
        var session = new MonitoringSession(options, new SessionComponents(
            _resolver, _routes, new FakeClassifier(), _scheduler, _monitor,
            new ResultStore(), new StatisticsAccumulator(), new StabilityTracker(), _time, new FakePingSender(),
            factory ?? (o => { _factoryCalls++; _factoryOptions = o; return _path; })));
        session.MarkerAdded += (_, e) => _markers.Add(e);
        session.ErrorOccurred += (_, e) => _errors.Add(e.Message);
        return session;
    }

    private async Task<MonitoringSession> Started(PathOptions? path = null)
    {
        var session = Create(path);
        Assert.Equal(StartError.None, await session.StartAsync());
        return session;
    }

    [Fact]
    public async Task Path_is_created_at_start_with_session_target_and_clock()
    {
        var session = Create();
        Assert.Null(session.Path);

        var clock = _time.GetTimestamp();
        Assert.Equal(StartError.None, await session.StartAsync());

        Assert.Same(_path, session.Path);
        Assert.Same(session.Options.Path, _factoryOptions);
        Assert.Equal(1, _path.StartCalls);
        Assert.Equal(IPAddress.Parse("192.168.1.1"), _path.Target);
        Assert.Equal(clock, _path.ClockStart);
        Assert.True(_path.HasPathChangedSubscribers);
    }

    [Fact]
    public async Task No_path_option_disables_tracking()
    {
        var session = await Started(new PathOptions { Enabled = false });
        Assert.Null(session.Path);
        Assert.Equal(0, _factoryCalls);
    }

    [Fact]
    public async Task Failed_start_creates_no_path()
    {
        _resolver.Result = PacketWatch.Core.Probing.ResolutionResult.Fail(PacketWatch.Core.Probing.ResolutionError.NotFound);
        var session = Create();
        Assert.Equal(StartError.ResolutionFailed, await session.StartAsync());
        Assert.Null(session.Path);
        Assert.Equal(0, _factoryCalls);
    }

    [Fact]
    public async Task Factory_failure_does_not_prevent_the_test()
    {
        var session = Create(factory: _ => throw new InvalidOperationException("boom"));
        Assert.Equal(StartError.None, await session.StartAsync());
        Assert.Equal(SessionState.Running, session.State);
        Assert.Null(session.Path);
        Assert.Single(_errors);
    }

    [Fact]
    public async Task Pause_resume_stop_and_dispose_follow_the_session()
    {
        var session = await Started();

        session.Pause();
        Assert.Equal((1, PathState.Paused), (_path.PauseCalls, _path.State));
        session.Pause(); // sans effet hors Running
        Assert.Equal(1, _path.PauseCalls);

        session.Resume();
        Assert.Equal(1, _path.ResumeCalls);

        await session.StopAsync();
        Assert.Equal(1, _path.StopCalls);
        Assert.False(_path.Disposed);

        await session.DisposeAsync();
        Assert.True(_path.Disposed);
        Assert.False(_path.HasPathChangedSubscribers);
    }

    [Fact]
    public async Task Path_change_becomes_a_marker_before_next_sequence()
    {
        var session = await Started();
        _scheduler.Send(0);
        _scheduler.Send(200);
        _time.Advance(TimeSpan.FromSeconds(3));
        var change = new PathChange(5, IPAddress.Parse("80.0.0.1"), IPAddress.Parse("80.0.0.2"));

        _path.RaisePathChanged(change, 2900);

        var marker = Assert.Single(session.GetMarkers());
        Assert.Equal(MarkerKind.PathChanged, marker.Kind);
        Assert.Equal(2, marker.BeforeSequence);
        Assert.Equal(3000, marker.OffsetMs);
        Assert.Same(change, marker.PathChange);
        Assert.Null(marker.Route);
        Assert.Same(marker, Assert.Single(_markers).Marker);
        Assert.False(session.IsSaved);
    }

    [Fact]
    public async Task Path_change_after_stop_is_ignored()
    {
        var session = await Started();
        await session.StopAsync();
        _path.RaisePathChanged(new PathChange(1, null, IPAddress.Parse("10.0.0.1")), 0);
        Assert.Empty(session.GetMarkers());
    }

    [Fact]
    public async Task Route_change_and_network_restored_trigger_rediscovery()
    {
        var session = await Started();

        _routes.Route = Routes.Vpn;
        _monitor.Raise();
        Assert.Equal(1, _path.RediscoverCalls);

        _routes.Route = null;
        _monitor.Raise();
        Assert.Equal(1, _path.RediscoverCalls); // réseau perdu : le relevé le constate lui-même

        _routes.Route = Routes.Ethernet;
        _monitor.Raise();
        Assert.Equal(2, _path.RediscoverCalls);

        _monitor.Raise(); // route inchangée
        Assert.Equal(2, _path.RediscoverCalls);
        Assert.Equal([MarkerKind.RouteChanged, MarkerKind.NetworkLost, MarkerKind.NetworkRestored], session.GetMarkers().Select(m => m.Kind));
    }

    [Fact]
    public async Task Public_factory_passes_session_clock_to_path_factory()
    {
        TimeProvider? passed = null;
        var factory = new MonitoringSessionFactory(
            _resolver, _routes, new FakeClassifier(), () => new FakePingSender(), _ => _scheduler,
            timeProvider: _time,
            pathTrackerFactory: (o, t) => { passed = t; return _path; });

        await using var session = factory.Create(new SessionOptions("srv.local"));
        Assert.Equal(StartError.None, await session.StartAsync());

        Assert.Same(_path, session.Path);
        Assert.Same(_time, passed);
    }

    [Fact]
    public async Task Default_factory_wires_a_real_path_tracker()
    {
        await using var session = MonitoringSessionFactoryDefaults.Create().Create(new SessionOptions("127.0.0.1"));
        Assert.Equal(StartError.None, await session.StartAsync());
        Assert.IsType<PathTracker>(session.Path);
        await session.StopAsync();
        Assert.Equal(PathState.Stopped, session.Path!.State);
    }
}

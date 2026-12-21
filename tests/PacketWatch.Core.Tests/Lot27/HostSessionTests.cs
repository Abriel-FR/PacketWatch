using System.Net;
using PacketWatch.App;
using PacketWatch.Core.Export;
using PacketWatch.Core.Host;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;
using PacketWatch.Core.Tests.Lot4;

namespace PacketWatch.Core.Tests.Lot27;

/// <summary>Câblage du relevé du poste dans la session (lot 27) : acquisition, marquages, carte suivie, libération, <c>--no-host</c>.</summary>
public class HostSessionTests
{
    private readonly HostBench _b = new();
    private readonly FakeScheduler _scheduler = new();
    private readonly FakeRouteResolver _routes = new() { Route = Routes.Ethernet };
    private readonly FakeNetworkMonitor _monitor = new();
    private readonly List<SessionMarker> _markers = [];
    private readonly HostMonitorRegistry _registry;

    public HostSessionTests()
    {
        _registry = _b.Registry();
        _b.Cards.RouteCards["Ethernet"] = HostBench.Eth;
        _b.Cards.Set(HostBench.Ethernet() with { Id = "{VPN}", Name = "VPN", Kind = InterfaceKind.Vpn });
        _b.Cards.Set(HostBench.Ethernet());
        _b.Cards.RouteCards["VPN"] = "{VPN}";
    }

    private MonitoringSession Create(HostOptions? host = null, SourceInterface? card = null, IHostMonitorRegistry? registry = null,
                                     bool withRegistry = true)
    {
        var options = new SessionOptions("8.8.8.8") { Host = host ?? new HostOptions(), SourceInterface = card };
        var session = new MonitoringSession(options, new SessionComponents(
            new FakeDestinationResolver { Result = ResolutionResult.Ok(IPAddress.Parse("8.8.8.8")) },
            _routes, new FakeClassifier(), _scheduler, _monitor,
            new ResultStore(), new StatisticsAccumulator(), new StabilityTracker(), _b.Time, new FakePingSender(),
            null,
            card is null ? PingSenderChoice.DotNet : PingSenderChoice.Native,
            card is null ? null : new SourceBinding(),
            card is null ? null : new Lot25.FakeInterfaceRoutes(),
            withRegistry ? registry ?? _registry : null));
        session.MarkerAdded += (_, e) => _markers.Add(e.Marker);
        return session;
    }

    private HostCardPoller Poller => _registry.Find(HostBench.Eth)!;

    [Fact]
    public async Task Start_acquires_the_route_card()
    {
        await using var session = Create();
        Assert.Null(session.Host);
        Assert.Equal(StartError.None, await session.StartAsync());
        Assert.NotNull(session.Host);
        Assert.Equal(HostBench.Eth, session.Host!.InterfaceId);
        Assert.Equal("Ethernet", session.Host.Current!.InterfaceName);
        Assert.Equal(1, _registry.ActiveCount);
    }

    [Fact]
    public async Task Host_event_becomes_a_marker_at_its_own_offset()
    {
        await using var session = Create();
        await session.StartAsync();
        _scheduler.Send(0);
        _scheduler.Send(200);

        _b.Time.Advance(TimeSpan.FromSeconds(3));
        _b.Cards.Set(HostBench.Down());
        Poller.Poll();

        var m = Assert.Single(_markers);
        Assert.Equal(MarkerKind.HostEvent, m.Kind);
        Assert.Equal(HostEventKind.LinkDown, m.HostEvent!.Kind);
        Assert.Equal(3000, m.OffsetMs);
        Assert.Equal(2, m.BeforeSequence);
        Assert.Equal("Lien coupé", MarkerLabels.For(m));
    }

    [Fact]
    public async Task Delayed_event_is_placed_at_its_timestamp()
    {
        await using var session = Create();
        await session.StartAsync();
        _b.Time.Advance(TimeSpan.FromSeconds(1));
        _b.Cards.Set(HostBench.Down());
        Poller.Poll();
        _b.Time.Advance(TimeSpan.FromSeconds(4));
        _b.Cards.Set(HostBench.Ethernet());
        Poller.Poll();                                  // retour à 5 s…
        _b.Time.Advance(TimeSpan.FromSeconds(2));
        Poller.Poll();                                  // …confirmé à 7 s

        Assert.Equal([1000, 5000], _markers.Select(m => m.OffsetMs));
        Assert.Equal("Lien rétabli après 4 s · 1 Gb/s", MarkerLabels.For(_markers[1]));
        Assert.Equal(TimeSpan.FromSeconds(4), session.Host!.GetEvents(DateTimeOffset.MinValue)[0].Duration);
    }

    [Fact]
    public async Task Route_change_moves_the_poll_and_marks_the_vpn()
    {
        await using var session = Create();
        await session.StartAsync();
        _routes.Route = Routes.Vpn;
        _monitor.Raise();

        Assert.Equal("{VPN}", session.Host!.InterfaceId);
        Assert.True(session.Host.Current!.VpnActive);
        Assert.Contains(_markers, m => m.Kind == MarkerKind.RouteChanged);
        var host = Assert.Single(_markers, m => m.Kind == MarkerKind.HostEvent);
        Assert.Equal(HostEventKind.VpnUp, host.HostEvent!.Kind);
        Assert.Null(_registry.Find(HostBench.Eth));
    }

    [Fact]
    public async Task Imposed_card_is_polled_without_following_the_route()
    {
        var card = new SourceInterface(HostBench.Eth, 13, "Ethernet", "Realtek", InterfaceKind.Ethernet, [IPAddress.Parse("192.168.1.50")]);
        await using var session = Create(card: card);
        Assert.Equal(StartError.None, await session.StartAsync());
        Assert.Equal(HostBench.Eth, session.Host!.InterfaceId);
        Assert.False(((HostMonitor)session.Host).FollowsRoute);
    }

    [Fact]
    public async Task No_host_option_leaves_host_null_and_adds_no_marker()
    {
        await using var session = Create(new HostOptions { Enabled = false });
        await session.StartAsync();
        Assert.Null(session.Host);
        Assert.Equal(0, _registry.ActiveCount);
        Assert.Equal(0, _b.Cards.Reads);
        Assert.Empty(_markers);
    }

    [Fact]
    public async Task Missing_registry_leaves_host_null()
    {
        await using var session = Create(withRegistry: false);
        await session.StartAsync();
        Assert.Null(session.Host);
    }

    [Fact]
    public async Task Dispose_releases_the_shared_poll()
    {
        var session = Create();
        await session.StartAsync();
        await session.StopAsync();
        Assert.Equal(1, _registry.ActiveCount);   // libéré au Dispose, pas à l'arrêt
        await session.DisposeAsync();
        Assert.Equal(0, _registry.ActiveCount);
    }

    [Fact]
    public async Task Events_after_stop_add_no_marker()
    {
        await using var session = Create();
        await session.StartAsync();
        await session.StopAsync();
        _b.Time.Advance(TimeSpan.FromSeconds(1));
        _b.Cards.Set(HostBench.Down());
        Poller.Poll();
        Assert.Empty(_markers);
    }

    [Fact]
    public async Task Two_sessions_on_the_same_card_share_one_poll()
    {
        await using var a = Create();
        await using var b = Create();
        await a.StartAsync();
        await b.StartAsync();
        Assert.Equal(1, _registry.ActiveCount);
        Assert.Equal(1, _b.Cards.Reads);

        _b.Time.Advance(TimeSpan.FromSeconds(1));
        _b.Cards.Set(HostBench.Ethernet(speed: 100_000_000));
        Poller.Poll();
        Assert.Equal(2, _markers.Count(m => m.Kind == MarkerKind.HostEvent));

        await a.DisposeAsync();
        Assert.Equal(1, _registry.ActiveCount);
    }

    [Fact]
    public async Task Paused_session_still_records_host_markers()
    {
        await using var session = Create();
        await session.StartAsync();
        session.Pause();
        _b.Time.Advance(TimeSpan.FromSeconds(1));
        _b.Cards.Set(HostBench.Down());
        Poller.Poll();
        Assert.Contains(_markers, m => m.Kind == MarkerKind.HostEvent);
    }

    [Fact]
    public async Task Throwing_registry_does_not_prevent_the_test()
    {
        await using var session = Create(registry: new ThrowingRegistry());
        Assert.Equal(StartError.None, await session.StartAsync());
        Assert.Equal(SessionState.Running, session.State);
        Assert.Equal(string.Empty, session.Host!.InterfaceId);
    }

    [Fact]
    public async Task Correlation_over_a_session_links_the_losses()
    {
        await using var session = Create();
        await session.StartAsync();
        for (var i = 0; i < 50; i++) { var s = _scheduler.Send(i * 200); _scheduler.Complete(s, i * 200, ProbeStatus.Success, 5); }

        _b.Steps(Poller, 9);                 // relevé toutes les secondes (pas de trou d'horloge)
        _b.Cards.Set(HostBench.Down());
        _b.Step(Poller);
        for (var i = 50; i < 60; i++) { var s = _scheduler.Send(i * 200); _scheduler.Complete(s, i * 200, ProbeStatus.NetworkUnavailable); }

        var c = HostCorrelator.Instance.Correlate(session.Results, session.Results.Count,
            session.Host!.GetEvents(session.Info!.StartedAt), session.Info.StartedAt, session.Options.Host);
        Assert.True(Assert.Single(c.Series).IsLinked);
        Assert.Equal(HostEventKind.LinkDown, c.Series[0].Cause!.Kind);
    }

    [Fact]
    public void Factory_passes_the_registry_and_defaults_wire_it()
    {
        var factory = new MonitoringSessionFactory(
            new FakeDestinationResolver(), _routes, new FakeClassifier(), () => new FakePingSender(), _ => new FakeScheduler(),
            hostMonitors: _registry);
        Assert.Same(_registry, factory.HostMonitors);
        Assert.Same(MonitoringSessionFactoryDefaults.HostMonitors, MonitoringSessionFactoryDefaults.Create().HostMonitors);
    }

    [Fact]
    public void Command_line_no_host_is_parsed_and_documented()
    {
        Assert.True(CommandLineOptions.Parse(["8.8.8.8", "--no-host"]).NoHost);
        Assert.False(CommandLineOptions.Parse(["8.8.8.8"]).NoHost);
        Assert.False(CommandLineOptions.Default.NoHost);
        Assert.Empty(CommandLineOptions.Parse(["--no-host"]).Warnings);
        Assert.Contains("--no-host", CommandLineOptions.Usage, StringComparison.Ordinal);
    }

    private sealed class ThrowingRegistry : IHostMonitorRegistry
    {
        public IHostMonitor Acquire(string interfaceId, HostOptions options) => throw new InvalidOperationException("boum");
    }
}

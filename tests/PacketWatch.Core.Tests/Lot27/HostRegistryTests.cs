using System.Net;
using PacketWatch.Core.Host;
using PacketWatch.Core.Routing;

namespace PacketWatch.Core.Tests.Lot27;

/// <summary>Relevé partagé par carte (compté par référence), minuterie, <c>NetworkChange</c>, vue de session (carte suivie, VPN).</summary>
public class HostRegistryTests
{
    private readonly HostBench _b = new();

    private static readonly RouteInfo EthRoute = new(IPAddress.Parse("192.168.1.50"), "Ethernet", "Realtek", InterfaceKind.Ethernet);
    private static readonly RouteInfo WifiRoute = new(IPAddress.Parse("192.168.1.30"), "Wi-Fi", "Intel AX", InterfaceKind.WiFi);
    private static readonly RouteInfo VpnRoute = new(IPAddress.Parse("10.99.0.12"), "WireGuard", "WireGuard Tunnel", InterfaceKind.Vpn);

    [Fact]
    public void Two_acquisitions_of_the_same_card_share_one_poller()
    {
        var registry = _b.Registry();
        using var a = registry.Acquire(HostBench.Eth, new HostOptions());
        using var b = registry.Acquire(HostBench.Eth.ToLowerInvariant(), new HostOptions());
        Assert.Equal(1, registry.ActiveCount);
        Assert.Equal(1, _b.Cards.Reads);  // un seul premier relevé
        Assert.Same(registry.Find(HostBench.Eth), ((HostMonitorRegistry.Lease)b).Poller);
    }

    [Fact]
    public void Poller_stops_with_the_last_reference()
    {
        var registry = _b.Registry();
        var a = registry.Acquire(HostBench.Eth, new HostOptions());
        var b = registry.Acquire(HostBench.Eth, new HostOptions());
        var poller = registry.Find(HostBench.Eth)!;
        a.Dispose();
        a.Dispose();                         // libération idempotente
        Assert.Equal(1, registry.ActiveCount);
        b.Dispose();
        Assert.Equal(0, registry.ActiveCount);
        var polls = poller.PollCount;
        poller.Poll();
        Assert.Equal(polls, poller.PollCount);

        using var c = registry.Acquire(HostBench.Eth, new HostOptions()); // nouveau relevé
        Assert.NotSame(poller, registry.Find(HostBench.Eth));
    }

    [Fact]
    public void Different_cards_have_their_own_poller()
    {
        _b.Cards.Set(HostBench.WifiCard());
        var registry = _b.Registry();
        using var a = registry.Acquire(HostBench.Eth, new HostOptions());
        using var b = registry.Acquire(HostBench.Wlan, new HostOptions());
        Assert.Equal(2, registry.ActiveCount);
    }

    [Fact]
    public void Events_reach_every_reference_and_stop_after_release()
    {
        var registry = _b.Registry();
        var a = registry.Acquire(HostBench.Eth, new HostOptions());
        using var b = registry.Acquire(HostBench.Eth, new HostOptions());
        int na = 0, nb = 0;
        a.EventRaised += (_, _) => na++;
        b.EventRaised += (_, _) => nb++;

        _b.Cards.Set(HostBench.Ethernet(speed: 100_000_000));
        _b.Time.Advance(TimeSpan.FromSeconds(1));
        registry.Find(HostBench.Eth)!.Poll();
        a.Dispose();
        _b.Cards.Set(HostBench.Ethernet());
        _b.Time.Advance(TimeSpan.FromSeconds(1));
        registry.Find(HostBench.Eth)!.Poll();

        Assert.Equal(1, na);
        Assert.Equal(2, nb);
    }

    [Fact]
    public void Timer_polls_every_second_with_the_fake_clock()
    {
        var registry = _b.Registry(autoPoll: true);
        using var lease = registry.Acquire(HostBench.Eth, new HostOptions());
        var poller = registry.Find(HostBench.Eth)!;
        Assert.Equal(1, poller.PollCount);
        for (var i = 0; i < 5; i++) _b.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(6, poller.PollCount);
    }

    [Fact]
    public void Network_change_triggers_an_immediate_poll()
    {
        var registry = _b.Registry(autoPoll: true);
        using var lease = registry.Acquire(HostBench.Eth, new HostOptions());
        var poller = registry.Find(HostBench.Eth)!;
        _b.Cards.Set(HostBench.Down());
        _b.NetChanges.Single().Raise();
        Assert.Equal(2, poller.PollCount);
        Assert.Equal([HostEventKind.LinkDown], lease.Kinds());

        lease.Dispose();
        Assert.True(_b.NetChanges.Single().Disposed);
    }

    [Fact]
    public void Card_reader_failure_is_not_fatal_for_route_lookup()
    {
        var registry = _b.Registry();
        Assert.Null(registry.FindInterfaceId(EthRoute));
        _b.Cards.RouteCards["Ethernet"] = HostBench.Eth;
        Assert.Equal(HostBench.Eth, registry.FindInterfaceId(EthRoute));
    }

    // ---- Vue de session

    private HostMonitor View(HostMonitorRegistry registry, SourceInterface? card = null) =>
        new(registry, new HostOptions(), registry.FindInterfaceId, _b.Time, card);

    private void MapRoutes()
    {
        _b.Cards.Set(HostBench.WifiCard());
        _b.Cards.Set(HostBench.Ethernet() with { Id = "{VPN}", Name = "WireGuard", Kind = InterfaceKind.Vpn });
        _b.Cards.RouteCards["Ethernet"] = HostBench.Eth;
        _b.Cards.RouteCards["Wi-Fi"] = HostBench.Wlan;
        _b.Cards.RouteCards["WireGuard"] = "{VPN}";
    }

    [Fact]
    public void Automatic_view_follows_the_route_card()
    {
        MapRoutes();
        var registry = _b.Registry();
        using var view = View(registry);
        view.Start(EthRoute);
        Assert.Equal(HostBench.Eth, view.InterfaceId);
        Assert.Equal("Ethernet", view.Current!.InterfaceName);

        view.OnRouteChanged(WifiRoute);
        Assert.Equal(HostBench.Wlan, view.InterfaceId);
        Assert.Equal(1, registry.ActiveCount);          // l'ancienne carte est libérée
        var e = Assert.Single(view.GetEvents(DateTimeOffset.MinValue));
        Assert.Equal(HostEventKind.OutputInterfaceChanged, e.Kind);
        Assert.Equal("Interface de sortie changée : Ethernet → Wi-Fi", HostText.Label(e));
    }

    [Fact]
    public void Vpn_up_and_down_are_reported()
    {
        MapRoutes();
        var registry = _b.Registry();
        using var view = View(registry);
        view.Start(EthRoute);
        view.OnRouteChanged(VpnRoute);
        Assert.True(view.Current!.VpnActive);
        view.OnRouteChanged(EthRoute);
        Assert.False(view.Current!.VpnActive);
        Assert.Equal(["VPN monté : WireGuard", "VPN tombé : WireGuard"],
            view.GetEvents(DateTimeOffset.MinValue).Select(HostText.Label));
        Assert.All(view.GetEvents(DateTimeOffset.MinValue), e => Assert.Equal(HostEventCategory.Vpn, e.Category));
    }

    [Fact]
    public void Lost_route_keeps_the_card_and_same_interface_is_silent()
    {
        MapRoutes();
        var registry = _b.Registry();
        using var view = View(registry);
        view.Start(EthRoute);
        view.OnRouteChanged(null);
        Assert.Equal(HostBench.Eth, view.InterfaceId);
        view.OnRouteChanged(EthRoute with { SourceAddress = IPAddress.Parse("192.168.1.9") });
        Assert.Empty(view.GetEvents(DateTimeOffset.MinValue));
    }

    [Fact]
    public void Automatic_view_without_route_waits_for_one()
    {
        MapRoutes();
        var registry = _b.Registry();
        using var view = View(registry);
        view.Start(null);
        Assert.Equal(string.Empty, view.InterfaceId);
        Assert.Null(view.Current);
        view.OnRouteChanged(EthRoute);
        Assert.Equal(HostBench.Eth, view.InterfaceId);
        Assert.Empty(view.GetEvents(DateTimeOffset.MinValue)); // première route connue : pas de « changement »
    }

    [Fact]
    public void Imposed_card_ignores_route_changes()
    {
        MapRoutes();
        var registry = _b.Registry();
        var card = new SourceInterface(HostBench.Eth, 13, "Ethernet", "Realtek", InterfaceKind.Ethernet, [IPAddress.Parse("192.168.1.50")]);
        using var view = View(registry, card);
        view.Start(null);
        Assert.Equal(HostBench.Eth, view.InterfaceId);
        view.OnRouteChanged(WifiRoute);
        Assert.Equal(HostBench.Eth, view.InterfaceId);
        Assert.Empty(view.GetEvents(DateTimeOffset.MinValue));
    }

    [Fact]
    public void View_relays_card_events_with_completed_versions()
    {
        MapRoutes();
        var registry = _b.Registry();
        using var view = View(registry);
        view.Start(EthRoute);
        var raised = new List<HostEvent>();
        view.EventRaised += (_, e) => raised.Add(e.Event);
        var poller = registry.Find(HostBench.Eth)!;

        _b.Cards.Set(HostBench.Down());
        _b.Step(poller);
        _b.Steps(poller, 3);
        _b.Cards.Set(HostBench.Ethernet());
        _b.Steps(poller, 3);

        Assert.Equal([HostEventKind.LinkDown, HostEventKind.LinkUp], raised.Select(e => e.Kind));
        Assert.Equal(TimeSpan.FromSeconds(4), view.GetEvents(DateTimeOffset.MinValue)[0].Duration);
    }

    [Fact]
    public void Disposed_view_releases_and_ignores_further_events()
    {
        MapRoutes();
        var registry = _b.Registry();
        var view = View(registry);
        view.Start(EthRoute);
        view.Dispose();
        view.Dispose();
        Assert.Equal(0, registry.ActiveCount);
        view.OnRouteChanged(WifiRoute);
        Assert.Equal(0, registry.ActiveCount);
        Assert.Empty(view.GetEvents(DateTimeOffset.MinValue));
    }
}

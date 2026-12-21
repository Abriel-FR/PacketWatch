using System.Net;
using System.Net.NetworkInformation;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Tests.Lot4;

namespace PacketWatch.Core.Tests.Lot25;

public class InterfaceRouteResolverTests
{
    private static readonly IPAddress Google = IPAddress.Parse("8.8.8.8");
    private static readonly IPAddress Google6 = IPAddress.Parse("2001:4860:4860::8888");

    private readonly FakeRouteResolver _automatic = new() { Route = new RouteInfo(IPAddress.Parse("192.168.1.50"), "Ethernet", "Realtek", InterfaceKind.Ethernet) };
    private List<CardSnapshot> _cards = [.. Cards.Poste()];

    private InterfaceRouteResolver Create() => new(() => _cards, _automatic);

    private static SourceInterface Chosen(CardSnapshot card) => card.ToSourceInterface();

    [Fact]
    public void Ethernet_card_to_internet_uses_its_address_gateway_and_name()
    {
        var r = Create().Resolve(Chosen(Cards.Ethernet()), Google);

        Assert.Equal(InterfaceRouteStatus.Ok, r.Status);
        Assert.True(r.IsOk);
        Assert.Equal(IPAddress.Parse("192.168.1.50"), r.Source);
        Assert.Equal(IPAddress.Parse("192.168.1.254"), r.Gateway);
        Assert.Equal(new RouteInfo(IPAddress.Parse("192.168.1.50"), "Ethernet", "Realtek PCIe GbE Family Controller", InterfaceKind.Ethernet), r.Route);
        Assert.True(r.ViaAutomaticRoute);
    }

    [Fact]
    public void Ipv6_target_uses_the_global_stable_address_and_ipv6_gateway()
    {
        var r = Create().Resolve(Chosen(Cards.Ethernet()), Google6);
        Assert.True(r.IsOk);
        Assert.Equal(IPAddress.Parse("2001:db8:1:2::8"), r.Source);
        Assert.Equal(IPAddress.Parse("fe80::6aa3:78ff:fe11:2233%13"), r.Gateway);
    }

    [Fact]
    public void Link_local_target_uses_the_link_local_source_of_the_same_zone()
    {
        var gateway = IPAddress.Parse("fe80::6aa3:78ff:fe11:2233%13");
        var r = Create().Resolve(Chosen(Cards.Ethernet()), gateway);
        Assert.True(r.IsOk);
        Assert.Equal(IPAddress.Parse("fe80::1234%13"), r.Source);

        var otherZone = IPAddress.Parse("fe80::6aa3:78ff:fe11:2233%7");
        Assert.Equal(InterfaceRouteStatus.NoRoute, Create().Resolve(Chosen(Cards.Ethernet()), otherZone).Status);
    }

    [Fact]
    public void Virtual_card_without_gateway_reaches_only_its_local_network()
    {
        var vbox = Chosen(Cards.VirtualBox());

        var local = Create().Resolve(vbox, IPAddress.Parse("192.168.56.101"));
        Assert.True(local.IsOk);
        Assert.Null(local.Gateway);
        Assert.False(local.ViaAutomaticRoute);
        Assert.Equal(InterfaceKind.Virtual, local.Route!.Kind);

        Assert.True(Create().Resolve(vbox, IPAddress.Parse("192.168.56.1")).IsOk); // sa propre adresse (mesure du lot 24)
        Assert.Equal(InterfaceRouteStatus.NoRoute, Create().Resolve(vbox, Google).Status);
    }

    [Fact]
    public void Vpn_without_gateway_is_assumed_routable()
    {
        var vpn = Cards.Card("WireGuard", NetworkInterfaceType.Unknown, OperationalStatus.Up, [Cards.A("10.99.0.12", 32)]);
        _cards.Add(vpn);
        var r = Create().Resolve(Chosen(vpn), IPAddress.Parse("10.20.30.40"));
        Assert.True(r.IsOk);
        Assert.Equal(InterfaceKind.Vpn, r.Route!.Kind);
    }

    [Fact]
    public void Missing_or_down_card_is_unavailable()
    {
        var chosen = Chosen(Cards.Ethernet());
        _cards = [Cards.VirtualBox()];
        Assert.Equal(InterfaceRouteStatus.Unavailable, Create().Resolve(chosen, Google).Status);

        _cards = [Cards.Ethernet(OperationalStatus.Down)];
        var r = Create().Resolve(chosen, Google);
        Assert.Equal(InterfaceRouteStatus.Unavailable, r.Status);
        Assert.Null(r.Source);
        Assert.Null(r.Route);
    }

    [Fact]
    public void Card_without_address_in_the_family_is_refused()
    {
        var v4Only = Cards.Card("Wi-Fi", NetworkInterfaceType.Wireless80211, OperationalStatus.Up, [Cards.A("192.168.0.20", 24)],
            gateways: [IPAddress.Parse("192.168.0.1")]);
        _cards.Add(v4Only);
        Assert.Equal(InterfaceRouteStatus.NoAddressForFamily, Create().Resolve(Chosen(v4Only), Google6).Status);
    }

    [Fact]
    public void Card_is_reread_so_a_renewed_address_is_used()
    {
        var chosen = Chosen(Cards.Ethernet());
        _cards = [Cards.Ethernet(OperationalStatus.Up, Cards.A("192.168.1.42", 24))];

        var r = Create().Resolve(chosen, Google);

        Assert.Equal(IPAddress.Parse("192.168.1.42"), r.Source);
        Assert.Equal([IPAddress.Parse("192.168.1.42")], r.Card!.Addresses);
    }

    [Fact]
    public void Automatic_route_through_another_card_is_reported()
    {
        _automatic.Route = new RouteInfo(IPAddress.Parse("10.99.0.12"), "VPN", null, InterfaceKind.Vpn);
        var r = Create().Resolve(Chosen(Cards.Ethernet()), Google);
        Assert.True(r.IsOk);
        Assert.False(r.ViaAutomaticRoute);

        _automatic.Route = null;
        Assert.False(Create().Resolve(Chosen(Cards.Ethernet()), Google).ViaAutomaticRoute);
    }

    [Fact]
    public void Capture_failure_never_throws()
    {
        var resolver = new InterfaceRouteResolver(() => throw new NetworkInformationException(), _automatic);
        Assert.Equal(InterfaceRouteStatus.Unavailable, resolver.Resolve(Chosen(Cards.Ethernet()), Google).Status);
    }

    [Theory]
    [InlineData("192.168.1.50", 24, "192.168.1.254", true)]
    [InlineData("192.168.1.50", 24, "192.168.2.1", false)]
    [InlineData("10.0.0.5", 9, "10.127.255.255", true)]
    [InlineData("10.0.0.5", 9, "10.128.0.1", false)]
    [InlineData("2001:db8:1:2::8", 64, "2001:db8:1:2::1", true)]
    [InlineData("2001:db8:1:2::8", 64, "2001:db8:1:3::1", false)]
    [InlineData("192.168.1.50", 0, "192.168.1.1", false)]
    [InlineData("192.168.1.50", 24, "2a01::1", false)]
    public void On_link_test(string address, int prefix, string target, bool expected) =>
        Assert.Equal(expected, InterfaceRouteResolver.OnLink(Cards.A(address, prefix), IPAddress.Parse(target)));
}

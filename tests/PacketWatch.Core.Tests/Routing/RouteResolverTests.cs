using System.Net;
using System.Net.NetworkInformation;
using PacketWatch.Core.Routing;
using Xunit;

namespace PacketWatch.Core.Tests.Routing;

public class RouteResolverTests
{
    private static InterfaceSnapshot Nic(
        string name,
        NetworkInterfaceType type,
        params string[] addresses) =>
        new(name, name + " adapter", type, OperationalStatus.Up, null, addresses.Select(IPAddress.Parse).ToArray());

    private static readonly InterfaceSnapshot[] Machine =
    [
        Nic("Wi-Fi", NetworkInterfaceType.Wireless80211, "192.168.1.25", "fe80::1111"),
        Nic("Ethernet", NetworkInterfaceType.Ethernet, "10.10.10.25"),
        new("Ethernet 3", "TAP-Windows Adapter V9", NetworkInterfaceType.Ethernet, OperationalStatus.Up, null, [IPAddress.Parse("10.99.0.12")]),
        new("Ethernet 2", "VirtualBox Host-Only Ethernet Adapter", NetworkInterfaceType.Ethernet, OperationalStatus.Up, null, [IPAddress.Parse("192.168.56.1")]),
    ];

    [Fact]
    public void Picks_the_interface_carrying_the_routed_source_not_the_first_one()
    {
        // Exemple du cahier des charges : le trafic passe par le VPN.
        var resolver = new RouteResolver(_ => IPAddress.Parse("10.99.0.12"), () => Machine);

        var route = resolver.Resolve(IPAddress.Parse("10.20.30.40"));

        Assert.NotNull(route);
        Assert.Equal(IPAddress.Parse("10.99.0.12"), route.SourceAddress);
        Assert.Equal("Ethernet 3", route.InterfaceName);
        Assert.Equal("TAP-Windows Adapter V9", route.InterfaceDescription);
        Assert.Equal(InterfaceKind.Vpn, route.Kind);
    }

    [Fact]
    public void Returns_null_when_no_route()
    {
        var resolver = new RouteResolver(_ => null, () => Machine);

        Assert.Null(resolver.Resolve(IPAddress.Parse("8.8.8.8")));
    }

    [Fact]
    public void Unmatched_source_gives_route_without_interface()
    {
        var resolver = new RouteResolver(_ => IPAddress.Parse("172.16.0.5"), () => Machine);

        var route = resolver.Resolve(IPAddress.Parse("8.8.8.8"));

        Assert.NotNull(route);
        Assert.Null(route.InterfaceName);
        Assert.Equal(InterfaceKind.Unknown, route.Kind);
    }

    [Fact]
    public void Ipv4_mapped_destination_is_normalized_before_routing()
    {
        IPAddress? seen = null;
        var resolver = new RouteResolver(t => { seen = t; return IPAddress.Parse("192.168.1.25"); }, () => Machine);

        resolver.Resolve(IPAddress.Parse("::ffff:192.168.1.1"));

        Assert.Equal(IPAddress.Parse("192.168.1.1"), seen);
    }

    [Fact]
    public void Never_throws()
    {
        var resolver = new RouteResolver(_ => throw new InvalidOperationException(), () => Machine);
        Assert.Null(resolver.Resolve(IPAddress.Parse("8.8.8.8")));

        resolver = new RouteResolver(_ => IPAddress.Parse("192.168.1.25"), () => throw new InvalidOperationException());
        Assert.Null(resolver.Resolve(IPAddress.Parse("8.8.8.8")));
    }

    [Fact]
    public void Match_ignores_scope_id()
    {
        var source = IPAddress.Parse("fe80::1111%7");

        Assert.Equal("Wi-Fi", RouteResolver.Match(source, Machine)?.Name);
    }

    [Fact]
    public void Match_uses_scope_id_to_break_ties_between_identical_link_local_addresses()
    {
        InterfaceSnapshot[] nics =
        [
            new("A", "A", NetworkInterfaceType.Ethernet, OperationalStatus.Up, 4, [IPAddress.Parse("fe80::1")]),
            new("B", "B", NetworkInterfaceType.Ethernet, OperationalStatus.Up, 9, [IPAddress.Parse("fe80::1")]),
        ];

        Assert.Equal("B", RouteResolver.Match(IPAddress.Parse("fe80::1%9"), nics)?.Name);
    }

    [Fact]
    public void Match_prefers_interface_that_is_up()
    {
        InterfaceSnapshot[] nics =
        [
            new("Down", "D", NetworkInterfaceType.Ethernet, OperationalStatus.Down, null, [IPAddress.Parse("10.0.0.5")]),
            new("Up", "U", NetworkInterfaceType.Ethernet, OperationalStatus.Up, null, [IPAddress.Parse("10.0.0.5")]),
        ];

        Assert.Equal("Up", RouteResolver.Match(IPAddress.Parse("10.0.0.5"), nics)?.Name);
    }

    [Fact]
    public void Match_returns_null_on_family_mismatch()
    {
        Assert.Null(RouteResolver.Match(IPAddress.Parse("::1"), [Nic("lo", NetworkInterfaceType.Loopback, "127.0.0.1")]));
    }

    // --- Intégration : vraie pile réseau, sans dépendance à Internet ---

    [Fact]
    public void Real_loopback_route_is_resolved()
    {
        var route = new RouteResolver().Resolve(IPAddress.Loopback);

        Assert.NotNull(route);
        Assert.Equal(IPAddress.Loopback, route.SourceAddress);
        Assert.Equal(InterfaceKind.Loopback, route.Kind);
    }

    [Fact]
    public void Real_unroutable_destination_never_throws()
    {
        // 0.0.0.0 et adresses multicast/IPv6 lien-local sans zone : résultat quelconque, mais pas d'exception.
        var resolver = new RouteResolver();
        _ = resolver.Resolve(IPAddress.Any);
        _ = resolver.Resolve(IPAddress.Parse("fe80::1"));
        _ = resolver.Resolve(IPAddress.Parse("ff02::1"));
    }
}

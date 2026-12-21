using System.Net;
using Microsoft.Extensions.Time.Testing;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.Routing;
using static PacketWatch.Core.Tests.Nearby.NearbyFakes;

namespace PacketWatch.Core.Tests.Nearby;

public class NearbyTargetsTests
{
    private static readonly RouteInfo Route = new(IPAddress.Parse("192.168.1.25"), "Ethernet", "Intel", InterfaceKind.Ethernet);

    private static InterfaceConfig Config(string[]? gw = null, string[]? dns = null, string[]? dhcp = null, int[]? indexes = null) =>
        new("Ethernet",
            indexes ?? [12],
            (gw ?? ["192.168.1.254"]).Select(IPAddress.Parse).ToArray(),
            (dns ?? []).Select(IPAddress.Parse).ToArray(),
            (dhcp ?? []).Select(IPAddress.Parse).ToArray());

    private static List<NearbyTarget> Build(InterfaceConfig? config, params NeighborEntry[] neighbors) =>
        NearbyTargetBuilder.Build(config, neighbors, NearbyTargetDefaults.InternetLandmarks, SmallDatabase(), SignalClassifier.Instance);

    private static string[] Addresses(IEnumerable<NearbyTarget> targets) => targets.Select(t => t.Address.ToString()).ToArray();

    // ------------------------------------------------------------------ Fusion des rôles

    [Fact]
    public void Same_ip_merges_gateway_dns_and_dhcp_roles()
    {
        var targets = Build(Config(gw: ["192.168.1.254", "fe80::1%12"], dns: ["192.168.1.254", "fe80::1%12"], dhcp: ["192.168.1.254"]));

        Assert.Equal(["192.168.1.254", "fe80::1%12", "8.8.8.8", "1.1.1.1", "9.9.9.9"], Addresses(targets));
        Assert.Equal(TargetRoles.Gateway | TargetRoles.Dns | TargetRoles.Dhcp, targets[0].Roles);
        Assert.Equal(TargetRoles.Gateway | TargetRoles.Dns, targets[1].Roles);
    }

    [Fact]
    public void Order_is_gateways_dns_dhcp_neighbors_then_landmarks()
    {
        var targets = Build(
            Config(gw: ["192.168.1.254"], dns: ["192.168.1.2"], dhcp: ["192.168.1.3"]),
            Entry("192.168.1.20", "b8:27:eb:aa:bb:cc"));

        Assert.Equal(["192.168.1.254", "192.168.1.2", "192.168.1.3", "192.168.1.20", "8.8.8.8", "1.1.1.1", "9.9.9.9"], Addresses(targets));
        Assert.Equal(
            [TargetRoles.Gateway, TargetRoles.Dns, TargetRoles.Dhcp, TargetRoles.Neighbor, TargetRoles.InternetLandmark, TargetRoles.InternetLandmark, TargetRoles.InternetLandmark],
            targets.Select(t => t.Roles));
    }

    [Fact]
    public void Landmark_configured_as_dns_is_merged()
    {
        var targets = Build(Config(dns: ["8.8.8.8", "1.1.1.1"]));

        Assert.Equal(["192.168.1.254", "8.8.8.8", "1.1.1.1", "9.9.9.9"], Addresses(targets));
        Assert.Equal(TargetRoles.Dns | TargetRoles.InternetLandmark, targets[1].Roles);
        Assert.Equal(ThresholdProfile.Internet, targets[1].Profile);
        Assert.Equal(ThresholdProfile.Lan, targets[0].Profile);
    }

    [Fact]
    public void Untestable_addresses_are_ignored()
    {
        var targets = Build(Config(
            gw: ["0.0.0.0", "::"],
            dns: ["127.0.0.53", "fec0:0:0:ffff::1%1", "::1"],
            dhcp: ["255.255.255.255"]));

        Assert.Equal(["8.8.8.8", "1.1.1.1", "9.9.9.9"], Addresses(targets));
    }

    [Fact]
    public void No_route_gives_landmarks_only()
    {
        var targets = Build(null, Entry("192.168.1.20", "b8:27:eb:aa:bb:cc"));
        Assert.Equal(["8.8.8.8", "1.1.1.1", "9.9.9.9"], Addresses(targets));
        Assert.All(targets, t => Assert.Equal(MacVendor.Unknown, t.Vendor));
    }

    // ------------------------------------------------------------------ Voisins

    [Fact]
    public void Gateway_gets_mac_vendor_and_absorbs_its_other_addresses()
    {
        var targets = Build(
            Config(gw: ["192.168.1.254", "fe80::f6ca:e5ff:fe11:2233%12"]),
            Entry("192.168.1.254", "f4:ca:e5:11:22:33", agoMs: 800),
            Entry("fe80::f6ca:e5ff:fe11:2233", "f4:ca:e5:11:22:33", router: true, agoMs: 200),
            Entry("2001:db8:a::fe", "f4:ca:e5:11:22:33"));

        Assert.Equal(["192.168.1.254", "fe80::f6ca:e5ff:fe11:2233%12", "8.8.8.8", "1.1.1.1", "9.9.9.9"], Addresses(targets));
        var gw4 = targets[0];
        Assert.Equal(Mac("f4:ca:e5:11:22:33"), gw4.Mac);
        Assert.Equal("FREEBOX SAS", gw4.Vendor.Vendor);
        Assert.Equal(TimeSpan.FromMilliseconds(800), gw4.LastSeenAgo);
        Assert.Equal(TimeSpan.FromMilliseconds(200), targets[1].LastSeenAgo); // fe80:: comparée sans la zone
        Assert.Equal("FREEBOX SAS", targets[1].Vendor.Vendor);
    }

    [Fact]
    public void Neighbors_are_one_row_per_mac_with_preferred_address()
    {
        var targets = Build(
            Config(),
            Entry("fe80::ba27:ebff:feaa:bbcc", "b8:27:eb:aa:bb:cc", agoMs: 100),
            Entry("192.168.1.20", "b8:27:eb:aa:bb:cc", agoMs: 4000),
            Entry("192.168.1.31", "02:11:22:33:44:55", agoMs: null),
            Entry("fe80::99", "00:1a:2b:00:00:99", index: 12));

        var neighbors = targets.Where(t => t.Roles == TargetRoles.Neighbor).ToArray();
        Assert.Equal(["192.168.1.20", "192.168.1.31", "fe80::99%12"], Addresses(neighbors));

        Assert.Equal("Raspberry Pi Foundation", neighbors[0].Vendor.Vendor);
        Assert.Equal(TimeSpan.FromMilliseconds(100), neighbors[0].LastSeenAgo);

        Assert.True(neighbors[1].Vendor.IsLocallyAdministered);
        Assert.Null(neighbors[1].Vendor.Vendor);
        Assert.Null(neighbors[1].LastSeenAgo);

        Assert.Equal(12, neighbors[2].Address.ScopeId); // fe80:: testable : zone = index de l'interface
        Assert.Equal("Ayecom Technology Co., Ltd.", neighbors[2].Vendor.Vendor);
    }

    [Fact]
    public void Dns_on_lan_found_in_table_is_not_duplicated_as_neighbor()
    {
        var targets = Build(Config(dns: ["192.168.1.2"]), Entry("192.168.1.2", "b8:27:eb:aa:bb:cc"));

        Assert.Equal(["192.168.1.254", "192.168.1.2", "8.8.8.8", "1.1.1.1", "9.9.9.9"], Addresses(targets));
        Assert.Equal(TargetRoles.Dns, targets[1].Roles);
        Assert.Equal("Raspberry Pi Foundation", targets[1].Vendor.Vendor);
    }

    // ------------------------------------------------------------------ Fournisseur

    [Fact]
    public async Task Provider_filters_neighbors_by_routed_interface_and_resolves_names()
    {
        var table = new FakeNeighborTable(
            Entry("192.168.1.254", "f4:ca:e5:11:22:33", index: 12),
            Entry("192.168.1.20", "b8:27:eb:aa:bb:cc", index: 12),
            Entry("10.99.0.1", "00:1a:2b:00:00:01", index: 30)); // autre interface (VPN)
        var names = new DictionaryNames();
        names.Names["192.168.1.254"] = "box.lan";
        names.Names["8.8.8.8"] = "dns.google";
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 10, 24, 18, 0, 0, TimeSpan.Zero));
        var routes = new FixedRoute(Route);
        RouteInfo? asked = null;
        var provider = new NearbyTargetsProvider(routes, table, SmallDatabase(), names, null, time, 500, r =>
        {
            asked = r;
            return Config(indexes: [12]);
        });

        var snap = await provider.GetTargetsAsync(null, CancellationToken.None);

        Assert.Equal(IPAddress.Parse("8.8.8.8"), routes.LastDestination); // référence par défaut : premier repère
        Assert.Same(Route, asked);
        Assert.Same(Route, snap.Route);
        Assert.Equal(time.GetUtcNow(), snap.CapturedAt);
        Assert.Equal(["192.168.1.254", "192.168.1.20", "8.8.8.8", "1.1.1.1", "9.9.9.9"], Addresses(snap.Targets));
        Assert.Equal("box.lan", snap.Targets[0].HostName);
        Assert.Equal("dns.google", snap.Targets[2].HostName);
        Assert.Null(snap.Targets[1].HostName);
    }

    [Fact]
    public async Task Provider_without_route_or_interface_lists_landmarks()
    {
        var noRoute = new NearbyTargetsProvider(new FixedRoute(null), new FakeNeighborTable(), SmallDatabase(), null, null, null, 500, _ => Config());
        var snap = await noRoute.GetTargetsAsync(IPAddress.Parse("10.0.0.1"), CancellationToken.None);
        Assert.Null(snap.Route);
        Assert.Equal(["8.8.8.8", "1.1.1.1", "9.9.9.9"], Addresses(snap.Targets));

        var noNic = new NearbyTargetsProvider(new FixedRoute(Route), new FakeNeighborTable(), SmallDatabase(), null, null, null, 500, _ => null);
        Assert.Equal(3, (await noNic.GetTargetsAsync(null, CancellationToken.None)).Targets.Count);
    }

    [Fact]
    public async Task Provider_never_throws()
    {
        var provider = new NearbyTargetsProvider(new FixedRoute(Route), new FakeNeighborTable(), SmallDatabase(), null, null, null, 500,
            _ => throw new InvalidOperationException("boom"));
        var snap = await provider.GetTargetsAsync(null, CancellationToken.None);
        Assert.Equal(3, snap.Targets.Count);
    }

    [Fact]
    public async Task Slow_names_are_abandoned_after_timeout()
    {
        var slow = new SlowNames();
        var provider = new NearbyTargetsProvider(new FixedRoute(Route), new FakeNeighborTable(), SmallDatabase(), slow, null, null, 50, _ => Config());

        var snap = await provider.GetTargetsAsync(null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.All(snap.Targets, t => Assert.Null(t.HostName));
    }

    [Fact]
    public async Task Real_provider_does_not_throw()
    {
        var snap = await NearbyDefaults.CreateTargetsProvider().GetTargetsAsync(IPAddress.Loopback, CancellationToken.None);
        Assert.Contains(snap.Targets, t => t.Roles.HasFlag(TargetRoles.InternetLandmark));
    }

    private sealed class SlowNames : PacketWatch.Core.NetworkPath.IReverseNameResolver
    {
        public async ValueTask<string?> ResolveAsync(IPAddress address, CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            catch (OperationCanceledException)
            {
            }

            return null;
        }

        public bool TryGetCached(IPAddress address, out string? name)
        {
            name = null;
            return false;
        }
    }
}

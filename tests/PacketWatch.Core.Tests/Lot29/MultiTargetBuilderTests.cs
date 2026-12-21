using System.Net;
using System.Net.Sockets;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Host;
using PacketWatch.Core.Multi;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Statistics;
using PacketWatch.Core.Tests.Lot27;
using PacketWatch.Core.Tests.NetworkPath;

namespace PacketWatch.Core.Tests.Lot29;

/// <summary>Lot 29 : constructeur de cibles, fusion DNS, opérateur (découverte du lot 13), passerelle de la carte.</summary>
public class MultiTargetBuilderTests
{
    private static readonly IPAddress Target = IPAddress.Parse("93.184.216.34");
    private static readonly IPAddress Gw = IPAddress.Parse("192.168.1.254");
    private static readonly IPAddress Op = IPAddress.Parse("80.10.20.1");

    private static CardGateway Gateway(bool dns = true) => new("{ETH}", Gw, dns ? [Gw] : [IPAddress.Parse("8.8.8.8")]);

    private static string[] Roles(List<(LaneDefinition Lane, IPAddress Address)> lanes) =>
        lanes.Select(l => $"{l.Lane.Id}:{l.Address}").ToArray();

    [Fact]
    public void Default_order_is_gateway_operator_internet_destination()
    {
        var lanes = MultiTargetBuilder.BuildDefault("srv.example", Target, Gateway(), Op);
        Assert.Equal(["gw:192.168.1.254", "op:80.10.20.1", "net:1.1.1.1", "dst:93.184.216.34"], Roles(lanes));
        Assert.Equal([LaneRole.Gateway, LaneRole.Operator, LaneRole.Internet, LaneRole.Destination], lanes.Select(l => l.Lane.Role));
        Assert.Equal("srv.example", lanes[^1].Lane.Label);
        Assert.Equal("Opérateur", lanes[1].Lane.Label);
        Assert.Equal("Internet", lanes[2].Lane.Label);
    }

    [Fact]
    public void Gateway_also_dns_is_merged_into_one_chip()
    {
        var lane = MultiTargetBuilder.BuildDefault("srv.example", Target, Gateway(dns: true), Op)[0].Lane;
        Assert.True(lane.MergedWithDns);
        Assert.Equal("Passerelle · DNS", lane.Label);
    }

    [Fact]
    public void Gateway_with_other_dns_is_not_merged()
    {
        var lane = MultiTargetBuilder.BuildDefault("srv.example", Target, Gateway(dns: false), Op)[0].Lane;
        Assert.False(lane.MergedWithDns);
        Assert.Equal("Passerelle", lane.Label);
    }

    [Fact]
    public void Missing_operator_and_gateway_leave_no_lane()
    {
        var lanes = MultiTargetBuilder.BuildDefault("srv.example", Target, CardGateway.None, null);
        Assert.Equal(["net:1.1.1.1", "dst:93.184.216.34"], Roles(lanes));
    }

    [Fact]
    public void Destination_equal_to_a_target_is_not_repeated()
    {
        var lanes = MultiTargetBuilder.BuildDefault("1.1.1.1", IPAddress.Parse("1.1.1.1"), Gateway(), Op);
        Assert.Equal(["gw:192.168.1.254", "op:80.10.20.1", "dst:1.1.1.1"], Roles(lanes));

        var toGateway = MultiTargetBuilder.BuildDefault("box", Gw, Gateway(), null);
        Assert.Equal(["net:1.1.1.1", "dst:192.168.1.254"], Roles(toGateway));
    }

    [Fact]
    public void Operator_equal_to_gateway_is_dropped()
    {
        var lanes = MultiTargetBuilder.BuildDefault("srv.example", Target, Gateway(), Gw);
        Assert.Equal(["gw:192.168.1.254", "net:1.1.1.1", "dst:93.184.216.34"], Roles(lanes));
    }

    [Fact]
    public void Ipv6_destination_uses_ipv6_internet_reference()
    {
        var lanes = MultiTargetBuilder.BuildDefault("v6", IPAddress.Parse("2a00:1450:4007::64"), CardGateway.None, null);
        Assert.Equal(MultiTargetBuilder.InternetReferenceV6, lanes[0].Address.ToString());
        Assert.Equal(IPAddress.Parse("1.1.1.1"), MultiTargetBuilder.InternetFor(AddressFamily.InterNetwork));
    }

    [Fact]
    public void Added_targets_are_placed_by_distance()
    {
        // gw(0) op(2) net(3) dst(5)
        int[] ranks = [0, 2, 3, 5];
        Assert.Equal(1, MultiTargetBuilder.InsertIndex(ranks, MultiTargetBuilder.Rank(LaneRole.Custom, isLan: true)));
        Assert.Equal(3, MultiTargetBuilder.InsertIndex(ranks, MultiTargetBuilder.Rank(LaneRole.Custom, isLan: false)));
        Assert.Equal(4, MultiTargetBuilder.InsertIndex([0, 2, 3, 4, 5], 4)); // à rang égal : après le précédent ajout
        Assert.Equal(0, MultiTargetBuilder.InsertIndex([2, 3, 5], 1));
    }

    [Fact]
    public void Same_compares_mapped_ipv4()
    {
        Assert.True(MultiTargetBuilder.Same(IPAddress.Parse("1.1.1.1"), IPAddress.Parse("::ffff:1.1.1.1")));
        Assert.False(MultiTargetBuilder.Same(IPAddress.Parse("1.1.1.1"), IPAddress.Parse("1.0.0.1")));
    }

    private static PathHop Hop(int n, string? address) => new(
        n,
        address is null ? [] : [new HopResponder(IPAddress.Parse(address), null, null, 1, 0)],
        address is null ? null : new HopResponder(IPAddress.Parse(address), null, null, 1, 0),
        HopRole.None, ThresholdProfile.Lan, address is null, false, StatisticsSnapshot.Empty, 0);

    private static PathSnapshot Path(params string?[] hops) =>
        PathSnapshot.Empty with { Hops = hops.Select((h, i) => Hop(i + 1, h)).ToArray() };

    [Fact]
    public void First_public_hop_skips_private_and_silent_hops()
    {
        var hop = PathOperatorDiscovery.FirstPublicHop(Path("192.168.1.254", null, "10.0.0.1", "80.10.20.1", "1.2.3.4"), Target, SignalClassifier.Instance);
        Assert.Equal(Op, hop);
    }

    [Fact]
    public void First_public_hop_is_null_when_destination_comes_first()
    {
        Assert.Null(PathOperatorDiscovery.FirstPublicHop(Path("192.168.1.254", "93.184.216.34"), Target, SignalClassifier.Instance));
        Assert.Null(PathOperatorDiscovery.FirstPublicHop(Path("192.168.1.254", null), Target, SignalClassifier.Instance));
    }

    [Fact]
    public async Task Discovery_reuses_lot13_tracker_and_finds_operator()
    {
        var network = new FakeTtlNetwork(Target, "192.168.1.254", "80.10.20.1", "1.2.3.4");
        SourceBinding? seen = null;
        var discovery = new PathOperatorDiscovery(b => { seen = b; return network; });
        var binding = new SourceBinding(IPAddress.Parse("192.168.1.50"));

        Assert.Equal(Op, await discovery.FindAsync(Target, binding, CancellationToken.None));
        Assert.Same(binding, seen);
        Assert.True(network.Disposed);
        Assert.Contains(1, network.SentTtls);
    }

    [Fact]
    public async Task Discovery_never_throws()
    {
        var discovery = new PathOperatorDiscovery(_ => throw new InvalidOperationException("pas d'envoi"));
        Assert.Null(await discovery.FindAsync(Target, null, CancellationToken.None));

        var down = new FakeTtlNetwork(Target, "192.168.1.254") { NetworkDown = true };
        Assert.Null(await new PathOperatorDiscovery(_ => down).FindAsync(Target, null, CancellationToken.None));
    }

    private static HostCardReading Reading(string id, params string[] gateways) => new(
        id, "Ethernet", InterfaceKind.Ethernet, true, 1_000_000_000, [], gateways.Select(IPAddress.Parse).ToArray(),
        [IPAddress.Parse("192.168.1.254")], true, null, AdapterCounters.Unavailable, 13);

    [Fact]
    public void Gateway_locator_reads_imposed_card_or_route_card()
    {
        var reader = new FakeCardReader();
        reader.Set(Reading("{ETH}", "fe80::1", "192.168.1.254"));
        reader.RouteCards["Ethernet"] = "{ETH}";
        var locator = new CardGatewayLocator(reader);

        var byRoute = locator.Locate(Lot4.Routes.Ethernet, null, AddressFamily.InterNetwork);
        Assert.Equal(Gw, byRoute.Gateway);
        Assert.True(byRoute.GatewayIsDns);

        var byCard = locator.Locate(null, MultiBench.Card with { Id = "{ETH}" }, AddressFamily.InterNetworkV6);
        Assert.Equal(IPAddress.Parse("fe80::1"), byCard.Gateway);
        Assert.False(byCard.GatewayIsDns);
    }

    [Fact]
    public void Gateway_locator_without_card_returns_none()
    {
        var locator = new CardGatewayLocator(new FakeCardReader());
        Assert.Same(CardGateway.None, locator.Locate(Lot4.Routes.Ethernet, null, AddressFamily.InterNetwork));
        Assert.Same(CardGateway.None, locator.Locate(null, null, AddressFamily.InterNetwork));
        Assert.Null(new CardGatewayLocator(new FakeCardReader()).Locate(null, MultiBench.Card, AddressFamily.InterNetwork).Gateway);
    }
}

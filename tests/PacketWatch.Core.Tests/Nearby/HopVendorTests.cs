using System.Net;
using Microsoft.Extensions.Time.Testing;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Tests.NetworkPath;
using static PacketWatch.Core.Tests.Nearby.NearbyFakes;

namespace PacketWatch.Core.Tests.Nearby;

/// <summary>Fabricant du saut 1 du chemin (écart des lots 13-14).</summary>
public class HopVendorTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 10, 24, 18, 0, 0, TimeSpan.Zero));

    [Fact]
    public async Task Only_hop_one_gets_vendor()
    {
        var target = IPAddress.Parse("8.8.8.8");
        var net = new FakeTtlNetwork(target, "192.168.1.254", "10.10.0.1");
        var vendors = new FakeHopVendors();
        vendors.Vendors["192.168.1.254"] = "FREEBOX SAS";
        vendors.Vendors["10.10.0.1"] = "Ne doit pas apparaître";

        await using var tracker = new PathTracker(new PathOptions(), net, null, SignalClassifier.Instance, _time, ownsSender: true, autoRun: false, vendors);
        tracker.Start(target, _time.GetTimestamp());
        await tracker.RunDiscoveryAsync();

        var hops = tracker.Snapshot().Hops;
        Assert.Equal("FREEBOX SAS", hops[0].Current!.Vendor);
        Assert.Null(hops[1].Current!.Vendor);
        Assert.Null(hops[2].Current!.Vendor);
        Assert.All(vendors.Requested, a => Assert.Equal(IPAddress.Parse("192.168.1.254"), a));
    }

    [Fact]
    public void Resolver_reads_table_once_and_caches()
    {
        var table = new FakeNeighborTable(Entry("192.168.1.254", "f4:ca:e5:11:22:33"));
        var resolver = new NeighborVendorResolver(table, SmallDatabase(), _time, background: false);

        Assert.Equal("FREEBOX SAS", resolver.GetVendor(IPAddress.Parse("192.168.1.254")));
        Assert.Equal("FREEBOX SAS", resolver.GetVendor(IPAddress.Parse("192.168.1.254")));
        Assert.Equal(1, table.Reads);
    }

    [Fact]
    public void Resolver_matches_link_local_without_scope()
    {
        var table = new FakeNeighborTable(Entry("fe80::1", "f4:ca:e5:11:22:33"));
        var resolver = new NeighborVendorResolver(table, SmallDatabase(), _time, background: false);
        Assert.Equal("FREEBOX SAS", resolver.GetVendor(IPAddress.Parse("fe80::1%12")));
    }

    [Fact]
    public void Missing_address_is_retried_after_delay()
    {
        var table = new FakeNeighborTable();
        var resolver = new NeighborVendorResolver(table, SmallDatabase(), _time, background: false);
        var gw = IPAddress.Parse("192.168.1.254");

        Assert.Null(resolver.GetVendor(gw));
        table.Entries.Add(Entry("192.168.1.254", "f4:ca:e5:11:22:33"));
        Assert.Null(resolver.GetVendor(gw));
        Assert.Equal(1, table.Reads);

        _time.Advance(NeighborVendorResolver.RetryAfter);
        Assert.Equal("FREEBOX SAS", resolver.GetVendor(gw));
        Assert.Equal(2, table.Reads);
    }

    [Fact]
    public void Random_mac_gives_no_vendor()
    {
        var table = new FakeNeighborTable(Entry("192.168.1.254", "02:11:22:33:44:55"));
        Assert.Null(new NeighborVendorResolver(table, SmallDatabase(), _time, background: false).GetVendor(IPAddress.Parse("192.168.1.254")));
    }

    [Fact]
    public async Task Background_resolver_fills_cache_without_blocking()
    {
        var table = new FakeNeighborTable(Entry("192.168.1.254", "f4:ca:e5:11:22:33"));
        var resolver = new NeighborVendorResolver(table, SmallDatabase());
        var gw = IPAddress.Parse("192.168.1.254");

        _ = resolver.GetVendor(gw); // lance la lecture
        string? vendor = null;
        for (var i = 0; i < 200 && vendor is null; i++)
        {
            await Task.Delay(10);
            vendor = resolver.GetVendor(gw);
        }

        Assert.Equal("FREEBOX SAS", vendor);
    }
}

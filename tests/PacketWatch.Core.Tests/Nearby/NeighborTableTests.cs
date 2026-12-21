using System.Net;
using PacketWatch.Core.Nearby;
using static PacketWatch.Core.Tests.Nearby.NearbyFakes;

namespace PacketWatch.Core.Tests.Nearby;

public class NeighborTableTests
{
    // ------------------------------------------------------------------ Lignes Windows (MIB_IPNET_ROW2)

    [Fact]
    public void Windows_ipv4_row_is_parsed()
    {
        var e = NeighborTableParser.ParseWindowsRow(WindowsRow("192.168.1.254", "f4:ca:e5:11:22:33", index: 7, state: 5, reachMs: 2500));

        Assert.NotNull(e);
        Assert.Equal(IPAddress.Parse("192.168.1.254"), e.Address);
        Assert.Equal(Mac("f4:ca:e5:11:22:33"), e.Mac);
        Assert.Equal(7, e.InterfaceIndex);
        Assert.Equal(NeighborState.Reachable, e.State);
        Assert.False(e.IsRouter);
        Assert.Equal(TimeSpan.FromMilliseconds(2500), e.LastReachableAgo);
    }

    [Fact]
    public void Windows_ipv6_row_reads_router_flag_and_keeps_bytes_without_scope()
    {
        var e = NeighborTableParser.ParseWindowsRow(WindowsRow("fe80::1", "f4:ca:e5:11:22:33", index: 12, state: 4, flags: 0x01));

        Assert.NotNull(e);
        Assert.True(e.Address.IsIPv6LinkLocal);
        Assert.Equal(0, e.Address.ScopeId);
        Assert.Equal(12, e.InterfaceIndex);
        Assert.Equal(NeighborState.Stale, e.State);
        Assert.True(e.IsRouter);
    }

    [Fact]
    public void Windows_unreachable_flag_hides_last_reachable_time()
    {
        var e = NeighborTableParser.ParseWindowsRow(WindowsRow("192.168.1.10", "00:1a:2b:00:00:01", state: 2, flags: 0x02));

        Assert.NotNull(e);
        Assert.Equal(NeighborState.Probe, e.State);
        Assert.Null(e.LastReachableAgo);
    }

    [Theory]
    [InlineData(0)] // Unreachable
    [InlineData(1)] // Incomplete
    [InlineData(6)] // Permanent
    [InlineData(9)]
    public void Windows_states_outside_filter_are_dropped(int state) =>
        Assert.Null(NeighborTableParser.ParseWindowsRow(WindowsRow("192.168.1.10", "00:1a:2b:00:00:01", state: state)));

    [Theory]
    [InlineData(2, NeighborState.Probe)]
    [InlineData(3, NeighborState.Delay)]
    [InlineData(4, NeighborState.Stale)]
    [InlineData(5, NeighborState.Reachable)]
    public void Windows_kept_states_map(int raw, NeighborState expected) =>
        Assert.Equal(expected, NeighborTableParser.MapWindowsState(raw));

    [Theory]
    [InlineData("192.168.1.10", null)]                    // pas de MAC
    [InlineData("192.168.1.10", "00:00:00:00:00:00")]    // MAC nulle
    [InlineData("224.0.0.251", "01:00:5e:00:00:fb")]     // multicast IPv4
    [InlineData("239.255.255.250", "00:1a:2b:00:00:01")] // multicast IPv4, MAC unicast
    [InlineData("255.255.255.255", "ff:ff:ff:ff:ff:ff")] // diffusion
    [InlineData("192.168.1.255", "ff:ff:ff:ff:ff:ff")]   // diffusion dirigée (MAC de diffusion)
    [InlineData("ff02::1:ff00:1", "33:33:ff:00:00:01")]  // multicast IPv6
    [InlineData("0.0.0.0", "00:1a:2b:00:00:01")]
    public void Windows_filter_drops_empty_multicast_and_broadcast(string ip, string? mac) =>
        Assert.Null(NeighborTableParser.ParseWindowsRow(WindowsRow(ip, mac)));

    [Fact]
    public void Windows_unknown_family_and_short_row_are_dropped()
    {
        var row = WindowsRow("192.168.1.10", "00:1a:2b:00:00:01");
        row[0] = 17;
        Assert.Null(NeighborTableParser.ParseWindowsRow(row));
        Assert.Null(NeighborTableParser.ParseWindowsRow(WindowsRow("192.168.1.10", "00:1a:2b:00:00:01").AsSpan(0, 80)));
    }

    // ------------------------------------------------------------------ /proc/net/arp

    private const string ProcArp =
        "IP address       HW type     Flags       HW address            Mask     Device\n" +
        "192.168.1.254    0x1         0x2         f4:ca:e5:11:22:33     *        eth0\n" +
        "192.168.1.20     0x1         0x2         b8:27:eb:aa:bb:cc     *        eth0\n" +
        "192.168.1.30     0x1         0x0         00:00:00:00:00:00     *        eth0\n" +
        "10.99.0.1        0x1         0x6         02:11:22:33:44:55     *        wg0\n" +
        "172.17.0.2       0x1         0x2         00:00:00:00:00:00     *        docker0\n" +
        "garbage line\n" +
        "\n";

    [Fact]
    public void Proc_net_arp_keeps_complete_entries_with_interface_index()
    {
        var entries = NeighborTableParser.ParseProcNetArp(ProcArp, name => name switch { "eth0" => 2, "wg0" => 5, _ => null });

        Assert.Equal(["192.168.1.254", "192.168.1.20", "10.99.0.1"], entries.Select(e => e.Address.ToString()));
        Assert.Equal([2, 2, 5], entries.Select(e => e.InterfaceIndex));
        Assert.Equal(Mac("f4:ca:e5:11:22:33"), entries[0].Mac);
        Assert.All(entries, e =>
        {
            Assert.Equal(NeighborState.Unknown, e.State);
            Assert.False(e.IsRouter);
            Assert.Null(e.LastReachableAgo);
        });
    }

    [Fact]
    public void Proc_net_arp_unknown_device_and_throwing_lookup_give_minus_one()
    {
        var entries = NeighborTableParser.ParseProcNetArp(ProcArp, _ => throw new InvalidOperationException());
        Assert.All(entries, e => Assert.Equal(-1, e.InterfaceIndex));
        Assert.Empty(NeighborTableParser.ParseProcNetArp("", _ => 1));
    }

    // ------------------------------------------------------------------ Table et regroupement

    [Fact]
    public void Table_filters_by_interface_and_never_throws()
    {
        var table = new NeighborTable(() => [Entry("192.168.1.1", "f4:ca:e5:11:22:33", 12), Entry("10.0.0.1", "00:1a:2b:00:00:01", 3)]);
        Assert.Single(table.GetEntries(3));
        Assert.Equal(2, table.GetEntries().Count);
        Assert.Empty(new NeighborTable(() => throw new IOException()).GetEntries());
    }

    [Fact]
    public void Real_table_does_not_throw() => _ = new NeighborTable().GetEntries();

    [Fact]
    public void Grouping_by_mac_prefers_ipv4_then_global_then_link_local()
    {
        var devices = NeighborGrouping.ByMac(
        [
            Entry("fe80::f6ca:e5ff:fe11:2233", "f4:ca:e5:11:22:33", agoMs: 300, router: true),
            Entry("2001:db8:a::1", "f4:ca:e5:11:22:33", agoMs: 5000),
            Entry("192.168.1.254", "f4:ca:e5:11:22:33", state: NeighborState.Stale, agoMs: 9000),
            Entry("192.168.1.20", "b8:27:eb:aa:bb:cc", agoMs: null),
            Entry("fe80::ba27:ebff:feaa:bbcc", "b8:27:eb:aa:bb:cc", agoMs: 700),
            Entry("fe80::1234", "00:1a:2b:00:00:09", agoMs: null),
        ]);

        Assert.Equal(3, devices.Count);
        Assert.Equal(["192.168.1.20", "192.168.1.254", "fe80::1234"], devices.Select(d => d.Primary.Address.ToString()));

        var box = devices[1];
        Assert.Equal(["192.168.1.254", "2001:db8:a::1", "fe80::f6ca:e5ff:fe11:2233"], box.Entries.Select(e => e.Address.ToString()));
        Assert.Equal(TimeSpan.FromMilliseconds(300), box.LastSeenAgo);
        Assert.True(box.IsRouter);

        Assert.Equal(TimeSpan.FromMilliseconds(700), devices[0].LastSeenAgo);
        Assert.Null(devices[2].LastSeenAgo);
    }

    [Fact]
    public void Grouping_keeps_one_entry_per_address_across_indexes()
    {
        var devices = NeighborGrouping.ByMac(
        [
            Entry("fe80::1", "f4:ca:e5:11:22:33", index: 12),
            Entry("fe80::1", "f4:ca:e5:11:22:33", index: 14),
        ]);

        Assert.Single(Assert.Single(devices).Entries);
    }

    [Fact]
    public void Address_comparison_ignores_scope_and_ipv4_mapping()
    {
        Assert.True(NearbyAddress.Same(IPAddress.Parse("fe80::1%12"), IPAddress.Parse("fe80::1")));
        Assert.True(NearbyAddress.Same(IPAddress.Parse("::ffff:192.168.1.1"), IPAddress.Parse("192.168.1.1")));
        Assert.False(NearbyAddress.Same(IPAddress.Parse("fe80::1"), IPAddress.Parse("fe80::2")));
    }
}

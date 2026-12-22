using System.Net;
using PacketWatch.App.ViewModels;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Discovery;
using PacketWatch.Core.Export;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Tests.Wifi;
using PacketWatch.Core.Wifi;

namespace PacketWatch.Core.Tests.Nearby;

public sealed class NearbyDevicesTests
{
    private static readonly RouteInfo Route = new(IPAddress.Parse("192.168.1.25"), "Ethernet", null, InterfaceKind.Ethernet);
    private static readonly DeviceIdentity Tv = new(DeviceKind.Television, "TV du salon", "Samsung QE55");
    private static readonly DeviceIdentity Printer = new(DeviceKind.Printer, "Bureau", null);

    private static NearbyTarget Target(string ip, TargetRoles roles, string? host = null, string? mac = null) =>
        new(IPAddress.Parse(ip), roles, host, mac is null ? null : NearbyFakes.Mac(mac), MacVendor.Unknown, null, ThresholdProfile.Lan);

    private static NearbyTargetsSnapshot Snapshot() => new(DateTimeOffset.Now, Route,
    [
        Target("192.168.1.254", TargetRoles.Gateway | TargetRoles.Dns, "box.lan", "F4:CA:E5:11:22:30"),
        Target("192.168.1.30", TargetRoles.Neighbor, "android-3f2a.lan", "00:11:32:AA:BB:CC"),
        Target("8.8.8.8", TargetRoles.InternetLandmark),
    ]);

    private static DiscoveredDevice Found(string ip, DeviceIdentity identity) => new(IPAddress.Parse(ip), identity);

    [Fact]
    public void Devices_complete_known_targets_and_new_ones_come_before_landmarks()
    {
        var result = NearbyDevices.Apply(Snapshot(), [Found("192.168.1.30", Tv), Found("192.168.1.40", Printer)]).Targets;

        Assert.Equal(["192.168.1.254", "192.168.1.30", "192.168.1.40", "8.8.8.8"], result.Select(t => t.Address.ToString()));
        Assert.Equal([null, Tv, Printer, null], result.Select(t => t.Device));
        Assert.Equal(TargetRoles.Neighbor, result[2].Roles);
        Assert.Equal(ThresholdProfile.Lan, result[2].Profile);
    }

    [Fact]
    public void Known_devices_are_carried_over_only_with_the_same_mac_address()
    {
        var previous = NearbyDevices.Apply(Snapshot(), [Found("192.168.1.30", Tv)]);
        Assert.Equal(Tv, NearbyDevices.CarryOver(Snapshot(), previous).Targets[1].Device);

        var moved = Snapshot() with { Targets = [Target("192.168.1.30", TargetRoles.Neighbor, null, "00:11:32:00:00:01")] };
        Assert.Null(NearbyDevices.CarryOver(moved, previous).Targets[0].Device);
    }

    [Fact]
    public void Device_name_wins_for_a_neighbor_and_host_name_for_the_gateway()
    {
        var targets = NearbyDevices.Apply(Snapshot(),
            [Found("192.168.1.30", Tv), Found("192.168.1.254", new DeviceIdentity(DeviceKind.Router, "Freebox Server", null))]).Targets;

        Assert.Equal("box.lan", NearbyText.Name(targets[0]));
        Assert.Equal("TV du salon", NearbyText.Name(targets[1]));
        Assert.Equal("Télé ou box TV · Samsung QE55", NearbyText.Device(targets[1].Device));
    }

    [Fact]
    public void Every_kind_has_a_label()
    {
        Assert.All(Enum.GetValues<DeviceKind>().Where(k => k != DeviceKind.Unknown), k => Assert.NotNull(NearbyText.Kind(k)));
        Assert.Null(NearbyText.Kind(DeviceKind.Unknown));
    }

    // ── Onglet ───────────────────────────────────────────────────────────

    private sealed class FakeTargets : INearbyTargetsProvider
    {
        public Task<NearbyTargetsSnapshot> GetTargetsAsync(IPAddress? reference, CancellationToken cancellationToken) => Task.FromResult(Snapshot());
    }

    private sealed class FakeDiscovery : IDeviceDiscovery
    {
        public TaskCompletionSource<IReadOnlyList<DiscoveredDevice>> Answer { get; set; } = new();
        public List<IPAddress> Sources { get; } = [];

        public Task<IReadOnlyList<DiscoveredDevice>> DiscoverAsync(IPAddress source, CancellationToken cancellationToken)
        {
            Sources.Add(source);
            return Answer.Task.WaitAsync(cancellationToken);
        }
    }

    private static NearbyViewModel Tab(FakeDiscovery discovery) => new(new FakeTargets(),
        WifiFixtures.Scanner(WifiFixtures.Api(WifiFixtures.Synthetic)), (string _) => Task.CompletedTask, null, discovery);

    [Fact]
    public async Task Cards_are_usable_at_once_and_completed_when_devices_answer()
    {
        var discovery = new FakeDiscovery();
        using var tab = Tab(discovery);
        var loading = tab.ActivateAsync(null);

        Assert.Equal(3, tab.Targets.Count);
        Assert.True(tab.IsDiscovering);
        Assert.False(tab.RefreshTargetsCommand.CanExecute(null));
        Assert.Equal("Équipement voisin", tab.Targets[1].RoleText);
        Assert.Equal([Route.SourceAddress], discovery.Sources);

        discovery.Answer.SetResult([Found("192.168.1.30", Tv)]);
        await loading;

        var card = tab.Targets[1];
        Assert.False(tab.IsDiscovering);
        Assert.True(tab.RefreshTargetsCommand.CanExecute(null));
        Assert.True(card.IsRecognized);
        Assert.Equal("Télé ou box TV", card.RoleText);
        Assert.Equal("TV du salon", card.TitleText);
        Assert.Equal("192.168.1.30 · Samsung QE55", card.SubtitleText);
        Assert.Equal("android-3f2a.lan · MAC 00:11:32:AA:BB:CC", card.DetailText);
        Assert.Equal("192.168.1.30", card.Destination);
        Assert.Equal(Tv, tab.LastTargets!.Targets[1].Device);
    }

    [Fact]
    public async Task Failed_or_cancelled_search_keeps_the_cards()
    {
        var discovery = new FakeDiscovery();
        discovery.Answer.SetException(new InvalidOperationException("panne simulée"));
        using var tab = Tab(discovery);
        await tab.ActivateAsync(null);
        Assert.Equal(3, tab.Targets.Count);
        Assert.False(tab.IsDiscovering);

        discovery.Answer = new();
        var loading = tab.ActivateAsync(null);
        tab.Deactivate();
        await loading;
        Assert.Equal(3, tab.Targets.Count);
        Assert.False(tab.IsDiscovering);
    }
}

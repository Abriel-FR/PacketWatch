using System.Net;
using PacketWatch.App.Settings;
using PacketWatch.App.ViewModels;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Discovery;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Tests.Nearby;

namespace PacketWatch.Core.Tests.AppViewModels;

/// <summary>Appareils déjà vus : fichier, rapprochement avec le relevé, lignes en gris.</summary>
public sealed class KnownDevicesTests : IDisposable
{
    private const string Box = "F4:CA:E5:11:22:30", OtherBox = "F4:CA:E5:99:99:99", Tv = "00:11:32:AA:BB:CC";
    private const string RandomA = "A6:11:22:33:44:55", RandomB = "A6:66:77:88:99:AA";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "PacketWatch.Tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private static NearbyTarget Neighbor(string ip, string? mac, string? host = null, TimeSpan? ago = null) =>
        new(IPAddress.Parse(ip), TargetRoles.Neighbor, host, mac is null ? null : NearbyFakes.Mac(mac), MacVendor.Unknown, ago, ThresholdProfile.Lan);

    private static NearbyTargetsSnapshot Snapshot(string? box, params NearbyTarget[] neighbors) => new(DateTimeOffset.Now,
        new RouteInfo(IPAddress.Parse("192.168.1.25"), "Wi-Fi", null, InterfaceKind.WiFi),
        [Neighbor("192.168.1.254", box) with { Roles = TargetRoles.Gateway | TargetRoles.Dns }, .. neighbors]);

    private static KnownDevice Known(string ip, string? mac, int minutesAgo, string? host = null) => new()
    {
        Network = Box, Address = ip, Mac = mac, HostName = host, LastSeen = DateTimeOffset.Now.AddMinutes(-minutesAgo),
    };

    private sealed class Network : INearbyTargetsProvider, IDeviceDiscovery
    {
        public NearbyTargetsSnapshot Next { get; set; } = null!;
        public IReadOnlyList<DiscoveredDevice> Announced { get; set; } = [];
        public Task<NearbyTargetsSnapshot> GetTargetsAsync(IPAddress? reference, CancellationToken cancellationToken) => Task.FromResult(Next);
        public Task<IReadOnlyList<DiscoveredDevice>> DiscoverAsync(IPAddress source, CancellationToken cancellationToken) => Task.FromResult(Announced);
    }

    private NearbyViewModel Home(Network network) => new(network, _ => Task.CompletedTask, network, new KnownDevicesStore(_folder));

    // ── Accueil ──────────────────────────────────────────────────────────

    [Fact]
    public async Task A_phone_gone_quiet_stays_in_gray_even_after_a_restart_then_comes_back()
    {
        var phone = Neighbor("192.168.1.61", RandomA, "redmi-note-11.home", TimeSpan.FromMinutes(10));
        var network = new Network { Next = Snapshot(Box, phone) };
        using (var first = Home(network))
        {
            await first.ActivateAsync(null);
            Assert.False(first.Targets[1].IsRemembered);
            Assert.False(first.HasRemembered);
        }

        network.Next = Snapshot(Box);
        using var home = Home(network);
        await home.ActivateAsync(null);
        var row = home.Targets[1];
        Assert.True(row.IsRemembered && home.HasRemembered);
        Assert.False(row.IsRecognized);   // icône grise
        Assert.Equal(("redmi-note-11.home", "Téléphone ou tablette", "il y a 10 min", "192.168.1.61"), (row.NameText, row.RoleText, row.SeenText, row.Destination));
        Assert.StartsWith("Déjà vu sur ce réseau", row.DetailText, StringComparison.Ordinal);
        Assert.Equal("1 appareil + 1 déjà vu", home.TargetsCountText);
        Assert.Single(home.LastTargets!.Targets);   // le rapport Excel ne montre que le relevé

        network.Next = Snapshot(Box, phone);
        await home.ActivateAsync(null);
        Assert.False(Assert.Single(home.Targets, t => t.Address.Equals(phone.Address)).IsRemembered);
        Assert.False(home.HasRemembered);
    }

    [Theory]
    [InlineData(OtherBox)]
    [InlineData(null)]
    public async Task Devices_of_another_network_are_not_shown(string? box)
    {
        new KnownDevicesStore(_folder).Add([Known("192.168.1.61", Tv, 5)]);
        using var home = Home(new Network { Next = Snapshot(box, Neighbor("192.168.1.70", RandomB)) });
        await home.ActivateAsync(null);
        Assert.DoesNotContain(home.Targets, t => t.IsRemembered);
        if (box is null) Assert.Single(new KnownDevicesStore(_folder).Load());   // réseau inconnu : rien n'est retenu
    }

    [Fact]
    public async Task An_announced_device_without_mac_address_is_remembered_too()
    {
        var network = new Network { Next = Snapshot(Box), Announced = [new(IPAddress.Parse("192.168.1.40"), new DeviceIdentity(DeviceKind.Printer, "Bureau", "Jet 9010"))] };
        using var home = Home(network);
        await home.ActivateAsync(null);
        Assert.False(home.Targets[1].IsRemembered);

        network.Announced = [];
        await home.ActivateAsync(null);
        var row = home.Targets[1];
        Assert.Equal((true, "Bureau", "Imprimante", "Jet 9010", "—"), (row.IsRemembered, row.NameText, row.RoleText, row.VendorText, row.MacText));
    }

    [Fact]
    public async Task Forgetting_removes_the_gray_rows_and_the_file()
    {
        var store = new KnownDevicesStore(_folder);
        store.Add([Known("192.168.1.61", Tv, 5), Known("192.168.1.62", RandomA, 6)]);
        using var home = Home(new Network { Next = Snapshot(Box) });
        await home.ActivateAsync(null);
        Assert.Equal("1 appareil + 2 déjà vus", home.TargetsCountText);

        home.ForgetDevicesCommand.Execute(null);
        Assert.Single(home.Targets);
        Assert.Equal("1 appareil", home.TargetsCountText);
        Assert.False(home.HasRemembered);
        Assert.False(File.Exists(store.FilePath));
    }

    // ── Rapprochement ────────────────────────────────────────────────────

    [Fact]
    public void A_phone_with_a_new_random_address_is_not_listed_twice_if_its_name_is_known()
    {
        KnownDevice[] known = [Known("192.168.1.61", RandomA, 60, "redmi.home"), Known("192.168.1.62", RandomB, 5, "redmi.home"), Known("192.168.1.63", Tv, 5, "tv.home")];
        Assert.Equal(["192.168.1.62", "192.168.1.63"], KnownDevices.Missing(Snapshot(Box), known, DateTimeOffset.Now).Select(t => t.Address.ToString()).Order());
        Assert.Equal(["192.168.1.63"], KnownDevices.Missing(Snapshot(Box, Neighbor("192.168.1.80", "A6:00:00:00:00:01", "Redmi.home"), Neighbor("192.168.1.81", RandomA, "tv.home")), known, DateTimeOffset.Now)
            .Select(t => t.Address.ToString()));   // adresse du fabricant : deux appareils peuvent porter le même nom
    }

    [Fact]
    public void An_address_taken_by_another_device_is_not_offered_anymore()
    {
        KnownDevice[] known = [Known("192.168.1.61", Tv, 5), Known("192.168.1.62", RandomA, 90), Known("192.168.1.62", RandomB, 30)];
        var missing = KnownDevices.Missing(Snapshot(Box, Neighbor("192.168.1.61", "00:11:32:00:00:01")), known, DateTimeOffset.Now);
        Assert.Equal(NearbyFakes.Mac(RandomB), Assert.Single(missing).Mac);
    }

    // ── Fichier ──────────────────────────────────────────────────────────

    [Fact]
    public void A_silent_device_keeps_what_it_said_and_its_latest_date()
    {
        var store = new KnownDevicesStore(_folder);
        var announced = Known("192.168.1.61", Tv, 5, "tv.home") with { Kind = DeviceKind.Television, DeviceName = "TV du salon", Model = "Vision 55" };
        store.Add([announced]);
        store.Add([Known("192.168.1.90", Tv, 20)]);
        store.Add([Known("fe80::1%12", Tv, 30)]);

        Assert.Equal(announced with { Address = "192.168.1.90" }, Assert.Single(new KnownDevicesStore(_folder).Load()));
        Assert.Single(Directory.GetFiles(_folder));   // pas de fichier temporaire oublié
    }

    [Fact]
    public void Old_devices_are_forgotten_and_the_list_is_limited()
    {
        var store = new KnownDevicesStore(_folder);
        var week = (int)KnownDevicesStore.MaxAge.TotalMinutes;
        Assert.Equal("192.168.1.2", Assert.Single(store.Add([Known("192.168.1.1", null, week + 1), Known("192.168.1.2", null, week - 1)])).Address);

        store.Add([.. Enumerable.Range(0, KnownDevicesStore.MaxDevices + 5).Select(i => Known($"10.0.{i / 250}.{i % 250 + 1}", null, i))]);
        Assert.Equal(KnownDevicesStore.MaxDevices, store.Load().Count);
    }

    [Fact]
    public void Unreadable_content_is_ignored()
    {
        Directory.CreateDirectory(_folder);
        var store = new KnownDevicesStore(_folder);
        File.WriteAllText(store.FilePath!, "{ abîmé");
        Assert.Empty(store.Load());
        Assert.Empty(KnownDevices.Missing(Snapshot(Box), [Known("pas une adresse", null, 1), Known("192.168.1.5", "zz", 1)], DateTimeOffset.Now));
        new KnownDevicesStore(Path.Combine(_folder, "absent")).Clear();
    }
}

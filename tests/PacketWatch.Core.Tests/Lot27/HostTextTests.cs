using System.Net;
using System.Net.NetworkInformation;
using PacketWatch.App;
using PacketWatch.App.ViewModels;
using PacketWatch.Core.Export;
using PacketWatch.Core.Host;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Tests.Lot26;
using PacketWatch.Core.Wifi;

namespace PacketWatch.Core.Tests.Lot27;

/// <summary>Libellés des événements (lot 27), marquages, mode dégradé Linux, <c>--no-host</c> dans les onglets.</summary>
public class HostTextTests
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 25, 20, 0, 0, TimeSpan.Zero);

    private static HostEvent E(HostEventKind kind, string? previous = null, string? current = null) => new(T0, kind, "eth", previous, current);

    public static TheoryData<HostEvent, string> Labels => new()
    {
        { E(HostEventKind.LinkDown), "Lien coupé" },
        { E(HostEventKind.LinkDown) with { Duration = TimeSpan.FromSeconds(8) }, "Lien coupé (8 s)" },
        { E(HostEventKind.LinkUp), "Lien rétabli" },
        { E(HostEventKind.SpeedChanged, "1 Gb/s", "100 Mb/s"), "Vitesse changée : 1 Gb/s → 100 Mb/s" },
        { E(HostEventKind.AddressChanged, "192.168.1.50", null), "Adresse changée : 192.168.1.50 → ∅" },
        { E(HostEventKind.GatewayChanged, "192.168.1.254", "192.168.1.1"), "Passerelle changée : 192.168.1.254 → 192.168.1.1" },
        { E(HostEventKind.DnsChanged, "1.1.1.1", "8.8.8.8"), "DNS changés : 1.1.1.1 → 8.8.8.8" },
        { E(HostEventKind.DhcpRenewed), "Bail DHCP renouvelé" },
        { E(HostEventKind.OutputInterfaceChanged, "Ethernet", "Wi-Fi"), "Interface de sortie changée : Ethernet → Wi-Fi" },
        { E(HostEventKind.VpnUp, "Ethernet", "WireGuard"), "VPN monté : WireGuard" },
        { E(HostEventKind.VpnDown, "WireGuard", "Ethernet"), "VPN tombé : WireGuard" },
        { E(HostEventKind.AdapterErrors) with { CounterDelta = new AdapterCounters(1, null, 2, 0) }, "Erreurs de carte : 1 reçu en erreur · 2 envoyés en erreur" },
        { E(HostEventKind.GatewayMacChanged, "68:A3:78:11:22:33", "AA:BB:CC:00:11:22"), "MAC de la passerelle changée : 68:A3:78:11:22:33 → AA:BB:CC:00:11:22" },
        { E(HostEventKind.WifiSignalWeak, null, "−80 dBm"), "Signal Wi-Fi faible : −80 dBm" },
        { E(HostEventKind.ResumedFromSleep) with { Duration = TimeSpan.FromSeconds(95) }, "Retour de veille (1 min 35 s)" },
    };

    [Theory]
    [MemberData(nameof(Labels))]
    public void Event_labels(HostEvent e, string expected) => Assert.Equal(expected, HostText.Label(e));

    [Fact]
    public void Every_kind_and_category_has_a_french_label()
    {
        foreach (var kind in Enum.GetValues<HostEventKind>())
            Assert.NotEqual(kind.ToString(), HostText.Label(E(kind)));
        Assert.Equal(["lien réseau", "Wi-Fi", "adresse / DHCP", "VPN / interface de sortie", "erreurs de la carte", "mise en veille"],
            Enum.GetValues<HostEventCategory>().Select(HostText.Category));
    }

    [Fact]
    public void Value_formatting()
    {
        Assert.Equal("1 Gb/s", HostText.Speed(1_000_000_000));
        Assert.Equal("2,5 Gb/s", HostText.Speed(2_500_000_000));
        Assert.Equal("100 Mb/s", HostText.Speed(100_000_000));
        Assert.Null(HostText.Speed(null));
        Assert.Null(HostText.Speed(-1));
        Assert.Equal("−75 dBm", HostText.Dbm(-75));
        Assert.Equal("aucune erreur", HostText.Counters(AdapterCounters.Unavailable));
        Assert.Equal("68:A3:78:11:22:33", HostText.Mac([0x68, 0xA3, 0x78, 0x11, 0x22, 0x33]));
        Assert.Null(HostText.Mac([0, 0, 0, 0, 0, 0]));
        Assert.Equal("réseau masqué (F4:CA:E5:11:22:33)", HostText.Wifi(new HostWifiState(null, "F4:CA:E5:11:22:33", -50, 6)));
    }

    [Fact]
    public void Marker_label_uses_the_host_text()
    {
        var e = E(HostEventKind.LinkDown) with { Duration = TimeSpan.FromSeconds(8) };
        Assert.Equal("Lien coupé (8 s)", MarkerLabels.For(new SessionMarker(10, 2000, MarkerKind.HostEvent, HostEvent: e)));
        Assert.Equal("Événement du poste", MarkerLabels.For(new SessionMarker(10, 2000, MarkerKind.HostEvent)));
        Assert.Equal("Pause", MarkerLabels.For(new SessionMarker(10, 2000, MarkerKind.Paused))); // inchangé
    }

    [Fact]
    public void Linux_degraded_mode_reads_without_dhcp_or_wifi()
    {
        var reader = new SystemHostCardReader();
        if (OperatingSystem.IsWindows())
        {
            Assert.True(reader.SupportsDhcp);
            return;
        }

        Assert.False(reader.SupportsDhcp);
        Assert.Null(new WlanHostWifiReader().Read(Guid.NewGuid().ToString()));
        Assert.Null(reader.Read("carte-inexistante"));

        var nic = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault();
        if (nic is null) return;
        var r = reader.Read(nic.Id)!;
        Assert.Equal(nic.Id, r.Id);
        Assert.All(r.Addresses, a => Assert.Null(a.LeaseSeconds));
        Assert.Null(r.DhcpEnabled);
        Assert.Null(r.LeaseSeconds);
    }

    [Fact]
    public void Linux_mac_comes_from_the_neighbor_table()
    {
        var b = new HostBench();
        b.Cards.SupportsDhcp = false;
        b.Cards.Set(HostBench.Ethernet() with { DhcpEnabled = null, DhcpServer = null, Counters = new AdapterCounters(0, 0, null, null) });
        using var p = b.Poller();
        Assert.Equal("68:A3:78:11:22:33", p.Current!.GatewayMac);
        Assert.Null(p.Current.DhcpServer);
        Assert.Null(p.Current.Counters.SentErrors);
    }

    [Fact]
    public void Real_registry_finds_no_card_for_an_unknown_route()
    {
        var registry = new HostMonitorRegistry();
        Assert.Null(registry.FindInterfaceId(new RouteInfo(IPAddress.Parse("203.0.113.77"), "carte-inexistante", null, InterfaceKind.Unknown)));
        Assert.Equal(0, registry.ActiveCount);
    }

    // ---- --no-host dans les onglets (App)

    private sealed class NoNearby : INearbyTargetsProvider
    {
        public Task<NearbyTargetsSnapshot> GetTargetsAsync(IPAddress? reference, CancellationToken cancellationToken) =>
            new TaskCompletionSource<NearbyTargetsSnapshot>().Task.WaitAsync(cancellationToken);
    }

    private sealed class NoWifi : IWifiScanner
    {
        public Task<WifiScanResult> ScanAsync(bool refresh, CancellationToken cancellationToken) =>
            new TaskCompletionSource<WifiScanResult>().Task.WaitAsync(cancellationToken);
    }

    private static MainWindowViewModel Window(TestTabsTests.FakeFactory factory) =>
        new(factory, a => a(), _ => Task.FromResult<ExportResult?>(null), new NoNearby(), new NoWifi(), null,
            new TestTabsTests.StubCatalog(true));

    [Fact]
    public async Task No_host_applies_to_every_tab_and_is_recalled_in_the_tooltip()
    {
        var factory = new TestTabsTests.FakeFactory();
        var vm = Window(factory);
        vm.ApplyCommandLine(CommandLineOptions.Parse(["--no-host"]));
        foreach (var d in new[] { "8.8.8.8", "1.1.1.1" })
        {
            var tab = vm.OpenTestTab(d, null)!;
            await tab.StartCommand.ExecuteAsync(null);
            Assert.Contains("relevé du poste désactivé", tab.IntervalTooltip, StringComparison.Ordinal);
        }

        Assert.All(factory.Sessions, s => Assert.False(s.Options.Host.Enabled));
        Assert.Contains("relevé du poste désactivé", vm.IntervalTooltip, StringComparison.Ordinal);
        Assert.Null(vm.Notice);
        await vm.DisposeAsync();
    }

    [Fact]
    public async Task Host_is_enabled_by_default_in_tabs()
    {
        var factory = new TestTabsTests.FakeFactory();
        var vm = Window(factory);
        vm.ApplyCommandLine(CommandLineOptions.Parse([]));
        var tab = vm.OpenTestTab("8.8.8.8", null)!;
        await tab.StartCommand.ExecuteAsync(null);
        Assert.True(factory.Sessions.Single().Options.Host.Enabled);
        Assert.DoesNotContain("poste", tab.IntervalTooltip, StringComparison.Ordinal);
        await vm.DisposeAsync();
    }
}

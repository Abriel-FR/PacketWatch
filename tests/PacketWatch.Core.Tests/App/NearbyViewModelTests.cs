using System.Net;
using System.Net.NetworkInformation;
using PacketWatch.App.ViewModels;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Tests.Wifi;
using PacketWatch.Core.Wifi;

namespace PacketWatch.Core.Tests.AppViewModels;

/// <summary>Lot 17 : onglet « Réseaux à proximité » (ViewModel, sans fenêtre).</summary>
public sealed class NearbyViewModelTests
{
    private static readonly RouteInfo Route = new(IPAddress.Parse("192.168.1.25"), "Wi-Fi", "Intel AX201", InterfaceKind.WiFi);

    private static NearbyTarget T(string ip, TargetRoles roles, string? host = null, string? mac = null, MacVendor? vendor = null,
                                  TimeSpan? ago = null, ThresholdProfile? profile = null) =>
        new(IPAddress.Parse(ip), roles, host, mac is null ? null : PhysicalAddress.Parse(mac.Replace(':', '-')),
            vendor ?? MacVendor.Unknown, ago, profile ?? ThresholdProfile.Lan);

    private static NearbyTargetsSnapshot Snapshot(params NearbyTarget[] targets) => new(DateTimeOffset.Now, Route, targets);

    private static NearbyTargetsSnapshot DefaultSnapshot() => Snapshot(
        T("192.168.1.254", TargetRoles.Gateway | TargetRoles.Dns | TargetRoles.Dhcp, "box.lan", "F4:CA:E5:11:22:30", new MacVendor("Freebox SAS", false), TimeSpan.FromSeconds(3)),
        T("192.168.1.32", TargetRoles.Neighbor, null, "A6:11:22:33:44:55", new MacVendor(null, true), TimeSpan.FromSeconds(21)),
        T("8.8.8.8", TargetRoles.InternetLandmark, "dns.google", profile: ThresholdProfile.Internet),
        T("9.9.9.9", TargetRoles.InternetLandmark | TargetRoles.Dns, profile: ThresholdProfile.Internet));

    private static WifiScanResult SyntheticWifi() =>
        WifiFixtures.Scanner(WifiFixtures.Api(WifiFixtures.Synthetic)).ScanAsync(false, CancellationToken.None).GetAwaiter().GetResult();

    private sealed class Harness
    {
        public FakeTargets Targets { get; } = new();
        public FakeWifi Wifi { get; } = new();
        public List<string> Tested { get; } = [];
        public List<string> Opened { get; } = [];
        public NearbyViewModel Vm { get; }

        public Harness(NearbyTargetsSnapshot? snapshot = null, WifiScanResult? wifi = null)
        {
            Targets.Next = snapshot ?? DefaultSnapshot();
            Wifi.Next = wifi ?? SyntheticWifi();
            Vm = new NearbyViewModel(Targets, Wifi, d => { Tested.Add(d); return Task.CompletedTask; }, Opened.Add);
        }
    }

    private sealed class FakeTargets : INearbyTargetsProvider
    {
        public NearbyTargetsSnapshot Next { get; set; } = null!;
        public TaskCompletionSource? Gate { get; set; }
        public Exception? Throws { get; set; }
        public List<IPAddress?> References { get; } = [];
        public CancellationToken LastToken { get; private set; }

        public async Task<NearbyTargetsSnapshot> GetTargetsAsync(IPAddress? reference, CancellationToken cancellationToken)
        {
            References.Add(reference);
            LastToken = cancellationToken;
            if (Gate is { } g) await g.Task.WaitAsync(cancellationToken);
            if (Throws is { } ex) throw ex;
            return Next;
        }
    }

    private sealed class FakeWifi : IWifiScanner
    {
        public WifiScanResult Next { get; set; } = null!;
        public TaskCompletionSource? Gate { get; set; }
        public List<bool> Refreshes { get; } = [];
        public CancellationToken LastToken { get; private set; }

        public async Task<WifiScanResult> ScanAsync(bool refresh, CancellationToken cancellationToken)
        {
            Refreshes.Add(refresh);
            LastToken = cancellationToken;
            if (Gate is { } g) await g.Task.WaitAsync(cancellationToken);
            return Next;
        }
    }

    // ── Cibles ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Activation_lists_targets_with_roles_names_and_details()
    {
        var h = new Harness();
        await h.Vm.ActivateAsync(IPAddress.Parse("8.8.8.8"));

        Assert.Equal([IPAddress.Parse("8.8.8.8")], h.Targets.References);
        Assert.Equal(4, h.Vm.Targets.Count);
        Assert.Null(h.Vm.TargetsStatus);
        Assert.False(h.Vm.IsLoadingTargets);
        Assert.StartsWith("relevé à ", h.Vm.TargetsTimeText);
        Assert.True(h.Vm.RefreshTargetsCommand.CanExecute(null));

        var gw = h.Vm.Targets[0];
        Assert.Equal("Passerelle · DNS · DHCP", gw.RoleText);
        Assert.Equal("box.lan · Freebox SAS", gw.NameText);
        Assert.True(gw.HasHostName);
        Assert.Equal("box.lan", gw.TitleText);
        Assert.Equal($"{gw.Destination} · Freebox SAS", gw.SubtitleText);
        Assert.Equal("Route par défaut · Wi-Fi · Vu il y a 3 s · MAC F4:CA:E5:11:22:30", gw.DetailText);
        Assert.Equal("Profil LAN", gw.ProfileText);

        var random = h.Vm.Targets[1];
        Assert.Equal("Équipement voisin", random.RoleText);
        Assert.Equal("Nom inconnu · adresse aléatoire possible", random.NameText);
        Assert.False(random.HasHostName);
        Assert.Equal(random.Destination, random.TitleText);
        Assert.Equal(random.NameText, random.SubtitleText);
        Assert.Equal("Vu il y a 21 s · MAC A6:11:22:33:44:55", random.DetailText);

        Assert.Equal("Repère Internet", h.Vm.Targets[2].RoleText);
        Assert.Equal("dns.google", h.Vm.Targets[2].NameText);
        Assert.Equal("DNS public", h.Vm.Targets[2].DetailText);
        Assert.Equal("Profil Internet", h.Vm.Targets[2].ProfileText);
        Assert.Equal("DNS · repère", h.Vm.Targets[3].RoleText);
        Assert.Equal("Machine : 192.168.1.25 · Wi-Fi · Freebox-Maison (5 GHz)", h.Vm.MachineText);
    }

    [Fact]
    public async Task Current_target_shows_test_in_progress_and_follows_the_test()
    {
        var h = new Harness();
        h.Vm.SetCurrentTarget(IPAddress.Parse("8.8.8.8"));
        await h.Vm.ActivateAsync(null);

        Assert.True(h.Vm.Targets[2].IsCurrent);
        Assert.Equal("Test en cours", h.Vm.Targets[2].ActionText);
        Assert.Equal("Tester", h.Vm.Targets[0].ActionText);

        h.Vm.SetCurrentTarget(IPAddress.Parse("::ffff:192.168.1.254"));   // IPv4 mappée
        Assert.True(h.Vm.Targets[0].IsCurrent);
        Assert.False(h.Vm.Targets[2].IsCurrent);

        h.Vm.SetCurrentTarget(null);
        Assert.All(h.Vm.Targets, t => Assert.False(t.IsCurrent));
    }

    [Fact]
    public async Task Tester_runs_the_test_on_the_target_but_not_on_the_current_one()
    {
        var h = new Harness();
        await h.Vm.ActivateAsync(null);
        h.Vm.SetCurrentTarget(IPAddress.Parse("8.8.8.8"));

        await h.Vm.TestTargetCommand.ExecuteAsync(h.Vm.Targets[0]);
        await h.Vm.TestTargetCommand.ExecuteAsync(h.Vm.Targets[2]);

        Assert.Equal(["192.168.1.254"], h.Tested);
    }

    [Fact]
    public async Task Link_local_target_keeps_its_zone_for_the_test()
    {
        var ll = IPAddress.Parse("fe80::1");
        ll.ScopeId = 12;
        var h = new Harness(new NearbyTargetsSnapshot(DateTimeOffset.Now, Route,
            [new NearbyTarget(ll, TargetRoles.Gateway, null, null, MacVendor.Unknown, null, ThresholdProfile.Lan)]));
        await h.Vm.ActivateAsync(null);

        Assert.Equal("Passerelle IPv6", h.Vm.Targets[0].RoleText);
        Assert.Equal("fe80::1%12", h.Vm.Targets[0].Destination);
        await h.Vm.TestTargetCommand.ExecuteAsync(h.Vm.Targets[0]);
        Assert.Equal(["fe80::1%12"], h.Tested);
    }

    [Fact]
    public async Task Closing_the_tab_cancels_the_reading_and_ignores_its_late_result()
    {
        var h = new Harness();
        h.Targets.Gate = new TaskCompletionSource();
        h.Wifi.Gate = new TaskCompletionSource();
        var activation = h.Vm.ActivateAsync(null);

        Assert.True(h.Vm.IsLoadingTargets);
        Assert.True(h.Vm.IsScanning);
        Assert.Equal("Relevé des cibles en cours…", h.Vm.TargetsStatus);

        h.Vm.Deactivate();
        await activation;

        Assert.True(h.Targets.LastToken.IsCancellationRequested);
        Assert.True(h.Wifi.LastToken.IsCancellationRequested);
        Assert.False(h.Vm.IsLoadingTargets);
        Assert.False(h.Vm.IsScanning);
        Assert.Empty(h.Vm.Targets);
        Assert.Empty(h.Vm.WifiRows);
    }

    [Fact]
    public async Task Reopening_the_tab_refreshes_the_list()
    {
        var h = new Harness();
        await h.Vm.ActivateAsync(null);
        h.Vm.Deactivate();
        h.Targets.Next = Snapshot(T("10.0.0.1", TargetRoles.Gateway));
        await h.Vm.ActivateAsync(null);

        Assert.Single(h.Vm.Targets);
        Assert.Equal([false, false], h.Wifi.Refreshes);
    }

    [Fact]
    public async Task Disposed_view_model_starts_nothing()
    {
        var h = new Harness();
        h.Vm.Dispose();
        await h.Vm.ActivateAsync(null);

        Assert.Empty(h.Targets.References);
        Assert.Empty(h.Wifi.Refreshes);
    }

    [Fact]
    public async Task Provider_failure_shows_a_message_not_an_exception()
    {
        var h = new Harness();
        h.Targets.Throws = new InvalidOperationException("boom");
        await h.Vm.ActivateAsync(null);

        Assert.Empty(h.Vm.Targets);
        Assert.Equal("Relevé des cibles impossible pour le moment.", h.Vm.TargetsStatus);
    }

    // ── Wi-Fi ────────────────────────────────────────────────────────────

    [Fact]
    public async Task Synthetic_fixtures_fill_the_table_with_connected_network_first()
    {
        var h = new Harness();
        await h.Vm.ActivateAsync(null);

        Assert.True(h.Vm.ShowWifiTable);
        Assert.False(h.Vm.HasWifiMessage);
        Assert.True(h.Vm.ShowWindowsNote);
        Assert.Equal(9, h.Vm.WifiRows.Count);
        Assert.StartsWith("9 points d'accès · analyse à ", h.Vm.WifiHeaderText, StringComparison.Ordinal);

        var connected = h.Vm.WifiRows[0];
        Assert.True(connected.IsConnected);
        Assert.True(connected.CanTestGateway);
        Assert.Equal("Freebox-Maison", connected.SsidText);
        Assert.Equal("F4:CA:E5:11:22:33", connected.BssidText);
        Assert.Equal("5 GHz · 36", connected.BandText);
        Assert.Equal("-48 dBm", connected.SignalText);
        Assert.Same(NearbyBrushes.Good, connected.SignalBrush);
        Assert.Same(NearbyBrushes.ConnectedRow, connected.RowBackground);
        Assert.All(h.Vm.WifiRows.Skip(1), r => Assert.False(r.CanTestGateway));

        var hidden = Assert.Single(h.Vm.WifiRows, r => r.Network.IsHidden);
        Assert.Equal("(réseau masqué)", hidden.SsidText);
        Assert.Same(NearbyBrushes.Muted, hidden.SsidBrush);

        var open = Assert.Single(h.Vm.WifiRows, r => r.Network.IsOpen);
        Assert.Equal("Ouvert", open.SecurityText);
        Assert.Same(NearbyBrushes.Bad, open.SecurityBrush);

        Assert.Contains(h.Vm.WifiRows, r => r.ModelText == DisplayFormat.None && r.ModelBrush == NearbyBrushes.Silent);
        Assert.Contains(h.Vm.WifiRows, r => r.ModelText != DisplayFormat.None);
    }

    [Fact]
    public async Task Channels_show_both_bands_connected_channel_in_blue_and_the_summary()
    {
        var h = new Harness();
        await h.Vm.ActivateAsync(null);
        var wifi = h.Wifi.Next;

        Assert.True(h.Vm.ShowChannels);
        Assert.Equal(["2,4 GHz", "5 GHz"], h.Vm.Bands.Select(b => b.Name));
        var five = h.Vm.Bands[1];
        var own = Assert.Single(five.Bars, b => b.IsConnected && b.ChannelText == "36");
        Assert.Same(NearbyBrushes.Connected, own.Brush);
        Assert.All(h.Vm.Bands.SelectMany(b => b.Bars), b => Assert.InRange(b.BarHeight, 0, NearbyFormat.MaxBarHeight));
        Assert.All(h.Vm.Bands.SelectMany(b => b.Bars).Where(b => b.Count == 0), b => Assert.Equal("", b.CountText));
        Assert.StartsWith("votre canal 36", five.Verdict, StringComparison.Ordinal);
        Assert.Equal(WifiChannelAnalyzer.Summarize(wifi.Networks, wifi.Channels), h.Vm.ChannelSummary);
    }

    [Fact]
    public async Task Refresh_scans_with_an_indicator_and_cannot_be_run_twice()
    {
        var h = new Harness();
        await h.Vm.ActivateAsync(null);
        h.Wifi.Gate = new TaskCompletionSource();

        var refresh = h.Vm.RefreshWifiCommand.ExecuteAsync(null);
        Assert.True(h.Vm.IsScanning);
        Assert.Equal("Balayage en cours…", h.Vm.ScanningText);
        Assert.False(h.Vm.RefreshWifiCommand.CanExecute(null));

        h.Wifi.Gate.SetResult();
        await refresh;
        Assert.False(h.Vm.IsScanning);
        Assert.True(h.Vm.RefreshWifiCommand.CanExecute(null));
        Assert.Equal([false, true], h.Wifi.Refreshes);
    }

    [Fact]
    public async Task Band_filter_keeps_only_the_chosen_band()
    {
        var h = new Harness();
        await h.Vm.ActivateAsync(null);

        h.Vm.SetFilterCommand.Execute("2.4");
        Assert.True(h.Vm.IsFilter24);
        Assert.NotEmpty(h.Vm.WifiRows);
        Assert.All(h.Vm.WifiRows, r => Assert.Equal(WifiBand.Band2_4GHz, r.Network.Band));

        h.Vm.SetFilterCommand.Execute("all");
        Assert.Equal(9, h.Vm.WifiRows.Count);
    }

    [Fact]
    public async Task Test_gateway_uses_the_gateway_of_the_connected_network()
    {
        var h = new Harness();
        await h.Vm.ActivateAsync(null);
        await h.Vm.TestGatewayCommand.ExecuteAsync(null);
        Assert.Equal(["192.168.1.254"], h.Tested);
    }

    [Theory]
    [InlineData(WifiAvailability.NoAdapter, "Aucune carte Wi-Fi sur cette machine.")]
    [InlineData(WifiAvailability.ServiceStopped, "Service Wi-Fi arrêté.")]
    [InlineData(WifiAvailability.ServiceMissing, "Service Wi-Fi absent.")]
    [InlineData(WifiAvailability.Failed, "Analyse Wi-Fi impossible pour le moment.")]
    public async Task Each_unavailability_shows_a_clean_message(WifiAvailability availability, string title)
    {
        var h = new Harness(wifi: WifiScanResult.Unavailable(availability, DateTimeOffset.Now));
        await h.Vm.ActivateAsync(null);

        Assert.True(h.Vm.HasWifiMessage);
        Assert.Equal(title, h.Vm.WifiMessageTitle);
        Assert.NotEmpty(h.Vm.WifiMessageDetail);
        Assert.False(h.Vm.ShowWifiTable);
        Assert.False(h.Vm.ShowChannels);
        Assert.False(h.Vm.ShowLocationLink);
        Assert.False(h.Vm.CanTestConnectionGateway);
        Assert.True(h.Vm.ShowWindowsNote);
        Assert.Equal(4, h.Vm.Targets.Count);
    }

    [Fact]
    public async Task Location_denied_offers_the_settings_link_and_the_known_gateway()
    {
        var connection = new WifiConnection("Freebox-Maison", null, "Wi-Fi", IPAddress.Parse("192.168.1.254"));
        var h = new Harness(wifi: new WifiScanResult(WifiAvailability.LocationDenied, DateTimeOffset.Now, [], [], connection));
        await h.Vm.ActivateAsync(null);

        Assert.True(h.Vm.HasWifiMessage);
        Assert.True(h.Vm.ShowLocationLink);
        Assert.True(h.Vm.CanTestConnectionGateway);
        Assert.Equal("Connecté à « Freebox-Maison » (Wi-Fi) · passerelle 192.168.1.254", h.Vm.ConnectionText);

        h.Vm.OpenLocationSettingsCommand.Execute(null);
        h.Vm.OpenWifiSettingsCommand.Execute(null);
        Assert.Equal(["ms-settings:privacy-location", "ms-settings:network-wifi"], h.Opened);

        await h.Vm.TestGatewayCommand.ExecuteAsync(null);
        Assert.Equal(["192.168.1.254"], h.Tested);
    }

    [Fact]
    public async Task Location_denied_without_known_connection_has_no_gateway_action()
    {
        var h = new Harness(wifi: WifiScanResult.Unavailable(WifiAvailability.LocationDenied, DateTimeOffset.Now));
        await h.Vm.ActivateAsync(null);

        Assert.True(h.Vm.ShowLocationLink);
        Assert.False(h.Vm.CanTestConnectionGateway);
        Assert.Null(h.Vm.ConnectionText);
    }

    [Fact]
    public async Task Unsupported_platform_keeps_the_targets_and_hides_the_windows_note()
    {
        var h = new Harness(wifi: WifiScanResult.Unavailable(WifiAvailability.UnsupportedPlatform, DateTimeOffset.Now));
        await h.Vm.ActivateAsync(null);

        Assert.True(h.Vm.HasWifiMessage);
        Assert.Contains("non disponible", h.Vm.WifiMessageTitle, StringComparison.Ordinal);
        if (OperatingSystem.IsLinux()) Assert.Equal("Wi-Fi non disponible sous Linux.", h.Vm.WifiMessageTitle);
        Assert.False(h.Vm.ShowWindowsNote);
        Assert.Equal(4, h.Vm.Targets.Count);
    }

    [Fact]
    public async Task Available_without_network_invites_to_refresh()
    {
        var h = new Harness(wifi: new WifiScanResult(WifiAvailability.Available, DateTimeOffset.Now, [], [], null));
        await h.Vm.ActivateAsync(null);

        Assert.False(h.Vm.HasWifiMessage);
        Assert.False(h.Vm.ShowWifiTable);
        Assert.False(h.Vm.ShowChannels);
        Assert.StartsWith("Aucun réseau Wi-Fi détecté", h.Vm.WifiEmptyText, StringComparison.Ordinal);
    }

    // ── Libellés ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData(TargetRoles.Gateway, "192.168.1.1", "Passerelle")]
    [InlineData(TargetRoles.Gateway, "fe80::1", "Passerelle IPv6")]
    [InlineData(TargetRoles.Dns, "192.168.1.1", "DNS")]
    [InlineData(TargetRoles.Dhcp | TargetRoles.Dns, "192.168.1.1", "DNS · DHCP")]
    [InlineData(TargetRoles.Neighbor, "192.168.1.9", "Équipement voisin")]
    [InlineData(TargetRoles.InternetLandmark, "8.8.8.8", "Repère Internet")]
    [InlineData(TargetRoles.Dns | TargetRoles.InternetLandmark, "1.1.1.1", "DNS · repère")]
    public void Role_labels(TargetRoles roles, string ip, string expected) =>
        Assert.Equal(expected, NearbyFormat.Role(roles, IPAddress.Parse(ip)));

    [Theory]
    [InlineData(null, "—")]
    [InlineData(1201.0, "1201 Mbit/s")]
    [InlineData(433.3, "433,3 Mbit/s")]
    [InlineData(72.2, "72,2 Mbit/s")]
    public void Rate_format(double? mbps, string expected) => Assert.Equal(expected, NearbyFormat.Rate(mbps));

    [Theory]
    [InlineData("Archer", "C6", "Archer C6")]
    [InlineData("Livebox 6", "6", "Livebox 6")]
    [InlineData(null, "F@st 5330b", "F@st 5330b")]
    [InlineData(" ", null, null)]
    public void Model_from_wps(string? name, string? number, string? expected) =>
        Assert.Equal(expected, NearbyFormat.Model(new WpsDeviceInfo("X", name, number, null)));

    [Theory]
    [InlineData(8, "8 s")]
    [InlineData(150, "2 min")]
    [InlineData(7300, "2 h")]
    [InlineData(200000, "2 j")]
    public void Seen_ago(int seconds, string expected) => Assert.Equal(expected, NearbyFormat.Ago(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void Vendor_label()
    {
        Assert.Equal("HP Inc.", NearbyFormat.Vendor(new MacVendor("HP Inc.", false)));
        Assert.Equal("adresse aléatoire possible", NearbyFormat.Vendor(new MacVendor(null, true)));
        Assert.Null(NearbyFormat.Vendor(MacVendor.Unknown));
    }

    [Fact]
    public void Every_availability_has_a_message()
    {
        foreach (var a in Enum.GetValues<WifiAvailability>())
        {
            var m = NearbyFormat.Availability(a);
            if (a == WifiAvailability.Available) Assert.Null(m);
            else Assert.False(string.IsNullOrWhiteSpace(m?.Title));
        }
    }
}

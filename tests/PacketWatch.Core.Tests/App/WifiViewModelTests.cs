using System.Net;
using PacketWatch.App.ViewModels;
using PacketWatch.Core.Tests.Wifi;
using PacketWatch.Core.Wifi;
using static PacketWatch.Core.Tests.Wifi.WifiIe;

namespace PacketWatch.Core.Tests.AppViewModels;

/// <summary>Onglet « Wi-Fi » (ViewModel, sans fenêtre).</summary>
public sealed class WifiViewModelTests
{
    private static WifiScanResult SyntheticWifi() =>
        WifiFixtures.Scanner(WifiFixtures.Api(WifiFixtures.Synthetic)).ScanAsync(false, CancellationToken.None).GetAwaiter().GetResult();

    private sealed class Harness
    {
        public FakeWifi Wifi { get; } = new();
        public List<string> Tested { get; } = [];
        public List<string> Opened { get; } = [];
        public WifiViewModel Vm { get; }

        public Harness(WifiScanResult? wifi = null, OtherRoute? otherRoute = null)
        {
            Wifi.Next = wifi ?? SyntheticWifi();
            Vm = new WifiViewModel(Wifi, d => { Tested.Add(d.Destination); return Task.CompletedTask; }, Opened.Add, () => otherRoute);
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

    [Fact]
    public async Task Closing_the_tab_cancels_the_scan_and_ignores_its_late_result()
    {
        var h = new Harness();
        h.Wifi.Gate = new TaskCompletionSource();
        var activation = h.Vm.ActivateAsync();
        Assert.True(h.Vm.IsScanning);

        h.Vm.Deactivate();
        await activation;

        Assert.True(h.Wifi.LastToken.IsCancellationRequested);
        Assert.False(h.Vm.IsScanning);
        Assert.Empty(h.Vm.WifiRows);
    }

    [Fact]
    public async Task Reopening_the_tab_reads_the_list_again_without_a_new_scan()
    {
        var h = new Harness();
        await h.Vm.ActivateAsync();
        h.Vm.Deactivate();
        await h.Vm.ActivateAsync();
        Assert.Equal([false, false], h.Wifi.Refreshes);
    }

    [Fact]
    public async Task Disposed_view_model_starts_nothing()
    {
        var h = new Harness();
        h.Vm.Dispose();
        await h.Vm.ActivateAsync();
        Assert.Empty(h.Wifi.Refreshes);
    }

    private static WifiScanResult Scan(params WifiNetwork[] networks) => new(WifiAvailability.Available, DateTimeOffset.Now, networks,
        WifiChannelAnalyzer.Instance.ComputeOccupancy(networks), null);

    [Fact]
    public async Task Synthetic_fixtures_fill_the_list_strongest_signal_first()
    {
        var h = new Harness();
        await h.Vm.ActivateAsync();

        Assert.True(h.Vm.IsAvailable);
        Assert.False(h.Vm.IsUnavailable);
        Assert.Equal(9, h.Vm.WifiRows.Count);
        Assert.StartsWith("9 points d'accès, analyse à ", h.Vm.CountText, StringComparison.Ordinal);
        Assert.Equal(h.Vm.WifiRows.Select(r => r.Network.RssiDbm).OrderDescending(), h.Vm.WifiRows.Select(r => r.Network.RssiDbm));

        var connected = Assert.Single(h.Vm.WifiRows, r => r.IsConnected);
        Assert.Equal("Freebox-Maison", connected.SsidText);
        Assert.Equal("F4:CA:E5:11:22:33", connected.BssidText);
        Assert.Equal("5 GHz, canal 36", connected.BandText);
        Assert.Equal("-48 dBm", connected.SignalText);
        Assert.Same(NearbyBrushes.Good, connected.SignalBrush);
        Assert.Same(NearbyBrushes.ConnectedRow, connected.RowBackground);
        Assert.Equal("Freebox-Maison", h.Vm.Own!.SsidText);
        Assert.Equal("Tester la box", h.Vm.TestBoxText);

        var hidden = Assert.Single(h.Vm.WifiRows, r => r.Network.IsHidden);
        Assert.Equal("(réseau masqué)", hidden.SsidText);
        Assert.Same(NearbyBrushes.Muted, hidden.SsidBrush);

        var open = Assert.Single(h.Vm.WifiRows, r => r.Network.IsOpen);
        Assert.Equal("Ouvert", open.SecurityText);
        Assert.Same(NearbyBrushes.Bad, open.SecurityBrush);
    }

    [Fact]
    public async Task Six_ghz_appears_only_when_a_network_is_received_there()
    {
        var h = new Harness(Scan(Network(WifiBand.Band2_4GHz, 6), Network(WifiBand.Band6GHz, 37, 80)));
        await h.Vm.ActivateAsync();
        Assert.True(h.Vm.Has6GHz);
        Assert.Equal(["2,4 GHz", "5 GHz", "6 GHz"], h.Vm.Bands.Select(b => b.Name));
        h.Vm.SetFilterCommand.Execute("6");
        Assert.Single(h.Vm.WifiRows);

        // Le réseau 6 GHz disparaît : son filtre ne reste pas actif sans bouton pour en sortir.
        h.Wifi.Next = Scan(Network(WifiBand.Band2_4GHz, 6));
        await h.Vm.RefreshWifiCommand.ExecuteAsync(null);
        Assert.False(h.Vm.Has6GHz);
        Assert.Equal(["2,4 GHz", "5 GHz"], h.Vm.Bands.Select(b => b.Name));
        Assert.True(h.Vm.IsFilterAll);
        Assert.Single(h.Vm.WifiRows);
    }

    [Fact]
    public async Task A_band_lists_its_free_channels()
    {
        var h = new Harness(Scan(Network(WifiBand.Band5GHz, 36, 80), Network(WifiBand.Band5GHz, 100, 80)));
        await h.Vm.ActivateAsync();
        Assert.Equal("· aucun réseau", h.Vm.Bands[0].Caption);
        Assert.Equal("· 2 réseaux, canaux 52 à 64 et 116 à 165 libres", h.Vm.Bands[1].Caption);
    }

    [Fact]
    public async Task A_busy_channel_names_the_freer_one_and_marks_it_on_the_chart()
    {
        var h = new Harness(Scan(Network(WifiBand.Band2_4GHz, 6, connected: true), Network(WifiBand.Band2_4GHz, 6), Network(WifiBand.Band2_4GHz, 6),
            Network(WifiBand.Band2_4GHz, 1), Network(WifiBand.Band2_4GHz, 1), Network(WifiBand.Band2_4GHz, 11)));
        await h.Vm.ActivateAsync();
        Assert.Equal("Canal 6 chargé, le 11 est plus libre", h.Vm.Title);
        Assert.Equal("2 autres réseaux gênent votre canal, contre 1 seul sur le 11. Le changement se fait dans les réglages de votre box.", h.Vm.Detail);
        Assert.Equal(RouteTone.Bad, h.Vm.Tone);
        Assert.Equal(11, h.Vm.Bands[0].BetterChannel);
        Assert.Null(h.Vm.Bands[1].BetterChannel);
    }

    [Fact]
    public async Task Title_covers_the_other_situations()
    {
        async Task Expect(string title, RouteTone tone, params WifiNetwork[] networks)
        {
            var h = new Harness(Scan(networks));
            await h.Vm.ActivateAsync();
            Assert.Equal((title, tone), (h.Vm.Title, h.Vm.Tone));
            Assert.NotEmpty(h.Vm.Detail);
        }

        var own = Network(WifiBand.Band2_4GHz, 6, connected: true);
        await Expect("Canal 6 libre, rien à changer", RouteTone.Good, own);
        await Expect("Canal 6 convient, rien à changer", RouteTone.Good, own, Network(WifiBand.Band2_4GHz, 6, rssi: -84));
        await Expect("Canal 6 partagé, le 1 est plus libre", RouteTone.Medium, own, Network(WifiBand.Band2_4GHz, 6));
        await Expect("Canal 6 partagé, sans mieux ailleurs", RouteTone.Medium, own, Network(WifiBand.Band2_4GHz, 6), Network(WifiBand.Band2_4GHz, 1), Network(WifiBand.Band2_4GHz, 11));
        await Expect("Signal faible à cet endroit", RouteTone.Bad, Network(WifiBand.Band2_4GHz, 6, connected: true, rssi: -78), Network(WifiBand.Band2_4GHz, 6));
        await Expect("Ce poste n'est pas connecté en Wi-Fi", RouteTone.Silent, Network(WifiBand.Band2_4GHz, 6));
    }

    [Fact]
    public async Task Refresh_scans_with_an_indicator_and_cannot_be_run_twice()
    {
        var h = new Harness();
        await h.Vm.ActivateAsync();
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
        await h.Vm.ActivateAsync();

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
        await h.Vm.ActivateAsync();
        await h.Vm.TestGatewayCommand.ExecuteAsync(null);
        Assert.Equal(["192.168.1.254"], h.Tested);
    }

    [Theory]
    [InlineData(WifiAvailability.NoAdapter, "Pas de carte Wi-Fi sur ce poste", true, true)]
    [InlineData(WifiAvailability.ServiceStopped, "Service Wi-Fi arrêté", false, false)]
    [InlineData(WifiAvailability.ServiceMissing, "Service Wi-Fi absent", false, true)]
    [InlineData(WifiAvailability.Failed, "Analyse Wi-Fi impossible pour le moment", false, false)]
    public async Task Each_unavailability_says_why_and_what_to_do(WifiAvailability availability, string title, bool usb, bool otherComputer)
    {
        var h = new Harness(wifi: WifiScanResult.Unavailable(availability, DateTimeOffset.Now));
        await h.Vm.ActivateAsync();

        Assert.True(h.Vm.IsUnavailable);
        Assert.False(h.Vm.IsAvailable);
        Assert.Equal(title, h.Vm.Title);
        Assert.NotEmpty(h.Vm.Detail);
        Assert.NotNull(h.Vm.RetryText);
        Assert.Equal((usb, otherComputer), (h.Vm.ShowUsbHint, h.Vm.ShowOtherComputerHint));
        Assert.Equal(availability == WifiAvailability.ServiceStopped, h.Vm.ShowWifiSettingsLink);
        Assert.False(h.Vm.ShowChannels);
        Assert.False(h.Vm.ShowLocationLink);
        Assert.Null(h.Vm.TestBoxText);
    }

    [Fact]
    public async Task Without_a_card_the_wired_connection_is_named_and_its_box_can_be_tested()
    {
        var h = new Harness(WifiScanResult.Unavailable(WifiAvailability.NoAdapter, DateTimeOffset.Now), new OtherRoute("Ethernet, 1 Gb/s", "Ethernet", true, "192.168.1.254"));
        await h.Vm.ActivateAsync();
        Assert.StartsWith("Ce poste est relié par câble (Ethernet, 1 Gb/s). Rien à corriger", h.Vm.Detail, StringComparison.Ordinal);
        Assert.Equal("Tester la box par câble", h.Vm.TestBoxText);
        await h.Vm.TestGatewayCommand.ExecuteAsync(null);
        Assert.Equal(["192.168.1.254"], h.Tested);
    }

    [Fact]
    public async Task Location_denied_offers_the_settings_link_and_the_known_gateway()
    {
        var connection = new WifiConnection("Freebox-Maison", null, "Wi-Fi", IPAddress.Parse("192.168.1.254"));
        var h = new Harness(wifi: new WifiScanResult(WifiAvailability.LocationDenied, DateTimeOffset.Now, [], [], connection));
        await h.Vm.ActivateAsync();

        Assert.True(h.Vm.IsUnavailable);
        Assert.True(h.Vm.ShowLocationLink);
        Assert.Equal("Tester la box", h.Vm.TestBoxText);
        Assert.EndsWith("Connecté à « Freebox-Maison » (Wi-Fi) · passerelle 192.168.1.254.", h.Vm.Detail, StringComparison.Ordinal);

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
        await h.Vm.ActivateAsync();

        Assert.True(h.Vm.ShowLocationLink);
        Assert.Null(h.Vm.TestBoxText);
    }

    [Fact]
    public async Task Unsupported_platform_does_not_offer_to_try_again()
    {
        var h = new Harness(wifi: WifiScanResult.Unavailable(WifiAvailability.UnsupportedPlatform, DateTimeOffset.Now));
        await h.Vm.ActivateAsync();

        Assert.True(h.Vm.IsUnavailable);
        Assert.Contains("non disponible", h.Vm.Title, StringComparison.Ordinal);
        if (OperatingSystem.IsLinux()) Assert.Equal("Wi-Fi non disponible sous Linux", h.Vm.Title);
        Assert.Null(h.Vm.RetryText);
        Assert.True(h.Vm.ShowOtherComputerHint);
    }

    [Fact]
    public async Task Available_without_network_invites_to_refresh()
    {
        var h = new Harness(wifi: new WifiScanResult(WifiAvailability.Available, DateTimeOffset.Now, [], [], null));
        await h.Vm.ActivateAsync();

        Assert.True(h.Vm.IsAvailable);
        Assert.False(h.Vm.ShowChannels);
        Assert.Equal("Aucun réseau Wi-Fi détecté", h.Vm.Title);
        Assert.Contains("Actualiser", h.Vm.Detail, StringComparison.Ordinal);
    }
}

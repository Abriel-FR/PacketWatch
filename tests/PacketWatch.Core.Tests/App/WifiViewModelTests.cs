using System.Net;
using PacketWatch.App.ViewModels;
using PacketWatch.Core.Tests.Wifi;
using PacketWatch.Core.Wifi;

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

        public Harness(WifiScanResult? wifi = null)
        {
            Wifi.Next = wifi ?? SyntheticWifi();
            Vm = new WifiViewModel(Wifi, d => { Tested.Add(d.Destination); return Task.CompletedTask; }, Opened.Add);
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

    [Fact]
    public async Task Synthetic_fixtures_fill_the_table_with_connected_network_first()
    {
        var h = new Harness();
        await h.Vm.ActivateAsync();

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
        await h.Vm.ActivateAsync();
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
    [InlineData(WifiAvailability.NoAdapter, "Aucune carte Wi-Fi sur cette machine.")]
    [InlineData(WifiAvailability.ServiceStopped, "Service Wi-Fi arrêté.")]
    [InlineData(WifiAvailability.ServiceMissing, "Service Wi-Fi absent.")]
    [InlineData(WifiAvailability.Failed, "Analyse Wi-Fi impossible pour le moment.")]
    public async Task Each_unavailability_shows_a_clean_message(WifiAvailability availability, string title)
    {
        var h = new Harness(wifi: WifiScanResult.Unavailable(availability, DateTimeOffset.Now));
        await h.Vm.ActivateAsync();

        Assert.True(h.Vm.HasWifiMessage);
        Assert.Equal(title, h.Vm.WifiMessageTitle);
        Assert.NotEmpty(h.Vm.WifiMessageDetail);
        Assert.False(h.Vm.ShowWifiTable);
        Assert.False(h.Vm.ShowChannels);
        Assert.False(h.Vm.ShowLocationLink);
        Assert.False(h.Vm.CanTestConnectionGateway);
        Assert.True(h.Vm.ShowWindowsNote);
    }

    [Fact]
    public async Task Location_denied_offers_the_settings_link_and_the_known_gateway()
    {
        var connection = new WifiConnection("Freebox-Maison", null, "Wi-Fi", IPAddress.Parse("192.168.1.254"));
        var h = new Harness(wifi: new WifiScanResult(WifiAvailability.LocationDenied, DateTimeOffset.Now, [], [], connection));
        await h.Vm.ActivateAsync();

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
        await h.Vm.ActivateAsync();

        Assert.True(h.Vm.ShowLocationLink);
        Assert.False(h.Vm.CanTestConnectionGateway);
        Assert.Null(h.Vm.ConnectionText);
    }

    [Fact]
    public async Task Unsupported_platform_hides_the_windows_note()
    {
        var h = new Harness(wifi: WifiScanResult.Unavailable(WifiAvailability.UnsupportedPlatform, DateTimeOffset.Now));
        await h.Vm.ActivateAsync();

        Assert.True(h.Vm.HasWifiMessage);
        Assert.Contains("non disponible", h.Vm.WifiMessageTitle, StringComparison.Ordinal);
        if (OperatingSystem.IsLinux()) Assert.Equal("Wi-Fi non disponible sous Linux.", h.Vm.WifiMessageTitle);
        Assert.False(h.Vm.ShowWindowsNote);
    }

    [Fact]
    public async Task Available_without_network_invites_to_refresh()
    {
        var h = new Harness(wifi: new WifiScanResult(WifiAvailability.Available, DateTimeOffset.Now, [], [], null));
        await h.Vm.ActivateAsync();

        Assert.False(h.Vm.HasWifiMessage);
        Assert.False(h.Vm.ShowWifiTable);
        Assert.False(h.Vm.ShowChannels);
        Assert.StartsWith("Aucun réseau Wi-Fi détecté", h.Vm.WifiEmptyText, StringComparison.Ordinal);
    }
}

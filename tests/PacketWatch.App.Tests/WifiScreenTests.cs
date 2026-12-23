using System.Net;
using System.Net.NetworkInformation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PacketWatch.App.Controls;
using PacketWatch.App.ViewModels;
using PacketWatch.App.Views;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Wifi;

namespace PacketWatch.UiTests;

/// <summary>Onglet « Wi-Fi » dans la vraie fenêtre, avec des réseaux fictifs.</summary>
[Collection(HeadlessApp.Collection)]
public sealed class WifiScreenTests
{
    private sealed class Scanner(WifiScanResult result) : IWifiScanner
    {
        public Task<WifiScanResult> ScanAsync(bool refresh, CancellationToken cancellationToken) => Task.FromResult(result);
    }

    private sealed class Checker : IConnectionChecker
    {
        public Task<ConnectionReport> CheckAsync(CancellationToken cancellationToken) => Task.FromResult(new ConnectionReport(DateTimeOffset.Now,
            new RouteInfo(IPAddress.Parse("192.168.1.25"), "Ethernet", null, InterfaceKind.Ethernet), 1_000_000_000, true,
            new PointCheck(IPAddress.Parse("192.168.1.254"), 5, 5, 1), new PointCheck(IPAddress.Parse("1.1.1.1"), 5, 5, 9), false));
    }

    private static int _mac;

    private static WifiNetwork Network(string ssid, int rssi, WifiBand band, int channel, int width, WifiSecurity security = WifiSecurity.Wpa2,
        WifiStandard standard = WifiStandard.WiFi5, double rate = 144, string? vendor = "Fabricant B", bool isConnected = false) =>
        new(ssid, new PhysicalAddress([2, 0, 0x5E, (byte)(++_mac % 200), 0x53, 1]), rssi, band, WifiChannelAnalyzer.Frequency(band, channel), channel,
            new WifiElementInfo(security, width, standard, 1, rate, null), new MacVendor(vendor, false), isConnected, "Wi-Fi");

    /// <summary>Un immeuble : canal 6 chargé, le 11 presque libre.</summary>
    private static WifiScanResult Building(bool with6GHz)
    {
        const WifiBand low = WifiBand.Band2_4GHz, mid = WifiBand.Band5GHz;
        List<WifiNetwork> networks =
        [
            Network("Box-Salon", -52, low, 6, 20, standard: WifiStandard.WiFi6, rate: 287, vendor: "Fabricant A", isConnected: true),
            Network("Box-Salon-5G", -58, mid, 36, 80, WifiSecurity.Wpa2Wpa3, WifiStandard.WiFi6, 1201, "Fabricant A"),
            Network("Voisin-A", -61, low, 6, 20, standard: WifiStandard.WiFi4), Network("Voisin-F", -66, low, 1, 20, WifiSecurity.Wpa2Wpa3, WifiStandard.WiFi6, 287),
            Network("Voisin-B", -68, low, 6, 20, vendor: "Fabricant C"), Network("Voisin-A-5G", -70, mid, 36, 80, rate: 867),
            Network("Voisin-D", -71, low, 4, 20), Network("Voisin-G", -72, low, 1, 20, vendor: null), Network("Voisin-C", -74, low, 6, 20),
            Network("Voisin-F-5G", -76, mid, 44, 80, rate: 867), Network("Voisin-E", -77, low, 11, 20), Network("Voisin-B-5G", -78, mid, 100, 80, rate: 867),
            Network("Voisin-H", -79, low, 1, 20),
        ];
        if (with6GHz) networks.Add(Network("Box-Salon-6G", -63, WifiBand.Band6GHz, 37, 160, WifiSecurity.Wpa3, WifiStandard.WiFi6E, 2402, "Fabricant A"));
        return new WifiScanResult(WifiAvailability.Available, DateTimeOffset.Now, networks, WifiChannelAnalyzer.Instance.ComputeOccupancy(networks),
            new WifiConnection("Box-Salon", null, "Wi-Fi", IPAddress.Parse("192.168.1.254")));
    }

    private static async Task Show(double width, double height, UiLanguage language, WifiScanResult result, Action<MainWindow, MainWindowViewModel> check)
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        await session.Dispatch(() =>
        {
            Lang.Use(language);
            var vm = new MainWindowViewModel(new ShownTest.Factory(), a => Dispatcher.UIThread.Post(a), null,
                new ShownTest.NoTargets(), new Scanner(result), null, new ShownTest.NoCards(), connectionChecker: new Checker());
            var window = new MainWindow { DataContext = vm, Width = width, Height = height };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            vm.SelectedTab = vm.WifiTab;
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(window.CaptureRenderedFrame());
            check(window, vm);
        }, CancellationToken.None);
    }

    private static string?[] Texts(Window window) =>
        [.. window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text)];

    [Theory]
    [InlineData(1380, 700, UiLanguage.French, false)]
    [InlineData(1380, 700, UiLanguage.English, true)]
    [InlineData(1100, 640, UiLanguage.English, false)]
    [InlineData(720, 560, UiLanguage.French, true)]
    public Task Analysis_fits_the_window(double width, double height, UiLanguage language, bool with6GHz) =>
        Show(width, height, language, Building(with6GHz), (window, _) =>
        {
            var view = window.GetVisualDescendants().OfType<WifiView>().Single();
            Assert.Contains(language == UiLanguage.French ? "Canal 6 chargé, le 11 est plus libre" : "Channel 6 is busy, 11 is freer", Texts(window));
            var controls = view.GetVisualDescendants().OfType<Control>().Where(c => c is TextBlock or Button or WifiChannelChart && c.IsEffectivelyVisible && c.Bounds.Width > 0).ToArray();
            Assert.All(controls, c => Assert.True(c.TranslatePoint(new Point(c.Bounds.Width, 0), window)!.Value.X <= width + 0.5, $"{c} « {(c as TextBlock)?.Text} » hors de la fenêtre"));

            var charts = controls.OfType<WifiChannelChart>().ToArray();
            Assert.Equal(with6GHz ? 3 : 2, charts.Length);
            Assert.All(charts, c => Assert.True(c.Bounds.Width >= 280, $"{c.Band!.Name} : {c.Bounds.Width} px"));

            // Un nom court reste entier, même dans la fenêtre la plus étroite.
            var name = view.GetVisualDescendants().OfType<TextBlock>().First(t => t.Inlines?.FirstOrDefault() is Run { Text: "Voisin-A" });
            Assert.False(name.TextLayout.TextLines[0].HasCollapsed);
        });

    [Fact]
    public Task Hovering_a_hump_lists_the_networks_there() => Show(1380, 700, UiLanguage.French, Building(false), (window, _) =>
    {
        var chart = window.GetVisualDescendants().OfType<WifiChannelChart>().First();
        // Canal 11 sur l'axe de 2,4 GHz : seul « Voisin-E » y est.
        var (from, to) = WifiChannelChart.Extent(chart.Band!, WifiChannelAnalyzer.Span(WifiBand.Band2_4GHz, 11, 20, 0)!.Value)!.Value;
        var x = 34 + (from + to) / 2 * (chart.Bounds.Width - 40);
        Assert.Equal("Voisin-E : -77 dBm, canal 11, 20 MHz", chart.Describe(x));
        Assert.Null(chart.Describe(chart.Bounds.Width - 7));
    });

    [Fact]
    public void Humps_follow_the_channels_they_use()
    {
        var band = WifiBandViewModel.From([Network("a", -60, WifiBand.Band5GHz, 100, 80), Network("b", -60, WifiBand.Band6GHz, 1, 160)], null);
        Assert.Equal((8 / 25.0, 12 / 25.0), WifiChannelChart.Extent(band[1], WifiChannelAnalyzer.Span(band[1].Networks[0])!.Value));   // 100 à 112
        Assert.Equal((0, 8 / 24.0), WifiChannelChart.Extent(band[2], WifiChannelAnalyzer.Span(band[2].Networks[0])!.Value));           // 1 à 29
    }

    [Theory]
    [InlineData(1380, 700, UiLanguage.French)]
    [InlineData(720, 560, UiLanguage.English)]
    public Task Without_a_card_the_screen_explains_and_offers_the_cable(double width, double height, UiLanguage language) =>
        Show(width, height, language, WifiScanResult.Unavailable(WifiAvailability.NoAdapter, DateTimeOffset.Now), (window, vm) =>
        {
            var view = window.GetVisualDescendants().OfType<WifiView>().Single();
            Assert.Contains(language == UiLanguage.French ? "Pas de carte Wi-Fi sur ce poste" : "No Wi-Fi card on this computer", Texts(window));
            Assert.Contains("Ethernet", vm.Wifi.Detail, StringComparison.Ordinal);
            Assert.Contains("1 Gb/s", vm.Wifi.Detail, StringComparison.Ordinal);
            var buttons = view.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToArray();
            Assert.Equal(3, buttons.Length);
            Assert.All(buttons, b => Assert.True(b.TranslatePoint(new Point(b.Bounds.Width, 0), window)!.Value.X <= width + 0.5, $"bouton {b.Content} hors de la fenêtre"));
        });
}

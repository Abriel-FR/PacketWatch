using System.Net;
using System.Net.NetworkInformation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PacketWatch.App.Settings;
using PacketWatch.App.ViewModels;
using PacketWatch.App.Views;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Discovery;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.Routing;

namespace PacketWatch.UiTests;

/// <summary>Accueil dans la vraie fenêtre, avec des appareils fictifs.</summary>
[Collection(HeadlessApp.Collection)]
public sealed class HomeScreenTests
{
    private sealed class HomeNetwork : INearbyTargetsProvider
    {
        private static NearbyTarget Target(string ip, TargetRoles roles, string? host, string? mac, string? vendor, int? ago) =>
            new(IPAddress.Parse(ip), roles, host, mac is null ? null : PhysicalAddress.Parse(mac), new MacVendor(vendor, false),
                ago is { } s ? TimeSpan.FromSeconds(s) : null, mac is null ? ThresholdProfile.Internet : ThresholdProfile.Lan);

        public Task<NearbyTargetsSnapshot> GetTargetsAsync(IPAddress? reference, CancellationToken cancellationToken) =>
            Task.FromResult(new NearbyTargetsSnapshot(DateTimeOffset.Now,
                new RouteInfo(IPAddress.Parse("192.168.1.25"), "Ethernet", null, InterfaceKind.Ethernet),
                [
                    Target("192.168.1.254", TargetRoles.Gateway | TargetRoles.Dns | TargetRoles.Dhcp, "box.lan", "02-00-5E-00-53-01", "Fabricant A", 3),
                    Target("192.168.1.20", TargetRoles.Neighbor, null, "02-00-5E-00-53-02", "Fabricant B", 8),
                    Target("192.168.1.30", TargetRoles.Neighbor, "android-3f2a.lan", "02-00-5E-00-53-03", "Fabricant C", 21),
                    Target("192.168.1.42", TargetRoles.Neighbor, null, "02-00-5E-00-53-04", null, 95),
                    Target("8.8.8.8", TargetRoles.InternetLandmark, "dns.google", null, null, null),
                ]));
    }

    private sealed class Devices : IDeviceDiscovery
    {
        public Task<IReadOnlyList<DiscoveredDevice>> DiscoverAsync(IPAddress source, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<DiscoveredDevice>>(
            [
                new(IPAddress.Parse("192.168.1.20"), new DeviceIdentity(DeviceKind.Printer, "Imprimante du bureau", "Jet 9010")),
                new(IPAddress.Parse("192.168.1.30"), new DeviceIdentity(DeviceKind.Television, "TV du salon", "Vision 55")),
                new(IPAddress.Parse("192.168.1.50"), new DeviceIdentity(DeviceKind.Nas, "Sauvegardes", null)),
            ]);
    }

    private sealed class Checker(bool isInternetUp) : IConnectionChecker
    {
        public Task<ConnectionReport> CheckAsync(CancellationToken cancellationToken) => Task.FromResult(new ConnectionReport(DateTimeOffset.Now,
            new RouteInfo(IPAddress.Parse("192.168.1.25"), "Ethernet", null, InterfaceKind.Ethernet), 1_000_000_000, true,
            new PointCheck(IPAddress.Parse("192.168.1.254"), 5, 5, 1), new PointCheck(IPAddress.Parse("1.1.1.1"), 5, isInternetUp ? 5 : 0, isInternetUp ? 9 : null), false));
    }

    private static readonly RecentTest[] Recent =
    [
        new() { Destination = "8.8.8.8", UsedCard = "Ethernet", StartedAt = DateTimeOffset.Now.AddHours(-1), DurationMs = 720_000, LossPercent = 0.7, SavedPath = typeof(HomeScreenTests).Assembly.Location },
        new() { Destination = "192.168.1.254", UsedCard = "Ethernet", StartedAt = DateTimeOffset.Now.AddHours(-2), DurationMs = 300_000, LossPercent = 0 },
        new() { Destination = "srv-prod-01:1433", UsedCard = "Ethernet", StartedAt = DateTimeOffset.Now.AddDays(-1), DurationMs = 180_000, LossPercent = 0, IsPortBlocked = true },
        new() { Destination = "exemple.fr", UsedCard = "Ethernet", StartedAt = DateTimeOffset.Now.AddDays(-1).AddHours(-3), DurationMs = 1_200_000, LossPercent = 0 },
    ];

    private static async Task Show(double width, double height, UiLanguage language, bool isInternetUp, Action<MainWindow, MainWindowViewModel> check,
        params IReadOnlyList<KnownDevice> known)
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        await session.Dispatch(() =>
        {
            Lang.Use(language);
            var recent = new RecentTestsStore(null);
            recent.Add(Recent);
            var devices = new KnownDevicesStore(null);
            devices.Add(known);
            var vm = new MainWindowViewModel(new ShownTest.Factory(), a => Dispatcher.UIThread.Post(a), null,
                new HomeNetwork(), new ShownTest.NoWifi(), null, new ShownTest.NoCards(), pickTestFile: () => Task.FromResult<string?>(null),
                deviceDiscovery: new Devices(), connectionChecker: new Checker(isInternetUp), recentTests: recent, knownDevices: devices);
            var window = new MainWindow { DataContext = vm, Width = width, Height = height };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);

            check(window, vm);
        }, CancellationToken.None);
    }

    private static string?[] Texts(Window window) =>
        [.. window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text)];

    [Theory]
    [InlineData(UiLanguage.French, "Imprimante", "Télé ou box TV", "Tout va bien")]
    [InlineData(UiLanguage.English, "Printer", "TV or TV box", "All good")]
    public Task Home_shows_the_connection_and_the_recognized_devices(UiLanguage language, string printer, string television, string verdict) =>
        Show(1380, 700, language, true, (window, _) =>
        {
            Assert.All([verdict, printer, television, "Imprimante du bureau", "TV du salon", "192.168.1.30", "Vision 55", "Sauvegardes"], t => Assert.Contains(t, Texts(window)));
            var recognized = window.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Count(b => b.Classes.Contains("recognized"));
            Assert.Equal(4, recognized);   // la box et les trois appareils qui se sont présentés
        });

    [Theory]
    [InlineData(1380, 700, UiLanguage.French, true)]
    [InlineData(1100, 640, UiLanguage.English, true)]
    [InlineData(720, 560, UiLanguage.French, false)]
    [InlineData(720, 560, UiLanguage.English, false)]
    public Task Home_fits_the_window(double width, double height, UiLanguage language, bool isInternetUp) =>
        Show(width, height, language, isInternetUp, (window, _) =>
        {
            var home = window.GetVisualDescendants().OfType<HomeView>().Single();
            var controls = home.GetVisualDescendants().OfType<Control>().Where(c => c is TextBlock or Button && c.IsEffectivelyVisible && c.Bounds.Width > 0).ToArray();
            Assert.All(controls, c =>
            {
                var right = c.TranslatePoint(new Point(c.Bounds.Width, 0), window)!.Value.X;
                Assert.True(right <= width + 0.5, $"{c} « {(c as TextBlock)?.Text} » hors de la fenêtre");
            });

            // Chaque bouton a la place de son texte, et les deux listes gardent au moins une ligne visible.
            Assert.All(controls.OfType<Button>(), b => Assert.True(b.Bounds.Width + 0.5 >= b.DesiredSize.Width - b.Margin.Left - b.Margin.Right, $"bouton {b.Content} coupé"));
            foreach (var name in new[] { "Devices", "RecentList" })
            {
                var list = home.GetVisualDescendants().OfType<ItemsControl>().Single(i => i.Name == name);
                var scroll = list.FindAncestorOfType<ScrollViewer>()!;
                Assert.True(scroll.Viewport.Height >= 46, $"{name} : {scroll.Viewport.Height} px");
            }

            // Un nom d'appareil court reste entier, même dans la fenêtre la plus étroite.
            var name1 = home.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Sauvegardes");
            Assert.False(name1.TextLayout.TextLines[0].HasCollapsed);
        });

    /// <summary>La fenêtre reste ouverte, les relevés ne sont pas refaits, et l'ancien contenu disparaît après le fondu.</summary>
    [Fact]
    public async Task Changing_the_language_keeps_the_window_and_its_content()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        await session.Dispatch(async () =>
        {
            Lang.Use(UiLanguage.French);
            var checker = new CountingChecker();
            MainWindow? window = null;
            MainWindowViewModel Create(MainWindowViewModel? previous) => new(new ShownTest.Factory(), a => Dispatcher.UIThread.Post(a), null,
                new HomeNetwork(), new ShownTest.NoWifi(), null, new ShownTest.NoCards(),
                switchLanguage: language =>
                {
                    Lang.Use(language);
                    window!.ShowContent(Create((MainWindowViewModel)window.DataContext!));
                },
                pickTestFile: () => Task.FromResult<string?>(null), deviceDiscovery: new Devices(), connectionChecker: checker, previous: previous);

            var first = Create(null);
            window = new MainWindow { DataContext = first, Width = 1380, Height = 700 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            first.Home.Destination = "192.0.2.10";
            Assert.Contains("Tout va bien", Texts(window));

            first.ToggleLanguageCommand.Execute(null);
            Assert.True(window.IsVisible);
            Assert.Equal(2, window.GetVisualDescendants().OfType<MainView>().Count());   // ancien contenu au-dessus du nouveau

            for (var i = 0; i < 100 && window.GetVisualDescendants().OfType<MainView>().Count() > 1; i++)
            {
                await Task.Delay(50);
                Dispatcher.UIThread.RunJobs();
            }

            Assert.Single(window.GetVisualDescendants().OfType<MainView>());
            var texts = Texts(window);
            Assert.All(["All good", "Printer", "Imprimante du bureau"], t => Assert.Contains(t, texts));
            Assert.DoesNotContain("Tout va bien", texts);
            var vm = Assert.IsType<MainWindowViewModel>(window.DataContext);
            Assert.NotSame(first, vm);
            Assert.Equal("192.0.2.10", vm.Home.Destination);
            Assert.Equal(1, checker.Count);
            return true;
        }, CancellationToken.None);
    }

    private sealed class CountingChecker : IConnectionChecker
    {
        private readonly Checker _checker = new(true);

        public int Count { get; private set; }

        public Task<ConnectionReport> CheckAsync(CancellationToken cancellationToken)
        {
            Count++;
            return _checker.CheckAsync(cancellationToken);
        }
    }

    private static readonly KnownDevice Phone = new()
    {
        Network = "02:00:5E:00:53:01", Address = "192.168.1.61", Mac = "02:00:5E:00:53:61", HostName = "redmi-note-11.lan", LastSeen = DateTimeOffset.Now.AddMinutes(-10),
    };

    [Theory]
    [InlineData(1380, 700, UiLanguage.French, "Peut-être en veille", "il y a 10 min")]
    [InlineData(720, 560, UiLanguage.English, "Maybe asleep", null)]   // colonne « Vu » masquée
    public Task A_device_seen_before_is_grayed_and_can_be_forgotten(double width, double height, UiLanguage language, string legend, string? seen) =>
        Show(width, height, language, true, (window, vm) =>
        {
            var texts = Texts(window);
            Assert.Contains("redmi-note-11.lan", texts);
            Assert.Contains(texts, t => t?.Contains(legend, StringComparison.Ordinal) == true);
            if (seen is not null) Assert.Contains(seen, texts);

            var row = Assert.Single(window.GetVisualDescendants().OfType<DockPanel>(), d => d.Classes.Contains("remembered"));
            Assert.All(row.Children, c => Assert.Equal(c.Classes.Contains("action") ? 1 : 0.55, c.Opacity));
            var footer = window.GetVisualDescendants().OfType<WrapPanel>().Single(p => p.Name == "Remembered");
            Assert.True(footer.Bounds.Width <= footer.FindAncestorOfType<ScrollViewer>()!.Viewport.Width);

            vm.Nearby.ForgetDevicesCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain("redmi-note-11.lan", Texts(window));
            Assert.False(footer.IsVisible);
        }, Phone);

    [Fact]
    public Task Typing_a_destination_and_pressing_enter_starts_the_test() => Show(1380, 700, UiLanguage.French, true, (window, vm) =>
    {
        Assert.IsType<TextBox>(window.FocusManager!.GetFocusedElement());
        window.KeyTextInput("192.0.2.10");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("192.0.2.10", Assert.Single(vm.TestTabs).TestDestination);

        vm.SelectedTab = vm.HomeTab;
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("Voir le test", Texts(window));
    });
}

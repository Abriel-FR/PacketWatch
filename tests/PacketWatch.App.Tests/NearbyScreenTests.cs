using System.Net;
using System.Net.NetworkInformation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PacketWatch.App.ViewModels;
using PacketWatch.App.Views;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Discovery;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.Routing;

namespace PacketWatch.UiTests;

/// <summary>Onglet « Réseaux à proximité » dans la vraie fenêtre, avec des appareils fictifs.</summary>
[Collection(HeadlessApp.Collection)]
public sealed class NearbyScreenTests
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

    [Theory]
    [InlineData(UiLanguage.French, "Imprimante", "Télé ou box TV")]
    [InlineData(UiLanguage.English, "Printer", "TV or TV box")]
    public async Task Recognized_devices_show_their_kind_and_name(UiLanguage language, string printer, string television)
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        await session.Dispatch(() =>
        {
            Lang.Use(language);
            var vm = new MainWindowViewModel(new ShownTest.Factory(), a => Dispatcher.UIThread.Post(a), null,
                new HomeNetwork(), new ShownTest.NoWifi(), null, new ShownTest.NoCards(), deviceDiscovery: new Devices());
            var window = new MainWindow { DataContext = vm, Width = 1180, Height = 700 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);

            var texts = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToArray();
            Assert.All([printer, television, "Imprimante du bureau", "TV du salon", "192.168.1.30 · Vision 55", "Sauvegardes"], t => Assert.Contains(t, texts));
            var recognized = window.GetVisualDescendants().OfType<Border>().Count(b => b.Classes.Contains("recognized"));
            Assert.Equal(3, recognized);
        }, CancellationToken.None);
    }
}

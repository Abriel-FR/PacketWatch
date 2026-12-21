using System.Buffers.Binary;
using System.Net;
using System.Text;
using PacketWatch.Core.Tests.Nearby;
using PacketWatch.Core.Wifi;

namespace PacketWatch.Core.Tests.Wifi;

public sealed class WifiScannerTests
{
    private static Task<WifiScanResult> Scan(FakeWlanApi api, bool refresh = false, bool supported = true, bool hasAdapter = true) =>
        WifiFixtures.Scanner(api, NearbyFakes.SmallDatabase(), supported, hasAdapter).ScanAsync(refresh, CancellationToken.None);

    // ── Correspondance des indisponibilités ────────────────────────────────

    [Fact]
    public async Task Linux_is_unsupported_platform_without_touching_the_api()
    {
        var api = WifiFixtures.Api(WifiFixtures.Synthetic);
        var result = await Scan(api, supported: false);
        Assert.Equal(WifiAvailability.UnsupportedPlatform, result.Availability);
        Assert.Empty(result.Networks);
        Assert.Equal(0, api.DisposeCalls);
    }

    [Fact]
    public async Task Real_scanner_on_linux_reports_unsupported_platform()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var result = await new WifiScanner().ScanAsync(true, CancellationToken.None);
        Assert.Equal(WifiAvailability.UnsupportedPlatform, result.Availability);
    }

    [Theory]
    [InlineData(typeof(DllNotFoundException))]
    [InlineData(typeof(EntryPointNotFoundException))]
    [InlineData(typeof(BadImageFormatException))]
    public async Task Missing_wlanapi_is_service_missing(Type exception)
    {
        var api = new FakeWlanApi { OpenThrows = (Exception)Activator.CreateInstance(exception, "wlanapi.dll")! };
        var result = await Scan(api);
        Assert.Equal(WifiAvailability.ServiceMissing, result.Availability);
        Assert.Equal(1, api.DisposeCalls);
    }

    [Fact]
    public async Task Api_factory_failure_is_service_missing()
    {
        var scanner = new WifiScanner(NearbyFakes.SmallDatabase(), null, null, null, () => throw new DllNotFoundException(), () => true, () => true, _ => default);
        Assert.Equal(WifiAvailability.ServiceMissing, (await scanner.ScanAsync(false, CancellationToken.None)).Availability);
    }

    [Theory]
    [InlineData(1062u, true, WifiAvailability.ServiceStopped)]
    [InlineData(1062u, false, WifiAvailability.NoAdapter)]
    [InlineData(1060u, true, WifiAvailability.ServiceMissing)]
    [InlineData(87u, true, WifiAvailability.Failed)]
    public async Task Open_codes(uint code, bool hasAdapter, WifiAvailability expected)
    {
        var api = new FakeWlanApi { OpenCode = code };
        var result = await Scan(api, hasAdapter: hasAdapter);
        Assert.Equal(expected, result.Availability);
        Assert.Equal(1, api.DisposeCalls);
    }

    [Fact]
    public async Task Enumeration_failure_and_no_interface()
    {
        Assert.Equal(WifiAvailability.Failed, (await Scan(new FakeWlanApi { EnumCode = 1167 })).Availability);
        Assert.Equal(WifiAvailability.LocationDenied, (await Scan(new FakeWlanApi { EnumCode = 5 })).Availability);

        var none = new FakeWlanApi();
        none.Interfaces.Clear();
        Assert.Equal(WifiAvailability.NoAdapter, (await Scan(none)).Availability);
        Assert.Equal(1, none.DisposeCalls);
    }

    [Fact]
    public async Task Access_denied_on_bss_list_is_location_denied()
    {
        var api = WifiFixtures.Api(WifiFixtures.Synthetic);
        api.BssCodes[FakeWlanApi.Card] = 5;
        var result = await Scan(api);
        Assert.Equal(WifiAvailability.LocationDenied, result.Availability);
        Assert.Empty(result.Networks);
        Assert.Equal(1, api.DisposeCalls);
    }

    [Fact]
    public async Task Access_denied_on_scan_or_connection_is_location_denied()
    {
        var scan = WifiFixtures.Api(WifiFixtures.Synthetic);
        scan.ScanCode = 5;
        Assert.Equal(WifiAvailability.LocationDenied, (await Scan(scan, refresh: true)).Availability);

        var connection = WifiFixtures.Api(WifiFixtures.Synthetic);
        connection.ConnectionCode = 5;
        Assert.Equal(WifiAvailability.LocationDenied, (await Scan(connection)).Availability);
    }

    [Fact]
    public async Task Empty_list_while_connected_is_location_denied_but_keeps_the_connection()
    {
        var api = WifiFixtures.Api(WifiFixtures.Synthetic);
        api.Entries.Clear();
        var result = await Scan(api);
        Assert.Equal(WifiAvailability.LocationDenied, result.Availability);
        Assert.Equal("Freebox-Maison", result.Connection?.Ssid);
        Assert.Equal(IPAddress.Parse("192.168.1.254"), result.Connection?.Gateway);
    }

    [Fact]
    public async Task Empty_list_while_disconnected_is_available()
    {
        var api = new FakeWlanApi();
        api.Interfaces[0] = api.Interfaces[0] with { State = 4 };
        var result = await Scan(api);
        Assert.Equal(WifiAvailability.Available, result.Availability);
        Assert.Empty(result.Networks);
        Assert.Null(result.Connection);
        Assert.Equal(13 + 25, result.Channels.Count);
    }

    [Fact]
    public async Task Bss_list_failure_on_every_card_is_failed()
    {
        var api = WifiFixtures.Api(WifiFixtures.Synthetic);
        api.BssCodes[FakeWlanApi.Card] = 1168;
        Assert.Equal(WifiAvailability.Failed, (await Scan(api)).Availability);
    }

    [Fact]
    public async Task Exception_inside_the_api_is_failed_and_handle_is_closed()
    {
        var api = WifiFixtures.Api(WifiFixtures.Synthetic);
        api.BssThrows = new InvalidOperationException("boom");
        var result = await Scan(api);
        Assert.Equal(WifiAvailability.Failed, result.Availability);
        Assert.Equal(1, api.DisposeCalls);
    }

    // ── Relevé ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task Refresh_scans_before_reading()
    {
        var api = WifiFixtures.Api(WifiFixtures.Synthetic);
        await Scan(api, refresh: false);
        Assert.Equal(0, api.ScanCalls);
        await Scan(api, refresh: true);
        Assert.Equal(1, api.ScanCalls);
        Assert.Equal(2, api.DisposeCalls);
    }

    [Fact]
    public async Task Synthetic_capture_end_to_end()
    {
        var api = WifiFixtures.Api(WifiFixtures.Synthetic);
        var result = await Scan(api, refresh: true);

        Assert.Equal(WifiAvailability.Available, result.Availability);
        Assert.Equal(9, result.Networks.Count);
        Assert.Equal(1, api.DisposeCalls);

        var connected = result.Networks[0];
        Assert.True(connected.IsConnected);
        Assert.Equal("Freebox-Maison", connected.Ssid);
        Assert.Equal("FREEBOX SAS", connected.Vendor.Vendor);
        Assert.Equal("Wi-Fi", connected.InterfaceName);
        Assert.Single(result.Networks, n => n.IsConnected);

        // Tri : connecté, puis signal décroissant.
        Assert.Equal(result.Networks.Skip(1).Select(n => n.RssiDbm).OrderDescending(), result.Networks.Skip(1).Select(n => n.RssiDbm));

        var hidden = Assert.Single(result.Networks, n => n.IsHidden);
        Assert.True(hidden.Vendor.IsLocallyAdministered);
        Assert.Null(hidden.Vendor.Vendor);

        Assert.Equal(new WifiConnection("Freebox-Maison", connected.Bssid, "Wi-Fi", IPAddress.Parse("192.168.1.254")), result.Connection);
        Assert.Contains(result.Channels, c => c is { Band: WifiBand.Band5GHz, Channel: 36, IsConnectedChannel: true });
        Assert.DoesNotContain(result.Channels, c => c.Band == WifiBand.Band6GHz);
    }

    [Fact]
    public async Task Same_bssid_on_two_cards_is_listed_once_with_best_signal()
    {
        var second = Guid.NewGuid();
        var api = WifiFixtures.Api(WifiFixtures.Synthetic);
        api.Interfaces.Add(new(second, "USB Wi-Fi", 4));
        var weaker = api.Entries[FakeWlanApi.Card][3];
        api.Entries[second] = [weaker with { RssiDbm = -40 }];
        var result = await Scan(api);
        Assert.Equal(9, result.Networks.Count);
        Assert.Equal(-40, result.Networks.Single(n => n.Ssid == "Cafe-Libre").RssiDbm);
    }

    [Fact]
    public async Task Ssid_taken_from_elements_when_entry_is_empty()
    {
        var api = new FakeWlanApi();
        api.Entries[FakeWlanApi.Card] = [new([], [0, 1, 2, 3, 4, 5], -60, 0, 2437000, WifiIe.Concat(WifiIe.Ssid("Probe"), WifiIe.Rates(54)))];
        var result = await Scan(api);
        Assert.Equal("Probe", Assert.Single(result.Networks).Ssid);
    }

    [Fact]
    public async Task Works_without_vendor_database()
    {
        var api = WifiFixtures.Api(WifiFixtures.Synthetic);
        var result = await WifiFixtures.Scanner(api).ScanAsync(false, CancellationToken.None);
        Assert.All(result.Networks, n => Assert.Null(n.Vendor.Vendor));
    }

    [Fact]
    public async Task Cancelled_refresh_still_returns_a_result()
    {
        var api = WifiFixtures.Api(WifiFixtures.Synthetic);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var result = await WifiFixtures.Scanner(api).ScanAsync(true, cts.Token);
        Assert.Equal(WifiAvailability.Available, result.Availability);
        Assert.Equal(0, api.ScanCalls);
    }

    // ── Dispositions mémoire ───────────────────────────────────────────────

    [Fact]
    public void Layout_interface_info()
    {
        var raw = new byte[WlanLayout.InterfaceInfoSize];
        FakeWlanApi.Card.TryWriteBytes(raw);
        Encoding.Unicode.GetBytes("Intel Wi-Fi").CopyTo(raw, 16);
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(528), 1);
        Assert.Equal(new WlanInterfaceInfo(FakeWlanApi.Card, "Intel Wi-Fi", 1), WlanLayout.ParseInterface(raw));
    }

    [Fact]
    public void Layout_connection_attributes()
    {
        var raw = new byte[WlanLayout.ConnectionAttributesSize];
        BinaryPrimitives.WriteInt32LittleEndian(raw, 1);
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(520), 4);
        "Home"u8.CopyTo(raw.AsSpan(524));
        byte[] bssid = [0xF4, 0xCA, 0xE5, 1, 2, 3];
        bssid.CopyTo(raw, 560);
        var c = WlanLayout.ParseConnection(raw);
        Assert.Equal(1, c.State);
        Assert.Equal("Home"u8.ToArray(), c.Ssid);
        Assert.Equal(bssid, c.Bssid);

        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(520), 999);
        Assert.Equal(32, WlanLayout.ParseConnection(raw).Ssid.Length);
    }

    [Fact]
    public void Layout_bss_entry_and_information_elements_range()
    {
        var raw = new byte[WlanLayout.BssEntrySize];
        BinaryPrimitives.WriteInt32LittleEndian(raw, 3);
        "Abc"u8.CopyTo(raw.AsSpan(4));
        byte[] bssid = [0, 0x1A, 0x2B, 0, 0, 1];
        bssid.CopyTo(raw, 40);
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56), -67);
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(88), 0x0411);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(92), 2412000);
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(352), 368);
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(356), 40);

        var e = WlanLayout.ParseBssEntry(raw, [1, 2]);
        Assert.Equal("Abc"u8.ToArray(), e.Ssid);
        Assert.Equal(bssid, e.Bssid);
        Assert.Equal(-67, e.RssiDbm);
        Assert.Equal(0x0411, e.Capability);
        Assert.Equal(2412000u, e.CenterFrequencyKhz);
        Assert.Equal([1, 2], e.InformationElements);

        Assert.Equal((368, 40), WlanLayout.InformationElementsRange(raw, 8, 8 + 368 + 40));
        Assert.Null(WlanLayout.InformationElementsRange(raw, 8, 8 + 368 + 39));

        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(352), 12);
        Assert.Null(WlanLayout.InformationElementsRange(raw, 8, 100_000));

        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(356), 0);
        Assert.Equal((0, 0), WlanLayout.InformationElementsRange(raw, 8, 100_000));
    }
}

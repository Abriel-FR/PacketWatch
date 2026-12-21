using PacketWatch.Core.Wifi;

namespace PacketWatch.Core.Tests.Wifi;

/// <summary>
/// Fixtures synthétiques construites d'après la norme (aucun poste Wi-Fi disponible au lot 16b), au format des captures
/// de <c>tools/PacketWatch.V2Check</c>. Une capture réelle (dossier <c>out/wifi_…/ifN</c>) déposée sous <c>Wifi/Fixtures</c>
/// est automatiquement relue par <see cref="Every_capture_parses_without_exception"/>.
/// </summary>
public sealed class WifiFixtureTests
{
    private static readonly IReadOnlyDictionary<string, WifiFixtures.Capture> Synthetic =
        WifiFixtures.Load(WifiFixtures.Synthetic).ToDictionary(c => c.File[3..^4]);

    private static (WifiBand Band, int Channel, WifiElementInfo Info) Decode(string key)
    {
        var e = Synthetic[key].Entry;
        var (band, channel) = WifiChannelAnalyzer.Instance.FromFrequency((int)(e.CenterFrequencyKhz / 1000));
        return (band, channel, WifiElementParser.Instance.Parse(e.InformationElements, band, e.Capability));
    }

    public static TheoryData<string, WifiBand, int, WifiSecurity, WifiStandard, int, int, double?> Expected => new()
    {
        { "F4CAE5112233_Freebox-Maison", WifiBand.Band5GHz, 36, WifiSecurity.Wpa2, WifiStandard.WiFi5, 80, 2, 866.7 },
        { "286FB9AABBCC_Livebox-1234", WifiBand.Band2_4GHz, 6, WifiSecurity.Wpa2Wpa3, WifiStandard.WiFi4, 40, 2, 300.0 },
        { "061122334455_(réseau_masqué)", WifiBand.Band6GHz, 37, WifiSecurity.Wpa3, WifiStandard.WiFi6E, 160, 2, 2402.0 },
        { "001A2B000001_Cafe-Libre", WifiBand.Band2_4GHz, 1, WifiSecurity.Open, WifiStandard.WiFi4, 20, 1, 65.0 },
        { "B827EB010203_Bureau-Corp", WifiBand.Band5GHz, 100, WifiSecurity.Enterprise, WifiStandard.WiFi6, 80, 4, 2402.0 },
        { "001A2B000002_OldRouter", WifiBand.Band2_4GHz, 11, WifiSecurity.Wpa, WifiStandard.Legacy, 20, 1, 54.0 },
        { "001A2B000003_WEP-Legacy", WifiBand.Band2_4GHz, 11, WifiSecurity.Wep, WifiStandard.Legacy, 20, 1, 11.0 },
        { "F4CAE5112234_Guest-OWE", WifiBand.Band5GHz, 44, WifiSecurity.Owe, WifiStandard.WiFi5, 80, 1, 433.3 },
        { "001A2B000004_Broken-AP", WifiBand.Band5GHz, 149, WifiSecurity.Wpa2, WifiStandard.WiFi4, 20, 0, null },
    };

    [Theory]
    [MemberData(nameof(Expected))]
    public void Synthetic_fixture_decodes(string key, WifiBand band, int channel, WifiSecurity security, WifiStandard standard, int width, int streams, double? rate)
    {
        var (b, c, info) = Decode(key);
        Assert.Equal(band, b);
        Assert.Equal(channel, c);
        Assert.Equal(security, info.Security);
        Assert.Equal(standard, info.Standard);
        Assert.Equal(width, info.ChannelWidthMhz);
        Assert.Equal(streams, info.SpatialStreams);
        Assert.Equal(rate, info.MaxRateMbps);
    }

    [Fact]
    public void Synthetic_fixture_wps_and_secondary_channel()
    {
        Assert.Equal(new WpsDeviceInfo("Freebox SAS", "Freebox Server", "v7", "Freebox Delta"), Decode("F4CAE5112233_Freebox-Maison").Info.Wps);
        Assert.Equal(new WpsDeviceInfo("Sagemcom", "Livebox 5", "SG30_sip-fr", null), Decode("286FB9AABBCC_Livebox-1234").Info.Wps);
        Assert.Null(Decode("001A2B000001_Cafe-Libre").Info.Wps);
        Assert.Equal(1, Decode("286FB9AABBCC_Livebox-1234").Info.SecondaryChannelOffset);
        Assert.Null(WifiElementParser.DecodeSsid(Synthetic["061122334455_(réseau_masqué)"].Entry.Ssid));
        Assert.Null(WifiElementParser.ReadSsid(Synthetic["061122334455_(réseau_masqué)"].Entry.InformationElements));
    }

    [Fact]
    public void Every_capture_parses_without_exception()
    {
        var directories = WifiFixtures.AllCaptureDirectories().ToList();
        Assert.NotEmpty(directories);
        foreach (var directory in directories)
        {
            foreach (var capture in WifiFixtures.Load(directory))
            {
                var e = capture.Entry;
                var (band, _) = WifiChannelAnalyzer.Instance.FromFrequency((int)(e.CenterFrequencyKhz / 1000));
                var info = WifiElementParser.Instance.Parse(e.InformationElements, band, e.Capability);
                Assert.Contains(info.ChannelWidthMhz, new[] { 20, 40, 80, 160 });

                // Chaque préfixe (capture tronquée) reste lisible.
                for (var n = 0; n < e.InformationElements.Length; n++)
                {
                    _ = WifiElementParser.Instance.Parse(e.InformationElements.AsSpan(0, n), band, e.Capability);
                }
            }
        }
    }
}

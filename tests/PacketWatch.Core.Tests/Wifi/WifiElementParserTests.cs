using PacketWatch.Core.Wifi;
using static PacketWatch.Core.Tests.Wifi.WifiIe;

namespace PacketWatch.Core.Tests.Wifi;

public sealed class WifiElementParserTests
{
    private static readonly WifiElementParser Parser = WifiElementParser.Instance;

    private static WifiElementInfo Parse(byte[] ie, WifiBand band = WifiBand.Band5GHz, ushort? capability = null) =>
        Parser.Parse(ie, band, capability);

    // ── Sécurité ───────────────────────────────────────────────────────────

    public static TheoryData<int[]?, int[]?, bool, WifiSecurity> SecurityCases => new()
    {
        { null, null, false, WifiSecurity.Open },
        { null, null, true, WifiSecurity.Wep },
        { [2], null, true, WifiSecurity.Wpa2 },
        { [4], null, true, WifiSecurity.Wpa2 },
        { [6], null, true, WifiSecurity.Wpa2 },
        { [2, 6], null, true, WifiSecurity.Wpa2 },
        { [20], null, true, WifiSecurity.Wpa2 },
        { [8], null, true, WifiSecurity.Wpa3 },
        { [9], null, true, WifiSecurity.Wpa3 },
        { [24], null, true, WifiSecurity.Wpa3 },
        { [8, 9], null, true, WifiSecurity.Wpa3 },
        { [2, 8], null, true, WifiSecurity.Wpa2Wpa3 },
        { [4, 9], null, true, WifiSecurity.Wpa2Wpa3 },
        { [8, 2, 6], null, true, WifiSecurity.Wpa2Wpa3 },
        { [18], null, true, WifiSecurity.Owe },
        { [1], null, true, WifiSecurity.Enterprise },
        { [3], null, true, WifiSecurity.Enterprise },
        { [5], null, true, WifiSecurity.Enterprise },
        { [1, 5], null, true, WifiSecurity.Enterprise },
        { [12], null, true, WifiSecurity.Enterprise },
        { [11], null, true, WifiSecurity.Enterprise },
        { [14], null, true, WifiSecurity.Enterprise },
        { [1, 2], null, true, WifiSecurity.Enterprise },
        { [99], null, true, WifiSecurity.Unknown },
        { null, [2], true, WifiSecurity.Wpa },
        { null, [1], true, WifiSecurity.Enterprise },
        { null, [7], true, WifiSecurity.Unknown },
        { [2], [2], true, WifiSecurity.Wpa2 },
        { [8], [2], true, WifiSecurity.Wpa3 },
        { [2, 8], [2], true, WifiSecurity.Wpa2Wpa3 },
        { [2], [1], true, WifiSecurity.Enterprise },
        { [99], [2], true, WifiSecurity.Wpa },
    };

    [Theory]
    [MemberData(nameof(SecurityCases))]
    public void Security_from_rsn_wpa_and_privacy(int[]? rsn, int[]? wpa, bool privacy, WifiSecurity expected)
    {
        var ie = Concat(Ssid("x"), rsn is null ? [] : Rsn(rsn), wpa is null ? [] : Wpa(wpa));
        Assert.Equal(expected, Parse(ie, capability: privacy ? WifiElementParser.CapabilityPrivacy : (ushort)0).Security);
    }

    [Fact]
    public void Without_capability_a_network_without_rsn_is_open()
    {
        Assert.Equal(WifiSecurity.Open, Parser.Parse(Ssid("x"), WifiBand.Band2_4GHz).Security);
        Assert.Equal(WifiSecurity.Wpa2, Parser.Parse(Concat(Ssid("x"), Rsn(2)), WifiBand.Band2_4GHz).Security);
    }

    [Fact]
    public void Wpa_with_other_oui_akm_is_ignored()
    {
        var rsn = El(48, Concat([1, 0], Suite(Ieee, 4), [1, 0], Suite(Ieee, 4), [1, 0], Suite([0x50, 0x6F, 0x9A], 2)));
        Assert.Equal(WifiSecurity.Unknown, Parse(rsn).Security);
    }

    [Fact]
    public void Rsn_with_version_only_uses_standard_defaults()
    {
        // Champs absents : AKM 802.1X par défaut (802.11-2020 §9.4.2.24.1).
        Assert.Equal(WifiSecurity.Enterprise, Parse(El(48, 1, 0)).Security);
    }

    [Fact]
    public void Rsn_with_truncated_akm_list_keeps_readable_suites()
    {
        // Annonce 2 AKM, une seule présente (PSK).
        var body = Concat([1, 0], Suite(Ieee, 4), [1, 0], Suite(Ieee, 4), [2, 0], Suite(Ieee, 2));
        Assert.Equal(WifiSecurity.Wpa2, Parse(El(48, body)).Security);

        // Liste des paires tronquée : aucune AKM lisible.
        var cut = Concat([1, 0], Suite(Ieee, 4), [3, 0], Suite(Ieee, 4));
        Assert.Equal(WifiSecurity.Unknown, Parse(El(48, cut)).Security);

        // Élément d'un octet.
        Assert.Equal(WifiSecurity.Unknown, Parse(El(48, 1)).Security);
    }

    // ── Norme et largeur ───────────────────────────────────────────────────

    [Fact]
    public void Legacy_and_unknown()
    {
        var legacy = Parse(Concat(Ssid("x"), Rates(1, 2, 5.5, 11, 6, 54)), WifiBand.Band2_4GHz);
        Assert.Equal(WifiStandard.Legacy, legacy.Standard);
        Assert.Equal(20, legacy.ChannelWidthMhz);
        Assert.Equal(54.0, legacy.MaxRateMbps);
        Assert.Equal(1, legacy.SpatialStreams);

        var empty = Parse([], WifiBand.Band2_4GHz);
        Assert.Equal(WifiStandard.Unknown, empty.Standard);
        Assert.Null(empty.MaxRateMbps);
        Assert.Equal(0, empty.SpatialStreams);
        Assert.Null(empty.Wps);
    }

    [Theory]
    [InlineData(0, false, 20, 0)]
    [InlineData(1, false, 20, 1)]
    [InlineData(1, true, 40, 1)]
    [InlineData(3, true, 40, -1)]
    [InlineData(0, true, 20, 0)]
    public void Ht_operation_width_and_secondary(int offset, bool anyWidth, int width, int secondary)
    {
        var info = Parse(Concat(HtCap(0x6E, 1), HtOp(6, offset, anyWidth)), WifiBand.Band2_4GHz);
        Assert.Equal(WifiStandard.WiFi4, info.Standard);
        Assert.Equal(width, info.ChannelWidthMhz);
        Assert.Equal(secondary, info.SecondaryChannelOffset);
    }

    [Theory]
    [InlineData(0, 38, 0, 40)]
    [InlineData(1, 42, 0, 80)]
    [InlineData(1, 42, 50, 160)]
    [InlineData(1, 106, 114, 160)]
    [InlineData(1, 42, 155, 160)]
    [InlineData(2, 50, 0, 160)]
    [InlineData(3, 42, 155, 160)]
    public void Vht_operation_width(int code, int ccfs0, int ccfs1, int expected)
    {
        var info = Parse(Concat(HtCap(0x6E, 2), HtOp(36, 1, true), VhtCap(0x60, McsMap(2, 2)), VhtOp(code, ccfs0, ccfs1)));
        Assert.Equal(WifiStandard.WiFi5, info.Standard);
        Assert.Equal(expected, info.ChannelWidthMhz);
    }

    [Fact]
    public void Vht_on_2_4_ghz_stays_wifi4_and_40_mhz_max()
    {
        var info = Parse(Concat(HtCap(0x6E, 2), HtOp(6, 1, true), VhtCap(0x60, McsMap(2, 2)), VhtOp(1, 42)), WifiBand.Band2_4GHz);
        Assert.Equal(WifiStandard.WiFi4, info.Standard);
        Assert.Equal(40, info.ChannelWidthMhz);
        Assert.Equal(300.0, info.MaxRateMbps);
    }

    [Fact]
    public void He_width_from_vht_info_in_he_operation()
    {
        var info = Parse(Concat(HtCap(0x6E, 2), HtOp(36, 1, true), HeCap(0x06, McsMap(2, 2)), HeOp(vhtInfo: [1, 42, 0])));
        Assert.Equal(WifiStandard.WiFi6, info.Standard);
        Assert.Equal(80, info.ChannelWidthMhz);
    }

    [Theory]
    [InlineData(0, 20)]
    [InlineData(1, 40)]
    [InlineData(2, 80)]
    [InlineData(3, 160)]
    public void Six_ghz_operation_width(int code, int expected)
    {
        var info = Parse(Concat(HeCap(0x0E, McsMap(2, 2), McsMap(2, 2)), HeOp(sixGhz: SixGhz(37, code, 39, 47))), WifiBand.Band6GHz);
        Assert.Equal(WifiStandard.WiFi6E, info.Standard);
        Assert.Equal(expected, info.ChannelWidthMhz);
    }

    [Fact]
    public void Six_ghz_operation_after_optional_fields()
    {
        var info = Parse(Concat(HeCap(0x0E, McsMap(1, 2)), HeOp(vhtInfo: [0, 0, 0], sixGhz: SixGhz(5, 2, 7), coHosted: true)), WifiBand.Band6GHz);
        Assert.Equal(80, info.ChannelWidthMhz);
    }

    [Fact]
    public void Six_ghz_without_he_is_still_6e()
    {
        Assert.Equal(WifiStandard.WiFi6E, Parse(Ssid("x"), WifiBand.Band6GHz).Standard);
    }

    [Fact]
    public void He_on_2_4_ghz_is_wifi6()
    {
        var info = Parse(Concat(HtCap(0x6E, 2), HtOp(6, 1, true), HeCap(0x02, McsMap(2, 2)), HeOp()), WifiBand.Band2_4GHz);
        Assert.Equal(WifiStandard.WiFi6, info.Standard);
        Assert.Equal(40, info.ChannelWidthMhz);
    }

    // ── Débit maximal (cas de référence) ───────────────────────────────────

    [Theory]
    // HT : 20 MHz 1 flux GI long / court, 40 MHz 2 et 4 flux GI court.
    [InlineData("ht", 1, 20, false, 65.0)]
    [InlineData("ht", 1, 20, true, 72.2)]
    [InlineData("ht", 2, 40, true, 300.0)]
    [InlineData("ht", 3, 40, false, 405.0)]
    [InlineData("ht", 4, 40, true, 600.0)]
    // VHT : MCS 9.
    [InlineData("vht", 1, 80, true, 433.3)]
    [InlineData("vht", 2, 80, true, 866.7)]
    [InlineData("vht", 2, 80, false, 780.0)]
    [InlineData("vht", 2, 160, true, 1733.3)]
    [InlineData("vht", 4, 160, true, 3466.7)]
    [InlineData("vht", 3, 40, true, 600.0)]
    // HE : MCS 11, GI 0,8 µs.
    [InlineData("he", 1, 20, true, 143.4)]
    [InlineData("he", 2, 80, true, 1201.0)]
    [InlineData("he", 4, 80, true, 2402.0)]
    [InlineData("he", 2, 160, true, 2402.0)]
    public void Max_rate_reference_cases(string kind, int streams, int width, bool shortGi, double expected)
    {
        var htInfo = shortGi ? 0x6E : 0x0E;
        var vhtInfo = (uint)(shortGi ? 0x60 : 0x00) | (width == 160 ? 0x04u : 0u);
        var htOp = HtOp(36, width >= 40 ? 1 : 0, width >= 40);
        var vhtOp = width switch { 160 => VhtOp(1, 42, 50), 80 => VhtOp(1, 42), _ => VhtOp(0, 38) };
        byte[] ie = kind switch
        {
            "ht" => Concat(HtCap(htInfo, streams), htOp),
            "vht" => Concat(HtCap(htInfo, Math.Min(streams, 4)), htOp, VhtCap(vhtInfo, McsMap(streams, 2)), vhtOp),
            _ => Concat(HtCap(htInfo, Math.Min(streams, 4)), htOp, HeCap(width == 160 ? 0x0E : 0x06, McsMap(streams, 2), width == 160 ? McsMap(streams, 2) : null), HeOp(vhtInfo: [(byte)(width >= 80 ? 1 : 0), 42, (byte)(width == 160 ? 50 : 0)])),
        };

        var info = Parse(ie);
        Assert.Equal(width, info.ChannelWidthMhz);
        Assert.Equal(streams, info.SpatialStreams);
        Assert.Equal(expected, info.MaxRateMbps);
    }

    [Fact]
    public void Vht_mcs9_at_20_mhz_falls_back_to_mcs8()
    {
        var info = Parse(Concat(HtCap(0x6E, 1), HtOp(36), VhtCap(0x60, McsMap(1, 2)), VhtOp(0, 36)));
        Assert.Equal(20, info.ChannelWidthMhz);
        Assert.Equal(86.7, info.MaxRateMbps);
    }

    [Fact]
    public void Vht_mcs_map_with_lower_mcs()
    {
        // 2 flux MCS 0-7 à 80 MHz, GI court : 2 × 234 × 6 × 5/6 / 3,6 = 650.
        var info = Parse(Concat(HtCap(0x6E, 2), HtOp(36, 1, true), VhtCap(0x60, McsMap(2, 0)), VhtOp(1, 42)));
        Assert.Equal(650.0, info.MaxRateMbps);
    }

    [Fact]
    public void He_on_2_4_ghz_40_mhz()
    {
        // 2 × 468 × 10 × 5/6 / 13,6 = 573,5.
        var info = Parse(Concat(HtCap(0x6E, 2), HtOp(6, 1, true), HeCap(0x02, McsMap(2, 2)), HeOp()), WifiBand.Band2_4GHz);
        Assert.Equal(573.5, info.MaxRateMbps);
    }

    [Fact]
    public void He_mcs_0_9_map()
    {
        // 1 flux MCS 9 à 80 MHz : 980 × 8 × 5/6 / 13,6 = 480,4.
        var info = Parse(Concat(HeCap(0x06, McsMap(1, 1)), HeOp(vhtInfo: [1, 42, 0])));
        Assert.Equal(480.4, info.MaxRateMbps);
    }

    [Fact]
    public void Rate_not_computable_without_mcs()
    {
        var info = Parse(Concat(HtCap(0x6E, 0), HtOp(36)));
        Assert.Equal(WifiStandard.WiFi4, info.Standard);
        Assert.Equal(0, info.SpatialStreams);
        Assert.Null(info.MaxRateMbps);
    }

    // ── WPS ────────────────────────────────────────────────────────────────

    [Fact]
    public void Wps_manufacturer_model_and_number()
    {
        var info = Parse(Concat(Ssid("x"), Wps(WpsTlv(0x104A, "\x10"), WpsTlv(0x1021, "Freebox SAS"), WpsTlv(0x1023, "Freebox Server"),
            WpsTlv(0x1024, "v7"), WpsTlv(0x1011, "Freebox Delta"))));
        Assert.Equal(new WpsDeviceInfo("Freebox SAS", "Freebox Server", "v7", "Freebox Delta"), info.Wps);
    }

    [Fact]
    public void Wps_fragmented_over_two_elements()
    {
        var all = Concat(WpsTlv(0x1021, "Sagemcom"), WpsTlv(0x1023, "Livebox 5"));
        var ie = Concat(
            El(221, Concat(Suite(WifiIe.Microsoft, 4), all[..7])),
            Ssid("x"),
            El(221, Concat(Suite(WifiIe.Microsoft, 4), all[7..])));
        Assert.Equal(new WpsDeviceInfo("Sagemcom", "Livebox 5", null, null), Parse(ie).Wps);
    }

    [Fact]
    public void Wps_trims_nulls_spaces_and_control_characters()
    {
        var info = Parse(Wps(WpsTlv(0x1021, "  ACME \0\0"), WpsTlv(0x1023, "R\x01X"), WpsTlv(0x1024, "   ")));
        Assert.Equal(new WpsDeviceInfo("ACME", "R·X", null, null), info.Wps);
    }

    [Fact]
    public void Wps_without_device_attributes_or_truncated_is_null_or_partial()
    {
        Assert.Null(Parse(Wps(WpsTlv(0x104A, "\x10"))).Wps);
        Assert.Null(Parse(Ssid("x")).Wps);

        // Attribut annonçant 200 octets : lecture arrêtée, attributs précédents conservés.
        var tlvs = Concat(WpsTlv(0x1021, "ACME"), [0x10, 0x23, 0x00, 0xC8, 0x41]);
        Assert.Equal(new WpsDeviceInfo("ACME", null, null, null), Parse(Wps(tlvs)).Wps);
    }

    // ── SSID ───────────────────────────────────────────────────────────────

    [Fact]
    public void Hidden_ssid()
    {
        Assert.Null(WifiElementParser.ReadSsid(Ssid("")));
        Assert.Null(WifiElementParser.ReadSsid(El(0, 0, 0, 0, 0)));
        Assert.Null(WifiElementParser.ReadSsid(Rates(6)));
        Assert.Null(WifiElementParser.DecodeSsid([]));
        Assert.Equal("Maison", WifiElementParser.ReadSsid(Concat(Ssid("Maison"), Rates(6))));
        Assert.Equal("Café ☕", WifiElementParser.DecodeSsid("Café ☕"u8));
        Assert.Equal("a·b", WifiElementParser.DecodeSsid([0x61, 0x09, 0x62]));
    }

    // ── Robustesse ─────────────────────────────────────────────────────────

    [Fact]
    public void Truncated_last_element_is_ignored()
    {
        var ie = Concat(Ssid("x"), Rsn(2), [61, 22, 6, 5]);
        var info = Parse(ie, WifiBand.Band2_4GHz);
        Assert.Equal(WifiSecurity.Wpa2, info.Security);
        Assert.Equal(WifiStandard.Legacy, info.Standard);
        Assert.Equal(20, info.ChannelWidthMhz);
    }

    [Fact]
    public void Short_elements_never_throw()
    {
        foreach (byte id in new byte[] { 0, 1, 45, 48, 61, 191, 192, 221, 255 })
        {
            for (var len = 0; len < 40; len++)
            {
                var body = Enumerable.Range(0, len).Select(i => (byte)(i * 37 + id)).ToArray();
                foreach (var band in Enum.GetValues<WifiBand>())
                {
                    _ = Parse(El(id, body), band, 0xFFFF);
                }
            }
        }

        foreach (var ext in new byte[] { 35, 36 })
        {
            for (var len = 0; len < 40; len++)
            {
                _ = Parse(El(255, [ext, .. Enumerable.Repeat((byte)0xFF, len)]), WifiBand.Band6GHz);
                _ = Parse(El(255, [ext, .. new byte[len]]), WifiBand.Band5GHz);
            }
        }

        _ = Parse(El(221, 0x00, 0x50, 0xF2, 1));
        _ = Parse(El(221, 0x00, 0x50, 0xF2, 4));
    }

    [Fact]
    public void Every_prefix_of_a_rich_element_list_parses()
    {
        var ie = Concat(Ssid("Test"), Rates(6, 54), Rsn(2, 8), Wpa(2), HtCap(0x6E, 2), HtOp(36, 1, true), VhtCap(0x64, McsMap(2, 2)),
            VhtOp(1, 42, 50), HeCap(0x0E, McsMap(2, 2), McsMap(2, 2)), HeOp(vhtInfo: [1, 42, 50]), Wps(WpsTlv(0x1021, "ACME")));
        for (var n = 0; n <= ie.Length; n++)
        {
            foreach (var band in Enum.GetValues<WifiBand>())
            {
                _ = Parse(ie[..n], band, 0x0011);
            }
        }
    }

    [Fact]
    public void Random_bytes_never_throw()
    {
        var random = new Random(16_2);
        for (var i = 0; i < 20_000; i++)
        {
            var b = new byte[random.Next(0, 300)];
            random.NextBytes(b);
            _ = Parse(b, (WifiBand)random.Next(0, 4), (ushort)random.Next(0, 0x10000));
            _ = WifiElementParser.ReadSsid(b);
        }
    }
}

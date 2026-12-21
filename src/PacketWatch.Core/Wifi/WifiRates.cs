namespace PacketWatch.Core.Wifi;

/// <summary>
/// Débit maximal théorique (§V2.4.2) : flux spatiaux × sous-porteuses de données (largeur) × bits par symbole × rendement
/// ÷ durée du symbole (intervalle de garde). Capacités de réception annoncées par le point d'accès, largeur d'exploitation.
/// </summary>
internal static class WifiRates
{
    /// <summary>Retourne (flux spatiaux, débit en Mb/s arrondi au dixième) ; (0, <c>null</c>) si rien n'est calculable.</summary>
    public static (int Streams, double? Rate) Maximum(WifiElementParser.Elements e, WifiBand band, int width)
    {
        if (He(e, band, width) is { } he)
        {
            return he;
        }

        if (band != WifiBand.Band2_4GHz && Vht(e, width) is { } vht)
        {
            return vht;
        }

        if (Ht(e, Math.Min(width, 40)) is { } ht)
        {
            return ht;
        }

        return e.LegacyMaxMbps > 0 ? (1, e.LegacyMaxMbps) : (0, null);
    }

    // ── Formules ───────────────────────────────────────────────────────────

    /// <summary>HT / VHT (sous-porteuses de 312,5 kHz) : symbole de 3,2 µs + intervalle de garde 0,8 µs (long) ou 0,4 µs (court).</summary>
    public static double VhtRate(int streams, int width, int bitsPerSymbol, double coding, bool shortGi) =>
        streams * VhtDataTones(width) * bitsPerSymbol * coding / (shortGi ? 3.6 : 4.0);

    /// <summary>HE (sous-porteuses de 78,125 kHz) : symbole de 12,8 µs + intervalle de garde le plus court (0,8 µs).</summary>
    public static double HeRate(int streams, int width, int bitsPerSymbol, double coding) =>
        streams * HeDataTones(width) * bitsPerSymbol * coding / 13.6;

    private static int VhtDataTones(int width) => width switch { 40 => 108, 80 => 234, 160 => 468, _ => 52 };

    private static int HeDataTones(int width) => width switch { 40 => 468, 80 => 980, 160 => 1960, _ => 234 };

    /// <summary>MCS → (bits par symbole, rendement) ; 7 = 64-QAM 5/6, 8 = 256-QAM 3/4, 9 = 256-QAM 5/6, 11 = 1024-QAM 5/6.</summary>
    private static (int Bits, double Coding) Modulation(int mcs) => mcs switch
    {
        >= 11 => (10, 5.0 / 6),
        10 => (10, 3.0 / 4),
        9 => (8, 5.0 / 6),
        8 => (8, 3.0 / 4),
        _ => (6, 5.0 / 6),
    };

    private static double Round(double rate) => Math.Round(rate, 1, MidpointRounding.AwayFromZero);

    // ── HT ─────────────────────────────────────────────────────────────────

    /// <summary>HT Capabilities : informations (2), A-MPDU (1), jeu MCS (16) ; octet k du masque Rx non nul → flux k+1 (MCS 8k à 8k+7).</summary>
    private static (int, double?)? Ht(WifiElementParser.Elements e, int width)
    {
        if (e.HtCapabilities is not { Length: >= 7 } ht)
        {
            return null;
        }

        var streams = 0;
        for (var k = 0; k < 4 && 3 + k < ht.Length; k++)
        {
            if (ht[3 + k] != 0)
            {
                streams = k + 1;
            }
        }

        if (streams == 0)
        {
            return null;
        }

        var shortGi = width == 40 ? (ht[0] & 0x40) != 0 : (ht[0] & 0x20) != 0;
        var (bits, coding) = Modulation(7);
        return (streams, Round(VhtRate(streams, width, bits, coding, shortGi)));
    }

    // ── VHT ────────────────────────────────────────────────────────────────

    /// <summary>VHT Capabilities : informations (4), carte MCS Rx (2 octets, 2 bits par flux : 0 → MCS 7, 1 → 8, 2 → 9, 3 → absent).</summary>
    private static (int, double?)? Vht(WifiElementParser.Elements e, int width)
    {
        if (e.VhtCapabilities is not { Length: >= 6 } vht)
        {
            return null;
        }

        var map = vht[4] | (vht[5] << 8);
        bool shortGi = width switch
        {
            160 => (vht[0] & 0x40) != 0,
            80 => (vht[0] & 0x20) != 0,
            40 => e.HtCapabilities is { Length: >= 1 } h40 && (h40[0] & 0x40) != 0,
            _ => e.HtCapabilities is { Length: >= 1 } h20 && (h20[0] & 0x20) != 0,
        };

        var streams = 0;
        double best = 0;
        for (var nss = 1; nss <= 8; nss++)
        {
            var value = (map >> ((nss - 1) * 2)) & 0x03;
            if (value == 3)
            {
                continue;
            }

            var mcs = 7 + value;
            if (width == 20 && mcs == 9 && nss is not (3 or 6))
            {
                mcs = 8; // MCS 9 non valide en 20 MHz pour ces nombres de flux.
            }

            streams = nss;
            var (bits, coding) = Modulation(mcs);
            best = Math.Max(best, VhtRate(nss, width, bits, coding, shortGi));
        }

        return streams == 0 ? null : (streams, Round(best));
    }

    // ── HE ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// HE Capabilities : MAC (6), PHY (11), puis cartes MCS Rx/Tx ≤ 80 MHz (2 + 2), 160 MHz si PHY bit 3 (2 + 2), 80+80 si bit 4.
    /// 2 bits par flux : 0 → MCS 7, 1 → MCS 9, 2 → MCS 11, 3 → absent.
    /// </summary>
    private static (int, double?)? He(WifiElementParser.Elements e, WifiBand band, int width)
    {
        if (e.HeCapabilities is not { Length: >= 19 } he)
        {
            return null;
        }

        var widthSet = he[6];
        var p = 17;
        var map = he[p] | (he[p + 1] << 8);
        if (width == 160 && band != WifiBand.Band2_4GHz && (widthSet & 0x08) != 0 && he.Length >= 23)
        {
            map = he[p + 4] | (he[p + 5] << 8);
        }

        if (band == WifiBand.Band2_4GHz)
        {
            width = Math.Min(width, 40);
        }

        var streams = 0;
        double best = 0;
        for (var nss = 1; nss <= 8; nss++)
        {
            var value = (map >> ((nss - 1) * 2)) & 0x03;
            if (value == 3)
            {
                continue;
            }

            streams = nss;
            var (bits, coding) = Modulation(7 + value * 2);
            best = Math.Max(best, HeRate(nss, width, bits, coding));
        }

        return streams == 0 ? null : (streams, Round(best));
    }
}

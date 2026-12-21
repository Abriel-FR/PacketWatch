using System.Buffers.Binary;
using System.Text;

namespace PacketWatch.Core.Wifi;

/// <summary>
/// Lecture des éléments d'information d'un BSS (§V2.4.2) : sécurité (RSN 48, WPA 221), norme et largeur
/// (HT 45/61, VHT 191/192, HE 255/35-36), débit maximal théorique, WPS (221 type 4).
/// Sans état, thread-safe. Ne lève jamais d'exception : un élément tronqué ou malformé est ignoré, la lecture s'arrête
/// au premier élément qui dépasse la fin du tampon.
/// </summary>
public sealed class WifiElementParser : IWifiElementParser
{
    /// <summary>Bit « Privacy » du champ Capability Information de l'entrée BSS (WEP sans RSN ni WPA).</summary>
    public const ushort CapabilityPrivacy = 0x0010;

    public static WifiElementParser Instance { get; } = new();

    /// <summary>Sans le champ Capability Information : un réseau sans RSN ni WPA est considéré ouvert (WEP indétectable).</summary>
    public WifiElementInfo Parse(ReadOnlySpan<byte> informationElements, WifiBand band) =>
        Parse(informationElements, band, null);

    /// <param name="informationElements">Éléments bruts (fichiers <c>.bin</c> de la console V2Check).</param>
    /// <param name="band">Bande de réception (6E, 2,4 GHz sans VHT…).</param>
    /// <param name="capability">Champ Capability Information de l'entrée BSS ; <c>null</c> si inconnu.</param>
    public WifiElementInfo Parse(ReadOnlySpan<byte> informationElements, WifiBand band, ushort? capability)
    {
        var e = Collect(informationElements);
        var security = Security(e, capability);
        var (width, secondary) = Width(e, band);
        var standard = Standard(e, band);
        var (streams, rate) = WifiRates.Maximum(e, band, width);
        return new WifiElementInfo(security, width, standard, streams, rate, Wps(e.Wps)) { SecondaryChannelOffset = secondary };
    }

    /// <summary>SSID de l'élément 0 ; <c>null</c> si absent ou masqué (longueur nulle ou octets nuls).</summary>
    public static string? ReadSsid(ReadOnlySpan<byte> informationElements)
    {
        foreach (var (id, body) in Enumerate(informationElements))
        {
            if (id == 0)
            {
                return DecodeSsid(body);
            }
        }

        return null;
    }

    /// <summary>SSID lisible ; <c>null</c> si masqué. Caractères de contrôle remplacés par « · ».</summary>
    public static string? DecodeSsid(ReadOnlySpan<byte> ssid)
    {
        if (ssid.Length > 32)
        {
            ssid = ssid[..32];
        }

        if (ssid.Length == 0 || !ssid.ContainsAnyExcept((byte)0))
        {
            return null;
        }

        return Clean(Encoding.UTF8.GetString(ssid));
    }

    // ── Collecte ───────────────────────────────────────────────────────────

    internal sealed class Elements
    {
        public byte[]? Rsn;
        public byte[]? Wpa;
        public byte[]? HtCapabilities;
        public byte[]? HtOperation;
        public byte[]? VhtCapabilities;
        public byte[]? VhtOperation;
        public byte[]? HeCapabilities;
        public byte[]? HeOperation;
        public bool AnyElement;
        public double LegacyMaxMbps;
        public List<byte>? Wps;
    }

    /// <summary>Énumère les éléments complets (id, contenu) ; s'arrête au premier élément tronqué.</summary>
    internal static List<(byte Id, byte[] Body)> Enumerate(ReadOnlySpan<byte> ie)
    {
        var list = new List<(byte, byte[])>();
        var pos = 0;
        while (pos + 2 <= ie.Length)
        {
            var id = ie[pos];
            int len = ie[pos + 1];
            if (pos + 2 + len > ie.Length)
            {
                break;
            }

            list.Add((id, ie.Slice(pos + 2, len).ToArray()));
            pos += 2 + len;
        }

        return list;
    }

    private static readonly byte[] MicrosoftOui = [0x00, 0x50, 0xF2];

    internal static Elements Collect(ReadOnlySpan<byte> ie)
    {
        var e = new Elements();
        foreach (var (id, body) in Enumerate(ie))
        {
            e.AnyElement = true;
            switch (id)
            {
                case 1 or 50:
                    foreach (var r in body)
                    {
                        var value = r & 0x7F;
                        if (value is > 0 and <= 108)
                        {
                            e.LegacyMaxMbps = Math.Max(e.LegacyMaxMbps, value / 2.0);
                        }
                    }

                    break;
                case 45:
                    e.HtCapabilities ??= body;
                    break;
                case 48:
                    e.Rsn ??= body;
                    break;
                case 61:
                    e.HtOperation ??= body;
                    break;
                case 191:
                    e.VhtCapabilities ??= body;
                    break;
                case 192:
                    e.VhtOperation ??= body;
                    break;
                case 221 when body.Length >= 4 && body.AsSpan(0, 3).SequenceEqual(MicrosoftOui):
                    if (body[3] == 1)
                    {
                        e.Wpa ??= body[4..];
                    }
                    else if (body[3] == 4)
                    {
                        // WPS fragmenté sur plusieurs éléments 221 : contenus concaténés dans l'ordre.
                        (e.Wps ??= []).AddRange(body.AsSpan(4).ToArray());
                    }

                    break;
                case 255 when body.Length >= 1:
                    if (body[0] == 35)
                    {
                        e.HeCapabilities ??= body[1..];
                    }
                    else if (body[0] == 36)
                    {
                        e.HeOperation ??= body[1..];
                    }

                    break;
            }
        }

        return e;
    }

    // ── Sécurité ───────────────────────────────────────────────────────────

    [Flags]
    private enum Akm
    {
        None = 0,
        Psk = 1,
        Sae = 2,
        Enterprise = 4,
        Owe = 8,
        Other = 16,
    }

    private static readonly byte[] Ieee80211Oui = [0x00, 0x0F, 0xAC];

    private static WifiSecurity Security(Elements e, ushort? capability)
    {
        var rsn = e.Rsn is { } r ? RsnAkms(r) : (Akm?)null;
        var wpa = e.Wpa is { } w ? WpaAkms(w) : (Akm?)null;
        if (rsn is null && wpa is null)
        {
            return capability is { } c && (c & CapabilityPrivacy) != 0 ? WifiSecurity.Wep : WifiSecurity.Open;
        }

        var all = (rsn ?? Akm.None) | (wpa ?? Akm.None);
        if ((all & Akm.Enterprise) != 0)
        {
            return WifiSecurity.Enterprise;
        }

        if (rsn is { } akm)
        {
            if ((akm & Akm.Sae) != 0)
            {
                return (akm & Akm.Psk) != 0 ? WifiSecurity.Wpa2Wpa3 : WifiSecurity.Wpa3;
            }

            if ((akm & Akm.Psk) != 0)
            {
                // WPA/WPA2 mixte : affiché WPA2 (la protection la plus forte proposée).
                return WifiSecurity.Wpa2;
            }

            if ((akm & Akm.Owe) != 0)
            {
                return WifiSecurity.Owe;
            }
        }

        if (wpa is { } wAkm && (wAkm & Akm.Psk) != 0)
        {
            return WifiSecurity.Wpa;
        }

        return WifiSecurity.Unknown;
    }

    /// <summary>
    /// RSNE : version (2), groupe (4), paires (2 + 4n), AKM (2 + 4n), capacités. Champs absents en fin d'élément :
    /// valeurs par défaut de la norme (AKM 802.1X). Liste annoncée plus longue que l'élément : suites lisibles seulement.
    /// </summary>
    private static Akm RsnAkms(ReadOnlySpan<byte> b)
    {
        if (b.Length < 2)
        {
            return Akm.Other;
        }

        return ReadAkms(b, 2, Ieee80211Oui, RsnAkm);
    }

    /// <summary>WPA (00:50:F2 type 1) : même disposition que RSN après l'en-tête du fabricant.</summary>
    private static Akm WpaAkms(ReadOnlySpan<byte> b)
    {
        if (b.Length < 2)
        {
            return Akm.Other;
        }

        return ReadAkms(b, 2, MicrosoftOui, WpaAkm);
    }

    private static Akm ReadAkms(ReadOnlySpan<byte> b, int p, byte[] oui, Func<int, Akm> map)
    {
        // Suite de groupe.
        if (p + 4 > b.Length)
        {
            return map(1);
        }

        p += 4;
        if (p + 2 > b.Length)
        {
            return map(1);
        }

        int pairwise = BinaryPrimitives.ReadUInt16LittleEndian(b[p..]);
        p += 2;
        if (p + pairwise * 4 + 2 > b.Length)
        {
            // Liste des paires tronquée : aucune AKM lisible.
            return pairwise * 4 + p > b.Length ? Akm.Other : map(1);
        }

        p += pairwise * 4;
        int count = BinaryPrimitives.ReadUInt16LittleEndian(b[p..]);
        p += 2;
        var akm = Akm.None;
        for (var i = 0; i < count && p + 4 <= b.Length; i++, p += 4)
        {
            akm |= b.Slice(p, 3).SequenceEqual(oui) ? map(b[p + 3]) : Akm.Other;
        }

        return akm == Akm.None ? Akm.Other : akm;
    }

    private static Akm RsnAkm(int suite) => suite switch
    {
        1 or 3 or 5 or 11 or 12 or 13 or 14 or 15 or 16 or 17 or 22 or 23 => Akm.Enterprise,
        2 or 4 or 6 or 19 or 20 => Akm.Psk,
        8 or 9 or 24 or 25 => Akm.Sae,
        18 => Akm.Owe,
        _ => Akm.Other,
    };

    private static Akm WpaAkm(int suite) => suite switch
    {
        1 => Akm.Enterprise,
        2 => Akm.Psk,
        _ => Akm.Other,
    };

    // ── Largeur et norme ───────────────────────────────────────────────────

    private static (int Width, int Secondary) Width(Elements e, WifiBand band)
    {
        var secondary = 0;
        var width = 20;
        if (e.HtOperation is { Length: >= 2 } ht)
        {
            secondary = (ht[1] & 0x03) switch { 1 => 1, 3 => -1, _ => 0 };
            if ((ht[1] & 0x04) != 0 && secondary != 0)
            {
                width = 40;
            }
        }

        if (band == WifiBand.Band2_4GHz)
        {
            return (width, secondary);
        }

        if (band == WifiBand.Band6GHz && SixGhzWidth(e.HeOperation) is { } six)
        {
            return (six, 0);
        }

        if (e.VhtOperation is { Length: >= 3 } vht)
        {
            width = VhtWidth(vht[0], vht[1], vht[2]) ?? width;
        }
        else if (VhtInfoFromHe(e.HeOperation) is { } info)
        {
            width = VhtWidth(info[0], info[1], info[2]) ?? width;
        }

        return (width, width == 40 ? secondary : 0);
    }

    /// <summary>VHT Operation Information : 0 = 20/40 (selon HT), 1 = 80 ou 160 (CCFS1 à ±8 de CCFS0) ou 80+80, 2 = 160, 3 = 80+80.</summary>
    private static int? VhtWidth(byte channelWidth, byte ccfs0, byte ccfs1) => channelWidth switch
    {
        0 => null,
        1 when ccfs1 != 0 && Math.Abs(ccfs1 - ccfs0) >= 8 => 160,
        1 => 80,
        2 or 3 => 160,
        _ => null,
    };

    /// <summary>HE Operation : paramètres (3 octets), couleur (1), MCS de base (2), puis VHT Op. Info (3) si bit 14.</summary>
    private static byte[]? VhtInfoFromHe(byte[]? he)
    {
        if (he is not { Length: >= 6 })
        {
            return null;
        }

        var parameters = he[0] | (he[1] << 8) | (he[2] << 16);
        return (parameters & (1 << 14)) != 0 && he.Length >= 9 ? he[6..9] : null;
    }

    /// <summary>6 GHz Operation Information (bit 17) : canal primaire, contrôle (largeur bits 0-1), CCFS0, CCFS1, débit minimal.</summary>
    private static int? SixGhzWidth(byte[]? he)
    {
        if (he is not { Length: >= 6 })
        {
            return null;
        }

        var parameters = he[0] | (he[1] << 8) | (he[2] << 16);
        if ((parameters & (1 << 17)) == 0)
        {
            return null;
        }

        var p = 6;
        if ((parameters & (1 << 14)) != 0)
        {
            p += 3;
        }

        if ((parameters & (1 << 15)) != 0)
        {
            p += 1;
        }

        if (p + 5 > he.Length)
        {
            return null;
        }

        return (he[p + 1] & 0x03) switch { 0 => 20, 1 => 40, 2 => 80, _ => 160 };
    }

    private static WifiStandard Standard(Elements e, WifiBand band)
    {
        if (e.HeCapabilities is not null || e.HeOperation is not null || band == WifiBand.Band6GHz)
        {
            return band == WifiBand.Band6GHz ? WifiStandard.WiFi6E : WifiStandard.WiFi6;
        }

        if ((e.VhtCapabilities is not null || e.VhtOperation is not null) && band != WifiBand.Band2_4GHz)
        {
            return WifiStandard.WiFi5;
        }

        if (e.HtCapabilities is not null || e.HtOperation is not null)
        {
            return WifiStandard.WiFi4;
        }

        return e.AnyElement ? WifiStandard.Legacy : WifiStandard.Unknown;
    }

    // ── WPS ───────────────────────────────────────────────────────────────

    /// <summary>Attributs WPS (type 2 octets, longueur 2 octets, gros-boutiste) : 0x1021 fabricant, 0x1023 modèle, 0x1024 n° de modèle, 0x1011 nom.</summary>
    private static WpsDeviceInfo? Wps(List<byte>? data)
    {
        if (data is null)
        {
            return null;
        }

        var b = data.ToArray().AsSpan();
        string? manufacturer = null, model = null, number = null, device = null;
        var p = 0;
        while (p + 4 <= b.Length)
        {
            int type = BinaryPrimitives.ReadUInt16BigEndian(b[p..]);
            int len = BinaryPrimitives.ReadUInt16BigEndian(b[(p + 2)..]);
            p += 4;
            if (p + len > b.Length)
            {
                break;
            }

            var value = b.Slice(p, len);
            switch (type)
            {
                case 0x1021: manufacturer ??= Text(value); break;
                case 0x1023: model ??= Text(value); break;
                case 0x1024: number ??= Text(value); break;
                case 0x1011: device ??= Text(value); break;
            }

            p += len;
        }

        return manufacturer is null && model is null && number is null && device is null
            ? null
            : new WpsDeviceInfo(manufacturer, model, number, device);
    }

    private static string? Text(ReadOnlySpan<byte> value)
    {
        var end = value.IndexOf((byte)0);
        if (end >= 0)
        {
            value = value[..end];
        }

        var text = Clean(Encoding.UTF8.GetString(value)).Trim();
        return text.Length == 0 ? null : text;
    }

    private static string Clean(string text) =>
        text.Any(char.IsControl) ? new string(text.Select(c => char.IsControl(c) ? '·' : c).ToArray()) : text;
}

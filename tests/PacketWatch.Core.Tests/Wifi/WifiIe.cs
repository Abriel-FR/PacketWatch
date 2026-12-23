using System.Buffers.Binary;
using System.Net.NetworkInformation;
using System.Text;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.Wifi;

namespace PacketWatch.Core.Tests.Wifi;

/// <summary>Construction d'éléments d'information d'après la norme 802.11 (mêmes règles que les fixtures synthétiques).</summary>
internal static class WifiIe
{
    public static readonly byte[] Ieee = [0x00, 0x0F, 0xAC];
    public static readonly byte[] Microsoft = [0x00, 0x50, 0xF2];

    public static byte[] Concat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();

    public static byte[] El(byte id, params byte[] body) => [id, (byte)body.Length, .. body];

    public static byte[] Ssid(string ssid) => El(0, Encoding.UTF8.GetBytes(ssid));

    public static byte[] Rates(params double[] mbps) => El(1, mbps.Select(r => (byte)(r * 2)).ToArray());

    public static byte[] Suite(byte[] oui, int type) => [.. oui, (byte)type];

    private static byte[] U16(int v)
    {
        var b = new byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(b, (ushort)v);
        return b;
    }

    public static byte[] RsnBody(int[] akms, int[]? pairwise = null, int group = 4)
    {
        pairwise ??= [4];
        return Concat(
            U16(1), Suite(Ieee, group),
            U16(pairwise.Length), Concat(pairwise.Select(p => Suite(Ieee, p)).ToArray()),
            U16(akms.Length), Concat(akms.Select(a => Suite(Ieee, a)).ToArray()),
            U16(0));
    }

    public static byte[] Rsn(params int[] akms) => El(48, RsnBody(akms));

    public static byte[] Wpa(params int[] akms) => El(221, Concat(
        Suite(Microsoft, 1), U16(1), Suite(Microsoft, 2), U16(1), Suite(Microsoft, 2),
        U16(akms.Length), Concat(akms.Select(a => Suite(Microsoft, a)).ToArray())));

    /// <summary>HT Capabilities (26 octets) : <paramref name="info"/> (0x20 GI court 20 MHz, 0x40 GI court 40 MHz), masque MCS de <paramref name="streams"/> flux.</summary>
    public static byte[] HtCap(int info, int streams)
    {
        var body = new byte[26];
        BinaryPrimitives.WriteUInt16LittleEndian(body, (ushort)info);
        body[2] = 0x17;
        for (var i = 0; i < streams; i++)
        {
            body[3 + i] = 0xFF;
        }

        return El(45, body);
    }

    /// <summary>HT Operation (22 octets) : décalage secondaire (1 au-dessus, 3 au-dessous), largeur STA.</summary>
    public static byte[] HtOp(int primary, int offset = 0, bool anyWidth = false)
    {
        var body = new byte[22];
        body[0] = (byte)primary;
        body[1] = (byte)(offset | (anyWidth ? 0x04 : 0));
        return El(61, body);
    }

    /// <summary>VHT Capabilities (12 octets) : informations (0x20 GI court 80, 0x40 GI court 160, bits 2-3 largeurs), carte MCS Rx/Tx.</summary>
    public static byte[] VhtCap(uint info, int map)
    {
        var body = new byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(body, info);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), (ushort)map);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(8), (ushort)map);
        return El(191, body);
    }

    public static byte[] VhtOp(int width, int ccfs0, int ccfs1 = 0) => El(192, (byte)width, (byte)ccfs0, (byte)ccfs1, 0xFC, 0xFF);

    /// <summary>HE Capabilities : MAC (6), PHY (11, octet 0 = largeurs : 0x02 40 MHz 2,4 GHz, 0x04 40/80, 0x08 160, 0x10 80+80), cartes MCS.</summary>
    public static byte[] HeCap(int phy0, int map80, int? map160 = null)
    {
        var body = new List<byte> { 35 };
        body.AddRange(new byte[6]);
        body.Add((byte)phy0);
        body.AddRange(new byte[10]);
        body.AddRange(U16(map80));
        body.AddRange(U16(map80));
        if (map160 is { } m)
        {
            body.AddRange(U16(m));
            body.AddRange(U16(m));
        }

        return El(255, body.ToArray());
    }

    /// <summary>HE Operation : paramètres (bit 14 VHT Op. Info, bit 15 co-hébergé, bit 17 6 GHz), couleur, MCS de base, champs facultatifs.</summary>
    public static byte[] HeOp(byte[]? vhtInfo = null, byte[]? sixGhz = null, bool coHosted = false)
    {
        var parameters = (vhtInfo is null ? 0 : 1 << 14) | (coHosted ? 1 << 15 : 0) | (sixGhz is null ? 0 : 1 << 17);
        var body = new List<byte> { 36, (byte)parameters, (byte)(parameters >> 8), (byte)(parameters >> 16), 0x01, 0xFC, 0xFF };
        if (vhtInfo is not null)
        {
            body.AddRange(vhtInfo);
        }

        if (coHosted)
        {
            body.Add(0);
        }

        if (sixGhz is not null)
        {
            body.AddRange(sixGhz);
        }

        return El(255, body.ToArray());
    }

    /// <summary>6 GHz Operation Information : canal primaire, contrôle (largeur 0-3), CCFS0, CCFS1, débit minimal.</summary>
    public static byte[] SixGhz(int primary, int widthCode, int ccfs0, int ccfs1 = 0) => [(byte)primary, (byte)widthCode, (byte)ccfs0, (byte)ccfs1, 6];

    public static byte[] WpsTlv(int type, string value)
    {
        var v = Encoding.UTF8.GetBytes(value);
        var b = new byte[4 + v.Length];
        BinaryPrimitives.WriteUInt16BigEndian(b, (ushort)type);
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(2), (ushort)v.Length);
        v.CopyTo(b, 4);
        return b;
    }

    public static byte[] Wps(params byte[][] tlvs) => El(221, Concat(Suite(Microsoft, 4), Concat(tlvs)));

    /// <summary>Carte MCS : 2 bits par flux pour <paramref name="streams"/> flux à la valeur <paramref name="value"/>, les autres « absent ».</summary>
    public static int McsMap(int streams, int value)
    {
        var map = 0xFFFF;
        for (var i = 0; i < streams; i++)
        {
            map &= ~(3 << (i * 2));
            map |= value << (i * 2);
        }

        return map;
    }

    private static int _networks;

    public static WifiNetwork Network(WifiBand band, int channel, int width = 20, int secondary = 0, bool connected = false, string? ssid = "net", string? mac = null, int rssi = -50)
    {
        mac ??= $"02-00-5E-{Interlocked.Increment(ref _networks) % 256:X2}-53-01";   // un appareil différent à chaque appel
        var elements = new WifiElementInfo(WifiSecurity.Wpa2, width, WifiStandard.WiFi5, 1, null, null) { SecondaryChannelOffset = secondary };
        return new WifiNetwork(ssid, PhysicalAddress.Parse(mac), rssi, band, WifiChannelAnalyzer.Frequency(band, channel), channel, elements,
            MacVendor.Unknown, connected, "Wi-Fi");
    }
}

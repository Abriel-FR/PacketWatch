using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace PacketWatch.V2Check;

/// <summary>Lecture sommaire des éléments d'information, pour contrôler les fixtures (le vrai décodage est au lot 16).</summary>
internal static class IeDump
{
    public static void Summarize(Report r, byte[] ie, string indent)
    {
        var ids = new List<string>();
        var details = new List<string>();
        var pos = 0;
        while (pos + 2 <= ie.Length)
        {
            int id = ie[pos];
            int len = ie[pos + 1];
            if (pos + 2 + len > ie.Length)
            {
                ids.Add($"{id}(tronqué)");
                break;
            }

            var body = ie.AsSpan(pos + 2, len);
            var ext = id == 255 && len > 0 ? body[0] : -1;
            ids.Add(ext >= 0 ? $"255/{ext}" : id.ToString(CultureInfo.InvariantCulture));
            try
            {
                Describe(id, ext, body, details);
            }
            catch (ArgumentOutOfRangeException)
            {
                details.Add($"élément {id} illisible (longueur {len})");
            }

            pos += 2 + len;
        }

        r.Line($"{indent}IE : {string.Join(" ", ids)}");
        foreach (var d in details)
        {
            r.Line($"{indent}{d}");
        }
    }

    private static void Describe(int id, int ext, ReadOnlySpan<byte> b, List<string> details)
    {
        switch (id)
        {
            case 3 when b.Length >= 1:
                details.Add($"DS : canal {b[0]}");
                break;
            case 48:
                details.Add("RSN (48) : " + Rsn(b));
                break;
            case 61 when b.Length >= 2:
                details.Add($"HT op (61) : primaire {b[0]}, décalage secondaire {b[1] & 0x03}, largeur STA {((b[1] >> 2) & 1) switch { 1 => "40", _ => "20" }} MHz");
                break;
            case 192 when b.Length >= 3:
                details.Add($"VHT op (192) : largeur {b[0]} (0=20/40, 1=80/160/80+80), seg0 {b[1]}, seg1 {b[2]}");
                break;
            case 221 when b.Length >= 4:
                Vendor(b, details);
                break;
            case 255 when ext is 35:
                details.Add("HE capabilities (255/35) présent");
                break;
            case 255 when ext is 36:
                details.Add($"HE operation (255/36) présent, {b.Length - 1} o");
                break;
            case 255 when ext is 106 or 108:
                details.Add($"EHT (255/{ext}) présent");
                break;
        }
    }

    private static string Rsn(ReadOnlySpan<byte> b)
    {
        var p = 2; // version
        var group = Suite(b.Slice(p, 4));
        p += 4;
        int pc = BinaryPrimitives.ReadUInt16LittleEndian(b[p..]);
        p += 2;
        var pairwise = new List<string>();
        for (var i = 0; i < pc; i++, p += 4)
        {
            pairwise.Add(Suite(b.Slice(p, 4)));
        }

        int ac = BinaryPrimitives.ReadUInt16LittleEndian(b[p..]);
        p += 2;
        var akm = new List<string>();
        for (var i = 0; i < ac; i++, p += 4)
        {
            akm.Add(Akm(b.Slice(p, 4)));
        }

        var caps = b.Length >= p + 2 ? $", capacités 0x{BinaryPrimitives.ReadUInt16LittleEndian(b[p..]):X4}" : "";
        return $"groupe {group}, paires [{string.Join(", ", pairwise)}], AKM [{string.Join(", ", akm)}]{caps}";
    }

    private static string Suite(ReadOnlySpan<byte> s) => IsIeee(s)
        ? s[3] switch { 1 => "WEP40", 2 => "TKIP", 4 => "CCMP", 5 => "WEP104", 6 => "BIP-CMAC", 8 => "GCMP", 9 => "GCMP-256", 10 => "CCMP-256", _ => $"?{s[3]}" }
        : Convert.ToHexString(s);

    private static string Akm(ReadOnlySpan<byte> s) => IsIeee(s)
        ? s[3] switch
        {
            1 => "802.1X", 2 => "PSK", 3 => "FT-802.1X", 4 => "FT-PSK", 5 => "802.1X-SHA256", 6 => "PSK-SHA256",
            8 => "SAE", 9 => "FT-SAE", 11 => "SuiteB", 12 => "SuiteB-192", 18 => "OWE", 24 => "SAE-EXT",
            _ => $"?{s[3]}",
        }
        : Convert.ToHexString(s);

    private static bool IsIeee(ReadOnlySpan<byte> s) => s[0] == 0x00 && s[1] == 0x0F && s[2] == 0xAC;

    private static void Vendor(ReadOnlySpan<byte> b, List<string> details)
    {
        var msft = b[0] == 0x00 && b[1] == 0x50 && b[2] == 0xF2;
        if (msft && b[3] == 1)
        {
            details.Add("WPA (221, 00:50:F2/1) présent");
        }
        else if (msft && b[3] == 4)
        {
            details.Add("WPS (221, 00:50:F2/4) : " + Wps(b[4..]));
        }
    }

    private static string Wps(ReadOnlySpan<byte> b)
    {
        var fields = new List<string>();
        var p = 0;
        while (p + 4 <= b.Length)
        {
            int type = BinaryPrimitives.ReadUInt16BigEndian(b[p..]);
            int len = BinaryPrimitives.ReadUInt16BigEndian(b[(p + 2)..]);
            if (p + 4 + len > b.Length)
            {
                fields.Add("(tronqué)");
                break;
            }

            var name = type switch { 0x1021 => "fabricant", 0x1023 => "modèle", 0x1024 => "n° modèle", 0x1011 => "appareil", _ => null };
            if (name is not null)
            {
                var text = Encoding.UTF8.GetString(b.Slice(p + 4, len));
                fields.Add($"{name}=« {new string(text.Select(c => char.IsControl(c) ? '·' : c).ToArray())} »");
            }

            p += 4 + len;
        }

        return fields.Count == 0 ? "(sans fabricant/modèle)" : string.Join(", ", fields);
    }
}

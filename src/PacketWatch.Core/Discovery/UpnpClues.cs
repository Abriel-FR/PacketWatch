using System.Net;
using System.Text;
using System.Xml;

namespace PacketWatch.Core.Discovery;

/// <summary>Question UPnP (SSDP), lecture des réponses et de la fiche de description d'un appareil.</summary>
internal static class UpnpClues
{
    /// <summary>Une seule réponse par appareil (<c>upnp:rootdevice</c>), étalée sur 2 s au plus (<c>MX</c>).</summary>
    public static byte[] SearchRequest { get; } = Encoding.ASCII.GetBytes(
        "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: upnp:rootdevice\r\n\r\n");

    /// <summary>
    /// Adresse de la fiche annoncée par une réponse ; <c>null</c> si elle ne se trouve pas sur l'appareil qui répond :
    /// PacketWatch ne suit jamais un lien vers une autre machine.
    /// </summary>
    public static Uri? DescriptionUri(ReadOnlySpan<byte> packet, IPAddress sender)
    {
        var lines = Encoding.UTF8.GetString(packet).Split('\n');
        if (!lines[0].StartsWith("HTTP/1.", StringComparison.OrdinalIgnoreCase) || !lines[0].Contains(" 200", StringComparison.Ordinal)) return null;
        foreach (var line in lines)
        {
            if (!line.StartsWith("LOCATION:", StringComparison.OrdinalIgnoreCase)) continue;
            return Uri.TryCreate(line["LOCATION:".Length..].Trim(), UriKind.Absolute, out var uri)
                   && uri.Scheme == Uri.UriSchemeHttp
                   && uri.UserInfo.Length == 0
                   && IPAddress.TryParse(uri.Host, out var host) && host.Equals(sender)
                ? uri
                : null;
        }

        return null;
    }

    /// <summary>Lit la fiche XML ; <c>null</c> si elle est illisible.</summary>
    public static DeviceClue? ReadDescription(Stream xml)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            using var reader = XmlReader.Create(xml, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            if (!ReadToDevice(reader)) return null;
            var depth = reader.Depth + 1;
            reader.Read();
            while (!reader.EOF && reader.Depth >= depth)
            {
                if (reader.NodeType != XmlNodeType.Element)
                {
                    reader.Read();
                }
                else if (reader.LocalName is "deviceType" or "friendlyName" or "manufacturer" or "modelName" or "modelNumber" or "modelDescription")
                {
                    var name = reader.LocalName;
                    values.TryAdd(name, reader.ReadElementContentAsString().Trim());
                }
                else
                {
                    reader.Skip();   // icônes, services, sous-appareils
                }
            }
        }
        catch (XmlException)
        {
            // Fiche coupée ou mal formée : ce qui a été lu suffit souvent.
        }

        if (values.Count == 0) return null;
        var (kind, trust) = Classify(values);
        return new DeviceClue(kind, trust, values.GetValueOrDefault("friendlyName"), 55, Model(values), 50);
    }

    private static bool ReadToDevice(XmlReader reader)
    {
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "device") return !reader.IsEmptyElement;
        }

        return false;
    }

    private static (DeviceKind Kind, int Trust) Classify(Dictionary<string, string> values)
    {
        var type = values.GetValueOrDefault("deviceType") ?? "";
        var maker = values.GetValueOrDefault("manufacturer") ?? "";
        var all = string.Join(' ', values.Where(v => v.Key != "deviceType").Select(v => v.Value));

        if (Has(type, "InternetGatewayDevice") || Has(type, "WLANAccessPoint")) return (DeviceKind.Router, 85);
        if (Has(type, ":Printer:")) return (DeviceKind.Printer, 85);
        if (Has(type, "ZonePlayer") || Has(maker, "Sonos")) return (DeviceKind.Speaker, 85);
        if (Has(maker, "Synology") || Has(maker, "QNAP") || Has(maker, "Asustor") || Has(all, "ReadyNAS")) return (DeviceKind.Nas, 85);
        if (Has(all, "hue bridge") || Has(maker, "Belkin")) return (DeviceKind.SmartHome, 85);
        if (Has(all, "Xbox") || Has(all, "PlayStation")) return (DeviceKind.GameConsole, 90);
        if (Has(type, "DigitalSecurityCamera") || Has(all, "Network Camera")) return (DeviceKind.Camera, 80);
        if (Has(maker, "Microsoft")) return (DeviceKind.Computer, 60);   // partage multimédia de Windows
        if (Has(type, "dial") || Has(type, "tvdevice") || Has(maker, "Roku") || HasWord(all, "TV")) return (DeviceKind.Television, 70);
        if (Has(type, "MediaRenderer") || Has(type, "MediaServer")) return (DeviceKind.MediaPlayer, 35);
        return (DeviceKind.Unknown, 0);
    }

    private static string? Model(Dictionary<string, string> values)
    {
        var maker = values.GetValueOrDefault("manufacturer");
        var model = values.GetValueOrDefault("modelName");
        if (string.IsNullOrEmpty(model)) return string.IsNullOrEmpty(maker) ? null : maker;
        return string.IsNullOrEmpty(maker) || Has(model, maker) ? model : $"{maker} {model}";
    }

    private static bool Has(string text, string part) => text.Contains(part, StringComparison.OrdinalIgnoreCase);

    /// <summary>Mot entier : « [TV] Samsung » mais pas « Activator ».</summary>
    private static bool HasWord(string text, string word)
    {
        for (var i = text.IndexOf(word, StringComparison.OrdinalIgnoreCase); i >= 0; i = text.IndexOf(word, i + 1, StringComparison.OrdinalIgnoreCase))
        {
            var end = i + word.Length;
            if ((i == 0 || !char.IsLetterOrDigit(text[i - 1])) && (end == text.Length || !char.IsLetter(text[end]))) return true;
        }

        return false;
    }
}

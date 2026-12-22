using System.Globalization;
using System.Net;

namespace PacketWatch.Core.Discovery;

/// <summary>Services demandés par mDNS et ce que chaque réponse apprend sur l'appareil.</summary>
internal static class MdnsClues
{
    /// <summary>Un paquet par groupe : certains appareils ne lisent que les premières questions d'un paquet.</summary>
    public static IReadOnlyList<IReadOnlyList<string>> QueryGroups { get; } =
    [
        ["_ipp._tcp", "_ipps._tcp", "_pdl-datastream._tcp", "_printer._tcp", "_uscan._tcp"],
        ["_googlecast._tcp", "_androidtvremote2._tcp", "_airplay._tcp", "_raop._tcp", "_sonos._tcp", "_spotify-connect._tcp"],
        ["_adisk._tcp", "_qdiscover._tcp", "_smb._tcp", "_workstation._tcp", "_companion-link._tcp", "_http._tcp"],
        ["_hap._tcp", "_hue._tcp", "_matter._tcp", "_shelly._tcp", "_esphomelib._tcp", "_axis-video._tcp"],
    ];

    /// <param name="records">Enregistrements d'une même réponse.</param>
    /// <param name="sender">Adresse de l'expéditeur.</param>
    public static IEnumerable<DeviceClue> Read(IReadOnlyList<DnsRecord> records, IPAddress sender)
    {
        var instances = records
            .Where(r => r.Type == DnsRecordType.Ptr).Select(r => r.Target!)
            .Concat(records.Where(r => r.Type is DnsRecordType.Srv or DnsRecordType.Txt).Select(r => r.Name))
            .Where(n => n.ServiceType is not null)
            .DistinctBy(n => n.Key);
        foreach (var instance in instances)
        {
            if (IsAnnouncedForAnother(records, instance, sender)) continue;
            var text = records.FirstOrDefault(r => r.Type == DnsRecordType.Txt && r.Name.Key == instance.Key) is { } txt
                ? DnsMessage.ParseText(txt.Data)
                : new Dictionary<string, string>();
            if (Describe(instance.ServiceType!, instance.Labels[0], text) is { } clue) yield return clue;
        }
    }

    /// <summary>
    /// Certains appareils répondent à la place d'un autre (Apple TV pour un Mac en veille, relais entre réseaux) :
    /// le service pointe alors vers une autre adresse que celle de l'expéditeur.
    /// </summary>
    private static bool IsAnnouncedForAnother(IReadOnlyList<DnsRecord> records, DnsName instance, IPAddress sender)
    {
        var host = records.FirstOrDefault(r => r.Type == DnsRecordType.Srv && r.Name.Key == instance.Key)?.Target;
        if (host is null) return false;
        var addresses = records.Where(r => r.Type == DnsRecordType.A && r.Name.Key == host.Key).ToArray();
        return addresses.Length > 0 && !addresses.Any(a => new IPAddress(a.Data).Equals(sender));
    }

    private static DeviceClue? Describe(string service, string instance, IReadOnlyDictionary<string, string> text)
    {
        switch (service)
        {
            case "_ipp._tcp" or "_ipps._tcp" or "_pdl-datastream._tcp" or "_printer._tcp" or "_uscan._tcp":
                // « HP @ serveur » : imprimante partagée par un ordinateur, qui n'est pas lui-même une imprimante.
                if (instance.Contains(" @ ", StringComparison.Ordinal)) return null;
                return new DeviceClue(DeviceKind.Printer, 90, instance, 60, text.GetValueOrDefault("ty"), 80);

            case "_googlecast._tcp":
                return Cast(text);

            case "_androidtvremote2._tcp":
                return new DeviceClue(DeviceKind.Television, 70, instance, 70);

            case "_airplay._tcp":
                return Apple(text.GetValueOrDefault("model"), instance, DeviceKind.Television, 60);

            case "_raop._tcp":
                // « 0011AABBCCDD@Salon »
                return Apple(text.GetValueOrDefault("am"), instance[(instance.IndexOf('@') + 1)..], DeviceKind.Speaker, 40);

            case "_companion-link._tcp":
                return Apple(text.GetValueOrDefault("rpMd"), instance, DeviceKind.Unknown, 0);

            case "_sonos._tcp":
                return new DeviceClue(DeviceKind.Speaker, 80);

            case "_spotify-connect._tcp":
                return new DeviceClue(DeviceKind.Speaker, 20);

            case "_adisk._tcp" or "_qdiscover._tcp":
                return new DeviceClue(DeviceKind.Nas, 75, instance, 50);

            case "_smb._tcp":
                return new DeviceClue(DeviceKind.Computer, 20, instance, 50);

            case "_workstation._tcp":
                // « serveur [00:11:22:33:44:55] »
                var bracket = instance.IndexOf(" [", StringComparison.Ordinal);
                return new DeviceClue(DeviceKind.Computer, 30, bracket > 0 ? instance[..bracket] : instance, 50);

            case "_http._tcp":
                return text.GetValueOrDefault("vendor") is { } vendor && vendor.StartsWith("Synology", StringComparison.OrdinalIgnoreCase)
                    ? new DeviceClue(DeviceKind.Nas, 85, instance, 50, Join(vendor, text.GetValueOrDefault("model")), 70)
                    : new DeviceClue(DeviceKind.Unknown, 0, instance, 10);

            case "_hap._tcp":
                return new DeviceClue(HomeKitKind(text.GetValueOrDefault("ci")), 65, instance, 40, text.GetValueOrDefault("md"), 40);

            case "_hue._tcp" or "_shelly._tcp" or "_esphomelib._tcp":
                return new DeviceClue(DeviceKind.SmartHome, 80, instance, 40);

            case "_matter._tcp":
                return new DeviceClue(DeviceKind.SmartHome, 30);   // le nom d'instance est un identifiant illisible

            case "_axis-video._tcp":
                return new DeviceClue(DeviceKind.Camera, 90, instance, 50);

            default:
                return null;
        }
    }

    /// <summary>Google Cast : <c>fn</c> = nom choisi, <c>md</c> = modèle, <c>ca</c> = capacités (bit 0 : image, bit 2 : son).</summary>
    private static DeviceClue? Cast(IReadOnlyDictionary<string, string> text)
    {
        var model = text.GetValueOrDefault("md") ?? "";
        if (model.Contains("Cast Group", StringComparison.OrdinalIgnoreCase)) return null;   // groupe d'enceintes, pas un appareil
        var hasScreen = !int.TryParse(text.GetValueOrDefault("ca"), NumberStyles.None, CultureInfo.InvariantCulture, out var capabilities)
                        || (capabilities & 1) != 0;
        var kind = model.Contains("Hub", StringComparison.OrdinalIgnoreCase) ? DeviceKind.SmartHome
            : hasScreen ? DeviceKind.Television
            : DeviceKind.Speaker;
        return new DeviceClue(kind, 75, text.GetValueOrDefault("fn"), 90, model, 60);
    }

    /// <summary>Appareils Apple et compatibles AirPlay, reconnus à leur identifiant de modèle (« AppleTV11,1 »).</summary>
    private static DeviceClue Apple(string? model, string name, DeviceKind otherKind, int otherTrust)
    {
        DeviceKind? known = model switch
        {
            null => null,
            _ when model.StartsWith("AppleTV", StringComparison.OrdinalIgnoreCase) => DeviceKind.Television,
            _ when model.StartsWith("AudioAccessory", StringComparison.OrdinalIgnoreCase) => DeviceKind.Speaker,
            _ when model.StartsWith("AirPort", StringComparison.OrdinalIgnoreCase) => DeviceKind.Router,
            _ when model.StartsWith("iPhone", StringComparison.OrdinalIgnoreCase)
                   || model.StartsWith("iPad", StringComparison.OrdinalIgnoreCase) => DeviceKind.Phone,
            _ when model.Contains("Mac", StringComparison.Ordinal) => DeviceKind.Computer,
            _ => null,
        };
        return known is { } kind
            ? new DeviceClue(kind, 85, name, 80, model, 30)
            : new DeviceClue(otherKind, otherTrust, name, 45, model, 30);
    }

    /// <summary>Catégorie d'accessoire HomeKit (<c>ci</c>).</summary>
    private static DeviceKind HomeKitKind(string? category) => category switch
    {
        "17" or "18" => DeviceKind.Camera,
        "26" => DeviceKind.Speaker,
        "31" or "35" or "36" => DeviceKind.Television,
        "33" => DeviceKind.Router,
        _ => DeviceKind.SmartHome,
    };

    private static string Join(string vendor, string? model) =>
        string.IsNullOrWhiteSpace(model) ? vendor : $"{vendor} {model}";
}

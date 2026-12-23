using System.Globalization;

namespace PacketWatch.Core.Discovery;

/// <summary>
/// Type et modèle déduits d'un nom d'hôte (« redmi-note-11-pro.home » : un téléphone), ou du nom ou modèle annoncé par un
/// appareil qui ne dit pas son type.
/// Les marques et modèles connus passent d'abord, puis les mots courants (« salon-tv », « pc-bureau », « nas2 »).
/// </summary>
public static class DeviceNameClues
{
    /// <summary>Mots après lesquels vient le prénom du propriétaire (« iPhone-de-… »).</summary>
    private static readonly string[] OwnerWords = ["de", "du", "d", "of", "von"];

    private static readonly string[] FreeboxPlayers = ["pop", "mini", "delta", "devialet", "revolution", "one"];

    /// <summary>Mots courants, sans leur numéro final. L'ordre compte : « android-tv » est une télé, « tv-server » aussi.</summary>
    private static readonly (DeviceKind Kind, string[] Words)[] CommonWords =
    [
        (DeviceKind.Television, ["tv", "tele", "television", "decodeur", "decodeurtv", "stb", "firetv", "androidtv", "googletv", "shield"]),
        (DeviceKind.Printer, ["printer", "imprimante", "print", "copieur", "epson", "brother"]),
        (DeviceKind.Camera, ["camera", "cam", "webcam", "ipcam", "doorbell", "sonnette", "nvr", "dvr"]),
        (DeviceKind.Speaker, ["speaker", "enceinte", "soundbar", "sonos", "echo"]),
        (DeviceKind.SmartHome, ["thermostat", "ampoule", "bulb", "lamp", "plug", "prise", "esp", "esp32", "esp8266", "zigbee", "homeassistant", "aspirateur", "vacuum", "roborock"]),
        (DeviceKind.GameConsole, ["nintendo", "steamdeck", "console"]),
        (DeviceKind.Router, ["router", "routeur", "repeater", "repeteur", "extender", "freebox", "livebox", "bbox", "fritz", "unifi", "ap"]),
        (DeviceKind.Nas, ["nas", "synology", "qnap"]),
        (DeviceKind.Computer, ["pc", "laptop", "notebook", "desktop", "ordinateur", "ordi", "workstation", "server", "serveur", "srv", "mac", "macmini", "thinkpad", "ubuntu", "debian", "windows"]),
        (DeviceKind.Phone, ["android", "phone", "telephone", "smartphone", "tablet", "tablette", "samsung", "xiaomi", "huawei", "honor", "oppo", "vivo"]),
    ];

    private const int MaxModelWords = 5;

    /// <summary>Fiche déduite du nom ; <c>null</c> si le nom ne dit rien de sûr.</summary>
    /// <param name="name">Nom complet ou court ; <c>null</c> accepté.</param>
    public static DeviceIdentity? Identify(string? name)
    {
        var label = name?.Trim().Split('.')[0].ToLowerInvariant() ?? "";
        var words = label.Split(['-', '_', ' '], StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return null;

        // Le nom du propriétaire peut précéder celui de l'appareil : « marie-iphone ».
        if (words.Contains("iphone")) return new(DeviceKind.Phone, null, "iPhone");
        if (words.Contains("ipad")) return new(DeviceKind.Phone, null, "iPad");
        if (words.Contains("macbook")) return new(DeviceKind.Computer, null, "MacBook");

        if (words.Any(w => w is "laserjet" or "officejet" or "deskjet" or "pixma" or "ecotank")) return new(DeviceKind.Printer, null, Model(words));

        string first = words[0], second = words.Length > 1 ? words[1] : "";
        switch (first)
        {
            case "freebox" when second == "player":
                return new(DeviceKind.Television, null, words.Length > 2 && FreeboxPlayers.Contains(words[2]) ? "Freebox Player " + Word(words[2]) : "Freebox Player");
            case "galaxy" when second is "watch" or "buds":
                return null;
            case "galaxy" when second == "book":
                return new(DeviceKind.Computer, null, Model(words));
            case "redmi" or "poco" or "pixel" or "galaxy" or "oneplus" or "realme" when second.Length > 0:
                return new(DeviceKind.Phone, null, Model(words));
            case "appletv":
            case "apple" when second == "tv":
                return new(DeviceKind.Television, null, "Apple TV");
            case "chromecast" or "bravia":
                return new(DeviceKind.Television, null, Word(first));
            case "homepod":
                return new(DeviceKind.Speaker, null, "HomePod");
            case "ps4" or "ps5":
                return new(DeviceKind.GameConsole, null, "PlayStation " + first[2]);
            case "playstation":
                return new(DeviceKind.GameConsole, null, "PlayStation");
            case "xbox" or "xboxone":
                return new(DeviceKind.GameConsole, null, "Xbox");
            case "imac":
                return new(DeviceKind.Computer, null, "iMac");
            case "raspberrypi":
                return new(DeviceKind.Computer, null, "Raspberry Pi");
            // Noms donnés par Windows à l'installation : DESKTOP-4F7K2QA.
            case "desktop" or "laptop" when words.Length == 2 && second.Length == 7 && second.All(char.IsAsciiLetterOrDigit) && second.Any(char.IsAsciiDigit):
                return new(DeviceKind.Computer, null, null);
            case "diskstation":
                return new(DeviceKind.Nas, null, "Synology DiskStation");
            case "truenas" or "freenas":
                return new(DeviceKind.Nas, null, null);
        }

        // Nom d'usine des imprimantes Brother : BRN (câble) ou BRW (Wi-Fi), puis l'adresse MAC.
        if (first.Length == 15 && (first.StartsWith("brn", StringComparison.Ordinal) || first.StartsWith("brw", StringComparison.Ordinal))
            && first.AsSpan(3).IndexOfAnyExcept("0123456789abcdef") < 0)
            return new(DeviceKind.Printer, null, "Brother");
        if (first.StartsWith("shelly", StringComparison.Ordinal)) return new(DeviceKind.SmartHome, null, "Shelly");
        if (first is "tasmota") return new(DeviceKind.SmartHome, null, "Tasmota");

        foreach (var (kind, common) in CommonWords)
        {
            if (words.Any(w => common.Contains(w) || common.Contains(w.TrimEnd("0123456789".ToCharArray())))) return new(kind, null, null);
        }

        return null;
    }

    /// <summary>« redmi-note-11-pro-5g » : « Redmi Note 11 Pro 5G », sans le nom du propriétaire.</summary>
    private static string? Model(string[] words) =>
        DeviceCollector.Clean(string.Join(' ', words.TakeWhile(w => !OwnerWords.Contains(w)).Take(MaxModelWords).Select(Word)));

    private static string Word(string word) => word switch
    {
        "5g" or "4g" or "fe" or "se" or "xl" => word.ToUpperInvariant(),
        "oneplus" => "OnePlus",
        "poco" or "hp" or "pixma" => word.ToUpperInvariant(),
        "laserjet" => "LaserJet",
        "officejet" => "OfficeJet",
        "deskjet" => "DeskJet",
        "ecotank" => "EcoTank",
        _ => string.Concat(word[..1].ToUpper(CultureInfo.InvariantCulture), word.AsSpan(1)),
    };
}

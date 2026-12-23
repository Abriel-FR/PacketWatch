namespace PacketWatch.Core.Discovery;

/// <summary>
/// Type déduit du fabricant de la carte réseau, dernier recours pour un appareil dont le nom ne dit rien. Seuls figurent
/// les fabricants qui ne font, à la maison ou au bureau, qu'un type d'appareil connecté : ni Samsung, ni Apple, ni Xiaomi.
/// </summary>
public static class MacVendorClues
{
    /// <summary>Débuts de noms, tels que la base embarquée les écrit (majuscules indifférentes).</summary>
    private static readonly (DeviceKind Kind, string[] Vendors)[] Makers =
    [
        (DeviceKind.GameConsole, ["Nintendo", "Sony Interactive Entertainment", "Sony Computer Entertainment", "Valve Corporation"]),
        (DeviceKind.Printer, ["Brother Industries", "Canon Inc.", "Seiko Epson", "Lexmark", "Kyocera Document", "Konica Minolta", "Ricoh Company", "Xerox Corporation", "Zhuhai Pantum"]),
        (DeviceKind.Television, ["Roku", "Vizio", "Hisense Visual", "Hisense Electric", "TCL King", "TCL Moka", "Loewe Opta", "Sony Visual Products"]),
        (DeviceKind.Speaker, ["Sonos, Inc", "Sonos Inc", "Sonos Co.", "Bose Corporation", "Devialet", "Bang & Olufsen"]),
        (DeviceKind.Nas, ["Synology", "QNAP"]),
        (DeviceKind.Camera, ["Hangzhou Hikvision", "Prama Hikvision", "Zhejiang Dahua", "Zhejiang Uniview", "Axis Communications", "Reolink", "Arlo Technology", "Ring LLC", "Blink by Amazon", "Hangzhou Ezviz", "Amcrest", "Vivotek", "Mobotix", "Hanwha Vision"]),
        (DeviceKind.SmartHome, ["Espressif", "Tuya", "Shelly", "Signify", "Philips Lighting", "IKEA of Sweden", "Netatmo", "Somfy", "Delta Dore", "tado", "Nuki", "ecobee", "Nest Labs", "Chengdu Meross", "Lumi United", "iRobot", "Beijing Roborock", "Dreame Technology", "Dyson"]),
        (DeviceKind.Phone, ["OnePlus", "Guangdong Oppo Mobile", "vivo Mobile", "Realme Chongqing", "Motorola Mobility", "Motorola (Wuhan) Mobility", "HMD Global", "Fairphone"]),
        (DeviceKind.Computer, ["Raspberry Pi"]),
    ];

    /// <summary>Fiche réduite au type ; <c>null</c> si le fabricant est inconnu ou fait plusieurs types d'appareils.</summary>
    public static DeviceIdentity? Identify(string? vendor)
    {
        if (string.IsNullOrWhiteSpace(vendor)) return null;
        foreach (var (kind, vendors) in Makers)
        {
            if (vendors.Any(v => vendor.StartsWith(v, StringComparison.OrdinalIgnoreCase))) return new(kind, null, null);
        }

        return null;
    }
}

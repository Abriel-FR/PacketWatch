using PacketWatch.Core.Nearby;

namespace PacketWatch.Core.Discovery;

/// <summary>
/// Type déduit du fabricant de la carte réseau, dernier recours pour un appareil dont le nom ne dit rien. Un fabricant
/// qui fait plusieurs types d'appareils donne le plus probable parmi ceux qui ne s'annoncent pas : une télé Samsung ou une
/// imprimante HP se présente d'elle-même, un téléphone Samsung ou un PC HP non. Aucun type probable (Amazon, Google) : rien.
/// </summary>
public static class MacVendorClues
{
    /// <summary>Débuts de noms, tels que la base embarquée les écrit (majuscules indifférentes).</summary>
    private static readonly (DeviceKind Kind, string[] Vendors)[] Makers =
    [
        (DeviceKind.Phone, ["LG Electronics (Mobile", "Samsung Electronics", "Apple", "Xiaomi Communications", "Beijing Xiaomi Mobile", "Huawei Device", "Honor Device", "OnePlus", "Guangdong Oppo Mobile", "vivo Mobile", "Realme Chongqing", "Motorola Mobility", "Motorola (Wuhan) Mobility", "HMD Global", "Fairphone"]),
        (DeviceKind.GameConsole, ["Nintendo", "Sony Interactive Entertainment", "Sony Computer Entertainment", "Valve Corporation"]),
        (DeviceKind.Printer, ["Brother Industries", "Canon Inc.", "Seiko Epson", "Lexmark", "Kyocera Document", "Konica Minolta", "Ricoh Company", "Xerox Corporation", "Zhuhai Pantum"]),
        (DeviceKind.Television, ["Roku", "Vizio", "Hisense Visual", "Hisense Electric", "TCL King", "TCL Moka", "Loewe Opta", "Sony Visual Products", "LG Electronics"]),
        (DeviceKind.Speaker, ["Sonos, Inc", "Sonos Inc", "Sonos Co.", "Bose Corporation", "Devialet", "Bang & Olufsen"]),
        (DeviceKind.Nas, ["Synology", "QNAP"]),
        (DeviceKind.Camera, ["Hangzhou Hikvision", "Prama Hikvision", "Zhejiang Dahua", "Zhejiang Uniview", "Axis Communications", "Reolink", "Arlo Technology", "Ring LLC", "Blink by Amazon", "Hangzhou Ezviz", "Amcrest", "Vivotek", "Mobotix", "Hanwha Vision"]),
        (DeviceKind.SmartHome, ["Espressif", "Tuya", "Shelly", "Signify", "Philips Lighting", "IKEA of Sweden", "Netatmo", "Somfy", "Delta Dore", "tado", "Nuki", "ecobee", "Nest Labs", "Chengdu Meross", "Lumi United", "iRobot", "Beijing Roborock", "Dreame Technology", "Dyson"]),
        (DeviceKind.Computer, ["Raspberry Pi", "Intel Corp", "Dell", "HP Inc.", "Hewlett Packard", "ASUSTek", "Micro-Star", "Giga-Byte Tech", "ASRock", "Elitegroup", "Clevo", "Framework Computer", "Acer Inc", "Compal Information", "LCFC", "Wistron", "Lenovo", "VMware", "PCS Systemtechnik", "Proxmox"]),
        (DeviceKind.Router, ["Freebox", "Sagemcom", "Arcadyan", "AVM", "Netgear", "Ubiquiti", "Zyxel", "D-Link", "Linksys", "devolo", "Routerboard"]),
    ];

    /// <summary>Fiche réduite au type ; <c>null</c> si le fabricant est inconnu ou ne permet pas de trancher.</summary>
    public static DeviceIdentity? Identify(MacVendor mac)
    {
        // Adresse tirée au hasard : réglage d'origine des téléphones et tablettes récents, pas des PC sous Windows.
        if (mac.IsLocallyAdministered) return new(DeviceKind.Phone, null, null);
        if (mac.Vendor?.Trim() is not { Length: > 0 } vendor) return null;
        foreach (var (kind, vendors) in Makers)
        {
            if (vendors.Any(v => vendor.StartsWith(v, StringComparison.OrdinalIgnoreCase))) return new(kind, null, null);
        }

        return null;
    }
}

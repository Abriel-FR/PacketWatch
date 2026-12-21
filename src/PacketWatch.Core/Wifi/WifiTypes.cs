using System.Net;
using System.Net.NetworkInformation;
using PacketWatch.Core.Nearby;

namespace PacketWatch.Core.Wifi;

public enum WifiBand
{
    Unknown,
    Band2_4GHz,
    Band5GHz,
    Band6GHz,
}

/// <summary>Sécurité déduite des éléments RSN (48) et WPA (221, 00:50:F2 type 1).</summary>
public enum WifiSecurity
{
    Unknown,
    Open,
    /// <summary>Réseau ouvert chiffré (Enhanced Open, AKM 18).</summary>
    Owe,
    Wep,
    Wpa,
    Wpa2,
    Wpa3,
    /// <summary>Mixte WPA2/WPA3 (PSK + SAE).</summary>
    Wpa2Wpa3,
    /// <summary>802.1X (AKM 1, 5, 12…).</summary>
    Enterprise,
}

/// <summary>Norme déduite des éléments HT / VHT / HE (6E selon la bande).</summary>
public enum WifiStandard
{
    Unknown,
    /// <summary>802.11a/b/g.</summary>
    Legacy,
    WiFi4,
    WiFi5,
    WiFi6,
    WiFi6E,
}

/// <summary>Qualité du signal (couleurs de la légende, §V2.4.2).</summary>
public enum WifiSignalQuality
{
    /// <summary>≥ −60 dBm.</summary>
    Good,
    /// <summary>−60 à −70 dBm.</summary>
    Medium,
    /// <summary>−70 à −80 dBm.</summary>
    Bad,
    /// <summary>&lt; −80 dBm.</summary>
    VeryWeak,
}

public static class WifiSignal
{
    public static WifiSignalQuality FromRssi(int rssiDbm) => rssiDbm switch
    {
        >= -60 => WifiSignalQuality.Good,
        >= -70 => WifiSignalQuality.Medium,
        >= -80 => WifiSignalQuality.Bad,
        _ => WifiSignalQuality.VeryWeak,
    };
}

/// <summary>Élément WPS (221, 00:50:F2 type 4).</summary>
public sealed record WpsDeviceInfo(string? Manufacturer, string? ModelName, string? ModelNumber, string? DeviceName);

/// <summary>Ce que les éléments d'information d'un BSS permettent de déduire (testable sur fixtures).</summary>
/// <param name="Security">Sécurité.</param>
/// <param name="ChannelWidthMhz">20 / 40 / 80 / 160.</param>
/// <param name="Standard">Norme.</param>
/// <param name="SpatialStreams">Flux spatiaux (jeux MCS HT/VHT/HE) ; 0 si inconnu.</param>
/// <param name="MaxRateMbps">Débit théorique maximal ; <c>null</c> si non calculable.</param>
/// <param name="Wps">Informations WPS ; <c>null</c> si absentes.</param>
public sealed record WifiElementInfo(
    WifiSecurity Security,
    int ChannelWidthMhz,
    WifiStandard Standard,
    int SpatialStreams,
    double? MaxRateMbps,
    WpsDeviceInfo? Wps)
{
    /// <summary>
    /// Lot 16b : position du canal secondaire d'un canal de 40 MHz (élément HT Operation) : +1 au-dessus, −1 au-dessous,
    /// 0 sans canal secondaire ou inconnu. Sert au chevauchement en 2,4 GHz (en 5 / 6 GHz, les regroupements sont fixes).
    /// </summary>
    public int SecondaryChannelOffset { get; init; }
}

/// <summary>Un point d'accès vu (une entrée BSS). Immuable.</summary>
/// <param name="Ssid">SSID ; <c>null</c> ou vide si masqué (« (réseau masqué) »).</param>
/// <param name="Bssid">Adresse MAC du point d'accès.</param>
/// <param name="RssiDbm">Signal (<c>lRssi</c>).</param>
/// <param name="Band">Bande.</param>
/// <param name="CenterFrequencyMhz">Fréquence centrale.</param>
/// <param name="Channel">Canal primaire.</param>
/// <param name="Elements">Déductions des éléments d'information.</param>
/// <param name="Vendor">Fabricant (préfixe du BSSID).</param>
/// <param name="IsConnected">Réseau connecté (surligné, « Tester la passerelle »).</param>
/// <param name="InterfaceName">Carte Wi-Fi qui l'a vu.</param>
public sealed record WifiNetwork(
    string? Ssid,
    PhysicalAddress Bssid,
    int RssiDbm,
    WifiBand Band,
    int CenterFrequencyMhz,
    int Channel,
    WifiElementInfo Elements,
    MacVendor Vendor,
    bool IsConnected,
    string? InterfaceName)
{
    public bool IsHidden => string.IsNullOrEmpty(Ssid);

    public bool IsOpen => Elements.Security == WifiSecurity.Open;

    public WifiSignalQuality Quality => WifiSignal.FromRssi(RssiDbm);
}

/// <summary>Occupation d'un canal : points d'accès qui le chevauchent (largeur prise en compte).</summary>
public sealed record ChannelOccupancy(WifiBand Band, int Channel, int OverlappingCount, bool IsConnectedChannel);

/// <summary>Réseau Wi-Fi connecté (<c>WlanQueryInterface</c>, <c>current_connection</c>).</summary>
/// <param name="Ssid">SSID connecté.</param>
/// <param name="Bssid">Point d'accès associé.</param>
/// <param name="InterfaceName">Carte Wi-Fi.</param>
/// <param name="Gateway">Passerelle de l'interface, pour « Tester la passerelle » ; <c>null</c> si inconnue.</param>
public sealed record WifiConnection(string? Ssid, PhysicalAddress? Bssid, string InterfaceName, IPAddress? Gateway);

/// <summary>Disponibilité de l'analyse Wi-Fi : message dans la section, jamais d'erreur (§V2.4.2, lot 11).</summary>
public enum WifiAvailability
{
    Available,
    /// <summary>Aucune interface <c>Wireless80211</c>.</summary>
    NoAdapter,
    /// <summary>WlanSvc arrêté (<c>WlanOpenHandle</c> = 1062) alors qu'une carte existe.</summary>
    ServiceStopped,
    /// <summary><c>wlanapi.dll</c> absente (Windows Server par défaut).</summary>
    ServiceMissing,
    /// <summary>Accès refusé (5) ou liste vide alors que connecté : lien <c>ms-settings:privacy-location</c>.</summary>
    LocationDenied,
    /// <summary>Linux et autres plateformes.</summary>
    UnsupportedPlatform,
    /// <summary>Autre échec (détail au journal).</summary>
    Failed,
}

/// <summary>Résultat d'une analyse Wi-Fi. Immuable.</summary>
public sealed record WifiScanResult(
    WifiAvailability Availability,
    DateTimeOffset CapturedAt,
    IReadOnlyList<WifiNetwork> Networks,
    IReadOnlyList<ChannelOccupancy> Channels,
    WifiConnection? Connection)
{
    public static WifiScanResult Unavailable(WifiAvailability availability, DateTimeOffset at) =>
        new(availability, at, [], [], null);
}

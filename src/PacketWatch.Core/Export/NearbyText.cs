using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.Wifi;

namespace PacketWatch.Core.Export;

/// <summary>Message d'indisponibilité (titre en gras, détail) de la section Wi-Fi.</summary>
public sealed record NearbyMessage(string Title, string Detail);

/// <summary>
/// Libellés de l'onglet « Réseaux à proximité » partagés avec le rapport Excel (fr-FR).
/// Déplacés de <c>NearbyFormat</c> (App) au lot 21 ; l'App y délègue.
/// </summary>
public static class NearbyText
{
    public static string Role(TargetRoles roles, IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        var parts = new List<string>(4);
        if (roles.HasFlag(TargetRoles.Gateway))
        {
            parts.Add(address.AddressFamily == AddressFamily.InterNetworkV6 && !address.IsIPv4MappedToIPv6 ? "Passerelle IPv6" : "Passerelle");
        }
        if (roles.HasFlag(TargetRoles.Dns)) parts.Add("DNS");
        if (roles.HasFlag(TargetRoles.Dhcp)) parts.Add("DHCP");
        if (roles.HasFlag(TargetRoles.Neighbor)) parts.Add(parts.Count == 0 ? "Équipement voisin" : "voisin");
        if (roles.HasFlag(TargetRoles.InternetLandmark)) parts.Add(parts.Count == 0 ? "Repère Internet" : "repère");
        return parts.Count == 0 ? "Cible" : string.Join(" · ", parts);
    }

    /// <summary>« 8 s », « 3 min », « 2 h », « 4 j ».</summary>
    public static string Ago(TimeSpan ago)
    {
        if (ago < TimeSpan.Zero) ago = TimeSpan.Zero;
        if (ago.TotalSeconds < 60) return $"{(int)ago.TotalSeconds} s";
        if (ago.TotalMinutes < 60) return $"{(int)ago.TotalMinutes} min";
        if (ago.TotalHours < 24) return $"{(int)ago.TotalHours} h";
        return $"{(int)ago.TotalDays} j";
    }

    /// <summary>« 00:11:32:AA:BB:CC ».</summary>
    public static string Mac(PhysicalAddress mac)
    {
        ArgumentNullException.ThrowIfNull(mac);
        return string.Join(":", mac.GetAddressBytes().Select(b => b.ToString("X2", ReportFormat.Fr)));
    }

    /// <summary>Fabricant, « adresse aléatoire possible », ou <c>null</c> si inconnu.</summary>
    public static string? Vendor(MacVendor v) =>
        !string.IsNullOrWhiteSpace(v.Vendor) ? v.Vendor
        : v.IsLocallyAdministered ? "adresse aléatoire possible"
        : null;

    public static string Security(WifiSecurity s) => s switch
    {
        WifiSecurity.Open => "Ouvert",
        WifiSecurity.Owe => "OWE (ouvert chiffré)",
        WifiSecurity.Wep => "WEP",
        WifiSecurity.Wpa => "WPA",
        WifiSecurity.Wpa2 => "WPA2",
        WifiSecurity.Wpa3 => "WPA3",
        WifiSecurity.Wpa2Wpa3 => "WPA3 / WPA2",
        WifiSecurity.Enterprise => "Entreprise (802.1X)",
        _ => "Inconnue",
    };

    public static string Standard(WifiStandard s, WifiBand band) => s switch
    {
        WifiStandard.WiFi6E => "Wi-Fi 6E (ax)",
        WifiStandard.WiFi6 => "Wi-Fi 6 (ax)",
        WifiStandard.WiFi5 => "Wi-Fi 5 (ac)",
        WifiStandard.WiFi4 => "Wi-Fi 4 (n)",
        WifiStandard.Legacy => band == WifiBand.Band5GHz ? "802.11a" : band == WifiBand.Band2_4GHz ? "802.11b/g" : "802.11a/b/g",
        _ => ReportFormat.None,
    };

    /// <summary>« 1201 Mbit/s », « 433,3 Mbit/s ».</summary>
    public static string Rate(double? mbps) =>
        mbps is { } v && v > 0 ? v.ToString("0.#", ReportFormat.Fr) + " Mbit/s" : ReportFormat.None;

    /// <summary>Modèle WPS : nom et numéro (« Archer C6 », « OfficeJet Pro 9010 ») ; <c>null</c> si absent.</summary>
    public static string? Model(WpsDeviceInfo? wps)
    {
        if (wps is null) return null;
        var name = wps.ModelName?.Trim();
        var number = wps.ModelNumber?.Trim();
        if (string.IsNullOrEmpty(name)) return string.IsNullOrEmpty(number) ? null : number;
        if (string.IsNullOrEmpty(number) || name.Contains(number, StringComparison.OrdinalIgnoreCase)) return name;
        return $"{name} {number}";
    }

    /// <summary>« Connecté à « Box-Salon » (Wi-Fi) · passerelle 192.168.1.1 ».</summary>
    public static string Connection(WifiConnection c)
    {
        ArgumentNullException.ThrowIfNull(c);
        var ssid = string.IsNullOrEmpty(c.Ssid) ? "(réseau masqué)" : $"« {c.Ssid} »";
        var gw = c.Gateway is null ? "" : $" · passerelle {c.Gateway}";
        return $"Connecté à {ssid} ({c.InterfaceName}){gw}";
    }

    /// <summary>Message de la section Wi-Fi pour chaque indisponibilité ; <c>null</c> si disponible.</summary>
    public static NearbyMessage? Availability(WifiAvailability a) => a switch
    {
        WifiAvailability.Available => null,
        WifiAvailability.NoAdapter => new("Aucune carte Wi-Fi sur cette machine.",
            "La liste des réseaux Wi-Fi demande une carte Wi-Fi. Les cibles à tester restent disponibles ci-dessus."),
        WifiAvailability.ServiceStopped => new("Service Wi-Fi arrêté.",
            "Le service « Configuration automatique WLAN » (WlanSvc) ne fonctionne pas : la carte Wi-Fi est peut-être désactivée. Activez le Wi-Fi dans Windows puis cliquez sur « Actualiser »."),
        WifiAvailability.ServiceMissing => new("Service Wi-Fi absent.",
            "Le service de réseau local sans fil n'est pas installé sur ce système (cas habituel sous Windows Server)."),
        WifiAvailability.LocationDenied => new("Windows masque la liste des réseaux Wi-Fi : l'autorisation de localisation est refusée.",
            "Autorisez l'accès à la localisation (et aux applications de bureau) dans les paramètres de confidentialité de Windows, puis cliquez sur « Actualiser »."),
        WifiAvailability.UnsupportedPlatform => OperatingSystem.IsLinux()
            ? new("Wi-Fi non disponible sous Linux.", "L'analyse des réseaux Wi-Fi n'existe que sous Windows. Les cibles à tester restent disponibles ci-dessus.")
            : new("Wi-Fi non disponible sur ce système.", "L'analyse des réseaux Wi-Fi n'existe que sous Windows. Les cibles à tester restent disponibles ci-dessus."),
        _ => new("Analyse Wi-Fi impossible pour le moment.",
            "Réessayez avec « Actualiser ». Le détail technique est écrit dans le journal."),
    };
}

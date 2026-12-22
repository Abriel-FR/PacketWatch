using PacketWatch.Core.Discovery;
using PacketWatch.Core.Localization;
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
            parts.Add(address.AddressFamily == AddressFamily.InterNetworkV6 && !address.IsIPv4MappedToIPv6 ? Lang.T("Passerelle IPv6", "IPv6 gateway") : Lang.T("Passerelle", "Gateway"));
        }
        if (roles.HasFlag(TargetRoles.Dns)) parts.Add("DNS");
        if (roles.HasFlag(TargetRoles.Dhcp)) parts.Add("DHCP");
        if (roles.HasFlag(TargetRoles.Neighbor)) parts.Add(parts.Count == 0 ? Lang.T("Équipement voisin", "Neighboring device") : Lang.T("voisin", "neighbor"));
        if (roles.HasFlag(TargetRoles.InternetLandmark)) parts.Add(parts.Count == 0 ? Lang.T("Repère Internet", "Internet landmark") : Lang.T("repère", "landmark"));
        return parts.Count == 0 ? Lang.T("Cible", "Target") : string.Join(" · ", parts);
    }

    /// <summary>Type d'appareil ; <c>null</c> s'il n'a pas été précisé.</summary>
    public static string? Kind(DeviceKind kind) => kind switch
    {
        DeviceKind.Printer => Lang.T("Imprimante", "Printer"),
        DeviceKind.Television => Lang.T("Télé ou box TV", "TV or TV box"),
        DeviceKind.Speaker => Lang.T("Enceinte", "Speaker"),
        DeviceKind.MediaPlayer => Lang.T("Lecteur multimédia", "Media player"),
        DeviceKind.Nas => Lang.T("Stockage réseau (NAS)", "Network storage (NAS)"),
        DeviceKind.Router => Lang.T("Box, routeur ou borne", "Router or access point"),
        DeviceKind.Camera => Lang.T("Caméra", "Camera"),
        DeviceKind.SmartHome => Lang.T("Objet connecté", "Smart home device"),
        DeviceKind.GameConsole => Lang.T("Console de jeux", "Game console"),
        DeviceKind.Phone => Lang.T("Téléphone ou tablette", "Phone or tablet"),
        DeviceKind.Computer => Lang.T("Ordinateur ou serveur", "Computer or server"),
        _ => null,
    };

    /// <summary>« Imprimante · HP OfficeJet Pro 9010 » ; <c>null</c> si l'appareil ne s'est pas présenté.</summary>
    public static string? Device(DeviceIdentity? device)
    {
        if (device is null) return null;
        var parts = new[] { Kind(device.Kind), device.Model }.Where(p => p is not null).ToArray();
        return parts.Length == 0 ? null : string.Join(" · ", parts);
    }

    /// <summary>
    /// Nom affiché d'une cible. Pour un voisin, le nom que l'appareil se donne (« TV du salon ») passe avant le nom DNS
    /// (« android-3f2a.lan ») ; pour la box ou un serveur DNS, c'est l'inverse.
    /// </summary>
    public static string? Name(NearbyTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var host = string.IsNullOrWhiteSpace(target.HostName) ? null : target.HostName.Trim();
        return target.Roles == TargetRoles.Neighbor ? target.Device?.Name ?? host : host ?? target.Device?.Name;
    }

    /// <summary>« 8 s », « 3 min », « 2 h », « 4 j ».</summary>
    public static string Ago(TimeSpan ago)
    {
        if (ago < TimeSpan.Zero) ago = TimeSpan.Zero;
        if (ago.TotalSeconds < 60) return $"{(int)ago.TotalSeconds} s";
        if (ago.TotalMinutes < 60) return $"{(int)ago.TotalMinutes} min";
        if (ago.TotalHours < 24) return $"{(int)ago.TotalHours} h";
        return $"{(int)ago.TotalDays} {Lang.T("j", "d")}";
    }

    /// <summary>« 00:11:32:AA:BB:CC ».</summary>
    public static string Mac(PhysicalAddress mac)
    {
        ArgumentNullException.ThrowIfNull(mac);
        return string.Join(":", mac.GetAddressBytes().Select(b => b.ToString("X2", ReportFormat.Culture)));
    }

    /// <summary>Fabricant, « adresse aléatoire possible », ou <c>null</c> si inconnu.</summary>
    public static string? Vendor(MacVendor v) =>
        !string.IsNullOrWhiteSpace(v.Vendor) ? v.Vendor
        : v.IsLocallyAdministered ? Lang.T("adresse aléatoire possible", "possibly a random address")
        : null;

    public static string Security(WifiSecurity s) => s switch
    {
        WifiSecurity.Open => Lang.T("Ouvert", "Open"),
        WifiSecurity.Owe => Lang.T("OWE (ouvert chiffré)", "OWE (encrypted open)"),
        WifiSecurity.Wep => "WEP",
        WifiSecurity.Wpa => "WPA",
        WifiSecurity.Wpa2 => "WPA2",
        WifiSecurity.Wpa3 => "WPA3",
        WifiSecurity.Wpa2Wpa3 => "WPA3 / WPA2",
        WifiSecurity.Enterprise => Lang.T("Entreprise (802.1X)", "Enterprise (802.1X)"),
        _ => Lang.T("Inconnue", "Unknown"),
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
        mbps is { } v && v > 0 ? v.ToString("0.#", ReportFormat.Culture) + " Mbit/s" : ReportFormat.None;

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
        var ssid = string.IsNullOrEmpty(c.Ssid) ? Lang.T("(réseau masqué)", "(hidden network)") : Lang.T($"« {c.Ssid} »", $"“{c.Ssid}”");
        var gw = c.Gateway is null ? "" : Lang.T($" · passerelle {c.Gateway}", $" · gateway {c.Gateway}");
        return Lang.T($"Connecté à {ssid} ({c.InterfaceName}){gw}", $"Connected to {ssid} ({c.InterfaceName}){gw}");
    }

    /// <summary>Message de la section Wi-Fi pour chaque indisponibilité ; <c>null</c> si disponible.</summary>
    public static NearbyMessage? Availability(WifiAvailability a) => a switch
    {
        WifiAvailability.Available => null,
        WifiAvailability.NoAdapter => new(Lang.T("Aucune carte Wi-Fi sur cette machine.", "No Wi-Fi card on this computer."),
            Lang.T("La liste des réseaux Wi-Fi demande une carte Wi-Fi. Les cibles à tester restent disponibles ci-dessus.",
                "Listing Wi-Fi networks requires a Wi-Fi card. The targets to test are still available above.")),
        WifiAvailability.ServiceStopped => new(Lang.T("Service Wi-Fi arrêté.", "Wi-Fi service stopped."),
            Lang.T("Le service « Configuration automatique WLAN » (WlanSvc) ne fonctionne pas : la carte Wi-Fi est peut-être désactivée. Activez le Wi-Fi dans Windows puis cliquez sur « Actualiser ».",
                "The “WLAN AutoConfig” service (WlanSvc) is not running: the Wi-Fi card may be turned off. Turn on Wi-Fi in Windows, then click “Refresh”.")),
        WifiAvailability.ServiceMissing => new(Lang.T("Service Wi-Fi absent.", "Wi-Fi service missing."),
            Lang.T("Le service de réseau local sans fil n'est pas installé sur ce système (cas habituel sous Windows Server).",
                "The wireless LAN service is not installed on this system (usual on Windows Server).")),
        WifiAvailability.LocationDenied => new(Lang.T("Windows masque la liste des réseaux Wi-Fi : l'autorisation de localisation est refusée.",
            "Windows hides the list of Wi-Fi networks: location permission is denied."),
            Lang.T("Autorisez l'accès à la localisation (et aux applications de bureau) dans les paramètres de confidentialité de Windows, puis cliquez sur « Actualiser ».",
                "Allow access to location (including for desktop apps) in the Windows privacy settings, then click “Refresh”.")),
        WifiAvailability.UnsupportedPlatform => OperatingSystem.IsLinux()
            ? new(Lang.T("Wi-Fi non disponible sous Linux.", "Wi-Fi not available on Linux."), Lang.T("L'analyse des réseaux Wi-Fi n'existe que sous Windows. Les cibles à tester restent disponibles ci-dessus.", "Wi-Fi network analysis only exists on Windows. The targets to test are still available above."))
            : new(Lang.T("Wi-Fi non disponible sur ce système.", "Wi-Fi not available on this system."), Lang.T("L'analyse des réseaux Wi-Fi n'existe que sous Windows. Les cibles à tester restent disponibles ci-dessus.", "Wi-Fi network analysis only exists on Windows. The targets to test are still available above.")),
        _ => new(Lang.T("Analyse Wi-Fi impossible pour le moment.", "Wi-Fi analysis not possible for now."),
            Lang.T("Réessayez avec « Actualiser ». Le détail technique est écrit dans le journal.",
                "Try again with “Refresh”. The technical details are written to the log.")),
    };
}

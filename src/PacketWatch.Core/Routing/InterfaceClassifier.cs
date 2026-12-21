using System.Net.NetworkInformation;

namespace PacketWatch.Core.Routing;

/// <summary>
/// Déduit la catégorie affichée d'une interface à partir de son type système, de son nom et de sa description.
/// </summary>
/// <remarks>
/// Les VPN se déclarent souvent comme cartes Ethernet : les marqueurs de nom/description priment sur le type.
/// Ordre d'évaluation : boucle locale → VPN → carte virtuelle → type matériel.
/// </remarks>
internal static class InterfaceClassifier
{
    private static readonly string[] VpnMarkers =
    [
        "vpn", "wireguard", "wintun", "tap-windows", "openvpn", "anyconnect", "cisco secure client",
        "forti", "globalprotect", "pangp", "juniper", "pulse secure", "ivanti", "zscaler",
        "tailscale", "zerotier", "nordlynx", "sonicwall", "netextender", "check point",
    ];

    /// <summary>Noms d'interfaces Linux typiques des tunnels VPN.</summary>
    private static readonly string[] VpnNamePrefixes = ["tun", "tap", "wg", "ppp", "tailscale", "zt"];

    private static readonly string[] VirtualMarkers =
    [
        "hyper-v", "vethernet", "virtualbox", "vmware", "wsl", "docker",
        "virtual adapter", "virtual ethernet",
    ];

    /// <summary>Noms d'interfaces Linux typiques des ponts et cartes virtuelles.</summary>
    private static readonly string[] VirtualNamePrefixes = ["docker", "virbr", "veth", "br-", "vboxnet", "vmnet"];

    /// <summary>Tunnels de transition IPv6 : pas des VPN.</summary>
    private static readonly string[] TransitionMarkers = ["teredo", "isatap", "6to4"];

    public static InterfaceKind Classify(NetworkInterfaceType type, string? name, string? description)
    {
        if (type == NetworkInterfaceType.Loopback)
        {
            return InterfaceKind.Loopback;
        }

        var n = name ?? string.Empty;
        var d = description ?? string.Empty;

        if (ContainsAny(n, d, VpnMarkers) || StartsWithAny(n, VpnNamePrefixes))
        {
            return InterfaceKind.Vpn;
        }

        if (type == NetworkInterfaceType.Ppp)
        {
            return InterfaceKind.Vpn;
        }

        if (type == NetworkInterfaceType.Tunnel)
        {
            return ContainsAny(n, d, TransitionMarkers) ? InterfaceKind.Other : InterfaceKind.Vpn;
        }

        if (ContainsAny(n, d, VirtualMarkers) || StartsWithAny(n, VirtualNamePrefixes))
        {
            return InterfaceKind.Virtual;
        }

        return type switch
        {
            NetworkInterfaceType.Wireless80211 => InterfaceKind.WiFi,
            NetworkInterfaceType.Ethernet
                or NetworkInterfaceType.Ethernet3Megabit
                or NetworkInterfaceType.FastEthernetT
                or NetworkInterfaceType.FastEthernetFx
                or NetworkInterfaceType.GigabitEthernet => InterfaceKind.Ethernet,
            NetworkInterfaceType.Unknown => InterfaceKind.Unknown,
            _ => InterfaceKind.Other,
        };
    }

    private static bool ContainsAny(string name, string description, string[] markers)
    {
        foreach (var marker in markers)
        {
            if (name.Contains(marker, StringComparison.OrdinalIgnoreCase)
                || description.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool StartsWithAny(string name, string[] prefixes)
    {
        foreach (var prefix in prefixes)
        {
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}

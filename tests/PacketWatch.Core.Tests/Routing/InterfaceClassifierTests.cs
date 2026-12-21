using System.Net.NetworkInformation;
using PacketWatch.Core.Routing;
using Xunit;

namespace PacketWatch.Core.Tests.Routing;

public class InterfaceClassifierTests
{
    [Theory]
    // Matériel courant
    [InlineData(NetworkInterfaceType.Ethernet, "Ethernet", "Intel(R) Ethernet Connection I219-LM", InterfaceKind.Ethernet)]
    [InlineData(NetworkInterfaceType.GigabitEthernet, "eth0", "eth0", InterfaceKind.Ethernet)]
    [InlineData(NetworkInterfaceType.Wireless80211, "Wi-Fi", "Intel(R) Wi-Fi 6 AX201 160MHz", InterfaceKind.WiFi)]
    [InlineData(NetworkInterfaceType.Wireless80211, "wlan0", "wlan0", InterfaceKind.WiFi)]
    [InlineData(NetworkInterfaceType.Loopback, "Loopback Pseudo-Interface 1", "Software Loopback Interface 1", InterfaceKind.Loopback)]
    [InlineData(NetworkInterfaceType.Loopback, "lo", "lo", InterfaceKind.Loopback)]
    // VPN déclarés comme Ethernet ou Unknown : reconnus par nom/description
    [InlineData(NetworkInterfaceType.Ethernet, "Ethernet 3", "TAP-Windows Adapter V9", InterfaceKind.Vpn)]
    [InlineData(NetworkInterfaceType.Ethernet, "Ethernet 4", "Cisco AnyConnect Secure Mobility Client Virtual Miniport Adapter for Windows x64", InterfaceKind.Vpn)]
    [InlineData(NetworkInterfaceType.Ethernet, "Ethernet 5", "Fortinet SSL VPN Virtual Ethernet Adapter", InterfaceKind.Vpn)]
    [InlineData(NetworkInterfaceType.Ethernet, "Ethernet 6", "PANGP Virtual Ethernet Adapter Secure", InterfaceKind.Vpn)]
    [InlineData(NetworkInterfaceType.Unknown, "Bureau", "WireGuard Tunnel", InterfaceKind.Vpn)]
    [InlineData(NetworkInterfaceType.Unknown, "Tailscale", "Tailscale Tunnel", InterfaceKind.Vpn)]
    [InlineData(NetworkInterfaceType.Ppp, "Connexion VPN", "WAN Miniport (IKEv2)", InterfaceKind.Vpn)]
    [InlineData(NetworkInterfaceType.Tunnel, "tun0", "tun0", InterfaceKind.Vpn)]
    [InlineData(NetworkInterfaceType.Unknown, "wg0", "wg0", InterfaceKind.Vpn)]
    // Cartes virtuelles
    [InlineData(NetworkInterfaceType.Ethernet, "vEthernet (Default Switch)", "Hyper-V Virtual Ethernet Adapter", InterfaceKind.Virtual)]
    [InlineData(NetworkInterfaceType.Ethernet, "Ethernet 2", "VirtualBox Host-Only Ethernet Adapter", InterfaceKind.Virtual)]
    [InlineData(NetworkInterfaceType.Ethernet, "VMware Network Adapter VMnet8", "VMware Virtual Ethernet Adapter for VMnet8", InterfaceKind.Virtual)]
    [InlineData(NetworkInterfaceType.Ethernet, "vEthernet (WSL)", "Hyper-V Virtual Ethernet Adapter #2", InterfaceKind.Virtual)]
    [InlineData(NetworkInterfaceType.Ethernet, "docker0", "docker0", InterfaceKind.Virtual)]
    [InlineData(NetworkInterfaceType.Ethernet, "virbr0", "virbr0", InterfaceKind.Virtual)]
    // Tunnels de transition IPv6 : pas des VPN
    [InlineData(NetworkInterfaceType.Tunnel, "Teredo Tunneling Pseudo-Interface", "Microsoft Teredo Tunneling Adapter", InterfaceKind.Other)]
    // Divers
    [InlineData(NetworkInterfaceType.Unknown, "x", "y", InterfaceKind.Unknown)]
    [InlineData(NetworkInterfaceType.Wwanpp, "Cellulaire", "Mobile Broadband", InterfaceKind.Other)]
    public void Classify_returns_expected_kind(NetworkInterfaceType type, string name, string description, InterfaceKind expected)
    {
        Assert.Equal(expected, InterfaceClassifier.Classify(type, name, description));
    }

    [Fact]
    public void Classify_tolerates_null_strings()
    {
        Assert.Equal(InterfaceKind.Ethernet, InterfaceClassifier.Classify(NetworkInterfaceType.Ethernet, null, null));
    }
}

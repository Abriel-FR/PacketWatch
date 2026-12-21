using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;

namespace PacketWatch.Core.Tests.Lot25;

/// <summary>Cartes du poste mesuré au lot 24 (Ethernet Freebox, VirtualBox host-only, filtres NDIS, connexions sans adresse).</summary>
internal static class Cards
{
    public const string EthernetId = "{6A5D2C11-0000-4000-8000-000000000013}";

    public static CardAddress A(string address, int prefix, bool temporary = false) => new(IPAddress.Parse(address), prefix, temporary);

    public static CardSnapshot Ethernet(OperationalStatus status = OperationalStatus.Up, params CardAddress[] addresses) => new(
        EthernetId, "Ethernet", "Realtek PCIe GbE Family Controller", NetworkInterfaceType.Ethernet, status, 13, 13,
        addresses.Length > 0 ? addresses : [A("192.168.1.50", 24), A("2001:db8:1:2::8", 64), A("2001:db8:1:2:abcd::99", 64, true), A("fe80::1234%13", 64)],
        [IPAddress.Parse("192.168.1.254"), IPAddress.Parse("fe80::6aa3:78ff:fe11:2233%13")]);

    public static CardSnapshot VirtualBox() => new(
        "{VBOX}", "Ethernet 2", "VirtualBox Host-Only Ethernet Adapter", NetworkInterfaceType.Ethernet, OperationalStatus.Up, 7, 7,
        [A("192.168.56.1", 24), A("fe80::99%7", 64)], []);

    public static CardSnapshot Filter(string name) => new(
        "{F-" + name + "}", name, name, NetworkInterfaceType.Ethernet, OperationalStatus.Up, null, null, [], []);

    public static CardSnapshot Card(string name, NetworkInterfaceType type, OperationalStatus status, CardAddress[] addresses,
        string? description = null, IPAddress[]? gateways = null, int index = 20) => new(
        "{" + name + "}", name, description ?? name, type, status, index, index, addresses, gateways ?? []);

    public static IReadOnlyList<CardSnapshot> Poste() =>
    [
        VirtualBox(),
        Ethernet(),
        Filter("Ethernet-WFP Native MAC Layer LightWeight Filter-0000"),
        Filter("Ethernet-QoS Packet Scheduler-0000"),
        Filter("Ethernet-VirtualBox NDIS Light-Weight Filter-0000"),
        Card("Connexion au réseau local* 1", NetworkInterfaceType.Wireless80211, OperationalStatus.Up, []),
        Card("Loopback Pseudo-Interface 1", NetworkInterfaceType.Loopback, OperationalStatus.Up, [A("127.0.0.1", 8)]),
    ];
}

public class InterfaceCatalogTests
{
    [Fact]
    public void Only_up_cards_with_a_usable_address_are_proposed_sorted_by_kind()
    {
        var catalog = new InterfaceCatalog(Cards.Poste, supportsSelection: true);

        var cards = catalog.GetActive();

        Assert.Equal(["Ethernet", "Ethernet 2"], cards.Select(c => c.Name));
        Assert.Equal(InterfaceKind.Ethernet, cards[0].Kind);
        Assert.Equal(InterfaceKind.Virtual, cards[1].Kind);
        Assert.Equal(Cards.EthernetId, cards[0].Id);
        Assert.Equal(13, cards[0].Index);
        Assert.True(catalog.SupportsSelection);
    }

    [Theory]
    [InlineData("Ethernet-WFP Native MAC Layer LightWeight Filter-0000")]
    [InlineData("Ethernet-WFP 802.3 MAC Layer LightWeight Filter-0000")]
    [InlineData("Ethernet-QoS Packet Scheduler-0000")]
    [InlineData("Ethernet-VirtualBox NDIS Light-Weight Filter-0000")]
    [InlineData("Wi-Fi-Native WiFi Filter Driver-0000")]
    public void Ndis_filters_are_excluded_even_with_an_address(string name)
    {
        Assert.True(InterfaceCatalog.IsNdisFilter(name));
        var card = Cards.Card(name, NetworkInterfaceType.Ethernet, OperationalStatus.Up, [Cards.A("10.0.0.5", 24)]);
        Assert.False(InterfaceCatalog.IsSelectable(card));
    }

    [Theory]
    [InlineData("Ethernet")]
    [InlineData("Wi-Fi 2")]
    [InlineData("Ethernet 0000")]
    public void Ordinary_names_are_not_filters(string name) => Assert.False(InterfaceCatalog.IsNdisFilter(name));

    [Fact]
    public void Down_link_local_only_and_transition_tunnels_are_excluded()
    {
        Assert.False(InterfaceCatalog.IsSelectable(Cards.Ethernet(OperationalStatus.Down)));
        Assert.False(InterfaceCatalog.IsSelectable(Cards.Card("Bluetooth", NetworkInterfaceType.Ethernet, OperationalStatus.Up,
            [Cards.A("169.254.12.3", 16), Cards.A("fe80::5%9", 64)])));
        Assert.False(InterfaceCatalog.IsSelectable(Cards.Card("Teredo Tunneling Pseudo-Interface", NetworkInterfaceType.Tunnel,
            OperationalStatus.Up, [Cards.A("2001:0:1::1", 32)])));
        Assert.True(InterfaceCatalog.IsSelectable(Cards.Card("Wi-Fi", NetworkInterfaceType.Wireless80211, OperationalStatus.Up,
            [Cards.A("2a01::5", 64)])));
    }

    [Fact]
    public void Linux_offers_no_selection()
    {
        var catalog = new InterfaceCatalog(Cards.Poste, supportsSelection: false);
        Assert.Empty(catalog.GetActive());
        Assert.False(catalog.SupportsSelection);
    }

    [Fact]
    public void Capture_failure_gives_an_empty_list()
    {
        var catalog = new InterfaceCatalog(() => throw new NetworkInformationException(), supportsSelection: true);
        Assert.Empty(catalog.GetActive());
    }

    [Fact]
    public void Wifi_vpn_and_ethernet_order()
    {
        IReadOnlyList<CardSnapshot> Capture() =>
        [
            Cards.Card("WireGuard", NetworkInterfaceType.Unknown, OperationalStatus.Up, [Cards.A("10.99.0.12", 32)]),
            Cards.Card("Wi-Fi 2", NetworkInterfaceType.Wireless80211, OperationalStatus.Up, [Cards.A("192.168.0.20", 24)]),
            Cards.Card("Wi-Fi", NetworkInterfaceType.Wireless80211, OperationalStatus.Up, [Cards.A("192.168.0.21", 24)]),
            Cards.Ethernet(),
        ];

        var names = new InterfaceCatalog(Capture, true).GetActive().Select(c => c.Name);
        Assert.Equal(["Ethernet", "Wi-Fi", "Wi-Fi 2", "WireGuard"], names);
    }

    [Fact]
    public void Stable_addresses_come_before_temporary_ones()
    {
        var card = Cards.Ethernet().ToSourceInterface();
        Assert.Equal(IPAddress.Parse("2001:db8:1:2::8"), card.AddressFor(AddressFamily.InterNetworkV6));
        Assert.Equal(IPAddress.Parse("192.168.1.50"), card.AddressFor(AddressFamily.InterNetwork));
    }

    // ------------------------------------------------------------------ --interface

    private static readonly IReadOnlyList<SourceInterface> Listed = new InterfaceCatalog(Cards.Poste, true).GetActive();

    [Theory]
    [InlineData("Ethernet", "Ethernet")]
    [InlineData("ethernet", "Ethernet")]
    [InlineData(" Ethernet 2 ", "Ethernet 2")]
    [InlineData("13", "Ethernet")]
    [InlineData("7", "Ethernet 2")]
    [InlineData("{6A5D2C11-0000-4000-8000-000000000013}", "Ethernet")]
    [InlineData("6a5d2c11-0000-4000-8000-000000000013", "Ethernet")]
    [InlineData("VirtualBox Host-Only Ethernet Adapter", "Ethernet 2")]
    public void Find_by_name_index_id_or_description(string key, string expected) =>
        Assert.Equal(expected, InterfaceCatalog.Find(Listed, key)?.Name);

    [Theory]
    [InlineData("Wi-Fi")]
    [InlineData("99")]
    [InlineData("")]
    [InlineData(null)]
    public void Unknown_card_is_null(string? key) => Assert.Null(InterfaceCatalog.Find(Listed, key));

    [Fact]
    public void Ambiguous_name_is_refused()
    {
        var twice = new[] { Listed[0], Listed[0] with { Id = "{OTHER}", Index = 14 } };
        Assert.Null(InterfaceCatalog.Find(twice, "Ethernet"));
        Assert.Equal("{OTHER}", InterfaceCatalog.Find(twice, "14")!.Id);
    }

    [Fact]
    public void Describe_shows_index_and_address()
    {
        Assert.Equal("Ethernet (index 13, 192.168.1.50)", InterfaceCatalog.Describe(Listed[0]));
        var bare = Listed[0] with { Addresses = [] };
        Assert.Equal("Ethernet (index 13)", InterfaceCatalog.Describe(bare));
    }

    // ------------------------------------------------------------------ Choix d'implémentation

    [Theory]
    [InlineData(false, false, true, PingSenderChoice.DotNet)]   // automatique : .NET, inchangé
    [InlineData(false, true, true, PingSenderChoice.DotNet)]
    [InlineData(true, false, true, PingSenderChoice.Native)]    // carte imposée sous Windows
    [InlineData(true, true, true, PingSenderChoice.DotNet)]     // --ping-dotnet
    [InlineData(true, false, false, PingSenderChoice.Unsupported)] // Linux
    [InlineData(true, true, false, PingSenderChoice.Unsupported)]
    [InlineData(false, false, false, PingSenderChoice.DotNet)]
    public void Policy_choice(bool card, bool forceDotNet, bool windows, PingSenderChoice expected)
    {
        var policy = new PingSenderPolicy(forceDotNet) { NativeSupported = windows };
        Assert.Equal(expected, policy.Choose(card ? Listed[0] : null));
    }

    [Fact]
    public void Default_policy_follows_the_platform()
    {
        Assert.False(PingSenderPolicy.Default.ForceDotNet);
        Assert.Equal(OperatingSystem.IsWindows(), PingSenderPolicy.Default.NativeSupported);
    }
}

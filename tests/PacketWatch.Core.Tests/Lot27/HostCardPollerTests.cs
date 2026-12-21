using System.Net;
using PacketWatch.Core.Host;
using PacketWatch.Core.Routing;

namespace PacketWatch.Core.Tests.Lot27;

/// <summary>Relevé d'une carte (lot 27) : événements un par un, anti-rebond, veille, DHCP, compteurs, MAC, Wi-Fi.</summary>
public class HostCardPollerTests
{
    private readonly HostBench _b = new();

    [Fact]
    public void First_poll_gives_a_snapshot_without_events()
    {
        using var p = _b.Poller();
        var s = p.Current!;
        Assert.Equal("Ethernet", s.InterfaceName);
        Assert.True(s.IsUp);
        Assert.Equal(1_000_000_000, s.SpeedBitsPerSecond);
        Assert.Equal(IPAddress.Parse("192.168.1.254"), s.DhcpServer);
        Assert.Equal("68:A3:78:11:22:33", s.GatewayMac);
        Assert.Equal("Freebox SAS", s.GatewayVendor);
        Assert.False(s.VpnActive);
        Assert.Null(s.Wifi);
        Assert.Empty(p.Kinds());
        Assert.Equal(1, p.PollCount);
    }

    [Fact]
    public void Steady_card_produces_no_event()
    {
        using var p = _b.Poller();
        _b.Steps(p, 30);
        Assert.Empty(p.Kinds());
    }

    [Fact]
    public void Link_down_is_raised_immediately_and_up_after_two_stable_seconds()
    {
        using var p = _b.Poller();
        var raised = new List<HostEvent>();
        p.EventRaised += (_, e) => raised.Add(e.Event);

        _b.Cards.Set(HostBench.Down());
        _b.Step(p);
        Assert.Equal([HostEventKind.LinkDown], raised.Select(e => e.Kind));
        Assert.Equal("1 Gb/s", raised[0].Previous);

        _b.Steps(p, 7);                // coupé 8 s
        _b.Cards.Set(HostBench.Ethernet());
        _b.Step(p);
        Assert.Single(raised);         // retour pas encore confirmé
        _b.Steps(p, 2);
        Assert.Equal([HostEventKind.LinkDown, HostEventKind.LinkUp], raised.Select(e => e.Kind));
        Assert.Equal(TimeSpan.FromSeconds(8), raised[1].Duration);
    }

    [Fact]
    public void Link_down_receives_its_duration_once_closed()
    {
        using var p = _b.Poller();
        var updates = new List<(HostEvent Old, HostEvent New)>();
        p.EventUpdated += (o, n) => updates.Add((o, n));

        _b.Cards.Set(HostBench.Down());
        _b.Steps(p, 8);
        _b.Cards.Set(HostBench.Ethernet());
        _b.Steps(p, 3);

        var down = p.GetEvents(DateTimeOffset.MinValue).First();
        Assert.Equal(HostEventKind.LinkDown, down.Kind);
        Assert.Equal(TimeSpan.FromSeconds(8), down.Duration);
        Assert.Equal("Lien coupé (8 s)", HostText.Label(down));
        Assert.Single(updates);
        Assert.Null(updates[0].Old.Duration);
    }

    [Fact]
    public void Oscillations_shorter_than_two_seconds_are_grouped()
    {
        using var p = _b.Poller();
        for (var i = 0; i < 3; i++)
        {
            _b.Cards.Set(HostBench.Down());
            _b.Step(p);
            _b.Cards.Set(HostBench.Ethernet());
            _b.Step(p);                // up 1 s seulement : même épisode
        }

        _b.Steps(p, 3);
        var events = p.GetEvents(DateTimeOffset.MinValue);
        Assert.Equal([HostEventKind.LinkDown, HostEventKind.LinkUp], events.Select(e => e.Kind));
        Assert.Equal(3, events[0].Count);
        Assert.Equal(TimeSpan.FromSeconds(5), events[0].Duration);
        Assert.Equal("Lien coupé · 3 coupures (5 s)", HostText.Label(events[0]));
    }

    [Fact]
    public void Missing_card_is_a_link_down()
    {
        using var p = _b.Poller();
        _b.Cards.Cards.Remove(HostBench.Eth);
        _b.Step(p);
        Assert.Equal([HostEventKind.LinkDown], p.Kinds());
        Assert.Null(p.Current!.InterfaceName);
        Assert.False(p.Current.IsUp);
    }

    [Fact]
    public void Card_down_at_start_raises_only_link_up()
    {
        _b.Cards.Set(HostBench.Down());
        using var p = _b.Poller();
        _b.Steps(p, 3);
        _b.Cards.Set(HostBench.Ethernet());
        _b.Steps(p, 3);
        Assert.Equal([HostEventKind.LinkUp], p.Kinds());
    }

    [Fact]
    public void Speed_change_is_reported_only_while_up()
    {
        using var p = _b.Poller();
        _b.Cards.Set(HostBench.Ethernet(speed: 100_000_000));
        _b.Step(p);
        var e = Assert.Single(p.GetEvents(DateTimeOffset.MinValue));
        Assert.Equal(HostEventKind.SpeedChanged, e.Kind);
        Assert.Equal("Vitesse changée : 1 Gb/s → 100 Mb/s", HostText.Label(e));
    }

    [Fact]
    public void Unknown_speed_after_down_is_not_a_speed_change()
    {
        using var p = _b.Poller();
        _b.Cards.Set(HostBench.Down());
        _b.Steps(p, 7);
        _b.Cards.Set(HostBench.Ethernet(speed: null));
        _b.Steps(p, 3);
        _b.Cards.Set(HostBench.Ethernet());
        _b.Steps(p, 2);
        Assert.Equal([HostEventKind.LinkDown, HostEventKind.LinkUp], p.Kinds());
    }

    [Fact]
    public void Address_change_is_reported()
    {
        using var p = _b.Poller();
        _b.Cards.Update(HostBench.Eth, r => r with { Addresses = [new HostAddress(IPAddress.Parse("192.168.1.9"), LeaseSeconds: 72_000)] });
        _b.Step(p);
        var e = Assert.Single(p.GetEvents(DateTimeOffset.MinValue));
        Assert.Equal(HostEventKind.AddressChanged, e.Kind);
        Assert.Equal("192.168.1.50, 2001:db8:1:2::8", e.Previous);
        Assert.Equal("192.168.1.9", e.Current);
    }

    [Fact]
    public void Temporary_and_link_local_ipv6_addresses_are_ignored()
    {
        using var p = _b.Poller();
        _b.Cards.Update(HostBench.Eth, r => r with
        {
            Addresses =
            [
                new HostAddress(IPAddress.Parse("192.168.1.50"), LeaseSeconds: 72_000),
                new HostAddress(IPAddress.Parse("2001:db8:1:2::8")),
                new HostAddress(IPAddress.Parse("2001:db8:1:2:7777::1"), IsTemporary: true), // rotation
                new HostAddress(IPAddress.Parse("fe80::9999%13")),
                new HostAddress(IPAddress.Parse("169.254.10.10")),
            ],
        });
        _b.Steps(p, 3);
        Assert.Empty(p.Kinds());
    }

    [Fact]
    public void Gateway_and_dns_changes_are_reported()
    {
        using var p = _b.Poller();
        _b.Cards.Update(HostBench.Eth, r => r with { Gateways = [IPAddress.Parse("192.168.1.1")], DnsServers = [IPAddress.Parse("1.1.1.1")] });
        _b.Step(p);
        Assert.Equal([HostEventKind.GatewayChanged, HostEventKind.DnsChanged], p.Kinds());
    }

    [Fact]
    public void Address_lost_with_the_link_is_not_an_address_change()
    {
        using var p = _b.Poller();
        _b.Cards.Set(HostBench.Down());
        _b.Steps(p, 5);
        _b.Cards.Set(HostBench.Ethernet());
        _b.Steps(p, 3);
        Assert.DoesNotContain(HostEventKind.AddressChanged, p.Kinds());
        Assert.DoesNotContain(HostEventKind.GatewayChanged, p.Kinds());
    }

    [Fact]
    public void New_address_after_reconnection_is_reported_once_stable()
    {
        using var p = _b.Poller();
        _b.Cards.Set(HostBench.Down());
        _b.Steps(p, 5);
        _b.Cards.Set(HostBench.Ethernet(addresses: new HostAddress(IPAddress.Parse("192.168.1.20"), LeaseSeconds: 72_000)));
        _b.Steps(p, 3);
        Assert.Equal([HostEventKind.LinkDown, HostEventKind.LinkUp, HostEventKind.AddressChanged], p.Kinds());
    }

    [Fact]
    public void Dhcp_renewal_is_reported_when_the_lease_goes_back_up()
    {
        using var p = _b.Poller();
        _b.Cards.Set(HostBench.Ethernet(lease: 71_999));
        _b.Step(p);
        _b.Cards.Set(HostBench.Ethernet(lease: 72_000 + 3600));
        _b.Step(p);
        var e = Assert.Single(p.GetEvents(DateTimeOffset.MinValue));
        Assert.Equal(HostEventKind.DhcpRenewed, e.Kind);
        Assert.Equal("Bail DHCP renouvelé (21 h 00 min restantes)", HostText.Label(e));
    }

    [Fact]
    public void Small_lease_jitter_is_not_a_renewal()
    {
        using var p = _b.Poller();
        _b.Cards.Set(HostBench.Ethernet(lease: 72_010));   // +10 s pour un écart de 1 s : sous le seuil (écart + 10 s)
        _b.Step(p);
        Assert.Empty(p.Kinds());
    }

    [Fact]
    public void Dhcp_is_ignored_without_dhcp_or_on_linux()
    {
        _b.Cards.Set(HostBench.Ethernet() with { DhcpEnabled = false });
        using var p = _b.Poller();
        _b.Cards.Set(HostBench.Ethernet(lease: 90_000) with { DhcpEnabled = false });
        _b.Step(p);
        Assert.Empty(p.Kinds());

        var b2 = new HostBench();
        b2.Cards.SupportsDhcp = false;
        using var linux = b2.Poller();
        b2.Cards.Set(HostBench.Ethernet(lease: 90_000));
        b2.Step(linux);
        Assert.Empty(linux.Kinds());
    }

    [Fact]
    public void Sleep_gap_raises_one_event_and_absorbs_the_following_changes()
    {
        using var p = _b.Poller();
        _b.Steps(p, 3);

        // 30 s de veille ; au réveil : carte « Dormant » puis Up, faux bail renouvelé, autre DNS.
        _b.Cards.Set(HostBench.Down());
        _b.Step(p, 31);
        _b.Cards.Set(HostBench.Ethernet(lease: 90_000) with { DnsServers = [IPAddress.Parse("1.1.1.1")] });
        _b.Step(p);
        _b.Steps(p, 5);

        var events = p.GetEvents(DateTimeOffset.MinValue);
        var e = Assert.Single(events);
        Assert.Equal(HostEventKind.ResumedFromSleep, e.Kind);
        Assert.Equal(TimeSpan.FromSeconds(31), e.Duration);
        Assert.Equal(string.Empty, e.InterfaceId);
        Assert.Equal("Retour de veille (31 s)", HostText.Label(e));
    }

    [Fact]
    public void No_false_dhcp_renewal_after_sleep()
    {
        using var p = _b.Poller();
        _b.Cards.Set(HostBench.Ethernet(lease: 72_000));
        _b.Step(p, 31);                                   // bail figé pendant la veille
        _b.Cards.Set(HostBench.Ethernet(lease: 72_100));  // relu au réveil, puis juste après
        _b.Step(p);
        _b.Cards.Set(HostBench.Ethernet(lease: 72_099));
        _b.Steps(p, 4);
        Assert.Equal([HostEventKind.ResumedFromSleep], p.Kinds());
    }

    [Fact]
    public void Gap_below_threshold_is_not_a_sleep()
    {
        using var p = _b.Poller();
        _b.Step(p, 5);
        Assert.Empty(p.Kinds());
    }

    [Fact]
    public void Link_still_down_after_the_absorption_window_is_reported()
    {
        using var p = _b.Poller();
        _b.Cards.Set(HostBench.Down());
        _b.Step(p, 31);   // veille, carte coupée au réveil : absorbée…
        _b.Steps(p, 3);   // …mais toujours coupée après 2 s
        Assert.Equal([HostEventKind.ResumedFromSleep, HostEventKind.LinkDown], p.Kinds());
    }

    [Fact]
    public void Counter_burst_is_grouped_over_ten_seconds()
    {
        using var p = _b.Poller();
        var raised = 0;
        p.EventRaised += (_, _) => raised++;
        for (var i = 1; i <= 5; i++)
        {
            _b.Cards.Set(HostBench.Ethernet(counters: new AdapterCounters(i * 2, 0, 0, i)));
            _b.Step(p);
        }

        var e = Assert.Single(p.GetEvents(DateTimeOffset.MinValue));
        Assert.Equal(1, raised);
        Assert.Equal(HostEventKind.AdapterErrors, e.Kind);
        Assert.Equal(5, e.Count);
        Assert.Equal(new AdapterCounters(10, 0, 0, 5), e.CounterDelta);
        Assert.Equal("Erreurs de carte : 10 reçus en erreur · 5 envoyés rejetés (rafale de 5 relevés)", HostText.Label(e));
    }

    [Fact]
    public void A_new_burst_starts_after_the_window()
    {
        using var p = _b.Poller();
        _b.Cards.Set(HostBench.Ethernet(counters: new AdapterCounters(1, 0, 0, 0)));
        _b.Step(p);
        _b.Steps(p, 11);
        _b.Cards.Set(HostBench.Ethernet(counters: new AdapterCounters(3, 0, 0, 0)));
        _b.Step(p);
        Assert.Equal([HostEventKind.AdapterErrors, HostEventKind.AdapterErrors], p.Kinds());
    }

    [Fact]
    public void Missing_counters_are_masked_and_reset_counters_are_ignored()
    {
        _b.Cards.Set(HostBench.Ethernet(counters: new AdapterCounters(null, 5, null, null)));   // Linux : partiel
        using var p = _b.Poller();
        _b.Cards.Set(HostBench.Ethernet(counters: new AdapterCounters(null, 7, null, null)));
        _b.Step(p);
        var e = Assert.Single(p.GetEvents(DateTimeOffset.MinValue));
        Assert.Equal("Erreurs de carte : 2 reçus rejetés", HostText.Label(e));

        _b.Steps(p, 11);
        _b.Cards.Set(HostBench.Ethernet(counters: new AdapterCounters(null, 0, null, null)));   // carte réinitialisée
        _b.Step(p);
        Assert.Single(p.GetEvents(DateTimeOffset.MinValue));

        _b.Cards.Set(HostBench.Ethernet(counters: AdapterCounters.Unavailable));
        _b.Step(p);
        Assert.Single(p.GetEvents(DateTimeOffset.MinValue));
    }

    [Fact]
    public void Gateway_mac_change_is_checked_every_five_seconds()
    {
        using var p = _b.Poller();
        var reads = _b.Neighbors.Reads;
        _b.Neighbors.SetGateway("192.168.1.254", "AA-BB-CC-00-11-22");
        _b.Steps(p, 4);
        Assert.Empty(p.Kinds());
        Assert.Equal(reads, _b.Neighbors.Reads);

        _b.Step(p);
        var e = Assert.Single(p.GetEvents(DateTimeOffset.MinValue));
        Assert.Equal(HostEventKind.GatewayMacChanged, e.Kind);
        Assert.Equal("MAC de la passerelle changée : 68:A3:78:11:22:33 → AA:BB:CC:00:11:22", HostText.Label(e));
        Assert.Equal("AA:BB:CC:00:11:22", p.Current!.GatewayMac);
    }

    [Fact]
    public void Absent_neighbor_entry_or_new_gateway_is_not_a_mac_change()
    {
        using var p = _b.Poller();
        _b.Neighbors.Entries.Clear();
        _b.Steps(p, 5);
        Assert.Empty(p.Kinds());

        _b.Neighbors.SetGateway("192.168.1.1", "AA-BB-CC-00-11-22");
        _b.Cards.Update(HostBench.Eth, r => r with { Gateways = [IPAddress.Parse("192.168.1.1")] });
        _b.Steps(p, 5);
        Assert.Equal([HostEventKind.GatewayChanged], p.Kinds());
    }

    [Fact]
    public void Wifi_access_point_change_is_reported()
    {
        _b.Cards.Set(HostBench.WifiCard());
        _b.Wifi.State = new HostWifiState("Box-5G", "F4:CA:E5:11:22:33", -55, 36);
        using var p = _b.Poller(id: HostBench.Wlan);
        Assert.Equal("Box-5G", p.Current!.Wifi!.Ssid);

        _b.Wifi.State = new HostWifiState("Box-5G", "F4:CA:E5:11:22:44", -60, 44);
        _b.Steps(p, 5);
        var e = Assert.Single(p.GetEvents(DateTimeOffset.MinValue));
        Assert.Equal("Point d'accès Wi-Fi changé : Box-5G (F4:CA:E5:11:22:33) → Box-5G (F4:CA:E5:11:22:44)", HostText.Label(e));
    }

    [Fact]
    public void Wifi_disconnection_and_reconnection_are_reported()
    {
        _b.Cards.Set(HostBench.WifiCard());
        _b.Wifi.State = new HostWifiState("Box", "F4:CA:E5:11:22:33", -55, 6);
        using var p = _b.Poller(id: HostBench.Wlan);
        _b.Wifi.State = new HostWifiState(null, null, null, null);
        _b.Steps(p, 5);
        _b.Wifi.State = new HostWifiState("Box", "F4:CA:E5:11:22:33", -55, 6);
        _b.Steps(p, 5);
        var labels = p.GetEvents(DateTimeOffset.MinValue).Select(HostText.Label).ToArray();
        Assert.Equal(["Wi-Fi déconnecté : Box (F4:CA:E5:11:22:33)", "Wi-Fi connecté : Box (F4:CA:E5:11:22:33)"], labels);
    }

    [Fact]
    public void Weak_signal_is_reported_after_ten_seconds_once()
    {
        _b.Cards.Set(HostBench.WifiCard());
        _b.Wifi.State = new HostWifiState("Box", "F4:CA:E5:11:22:33", -80, 6);
        using var p = _b.Poller(id: HostBench.Wlan);
        _b.Steps(p, 5);
        Assert.Empty(p.Kinds());
        _b.Steps(p, 5);
        var e = Assert.Single(p.GetEvents(DateTimeOffset.MinValue));
        Assert.Equal(HostEventKind.WifiSignalWeak, e.Kind);
        Assert.Equal("Signal Wi-Fi faible : −80 dBm depuis 10 s", HostText.Label(e));
        _b.Steps(p, 20);
        Assert.Single(p.GetEvents(DateTimeOffset.MinValue));
    }

    [Fact]
    public void Weak_signal_recovering_before_ten_seconds_is_silent()
    {
        _b.Cards.Set(HostBench.WifiCard());
        _b.Wifi.State = new HostWifiState("Box", "F4:CA:E5:11:22:33", -80, 6);
        using var p = _b.Poller(id: HostBench.Wlan);
        _b.Steps(p, 5);
        _b.Wifi.State = _b.Wifi.State with { RssiDbm = -70 };
        _b.Steps(p, 5);
        _b.Wifi.State = _b.Wifi.State with { RssiDbm = -78 };
        _b.Steps(p, 5);
        Assert.Empty(p.Kinds());
    }

    [Fact]
    public void Wifi_is_read_every_five_seconds_without_scan_and_never_on_wired_cards()
    {
        using var wired = _b.Poller();
        _b.Steps(wired, 10);
        Assert.Equal(0, _b.Wifi.Reads);

        _b.Cards.Set(HostBench.WifiCard());
        _b.Wifi.State = new HostWifiState("Box", "F4:CA:E5:11:22:33", -55, 6);
        using var p = _b.Poller(id: HostBench.Wlan);
        _b.Steps(p, 10);
        Assert.Equal(3, _b.Wifi.Reads); // t = 0, 5, 10
    }

    [Fact]
    public void Unreadable_wifi_is_not_a_change()
    {
        _b.Cards.Set(HostBench.WifiCard());
        _b.Wifi.State = new HostWifiState("Box", "F4:CA:E5:11:22:33", -55, 6);
        using var p = _b.Poller(id: HostBench.Wlan);
        _b.Wifi.State = null; // service arrêté, localisation refusée
        _b.Steps(p, 10);
        Assert.Empty(p.Kinds());
    }

    [Fact]
    public void Vpn_card_snapshot_is_flagged()
    {
        _b.Cards.Set(HostBench.Ethernet() with { Kind = InterfaceKind.Vpn });
        using var p = _b.Poller();
        Assert.True(p.Current!.VpnActive);
    }

    [Fact]
    public void Throwing_reader_never_escapes()
    {
        var b = new HostBench();
        using var p = new HostCardPoller(HostBench.Eth, new HostOptions(), b.Sources with { Cards = new ThrowingCards() }, b.Time, autoPoll: false);
        b.Step(p);
        Assert.False(p.Current!.IsUp);
    }

    [Fact]
    public void Throwing_subscriber_does_not_stop_the_poller()
    {
        using var p = _b.Poller();
        p.EventRaised += (_, _) => throw new InvalidOperationException("abonné");
        _b.Cards.Set(HostBench.Ethernet(speed: 100_000_000));
        _b.Step(p);
        _b.Cards.Set(HostBench.Ethernet());
        _b.Step(p);
        Assert.Equal(2, p.GetEvents(DateTimeOffset.MinValue).Count);
    }

    [Fact]
    public void Events_since_filters_by_timestamp_and_disposed_poller_stops()
    {
        using var p = _b.Poller();
        _b.Cards.Set(HostBench.Ethernet(speed: 100_000_000));
        _b.Step(p);
        var mark = _b.Time.GetUtcNow().AddMilliseconds(1);
        _b.Cards.Set(HostBench.Ethernet());
        _b.Step(p);
        Assert.Single(p.GetEvents(mark));

        p.Dispose();
        var polls = p.PollCount;
        p.Poll();
        Assert.Equal(polls, p.PollCount);
    }

    private sealed class ThrowingCards : IHostCardReader
    {
        public bool SupportsDhcp => true;
        public HostCardReading? Read(string interfaceId) => throw new InvalidOperationException("boum");
        public string? FindInterfaceId(RouteInfo route) => throw new InvalidOperationException("boum");
    }
}

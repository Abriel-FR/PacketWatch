using System.Net;
using System.Net.NetworkInformation;
using Microsoft.Extensions.Time.Testing;
using PacketWatch.Core.Host;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.Routing;

namespace PacketWatch.Core.Tests.Lot27;

/// <summary>Relevé des cartes piloté par le test : une lecture par carte, modifiable entre deux relevés.</summary>
internal sealed class FakeCardReader : IHostCardReader
{
    public Dictionary<string, HostCardReading?> Cards { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> RouteCards { get; } = new(StringComparer.OrdinalIgnoreCase);
    public bool SupportsDhcp { get; set; } = true;
    public int Reads { get; private set; }

    public HostCardReading? Read(string interfaceId)
    {
        Reads++;
        return Cards.GetValueOrDefault(interfaceId);
    }

    public string? FindInterfaceId(RouteInfo route) =>
        route.InterfaceName is { } name && RouteCards.TryGetValue(name, out var id) ? id : null;

    public void Set(HostCardReading reading) => Cards[reading.Id] = reading;

    public void Update(string id, Func<HostCardReading, HostCardReading> change) => Cards[id] = change(Cards[id]!);
}

internal sealed class FakeWifiReader : IHostWifiReader
{
    public HostWifiState? State { get; set; }
    public int Reads { get; private set; }

    public HostWifiState? Read(string interfaceId)
    {
        Reads++;
        return State;
    }
}

internal sealed class MutableNeighbors : INeighborTable
{
    public List<NeighborEntry> Entries { get; } = [];
    public int Reads { get; private set; }

    public IReadOnlyList<NeighborEntry> GetEntries(int? interfaceIndex = null)
    {
        Reads++;
        return Entries.Where(e => interfaceIndex is null || e.InterfaceIndex == interfaceIndex).ToArray();
    }

    public void SetGateway(string ip, string mac, int index = 13)
    {
        Entries.RemoveAll(e => e.Address.Equals(IPAddress.Parse(ip)));
        Entries.Add(new NeighborEntry(IPAddress.Parse(ip), PhysicalAddress.Parse(mac), index, NeighborState.Reachable, true, null));
    }
}

internal sealed class FixedVendors : IMacVendorLookup
{
    public MacVendor Lookup(PhysicalAddress mac) => new("Freebox SAS", false);
}

internal sealed class FakeNetChange : INetworkChangeMonitor
{
    public event Action? NetworkChanged;
    public bool Disposed { get; private set; }
    public void Raise() => NetworkChanged?.Invoke();
    public void Dispose() => Disposed = true;
}

/// <summary>Banc du relevé : sources fausses + horloge fausse, relevés pilotés (pas d'attente réelle).</summary>
internal sealed class HostBench
{
    public const string Eth = "{ETH-0013}";
    public const string Wlan = "{WLAN-0021}";

    public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 10, 25, 20, 0, 0, TimeSpan.Zero));
    public FakeCardReader Cards { get; } = new();
    public FakeWifiReader Wifi { get; } = new();
    public MutableNeighbors Neighbors { get; } = new();
    public List<FakeNetChange> NetChanges { get; } = [];

    public HostSources Sources => new(Cards, Neighbors, new FixedVendors(), Wifi, () =>
    {
        var n = new FakeNetChange();
        NetChanges.Add(n);
        return n;
    });

    public HostBench()
    {
        Cards.Set(Ethernet());
        Neighbors.SetGateway("192.168.1.254", "68-A3-78-11-22-33");
    }

    public static HostCardReading Ethernet(bool up = true, long? speed = 1_000_000_000, long? lease = 72_000,
                                           AdapterCounters? counters = null, params HostAddress[] addresses) => new(
        Eth, "Ethernet", InterfaceKind.Ethernet, up, speed,
        addresses.Length > 0 ? addresses :
        [
            new HostAddress(IPAddress.Parse("192.168.1.50"), LeaseSeconds: lease),
            new HostAddress(IPAddress.Parse("2001:db8:1:2::8")),
            new HostAddress(IPAddress.Parse("2001:db8:1:2:abcd::99"), IsTemporary: true),
            new HostAddress(IPAddress.Parse("fe80::1234%13")),
        ],
        up ? [IPAddress.Parse("192.168.1.254"), IPAddress.Parse("fe80::6aa3:78ff:fe11:2233%13")] : [],
        up ? [IPAddress.Parse("192.168.1.254")] : [],
        up ? true : null,
        up ? IPAddress.Parse("192.168.1.254") : null,
        counters ?? new AdapterCounters(0, 0, 0, 0),
        13);

    public static HostCardReading Down() => Ethernet(up: false, speed: null, lease: null) with { Addresses = [] };

    public static HostCardReading WifiCard() => Ethernet() with { Id = Wlan, Name = "Wi-Fi", Kind = InterfaceKind.WiFi, IPv4Index = 21 };

    public HostCardPoller Poller(HostOptions? options = null, string id = Eth) =>
        new(id, options ?? new HostOptions(), Sources, Time, autoPoll: false);

    public HostMonitorRegistry Registry(bool autoPoll = false) => new(Sources, Time, autoPoll);

    /// <summary>Avance d'une seconde (ou de <paramref name="seconds"/>) puis relève.</summary>
    public void Step(HostCardPoller poller, double seconds = 1)
    {
        Time.Advance(TimeSpan.FromSeconds(seconds));
        poller.Poll();
    }

    public void Steps(HostCardPoller poller, int count)
    {
        for (var i = 0; i < count; i++) Step(poller);
    }
}

internal static class HostEventsExtensions
{
    public static HostEventKind[] Kinds(this HostCardPoller p) => p.GetEvents(DateTimeOffset.MinValue).Select(e => e.Kind).ToArray();
    public static HostEventKind[] Kinds(this IHostMonitor m) => m.GetEvents(DateTimeOffset.MinValue).Select(e => e.Kind).ToArray();
}

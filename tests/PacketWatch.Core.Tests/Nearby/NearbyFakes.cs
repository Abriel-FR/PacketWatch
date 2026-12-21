using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Routing;

namespace PacketWatch.Core.Tests.Nearby;

/// <summary>Lignes brutes synthétiques et faux composants pour le lot 16a.</summary>
internal static class NearbyFakes
{
    /// <summary>Petite base de fabricants écrite au format embarqué.</summary>
    public static MacVendorLookup SmallDatabase()
    {
        var bytes = DatabaseBytes(
            (0xF4CAE5, "FREEBOX SAS"),
            (0x286FB9, "Nokia Shanghai Bell Co., Ltd."),
            (0x001A2B, "Ayecom Technology Co., Ltd."),
            (0xB827EB, "Raspberry Pi Foundation"));
        return new MacVendorLookup(() => new MemoryStream(bytes));
    }

    public static byte[] DatabaseBytes(params (int Prefix, string Name)[] entries)
    {
        using var ms = new MemoryStream();
        MacVendorDatabaseFormat.Write(ms, entries.Select(e => new KeyValuePair<int, string>(e.Prefix, e.Name)));
        return ms.ToArray();
    }

    public static PhysicalAddress Mac(string text) => PhysicalAddress.Parse(text.Replace(':', '-'));

    public static NeighborEntry Entry(string ip, string mac, int index = 12, NeighborState state = NeighborState.Reachable, bool router = false, int? agoMs = 1000) =>
        new(IPAddress.Parse(ip), Mac(mac), index, state, router, agoMs is { } ms ? TimeSpan.FromMilliseconds(ms) : null);

    /// <summary>
    /// Ligne <c>MIB_IPNET_ROW2</c> de 88 octets (disposition mesurée au lot 11) : SOCKADDR_INET @0, index @28,
    /// MAC @40, longueur @72, état @76, indicateurs @80, ReachabilityTime @84.
    /// </summary>
    public static byte[] WindowsRow(string ip, string? mac, int index = 12, int state = 5, byte flags = 0, uint reachMs = 1500)
    {
        var row = new byte[88];
        var address = IPAddress.Parse(ip);
        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(row, 2);
            address.GetAddressBytes().CopyTo(row, 4);
        }
        else
        {
            BinaryPrimitives.WriteUInt16LittleEndian(row, 23);
            address.GetAddressBytes().CopyTo(row, 8);
        }

        BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(28), index);
        var macBytes = mac is null ? [] : Mac(mac).GetAddressBytes();
        macBytes.CopyTo(row, 40);
        BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(72), macBytes.Length);
        BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(76), state);
        row[80] = flags;
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(84), reachMs);
        return row;
    }
}

internal sealed class FakeNeighborTable(params NeighborEntry[] entries) : INeighborTable
{
    public List<NeighborEntry> Entries { get; } = [.. entries];

    public int Reads { get; private set; }

    public IReadOnlyList<NeighborEntry> GetEntries(int? interfaceIndex = null)
    {
        Reads++;
        return interfaceIndex is { } i ? Entries.Where(e => e.InterfaceIndex == i).ToArray() : Entries.ToArray();
    }
}

internal sealed class FixedRoute(RouteInfo? route) : IRouteResolver
{
    public IPAddress? LastDestination { get; private set; }

    public RouteInfo? Resolve(IPAddress destination)
    {
        LastDestination = destination;
        return route;
    }
}

internal sealed class DictionaryNames : IReverseNameResolver
{
    public Dictionary<string, string> Names { get; } = [];

    public ValueTask<string?> ResolveAsync(IPAddress address, CancellationToken cancellationToken) =>
        new(Names.TryGetValue(address.ToString(), out var n) ? n : null);

    public bool TryGetCached(IPAddress address, out string? name) => Names.TryGetValue(address.ToString(), out name);
}

internal sealed class FakeHopVendors : IHopVendorResolver
{
    public Dictionary<string, string> Vendors { get; } = [];

    public List<IPAddress> Requested { get; } = [];

    public string? GetVendor(IPAddress address)
    {
        lock (Requested)
        {
            Requested.Add(address);
        }

        return Vendors.TryGetValue(address.ToString(), out var v) ? v : null;
    }
}

using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using PacketWatch.Core.Classification;

namespace PacketWatch.Core.Nearby;

/// <summary>Configuration de l'interface routée, découplée de <see cref="NetworkInterface"/> pour les tests.</summary>
/// <param name="Name">Nom de l'interface.</param>
/// <param name="Indexes">Index IPv4 et IPv6 (filtre de la table des voisins).</param>
/// <param name="Gateways">Passerelles IPv4 / IPv6.</param>
/// <param name="Dns">Serveurs DNS.</param>
/// <param name="Dhcp">Serveurs DHCP (vide sous Linux).</param>
internal sealed record InterfaceConfig(
    string Name,
    IReadOnlyCollection<int> Indexes,
    IReadOnlyList<IPAddress> Gateways,
    IReadOnlyList<IPAddress> Dns,
    IReadOnlyList<IPAddress> Dhcp);

/// <summary>Un équipement de la table des voisins : toutes ses adresses regroupées par MAC.</summary>
/// <param name="Mac">Adresse MAC commune.</param>
/// <param name="Entries">Entrées triées par préférence (IPv4, IPv6 globale, unique locale, lien-local ; joignable d'abord).</param>
/// <param name="LastSeenAgo">Plus petite ancienneté connue.</param>
/// <param name="IsRouter">Une des entrées porte l'indicateur routeur (IPv6).</param>
internal sealed record NeighborDevice(PhysicalAddress Mac, IReadOnlyList<NeighborEntry> Entries, TimeSpan? LastSeenAgo, bool IsRouter)
{
    public NeighborEntry Primary => Entries[0];
}

/// <summary>Comparaison d'adresses par octets, sans la zone (<c>ScopeId</c> des fe80:: non renseigné par la table des voisins).</summary>
internal static class NearbyAddress
{
    public static IPAddress Normalize(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    public static bool Same(IPAddress a, IPAddress b)
    {
        a = Normalize(a);
        b = Normalize(b);
        if (a.AddressFamily != b.AddressFamily)
        {
            return false;
        }

        Span<byte> x = stackalloc byte[16];
        Span<byte> y = stackalloc byte[16];
        return a.TryWriteBytes(x, out var lx) && b.TryWriteBytes(y, out var ly) && x[..lx].SequenceEqual(y[..ly]);
    }

    /// <summary>Clé de dictionnaire : octets en hexadécimal (sans la zone).</summary>
    public static string Key(IPAddress address)
    {
        Span<byte> x = stackalloc byte[16];
        Normalize(address).TryWriteBytes(x, out var length);
        return Convert.ToHexString(x[..length]);
    }

    /// <summary>Adresse exploitable comme cible : ni non spécifiée, ni boucle locale, ni multicast/diffusion, ni site-local (fec0::, DNS fictifs de Windows).</summary>
    public static bool IsTestable(IPAddress address)
    {
        address = Normalize(address);
        if (IPAddress.IsLoopback(address))
        {
            return false;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return !address.Equals(IPAddress.IPv6Any) && !address.IsIPv6Multicast && !address.IsIPv6SiteLocal;
        }

        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        Span<byte> b = stackalloc byte[4];
        address.TryWriteBytes(b, out _);
        return b[0] is > 0 and < 224 && !b.SequenceEqual((ReadOnlySpan<byte>)[255, 255, 255, 255]);
    }
}

/// <summary>Regroupement des entrées de la table des voisins par MAC (lot 11 : une ligne par équipement).</summary>
internal static class NeighborGrouping
{
    public static IReadOnlyList<NeighborDevice> ByMac(IEnumerable<NeighborEntry> entries)
    {
        var groups = new Dictionary<string, List<NeighborEntry>>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var e in entries)
        {
            var key = Convert.ToHexString(e.Mac.GetAddressBytes());
            if (!groups.TryGetValue(key, out var list))
            {
                groups[key] = list = [];
                order.Add(key);
            }

            // Même adresse vue deux fois (plusieurs index) : la première suffit.
            if (!list.Any(x => NearbyAddress.Same(x.Address, e.Address)))
            {
                list.Add(e);
            }
        }

        var devices = new List<NeighborDevice>(order.Count);
        foreach (var key in order)
        {
            var list = groups[key];
            var sorted = list
                .OrderBy(e => AddressRank(e.Address))
                .ThenBy(e => StateRank(e.State))
                .ThenBy(e => e.Address.GetAddressBytes(), ByteComparer.Instance)
                .ToArray();
            TimeSpan? seen = null;
            foreach (var e in list)
            {
                if (e.LastReachableAgo is { } ago && (seen is null || ago < seen))
                {
                    seen = ago;
                }
            }

            devices.Add(new NeighborDevice(sorted[0].Mac, sorted, seen, list.Any(e => e.IsRouter)));
        }

        // Ordre stable et lisible : IPv4 croissantes, puis IPv6.
        return devices
            .OrderBy(d => AddressRank(d.Primary.Address))
            .ThenBy(d => d.Primary.Address.GetAddressBytes(), ByteComparer.Instance)
            .ToArray();
    }

    private static int AddressRank(IPAddress a)
    {
        a = NearbyAddress.Normalize(a);
        return a.AddressFamily == AddressFamily.InterNetwork ? 0
            : a.IsIPv6LinkLocal ? 3
            : a.IsIPv6UniqueLocal ? 2
            : 1;
    }

    private static int StateRank(NeighborState s) => s switch
    {
        NeighborState.Reachable => 0,
        NeighborState.Delay or NeighborState.Probe => 1,
        NeighborState.Stale => 2,
        _ => 3,
    };

    private sealed class ByteComparer : IComparer<byte[]>
    {
        public static ByteComparer Instance { get; } = new();

        public int Compare(byte[]? x, byte[]? y) => x.AsSpan().SequenceCompareTo(y);
    }
}

/// <summary>
/// Liste des cibles (§V2.4.1), logique pure : passerelles, DNS, DHCP, voisins (un par MAC) puis repères ;
/// rôles fusionnés quand plusieurs sources donnent la même IP ; voisin absorbé par la cible d'infrastructure de même MAC.
/// </summary>
internal static class NearbyTargetBuilder
{
    public static List<NearbyTarget> Build(
        InterfaceConfig? config,
        IReadOnlyList<NeighborEntry> neighbors,
        IReadOnlyList<IPAddress> landmarks,
        IMacVendorLookup vendors,
        ISignalClassifier classifier)
    {
        var items = new List<Item>();
        if (config is not null)
        {
            AddAll(items, config.Gateways, TargetRoles.Gateway);
            AddAll(items, config.Dns, TargetRoles.Dns);
            AddAll(items, config.Dhcp, TargetRoles.Dhcp);

            foreach (var item in items)
            {
                var match = neighbors.FirstOrDefault(n => NearbyAddress.Same(n.Address, item.Address));
                if (match is not null)
                {
                    item.Mac = match.Mac;
                    item.LastSeenAgo = match.LastReachableAgo;
                }
            }

            var infraMacs = items.Where(i => i.Mac is not null).Select(i => i.Mac!).ToArray();
            foreach (var device in NeighborGrouping.ByMac(neighbors))
            {
                if (infraMacs.Any(m => m.Equals(device.Mac)))
                {
                    continue;
                }

                var primary = device.Primary;
                var address = primary.Address;
                if (address.IsIPv6LinkLocal && address.ScopeId == 0 && primary.InterfaceIndex > 0)
                {
                    // Testable tel quel : la zone d'un fe80:: est l'index de l'interface.
                    address = new IPAddress(address.GetAddressBytes(), primary.InterfaceIndex);
                }

                var item = Add(items, address, TargetRoles.Neighbor);
                if (item is not null && item.Mac is null)
                {
                    item.Mac = device.Mac;
                    item.LastSeenAgo = device.LastSeenAgo;
                }
            }
        }

        AddAll(items, landmarks, TargetRoles.InternetLandmark);

        return items.Select(i => new NearbyTarget(
                i.Address,
                i.Roles,
                null,
                i.Mac,
                i.Mac is null ? MacVendor.Unknown : vendors.Lookup(i.Mac),
                i.LastSeenAgo,
                classifier.SelectProfile(i.Address)))
            .ToList();
    }

    private static void AddAll(List<Item> items, IEnumerable<IPAddress> addresses, TargetRoles role)
    {
        foreach (var a in addresses)
        {
            Add(items, a, role);
        }
    }

    private static Item? Add(List<Item> items, IPAddress? address, TargetRoles role)
    {
        if (address is null || !NearbyAddress.IsTestable(address))
        {
            return null;
        }

        var existing = items.FirstOrDefault(i => NearbyAddress.Same(i.Address, address));
        if (existing is not null)
        {
            existing.Roles |= role;
            return existing;
        }

        var item = new Item(NearbyAddress.Normalize(address), role);
        items.Add(item);
        return item;
    }

    private sealed class Item(IPAddress address, TargetRoles roles)
    {
        public IPAddress Address { get; } = address;
        public TargetRoles Roles { get; set; } = roles;
        public PhysicalAddress? Mac { get; set; }
        public TimeSpan? LastSeenAgo { get; set; }
    }
}

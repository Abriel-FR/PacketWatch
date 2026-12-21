using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace PacketWatch.Core.Nearby;

/// <summary>
/// Table des voisins (§V2.4.1) : <c>GetIpNetTable2</c> (iphlpapi, sans admin) sous Windows, <c>/proc/net/arp</c> sous Linux.
/// Filtre validé au lot 11 : états Reachable / Stale / Delay / Probe, MAC non nulle, hors multicast/diffusion.
/// Sans état, thread-safe, ne lève jamais d'exception.
/// </summary>
public sealed class NeighborTable : INeighborTable
{
    private readonly Func<IReadOnlyList<NeighborEntry>> _read;

    public NeighborTable()
        : this(ReadSystem)
    {
    }

    /// <summary>Tests : source substituée (entrées déjà filtrées).</summary>
    internal NeighborTable(Func<IReadOnlyList<NeighborEntry>> read) => _read = read;

    public IReadOnlyList<NeighborEntry> GetEntries(int? interfaceIndex = null)
    {
        try
        {
            var all = _read();
            return interfaceIndex is { } index ? all.Where(e => e.InterfaceIndex == index).ToArray() : all;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceError("PacketWatch : lecture de la table des voisins : {0}", ex);
            return [];
        }
    }

    private static IReadOnlyList<NeighborEntry> ReadSystem()
    {
        if (OperatingSystem.IsWindows())
        {
            return ReadWindows();
        }

        if (OperatingSystem.IsLinux())
        {
            string text;
            try
            {
                text = File.ReadAllText("/proc/net/arp");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return [];
            }

            return NeighborTableParser.ParseProcNetArp(text, LinuxInterfaceIndex);
        }

        return [];
    }

    private static IReadOnlyList<NeighborEntry> ReadWindows()
    {
        var code = Native.GetIpNetTable2(Native.AfUnspec, out var table);
        if (code != 0 || table == IntPtr.Zero)
        {
            return [];
        }

        try
        {
            var count = Marshal.ReadInt32(table);
            var row = new byte[NeighborTableParser.WindowsRowSize];
            var list = new List<NeighborEntry>(count);
            for (var i = 0; i < count; i++)
            {
                Marshal.Copy(table + NeighborTableParser.WindowsTableOffset + i * NeighborTableParser.WindowsRowSize, row, 0, row.Length);
                if (NeighborTableParser.ParseWindowsRow(row) is { } entry)
                {
                    list.Add(entry);
                }
            }

            return list;
        }
        finally
        {
            Native.FreeMibTable(table);
        }
    }

    private static int? LinuxInterfaceIndex(string name)
    {
        try
        {
            var nic = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.Name == name);
            return nic?.GetIPProperties().GetIPv4Properties()?.Index;
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }

    private static class Native
    {
        public const ushort AfUnspec = 0;

        [DllImport("iphlpapi.dll")]
        public static extern int GetIpNetTable2(ushort family, out IntPtr table);

        [DllImport("iphlpapi.dll")]
        public static extern void FreeMibTable(IntPtr memory);
    }
}

/// <summary>Analyse des lignes brutes de la table des voisins (testable sans système).</summary>
internal static class NeighborTableParser
{
    /// <summary><c>MIB_IPNET_ROW2</c> : 88 octets (mesuré au lot 11).</summary>
    public const int WindowsRowSize = 88;

    /// <summary>Première ligne de <c>MIB_IPNET_TABLE2</c> : après <c>NumEntries</c> et l'alignement.</summary>
    public const int WindowsTableOffset = 8;

    private const ushort AfInet = 2;
    private const ushort AfInet6 = 23;

    /// <summary>Linux <c>ATF_COM</c> : entrée complète (MAC connue).</summary>
    private const int AtfComplete = 0x02;

    /// <summary>
    /// <c>MIB_IPNET_ROW2</c> : SOCKADDR_INET @0 (28) · InterfaceIndex @28 · InterfaceLuid @32 · PhysicalAddress[32] @40 ·
    /// PhysicalAddressLength @72 · State @76 · Flags @80 (bit 0 routeur, bit 1 injoignable) · ReachabilityTime @84 (ms).
    /// </summary>
    /// <returns>L'entrée si elle passe le filtre, sinon <c>null</c>.</returns>
    public static NeighborEntry? ParseWindowsRow(ReadOnlySpan<byte> row)
    {
        if (row.Length < WindowsRowSize)
        {
            return null;
        }

        IPAddress address;
        var family = BinaryPrimitives.ReadUInt16LittleEndian(row);
        if (family == AfInet)
        {
            address = new IPAddress(row.Slice(4, 4));
        }
        else if (family == AfInet6)
        {
            // ScopeId non renseigné par GetIpNetTable2 (lot 11) : on garde les octets seuls, l'interface fait foi.
            address = new IPAddress(row.Slice(8, 16));
        }
        else
        {
            return null;
        }

        var interfaceIndex = BinaryPrimitives.ReadInt32LittleEndian(row[28..]);
        var macLength = BinaryPrimitives.ReadInt32LittleEndian(row[72..]);
        if (macLength is <= 0 or > 32)
        {
            return null;
        }

        var mac = row.Slice(40, macLength);
        var state = MapWindowsState(BinaryPrimitives.ReadInt32LittleEndian(row[76..]));
        var flags = row[80];
        var isRouter = (flags & 0x01) != 0;
        var isUnreachable = (flags & 0x02) != 0;
        var reach = BinaryPrimitives.ReadUInt32LittleEndian(row[84..]);

        if (state == NeighborState.Unknown || !IsKept(address, mac))
        {
            return null;
        }

        TimeSpan? ago = isUnreachable ? null : TimeSpan.FromMilliseconds(reach);
        return new NeighborEntry(address, new PhysicalAddress(mac.ToArray()), interfaceIndex, state, isRouter, ago);
    }

    /// <summary><c>NL_NEIGHBOR_STATE</c> : Probe 2, Delay 3, Stale 4, Reachable 5 retenus ; les autres → <see cref="NeighborState.Unknown"/> (écartés).</summary>
    public static NeighborState MapWindowsState(int state) => state switch
    {
        2 => NeighborState.Probe,
        3 => NeighborState.Delay,
        4 => NeighborState.Stale,
        5 => NeighborState.Reachable,
        _ => NeighborState.Unknown,
    };

    /// <summary>
    /// <c>/proc/net/arp</c> : « IP address  HW type  Flags  HW address  Mask  Device », en-tête ignoré.
    /// Entrées complètes seulement (<c>ATF_COM</c>) ; état inconnu (non exposé), pas d'indicateur routeur ni d'ancienneté.
    /// </summary>
    /// <param name="text">Contenu du fichier.</param>
    /// <param name="interfaceIndex">Index d'une interface d'après son nom ; <c>null</c> → -1.</param>
    public static IReadOnlyList<NeighborEntry> ParseProcNetArp(string text, Func<string, int?> interfaceIndex)
    {
        var list = new List<NeighborEntry>();
        var indexes = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var line in text.Split('\n').Skip(1))
        {
            var f = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (f.Length < 6
                || !IPAddress.TryParse(f[0], out var ip)
                || ip.AddressFamily != AddressFamily.InterNetwork
                || !TryParseHex(f[2], out var flags)
                || (flags & AtfComplete) == 0
                || !TryParseMac(f[3], out var mac)
                || !IsKept(ip, mac))
            {
                continue;
            }

            var device = f[5];
            if (!indexes.TryGetValue(device, out var index))
            {
                index = SafeIndex(interfaceIndex, device);
                indexes[device] = index;
            }

            list.Add(new NeighborEntry(ip, new PhysicalAddress(mac), index, NeighborState.Unknown, false, null));
        }

        return list;
    }

    /// <summary>MAC non nulle, unicast (bit 0x01 du premier octet à 0) ; adresse ni multicast, ni diffusion, ni non spécifiée.</summary>
    public static bool IsKept(IPAddress address, ReadOnlySpan<byte> mac)
    {
        if (mac.Length == 0 || !mac.ContainsAnyExcept((byte)0) || (mac[0] & 0x01) != 0)
        {
            return false;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return !address.IsIPv6Multicast && !address.Equals(IPAddress.IPv6Any);
        }

        Span<byte> b = stackalloc byte[4];
        address.TryWriteBytes(b, out _);
        return b[0] is > 0 and < 224 && !b.SequenceEqual((ReadOnlySpan<byte>)[255, 255, 255, 255]);
    }

    private static int SafeIndex(Func<string, int?> interfaceIndex, string device)
    {
        try
        {
            return interfaceIndex(device) ?? -1;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return -1;
        }
    }

    private static bool TryParseHex(string s, out int value)
    {
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            s = s[2..];
        }

        return int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryParseMac(string s, out byte[] mac)
    {
        var parts = s.Split(':', '-');
        mac = new byte[parts.Length];
        if (parts.Length is < 6 or > 20)
        {
            return false;
        }

        for (var i = 0; i < parts.Length; i++)
        {
            if (!byte.TryParse(parts[i], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out mac[i]))
            {
                return false;
            }
        }

        return true;
    }
}

using System.Diagnostics;
using System.Net.NetworkInformation;

namespace PacketWatch.Core.Nearby;

/// <summary>
/// Recherche du fabricant par préfixe MAC (§V2.4.1) dans la base embarquée (<see cref="MacVendorDatabaseFormat"/>),
/// chargée à la première utilisation. Base absente ou illisible → fabricant inconnu (jamais d'exception).
/// Adresse localement administrée (bit 0x02 du premier octet) → « adresse aléatoire possible », sans fabricant.
/// </summary>
public sealed class MacVendorLookup : IMacVendorLookup
{
    private readonly Lazy<(int[] Prefixes, int[] NameIndexes, string[] Names)> _db;

    /// <summary>Base embarquée dans <c>PacketWatch.Core</c> (générée par <c>tools/MacVendors/GenerateMacVendors.cs</c>).</summary>
    public MacVendorLookup()
        : this(() => typeof(MacVendorLookup).Assembly.GetManifestResourceStream(MacVendorDatabaseFormat.ResourceName))
    {
    }

    /// <summary>Source substituable (tests) : flux au format <see cref="MacVendorDatabaseFormat"/>, ou <c>null</c> si absent.</summary>
    public MacVendorLookup(Func<Stream?> open)
    {
        ArgumentNullException.ThrowIfNull(open);
        _db = new(() => Load(open), LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>Nombre d'entrées chargées (0 si la base est absente).</summary>
    public int Count => _db.Value.Prefixes.Length;

    public MacVendor Lookup(PhysicalAddress mac)
    {
        if (mac is null)
        {
            return MacVendor.Unknown;
        }

        return LookupBytes(mac.GetAddressBytes());
    }

    internal MacVendor LookupBytes(ReadOnlySpan<byte> mac)
    {
        if (mac.Length < 3)
        {
            return MacVendor.Unknown;
        }

        if (IsLocallyAdministered(mac))
        {
            return new MacVendor(null, true);
        }

        var db = _db.Value;
        var prefix = (mac[0] << 16) | (mac[1] << 8) | mac[2];
        var i = Array.BinarySearch(db.Prefixes, prefix);
        return i >= 0 ? new MacVendor(db.Names[db.NameIndexes[i]], false) : MacVendor.Unknown;
    }

    /// <summary>Bit « localement administré » (0x02 du premier octet) : adresse aléatoire possible.</summary>
    public static bool IsLocallyAdministered(ReadOnlySpan<byte> mac) => mac.Length > 0 && (mac[0] & 0x02) != 0;

    private static (int[], int[], string[]) Load(Func<Stream?> open)
    {
        try
        {
            using var stream = open();
            if (stream is null)
            {
                Trace.TraceWarning("PacketWatch : base des fabricants absente (lancer tools/MacVendors/GenerateMacVendors.cs).");
                return ([], [], []);
            }

            var watch = Stopwatch.StartNew();
            var db = MacVendorDatabaseFormat.Read(stream);
            Trace.TraceInformation("PacketWatch : base des fabricants chargée : {0} préfixes ({1} ms)", db.Prefixes.Length, watch.ElapsedMilliseconds);
            return db;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceError("PacketWatch : base des fabricants illisible : {0}", ex);
            return ([], [], []);
        }
    }
}

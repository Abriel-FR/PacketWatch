using System.IO.Compression;
using System.Text;

namespace PacketWatch.Core.Nearby;

/// <summary>
/// Format de la base des fabricants embarquée (§V2.4.1) : flux GZip contenant
/// <c>"PWMV"</c>, version (1 octet), noms (nombre puis chaînes <see cref="BinaryWriter.Write(string)"/>),
/// entrées triées par préfixe (nombre puis, pour chacune, préfixe sur 3 octets gros-boutiste et index du nom en entier 7 bits).
/// </summary>
/// <remarks>Public pour le script de génération <c>tools/MacVendors/GenerateMacVendors.cs</c> ; l'application n'utilise que <see cref="MacVendorLookup"/>.</remarks>
public static class MacVendorDatabaseFormat
{
    /// <summary>Nom logique de la ressource embarquée dans <c>PacketWatch.Core</c>.</summary>
    public const string ResourceName = "PacketWatch.Core.mac-vendors.bin.gz";

    private static ReadOnlySpan<byte> Magic => "PWMV"u8;
    private const byte Version = 1;

    /// <summary>
    /// Écrit la base. Les préfixes (24 bits, ex. <c>0x001A2B</c>) en double gardent le premier nom ;
    /// les noms identiques sont stockés une seule fois.
    /// </summary>
    /// <returns>Nombre d'entrées écrites.</returns>
    public static int Write(Stream output, IEnumerable<KeyValuePair<int, string>> entries)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(entries);

        var byPrefix = new SortedDictionary<int, string>();
        foreach (var (prefix, name) in entries)
        {
            var clean = name?.Trim();
            if (prefix is < 0 or > 0xFFFFFF || string.IsNullOrEmpty(clean))
            {
                continue;
            }

            byPrefix.TryAdd(prefix, clean);
        }

        var names = new List<string>();
        var nameIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var name in byPrefix.Values)
        {
            if (!nameIndex.ContainsKey(name))
            {
                nameIndex[name] = names.Count;
                names.Add(name);
            }
        }

        using var gz = new GZipStream(output, CompressionLevel.SmallestSize, leaveOpen: true);
        using var w = new BinaryWriter(gz, Encoding.UTF8, leaveOpen: true);
        w.Write(Magic);
        w.Write(Version);
        w.Write(names.Count);
        foreach (var name in names)
        {
            w.Write(name);
        }

        w.Write(byPrefix.Count);
        foreach (var (prefix, name) in byPrefix)
        {
            w.Write((byte)(prefix >> 16));
            w.Write((byte)(prefix >> 8));
            w.Write((byte)prefix);
            w.Write7BitEncodedInt(nameIndex[name]);
        }

        return byPrefix.Count;
    }

    /// <summary>Lit une base écrite par <see cref="Write"/>. Lève <see cref="InvalidDataException"/> si le format est invalide.</summary>
    internal static (int[] Prefixes, int[] NameIndexes, string[] Names) Read(Stream input)
    {
        using var gz = new GZipStream(input, CompressionMode.Decompress, leaveOpen: true);
        using var r = new BinaryReader(gz, Encoding.UTF8, leaveOpen: true);

        Span<byte> magic = stackalloc byte[4];
        r.BaseStream.ReadExactly(magic);
        if (!magic.SequenceEqual(Magic) || r.ReadByte() != Version)
        {
            throw new InvalidDataException("Base des fabricants : en-tête inconnu.");
        }

        var nameCount = r.ReadInt32();
        if (nameCount is < 0 or > 1_000_000)
        {
            throw new InvalidDataException("Base des fabricants : nombre de noms invalide.");
        }

        var names = new string[nameCount];
        for (var i = 0; i < nameCount; i++)
        {
            names[i] = r.ReadString();
        }

        var count = r.ReadInt32();
        if (count is < 0 or > 0x1000000)
        {
            throw new InvalidDataException("Base des fabricants : nombre d'entrées invalide.");
        }

        var prefixes = new int[count];
        var indexes = new int[count];
        var previous = -1;
        for (var i = 0; i < count; i++)
        {
            var prefix = (r.ReadByte() << 16) | (r.ReadByte() << 8) | r.ReadByte();
            var index = r.Read7BitEncodedInt();
            if (prefix <= previous || index < 0 || index >= nameCount)
            {
                throw new InvalidDataException("Base des fabricants : entrée invalide.");
            }

            prefixes[i] = prefix;
            indexes[i] = index;
            previous = prefix;
        }

        return (prefixes, indexes, names);
    }
}

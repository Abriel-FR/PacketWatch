using System.Buffers.Binary;
using System.Text;

namespace PacketWatch.Core.Discovery;

/// <summary>Nom DNS gardé en étiquettes : un nom d'appareil peut contenir des points et des espaces.</summary>
internal sealed record DnsName(IReadOnlyList<string> Labels)
{
    /// <summary>Clé de comparaison, sans tenir compte de la casse.</summary>
    public string Key { get; } = string.Join('\u001f', Labels).ToLowerInvariant();

    public static DnsName Parse(string dotted) => new(dotted.Split('.'));

    /// <summary>Service sans le nom d'instance : <c>Bureau._ipp._tcp.local</c> → <c>_ipp._tcp</c> ; <c>null</c> si la forme diffère.</summary>
    public string? ServiceType =>
        Labels.Count == 4 && Labels[1].StartsWith('_') ? $"{Labels[1]}.{Labels[2]}".ToLowerInvariant() : null;
}

internal enum DnsRecordType : ushort
{
    A = 1,
    Ptr = 12,
    Txt = 16,
    Srv = 33,
}

/// <param name="Name">Nom de l'enregistrement.</param>
/// <param name="Type">Type ; les autres types sont ignorés à la lecture.</param>
/// <param name="Target">Nom visé (PTR, SRV).</param>
/// <param name="Data">Octets bruts (A, TXT).</param>
internal sealed record DnsRecord(DnsName Name, DnsRecordType Type, DnsName? Target, byte[] Data);

/// <summary>Écriture d'une question mDNS et lecture des réponses (RFC 1035, RFC 6762), sans dépendance au réseau.</summary>
internal static class DnsMessage
{
    private const int HeaderSize = 12;
    private const int MaxNameLength = 255;

    /// <summary>Question PTR pour chaque service (<c>_ipp._tcp</c>), dans un seul paquet.</summary>
    public static byte[] PtrQuery(IReadOnlyCollection<string> services)
    {
        using var stream = new MemoryStream();
        Span<byte> header = stackalloc byte[HeaderSize];
        header.Clear();
        BinaryPrimitives.WriteUInt16BigEndian(header[4..], (ushort)services.Count);
        stream.Write(header);
        foreach (var service in services)
        {
            foreach (var label in $"{service}.local".Split('.'))
            {
                stream.WriteByte((byte)label.Length);
                stream.Write(Encoding.ASCII.GetBytes(label));
            }

            stream.Write([0, 0, (byte)DnsRecordType.Ptr, 0, 1]);   // fin du nom, type PTR, classe IN
        }

        return stream.ToArray();
    }

    /// <summary>Enregistrements utiles d'une réponse ; liste vide si le paquet n'est pas une réponse DNS lisible.</summary>
    public static IReadOnlyList<DnsRecord> ParseResponse(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < HeaderSize || (packet[2] & 0x80) == 0) return [];
        var questions = BinaryPrimitives.ReadUInt16BigEndian(packet[4..]);
        var records = BinaryPrimitives.ReadUInt16BigEndian(packet[6..])
                      + BinaryPrimitives.ReadUInt16BigEndian(packet[8..])
                      + BinaryPrimitives.ReadUInt16BigEndian(packet[10..]);
        var offset = HeaderSize;
        for (var i = 0; i < questions; i++)
        {
            if (ReadName(packet, ref offset) is null || offset + 4 > packet.Length) return [];
            offset += 4;
        }

        // Un paquet coupé garde ce qui a été lu avant la coupure.
        var list = new List<DnsRecord>();
        for (var i = 0; i < records; i++)
        {
            if (ReadName(packet, ref offset) is not { } name || offset + 10 > packet.Length) break;
            var type = (DnsRecordType)BinaryPrimitives.ReadUInt16BigEndian(packet[offset..]);
            var length = BinaryPrimitives.ReadUInt16BigEndian(packet[(offset + 8)..]);
            offset += 10;
            if (offset + length > packet.Length) break;
            var data = offset;
            offset += length;
            switch (type)
            {
                case DnsRecordType.A when length == 4:
                case DnsRecordType.Txt:
                    list.Add(new DnsRecord(name, type, null, packet.Slice(data, length).ToArray()));
                    break;
                case DnsRecordType.Ptr when ReadName(packet, ref data) is { } target:
                    list.Add(new DnsRecord(name, type, target, []));
                    break;
                case DnsRecordType.Srv when length > 6:
                    data += 6;   // priorité, poids, port
                    if (ReadName(packet, ref data) is { } host) list.Add(new DnsRecord(name, type, host, []));
                    break;
            }
        }

        return list;
    }

    /// <summary>Couples <c>clé=valeur</c> d'un enregistrement TXT (clés sans casse, la première gagne).</summary>
    public static IReadOnlyDictionary<string, string> ParseText(ReadOnlySpan<byte> data)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (data.Length > 0)
        {
            var length = data[0];
            if (length >= data.Length) break;
            var entry = Encoding.UTF8.GetString(data.Slice(1, length));
            data = data[(length + 1)..];
            var equal = entry.IndexOf('=');
            if (equal > 0) values.TryAdd(entry[..equal], entry[(equal + 1)..]);
        }

        return values;
    }

    /// <summary>Lit un nom, compression comprise ; <c>null</c> si le paquet est mal formé.</summary>
    private static DnsName? ReadName(ReadOnlySpan<byte> packet, ref int offset)
    {
        var labels = new List<string>();
        var position = offset;
        var hasJumped = false;
        var total = 0;
        while (true)
        {
            if (position >= packet.Length) return null;
            var length = packet[position];
            if ((length & 0xC0) == 0xC0)
            {
                if (position + 1 >= packet.Length) return null;
                var target = (length & 0x3F) << 8 | packet[position + 1];
                if (!hasJumped) offset = position + 2;
                hasJumped = true;
                if (target >= position) return null;   // un renvoi va toujours en arrière : pas de boucle possible
                position = target;
                continue;
            }

            if (length > 63) return null;
            position++;
            if (length == 0)
            {
                if (!hasJumped) offset = position;
                return new DnsName(labels);
            }

            total += length + 1;
            if (total > MaxNameLength || position + length > packet.Length) return null;
            labels.Add(Encoding.UTF8.GetString(packet.Slice(position, length)));
            position += length;
        }
    }
}

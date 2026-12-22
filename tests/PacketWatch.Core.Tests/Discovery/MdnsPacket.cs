using System.Buffers.Binary;
using System.Net;
using System.Text;

namespace PacketWatch.Core.Tests.Discovery;

/// <summary>Réponse mDNS construite octet par octet, sans passer par le code testé.</summary>
internal sealed class MdnsPacket
{
    private readonly List<byte> _records = [];
    private ushort _count;

    public static MdnsPacket Service(string service, string instance, IPAddress? address, params string[] text)
    {
        string[] type = [.. service.Split('.'), "local"];
        string[] name = [instance, .. type];
        var packet = new MdnsPacket().Add(type, 12, Name(name)).Add(name, 16, Text(text));
        if (address is null) return packet;
        string[] host = ["appareil", "local"];
        return packet.Add(name, 33, [0, 0, 0, 0, 0x02, 0x77, .. Name(host)]).Add(host, 1, address.GetAddressBytes());
    }

    public MdnsPacket Add(string[] name, ushort type, byte[] data)
    {
        _records.AddRange(Name(name));
        var fixedPart = new byte[10];
        BinaryPrimitives.WriteUInt16BigEndian(fixedPart, type);
        fixedPart[3] = 1;
        BinaryPrimitives.WriteUInt16BigEndian(fixedPart.AsSpan(8), (ushort)data.Length);
        _records.AddRange(fixedPart);
        _records.AddRange(data);
        _count++;
        return this;
    }

    public byte[] ToArray() => [0, 0, 0x84, 0, 0, 0, (byte)(_count >> 8), (byte)_count, 0, 0, 0, 0, .. _records];

    private static byte[] Name(string[] labels) =>
        [.. labels.SelectMany(l => (byte[])[(byte)Encoding.UTF8.GetByteCount(l), .. Encoding.UTF8.GetBytes(l)]), 0];

    private static byte[] Text(string[] entries) =>
        entries.Length == 0 ? [0] : [.. entries.SelectMany(e => (byte[])[(byte)Encoding.UTF8.GetByteCount(e), .. Encoding.UTF8.GetBytes(e)])];
}

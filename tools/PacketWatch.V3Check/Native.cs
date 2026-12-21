using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace PacketWatch.V3Check;

/// <summary>
/// ICMP natif de Windows (iphlpapi.dll), sans droits administrateur : <c>IcmpSendEcho2Ex</c> (IPv4) et
/// <c>Icmp6SendEcho2</c> (IPv6) acceptent une adresse source, ce que <c>System.Net.NetworkInformation.Ping</c> ne permet pas.
/// Appels synchrones (ni événement ni APC) : à lancer sur le pool de threads.
/// </summary>
internal static class Icmp
{
    private const string Dll = "iphlpapi.dll";

    /// <summary>Taille du tampon de réponse : une réponse + charge utile + 8 octets d'erreur ICMP, très largement.</summary>
    public const int ReplyBufferSize = 8192;

    [StructLayout(LayoutKind.Sequential)]
    public struct IpOptionInformation
    {
        public byte Ttl;
        public byte Tos;
        public byte Flags;
        public byte OptionsSize;
        public IntPtr OptionsData;
    }

    /// <summary>sockaddr_in6 (28 octets).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct SockaddrIn6
    {
        public short Family;
        public ushort Port;
        public uint FlowInfo;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] Address;
        public uint ScopeId;

        public static SockaddrIn6 From(IPAddress? address) => new()
        {
            Family = (short)AddressFamily.InterNetworkV6,
            Address = (address ?? IPAddress.IPv6Any).GetAddressBytes(),
            ScopeId = address is null ? 0 : (uint)address.ScopeId,
        };
    }

    /// <summary>IPV6_ADDRESS_EX (pshpack1 : 26 octets).</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct Ipv6AddressEx
    {
        public ushort Port;
        public uint FlowInfo;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] Address;
        public uint ScopeId;
    }

    /// <summary>ICMPV6_ECHO_REPLY : même disposition que l'interop de .NET (Status au décalage 28).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Icmp6EchoReply
    {
        public Ipv6AddressEx Address;
        public uint Status;
        public uint RoundTripTime;
    }

    [DllImport(Dll, SetLastError = true)]
    public static extern IntPtr IcmpCreateFile();

    [DllImport(Dll, SetLastError = true)]
    public static extern IntPtr Icmp6CreateFile();

    [DllImport(Dll, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IcmpCloseHandle(IntPtr handle);

    [DllImport(Dll, SetLastError = true)]
    public static extern uint IcmpSendEcho2Ex(
        IntPtr handle, IntPtr evt, IntPtr apcRoutine, IntPtr apcContext,
        uint sourceAddress, uint destinationAddress,
        byte[] requestData, ushort requestSize, ref IpOptionInformation requestOptions,
        IntPtr replyBuffer, uint replySize, uint timeout);

    [DllImport(Dll, SetLastError = true)]
    public static extern uint Icmp6SendEcho2(
        IntPtr handle, IntPtr evt, IntPtr apcRoutine, IntPtr apcContext,
        ref SockaddrIn6 sourceAddress, ref SockaddrIn6 destinationAddress,
        byte[] requestData, ushort requestSize, ref IpOptionInformation requestOptions,
        IntPtr replyBuffer, uint replySize, uint timeout);

    /// <summary>Adresse IPv4 telle que l'attend l'API (octets dans l'ordre du réseau).</summary>
    public static uint ToIpAddr(IPAddress? address) =>
        address is null ? 0u : BitConverter.ToUInt32(address.GetAddressBytes(), 0);

    /// <summary>Codes IP_STATUS (ipexport.h) et quelques erreurs Win32 courantes.</summary>
    public static string StatusName(uint code) => code switch
    {
        0 => "IP_SUCCESS",
        11001 => "IP_BUF_TOO_SMALL",
        11002 => "IP_DEST_NET_UNREACHABLE",
        11003 => "IP_DEST_HOST_UNREACHABLE",
        11004 => "IP_DEST_PROT_UNREACHABLE",
        11005 => "IP_DEST_PORT_UNREACHABLE",
        11006 => "IP_NO_RESOURCES",
        11007 => "IP_BAD_OPTION",
        11008 => "IP_HW_ERROR",
        11009 => "IP_PACKET_TOO_BIG",
        11010 => "IP_REQ_TIMED_OUT",
        11011 => "IP_BAD_REQ",
        11012 => "IP_BAD_ROUTE",
        11013 => "IP_TTL_EXPIRED_TRANSIT",
        11014 => "IP_TTL_EXPIRED_REASSEM",
        11015 => "IP_PARAM_PROBLEM",
        11016 => "IP_SOURCE_QUENCH",
        11018 => "IP_BAD_DESTINATION",
        11040 => "IP_DEST_UNREACHABLE",
        11041 => "IP_TIME_EXCEEDED",
        11042 => "IP_BAD_HEADER",
        11043 => "IP_UNRECOGNIZED_NEXT_HEADER",
        11044 => "IP_ICMP_ERROR",
        11045 => "IP_DEST_SCOPE_MISMATCH",
        11050 => "IP_GENERAL_FAILURE",
        5 => "ERROR_ACCESS_DENIED",
        87 => "ERROR_INVALID_PARAMETER",
        1231 => "ERROR_NETWORK_UNREACHABLE",
        1232 => "ERROR_HOST_UNREACHABLE",
        1214 => "ERROR_INVALID_NETNAME",
        _ => "?",
    } + $" ({code})";

    /// <summary>Équivalent <see cref="System.Net.NetworkInformation.IPStatus"/> le plus proche (comparaison avec .NET).</summary>
    public static string Short(uint code) => code switch
    {
        0 => "Success",
        11010 => "TimedOut",
        11013 or 11041 => "TtlExpired",
        11002 => "DestinationNetworkUnreachable",
        11003 or 11040 => "DestinationHostUnreachable",
        11050 => "GeneralFailure",
        _ => StatusName(code),
    };
}

/// <summary>Table ARP : <c>SendARP</c> (sans admin) pour la MAC de la passerelle IPv4.</summary>
internal static class Arp
{
    [DllImport("iphlpapi.dll")]
    private static extern int SendARP(uint destIp, uint srcIp, byte[] macAddr, ref int physicalAddrLen);

    /// <summary>MAC de <paramref name="target"/> ; Windows : SendARP, Linux : /proc/net/arp ; <c>null</c> si inconnue.</summary>
    public static string? Lookup(IPAddress target, IPAddress? source)
    {
        if (target.AddressFamily != AddressFamily.InterNetwork)
        {
            return null;
        }

        try
        {
            if (OperatingSystem.IsWindows())
            {
                var mac = new byte[6];
                var len = mac.Length;
                var code = SendARP(Icmp.ToIpAddr(target), Icmp.ToIpAddr(source), mac, ref len);
                return code == 0 && len > 0 ? Output.Mac(mac[..len]) : $"(SendARP {code})";
            }

            if (File.Exists("/proc/net/arp"))
            {
                foreach (var line in File.ReadLines("/proc/net/arp").Skip(1))
                {
                    var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 4 && parts[0] == target.ToString())
                    {
                        return parts[3].ToUpperInvariant();
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException)
        {
            return $"({ex.GetType().Name})";
        }

        return null;
    }
}

/// <summary>wlanapi.dll : réseau connecté (<c>current_connection</c>), RSSI et canal, sans balayage.</summary>
internal static class Wlan
{
    private const string Dll = "wlanapi.dll";

    private const uint ClientVersion = 2;
    private const int OpcodeCurrentConnection = 7;
    private const int OpcodeChannelNumber = 8;
    private const int OpcodeRssi = 0x10000102;
    private const int InterfaceInfoSize = 532;
    private const int ConnectionAttributesSize = 604;

    [DllImport(Dll)]
    private static extern uint WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiatedVersion, out IntPtr clientHandle);

    [DllImport(Dll)]
    private static extern uint WlanCloseHandle(IntPtr clientHandle, IntPtr reserved);

    [DllImport(Dll)]
    private static extern uint WlanEnumInterfaces(IntPtr clientHandle, IntPtr reserved, out IntPtr interfaceList);

    [DllImport(Dll)]
    private static extern uint WlanQueryInterface(IntPtr clientHandle, ref Guid interfaceGuid, int opCode, IntPtr reserved,
        out uint dataSize, out IntPtr data, IntPtr opcodeValueType);

    [DllImport(Dll)]
    private static extern void WlanFreeMemory(IntPtr memory);

    /// <summary>État Wi-Fi d'une carte, tel que relevé toutes les 5 s par le futur <c>HostMonitor</c>.</summary>
    /// <param name="Guid">GUID de l'interface (= <c>NetworkInterface.Id</c> sous Windows).</param>
    /// <param name="Description">Description de la carte.</param>
    /// <param name="State">État WLAN (connected, disconnected…).</param>
    /// <param name="Ssid">SSID connecté ; <c>null</c> sans connexion.</param>
    /// <param name="Bssid">BSSID du point d'accès.</param>
    /// <param name="Quality">Qualité 0–100 rendue par l'API.</param>
    /// <param name="Rssi">RSSI en dBm (opcode 0x10000102) ; <c>null</c> si refusé.</param>
    /// <param name="Channel">Canal ; <c>null</c> si refusé.</param>
    /// <param name="RxRateKbps">Débit de réception annoncé.</param>
    /// <param name="TxRateKbps">Débit d'émission annoncé.</param>
    /// <param name="Error">Code de <c>current_connection</c> si différent de 0 (5 = localisation refusée).</param>
    public sealed record Connection(Guid Guid, string Description, string State, string? Ssid, string? Bssid, int? Quality,
        int? Rssi, int? Channel, int? RxRateKbps, int? TxRateKbps, uint Error);

    private static readonly string[] States =
        ["not_ready", "connected", "ad_hoc", "disconnecting", "disconnected", "associating", "discovering", "authenticating"];

    /// <summary>Toutes les cartes Wi-Fi ; liste vide hors Windows ou sans service ; jamais d'exception.</summary>
    public static IReadOnlyList<Connection> Query(out string? failure)
    {
        failure = null;
        var result = new List<Connection>();
        if (!OperatingSystem.IsWindows())
        {
            failure = "non Windows";
            return result;
        }

        IntPtr handle;
        try
        {
            var code = WlanOpenHandle(ClientVersion, IntPtr.Zero, out _, out handle);
            if (code != 0)
            {
                failure = code == 1062 ? "service WLAN arrêté (1062)" : $"WlanOpenHandle {code}";
                return result;
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            failure = "wlanapi.dll absente";
            return result;
        }

        try
        {
            if (WlanEnumInterfaces(handle, IntPtr.Zero, out var list) != 0)
            {
                failure = "WlanEnumInterfaces en échec";
                return result;
            }

            try
            {
                var count = Marshal.ReadInt32(list);
                for (var i = 0; i < count; i++)
                {
                    var p = list + 8 + i * InterfaceInfoSize;
                    var bytes = new byte[16];
                    Marshal.Copy(p, bytes, 0, 16);
                    var guid = new Guid(bytes);
                    var description = Marshal.PtrToStringUni(p + 16, 256).TrimEnd('\0');
                    var state = Marshal.ReadInt32(p + 16 + 512);
                    result.Add(QueryOne(handle, guid, description, state));
                }
            }
            finally
            {
                WlanFreeMemory(list);
            }
        }
        finally
        {
            WlanCloseHandle(handle, IntPtr.Zero);
        }

        return result;
    }

    private static Connection QueryOne(IntPtr h, Guid guid, string description, int state)
    {
        var stateName = state >= 0 && state < States.Length ? States[state] : state.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string? ssid = null, bssid = null;
        int? quality = null, rx = null, tx = null;
        var code = WlanQueryInterface(h, ref guid, OpcodeCurrentConnection, IntPtr.Zero, out var size, out var data, IntPtr.Zero);
        if (code == 0)
        {
            try
            {
                if (size >= ConnectionAttributesSize)
                {
                    var a = new byte[ConnectionAttributesSize];
                    Marshal.Copy(data, a, 0, a.Length);
                    var len = Math.Clamp(BitConverter.ToInt32(a, 520), 0, 32);
                    ssid = Encoding.UTF8.GetString(a, 524, len);
                    bssid = Output.Mac(a.AsSpan(560, 6).ToArray());
                    quality = BitConverter.ToInt32(a, 576);
                    rx = BitConverter.ToInt32(a, 580);
                    tx = BitConverter.ToInt32(a, 584);
                }
            }
            finally
            {
                WlanFreeMemory(data);
            }
        }

        return new Connection(guid, description, stateName, ssid, bssid, quality,
            QueryInt(h, guid, OpcodeRssi), QueryInt(h, guid, OpcodeChannelNumber), rx, tx, code);
    }

    private static int? QueryInt(IntPtr h, Guid guid, int opcode)
    {
        if (WlanQueryInterface(h, ref guid, opcode, IntPtr.Zero, out var size, out var data, IntPtr.Zero) != 0)
        {
            return null;
        }

        try
        {
            return size >= 4 ? Marshal.ReadInt32(data) : null;
        }
        finally
        {
            WlanFreeMemory(data);
        }
    }
}

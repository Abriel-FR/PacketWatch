using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace PacketWatch.Core.Probing;

/// <summary>
/// Réponse brute d'un envoi ICMP natif, avant traduction (lot 25).
/// </summary>
/// <param name="ReturnValue">Valeur rendue par l'API : nombre de réponses, 0 en cas d'échec.</param>
/// <param name="LastError"><c>GetLastError</c> si <paramref name="ReturnValue"/> vaut 0 : &lt; 11000 = erreur Win32 (pas de réponse lisible),
/// ≥ 11000 = <c>IP_STATUS</c> ; 0 sinon.</param>
/// <param name="Status"><c>IP_STATUS</c> lu dans le tampon de réponse (0 si illisible).</param>
/// <param name="RoundTripMs">RTT rendu par l'API (0 sur les <c>TtlExpired</c>, mesure du lot 24).</param>
/// <param name="From">Répondant ; <c>null</c> si absent ou adresse nulle.</param>
/// <param name="ElapsedMs">Durée de l'appel mesurée au <see cref="Stopwatch"/>.</param>
internal readonly record struct NativeEchoReply(uint ReturnValue, uint LastError, uint Status, uint RoundTripMs, IPAddress? From, double ElapsedMs)
{
    /// <summary>Durée de vie restante de la réponse (IPv4) ; <c>null</c> en IPv6, où Windows ne la donne pas.</summary>
    public byte? ReplyTtl { get; init; }

    /// <summary>Code réservé : handle ICMP impossible à ouvrir ou appel natif en échec inattendu.</summary>
    public const uint ApiFailure = uint.MaxValue;

    public static NativeEchoReply Failed { get; } = new(0, ApiFailure, 0, 0, null, 0);
}

/// <summary>Handle ICMP natif d'une famille : un envoi synchrone à la fois (lot 25).</summary>
internal interface IIcmpHandle : IDisposable
{
    /// <summary>Envoi synchrone (bloquant jusqu'à la réponse ou au délai). Ne lève jamais d'exception.</summary>
    NativeEchoReply Send(IPAddress? source, IPAddress target, byte[] payload, byte ttl, int timeoutMs);
}

/// <summary>Accès à l'API ICMP de Windows, substituable par un faux en test (lot 25).</summary>
internal interface IIcmpApi
{
    /// <summary>Ouvre un handle de la famille demandée ; <c>null</c> si impossible (hors Windows, dll absente…).</summary>
    IIcmpHandle? Open(AddressFamily family);
}

/// <summary>
/// ICMP natif de Windows (iphlpapi.dll), sans droits administrateur : <c>IcmpSendEcho2Ex</c> (IPv4) et <c>Icmp6SendEcho2</c> (IPv6)
/// acceptent une adresse source. Modèle validé au lot 24 (<c>tools/PacketWatch.V3Check</c>) : appels synchrones, sans événement
/// ni APC ; tampon de réponse lu avec la disposition de l'interop .NET (<c>ICMP_ECHO_REPLY</c> : adresse 0, statut 4, RTT 8 ;
/// <c>ICMPV6_ECHO_REPLY</c> : <c>IPV6_ADDRESS_EX</c> empaqueté 26 octets, statut 28, RTT 32).
/// </summary>
/// <remarks>Requête, adresses et réponse en mémoire non managée (copies explicites) : aucun marshalling de tableau, aucun épinglage.</remarks>
internal sealed class WindowsIcmpApi : IIcmpApi
{
    private const string Dll = "iphlpapi.dll";

    /// <summary>Taille minimale du tampon de réponse (réponse + charge utile + 8 octets d'erreur ICMP, très largement).</summary>
    internal const int MinReplyBufferSize = 8192;

    private const int SockaddrIn6Size = 28;

    private static readonly byte[] ZeroHead = new byte[64];

    public static WindowsIcmpApi Instance { get; } = new();

    public IIcmpHandle? Open(AddressFamily family)
    {
        if (!OperatingSystem.IsWindows() || family is not (AddressFamily.InterNetwork or AddressFamily.InterNetworkV6))
        {
            return null;
        }

        try
        {
            var handle = family == AddressFamily.InterNetworkV6 ? Icmp6CreateFile() : IcmpCreateFile();
            if (handle == IntPtr.Zero || handle == new IntPtr(-1))
            {
                Trace.TraceError($"PacketWatch ICMP natif : création du handle {family} impossible ({Marshal.GetLastPInvokeError()}).");
                return null;
            }

            return new Handle(handle, family);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException)
        {
            Trace.TraceError($"PacketWatch ICMP natif : {ex.GetType().Name}");
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IpOptionInformation
    {
        public byte Ttl;
        public byte Tos;
        public byte Flags;
        public byte OptionsSize;
        public IntPtr OptionsData;
    }

    [DllImport(Dll, SetLastError = true)]
    private static extern IntPtr IcmpCreateFile();

    [DllImport(Dll, SetLastError = true)]
    private static extern IntPtr Icmp6CreateFile();

    [DllImport(Dll, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IcmpCloseHandle(IntPtr handle);

    [DllImport(Dll, SetLastError = true)]
    private static extern uint IcmpSendEcho2Ex(
        IntPtr handle, IntPtr evt, IntPtr apcRoutine, IntPtr apcContext,
        uint sourceAddress, uint destinationAddress,
        IntPtr requestData, ushort requestSize, ref IpOptionInformation requestOptions,
        IntPtr replyBuffer, uint replySize, uint timeout);

    [DllImport(Dll, SetLastError = true)]
    private static extern uint Icmp6SendEcho2(
        IntPtr handle, IntPtr evt, IntPtr apcRoutine, IntPtr apcContext,
        IntPtr sourceAddress, IntPtr destinationAddress,
        IntPtr requestData, ushort requestSize, ref IpOptionInformation requestOptions,
        IntPtr replyBuffer, uint replySize, uint timeout);

    /// <summary>Adresse IPv4 telle que l'attend l'API (octets dans l'ordre du réseau) ; 0 = choix du système.</summary>
    internal static uint ToIpAddr(IPAddress? address) =>
        address is null || address.AddressFamily != AddressFamily.InterNetwork ? 0u : BitConverter.ToUInt32(address.GetAddressBytes(), 0);

    /// <summary>Écrit un <c>sockaddr_in6</c> (28 octets) ; <c>null</c> = <c>::</c> (choix du système).</summary>
    internal static void WriteSockaddrIn6(Span<byte> destination, IPAddress? address)
    {
        destination[..SockaddrIn6Size].Clear();
        BitConverter.TryWriteBytes(destination, (short)AddressFamily.InterNetworkV6);
        if (address is null || address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return;
        }

        address.TryWriteBytes(destination.Slice(8, 16), out _);
        BitConverter.TryWriteBytes(destination.Slice(24, 4), (uint)address.ScopeId);
    }

    /// <summary>Lit une réponse IPv6 (disposition de l'interop .NET, validée au lot 24).</summary>
    internal static (uint Status, uint Rtt, IPAddress? From) ReadIpv6Reply(ReadOnlySpan<byte> reply)
    {
        var bytes = reply.Slice(6, 16).ToArray();
        var scope = BitConverter.ToUInt32(reply.Slice(22, 4));
        var from = new IPAddress(bytes, scope);
        return (BitConverter.ToUInt32(reply.Slice(28, 4)), BitConverter.ToUInt32(reply.Slice(32, 4)), from);
    }

    /// <summary>Lit une réponse IPv4 (<c>ICMP_ECHO_REPLY</c>).</summary>
    internal static (uint Status, uint Rtt, IPAddress? From) ReadIpv4Reply(ReadOnlySpan<byte> reply) =>
        (BitConverter.ToUInt32(reply.Slice(4, 4)), BitConverter.ToUInt32(reply.Slice(8, 4)), new IPAddress(reply[..4]));

    private sealed class Handle : IIcmpHandle
    {
        private readonly IntPtr _handle;
        private readonly AddressFamily _family;
        private readonly IntPtr _addresses = Marshal.AllocHGlobal(2 * SockaddrIn6Size);
        private IntPtr _request;
        private byte[]? _requestPayload;
        private IntPtr _reply;
        private int _replySize;
        private int _disposed;

        public Handle(IntPtr handle, AddressFamily family)
        {
            _handle = handle;
            _family = family;
        }

        public NativeEchoReply Send(IPAddress? source, IPAddress target, byte[] payload, byte ttl, int timeoutMs)
        {
            try
            {
                Prepare(payload);
                var options = new IpOptionInformation { Ttl = ttl };
                var sw = Stopwatch.StartNew();
                uint replies;
                if (_family == AddressFamily.InterNetworkV6)
                {
                    var span = new byte[2 * SockaddrIn6Size];
                    WriteSockaddrIn6(span.AsSpan(0, SockaddrIn6Size), source);
                    WriteSockaddrIn6(span.AsSpan(SockaddrIn6Size), target);
                    Marshal.Copy(span, 0, _addresses, span.Length);

                    replies = Icmp6SendEcho2(_handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, _addresses, _addresses + SockaddrIn6Size,
                        _request, (ushort)payload.Length, ref options, _reply, (uint)_replySize, (uint)timeoutMs);
                }
                else
                {
                    replies = IcmpSendEcho2Ex(_handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, ToIpAddr(source), ToIpAddr(target),
                        _request, (ushort)payload.Length, ref options, _reply, (uint)_replySize, (uint)timeoutMs);
                }

                var lastError = replies == 0 ? (uint)Marshal.GetLastPInvokeError() : 0u;
                var elapsed = sw.Elapsed.TotalMilliseconds;
                if (replies == 0 && lastError < 11000)
                {
                    return new NativeEchoReply(0, lastError, 0, 0, null, elapsed);
                }

                var head = new byte[40];
                Marshal.Copy(_reply, head, 0, head.Length);
                var read = _family == AddressFamily.InterNetworkV6 ? ReadIpv6Reply(head) : ReadIpv4Reply(head);

                return new NativeEchoReply(replies, lastError, read.Status, read.Rtt, read.From, elapsed)
                {
                    // ICMP_ECHO_REPLY : options après les 16 premiers octets et le pointeur vers les données.
                    ReplyTtl = _family == AddressFamily.InterNetwork ? head[16 + IntPtr.Size] : null,
                };
            }
            catch (Exception ex)
            {
                Trace.TraceError($"PacketWatch ICMP natif {target} : {ex}");
                return NativeEchoReply.Failed;
            }
        }

        /// <summary>Copie la charge utile en mémoire non managée et dimensionne le tampon de réponse.</summary>
        private void Prepare(byte[] payload)
        {
            if (!ReferenceEquals(_requestPayload, payload))
            {
                if (_request != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(_request);
                }

                _request = Marshal.AllocHGlobal(Math.Max(1, payload.Length));
                Marshal.Copy(payload, 0, _request, payload.Length);
                _requestPayload = payload;
            }

            var needed = Math.Max(MinReplyBufferSize, payload.Length + 256);
            if (_replySize < needed)
            {
                if (_reply != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(_reply);
                }

                _reply = Marshal.AllocHGlobal(needed);
                _replySize = needed;
            }

            // Tampon remis à zéro : un échec sans écriture (délai dépassé) ne doit pas relire la réponse précédente.
            Marshal.Copy(ZeroHead, 0, _reply, ZeroHead.Length);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            try
            {
                IcmpCloseHandle(_handle);
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
            }

            Marshal.FreeHGlobal(_addresses);
            if (_request != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_request);
            }

            if (_reply != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_reply);
            }
        }
    }
}

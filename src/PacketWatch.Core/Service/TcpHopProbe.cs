using System.Net;
using System.Net.Sockets;

namespace PacketWatch.Core.Service;

/// <summary>Réponse à un essai de connexion dont la durée de vie est limitée.</summary>
internal enum TcpProbeKind
{
    /// <summary>Aucune réponse dans le délai.</summary>
    None,

    /// <summary>Un équipement de la route signale que la durée de vie est épuisée : la connexion est arrivée jusqu'à lui.</summary>
    Router,

    /// <summary>Un équipement ou le serveur signale que ce port ou cette machine n'est pas joignable (ICMP).</summary>
    Rejected,

    /// <summary>Connexion refusée (TCP RST) ; l'adresse affichée est toujours celle du serveur, même si un pare-feu répond à sa place.</summary>
    Refused,

    Open,
}

/// <param name="Kind">Nature de la réponse.</param>
/// <param name="From">Équipement qui répond ; connu pour <see cref="TcpProbeKind.Router"/> et <see cref="TcpProbeKind.Rejected"/>.</param>
internal readonly record struct TcpProbeReply(TcpProbeKind Kind, IPAddress? From = null);

/// <summary>Un essai de connexion TCP avec une durée de vie (TTL) imposée.</summary>
internal interface ITcpHopProbe
{
    /// <summary>Faux si le système ne donne pas les réponses des équipements.</summary>
    bool IsSupported { get; }

    /// <exception cref="OperationCanceledException">Arrêt demandé ; aucune autre exception.</exception>
    Task<TcpProbeReply> SendAsync(IPEndPoint target, int ttl, IPAddress? source, CancellationToken cancellationToken);
}

/// <summary>
/// Connexion Windows ordinaire, sans droits administrateur. Deux options de socket (Windows 10 version 2004 et suivantes) arrêtent
/// la connexion dès qu'un équipement signale une erreur, puis donnent l'adresse de cet équipement.
/// </summary>
/// <remarks>
/// Les fonctions documentées <c>WSASetFailConnectOnIcmpError</c> et <c>WSAGetIcmpErrorInfo</c> ne sont pas exportées par ws2_32.dll :
/// ce sont des raccourcis vers ces options.
/// </remarks>
internal sealed class TcpHopProbe : ITcpHopProbe
{
    private const int IpProtoTcp = 6;
    private const int FailConnectOnIcmpError = 18;
    private const int IcmpErrorInfo = 19;

    /// <summary>Windows renouvelle sa demande après un refus : la réponse définitive demande environ 2 s.</summary>
    internal TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(5);

    public bool IsSupported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041);

    public async Task<TcpProbeReply> SendAsync(IPEndPoint target, int ttl, IPAddress? source, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Timeout);
        using var socket = new Socket(target.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            socket.Ttl = (short)ttl;
            socket.SetRawSocketOption(IpProtoTcp, FailConnectOnIcmpError, BitConverter.GetBytes(1));
            if (source is not null) socket.Bind(new IPEndPoint(source, 0));
            await socket.ConnectAsync(target, limit.Token).ConfigureAwait(false);
            return new TcpProbeReply(TcpProbeKind.Open);
        }
        catch (OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return default;
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused)
        {
            // Un refus ICMP « port injoignable » donne la même erreur qu'un RST : l'information ICMP les distingue.
            return ReadIcmpError(socket) is { Kind: TcpProbeKind.Rejected } rejected ? rejected : new TcpProbeReply(TcpProbeKind.Refused);
        }
        catch (SocketException)
        {
            return ReadIcmpError(socket);
        }
    }

    private static TcpProbeReply ReadIcmpError(Socket socket)
    {
        var info = new byte[36];
        try
        {
            socket.GetRawSocketOption(IpProtoTcp, IcmpErrorInfo, info);
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            return default;   // échec sans message d'un équipement
        }

        return Parse(info);
    }

    /// <summary><c>ICMP_ERROR_INFO</c> : adresse (<c>SOCKADDR_INET</c>, 28 octets), protocole (4), type, code.</summary>
    internal static TcpProbeReply Parse(ReadOnlySpan<byte> info)
    {
        var type = info[32];
        switch (BitConverter.ToUInt16(info))
        {
            case 2:    // IPv4
                var v4 = new IPAddress(info.Slice(4, 4));
                return type switch
                {
                    11 => new TcpProbeReply(TcpProbeKind.Router, v4),
                    3 => new TcpProbeReply(TcpProbeKind.Rejected, v4),
                    _ => default,
                };
            case 23:   // IPv6
                var v6 = new IPAddress(info.Slice(8, 16));
                return type switch
                {
                    3 => new TcpProbeReply(TcpProbeKind.Router, v6),
                    1 => new TcpProbeReply(TcpProbeKind.Rejected, v6),
                    _ => default,
                };
            default:
                return default;
        }
    }
}

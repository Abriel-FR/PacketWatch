using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;

namespace PacketWatch.Core.Nearby;

/// <summary>Conclusion du contrôle de la connexion (accueil).</summary>
public enum ConnectionVerdict
{
    /// <summary>Internet répond, sans perte ni lenteur.</summary>
    Good,
    /// <summary>Internet répond, avec des pertes ou des réponses lentes.</summary>
    Unstable,
    /// <summary>La box répond (ou il n'y en a pas de connue), Internet non.</summary>
    NoInternet,
    /// <summary>Ni la box ni Internet ne répondent.</summary>
    GatewaySilent,
    /// <summary>Le poste a une adresse, mais aucune route vers Internet.</summary>
    NoRoute,
    /// <summary>Aucune carte reliée à un réseau.</summary>
    Disconnected,
}

/// <summary>Pings envoyés à un point du contrôle.</summary>
/// <param name="Address">Adresse interrogée ; <c>null</c> si elle n'est pas connue.</param>
/// <param name="Sent">Pings envoyés.</param>
/// <param name="Received">Réponses reçues.</param>
/// <param name="AvgRttMs">Latence moyenne ; <c>null</c> sans réponse.</param>
public sealed record PointCheck(IPAddress? Address, int Sent, int Received, double? AvgRttMs)
{
    public static PointCheck None(IPAddress? address = null) => new(address, 0, 0, null);

    public bool HasReplied => Received > 0;

    public int Lost => Sent - Received;

    public double LossPercent => Sent == 0 ? 0 : Lost * 100.0 / Sent;

    /// <summary>Des pertes, ou une latence « mauvaise » pour ce type d'adresse.</summary>
    public bool IsUnstable => HasReplied && (Lost > 0 || AvgRttMs >= SignalClassifier.Instance.SelectProfile(Address!).BadFromMs);
}

/// <summary>État de la connexion à un instant. Immuable.</summary>
/// <param name="CapturedAt">Fin du contrôle.</param>
/// <param name="Route">Carte utilisée vers Internet ; <c>null</c> sans route.</param>
/// <param name="SpeedBitsPerSecond">Vitesse de cette carte ; <c>null</c> si inconnue.</param>
/// <param name="HasNetwork">Au moins une carte reliée porte une adresse.</param>
/// <param name="Gateway">Box.</param>
/// <param name="Internet">Repère Internet.</param>
/// <param name="IsInternetReachedByTcp">Le repère ne répond pas au ping, mais accepte une connexion sur le port 443.</param>
public sealed record ConnectionReport(DateTimeOffset CapturedAt, RouteInfo? Route, long? SpeedBitsPerSecond, bool HasNetwork,
    PointCheck Gateway, PointCheck Internet, bool IsInternetReachedByTcp)
{
    public ConnectionVerdict Verdict =>
        Route is null ? HasNetwork ? ConnectionVerdict.NoRoute : ConnectionVerdict.Disconnected
        : Internet.HasReplied || IsInternetReachedByTcp
            ? Gateway.IsUnstable || Internet.IsUnstable ? ConnectionVerdict.Unstable : ConnectionVerdict.Good
        : Gateway.Address is null || Gateway.HasReplied ? ConnectionVerdict.NoInternet
        : ConnectionVerdict.GatewaySilent;
}

/// <summary>Contrôle rapide de la connexion : ce poste, la box, Internet.</summary>
public interface IConnectionChecker
{
    /// <summary>Dure moins de quatre secondes. Ne lève que <see cref="OperationCanceledException"/>.</summary>
    Task<ConnectionReport> CheckAsync(CancellationToken cancellationToken);
}

/// <summary>Carte qui porte la route vers Internet.</summary>
internal sealed record ConnectionCard(IReadOnlyList<IPAddress> Gateways, long? SpeedBitsPerSecond);

/// <summary>
/// <see cref="Pings"/> pings vers la box et vers un repère Internet, en même temps. Un repère muet est essayé en TCP (port 443) :
/// certains réseaux bloquent le ping sans couper Internet.
/// </summary>
public sealed class ConnectionChecker : IConnectionChecker
{
    public const int Pings = 5;

    private const int SpacingMs = 200;
    private const int TimeoutMs = 1000;
    private const int TcpTimeoutMs = 1500;
    private const int PacketSize = 32;

    /// <summary>Le même repère que pendant un test ; en IPv6 pour un réseau sans IPv4.</summary>
    internal static IReadOnlyList<IPAddress> Landmarks { get; } = [IPAddress.Parse("1.1.1.1"), IPAddress.Parse("2606:4700:4700::1111")];

    private readonly IRouteResolver _routes;
    private readonly IPingSender _sender;
    private readonly Func<IPAddress, ConnectionCard?> _card;
    private readonly Func<bool> _hasNetwork;
    private readonly Func<IPAddress, CancellationToken, Task<bool>> _connect;
    private readonly int _spacingMs;

    public ConnectionChecker() : this(new RouteResolver(), new PingSender(), ReadCard, ReadHasNetwork, ConnectAsync, SpacingMs)
    {
    }

    internal ConnectionChecker(IRouteResolver routes, IPingSender sender, Func<IPAddress, ConnectionCard?> card, Func<bool> hasNetwork,
        Func<IPAddress, CancellationToken, Task<bool>> connect, int spacingMs)
    {
        _routes = routes;
        _sender = sender;
        _card = card;
        _hasNetwork = hasNetwork;
        _connect = connect;
        _spacingMs = spacingMs;
    }

    public Task<ConnectionReport> CheckAsync(CancellationToken cancellationToken) =>
        Task.Run(() => RunAsync(cancellationToken), cancellationToken);   // la lecture des cartes peut prendre du temps

    private async Task<ConnectionReport> RunAsync(CancellationToken token)
    {
        IPAddress? landmark = null;
        RouteInfo? route = null;
        foreach (var candidate in Landmarks)
        {
            route = _routes.Resolve(candidate);
            if (route is null) continue;
            landmark = candidate;
            break;
        }

        if (route is null || landmark is null)
            return new ConnectionReport(DateTimeOffset.Now, null, null, _hasNetwork(), PointCheck.None(), PointCheck.None(Landmarks[0]), false);

        var card = _card(route.SourceAddress);
        var gateway = card?.Gateways.FirstOrDefault(g => g.AddressFamily == landmark.AddressFamily && !g.Equals(IPAddress.Any) && !g.Equals(IPAddress.IPv6Any));
        var gatewayPings = gateway is null ? Task.FromResult(PointCheck.None()) : PingAsync(gateway, token);
        var internet = await PingAsync(landmark, token).ConfigureAwait(false);
        var isReachedByTcp = !internet.HasReplied && await _connect(landmark, token).ConfigureAwait(false);
        var box = await gatewayPings.ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return new ConnectionReport(DateTimeOffset.Now, route, card?.SpeedBitsPerSecond, true, box, internet, isReachedByTcp);
    }

    private async Task<PointCheck> PingAsync(IPAddress address, CancellationToken token)
    {
        var pings = new Task<PingOutcome>[Pings];
        for (var i = 0; i < Pings; i++)
        {
            if (i > 0) await Task.Delay(_spacingMs, token).ConfigureAwait(false);
            pings[i] = _sender.SendAsync(address, TimeoutMs, PacketSize, token).AsTask();
        }

        var replies = (await Task.WhenAll(pings).ConfigureAwait(false)).Where(p => p.Status == ProbeStatus.Success).ToArray();
        return new PointCheck(address, Pings, replies.Length, replies.Length == 0 ? null : replies.Average(r => r.RttMs));
    }

    private static async Task<bool> ConnectAsync(IPAddress address, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TcpTimeoutMs);
        try
        {
            using var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            await socket.ConnectAsync(new IPEndPoint(address, 443), limit.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            return false;
        }
    }

    private static ConnectionCard? ReadCard(IPAddress source) => ReadCards(card =>
    {
        var properties = card.GetIPProperties();
        if (!properties.UnicastAddresses.Any(u => NearbyAddress.Same(u.Address, source))) return null;
        return new ConnectionCard([.. properties.GatewayAddresses.Select(g => g.Address)], card.Speed > 0 ? card.Speed : null);
    });

    private static bool ReadHasNetwork() => ReadCards(card =>
        card.OperationalStatus == OperationalStatus.Up && card.NetworkInterfaceType != NetworkInterfaceType.Loopback
        && card.GetIPProperties().UnicastAddresses.Any(u => u.Address.AddressFamily == AddressFamily.InterNetwork && u.Address.GetAddressBytes() is not [169, 254, ..])
            ? card : null) is not null;

    /// <summary>Première carte retenue ; une carte illisible ou disparue pendant la lecture est ignorée.</summary>
    private static T? ReadCards<T>(Func<NetworkInterface, T?> read) where T : class
    {
        NetworkInterface[] cards;
        try { cards = NetworkInterface.GetAllNetworkInterfaces(); }
        catch (NetworkInformationException ex)
        {
            Trace.TraceError("PacketWatch : cartes du poste : {0}", ex);
            return null;
        }

        foreach (var card in cards)
        {
            try
            {
                if (read(card) is { } found) return found;
            }
            catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException or InvalidOperationException)
            {
            }
        }

        return null;
    }
}

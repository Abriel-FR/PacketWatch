using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace PacketWatch.Core.Routing;

/// <summary>
/// Implémentation de <see cref="IRouteResolver"/> (dossier §5.3) : socket UDP « connectée » vers la cible
/// (aucun paquet émis), lecture de l'adresse locale retenue par la table de routage, puis rattachement
/// à l'interface qui porte cette adresse.
/// </summary>
/// <remarks>Sans état, thread-safe. Coût : quelques ms (énumération des interfaces), à n'appeler qu'au démarrage et sur changement réseau.</remarks>
public sealed class RouteResolver : IRouteResolver
{
    /// <summary>Port arbitraire : un connect UDP n'émet rien, seul le choix de route compte.</summary>
    private const int ProbePort = 9;

    private readonly Func<IPAddress, IPAddress?> _sourceFinder;
    private readonly Func<IReadOnlyList<InterfaceSnapshot>> _interfaces;

    public RouteResolver()
        : this(FindSourceAddress, InterfaceSnapshot.Capture)
    {
    }

    /// <summary>Constructeur de test : substitue la table de routage et la liste des interfaces.</summary>
    internal RouteResolver(Func<IPAddress, IPAddress?> sourceFinder, Func<IReadOnlyList<InterfaceSnapshot>> interfaces)
    {
        _sourceFinder = sourceFinder;
        _interfaces = interfaces;
    }

    /// <inheritdoc />
    public RouteInfo? Resolve(IPAddress destination)
    {
        ArgumentNullException.ThrowIfNull(destination);

        try
        {
            var target = destination.IsIPv4MappedToIPv6 ? destination.MapToIPv4() : destination;

            var source = _sourceFinder(target);
            if (source is null)
            {
                return null;
            }

            var nic = Match(source, _interfaces());
            return nic is null
                ? new RouteInfo(source, null, null, InterfaceKind.Unknown)
                : new RouteInfo(source, nic.Name, nic.Description, InterfaceClassifier.Classify(nic.Type, nic.Name, nic.Description));
        }
        catch (Exception)
        {
            // Contrat : jamais d'exception. Une erreur imprévue équivaut à « pas de route ».
            return null;
        }
    }

    /// <summary>
    /// Adresse locale choisie par le système pour joindre <paramref name="target"/>, ou <c>null</c> si aucune route.
    /// </summary>
    internal static IPAddress? FindSourceAddress(IPAddress target)
    {
        try
        {
            using var socket = new Socket(target.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect(new IPEndPoint(target, ProbePort));

            if (socket.LocalEndPoint is not IPEndPoint local)
            {
                return null;
            }

            var address = local.Address;
            return address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) ? null : address;
        }
        catch (SocketException)
        {
            // Réseau injoignable, famille non supportée (IPv6 désactivé), lien-local sans zone…
            return null;
        }
    }

    /// <summary>
    /// Interface portant <paramref name="source"/>. Comparaison sans tenir compte de la zone (ScopeId),
    /// sauf pour départager plusieurs lien-local identiques ; une interface active est préférée.
    /// </summary>
    internal static InterfaceSnapshot? Match(IPAddress source, IReadOnlyList<InterfaceSnapshot> interfaces)
    {
        InterfaceSnapshot? best = null;
        var bestScore = -1;

        foreach (var nic in interfaces)
        {
            if (!nic.Addresses.Any(a => SameAddress(a, source)))
            {
                continue;
            }

            var score = 0;
            if (nic.Status == OperationalStatus.Up)
            {
                score += 1;
            }

            if (source.AddressFamily == AddressFamily.InterNetworkV6 && source.ScopeId != 0 && nic.IPv6Index == source.ScopeId)
            {
                score += 2;
            }

            if (score > bestScore)
            {
                best = nic;
                bestScore = score;
            }
        }

        return best;
    }

    private static bool SameAddress(IPAddress a, IPAddress b)
    {
        if (a.IsIPv4MappedToIPv6)
        {
            a = a.MapToIPv4();
        }

        if (b.IsIPv4MappedToIPv6)
        {
            b = b.MapToIPv4();
        }

        if (a.AddressFamily != b.AddressFamily)
        {
            return false;
        }

        Span<byte> x = stackalloc byte[16];
        Span<byte> y = stackalloc byte[16];
        return a.TryWriteBytes(x, out var lx)
            && b.TryWriteBytes(y, out var ly)
            && x[..lx].SequenceEqual(y[..ly]);
    }
}

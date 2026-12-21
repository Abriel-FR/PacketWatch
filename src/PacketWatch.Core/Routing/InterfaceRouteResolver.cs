using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace PacketWatch.Core.Routing;

/// <summary>Issue de la résolution d'une carte imposée vers une cible (lot 25).</summary>
public enum InterfaceRouteStatus
{
    Ok,
    /// <summary>Carte absente du poste ou pas Up → <c>StartError.InterfaceUnavailable</c>.</summary>
    Unavailable,
    /// <summary>Aucune adresse de la famille de la cible → <c>StartError.InterfaceNoAddressForFamily</c>.</summary>
    NoAddressForFamily,
    /// <summary>Ni passerelle, ni réseau local commun, ni tunnel → <c>StartError.InterfaceNoRoute</c>.</summary>
    NoRoute,
}

/// <summary>
/// Chemin d'une session liée à une carte (plan V3 §A1) : IP source, interface et passerelle affichées sont celles de la carte.
/// </summary>
/// <param name="Status">Issue.</param>
/// <param name="Card">Carte relue au moment de la résolution (adresses à jour) ; <c>null</c> si absente.</param>
/// <param name="Source">Adresse source à imposer ; <c>null</c> sauf <see cref="InterfaceRouteStatus.Ok"/>.</param>
/// <param name="Route">Route affichée (source + nom de la carte) ; <c>null</c> sauf <see cref="InterfaceRouteStatus.Ok"/>.</param>
/// <param name="Gateway">Passerelle de la carte dans la famille de la cible ; <c>null</c> si aucune (réseau local, tunnel).</param>
/// <param name="ViaAutomaticRoute">Vrai si la table de routage choisit déjà cette carte pour la cible (<c>--ping-dotnet</c>).</param>
public sealed record InterfaceRoute(
    InterfaceRouteStatus Status,
    SourceInterface? Card,
    IPAddress? Source,
    RouteInfo? Route,
    IPAddress? Gateway,
    bool ViaAutomaticRoute)
{
    public bool IsOk => Status == InterfaceRouteStatus.Ok;

    internal static InterfaceRoute Fail(InterfaceRouteStatus status, SourceInterface? card = null) =>
        new(status, card, null, null, null, false);
}

/// <summary>Résolution d'une carte imposée vers une cible (lot 25), substituable en test.</summary>
public interface IInterfaceRouteResolver
{
    /// <summary>Relit la carte (par <see cref="SourceInterface.Id"/>) et vérifie qu'elle peut joindre <paramref name="target"/>. Jamais d'exception.</summary>
    InterfaceRoute Resolve(SourceInterface card, IPAddress target);
}

/// <summary>
/// Implémentation de <see cref="IInterfaceRouteResolver"/> (lot 25), sans droits administrateur ni table de routage native.
/// </summary>
/// <remarks>
/// <para>Source : adresse de la carte dans la famille de la cible (<see cref="SourceInterface.AddressFor"/>) ; cible IPv6 de lien local →
/// adresse de lien local de la carte, zone de la cible égale à l'index IPv6 de la carte si elle est précisée.</para>
/// <para>Route présente si l'une des conditions est vraie : la table de routage choisit déjà cette carte ; la carte a une
/// passerelle de cette famille ; la cible est dans un réseau local de la carte (préfixe) ou est une adresse de la carte ;
/// la carte est un VPN / tunnel point à point (passerelle souvent absente) ; cible IPv6 de lien local de même zone.</para>
/// </remarks>
public sealed class InterfaceRouteResolver : IInterfaceRouteResolver
{
    private readonly Func<IReadOnlyList<CardSnapshot>> _capture;
    private readonly IRouteResolver _automatic;

    public InterfaceRouteResolver()
        : this(CardSnapshot.Capture, new RouteResolver())
    {
    }

    /// <param name="automatic">Route automatique, pour <see cref="InterfaceRoute.ViaAutomaticRoute"/>.</param>
    public InterfaceRouteResolver(IRouteResolver automatic)
        : this(CardSnapshot.Capture, automatic)
    {
    }

    /// <summary>Constructeur de test.</summary>
    internal InterfaceRouteResolver(Func<IReadOnlyList<CardSnapshot>> capture, IRouteResolver automatic)
    {
        _capture = capture ?? throw new ArgumentNullException(nameof(capture));
        _automatic = automatic ?? throw new ArgumentNullException(nameof(automatic));
    }

    public InterfaceRoute Resolve(SourceInterface card, IPAddress target)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(target);

        try
        {
            if (target.IsIPv4MappedToIPv6)
            {
                target = target.MapToIPv4();
            }

            var live = _capture().FirstOrDefault(c => string.Equals(c.Id, card.Id, StringComparison.OrdinalIgnoreCase));
            if (live is null || live.Status != OperationalStatus.Up)
            {
                return InterfaceRoute.Fail(InterfaceRouteStatus.Unavailable, card);
            }

            var current = live.ToSourceInterface();
            var family = target.AddressFamily;
            var source = SourceFor(current, target);
            if (source is null)
            {
                return InterfaceRoute.Fail(InterfaceRouteStatus.NoAddressForFamily, current);
            }

            if (family == AddressFamily.InterNetworkV6 && target.IsIPv6LinkLocal
                && target.ScopeId != 0 && live.IPv6Index is { } v6 && target.ScopeId != v6)
            {
                return InterfaceRoute.Fail(InterfaceRouteStatus.NoRoute, current);
            }

            var gateway = live.GatewayFor(family);
            var automatic = _automatic.Resolve(target);
            var viaAutomatic = automatic is not null && live.Addresses.Any(a => SameAddress(a.Address, automatic.SourceAddress));
            var hasRoute = viaAutomatic
                           || gateway is not null
                           || (family == AddressFamily.InterNetworkV6 && target.IsIPv6LinkLocal)
                           || live.Addresses.Any(a => SameAddress(a.Address, target) || OnLink(a, target))
                           || live.Kind == InterfaceKind.Vpn
                           || live.Type is NetworkInterfaceType.Ppp or NetworkInterfaceType.Tunnel;
            if (!hasRoute)
            {
                return InterfaceRoute.Fail(InterfaceRouteStatus.NoRoute, current);
            }

            var route = new RouteInfo(source, live.Name, live.Description, live.Kind);
            return new InterfaceRoute(InterfaceRouteStatus.Ok, current, source, route, gateway, viaAutomatic);
        }
        catch (Exception)
        {
            // Contrat : jamais d'exception ; une erreur imprévue équivaut à une carte indisponible.
            return InterfaceRoute.Fail(InterfaceRouteStatus.Unavailable, card);
        }
    }

    /// <summary>Source pour <paramref name="target"/> : lien local pour une cible de lien local IPv6, sinon <see cref="SourceInterface.AddressFor"/>.</summary>
    internal static IPAddress? SourceFor(SourceInterface card, IPAddress target)
    {
        if (target.AddressFamily == AddressFamily.InterNetworkV6 && target.IsIPv6LinkLocal)
        {
            return card.Addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetworkV6 && a.IsIPv6LinkLocal);
        }

        return card.AddressFor(target.AddressFamily);
    }

    /// <summary>Vrai si <paramref name="target"/> est dans le réseau de <paramref name="address"/> (préfixe connu, même famille).</summary>
    internal static bool OnLink(CardAddress address, IPAddress target)
    {
        var a = address.Address;
        if (a.AddressFamily != target.AddressFamily || address.PrefixLength <= 0)
        {
            return false;
        }

        var x = a.GetAddressBytes();
        var y = target.GetAddressBytes();
        var bits = Math.Min(address.PrefixLength, x.Length * 8);
        var full = bits / 8;
        for (var i = 0; i < full; i++)
        {
            if (x[i] != y[i])
            {
                return false;
            }
        }

        var rest = bits % 8;
        if (rest == 0)
        {
            return true;
        }

        var mask = (byte)(0xFF << (8 - rest));
        return (x[full] & mask) == (y[full] & mask);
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

        return a.AddressFamily == b.AddressFamily && a.GetAddressBytes().AsSpan().SequenceEqual(b.GetAddressBytes());
    }
}

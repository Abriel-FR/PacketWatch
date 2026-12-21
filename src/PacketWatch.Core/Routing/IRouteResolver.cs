using System.Net;

namespace PacketWatch.Core.Routing;

/// <summary>
/// Détermine l'IP source et l'interface utilisées pour joindre une destination
/// (socket UDP connectée, sans émission de paquet — dossier §5.3).
/// </summary>
public interface IRouteResolver
{
    /// <summary>Retourne <c>null</c> si aucune route n'existe (réseau indisponible). Ne lève jamais d'exception.</summary>
    RouteInfo? Resolve(IPAddress destination);
}

/// <summary>
/// Relais des notifications système de changement réseau
/// (<c>NetworkChange.NetworkAddressChanged</c> / <c>NetworkAvailabilityChanged</c>).
/// </summary>
/// <remarks>Les notifications peuvent arriver en rafale ; l'implémentation les regroupe (anti-rebond).</remarks>
public interface INetworkChangeMonitor : IDisposable
{
    /// <summary>Levé sur un thread du pool après stabilisation.</summary>
    event Action? NetworkChanged;
}

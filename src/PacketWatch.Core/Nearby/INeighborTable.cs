using System.Net;
using System.Net.NetworkInformation;

namespace PacketWatch.Core.Nearby;

/// <summary>État d'une entrée de la table des voisins (sous-ensemble de <c>NL_NEIGHBOR_STATE</c> retenu au lot 11).</summary>
public enum NeighborState
{
    Unknown,
    Reachable,
    Stale,
    Delay,
    Probe,
}

/// <summary>Entrée de la table des voisins, déjà filtrée (MAC non nulle, hors multicast/diffusion).</summary>
/// <param name="Address">Adresse IP du voisin.</param>
/// <param name="Mac">Adresse MAC.</param>
/// <param name="InterfaceIndex">Index de l'interface (les <c>fe80::</c> se comparent octets + index, <c>ScopeId</c> non renseigné).</param>
/// <param name="State">État de joignabilité.</param>
/// <param name="IsRouter">Indicateur routeur (fiable en IPv6 seulement).</param>
/// <param name="LastReachableAgo">Temps écoulé depuis la dernière joignabilité confirmée ; <c>null</c> si inconnu (Linux).</param>
public sealed record NeighborEntry(
    IPAddress Address,
    PhysicalAddress Mac,
    int InterfaceIndex,
    NeighborState State,
    bool IsRouter,
    TimeSpan? LastReachableAgo);

/// <summary>
/// Lecture de la table des voisins : <c>GetIpNetTable2</c> (iphlpapi, sans admin) sous Windows, <c>/proc/net/arp</c> sous Linux.
/// Ne lève jamais d'exception : liste vide en cas d'échec.
/// </summary>
public interface INeighborTable
{
    /// <param name="interfaceIndex">Restreint à une interface ; <c>null</c> pour toutes.</param>
    IReadOnlyList<NeighborEntry> GetEntries(int? interfaceIndex = null);
}

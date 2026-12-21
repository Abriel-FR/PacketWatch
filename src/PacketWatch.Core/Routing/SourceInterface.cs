using System.Net;
using System.Net.Sockets;

namespace PacketWatch.Core.Routing;

/// <summary>
/// Carte imposée à un test ou à un multi-cibles (plan V3 §A1, liste « Interface : Automatique (route) ▾ »). Immuable.
/// Ajouté au lot 24 ; l'envoi lié à la carte (<c>NativeIcmpSender</c>) arrive au lot 25.
/// </summary>
/// <param name="Id">Identifiant stable de la carte (<c>NetworkInterface.Id</c> : GUID sous Windows, nom sous Linux).</param>
/// <param name="Index">Index de l'interface (IPv4 si disponible, sinon IPv6).</param>
/// <param name="Name">Nom affiché (« Ethernet », « Wi-Fi 2 »).</param>
/// <param name="Description">Description matérielle / pilote, pour le survol.</param>
/// <param name="Kind">Catégorie (Ethernet, Wi-Fi, VPN…).</param>
/// <param name="Addresses">Adresses unicast de la carte au moment du choix (toutes familles).</param>
public sealed record SourceInterface(
    string Id,
    int Index,
    string Name,
    string? Description,
    InterfaceKind Kind,
    IReadOnlyList<IPAddress> Addresses)
{
    /// <summary>
    /// Adresse source à utiliser pour une cible de la famille <paramref name="family"/> : en IPv6, une adresse globale
    /// de préférence à une adresse de lien local ; <c>null</c> si la carte n'en a aucune (→ <c>StartError.InterfaceNoAddressForFamily</c>).
    /// </summary>
    public IPAddress? AddressFor(AddressFamily family)
    {
        IPAddress? fallback = null;
        foreach (var address in Addresses)
        {
            if (address.AddressFamily != family)
            {
                continue;
            }

            if (family == AddressFamily.InterNetworkV6 && (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal))
            {
                fallback ??= address;
                continue;
            }

            return address;
        }

        return fallback;
    }

    /// <summary>Libellé d'onglet et d'en-tête : « Wi-Fi 2 (192.168.1.25) ».</summary>
    public string Label(AddressFamily family) =>
        AddressFor(family) is { } address ? $"{Name} ({address})" : Name;
}

/// <summary>Cartes proposées dans la liste « Interface » (actives, avec au moins une adresse, hors boucle locale). Ajouté au lot 24.</summary>
public interface IInterfaceCatalog
{
    /// <summary>
    /// Relevé instantané, trié par catégorie puis par nom ; liste vide si la plateforme ne permet pas le choix (Linux)
    /// ou en cas d'erreur — ne lève jamais d'exception.
    /// </summary>
    IReadOnlyList<SourceInterface> GetActive();

    /// <summary>Faux sous Linux : la liste est grisée (« choix de la carte non disponible sous Linux »).</summary>
    bool SupportsSelection { get; }
}

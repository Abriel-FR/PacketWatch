using System.Net;

namespace PacketWatch.Core.Routing;

/// <summary>Catégorie d'interface affichée à l'utilisateur.</summary>
public enum InterfaceKind
{
    Unknown,
    Ethernet,
    WiFi,
    Vpn,
    Loopback,
    /// <summary>Carte virtuelle (Hyper-V, VirtualBox, WSL…).</summary>
    Virtual,
    Other,
}

/// <summary>
/// Chemin réellement emprunté vers la destination (dossier §5.3).
/// </summary>
/// <param name="SourceAddress">IP locale choisie par la table de routage.</param>
/// <param name="InterfaceName">Nom de l'interface (ex. « Ethernet », « Wi-Fi »), ou <c>null</c> si l'adresse n'a pu être rattachée.</param>
/// <param name="InterfaceDescription">Description matérielle / pilote, pour le survol.</param>
/// <param name="Kind">Catégorie d'interface.</param>
public sealed record RouteInfo(
    IPAddress SourceAddress,
    string? InterfaceName,
    string? InterfaceDescription,
    InterfaceKind Kind)
{
    /// <summary>Vrai si l'IP source ou l'interface diffère (sert aux lignes de marquage).</summary>
    public bool DiffersFrom(RouteInfo? other) =>
        other is null
        || !SourceAddress.Equals(other.SourceAddress)
        || !string.Equals(InterfaceName, other.InterfaceName, StringComparison.Ordinal);
}

using System.Net;

namespace PacketWatch.Core.Discovery;

/// <summary>Type d'un appareil, déduit de ce qu'il annonce.</summary>
public enum DeviceKind
{
    /// <summary>L'appareil s'est présenté sans dire ce qu'il est.</summary>
    Unknown,
    Printer,
    Television,
    Speaker,
    /// <summary>Lecture audio ou vidéo, sans pouvoir préciser (ampli, box multimédia…).</summary>
    MediaPlayer,
    Nas,
    Router,
    Camera,
    SmartHome,
    GameConsole,
    Phone,
    Computer,
}

/// <summary>Ce qu'un appareil dit de lui-même.</summary>
/// <param name="Kind">Type d'appareil.</param>
/// <param name="Name">Nom choisi par son propriétaire ou son fabricant (« TV du salon ») ; <c>null</c> si absent.</param>
/// <param name="Model">Modèle ; <c>null</c> si absent.</param>
public sealed record DeviceIdentity(DeviceKind Kind, string? Name, string? Model);

/// <summary>Un appareil qui a répondu à la recherche.</summary>
/// <param name="Address">Adresse d'où vient sa réponse.</param>
/// <param name="Identity">Ce qu'il dit de lui-même.</param>
public sealed record DiscoveredDevice(IPAddress Address, DeviceIdentity Identity);

/// <summary>
/// Recherche discrète des appareils du réseau local : une question posée à tous par mDNS et UPnP, comme le fait un
/// téléphone qui cherche une imprimante. Aucune adresse n'est balayée ; un appareil muet reste inconnu.
/// Ne lève que <see cref="OperationCanceledException"/>.
/// </summary>
public interface IDeviceDiscovery
{
    /// <param name="source">Adresse IPv4 de la carte à utiliser ; toute autre adresse donne une liste vide.</param>
    /// <param name="cancellationToken">Annulation (fermeture de l'onglet ou de la fenêtre).</param>
    Task<IReadOnlyList<DiscoveredDevice>> DiscoverAsync(IPAddress source, CancellationToken cancellationToken);
}

/// <summary>
/// Indice tiré d'une réponse. Un appareil en donne souvent plusieurs : pour le type, le nom et le modèle, l'indice le
/// plus sûr l'emporte séparément.
/// </summary>
internal sealed record DeviceClue(
    DeviceKind Kind, int KindTrust, string? Name = null, int NameTrust = 0, string? Model = null, int ModelTrust = 0);

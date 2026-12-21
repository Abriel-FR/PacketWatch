using System.Net;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Host;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;

namespace PacketWatch.Core.Session;

/// <summary>Cycle de vie d'un test (dossier §6.3).</summary>
public enum SessionState
{
    /// <summary>Créé, jamais démarré.</summary>
    Idle,
    /// <summary>Résolution de la destination et détection de la route en cours.</summary>
    Starting,
    Running,
    Paused,
    /// <summary>Terminé ; résultats et statistiques restent consultables.</summary>
    Stopped,
}

/// <summary>Paramètres d'un test, issus de l'interface ou de la ligne de commande.</summary>
public sealed record SessionOptions(string Destination)
{
    public ProbeOptions Probe { get; init; } = new();
    public AddressFamilyPreference Family { get; init; } = AddressFamilyPreference.Any;

    /// <summary>Relevé du chemin réseau (§V2.2) ; <see cref="PathOptions.Enabled"/> à <c>false</c> pour <c>--no-path</c>. Ajouté au lot 12.</summary>
    public PathOptions Path { get; init; } = new();

    /// <summary>
    /// Carte imposée (plan V3 §A1) : <c>null</c> = automatique (table de routage, comportement V1/V2) ; sinon l'adresse source
    /// est <see cref="SourceInterface.AddressFor"/> la famille de la cible. Ajouté au lot 24.
    /// </summary>
    public SourceInterface? SourceInterface { get; init; }

    /// <summary>Relevé du poste (plan V3 §A3) ; <see cref="HostOptions.Enabled"/> à <c>false</c> pour <c>--no-host</c>. Ajouté au lot 24.</summary>
    public HostOptions Host { get; init; } = new();
}

/// <summary>Informations de connexion affichées en tête (dossier §6.1, bloc 2). Immuable.</summary>
/// <param name="Destination">Saisie de l'utilisateur, telle quelle.</param>
/// <param name="TargetAddress">Adresse résolue au démarrage, fixe pendant tout le test.</param>
/// <param name="Profile">Profil de seuils sélectionné.</param>
/// <param name="StartedAt">Date/heure locale de démarrage.</param>
/// <param name="Route">Route courante ; <c>null</c> si réseau indisponible.</param>
public sealed record SessionInfo(
    string Destination,
    IPAddress TargetAddress,
    ThresholdProfile Profile,
    DateTimeOffset StartedAt,
    RouteInfo? Route)
{
    /// <summary>
    /// Carte imposée, relue au démarrage (adresses à jour) puis à chaque changement réseau ; <c>null</c> = automatique.
    /// <see cref="Route"/> porte alors l'adresse source et le nom de cette carte. Ajouté au lot 25.
    /// </summary>
    public SourceInterface? SourceInterface { get; init; }

    /// <summary>Passerelle de la carte imposée dans la famille de la cible ; <c>null</c> en automatique ou sans passerelle. Ajouté au lot 25.</summary>
    public IPAddress? Gateway { get; init; }

    /// <summary>Implémentation d'envoi retenue (journal, diagnostic, <c>--ping-dotnet</c>). Ajouté au lot 25.</summary>
    public PingImplementation Implementation { get; init; } = PingImplementation.DotNet;
}

/// <summary>Motif de refus de démarrage — le test n'est pas lancé (dossier §7).</summary>
public enum StartError
{
    None,
    EmptyDestination,
    InvalidDestination,
    /// <summary>« Impossible de résoudre ce nom ».</summary>
    ResolutionFailed,
    NoAddressForFamily,
    /// <summary>La session n'est pas dans l'état <see cref="SessionState.Idle"/>.</summary>
    InvalidState,
    Cancelled,
    /// <summary>Intervalle, timeout ou taille de paquet hors des valeurs admises (§6.4). Ajouté au lot 4.</summary>
    InvalidOptions,
    /// <summary>Carte imposée absente ou déconnectée (plan V3 §A1). Ajouté au lot 24.</summary>
    InterfaceUnavailable,
    /// <summary>Carte imposée sans adresse dans la famille de la cible. Ajouté au lot 24.</summary>
    InterfaceNoAddressForFamily,
    /// <summary>Carte imposée sans route vers la cible (ni passerelle, ni réseau local commun). Ajouté au lot 24.</summary>
    InterfaceNoRoute,
    /// <summary>Choix de la carte non disponible (Linux : « choix de la carte non disponible sous Linux »). Ajouté au lot 24.</summary>
    InterfaceSelectionUnsupported,
}

/// <summary>Événement intercalé dans la grille sous forme de ligne de marquage (dossier §6.2).</summary>
public enum MarkerKind
{
    Paused,
    Resumed,
    RouteChanged,
    NetworkLost,
    NetworkRestored,
    /// <summary>Répondant d'un saut stabilisé sur une autre adresse (§V2.2.1, 3 tours). Ajouté au lot 12.</summary>
    PathChanged,
    /// <summary>Événement du poste (lien, adresse, Wi-Fi, VPN, compteurs, veille…), détail dans <see cref="SessionMarker.HostEvent"/> (plan V3 §A3). Ajouté au lot 24.</summary>
    HostEvent,
}

/// <summary>Détail d'un <see cref="MarkerKind.PathChanged"/> : « Chemin modifié · saut 5 : A → B ». Ajouté au lot 12.</summary>
/// <param name="Hop">Numéro du saut (TTL), à partir de 1.</param>
/// <param name="Previous">Ancien répondant ; <c>null</c> si le saut était muet ou n'existait pas.</param>
/// <param name="Current">Nouveau répondant ; <c>null</c> si le saut est devenu muet ou a disparu.</param>
public sealed record PathChange(int Hop, IPAddress? Previous, IPAddress? Current);

/// <summary>Ligne de marquage.</summary>
/// <param name="BeforeSequence">Le marquage s'affiche avant cette séquence (= nombre de pings envoyés au moment de l'événement).</param>
/// <param name="OffsetMs">Instant de l'événement, en ms depuis le démarrage.</param>
/// <param name="Kind">Nature de l'événement.</param>
/// <param name="Route">Nouvelle route pour <see cref="MarkerKind.RouteChanged"/> et <see cref="MarkerKind.NetworkRestored"/>.</param>
/// <param name="PathChange">Détail pour <see cref="MarkerKind.PathChanged"/> (lot 12).</param>
/// <param name="HostEvent">Détail pour <see cref="MarkerKind.HostEvent"/> (lot 24).</param>
public sealed record SessionMarker(
    int BeforeSequence,
    int OffsetMs,
    MarkerKind Kind,
    RouteInfo? Route = null,
    PathChange? PathChange = null,
    HostEvent? HostEvent = null);

using System.Net;
using PacketWatch.Core.Host;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Multi;

/// <summary>Rôle d'un couloir, du plus proche au plus lointain (ordre d'affichage, plan V3 §A2). Ajouté au lot 24.</summary>
public enum LaneRole
{
    /// <summary>Passerelle de la carte (fusionnée avec le DNS si même adresse).</summary>
    Gateway,
    /// <summary>Premier saut public (découverte TTL unique au démarrage) ; absent si non trouvé.</summary>
    Operator,
    /// <summary>Repère Internet (<see cref="MultiTargetOptions.InternetReference"/>).</summary>
    Internet,
    /// <summary>Cible ajoutée par « + Ajouter » (placée selon sa distance mesurée).</summary>
    Custom,
    /// <summary>Destination saisie : toujours le dernier couloir.</summary>
    Destination,
}

/// <summary>Couloir d'un multi-cibles. Immuable. Ajouté au lot 24.</summary>
/// <param name="Id">Identifiant stable dans la session (« gw », « op », « net », « dst », « c1 »…), clé des magasins.</param>
/// <param name="Role">Rôle (ordre et libellé).</param>
/// <param name="Label">Libellé de la puce (« Passerelle · DNS », « Opérateur », « Internet », nom saisi).</param>
/// <param name="Target">Saisie (IP ou FQDN) ; résolue une fois au démarrage du couloir.</param>
public sealed record LaneDefinition(string Id, LaneRole Role, string Label, string Target)
{
    /// <summary>Vrai si la passerelle est aussi le DNS de la carte (une seule puce).</summary>
    public bool MergedWithDns { get; init; }
}

/// <summary>Paramètres d'un diagnostic multi-cibles (plan V3 §A2) ; seuils figés par les tests de contrat. Ajouté au lot 24.</summary>
/// <param name="Destination">Destination saisie (dernier couloir).</param>
public sealed record MultiTargetOptions(string Destination)
{
    public const int MaxLanes = 6;

    public const string InternetReference = "1.1.1.1";

    /// <summary>Intervalle, timeout, taille : réglages V1 ; un tour = un ping par couloir au même instant.</summary>
    public ProbeOptions Probe { get; init; } = new();

    public AddressFamilyPreference Family { get; init; } = AddressFamilyPreference.Any;

    /// <summary>Carte imposée ; <c>null</c> = automatique (comme <c>SessionOptions.SourceInterface</c>).</summary>
    public SourceInterface? SourceInterface { get; init; }

    /// <summary>Relevé du poste (verdict « passerelle en cause » → renvoi vers « Poste »).</summary>
    public HostOptions Host { get; init; } = new();

    /// <summary>Couloirs imposés ; <c>null</c> = proposition par défaut (Passerelle → Opérateur → Internet → Destination).</summary>
    public IReadOnlyList<LaneDefinition>? Lanes { get; init; }

    /// <summary>Fenêtre glissante du verdict et des pertes simultanées.</summary>
    public TimeSpan VerdictWindow { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>En deçà (pertes de la destination, en %) : « Aucune perte à localiser ».</summary>
    public double MinDestinationLossPercent { get; init; } = 1.0;

    /// <summary>Pertes minimales d'un couloir pour le désigner, en %.</summary>
    public double LaneLossPercent { get; init; } = 1.0;

    /// <summary>Part minimale des pertes de la destination tombées au même tour qu'une perte du couloir, en %.</summary>
    public double SimultaneousPercent { get; init; } = 50.0;
}

/// <summary>Zone désignée par le verdict (bandeau + chaîne Poste → Destination). Ajouté au lot 24.</summary>
public enum LocalizationZone
{
    /// <summary>Pertes de la destination sous le seuil : « Aucune perte à localiser ».</summary>
    None,
    /// <summary>Pertes à partir de la passerelle : « réseau local ».</summary>
    LocalNetwork,
    /// <summary>Pertes à partir du premier saut public : « accès opérateur ».</summary>
    OperatorAccess,
    /// <summary>Pertes à partir du repère Internet ou d'une cible intermédiaire : « au-delà de l'opérateur ».</summary>
    BeyondOperator,
    /// <summary>Aucun couloir intermédiaire en cause : « côté destination ».</summary>
    DestinationSide,
    /// <summary>Pas encore assez de tours dans la fenêtre.</summary>
    Pending,
}

/// <summary>Verdict de localisation sur la fenêtre (plan V3 §A2). Immuable. Ajouté au lot 24.</summary>
/// <param name="Zone">Zone désignée.</param>
/// <param name="FirstLossyLaneId">Premier couloir en cause ; <c>null</c> pour <see cref="LocalizationZone.None"/> / <see cref="LocalizationZone.DestinationSide"/>.</param>
/// <param name="DestinationLossPercent">Pertes de la destination sur la fenêtre, en %.</param>
/// <param name="SuggestHostCheck">Passerelle en cause et événements du poste dans la fenêtre → renvoi vers « Poste ».</param>
public sealed record LocalizationVerdict(LocalizationZone Zone, string? FirstLossyLaneId, double DestinationLossPercent, bool SuggestHostCheck)
{
    public static LocalizationVerdict Pending { get; } = new(LocalizationZone.Pending, null, 0, false);
}

/// <summary>État d'un couloir à l'instantané (ligne du tableau). Immuable. Ajouté au lot 24.</summary>
/// <param name="Lane">Définition.</param>
/// <param name="Address">Adresse résolue ; <c>null</c> si la résolution a échoué (couloir affiché en erreur).</param>
/// <param name="FirstRound">Premier tour du couloir (ajout à chaud : &gt; 0).</param>
/// <param name="Statistics">Cumul depuis <paramref name="FirstRound"/> (gigue comprise).</param>
/// <param name="WindowLossPercent">Pertes sur la fenêtre du verdict, en %.</param>
/// <param name="SimultaneousPercent">
/// Pertes simultanées avec la destination sur la fenêtre, en % : part des pertes de la destination (tours où le couloir a un résultat)
/// tombées au même tour qu'une perte du couloir ; <c>null</c> pour la destination, ou tant que la destination n'a aucune perte (lot 29).
/// </param>
/// <param name="SimultaneousPercentTotal">Idem en cumul ; <c>null</c> pour la destination ou sans perte de la destination.</param>
public sealed record LaneSnapshot(
    LaneDefinition Lane,
    IPAddress? Address,
    int FirstRound,
    StatisticsSnapshot Statistics,
    double WindowLossPercent,
    double? SimultaneousPercent,
    double? SimultaneousPercentTotal);

/// <summary>Instantané d'un multi-cibles (tableau, bandeau, export). Immuable. Ajouté au lot 24.</summary>
/// <param name="Rounds">Tours terminés (numéro de tour commun à tous les couloirs).</param>
/// <param name="Lanes">Couloirs dans l'ordre d'affichage (du plus proche au plus lointain).</param>
/// <param name="Verdict">Verdict sur la fenêtre.</param>
public sealed record MultiSnapshot(int Rounds, IReadOnlyList<LaneSnapshot> Lanes, LocalizationVerdict Verdict)
{
    public static MultiSnapshot Empty { get; } = new(0, [], LocalizationVerdict.Pending);
}

/// <summary>Issue d'un ajout de couloir à chaud. Ajouté au lot 24.</summary>
public enum LaneError
{
    None,
    /// <summary>Déjà <see cref="MultiTargetOptions.MaxLanes"/> couloirs.</summary>
    TooManyLanes,
    /// <summary>Même adresse qu'un couloir existant.</summary>
    Duplicate,
    InvalidTarget,
    ResolutionFailed,
    /// <summary>Famille d'adresse sans adresse sur la carte imposée.</summary>
    NoAddressForFamily,
    /// <summary>Retrait de la destination refusé.</summary>
    CannotRemoveDestination,
    UnknownLane,
    /// <summary>Diagnostic ni en cours ni en pause (pas encore démarré, arrêté ou libéré). Ajouté au lot 29.</summary>
    InvalidState,
}

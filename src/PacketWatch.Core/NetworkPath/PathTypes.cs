using System.Net;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.NetworkPath;

/// <summary>État du relevé du chemin.</summary>
public enum PathState
{
    Idle,
    /// <summary>Première découverte en cours (aucun saut connu).</summary>
    Discovering,
    /// <summary>Suivi continu (une redécouverte peut avoir lieu en arrière-plan).</summary>
    Tracking,
    Paused,
    Stopped,
    /// <summary>Pas de route vers la destination : relevé suspendu jusqu'au retour du réseau.</summary>
    NetworkUnavailable,
}

/// <summary>Rôle affiché d'un saut (§V2.2.1). Aucune autre déduction (« Cœur FAI »… : illustratif).</summary>
public enum HopRole
{
    None,
    /// <summary>Saut 1.</summary>
    Gateway,
    /// <summary>Adresse privée hors saut 1 et destination.</summary>
    PrivateNetwork,
    /// <summary>Dernier saut, réponse de la destination.</summary>
    Destination,
}

/// <summary>
/// Échantillon d'un saut pour un tour (format compact, §V2.2.1). Rangé par numéro de tour.
/// </summary>
/// <param name="Round">Numéro du tour, à partir de 0, commun à tous les sauts (alignement des mini-grilles).</param>
/// <param name="OffsetMs">Instant d'envoi en ms depuis le démarrage du test (même horloge que <see cref="ProbeResult.OffsetMs"/>).</param>
/// <param name="RttMs">Latence (Stopwatch) si <see cref="Status"/> vaut <see cref="ProbeStatus.Success"/>.</param>
/// <param name="Status">Issue brute.</param>
/// <param name="Level">Catégorie affichée : <see cref="SignalLevel.Silent"/> pour un échec pendant que le saut est muet.</param>
/// <param name="ResponderIndex">Index dans <see cref="PathHop.Responders"/> ; <see cref="NoResponder"/> sans réponse.</param>
public readonly record struct HopSample(int Round, int OffsetMs, ushort RttMs, ProbeStatus Status, SignalLevel Level, byte ResponderIndex)
{
    public const byte NoResponder = byte.MaxValue;

    public bool IsSuccess => Status == ProbeStatus.Success;

    /// <summary>Échec compté comme perte (hors saut muet).</summary>
    public bool IsLoss => Level == SignalLevel.Lost;
}

/// <summary>Échantillons d'un saut, indexés par tour. Lecture sûre depuis le thread UI pendant l'écriture.</summary>
public interface IHopSampleStore
{
    /// <summary>Premier tour où ce saut existait (sauts apparus après une redécouverte).</summary>
    int FirstRound { get; }

    /// <summary>Tours valides : de <see cref="FirstRound"/> à <c>EndRound - 1</c>.</summary>
    int EndRound { get; }

    /// <exception cref="ArgumentOutOfRangeException">Tour hors de [FirstRound, EndRound[.</exception>
    HopSample this[int round] { get; }

    /// <summary>Copie à partir de <paramref name="startRound"/> (borné à <see cref="FirstRound"/>) ; retourne le nombre copié.</summary>
    int CopyTo(int startRound, Span<HopSample> destination);
}

/// <summary>Une adresse ayant répondu pour un saut.</summary>
/// <param name="Address">Adresse du répondant.</param>
/// <param name="HostName">DNS inverse (PTR) ; <c>null</c> tant qu'inconnu ou en échec.</param>
/// <param name="Vendor">Fabricant (préfixe MAC) : saut 1 seulement, si présent dans la table des voisins.</param>
/// <param name="Replies">Réponses reçues de cette adresse.</param>
/// <param name="LastRound">Dernier tour où elle a répondu.</param>
public sealed record HopResponder(IPAddress Address, string? HostName, string? Vendor, long Replies, int LastRound);

/// <summary>Instantané d'un saut (§V2.2.2 : une ligne du panneau). Immuable.</summary>
/// <param name="Number">Numéro du saut = TTL, à partir de 1.</param>
/// <param name="Responders">Répondants connus, dans l'ordre d'apparition (index de <see cref="HopSample.ResponderIndex"/>).</param>
/// <param name="Current">Répondant stabilisé courant ; <c>null</c> si muet.</param>
/// <param name="Role">Rôle affiché.</param>
/// <param name="Profile">Seuils (adresse privée → LAN, sinon Internet).</param>
/// <param name="IsSilent">Saut muet : symbole <c>·</c>, jamais compté comme perte.</param>
/// <param name="IsAlternating">Répondants qui alternent sans se stabiliser : affiché « 2 adresses », sans marquage.</param>
/// <param name="Statistics">Statistiques cumulées du saut (même calcul que le test principal ; échecs muets exclus).</param>
/// <param name="RecentLossPercent">Perte sur la fenêtre d'analyse (orange si ≥ <see cref="PathOptions.HopLossPercent"/>).</param>
public sealed record PathHop(
    int Number,
    IReadOnlyList<HopResponder> Responders,
    HopResponder? Current,
    HopRole Role,
    ThresholdProfile Profile,
    bool IsSilent,
    bool IsAlternating,
    StatisticsSnapshot Statistics,
    double RecentLossPercent);

/// <summary>Nature d'une explication de l'encart (§V2.2.1, « perte non propagée »).</summary>
public enum PathFindingKind
{
    /// <summary>« Le routeur limite ses réponses ICMP, pas une perte réelle. »</summary>
    NotPropagated,
    /// <summary>« Pertes à partir du saut n » (persistent jusqu'à la destination).</summary>
    LossFromHop,
    /// <summary>« La destination ne répond pas au ping » : chemin arrêté au dernier saut ayant répondu.</summary>
    DestinationSilent,
}

/// <summary>Explication affichée sous les sauts.</summary>
/// <param name="Kind">Nature de l'explication.</param>
/// <param name="Hop">Saut concerné (dernier saut connu pour <see cref="PathFindingKind.DestinationSilent"/>).</param>
/// <param name="HopLossPercent">Perte du saut sur la fenêtre d'analyse.</param>
/// <param name="DestinationLossPercent">Perte de la destination sur la même fenêtre ; <c>null</c> si elle ne répond pas.</param>
public sealed record PathFinding(PathFindingKind Kind, int Hop, double HopLossPercent, double? DestinationLossPercent);

/// <summary>Instantané du chemin. Immuable.</summary>
/// <param name="State">État du relevé.</param>
/// <param name="Target">Destination suivie (adresse résolue du test).</param>
/// <param name="Hops">Sauts, du 1 au dernier connu.</param>
/// <param name="Rounds">Tours de suivi effectués (prochain numéro de tour).</param>
/// <param name="DestinationReached">Vrai si la destination répond à un TTL du chemin.</param>
/// <param name="StableSinceOffsetMs">Dernier changement de chemin (ou début du relevé), en ms depuis le démarrage ; <c>null</c> avant la première découverte.</param>
/// <param name="LastDiscoveryOffsetMs">Dernière découverte complète ; <c>null</c> avant la première.</param>
/// <param name="Findings">Explications de l'encart, éventuellement vide.</param>
public sealed record PathSnapshot(
    PathState State,
    IPAddress? Target,
    IReadOnlyList<PathHop> Hops,
    int Rounds,
    bool DestinationReached,
    int? StableSinceOffsetMs,
    int? LastDiscoveryOffsetMs,
    IReadOnlyList<PathFinding> Findings)
{
    public static PathSnapshot Empty { get; } = new(PathState.Idle, null, [], 0, false, null, null, []);

    /// <summary>
    /// Découvertes complètes après la première (toutes les 30 s, route changée, réseau rétabli, « Relancer »…).
    /// Ajouté au lot 21 (onglet « Chemin réseau » du rapport) ; 0 avant la première découverte.
    /// </summary>
    public int Rediscoveries { get; init; }

    /// <summary>Durée de vie des dernières réponses de la destination, si elle ne varie pas ; sert à <see cref="ReturnRoute"/>.</summary>
    public int? ReplyTtl { get; init; }
}

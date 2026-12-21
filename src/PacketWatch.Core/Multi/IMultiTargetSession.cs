using PacketWatch.Core.Host;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Multi;

/// <summary>Fin d'un tour : un résultat par couloir actif, même numéro de tour. Ajouté au lot 24.</summary>
public sealed class MultiRoundEventArgs(int round, MultiSnapshot snapshot) : EventArgs
{
    public int Round { get; } = round;

    public MultiSnapshot Snapshot { get; } = snapshot;
}

/// <summary>
/// Diagnostic multi-cibles (plan V3 §A2) : ordonnanceur commun, un magasin V1 par couloir indexé par numéro de tour
/// (séquence = tour), verdict de localisation. Mêmes règles que <see cref="IMonitoringSession"/> : jamais d'exception,
/// événements levés sous verrou (gestionnaires brefs, <c>Dispatcher.Post</c>). Ajouté au lot 24, implémenté au lot 29.
/// </summary>
public interface IMultiTargetSession : IAsyncDisposable
{
    MultiTargetOptions Options { get; }

    SessionState State { get; }

    /// <summary>Informations de connexion de la destination ; <c>null</c> avant un démarrage réussi.</summary>
    SessionInfo? Info { get; }

    /// <summary>Couloirs actifs dans l'ordre d'affichage (copie).</summary>
    IReadOnlyList<LaneDefinition> Lanes { get; }

    /// <summary>Résultats du couloir <paramref name="laneId"/> (indexés par tour) ; <c>null</c> si inconnu.</summary>
    IResultStore? GetResults(string laneId);

    MultiSnapshot Snapshot { get; }

    /// <summary>Marquages (pause, route, poste…) communs à tous les couloirs, dans l'ordre chronologique (copie).</summary>
    IReadOnlyList<SessionMarker> GetMarkers();

    /// <summary>Relevé du poste de la carte utilisée ; <c>null</c> si désactivé ou avant démarrage.</summary>
    IHostMonitor? Host { get; }

    bool IsSaved { get; }

    void MarkSaved();

    event EventHandler<MultiRoundEventArgs>? RoundCompleted;

    event EventHandler<SessionStateChangedEventArgs>? StateChanged;

    event EventHandler<SessionMarkerEventArgs>? MarkerAdded;

    /// <summary>Couloir ajouté, retiré ou résolu.</summary>
    event EventHandler? LanesChanged;

    /// <summary>Construit les couloirs (passerelle, opérateur par découverte TTL, Internet, destination), résout puis lance les tours.</summary>
    Task<StartError> StartAsync(CancellationToken cancellationToken = default);

    /// <summary>Ajout à chaud (IP ou FQDN) : premier tour = tour suivant ; placé selon sa distance.</summary>
    Task<LaneError> AddLaneAsync(string target, CancellationToken cancellationToken = default);

    /// <summary>Retrait à chaud ; la destination ne peut pas être retirée.</summary>
    LaneError RemoveLane(string laneId);

    void Pause();

    void Resume();

    /// <summary>Termine le diagnostic et attend les pings en vol. Idempotent.</summary>
    Task StopAsync();
}

/// <summary>Fabrique des multi-cibles (assemble ordonnanceur, envois liés à la carte, relevé du poste). Ajouté au lot 24.</summary>
public interface IMultiTargetSessionFactory
{
    IMultiTargetSession Create(MultiTargetOptions options);
}

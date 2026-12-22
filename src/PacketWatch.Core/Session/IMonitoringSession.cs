using PacketWatch.Core.Host;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Session;

/// <summary>
/// Un test de bout en bout : point d'entrée unique de l'interface (dossier §4.1, §6.3).
/// Une instance = un test ; « Démarrer après arrêt » crée une nouvelle session.
/// </summary>
/// <remarks>
/// <para>Tous les événements sont levés hors du thread UI : l'abonné doit repasser sur son dispatcher.</para>
/// <para>Aucune méthode ne lève d'exception pour un problème réseau ; les erreurs inattendues passent par <see cref="ErrorOccurred"/>.</para>
/// </remarks>
public interface IMonitoringSession : IAsyncDisposable
{
    SessionOptions Options { get; }

    SessionState State { get; }

    /// <summary><c>null</c> tant que le démarrage n'a pas réussi.</summary>
    SessionInfo? Info { get; }

    /// <summary>Résultats, indexés par séquence.</summary>
    IResultStore Results { get; }

    /// <summary>Lignes de marquage, dans l'ordre chronologique (copie).</summary>
    IReadOnlyList<SessionMarker> GetMarkers();

    StatisticsSnapshot Statistics { get; }

    StabilityState Stability { get; }

    /// <summary>
    /// Relevé du chemin réseau (§V2.2), qui suit le cycle de vie de la session ;
    /// <c>null</c> si désactivé (<c>--no-path</c>) ou tant que le démarrage n'a pas réussi. Ajouté au lot 12.
    /// </summary>
    IPathTracker? Path { get; }

    /// <summary>
    /// Relevé du poste de la carte utilisée (plan V3 §A3) ; <c>null</c> si désactivé (<c>--no-host</c>) ou avant démarrage.
    /// Ajouté au lot 24 avec une implémentation par défaut (les faux existants restent valides), fourni au lot 27.
    /// </summary>
    IHostMonitor? Host => null;

    /// <summary>
    /// Box, opérateur et repère Internet interrogés au même instant que la destination, du plus proche au plus lointain. Vide si
    /// aucun n'est connu (destination sur le réseau local) ou si la session ne les mesure pas.
    /// </summary>
    IReadOnlyList<TestPoint> Points => [];

    /// <summary>Vrai si le test a été copié ou exporté depuis la dernière modification (confirmation d'effacement, §6.3).</summary>
    bool IsSaved { get; }

    /// <summary>À appeler par l'UI après « Copier » ou un export.</summary>
    void MarkSaved();

    event EventHandler<ProbeResultEventArgs>? ResultAvailable;
    event EventHandler<SessionStateChangedEventArgs>? StateChanged;
    event EventHandler<SessionMarkerEventArgs>? MarkerAdded;
    event EventHandler<SessionErrorEventArgs>? ErrorOccurred;

    /// <summary>
    /// Résout la destination, détecte la route, choisit le profil puis lance les envois.
    /// En cas d'échec, la session reste <see cref="SessionState.Idle"/>.
    /// </summary>
    Task<StartError> StartAsync(CancellationToken cancellationToken = default);

    /// <summary>Sans effet hors de <see cref="SessionState.Running"/>.</summary>
    void Pause();

    /// <summary>Sans effet hors de <see cref="SessionState.Paused"/>.</summary>
    void Resume();

    /// <summary>Termine le test et attend la fin des pings en vol. Idempotent.</summary>
    Task StopAsync();
}

/// <summary>Fabrique de sessions : assemble les implémentations du Core.</summary>
public interface IMonitoringSessionFactory
{
    IMonitoringSession Create(SessionOptions options);
}

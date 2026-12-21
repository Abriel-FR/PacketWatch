namespace PacketWatch.Core.Host;

/// <summary>Réglages du relevé du poste (plan V3 §A3) ; valeurs du plan, figées par les tests de contrat. Ajouté au lot 24.</summary>
public sealed record HostOptions
{
    /// <summary>Faux pour <c>--no-host</c> : aucun relevé, onglet « Poste » et rapport le disent en clair.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Relevé de la carte (état, vitesse, adresses, compteurs, route), <c>NetworkChange</c> en déclencheur anticipé.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Lecture de la MAC de la passerelle (table des voisins du lot 16a).</summary>
    public TimeSpan GatewayMacInterval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Lecture Wi-Fi <c>current_connection</c> (sans balayage).</summary>
    public TimeSpan WifiInterval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Seuil de signal faible.</summary>
    public int WeakSignalDbm { get; init; } = -75;

    /// <summary>Durée sous le seuil avant <see cref="HostEventKind.WifiSignalWeak"/>.</summary>
    public TimeSpan WeakSignalDuration { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Anti-rebond : oscillation plus courte regroupée en un seul événement avec durée.</summary>
    public TimeSpan DebounceWindow { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Compteurs : un événement par rafale dans cette fenêtre.</summary>
    public TimeSpan CounterBurstWindow { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Trou d'horloge au-delà duquel on signale un retour de veille.</summary>
    public TimeSpan SleepGapThreshold { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Un événement « lie » une série de pertes qui commence au plus tard ce délai après lui.</summary>
    public TimeSpan CorrelationWindow { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Pertes consécutives minimales d'une série (ou coupure ≥ <c>OutageStreak</c>).</summary>
    public int MinLossSeries { get; init; } = 3;

    /// <summary>Séries minimales pour afficher une cause probable.</summary>
    public int MinSeriesForCause { get; init; } = 2;

    /// <summary>Part minimale de séries liées pour afficher une cause probable, en %.</summary>
    public double LinkedSeriesPercent { get; init; } = 50.0;

    /// <summary>
    /// Retard toléré entre la première perte d'une série et la détection de l'événement qui l'explique (lot 28a) : Windows rend
    /// une carte désactivée inutilisable avant de la déclarer arrêtée (mesuré sur le poste : +1,14 s). Sert aussi de borne
    /// basse de l'impact d'un événement (pertes envoyées jusqu'à ce délai avant lui).
    /// </summary>
    public TimeSpan DetectionTolerance { get; init; } = TimeSpan.FromSeconds(3);
}

/// <summary>Événement levé par <see cref="IHostMonitor.EventRaised"/>.</summary>
public sealed class HostEventArgs(HostEvent hostEvent) : EventArgs
{
    public HostEvent Event { get; } = hostEvent;
}

/// <summary>
/// Relevé d'une carte (plan V3 §A3), partagé entre les onglets qui l'utilisent : obtenu par
/// <see cref="IHostMonitorRegistry.Acquire"/>, <see cref="IDisposable.Dispose"/> libère la référence (le relevé s'arrête
/// avec la dernière). Ne lève jamais d'exception ; une lecture impossible laisse le champ à <c>null</c>. Ajouté au lot 24.
/// </summary>
public interface IHostMonitor : IDisposable
{
    /// <summary>Carte relevée (<c>NetworkInterface.Id</c>) ; pour « Automatique », la carte de la route au démarrage.</summary>
    string InterfaceId { get; }

    /// <summary>Dernier instantané ; <c>null</c> avant le premier relevé.</summary>
    HostSnapshot? Current { get; }

    /// <summary>Événements depuis <paramref name="since"/> (inclus), dans l'ordre chronologique (copie).</summary>
    IReadOnlyList<HostEvent> GetEvents(DateTimeOffset since);

    /// <summary>Levé hors verrou de l'UI : gestionnaires brefs, <c>Dispatcher.Post</c>.</summary>
    event EventHandler<HostEventArgs>? EventRaised;
}

/// <summary>Un relevé par carte, partagé (plan V3 §A3 : « un relevé partagé par carte entre onglets »). Ajouté au lot 24.</summary>
public interface IHostMonitorRegistry
{
    /// <summary>Relevé de la carte <paramref name="interfaceId"/>, démarré au premier appel ; chaque appel rend une référence à libérer.</summary>
    IHostMonitor Acquire(string interfaceId, HostOptions options);
}

/// <summary>Rapprochement pertes ↔ événements (logique pure, lot 27). Ajouté au lot 24.</summary>
public interface IHostCorrelator
{
    /// <param name="results">Résultats du test (pertes par séquence).</param>
    /// <param name="count">Séquences à considérer.</param>
    /// <param name="events">Événements du poste depuis le démarrage.</param>
    /// <param name="startedAt">Démarrage du test (conversion horodatage → décalage).</param>
    /// <param name="options">Seuils (fenêtre, série minimale, cause probable).</param>
    HostCorrelation Correlate(Statistics.IResultStore results, int count, IReadOnlyList<HostEvent> events, DateTimeOffset startedAt, HostOptions options);
}

/// <summary>
/// Facette facultative d'un relevé : état de la carte au démarrage du test (onglet « Poste » du rapport, « au début »).
/// Implémentée par <see cref="HostMonitor"/> ; un relevé qui ne l'implémente pas donne un état « au début » inconnu. Ajouté au lot 31.
/// </summary>
public interface IHostInitialSnapshot
{
    /// <summary>Premier instantané de la carte suivie ; <c>null</c> si inconnu.</summary>
    HostSnapshot? Initial { get; }
}

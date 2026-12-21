using System.Net;
using PacketWatch.Core.Session;

namespace PacketWatch.Core.NetworkPath;

/// <summary>
/// Relevé continu du chemin vers la destination, façon MTR (§V2.2.1).
/// Créé et piloté par la session : démarrage après la résolution, pause, reprise, arrêt, redécouverte sur changement de route.
/// </summary>
/// <remarks>
/// <para>Événements levés hors du thread UI (repasser par <c>Dispatcher.Post</c>).</para>
/// <para>Ne lève jamais d'exception pour un problème réseau.</para>
/// </remarks>
public interface IPathTracker : IAsyncDisposable
{
    PathState State { get; }

    PathSnapshot Snapshot();

    /// <summary>Échantillons du saut <paramref name="hop"/> (1 à n) ; <c>null</c> si ce saut n'a jamais existé.</summary>
    IHopSampleStore? GetSamples(int hop);

    /// <summary>Un tour vient de se terminer (tous les sauts ont répondu ou expiré).</summary>
    event EventHandler<PathRoundEventArgs>? RoundCompleted;

    /// <summary>Un saut a changé de répondant de façon stable : la session en fait un <see cref="MarkerKind.PathChanged"/>.</summary>
    event EventHandler<PathChangedEventArgs>? PathChanged;

    /// <summary>Lance la découverte puis le suivi. <paramref name="clockStart"/> : horloge de la session (<c>TimeProvider.GetTimestamp()</c> du démarrage), pour des décalages communs.</summary>
    /// <exception cref="InvalidOperationException">Déjà démarré.</exception>
    void Start(IPAddress target, long clockStart);

    void Pause();

    void Resume();

    /// <summary>Nouvelle découverte complète (« Relancer », changement de route, réseau rétabli). Sans effet hors suivi.</summary>
    void Rediscover();

    /// <summary>Arrête le relevé et attend les envois en vol. Idempotent.</summary>
    Task StopAsync();
}

public sealed class PathRoundEventArgs(int round, PathSnapshot snapshot) : EventArgs
{
    public int Round { get; } = round;
    public PathSnapshot Snapshot { get; } = snapshot;
}

public sealed class PathChangedEventArgs(PathChange change, int offsetMs) : EventArgs
{
    public PathChange Change { get; } = change;

    /// <summary>Instant du changement (tour où il est confirmé), en ms depuis le démarrage.</summary>
    public int OffsetMs { get; } = offsetMs;
}

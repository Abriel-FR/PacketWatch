using PacketWatch.Core.Classification;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Session;

/// <summary>
/// « Résultat disponible » : un ping vient de partir ou de se terminer (dossier §4.2).
/// Transporte l'état à jour pour éviter à l'UI toute relecture concurrente.
/// </summary>
public sealed class ProbeResultEventArgs(
    ProbeResult result,
    SignalLevel level,
    StatisticsSnapshot statistics,
    StabilityState stability) : EventArgs
{
    public ProbeResult Result { get; } = result;
    public SignalLevel Level { get; } = level;
    public StatisticsSnapshot Statistics { get; } = statistics;
    public StabilityState Stability { get; } = stability;
}

public sealed class SessionStateChangedEventArgs(SessionState previous, SessionState current) : EventArgs
{
    public SessionState Previous { get; } = previous;
    public SessionState Current { get; } = current;
}

public sealed class SessionMarkerEventArgs(SessionMarker marker, SessionInfo info) : EventArgs
{
    public SessionMarker Marker { get; } = marker;

    /// <summary>Informations de connexion après l'événement (route éventuellement mise à jour).</summary>
    public SessionInfo Info { get; } = info;
}

/// <summary>Erreur inattendue interceptée : message court pour la barre d'état, détail déjà journalisé (dossier §7).</summary>
public sealed class SessionErrorEventArgs(string message) : EventArgs
{
    public string Message { get; } = message;
}

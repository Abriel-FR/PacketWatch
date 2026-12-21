using PacketWatch.Core.Probing;

namespace PacketWatch.Core.Statistics;

/// <summary>
/// Calcul incrémental des statistiques cumulées (dossier §5.6). Thread-safe.
/// </summary>
/// <remarks>
/// La pire série se calcule dans l'ordre des séquences, même si les résultats arrivent dans le désordre.
/// </remarks>
public interface IStatisticsAccumulator
{
    /// <summary>Compte un envoi.</summary>
    void OnSent(in ProbeResult pending);

    /// <summary>Compte un ping terminé. Un même numéro de séquence n'est compté qu'une fois.</summary>
    void OnCompleted(in ProbeResult result);

    StatisticsSnapshot Snapshot();

    void Reset();
}

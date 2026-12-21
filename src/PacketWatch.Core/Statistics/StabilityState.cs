using PacketWatch.Core.Classification;
using PacketWatch.Core.Probing;

namespace PacketWatch.Core.Statistics;

/// <summary>Indicateur d'état sur fenêtre glissante (dossier §6.5).</summary>
public enum StabilityState
{
    /// <summary>Pas encore assez de données, ou aucun test.</summary>
    Unknown,
    /// <summary>🟢 Aucune perte, aucune latence « mauvaise ».</summary>
    Stable,
    /// <summary>🟡 Pertes isolées ou latences « mauvaises » ponctuelles.</summary>
    MinorInstability,
    /// <summary>🔴 Perte supérieure au seuil, série de pertes, ou latences « mauvaises » fréquentes.</summary>
    MajorInstability,
    /// <summary>⚫ Échecs consécutifs en cours.</summary>
    Outage,
}

/// <summary>Seuils de l'indicateur — valeurs initiales à ajuster après retours terrain.</summary>
public sealed record StabilityThresholds
{
    public static StabilityThresholds Default { get; } = new();

    public TimeSpan Window { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Taux de perte (en %) au-delà duquel l'instabilité est forte.</summary>
    public double MajorLossPercent { get; init; } = 2.0;

    /// <summary>Série de pertes consécutives dans la fenêtre déclenchant l'instabilité forte.</summary>
    public int MajorLossStreak { get; init; } = 3;

    /// <summary>
    /// Part (en %) des pings terminés de la fenêtre en latence « mauvaise » au-delà de laquelle l'instabilité est forte,
    /// même sans perte. Ajouté au lot 8 après recette (lien LAN dégradé : 2/3 des pings ≥ 50 ms restaient « légère »).
    /// </summary>
    public double MajorBadLatencyPercent { get; init; } = 20.0;

    /// <summary>Nombre minimal de latences « mauvaises » dans la fenêtre pour appliquer <see cref="MajorBadLatencyPercent"/>
    /// (évite qu'un pic en tout début de test suffise).</summary>
    public int MajorBadLatencyMinCount { get; init; } = 5;

    /// <summary>Échecs consécutifs en cours déclenchant « Coupure en cours ».</summary>
    public int OutageStreak { get; init; } = 5;
}

/// <summary>
/// Évalue <see cref="StabilityState"/> sur la fenêtre glissante. Thread-safe.
/// </summary>
public interface IStabilityTracker
{
    StabilityState Current { get; }

    /// <summary>Intègre un ping terminé, déjà classé.</summary>
    void OnCompleted(in ProbeResult result, SignalLevel level);

    /// <summary>Fait glisser la fenêtre jusqu'à <paramref name="nowOffsetMs"/> et retourne l'état recalculé.</summary>
    StabilityState Evaluate(int nowOffsetMs);

    void Reset();
}

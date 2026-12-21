namespace PacketWatch.Core.Statistics;

/// <summary>
/// Statistiques cumulées à un instant donné (dossier §5.6). Immuable.
/// Les pings encore en vol ne comptent ni en réponses ni en pertes.
/// </summary>
/// <param name="Sent">Pings envoyés (en vol compris).</param>
/// <param name="Received">Réponses reçues.</param>
/// <param name="Lost">Échecs (timeout, injoignable, réseau indisponible, erreur).</param>
/// <param name="MinRttMs">Latence minimale sur les réponses ; <c>null</c> sans réponse.</param>
/// <param name="AvgRttMs">Latence moyenne sur les réponses ; <c>null</c> sans réponse.</param>
/// <param name="MaxRttMs">Latence maximale sur les réponses ; <c>null</c> sans réponse.</param>
/// <param name="WorstLossStreak">Plus longue série d'échecs consécutifs (par ordre de séquence).</param>
/// <param name="WorstLossStreakStartOffsetMs">Début de cette série, en ms depuis le démarrage ; <c>null</c> si aucune perte.</param>
/// <param name="JitterMs">
/// Gigue (plan V3 §A3) : moyenne des écarts absolus entre RTT successifs reçus (par ordre de séquence, pertes ignorées) ;
/// <c>null</c> avant la deuxième réponse. Ajouté au lot 24, calculé à partir du lot 25.
/// </param>
public sealed record StatisticsSnapshot(
    long Sent,
    long Received,
    long Lost,
    int? MinRttMs,
    double? AvgRttMs,
    int? MaxRttMs,
    int WorstLossStreak,
    int? WorstLossStreakStartOffsetMs,
    double? JitterMs = null)
{
    public static StatisticsSnapshot Empty { get; } = new(0, 0, 0, null, null, null, 0, null);

    /// <summary>Pings terminés (réponses + pertes).</summary>
    public long Completed => Received + Lost;

    /// <summary>Taux de perte en % sur les pings terminés ; 0 si aucun.</summary>
    public double LossPercent => Completed == 0 ? 0 : Lost * 100.0 / Completed;
}

namespace PacketWatch.Core.NetworkPath;

/// <summary>Paramètres du relevé du chemin réseau (§V2.2.1). Seuils initiaux, ajustables après recette.</summary>
public sealed record PathOptions
{
    /// <summary><c>false</c> pour <c>--no-path</c> (§V2.6) : aucun relevé, <c>IMonitoringSession.Path</c> vaut <c>null</c>.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Un tour (un ping par saut) par seconde, indépendant de l'intervalle du test.</summary>
    public int RoundIntervalMs { get; init; } = 1000;

    public int TimeoutMs { get; init; } = 1000;

    public int PacketSize { get; init; } = 32;

    /// <summary>TTL maximal de la découverte.</summary>
    public int MaxHops { get; init; } = 30;

    /// <summary>Nouvelle découverte complète périodique (et à chaque changement de route).</summary>
    public int RediscoveryIntervalMs { get; init; } = 30_000;

    /// <summary>Tours consécutifs sur un autre répondant avant <c>MarkerKind.PathChanged</c> (filtre l'équilibrage de charge).</summary>
    public int PathChangeRounds { get; init; } = 3;

    /// <summary>Tours consécutifs sans réponse avant de déclarer un saut muet (réévalué en continu, écart lot 11).</summary>
    public int SilentRounds { get; init; } = 3;

    /// <summary>Fenêtre d'analyse des pertes non propagées.</summary>
    public TimeSpan LossAnalysisWindow { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Perte (en %) d'un saut à partir de laquelle l'analyse s'applique ; aussi le seuil d'affichage orange.</summary>
    public double HopLossPercent { get; init; } = 5.0;

    /// <summary>Perte non propagée si la destination a moins de cette fraction de la perte du saut.</summary>
    public double NotPropagatedRatio { get; init; } = 0.5;

    /// <summary>Délai du DNS inverse, par adresse.</summary>
    public int ReverseDnsTimeoutMs { get; init; } = 2000;

    /// <summary>Nombre de tours affichés dans les mini-grilles (information pour l'UI).</summary>
    public int DisplayedRounds { get; init; } = 30;
}

namespace PacketWatch.Core.Probing;

/// <summary>Famille d'adresses imposée par <c>-4</c> / <c>-6</c> (dossier §5.2).</summary>
public enum AddressFamilyPreference
{
    /// <summary>Ordre de préférence du système.</summary>
    Any,
    IPv4Only,
    IPv6Only,
}

/// <summary>Paramètres d'émission des pings.</summary>
public sealed record ProbeOptions
{
    /// <summary>Intervalles proposés dans l'interface et acceptés en ligne de commande, en ms.</summary>
    public static IReadOnlyList<int> AllowedIntervalsMs { get; } = [100, 200, 500, 1000];

    public const int DefaultIntervalMs = 200;
    public const int DefaultTimeoutMs = 1000;
    public const int DefaultPacketSize = 32;

    /// <summary>Intervalle entre deux envois, en ms. Doit appartenir à <see cref="AllowedIntervalsMs"/>.</summary>
    public int IntervalMs { get; init; } = DefaultIntervalMs;

    /// <summary>Délai d'attente d'une réponse, en ms, indépendant de l'intervalle.</summary>
    public int TimeoutMs { get; init; } = DefaultTimeoutMs;

    /// <summary>Taille de la charge utile ICMP, en octets.</summary>
    public int PacketSize { get; init; } = DefaultPacketSize;

    /// <summary>Nombre maximal de pings simultanément en vol (dimensionne le pool d'instances <c>Ping</c>).</summary>
    public int MaxInFlight => (TimeoutMs + IntervalMs - 1) / IntervalMs + 1;
}

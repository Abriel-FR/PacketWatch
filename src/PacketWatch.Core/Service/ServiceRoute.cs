using System.Net;
using PacketWatch.Core.NetworkPath;

namespace PacketWatch.Core.Service;

/// <summary>Jusqu'où va la connexion au port testé, comparée à la route du ping.</summary>
public enum ServiceRouteVerdict
{
    /// <summary>Le port accepte la connexion.</summary>
    Passes,

    /// <summary>Refus venu d'aussi loin que le serveur.</summary>
    RefusedAtServer,

    /// <summary>Refus venu d'un équipement placé avant le serveur.</summary>
    RefusedOnTheWay,

    /// <summary>Plus rien après un équipement, alors que le ping va plus loin.</summary>
    LostOnTheWay,

    /// <summary>Tous les équipements répondent, pas le serveur.</summary>
    LostBeforeServer,

    /// <summary>Aucune réponse, et rien qui permette de dire où la connexion se perd.</summary>
    Unlocated,
}

/// <summary>Route d'une connexion au port testé. Numéros d'équipement : ceux de <see cref="PathHop.Number"/>.</summary>
/// <param name="Port">Port testé.</param>
/// <param name="Verdict">Conclusion.</param>
/// <param name="LastHop">Dernier équipement qui laisse passer la connexion ; 0 = aucun (ce poste).</param>
/// <param name="Length">Équipements de la route du ping, destination comprise si elle répond.</param>
public sealed record ServiceRoute(int Port, ServiceRouteVerdict Verdict, int LastHop, int Length)
{
    /// <summary>Adresse de <see cref="LastHop"/> ; <c>null</c> si inconnue.</summary>
    public IPAddress? Last { get; init; }

    /// <summary>Équipement suivant qui répond au ping ; <c>null</c> si inconnu.</summary>
    public IPAddress? Next { get; init; }

    /// <summary>Équipement qui a signé le refus ; <c>null</c> pour une simple coupure de connexion, qui ne dit pas qui refuse.</summary>
    public IPAddress? RefusedBy { get; init; }

    /// <summary>La destination répond au ping.</summary>
    public bool IsPingReached { get; init; } = true;

    /// <summary>
    /// Des équipements répondent au ping mais aucun à la connexion : le pare-feu de ce poste cache probablement leurs réponses
    /// (réglage habituel de Windows).
    /// </summary>
    public bool AreRepliesHidden { get; init; }

    /// <summary>Équipements qui ont répondu à la connexion.</summary>
    public IReadOnlyList<int> Answering { get; init; } = [];

    public bool IsBlocked => Verdict != ServiceRouteVerdict.Passes;

    /// <summary>La connexion s'arrête juste après <see cref="LastHop"/>, avant le serveur ou devant lui.</summary>
    public bool StopsAfterLast => Verdict is ServiceRouteVerdict.RefusedOnTheWay or ServiceRouteVerdict.LostOnTheWay or ServiceRouteVerdict.LostBeforeServer;

    /// <summary>Connexion acceptée : rien à chercher, la route n'est pas sondée.</summary>
    internal static ServiceRoute Open(int port, PathSnapshot path) => new(port, ServiceRouteVerdict.Passes, path.Hops.Count, path.Hops.Count)
    {
        IsPingReached = path.DestinationReached,
    };

    /// <summary>
    /// Conclusion d'une connexion bloquée. <paramref name="replies"/> : réponse à un essai dont la durée de vie (TTL) est 1, 2, 3…
    /// <paramref name="isRefused"/> : l'étape « Port » a reçu un refus. <c>null</c> si les essais contredisent cette étape (blocage passager).
    /// </summary>
    /// <remarks>
    /// Un équipement répond « durée de vie épuisée » avant d'appliquer ses filtres : celui qui bloque est donc souvent le dernier qui
    /// répond. Les textes disent « cet équipement ou juste après ».
    /// </remarks>
    internal static ServiceRoute? Analyze(int port, PathSnapshot path, bool isRefused, IReadOnlyList<TcpProbeReply> replies)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(replies);
        var length = path.Hops.Count;
        if (length == 0 || replies.Count < length || replies.Any(r => r.Kind == TcpProbeKind.Open)) return null;
        var server = path.DestinationReached ? length : int.MaxValue;

        for (var ttl = 1; ttl <= length; ttl++)
        {
            var reply = replies[ttl - 1];
            if (reply.Kind is not (TcpProbeKind.Refused or TcpProbeKind.Rejected)) continue;
            if (ttl >= server || (reply.From is { } from && from.Equals(path.Target)))
                return Conclude(ServiceRouteVerdict.RefusedAtServer, length - 1);

            // Un refus signé désigne son auteur, même quand il n'arrive qu'à l'essai suivant.
            var author = reply.From is null ? null : path.Hops.FirstOrDefault(h => h.Number <= ttl && h.Responders.Any(r => r.Address.Equals(reply.From)));
            return Conclude(ServiceRouteVerdict.RefusedOnTheWay, author?.Number ?? ttl - 1) with { RefusedBy = reply.From };
        }

        // Refus vu par l'étape « Port » seulement : il vient de plus loin que la route du ping, donc du serveur, qui ignore les pings.
        if (isRefused) return path.DestinationReached ? null : Conclude(ServiceRouteVerdict.RefusedAtServer, length);

        var last = 0;
        for (var ttl = 1; ttl <= length; ttl++)
        {
            if (replies[ttl - 1].Kind == TcpProbeKind.Router) last = ttl;
        }

        var routers = path.Hops.Where(h => h.Number < server).ToArray();
        if (last == 0 && routers.Length > 0)
            return Conclude(ServiceRouteVerdict.Unlocated, 0) with { AreRepliesHidden = routers.Any(h => !h.IsSilent) };

        var goesFurther = routers.Any(h => h.Number > last && !h.IsSilent);
        return Conclude(goesFurther || !path.DestinationReached ? ServiceRouteVerdict.LostOnTheWay : ServiceRouteVerdict.LostBeforeServer, last);

        ServiceRoute Conclude(ServiceRouteVerdict verdict, int lastHop) => new(port, verdict, lastHop, length)
        {
            Last = lastHop > 0 ? replies[lastHop - 1] is { Kind: TcpProbeKind.Router, From: { } seen } ? seen : Address(path.Hops[lastHop - 1]) : null,
            Next = path.Hops.Where(h => h.Number > lastHop && !h.IsSilent).Select(Address).FirstOrDefault(a => a is not null),
            IsPingReached = path.DestinationReached,
            Answering = [.. path.Hops.Select(h => h.Number).Where(n => replies[n - 1].Kind == TcpProbeKind.Router)],
        };
    }

    private static IPAddress? Address(PathHop hop) => hop.Current?.Address ?? hop.Responders.MaxBy(r => r.LastRound)?.Address;
}

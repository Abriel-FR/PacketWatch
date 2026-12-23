namespace PacketWatch.Core.NetworkPath;

/// <summary>
/// Indice d'une route de retour différente de l'aller. La réponse de la destination part avec une durée de vie (TTL) de 64, 128 ou 255 ;
/// ce qu'il en reste à l'arrivée donne le nombre de routeurs traversés au retour.
/// </summary>
/// <remarks>
/// Une piste, jamais une preuve : la valeur de départ est supposée, et des équipements ne se comptent que dans un sens. IPv4 seulement :
/// Windows ne donne pas cette valeur en IPv6.
/// </remarks>
/// <param name="Forward">Routeurs à l'aller.</param>
/// <param name="Return">Routeurs au retour, estimation.</param>
public sealed record ReturnRoute(int Forward, int Return)
{
    /// <summary>Écart à partir duquel la piste est signalée ; un ou deux équipements d'écart sont courants sur une même route.</summary>
    public const int MinGap = 3;

    public bool IsProbablyDifferent => Math.Abs(Return - Forward) >= MinGap;

    /// <summary>Compare l'aller et le retour ; <c>null</c> si l'un des deux n'est pas connu.</summary>
    public static ReturnRoute? From(PathSnapshot? path) =>
        path is { DestinationReached: true, Hops.Count: > 0, ReplyTtl: { } ttl } ? new ReturnRoute(path.Hops.Count - 1, Routers(ttl)) : null;

    /// <summary>Routeurs traversés par une réponse arrivée avec cette durée de vie.</summary>
    internal static int Routers(int ttl) => (ttl <= 64 ? 64 : ttl <= 128 ? 128 : 255) - ttl;
}

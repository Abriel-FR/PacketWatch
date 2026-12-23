using System.Net;
using PacketWatch.Core.Probing;

namespace PacketWatch.Core.NetworkPath;

/// <summary>Résultat brut d'un ping à TTL imposé (§V2.2.1, mesures du lot 11).</summary>
/// <param name="Status">
/// <see cref="ProbeStatus.Success"/> si un répondant a répondu : routeur (<c>TtlExpired</c>, IPv4 comme IPv6)
/// ou destination (<c>Success</c>). Sinon le même échec que le test principal ; jamais <see cref="ProbeStatus.Pending"/>.
/// </param>
/// <param name="Responder">Adresse du répondant ; <c>null</c> sans réponse (l'API rend <c>0.0.0.0</c> / <c>::</c>).</param>
/// <param name="IsDestination">Vrai si la réponse vient de la destination elle-même.</param>
/// <param name="RttMs">
/// Latence en ms si <see cref="ProbeStatus.Success"/>, sinon 0. Mesurée au <c>Stopwatch</c> :
/// l'API rend 0 sur toutes les réponses <c>TtlExpired</c> (lot 11).
/// </param>
public readonly record struct TtlPingOutcome(ProbeStatus Status, IPAddress? Responder, bool IsDestination, ushort RttMs)
{
    public bool IsSuccess => Status == ProbeStatus.Success && Responder is not null;

    /// <summary>Durée de vie restante de la réponse de la destination (IPv4) ; <c>null</c> si inconnue. Voir <see cref="ReturnRoute"/>.</summary>
    public int? ReplyTtl { get; init; }
}

/// <summary>
/// Envoi d'un ping avec TTL imposé, sans droits administrateur (<c>Ping.SendPingAsync</c> + <c>PingOptions.Ttl</c>).
/// Substituable par un faux en test.
/// </summary>
/// <remarks>Appels concurrents supportés (30 envois simultanés en découverte) ; ne lève jamais d'exception.</remarks>
public interface ITtlPingSender : IDisposable
{
    /// <param name="target">Destination du test.</param>
    /// <param name="ttl">De 1 à <see cref="PathOptions.MaxHops"/>.</param>
    /// <param name="timeoutMs">Délai d'attente, en ms.</param>
    /// <param name="packetSize">Charge utile ICMP, en octets.</param>
    /// <param name="cancellationToken">Annulation (arrêt du relevé).</param>
    ValueTask<TtlPingOutcome> SendAsync(IPAddress target, int ttl, int timeoutMs, int packetSize, CancellationToken cancellationToken);
}

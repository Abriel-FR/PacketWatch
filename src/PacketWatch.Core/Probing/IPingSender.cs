using System.Net;

namespace PacketWatch.Core.Probing;

/// <summary>Résultat brut d'un envoi, avant numérotation.</summary>
/// <param name="Status">Jamais <see cref="ProbeStatus.Pending"/>.</param>
/// <param name="RttMs">Latence en ms si <see cref="ProbeStatus.Success"/>, sinon 0.</param>
public readonly record struct PingOutcome(ProbeStatus Status, ushort RttMs);

/// <summary>
/// Envoi d'un ping unique. Abstraction de <c>System.Net.NetworkInformation.Ping</c>,
/// substituable par un faux en test.
/// </summary>
/// <remarks>
/// Les implémentations doivent supporter des appels concurrents (pool d'instances, dossier §5.1)
/// et ne jamais lever d'exception : toute erreur devient un <see cref="PingOutcome"/>.
/// </remarks>
public interface IPingSender : IDisposable
{
    ValueTask<PingOutcome> SendAsync(IPAddress target, int timeoutMs, int packetSize, CancellationToken cancellationToken);
}

using System.Net;
using PacketWatch.Core.NetworkPath;

namespace PacketWatch.Core.Service;

/// <summary>Cherche jusqu'où va une connexion, d'après le résultat de l'étape « Port » et la route du ping.</summary>
public interface IServiceRouteTracer
{
    /// <summary>
    /// <c>null</c> quand rien de fiable ne peut être dit : route du ping inconnue, système non compatible, connexion empêchée par ce poste.
    /// </summary>
    /// <exception cref="OperationCanceledException">Arrêt demandé ; aucune autre exception.</exception>
    Task<ServiceRoute?> TraceAsync(IPEndPoint target, IPAddress? source, ServiceStepResult port, PathSnapshot path, CancellationToken cancellationToken);
}

/// <summary>
/// Un essai de connexion par équipement de la route du ping, seulement quand le port est bloqué. Le port accepté n'est pas sondé :
/// la connexion est déjà allée jusqu'au bout.
/// </summary>
public sealed class ServiceRouteTracer : IServiceRouteTracer
{
    private readonly ITcpHopProbe _probe;

    public ServiceRouteTracer()
        : this(new TcpHopProbe())
    {
    }

    internal ServiceRouteTracer(ITcpHopProbe probe) => _probe = probe;

    public async Task<ServiceRoute?> TraceAsync(IPEndPoint target, IPAddress? source, ServiceStepResult port, PathSnapshot path,
                                                CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(port);
        ArgumentNullException.ThrowIfNull(path);
        if (path.Hops.Count == 0) return null;
        if (port.Status == ServiceStepStatus.Ok) return ServiceRoute.Open(target.Port, path);
        if (!_probe.IsSupported || port.Status != ServiceStepStatus.Failed || port.Issue == ServiceIssue.BlockedLocally) return null;

        var replies = await Task.WhenAll(path.Hops.Select(h => _probe.SendAsync(target, h.Number, source, cancellationToken))).ConfigureAwait(false);
        return ServiceRoute.Analyze(target.Port, path, port.Issue == ServiceIssue.PortRefused, replies);
    }
}

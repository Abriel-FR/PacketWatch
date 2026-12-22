using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using PacketWatch.Core.Classification;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;

namespace PacketWatch.Core.Session;

/// <summary>
/// Vue « Tous les points » : à chaque ping vers la destination, interroge aussi la box, l'opérateur et un repère Internet.
/// Un point apparaît dès que son adresse est connue ; il est absent si c'est la destination ou un point plus proche.
/// </summary>
/// <remarks>Aucune méthode ne lève d'exception pour un problème réseau.</remarks>
internal sealed class PointProber : IAsyncDisposable
{
    private const string InternetV4 = "1.1.1.1";
    private const string InternetV6 = "2606:4700:4700::1111";

    private readonly object _gate = new();
    private readonly IPingSender _sender;
    private readonly ProbeOptions _options;
    private readonly ISignalClassifier _classifier;
    private readonly IPAddress _target;
    private readonly CancellationTokenSource _abort = new();
    private readonly SortedDictionary<TestPointRole, (IPAddress Address, int Hop)> _wanted = [];
    private readonly HashSet<Task> _inFlight = [];
    private volatile TestPoint[] _points = [];
    private bool _disposed;

    /// <summary><paramref name="sender"/> est libéré avec le relevé.</summary>
    public PointProber(IPingSender sender, ProbeOptions options, ISignalClassifier classifier, IPAddress target)
    {
        _sender = sender;
        _options = options;
        _classifier = classifier;
        _target = target;

        // Destination du réseau local : elle ne dépend pas d'Internet.
        if (IsPublic(target)) Want(TestPointRole.Internet, InternetFor(target.AddressFamily), 0);
    }

    /// <summary>Points mesurés, du plus proche au plus lointain.</summary>
    public IReadOnlyList<TestPoint> Points => _points;

    /// <summary>Repère Internet : le DNS public de Cloudflare, dans la famille de la destination.</summary>
    public static IPAddress InternetFor(AddressFamily family) =>
        IPAddress.Parse(family == AddressFamily.InterNetworkV6 ? InternetV6 : InternetV4);

    /// <summary>Passerelle de la carte, connue avant le premier relevé du chemin.</summary>
    public void UseGateway(IEnumerable<IPAddress> gateways)
    {
        var gateway = gateways.FirstOrDefault(g => g.AddressFamily == _target.AddressFamily
            && !g.Equals(IPAddress.Any) && !g.Equals(IPAddress.IPv6Any) && !(g.IsIPv6LinkLocal && g.ScopeId == 0));
        if (gateway is not null) Want(TestPointRole.Gateway, gateway, 1);
    }

    /// <summary>Box et opérateur d'après le chemin : premier équipement, puis premier équipement public qui le suit.</summary>
    public void UsePath(PathSnapshot path)
    {
        foreach (var hop in path.Hops)
        {
            if (hop.Role == HopRole.Destination) return;
            if (hop.Current?.Address is not { } address) continue;
            if (hop.Number == 1)
            {
                Want(TestPointRole.Gateway, address, 1);
            }
            else if (IsPublic(address))
            {
                Want(TestPointRole.Operator, address, hop.Number);
                return;
            }
        }
    }

    /// <summary>Un ping part vers la destination : un ping part aussi vers chaque point, avec le même numéro.</summary>
    public void OnSent(ProbeResult pending)
    {
        lock (_gate)
        {
            if (_disposed) return;
            ApplyWanted(pending.Sequence);
            foreach (var point in _points)
            {
                point.OnSent(pending);
                var address = point.Address;
                var task = Task.Run(() => ProbeAsync(point, address, pending), CancellationToken.None);
                _inFlight.Add(task);
                _ = task.ContinueWith(Forget, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
    }

    /// <summary>Attend les réponses en vol (au plus le délai d'attente d'un ping).</summary>
    public Task DrainAsync()
    {
        lock (_gate)
        {
            return Task.WhenAll(_inFlight);
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }

        await _abort.CancelAsync().ConfigureAwait(false);
        await DrainAsync().ConfigureAwait(false);
        _sender.Dispose();
        _abort.Dispose();
    }

    private bool IsPublic(IPAddress address) => _classifier.SelectProfile(address).Kind == ThresholdProfileKind.Internet;

    private void Want(TestPointRole role, IPAddress address, int hop)
    {
        lock (_gate)
        {
            _wanted[role] = (address, hop);
        }
    }

    private void ApplyWanted(int sequence)
    {
        foreach (var (role, (address, hop)) in _wanted)
        {
            var current = _points.FirstOrDefault(p => p.Role == role);
            if (current is not null && current.Hop == hop && current.Address.Equals(address)) continue;
            if (Same(address, _target) || _points.Any(p => p.Role != role && Same(p.Address, address))) continue;
            if (current is null) _points = [.. _points.Append(new TestPoint(role, address, _classifier.SelectProfile(address), hop, sequence)).OrderBy(p => p.Role)];
            else current.MoveTo(address, hop);
        }
    }

    private async Task ProbeAsync(TestPoint point, IPAddress address, ProbeResult pending)
    {
        PingOutcome outcome;
        try
        {
            outcome = await _sender.SendAsync(address, _options.TimeoutMs, _options.PacketSize, _abort.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (!_abort.IsCancellationRequested) Trace.TraceError("PacketWatch : ping n° {0} vers un point de la route : {1}", pending.Sequence, ex);
            outcome = new PingOutcome(ProbeStatus.Error, 0);
        }

        if (_abort.IsCancellationRequested) return;   // test libéré : plus personne ne lit
        var status = outcome.Status == ProbeStatus.Pending ? ProbeStatus.Error : outcome.Status;
        point.OnCompleted(pending with { Status = status, RttMs = status == ProbeStatus.Success ? outcome.RttMs : (ushort)0 });
    }

    private void Forget(Task task)
    {
        lock (_gate)
        {
            _inFlight.Remove(task);
        }
    }

    /// <summary>Même adresse, notation IPv4 dans IPv6 et zone comprises.</summary>
    private static bool Same(IPAddress a, IPAddress b)
    {
        var x = a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a;
        var y = b.IsIPv4MappedToIPv6 ? b.MapToIPv4() : b;
        return x.AddressFamily == y.AddressFamily && x.GetAddressBytes().AsSpan().SequenceEqual(y.GetAddressBytes());
    }
}

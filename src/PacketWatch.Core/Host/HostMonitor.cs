using System.Diagnostics;
using PacketWatch.Core.Routing;

namespace PacketWatch.Core.Host;

/// <summary>
/// Relevé du poste vu par une session (plan V3 §A3, lot 27) : la carte de l'onglet — carte imposée, ou en automatique la carte de
/// la route vers la destination, suivie si elle change — relevée par le relevé partagé de <see cref="IHostMonitorRegistry"/>,
/// plus les événements propres à la destination (interface de sortie changée, VPN monté / tombé).
/// </summary>
/// <remarks>
/// Les événements sont ceux survenus depuis l'acquisition (les onglets ouverts plus tôt sur la même carte ne transmettent pas les
/// leurs). Un événement complété par le relevé (durée d'une coupure, rafale de compteurs) remplace sa première version dans
/// <see cref="GetEvents"/>. <see cref="Dispose"/> libère la référence au relevé partagé.
/// </remarks>
public sealed class HostMonitor : IHostMonitor, IHostInitialSnapshot
{
    internal const int MaxEvents = HostCardPoller.MaxEvents;

    private readonly IHostMonitorRegistry _registry;
    private readonly HostOptions _options;
    private readonly Func<RouteInfo, string?> _locate;
    private readonly TimeProvider _time;
    private readonly SourceInterface? _card;
    private readonly object _gate = new();
    private readonly List<HostEvent> _events = [];

    private IHostMonitor? _lease;
    private HostSnapshot? _initial;
    private RouteInfo? _route;
    private bool _vpnActive;
    private bool _disposed;

    /// <param name="registry">Relevés partagés.</param>
    /// <param name="options">Réglages du relevé.</param>
    /// <param name="locate">Carte (<c>NetworkInterface.Id</c>) d'une route ; automatique seulement.</param>
    /// <param name="time">Horloge (horodatage des événements de route).</param>
    /// <param name="card">Carte imposée ; <c>null</c> = automatique.</param>
    internal HostMonitor(IHostMonitorRegistry registry, HostOptions options, Func<RouteInfo, string?> locate, TimeProvider time,
                         SourceInterface? card)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _locate = locate ?? throw new ArgumentNullException(nameof(locate));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _card = card;
        _vpnActive = card?.Kind == InterfaceKind.Vpn;
    }

    /// <summary>Carte relevée ; vide tant qu'aucune carte n'est connue (automatique, réseau indisponible au démarrage).</summary>
    public string InterfaceId
    {
        get { lock (_gate) { return _lease?.InterfaceId ?? _card?.Id ?? string.Empty; } }
    }

    public HostSnapshot? Current
    {
        get
        {
            IHostMonitor? lease;
            bool vpn;
            lock (_gate)
            {
                lease = _lease;
                vpn = _vpnActive;
            }

            return lease?.Current is { } s ? s with { VpnActive = vpn || s.VpnActive } : null;
        }
    }

    /// <summary>
    /// Premier instantané de la carte suivie, relu à l'acquisition du relevé (état « au début » de l'onglet « Poste » du rapport) ;
    /// <c>null</c> tant qu'aucune carte n'est connue. Ajouté au lot 31.
    /// </summary>
    public HostSnapshot? Initial
    {
        get { lock (_gate) { return _initial; } }
    }

    /// <summary>Vrai en automatique : la carte suit la route vers la destination.</summary>
    public bool FollowsRoute => _card is null;

    public event EventHandler<HostEventArgs>? EventRaised;

    public IReadOnlyList<HostEvent> GetEvents(DateTimeOffset since)
    {
        lock (_gate)
        {
            return _events.Where(e => e.Timestamp >= since).ToArray();
        }
    }

    /// <summary>Démarrage de la session : carte imposée, sinon carte de la route (aucune si réseau indisponible).</summary>
    internal void Start(RouteInfo? route)
    {
        if (_card is not null)
        {
            Follow(_card.Id);
            return;
        }

        lock (_gate)
        {
            _route = route;
            _vpnActive = route?.Kind == InterfaceKind.Vpn;
        }

        if (route is not null && SafeLocate(route) is { } id)
        {
            Follow(id);
        }
    }

    /// <summary>
    /// Route vers la destination relue par la session (automatique seulement) : autre carte → « interface de sortie changée »,
    /// « VPN monté » ou « VPN tombé », et relevé déplacé sur la nouvelle carte. Route perdue : carte conservée.
    /// </summary>
    internal void OnRouteChanged(RouteInfo? route)
    {
        if (_card is not null || route is null)
        {
            return;
        }

        RouteInfo? previous;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            previous = _route;
            _route = route;
            _vpnActive = route.Kind == InterfaceKind.Vpn;
        }

        var id = SafeLocate(route);
        if (previous is not null && !string.Equals(previous.InterfaceName, route.InterfaceName, StringComparison.OrdinalIgnoreCase))
        {
            var before = Name(previous);
            var after = Name(route);
            var now = _time.GetUtcNow();
            var e = (previous.Kind == InterfaceKind.Vpn, route.Kind == InterfaceKind.Vpn) switch
            {
                (false, true) => new HostEvent(now, HostEventKind.VpnUp, id ?? string.Empty, before, after),
                (true, false) => new HostEvent(now, HostEventKind.VpnDown, id ?? string.Empty, before, after),
                _ => new HostEvent(now, HostEventKind.OutputInterfaceChanged, id ?? string.Empty, before, after),
            };
            Add(e);
        }

        if (id is not null)
        {
            Follow(id);
        }
    }

    public void Dispose()
    {
        IHostMonitor? lease;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            lease = _lease;
            _lease = null;
        }

        Release(lease);
        EventRaised = null;
    }

    private void Follow(string interfaceId)
    {
        lock (_gate)
        {
            if (_disposed || string.Equals(_lease?.InterfaceId, interfaceId, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        IHostMonitor lease;
        try
        {
            lease = _registry.Acquire(interfaceId, _options);
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch : relevé du poste ({0}) : {1}", interfaceId, ex);
            return;
        }

        lease.EventRaised += OnLeaseEvent;
        if (lease is HostMonitorRegistry.Lease shared)
        {
            shared.EventUpdated += OnLeaseUpdated;
        }

        IHostMonitor? old;
        lock (_gate)
        {
            if (_disposed)
            {
                old = lease;
            }
            else
            {
                old = _lease;
                _lease = lease;
            }
        }

        if (!ReferenceEquals(old, lease))
        {
            HostSnapshot? first = null;
            try
            {
                first = lease.Current;
            }
            catch (Exception ex)
            {
                Trace.TraceError("PacketWatch : premier relevé du poste ({0}) : {1}", interfaceId, ex);
            }

            if (first is not null)
            {
                lock (_gate)
                {
                    _initial ??= first with { VpnActive = _vpnActive || first.VpnActive };
                }
            }
        }

        Release(old);
    }

    private void Release(IHostMonitor? lease)
    {
        if (lease is null)
        {
            return;
        }

        lease.EventRaised -= OnLeaseEvent;
        if (lease is HostMonitorRegistry.Lease shared)
        {
            shared.EventUpdated -= OnLeaseUpdated;
        }

        try
        {
            lease.Dispose();
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch : libération du relevé du poste : {0}", ex);
        }
    }

    private void OnLeaseEvent(object? sender, HostEventArgs e)
    {
        lock (_gate)
        {
            if (_disposed || !ReferenceEquals(sender, _lease))
            {
                return;
            }
        }

        Add(e.Event);
    }

    private void OnLeaseUpdated(HostEvent old, HostEvent next)
    {
        lock (_gate)
        {
            var i = _events.FindLastIndex(e => ReferenceEquals(e, old));
            if (i >= 0)
            {
                _events[i] = next;
            }
        }
    }

    private void Add(HostEvent e)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _events.Add(e);
            if (_events.Count > MaxEvents)
            {
                _events.RemoveRange(0, _events.Count - MaxEvents);
            }
        }

        try
        {
            EventRaised?.Invoke(this, new HostEventArgs(e));
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch : abonné du relevé du poste : {0}", ex);
        }
    }

    private string? SafeLocate(RouteInfo route)
    {
        try
        {
            return _locate(route);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("PacketWatch : carte de la route : {0}", ex.Message);
            return null;
        }
    }

    private static string Name(RouteInfo route) => route.InterfaceName ?? route.SourceAddress.ToString();
}

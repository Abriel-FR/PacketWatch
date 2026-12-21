using System.Diagnostics;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.Routing;

namespace PacketWatch.Core.Host;

/// <summary>
/// Un relevé par carte, partagé entre les onglets (plan V3 §A3, lot 27) : <see cref="Acquire"/> démarre le relevé au premier appel
/// et rend une référence comptée ; le relevé s'arrête au dernier <see cref="IDisposable.Dispose"/>. Les réglages retenus sont ceux
/// de la première référence. Sûr entre threads.
/// </summary>
public sealed class HostMonitorRegistry : IHostMonitorRegistry
{
    private readonly HostSources _sources;
    private readonly TimeProvider _time;
    private readonly bool _autoPoll;
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Relevé réel : <see cref="System.Net.NetworkInformation.NetworkInterface"/>, table des voisins et fabricants du lot 16a, Wi-Fi <c>wlanapi</c>, <c>NetworkChange</c>.</summary>
    public HostMonitorRegistry()
        : this(new HostSources(
                new SystemHostCardReader(),
                NearbyDefaults.Neighbors,
                NearbyDefaults.MacVendors,
                new WlanHostWifiReader(),
                () => new NetworkChangeMonitor(TimeSpan.FromMilliseconds(100))),
            TimeProvider.System,
            autoPoll: true)
    {
    }

    /// <summary>Constructeur de test : sources fausses, horloge fausse, <paramref name="autoPoll"/> à <c>false</c> pour piloter les relevés.</summary>
    internal HostMonitorRegistry(HostSources sources, TimeProvider time, bool autoPoll)
    {
        _sources = sources ?? throw new ArgumentNullException(nameof(sources));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _autoPoll = autoPoll;
    }

    /// <summary>Relevés en cours (une entrée par carte), pour le journal et les tests.</summary>
    public int ActiveCount
    {
        get { lock (_gate) { return _entries.Count; } }
    }

    internal TimeProvider Time => _time;

    public IHostMonitor Acquire(string interfaceId, HostOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(interfaceId);
        ArgumentNullException.ThrowIfNull(options);
        lock (_gate)
        {
            if (!_entries.TryGetValue(interfaceId, out var entry))
            {
                entry = new Entry(new HostCardPoller(interfaceId, options, _sources, _time, _autoPoll));
                _entries.Add(interfaceId, entry);
                Trace.TraceInformation("PacketWatch : relevé du poste démarré ({0})", interfaceId);
            }

            entry.References++;
            return new Lease(this, entry.Poller);
        }
    }

    /// <summary>Carte qui porte la route (automatique : carte de la route vers la destination) ; <c>null</c> si introuvable.</summary>
    public string? FindInterfaceId(RouteInfo route)
    {
        ArgumentNullException.ThrowIfNull(route);
        try
        {
            return _sources.Cards.FindInterfaceId(route);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("PacketWatch : carte de la route : {0}", ex.Message);
            return null;
        }
    }

    /// <summary>Relevé partagé de la carte (tests : relevés pilotés) ; <c>null</c> si aucun.</summary>
    internal HostCardPoller? Find(string interfaceId)
    {
        lock (_gate)
        {
            return _entries.TryGetValue(interfaceId, out var e) ? e.Poller : null;
        }
    }

    private void Release(HostCardPoller poller)
    {
        HostCardPoller? stop = null;
        lock (_gate)
        {
            if (_entries.TryGetValue(poller.InterfaceId, out var entry) && ReferenceEquals(entry.Poller, poller) && --entry.References <= 0)
            {
                _entries.Remove(poller.InterfaceId);
                stop = poller;
            }
        }

        if (stop is not null)
        {
            stop.Dispose();
            Trace.TraceInformation("PacketWatch : relevé du poste arrêté ({0})", stop.InterfaceId);
        }
    }

    private sealed class Entry(HostCardPoller poller)
    {
        public HostCardPoller Poller { get; } = poller;
        public int References { get; set; }
    }

    /// <summary>Référence au relevé partagé : relaie ses événements, <see cref="Dispose"/> la libère (une fois).</summary>
    internal sealed class Lease : IHostMonitor
    {
        private readonly HostMonitorRegistry _owner;
        private readonly HostCardPoller _poller;
        private readonly object _gate = new();
        private EventHandler<HostEventArgs>? _raised;
        private Action<HostEvent, HostEvent>? _updated;
        private bool _disposed;

        public Lease(HostMonitorRegistry owner, HostCardPoller poller)
        {
            _owner = owner;
            _poller = poller;
            _poller.EventRaised += OnRaised;
            _poller.EventUpdated += OnUpdated;
        }

        public string InterfaceId => _poller.InterfaceId;

        public HostSnapshot? Current => _poller.Current;

        internal HostCardPoller Poller => _poller;

        public IReadOnlyList<HostEvent> GetEvents(DateTimeOffset since) => _poller.GetEvents(since);

        public event EventHandler<HostEventArgs>? EventRaised
        {
            add { lock (_gate) { _raised += value; } }
            remove { lock (_gate) { _raised -= value; } }
        }

        /// <summary>Événement déjà levé, complété (durée d'une coupure, rafale de compteurs).</summary>
        public event Action<HostEvent, HostEvent>? EventUpdated
        {
            add { lock (_gate) { _updated += value; } }
            remove { lock (_gate) { _updated -= value; } }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _raised = null;
                _updated = null;
            }

            _poller.EventRaised -= OnRaised;
            _poller.EventUpdated -= OnUpdated;
            _owner.Release(_poller);
        }

        private void OnRaised(object? sender, HostEventArgs e)
        {
            EventHandler<HostEventArgs>? handler;
            lock (_gate)
            {
                handler = _disposed ? null : _raised;
            }

            handler?.Invoke(this, e);
        }

        private void OnUpdated(HostEvent old, HostEvent next)
        {
            Action<HostEvent, HostEvent>? handler;
            lock (_gate)
            {
                handler = _disposed ? null : _updated;
            }

            handler?.Invoke(old, next);
        }
    }
}

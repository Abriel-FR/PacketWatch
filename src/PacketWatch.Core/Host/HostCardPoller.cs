using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.Routing;

namespace PacketWatch.Core.Host;

/// <summary>Sources du relevé du poste (lot 27), derrière des interfaces internes : faux en test, pas d'attente réelle.</summary>
/// <param name="Cards">Relevé des cartes.</param>
/// <param name="Neighbors">Table des voisins (lot 16a) : MAC de la passerelle.</param>
/// <param name="Vendors">Fabricant d'après la MAC (lot 16a).</param>
/// <param name="Wifi">État Wi-Fi <c>current_connection</c> (lot 16b), sans balayage.</param>
/// <param name="NetworkChanges">Déclencheur anticipé (<c>NetworkChange</c>) ; <c>null</c> : relevé périodique seul.</param>
internal sealed record HostSources(
    IHostCardReader Cards,
    INeighborTable Neighbors,
    IMacVendorLookup Vendors,
    IHostWifiReader Wifi,
    Func<INetworkChangeMonitor?>? NetworkChanges = null);

/// <summary>
/// Relevé d'une carte, partagé entre les onglets (plan V3 §A3, lot 27) : toutes les <see cref="HostOptions.PollInterval"/>
/// et immédiatement sur <c>NetworkChange</c>. Produit les <see cref="HostEvent"/> de la carte (lien, vitesse, adresses,
/// passerelle, DNS, bail DHCP, compteurs, MAC de la passerelle, Wi-Fi, veille) avec anti-rebond.
/// </summary>
/// <remarks>
/// <para>Un relevé à la fois (verrou de relevé) ; l'état est lu sous un second verrou court par <see cref="Current"/> et
/// <see cref="GetEvents"/>. Les événements sont levés après le calcul, hors du verrou d'état, dans l'ordre.</para>
/// <para>Un événement déjà levé peut être complété ensuite (« Lien coupé » reçoit sa durée au retour du lien, une rafale de
/// compteurs s'enrichit pendant 10 s) : <see cref="GetEvents"/> rend la version complétée, <see cref="EventUpdated"/> le signale.</para>
/// </remarks>
internal sealed class HostCardPoller : IDisposable
{
    internal const int MaxEvents = 5000;

    private readonly HostOptions _options;
    private readonly HostSources _sources;
    private readonly TimeProvider _time;
    private readonly object _pollGate = new();
    private readonly object _stateGate = new();
    private readonly List<HostEvent> _events = [];
    private readonly ITimer? _timer;
    private readonly INetworkChangeMonitor? _networkChanges;

    private bool _disposed;
    private HostSnapshot? _current;
    private HostCardReading? _last;
    private HostCardReading? _baseline;      // dernier relevé « lien établi et stable » : référence des adresses, DNS, vitesse
    private DateTimeOffset? _lastPollAt;
    private DateTimeOffset _absorbUntil = DateTimeOffset.MinValue;
    private string? _name;
    private bool _missing;
    private InterfaceKind _kind = InterfaceKind.Unknown;

    // Anti-rebond du lien.
    private DateTimeOffset? _episodeStart;
    private DateTimeOffset? _episodeUpAt;
    private int _episodeDowns;
    private EpisodeOrigin _episodeOrigin;
    private HostEvent? _episodeDown;

    // Rafale de compteurs.
    private HostEvent? _burst;
    private DateTimeOffset _burstUntil;

    // MAC de la passerelle.
    private DateTimeOffset? _lastMacAt;
    private IPAddress? _macGateway;
    private string? _mac;
    private string? _vendor;

    // Wi-Fi.
    private DateTimeOffset? _lastWifiAt;
    private HostWifiState? _wifi;
    private DateTimeOffset? _weakSince;
    private bool _weakReported;

    private enum EpisodeOrigin
    {
        /// <summary>« Lien coupé » levé.</summary>
        DownRaised,
        /// <summary>Coupure dans les 2 s qui suivent un retour de veille : absorbée.</summary>
        Absorbed,
        /// <summary>Carte déjà coupée au premier relevé.</summary>
        Initial,
    }

    /// <param name="interfaceId">Carte relevée.</param>
    /// <param name="options">Réglages (ceux du premier onglet qui l'a demandée).</param>
    /// <param name="sources">Sources du relevé.</param>
    /// <param name="time">Horloge (fausse en test).</param>
    /// <param name="autoPoll"><c>false</c> (tests) : ni minuterie ni <c>NetworkChange</c>, relevés par <see cref="Poll"/>.</param>
    public HostCardPoller(string interfaceId, HostOptions options, HostSources sources, TimeProvider time, bool autoPoll = true)
    {
        InterfaceId = interfaceId ?? throw new ArgumentNullException(nameof(interfaceId));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _sources = sources ?? throw new ArgumentNullException(nameof(sources));
        _time = time ?? throw new ArgumentNullException(nameof(time));

        Poll(); // premier relevé : Current disponible dès l'acquisition

        if (autoPoll)
        {
            try
            {
                _networkChanges = sources.NetworkChanges?.Invoke();
                if (_networkChanges is not null)
                {
                    _networkChanges.NetworkChanged += OnNetworkChanged;
                }
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("PacketWatch : NetworkChange indisponible pour le relevé du poste : {0}", ex.Message);
            }

            _timer = time.CreateTimer(_ => Poll(), null, options.PollInterval, options.PollInterval);
        }
    }

    public string InterfaceId { get; }

    public HostOptions Options => _options;

    /// <summary>Relevés effectués (journal, tests).</summary>
    public int PollCount { get; private set; }

    public HostSnapshot? Current
    {
        get { lock (_stateGate) { return _current; } }
    }

    public event EventHandler<HostEventArgs>? EventRaised;

    /// <summary>Événement déjà levé, complété (ancienne version, nouvelle version).</summary>
    public event Action<HostEvent, HostEvent>? EventUpdated;

    public IReadOnlyList<HostEvent> GetEvents(DateTimeOffset since)
    {
        lock (_stateGate)
        {
            return _events.Where(e => e.Timestamp >= since).ToArray();
        }
    }

    /// <summary>Relevé immédiat (minuterie, <c>NetworkChange</c>, tests). Ne lève jamais d'exception.</summary>
    public void Poll()
    {
        lock (_pollGate)
        {
            if (_disposed)
            {
                return;
            }

            var raised = new List<HostEvent>();
            var updated = new List<(HostEvent Old, HostEvent New)>();
            try
            {
                lock (_stateGate)
                {
                    PollCore(_time.GetUtcNow(), raised, updated);
                }
            }
            catch (Exception ex)
            {
                Trace.TraceError("PacketWatch : relevé du poste ({0}) : {1}", InterfaceId, ex);
            }

            foreach (var (old, @new) in updated)
            {
                try
                {
                    EventUpdated?.Invoke(old, @new);
                }
                catch (Exception ex)
                {
                    Trace.TraceError("PacketWatch : abonné EventUpdated : {0}", ex);
                }
            }

            foreach (var e in raised)
            {
                Trace.TraceInformation("PacketWatch : poste ({0}) : {1}", _name ?? InterfaceId, HostText.Label(e));
                try
                {
                    EventRaised?.Invoke(this, new HostEventArgs(e));
                }
                catch (Exception ex)
                {
                    Trace.TraceError("PacketWatch : abonné EventRaised : {0}", ex);
                }
            }
        }
    }

    public void Dispose()
    {
        lock (_pollGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        if (_networkChanges is not null)
        {
            _networkChanges.NetworkChanged -= OnNetworkChanged;
            try
            {
                _networkChanges.Dispose();
            }
            catch (Exception ex)
            {
                Trace.TraceError("PacketWatch : libération NetworkChange : {0}", ex);
            }
        }

        _timer?.Dispose();
        EventRaised = null;
        EventUpdated = null;
    }

    private void OnNetworkChanged() => Poll();

    // ------------------------------------------------------------------ Calcul (sous verrou d'état)

    private void PollCore(DateTimeOffset now, List<HostEvent> raised, List<(HostEvent, HostEvent)> updated)
    {
        PollCount++;

        // Trou d'horloge : retour de veille ; changements d'état des 2 s suivantes absorbés.
        var gap = _lastPollAt is { } lp ? now - lp : (TimeSpan?)null;
        var sleep = gap > _options.SleepGapThreshold;
        if (sleep)
        {
            Raise(new HostEvent(now, HostEventKind.ResumedFromSleep, string.Empty) { Duration = gap }, raised);
            _absorbUntil = now + _options.DebounceWindow;
        }

        var absorbing = now <= _absorbUntil;
        var read = SafeRead();
        _missing = read is null;
        var reading = read ?? HostCardReading.Missing(InterfaceId, _name, _kind);
        _name = reading.Name;
        _kind = reading.Kind;

        var previous = _last;
        if (previous is null)
        {
            if (!reading.IsUp)
            {
                OpenEpisode(now, EpisodeOrigin.Initial, 0);
            }
        }
        else
        {
            Link(previous, reading, now, absorbing, raised);
        }

        CloseEpisodeIfStable(reading, now, raised, updated);

        if (reading.IsUp && _episodeStart is null)
        {
            if (_baseline is not null && !absorbing)
            {
                CompareStable(_baseline, reading, now, raised);
            }

            _baseline = reading;
        }

        if (previous is not null)
        {
            if (previous.IsUp && reading.IsUp && !sleep && !absorbing)
            {
                Dhcp(previous, reading, gap!.Value, now, raised);
            }

            Counters(previous, reading, now, raised, updated);
        }

        GatewayMac(reading, now, raised);
        Wifi(reading, now, absorbing, raised);

        _last = reading;
        _lastPollAt = now;
        _current = Snapshot(reading, now);
    }

    private HostCardReading? SafeRead()
    {
        try
        {
            return _sources.Cards.Read(InterfaceId);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("PacketWatch : lecture de la carte {0} : {1}", InterfaceId, ex.Message);
            return null;
        }
    }

    // ---- Lien (anti-rebond : oscillations < 2 s regroupées)

    private void Link(HostCardReading previous, HostCardReading reading, DateTimeOffset now, bool absorbing, List<HostEvent> raised)
    {
        if (previous.IsUp && !reading.IsUp)
        {
            if (_episodeStart is not null)
            {
                _episodeDowns++;     // nouvelle coupure moins de 2 s après le retour : même épisode
                _episodeUpAt = null;
            }
            else if (absorbing)
            {
                OpenEpisode(now, EpisodeOrigin.Absorbed, 1);
            }
            else
            {
                OpenEpisode(now, EpisodeOrigin.DownRaised, 1);
                _episodeDown = Raise(new HostEvent(now, HostEventKind.LinkDown, InterfaceId, HostText.Speed(previous.SpeedBitsPerSecond)), raised);
            }
        }
        else if (!previous.IsUp && reading.IsUp)
        {
            if (_episodeStart is null)
            {
                OpenEpisode(now, EpisodeOrigin.Initial, 0);
            }

            _episodeUpAt = now;
        }
        else if (!reading.IsUp && _episodeOrigin == EpisodeOrigin.Absorbed && _episodeStart is not null && !absorbing && _episodeUpAt is null)
        {
            // Coupure survenue au réveil et toujours là après la fenêtre d'absorption : on la signale.
            _episodeOrigin = EpisodeOrigin.DownRaised;
            _episodeDown = Raise(new HostEvent(now, HostEventKind.LinkDown, InterfaceId), raised);
        }
    }

    private void OpenEpisode(DateTimeOffset now, EpisodeOrigin origin, int downs)
    {
        _episodeStart = now;
        _episodeUpAt = null;
        _episodeDowns = downs;
        _episodeOrigin = origin;
        _episodeDown = null;
    }

    private void CloseEpisodeIfStable(HostCardReading reading, DateTimeOffset now, List<HostEvent> raised, List<(HostEvent, HostEvent)> updated)
    {
        if (_episodeStart is not { } start || _episodeUpAt is not { } up || !reading.IsUp || now - up < _options.DebounceWindow)
        {
            return;
        }

        var duration = up - start;
        var count = Math.Max(1, _episodeDowns);
        switch (_episodeOrigin)
        {
            case EpisodeOrigin.DownRaised when _episodeDown is { } down:
                Replace(down, down with { Duration = duration, Count = count }, updated);
                Raise(new HostEvent(up, HostEventKind.LinkUp, InterfaceId, null, HostText.Speed(reading.SpeedBitsPerSecond))
                {
                    Duration = duration,
                    Count = count,
                }, raised);
                break;

            case EpisodeOrigin.Absorbed when up <= _absorbUntil:
                _baseline = null; // retour de veille : l'état relu au réveil devient la référence, sans événement
                break;

            case EpisodeOrigin.Absorbed:
            case EpisodeOrigin.Initial:
                Raise(new HostEvent(up, HostEventKind.LinkUp, InterfaceId, null, HostText.Speed(reading.SpeedBitsPerSecond)), raised);
                break;
        }

        _episodeStart = null;
        _episodeUpAt = null;
        _episodeDowns = 0;
        _episodeDown = null;
    }

    // ---- Vitesse, adresses, passerelle, DNS (comparés au dernier état stable, lien établi)

    private void CompareStable(HostCardReading before, HostCardReading now, DateTimeOffset at, List<HostEvent> raised)
    {
        if (before.SpeedBitsPerSecond is { } s0 && now.SpeedBitsPerSecond is { } s1 && s0 != s1)
        {
            Raise(new HostEvent(at, HostEventKind.SpeedChanged, InterfaceId, HostText.Speed(s0), HostText.Speed(s1)), raised);
        }

        var a0 = StableAddresses(before);
        var a1 = StableAddresses(now);
        if (!a0.SequenceEqual(a1, StringComparer.Ordinal))
        {
            Raise(new HostEvent(at, HostEventKind.AddressChanged, InterfaceId, HostText.List(a0), HostText.List(a1)), raised);
        }

        var g0 = Gateways(before);
        var g1 = Gateways(now);
        if (!g0.SequenceEqual(g1, StringComparer.Ordinal))
        {
            Raise(new HostEvent(at, HostEventKind.GatewayChanged, InterfaceId, HostText.List(g0), HostText.List(g1)), raised);
        }

        var d0 = Sorted(before.DnsServers);
        var d1 = Sorted(now.DnsServers);
        if (!d0.SequenceEqual(d1, StringComparer.Ordinal))
        {
            Raise(new HostEvent(at, HostEventKind.DnsChanged, InterfaceId, HostText.List(d0), HostText.List(d1)), raised);
        }
    }

    /// <summary>IPv4 + IPv6 non temporaires, hors lien local (les IPv6 temporaires tournent seules).</summary>
    internal static string[] StableAddresses(HostCardReading r) => Sorted(r.Addresses.Where(a => a.IsStable).Select(a => a.Address));

    private static string[] Gateways(HostCardReading r) =>
        Sorted(r.Gateways.Where(g => !g.Equals(IPAddress.Any) && !g.Equals(IPAddress.IPv6Any)));

    private static string[] Sorted(IEnumerable<IPAddress> addresses) => addresses
        .OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
        .Select(a => a.ToString())
        .Distinct(StringComparer.Ordinal)
        .OrderBy(a => a.Contains(':') ? 1 : 0)
        .ThenBy(a => a, StringComparer.Ordinal)
        .ToArray();

    // ---- Bail DHCP

    private void Dhcp(HostCardReading previous, HostCardReading reading, TimeSpan gap, DateTimeOffset now, List<HostEvent> raised)
    {
        if (!_sources.Cards.SupportsDhcp || reading.DhcpEnabled != true || previous.DhcpEnabled != true)
        {
            return;
        }

        if (previous.LeaseSeconds is { } before && reading.LeaseSeconds is { } after
            && after > before + (long)Math.Ceiling(gap.TotalSeconds) + 10)
        {
            Raise(new HostEvent(now, HostEventKind.DhcpRenewed, InterfaceId, HostText.Lease(before), HostText.Lease(after)), raised);
        }
    }

    // ---- Compteurs d'erreurs (une rafale = un événement, complété pendant 10 s)

    private void Counters(HostCardReading previous, HostCardReading reading, DateTimeOffset now, List<HostEvent> raised,
                          List<(HostEvent, HostEvent)> updated)
    {
        if (!previous.Counters.IsAvailable || !reading.Counters.IsAvailable)
        {
            return;
        }

        var delta = reading.Counters.Minus(previous.Counters);
        if (delta.Total <= 0)
        {
            return;
        }

        if (_burst is { } burst && now <= _burstUntil)
        {
            var sum = Add(burst.CounterDelta ?? AdapterCounters.Unavailable, delta);
            var next = burst with { Count = burst.Count + 1, CounterDelta = sum, Current = HostText.Counters(sum) };
            Replace(burst, next, updated);
            _burst = next;
            return;
        }

        _burst = Raise(new HostEvent(now, HostEventKind.AdapterErrors, InterfaceId, null, HostText.Counters(delta)) { CounterDelta = delta }, raised);
        _burstUntil = now + _options.CounterBurstWindow;
    }

    internal static AdapterCounters Add(AdapterCounters a, AdapterCounters b) => new(
        Sum(a.ReceivedErrors, b.ReceivedErrors),
        Sum(a.ReceivedDiscarded, b.ReceivedDiscarded),
        Sum(a.SentErrors, b.SentErrors),
        Sum(a.SentDiscarded, b.SentDiscarded));

    private static long? Sum(long? x, long? y) => x is null && y is null ? null : (x ?? 0) + (y ?? 0);

    // ---- MAC de la passerelle (IPv4, toutes les 5 s)

    private void GatewayMac(HostCardReading reading, DateTimeOffset now, List<HostEvent> raised)
    {
        if (_lastMacAt is { } last && now - last < _options.GatewayMacInterval)
        {
            return;
        }

        _lastMacAt = now;
        var gateway = reading.IsUp ? reading.GatewayV4 : null;
        if (gateway is null)
        {
            return; // pas de passerelle IPv4 (lien coupé) : MAC connue conservée pour la comparaison au retour
        }

        string? mac = null;
        System.Net.NetworkInformation.PhysicalAddress? physical = null;
        try
        {
            var entry = _sources.Neighbors.GetEntries(reading.IPv4Index).FirstOrDefault(e => e.Address.Equals(gateway));
            physical = entry?.Mac;
            mac = physical is null ? null : HostText.Mac(physical.GetAddressBytes());
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("PacketWatch : table des voisins : {0}", ex.Message);
        }

        if (mac is null)
        {
            return; // entrée absente ce tour-ci : rien de concluant
        }

        if (gateway.Equals(_macGateway) && _mac is { } old && !string.Equals(old, mac, StringComparison.OrdinalIgnoreCase))
        {
            Raise(new HostEvent(now, HostEventKind.GatewayMacChanged, InterfaceId, old, mac), raised);
        }

        if (!string.Equals(_mac, mac, StringComparison.OrdinalIgnoreCase) || !gateway.Equals(_macGateway))
        {
            _vendor = null;
            try
            {
                _vendor = physical is null ? null : _sources.Vendors.Lookup(physical).Vendor;
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("PacketWatch : fabricant de la passerelle : {0}", ex.Message);
            }
        }

        _macGateway = gateway;
        _mac = mac;
    }

    // ---- Wi-Fi (toutes les 5 s, sans balayage)

    private void Wifi(HostCardReading reading, DateTimeOffset now, bool absorbing, List<HostEvent> raised)
    {
        if (reading.Kind != InterfaceKind.WiFi || (_lastWifiAt is { } last && now - last < _options.WifiInterval))
        {
            return;
        }

        _lastWifiAt = now;
        HostWifiState? state;
        try
        {
            state = _sources.Wifi.Read(InterfaceId);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("PacketWatch : lecture Wi-Fi : {0}", ex.Message);
            state = null;
        }

        if (state is null)
        {
            return; // illisible (service arrêté, localisation refusée) : rien de concluant
        }

        var previous = _wifi;
        if (previous is not null && !absorbing
            && (previous.IsConnected != state.IsConnected
                || !string.Equals(previous.Bssid, state.Bssid, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(previous.Ssid, state.Ssid, StringComparison.Ordinal)))
        {
            Raise(new HostEvent(now, HostEventKind.WifiAccessPointChanged, InterfaceId, HostText.Wifi(previous), HostText.Wifi(state)), raised);
        }

        _wifi = state;
        if (state.IsConnected && state.RssiDbm is { } rssi && rssi < _options.WeakSignalDbm)
        {
            _weakSince ??= now;
            if (!_weakReported && now - _weakSince.Value >= _options.WeakSignalDuration)
            {
                _weakReported = true;
                Raise(new HostEvent(now, HostEventKind.WifiSignalWeak, InterfaceId, null, HostText.Dbm(rssi))
                {
                    Duration = now - _weakSince.Value,
                }, raised);
            }
        }
        else
        {
            _weakSince = null;
            _weakReported = false;
        }
    }

    // ---- Outils

    private HostSnapshot Snapshot(HostCardReading r, DateTimeOffset now)
    {
        var gateways = r.Gateways.Where(g => !g.Equals(IPAddress.Any) && !g.Equals(IPAddress.IPv6Any)).ToArray();
        var hasGatewayV4 = r.GatewayV4 is not null && r.GatewayV4.Equals(_macGateway);
        return new HostSnapshot(
            now,
            InterfaceId,
            _missing ? null : r.Name,
            r.Kind,
            r.IsUp,
            r.SpeedBitsPerSecond,
            r.Addresses.Select(a => a.Address).ToArray(),
            gateways,
            r.DnsServers.ToArray(),
            r.DhcpEnabled == true ? r.DhcpServer : null,
            hasGatewayV4 ? _mac : null,
            hasGatewayV4 ? _vendor : null,
            r.Kind == InterfaceKind.Vpn,
            r.Kind == InterfaceKind.WiFi ? _wifi : null,
            r.Counters);
    }

    private HostEvent Raise(HostEvent e, List<HostEvent> raised)
    {
        _events.Add(e);
        if (_events.Count > MaxEvents)
        {
            _events.RemoveRange(0, _events.Count - MaxEvents);
        }

        raised.Add(e);
        return e;
    }

    private void Replace(HostEvent old, HostEvent next, List<(HostEvent, HostEvent)> updated)
    {
        var i = _events.FindLastIndex(e => ReferenceEquals(e, old));
        if (i >= 0)
        {
            _events[i] = next;
        }

        updated.Add((old, next));
    }
}

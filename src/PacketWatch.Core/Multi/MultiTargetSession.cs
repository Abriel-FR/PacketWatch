using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Host;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Multi;

/// <summary>Composants assemblés par <see cref="MultiTargetSessionFactory"/> pour un multi-cibles. Ajouté au lot 29.</summary>
internal sealed record MultiComponents(
    IDestinationResolver Resolver,
    IRouteResolver Routes,
    ISignalClassifier Classifier,
    Func<IPingSender> AutomaticSender,
    Func<SourceBinding, IPingSender>? BoundSender,
    PingSenderPolicy Policy,
    IInterfaceRouteResolver? InterfaceRoutes,
    IGatewayLocator? Gateways,
    IOperatorDiscovery? Operators,
    Func<INetworkChangeMonitor>? NetworkMonitor,
    TimeProvider Time,
    IHostMonitorRegistry? HostMonitors = null,
    Func<RouteInfo, string?>? HostInterfaceOf = null,
    bool AutoRun = true);

/// <summary>
/// Diagnostic multi-cibles (plan V3 §A2, lot 29) : couloirs Passerelle → Opérateur → Internet → Destination, un ping par couloir au même
/// instant à chaque tour (n° de tour commun = séquence de chaque magasin), statistiques par couloir, pertes simultanées, verdict,
/// ajout / retrait à chaud, carte imposée (envoi natif lié à la carte, comme un test), réseau perdu / rétabli, relevé du poste.
/// </summary>
/// <remarks>
/// <para>Un verrou unique sérialise tours, résultats, couloirs, marquages, états et événements (levés sous verrou, comme
/// <see cref="IMonitoringSession"/>) ; les envois et la découverte sont faits hors verrou.</para>
/// <para>Magasins : un <see cref="ResultStore"/> par couloir, indexé par tour. Un couloir ajouté à chaud reçoit, pour les tours
/// antérieurs, des emplacements « absents » (<see cref="ProbeStatus.Pending"/>, <c>OffsetMs</c> = −1) à ignorer (tour &lt;
/// <see cref="LaneSnapshot.FirstRound"/>) ; un couloir sans adresse (résolution impossible) ne reçoit que de tels emplacements.</para>
/// <para>« Réseau indisponible » : compté comme dans un test dans les statistiques cumulées du couloir, mais jamais dans la fenêtre,
/// les pertes simultanées ni le verdict (une carte perdue n'est pas une perte à localiser).</para>
/// </remarks>
internal sealed class MultiTargetSession : IMultiTargetSession
{
    /// <summary>Délai minimal entre deux revérifications de route déclenchées par un « réseau indisponible ».</summary>
    internal const int UnavailableRecheckMs = 1000;

    private const int AbsentOffset = -1;

    private readonly object _gate = new();
    private readonly MultiComponents _c;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationTokenSource _abort = new();
    private readonly List<Lane> _lanes = [];
    private readonly List<int> _roundOffsets = [];
    private readonly Dictionary<int, int> _outstanding = [];
    private readonly HashSet<Task> _inFlight = [];
    private readonly List<IDisposable> _senders = [];
    private readonly List<SessionMarker> _markers = [];

    private SessionState _state = SessionState.Idle;
    private SessionInfo? _info;
    private PingSenderChoice _choice;
    private IPingSender? _sharedSender;
    private INetworkChangeMonitor? _monitor;
    private HostMonitor? _host;
    private long _clockStart;
    private int _finishedRounds;
    private int _customCount;
    private int _lastUnavailableCheckMs = int.MinValue;
    private LocalizationZone? _loggedZone;
    private bool _paused;
    private bool _saved;
    private bool _stopping;
    private bool _disposed;
    private TaskCompletionSource? _resume;
    private CancellationTokenSource? _loopCts;
    private Task _loop = Task.CompletedTask;
    private Task? _stopTask;

    public MultiTargetSession(MultiTargetOptions options, MultiComponents components)
    {
        Options = options ?? throw new ArgumentNullException(nameof(options));
        _c = components ?? throw new ArgumentNullException(nameof(components));
    }

    public MultiTargetOptions Options { get; }

    public SessionState State
    {
        get { lock (_gate) { return _state; } }
    }

    public SessionInfo? Info
    {
        get { lock (_gate) { return _info; } }
    }

    public IReadOnlyList<LaneDefinition> Lanes
    {
        get { lock (_gate) { return _lanes.Select(l => l.Definition).ToArray(); } }
    }

    public IResultStore? GetResults(string laneId)
    {
        lock (_gate)
        {
            return _lanes.FirstOrDefault(l => l.Definition.Id == laneId)?.Store;
        }
    }

    public MultiSnapshot Snapshot
    {
        get
        {
            try
            {
                lock (_gate)
                {
                    return BuildSnapshot();
                }
            }
            catch (Exception ex)
            {
                ReportError(ex);
                return MultiSnapshot.Empty;
            }
        }
    }

    public IReadOnlyList<SessionMarker> GetMarkers()
    {
        lock (_gate)
        {
            return _markers.ToArray();
        }
    }

    public IHostMonitor? Host
    {
        get { lock (_gate) { return _host; } }
    }

    public bool IsSaved
    {
        get { lock (_gate) { return _saved; } }
    }

    public void MarkSaved()
    {
        lock (_gate)
        {
            _saved = true;
        }
    }

    /// <summary>Tours lancés (prochain numéro de tour).</summary>
    internal int NextRound
    {
        get { lock (_gate) { return _roundOffsets.Count; } }
    }

    public event EventHandler<MultiRoundEventArgs>? RoundCompleted;

    public event EventHandler<SessionStateChangedEventArgs>? StateChanged;

    public event EventHandler<SessionMarkerEventArgs>? MarkerAdded;

    public event EventHandler? LanesChanged;

    // ------------------------------------------------------------------ Démarrage

    public async Task<StartError> StartAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await StartCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            ReportError(ex);
            return AbortStart(StartError.InvalidState);
        }
    }

    private async Task<StartError> StartCoreAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_state != SessionState.Idle || _disposed)
            {
                return StartError.InvalidState;
            }

            SetState(SessionState.Starting);
        }

        if (!MonitoringSession.AreValid(Options.Probe))
        {
            return AbortStart(StartError.InvalidOptions);
        }

        var destination = Options.Destination?.Trim() ?? string.Empty;
        if (destination.Length == 0)
        {
            return AbortStart(StartError.EmptyDestination);
        }

        var card = Options.SourceInterface;
        var choice = card is null ? PingSenderChoice.DotNet : _c.Policy.Choose(card);
        if (choice == PingSenderChoice.Native && _c.BoundSender is null)
        {
            choice = PingSenderChoice.Unsupported;
        }

        if (card is not null && (choice == PingSenderChoice.Unsupported || _c.InterfaceRoutes is null))
        {
            return AbortStart(StartError.InterfaceSelectionUnsupported);
        }

        var family = MonitoringSession.EffectiveFamily(Options.Family, card);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);

        var resolution = await ResolveSafeAsync(destination, family, linked.Token).ConfigureAwait(false);
        if (linked.IsCancellationRequested)
        {
            return AbortStart(StartError.Cancelled);
        }

        if (!resolution.Success)
        {
            return AbortStart(resolution.Error switch
            {
                ResolutionError.Empty => StartError.EmptyDestination,
                ResolutionError.InvalidInput => StartError.InvalidDestination,
                ResolutionError.NoAddressForFamily when family != Options.Family => StartError.InterfaceNoAddressForFamily,
                ResolutionError.NoAddressForFamily => StartError.NoAddressForFamily,
                _ => StartError.ResolutionFailed,
            });
        }

        var target = resolution.Address!;
        InterfaceRoute? cardRoute = null;
        if (card is not null)
        {
            cardRoute = ResolveCard(card, target);
            var cardError = MonitoringSession.ToStartError(cardRoute.Status);
            if (cardError == StartError.None && choice == PingSenderChoice.DotNet && !cardRoute.ViaAutomaticRoute)
            {
                cardError = StartError.InterfaceSelectionUnsupported; // --ping-dotnet : la route automatique ne passe pas par la carte
            }

            if (cardError != StartError.None)
            {
                return AbortStart(cardError);
            }
        }

        var bound = card is not null && choice == PingSenderChoice.Native;
        RouteInfo? route;
        ThresholdProfile profile;
        try
        {
            route = bound ? cardRoute!.Route : _c.Routes.Resolve(target);
            profile = _c.Classifier.SelectProfile(target);
        }
        catch (Exception ex)
        {
            ReportError(ex);
            return AbortStart(StartError.ResolutionFailed);
        }

        // Couloirs : imposés tels quels, ou proposition par défaut (passerelle, opérateur par découverte TTL, Internet, destination).
        List<(LaneDefinition Lane, IPAddress? Address)> definitions;
        if (Options.Lanes is { } imposed)
        {
            definitions = await ResolveImposedAsync(imposed, destination, target, family, linked.Token).ConfigureAwait(false);
        }
        else
        {
            var gateway = LocateGateway(route, cardRoute?.Card ?? card, target.AddressFamily);
            IPAddress? op = null;
            if (_c.Operators is { } operators)
            {
                var binding = bound ? new SourceBinding(cardRoute!.Source) : null;
                op = await DiscoverSafeAsync(operators, target, binding, linked.Token).ConfigureAwait(false);
            }

            definitions = MultiTargetBuilder.BuildDefault(destination, target, gateway, op)
                .Select(d => (d.Lane, (IPAddress?)d.Address)).ToList();
        }

        if (linked.IsCancellationRequested)
        {
            return AbortStart(StartError.Cancelled);
        }

        var lanes = new List<Lane>();
        foreach (var (definition, address) in definitions)
        {
            lanes.Add(CreateLane(definition, address, 0, bound ? card : null, choice));
        }

        lock (_gate)
        {
            if (_state != SessionState.Starting || _disposed)
            {
                DisposeLanes(lanes);
                return StartError.Cancelled; // arrêté ou libéré pendant la résolution
            }

            _choice = choice;
            _lanes.AddRange(lanes);
            _info = new SessionInfo(Options.Destination ?? string.Empty, target, profile, _c.Time.GetLocalNow(), route)
            {
                SourceInterface = cardRoute?.Card,
                Gateway = cardRoute?.Gateway,
                Implementation = bound ? PingImplementation.Native : PingImplementation.DotNet,
            };
            _clockStart = _c.Time.GetTimestamp();
        }

        Trace.TraceInformation("PacketWatch : multi-cibles démarré : {0} ({1}) · {2}",
            destination, target, card is null ? "automatique" : card.Name);
        Trace.TraceInformation("PacketWatch : multi-cibles : couloirs {0}", Describe(lanes));

        try
        {
            _monitor = _c.NetworkMonitor?.Invoke();
            if (_monitor is not null)
            {
                _monitor.NetworkChanged += OnNetworkChanged;
            }
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }

        StartHost(route, bound ? card : null);

        lock (_gate)
        {
            if (_state != SessionState.Starting || _disposed)
            {
                return StartError.Cancelled;
            }

            SetState(SessionState.Running);
            Raise(LanesChanged, EventArgs.Empty);
            if (_c.AutoRun)
            {
                _loopCts = new CancellationTokenSource();
                var token = _loopCts.Token;
                _loop = Task.Run(() => RunLoopAsync(token), CancellationToken.None);
            }
        }

        return StartError.None;
    }

    private async Task<ResolutionResult> ResolveSafeAsync(string input, AddressFamilyPreference family, CancellationToken token)
    {
        try
        {
            return await _c.Resolver.ResolveAsync(input, family, token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (ex is not OperationCanceledException)
            {
                ReportError(ex);
            }

            return ResolutionResult.Fail(ResolutionError.Failed);
        }
    }

    private InterfaceRoute ResolveCard(SourceInterface card, IPAddress target)
    {
        try
        {
            return _c.InterfaceRoutes!.Resolve(card, target);
        }
        catch (Exception ex)
        {
            ReportError(ex);
            return InterfaceRoute.Fail(InterfaceRouteStatus.Unavailable, card);
        }
    }

    private CardGateway LocateGateway(RouteInfo? route, SourceInterface? card, AddressFamily family)
    {
        try
        {
            return _c.Gateways?.Locate(route, card, family) ?? CardGateway.None;
        }
        catch (Exception ex)
        {
            ReportError(ex);
            return CardGateway.None;
        }
    }

    private async Task<IPAddress?> DiscoverSafeAsync(IOperatorDiscovery operators, IPAddress target, SourceBinding? binding, CancellationToken token)
    {
        try
        {
            return await operators.FindAsync(target, binding, token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (ex is not OperationCanceledException)
            {
                ReportError(ex);
            }

            return null;
        }
    }

    /// <summary>Couloirs imposés : tels quels (6 au plus), résolus un par un ; destination ajoutée en dernier si absente.</summary>
    private async Task<List<(LaneDefinition, IPAddress?)>> ResolveImposedAsync(
        IReadOnlyList<LaneDefinition> imposed, string destination, IPAddress target, AddressFamilyPreference family, CancellationToken token)
    {
        var list = new List<(LaneDefinition, IPAddress?)>();
        var hasDestination = imposed.Any(l => l.Role == LaneRole.Destination);
        var limit = MultiTargetOptions.MaxLanes - (hasDestination ? 0 : 1);
        foreach (var lane in imposed.Where(l => l is not null).Take(limit))
        {
            if (lane.Role == LaneRole.Destination)
            {
                list.Add((lane, target));
                continue;
            }

            var r = await ResolveSafeAsync(lane.Target ?? string.Empty, family, token).ConfigureAwait(false);
            if (!r.Success)
            {
                Trace.TraceWarning("PacketWatch : multi-cibles : couloir {0} ({1}) non résolu : {2}", lane.Id, lane.Target, r.Error);
            }

            list.Add((lane, r.Address));
        }

        if (!hasDestination)
        {
            list.Add((new LaneDefinition(MultiTargetBuilder.DestinationId, LaneRole.Destination, destination, destination), target));
        }

        return list;
    }

    private void StartHost(RouteInfo? route, SourceInterface? card)
    {
        if (!Options.Host.Enabled || _c.HostMonitors is not { } registry)
        {
            return;
        }

        HostMonitor? host = null;
        try
        {
            var locate = _c.HostInterfaceOf ?? (registry is HostMonitorRegistry r ? r.FindInterfaceId : _ => null);
            host = new HostMonitor(registry, Options.Host, locate, _c.Time, card);
            host.EventRaised += OnHostEvent;
            lock (_gate)
            {
                if (_state != SessionState.Starting || _disposed)
                {
                    host.EventRaised -= OnHostEvent;
                    host.Dispose();
                    return;
                }

                _host = host;
            }

            host.Start(route);
        }
        catch (Exception ex)
        {
            ReportError(ex);
            if (host is not null)
            {
                host.EventRaised -= OnHostEvent;
                lock (_gate)
                {
                    if (ReferenceEquals(_host, host))
                    {
                        _host = null;
                    }
                }

                DisposeQuietly(host);
            }
        }
    }

    private StartError AbortStart(StartError error)
    {
        lock (_gate)
        {
            if (_state == SessionState.Starting)
            {
                SetState(SessionState.Idle);
            }
        }

        return error;
    }

    /// <summary>Crée un couloir (magasin, statistiques, envoi). Hors verrou ; <paramref name="card"/> non nul = envoi natif lié.</summary>
    private Lane CreateLane(LaneDefinition definition, IPAddress? address, int firstRound, SourceInterface? card, PingSenderChoice choice)
    {
        var lane = new Lane(definition, address, firstRound);
        if (address is null)
        {
            return lane;
        }

        lane.IsLan = SafeProfile(address).Kind == ThresholdProfileKind.Lan;
        try
        {
            if (card is not null && choice == PingSenderChoice.Native && _c.BoundSender is { } bound)
            {
                lane.Binding = new SourceBinding(SourceFor(card, address));
                lane.Sender = bound(lane.Binding);
                lock (_gate)
                {
                    _senders.Add(lane.Sender);
                }
            }
            else
            {
                lock (_gate)
                {
                    if (_sharedSender is null)
                    {
                        _sharedSender = _c.AutomaticSender();
                        _senders.Add(_sharedSender);
                    }

                    lane.Sender = _sharedSender;
                }
            }
        }
        catch (Exception ex)
        {
            ReportError(ex);
            lane.Sender = null;
        }

        return lane;
    }

    /// <summary>Source de la carte vers un couloir (lien local compris) ; à défaut, adresse de la carte dans la famille.</summary>
    private IPAddress? SourceFor(SourceInterface card, IPAddress address)
    {
        var route = ResolveCard(card, address);
        return route.IsOk ? route.Source : card.AddressFor(address.AddressFamily);
    }

    private ThresholdProfile SafeProfile(IPAddress address)
    {
        try
        {
            return _c.Classifier.SelectProfile(address);
        }
        catch (Exception ex)
        {
            ReportError(ex);
            return ThresholdProfile.Internet;
        }
    }

    // ------------------------------------------------------------------ Ajout / retrait à chaud

    public async Task<LaneError> AddLaneAsync(string target, CancellationToken cancellationToken = default)
    {
        try
        {
            return await AddLaneCoreAsync(target, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            ReportError(ex);
            return LaneError.ResolutionFailed;
        }
    }

    private async Task<LaneError> AddLaneCoreAsync(string target, CancellationToken cancellationToken)
    {
        var input = target?.Trim() ?? string.Empty;
        lock (_gate)
        {
            if (!IsActive)
            {
                return LaneError.InvalidState;
            }

            if (_lanes.Count >= MultiTargetOptions.MaxLanes)
            {
                return LaneError.TooManyLanes;
            }
        }

        if (input.Length == 0)
        {
            return LaneError.InvalidTarget;
        }

        var card = Options.SourceInterface;
        var family = MonitoringSession.EffectiveFamily(Options.Family, card);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var resolution = await ResolveSafeAsync(input, family, linked.Token).ConfigureAwait(false);
        if (linked.IsCancellationRequested)
        {
            return LaneError.InvalidState;
        }

        if (!resolution.Success)
        {
            return resolution.Error switch
            {
                ResolutionError.Empty or ResolutionError.InvalidInput => LaneError.InvalidTarget,
                ResolutionError.NoAddressForFamily => LaneError.NoAddressForFamily,
                _ => LaneError.ResolutionFailed,
            };
        }

        var address = resolution.Address!;
        PingSenderChoice choice;
        lock (_gate)
        {
            choice = _choice;
            if (_lanes.Any(l => l.Address is { } a && MultiTargetBuilder.Same(a, address)))
            {
                return LaneError.Duplicate;
            }
        }

        var bound = card is not null && choice == PingSenderChoice.Native;
        if (bound && ResolveCard(card!, address).Status == InterfaceRouteStatus.NoAddressForFamily)
        {
            return LaneError.NoAddressForFamily; // carte imposée sans adresse dans la famille de la cible
        }

        var id = $"c{Interlocked.Increment(ref _customCount)}";
        var lane = CreateLane(new LaneDefinition(id, LaneRole.Custom, input, input), address, 0, bound ? card : null, choice);
        lock (_gate)
        {
            if (!IsActive)
            {
                return LaneError.InvalidState;
            }

            if (_lanes.Count >= MultiTargetOptions.MaxLanes)
            {
                return LaneError.TooManyLanes;
            }

            if (_lanes.Any(l => l.Address is { } a && MultiTargetBuilder.Same(a, address)))
            {
                return LaneError.Duplicate;
            }

            // Tours alignés : premier tour = tour suivant ; tours antérieurs absents (jamais comptés en pertes).
            lane.FirstRound = _roundOffsets.Count;
            for (var r = 0; r < lane.FirstRound; r++)
            {
                lane.Store.Append(new ProbeResult(r, AbsentOffset, 0, ProbeStatus.Pending));
            }

            var rank = MultiTargetBuilder.Rank(LaneRole.Custom, lane.IsLan);
            var index = MultiTargetBuilder.InsertIndex(_lanes.Select(l => MultiTargetBuilder.Rank(l.Definition.Role, l.IsLan)).ToArray(), rank);
            _lanes.Insert(index, lane);
            _saved = false;
            Trace.TraceInformation("PacketWatch : multi-cibles : couloir ajouté {0} ({1}) au tour {2}", input, address, lane.FirstRound);
            Raise(LanesChanged, EventArgs.Empty);
        }

        return LaneError.None;
    }

    public LaneError RemoveLane(string laneId)
    {
        try
        {
            lock (_gate)
            {
                if (!IsActive)
                {
                    return LaneError.InvalidState;
                }

                var lane = _lanes.FirstOrDefault(l => l.Definition.Id == laneId);
                if (lane is null)
                {
                    return LaneError.UnknownLane;
                }

                if (lane.Definition.Role == LaneRole.Destination)
                {
                    return LaneError.CannotRemoveDestination;
                }

                lane.Removed = true;
                _lanes.Remove(lane);
                _saved = false;
                Trace.TraceInformation("PacketWatch : multi-cibles : couloir retiré {0} ({1})", lane.Definition.Label, lane.Address);
                Raise(LanesChanged, EventArgs.Empty);
                return LaneError.None;
            }
        }
        catch (Exception ex)
        {
            ReportError(ex);
            return LaneError.UnknownLane;
        }
    }

    // ------------------------------------------------------------------ Tours

    private async Task RunLoopAsync(CancellationToken token)
    {
        var interval = TimeSpan.FromMilliseconds(Options.Probe.IntervalMs);
        var deadline = TimeSpan.Zero;
        try
        {
            while (true)
            {
                TimeSpan wait;
                while ((wait = deadline - Elapsed()) > TimeSpan.FromMilliseconds(1))
                {
                    await Task.Delay(wait, _c.Time, token).ConfigureAwait(false);
                }

                Task? resume;
                lock (_gate)
                {
                    token.ThrowIfCancellationRequested();
                    resume = _paused ? _resume?.Task : null;
                }

                if (resume is not null)
                {
                    await resume.WaitAsync(token).ConfigureAwait(false);
                    deadline = Elapsed(); // reprise : tour immédiat, la cadence repart de cet instant
                    continue;
                }

                DispatchRound();
                deadline = ProbeScheduler.NextDeadline(deadline, interval, Elapsed());
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Arrêt demandé.
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
    }

    /// <summary>Tests (<see cref="MultiComponents.AutoRun"/> faux) : lance un tour et attend ses pings.</summary>
    internal async Task RunRoundAsync()
    {
        var sends = DispatchRound();
        await Task.WhenAll(sends).ConfigureAwait(false);
    }

    /// <summary>Un tour : un emplacement par couloir au même numéro, un ping par couloir résolu, au même instant.</summary>
    private Task[] DispatchRound()
    {
        var sends = new List<(Lane Lane, ProbeResult Pending)>();
        lock (_gate)
        {
            if (!IsActive || _paused)
            {
                return [];
            }

            var round = _roundOffsets.Count;
            var offset = NowOffsetMs();
            _roundOffsets.Add(offset);
            foreach (var lane in _lanes)
            {
                if (lane.Address is null || lane.Sender is null)
                {
                    lane.Store.Append(new ProbeResult(round, AbsentOffset, 0, ProbeStatus.Pending));
                    continue;
                }

                var pending = new ProbeResult(round, offset, 0, ProbeStatus.Pending);
                lane.Store.Append(pending);
                lane.Statistics.OnSent(lane.Rebase(pending));
                sends.Add((lane, pending));
            }

            _outstanding[round] = sends.Count;
            _saved = false;
            if (sends.Count == 0)
            {
                FinishRound(round);
            }
        }

        var tasks = new Task[sends.Count];
        var abort = _abort.Token;
        for (var i = 0; i < sends.Count; i++)
        {
            var (lane, pending) = sends[i];
            var task = Task.Run(() => ProbeAsync(lane, pending, abort), CancellationToken.None);
            tasks[i] = task;
            lock (_gate)
            {
                _inFlight.Add(task);
            }

            _ = task.ContinueWith(t => { lock (_gate) { _inFlight.Remove(t); } },
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        return tasks;
    }

    private async Task ProbeAsync(Lane lane, ProbeResult pending, CancellationToken abort)
    {
        PingOutcome outcome;
        try
        {
            outcome = await lane.Sender!.SendAsync(lane.Address!, Options.Probe.TimeoutMs, Options.Probe.PacketSize, abort).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (ex is not OperationCanceledException)
            {
                Trace.TraceError("PacketWatch : multi-cibles {0} tour {1} : {2}", lane.Definition.Id, pending.Sequence, ex);
            }

            outcome = new PingOutcome(ProbeStatus.Error, 0);
        }

        if (abort.IsCancellationRequested)
        {
            return; // multi-cibles libéré : plus personne n'écoute
        }

        var status = outcome.Status == ProbeStatus.Pending ? ProbeStatus.Error : outcome.Status;
        var result = pending with { Status = status, RttMs = status == ProbeStatus.Success ? outcome.RttMs : (ushort)0 };
        OnProbeCompleted(lane, result);
    }

    private void OnProbeCompleted(Lane lane, ProbeResult result)
    {
        var recheck = false;
        try
        {
            lock (_gate)
            {
                if (_disposed || _info is null)
                {
                    return;
                }

                if (!lane.Removed)
                {
                    lane.Store.Complete(result);
                    lane.Statistics.OnCompleted(lane.Rebase(result));
                    _saved = false;
                }

                if (_outstanding.TryGetValue(result.Sequence, out var left))
                {
                    if (left <= 1)
                    {
                        _outstanding.Remove(result.Sequence);
                        FinishRound(result.Sequence);
                    }
                    else
                    {
                        _outstanding[result.Sequence] = left - 1;
                    }
                }

                // Filet de sécurité si la notification système de changement réseau n'arrive pas.
                if (result.Status == ProbeStatus.NetworkUnavailable && _info.Route is not null
                    && (long)result.OffsetMs - _lastUnavailableCheckMs >= UnavailableRecheckMs)
                {
                    _lastUnavailableCheckMs = result.OffsetMs;
                    recheck = true;
                }
            }
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }

        if (recheck)
        {
            CheckRoute();
        }
    }

    /// <summary>Tour terminé (tous ses pings) : cumul des pertes simultanées, instantané, journal du verdict. Sous verrou.</summary>
    private void FinishRound(int round)
    {
        _finishedRounds++;
        var destination = _lanes.FindIndex(l => l.Definition.Role == LaneRole.Destination);
        if (destination >= 0)
        {
            var dst = _lanes[destination];
            if (Outcome(dst, round) == LaneOutcome.Lost)
            {
                foreach (var lane in _lanes)
                {
                    if (lane == dst)
                    {
                        continue;
                    }

                    var o = Outcome(lane, round);
                    if (o is LaneOutcome.Ok or LaneOutcome.Lost)
                    {
                        lane.SimultaneousBase++;
                        if (o == LaneOutcome.Lost)
                        {
                            lane.SimultaneousLost++;
                        }
                    }
                }
            }
        }

        var snapshot = BuildSnapshot();
        if (snapshot.Verdict.Zone != _loggedZone)
        {
            _loggedZone = snapshot.Verdict.Zone;
            Trace.TraceInformation("PacketWatch : multi-cibles : verdict {0} (couloir {1}, destination {2:0.##} %)",
                snapshot.Verdict.Zone, snapshot.Verdict.FirstLossyLaneId ?? "—", snapshot.Verdict.DestinationLossPercent);
        }

        Raise(RoundCompleted, new MultiRoundEventArgs(round, snapshot));
    }

    private static LaneOutcome Outcome(Lane lane, int round) =>
        LocalizationAnalyzer.Outcome(new LaneView(lane.Definition, lane.Store, lane.FirstRound, lane.Address is not null, lane.IsLan), round);

    /// <summary>Instantané (sous verrou) : statistiques, fenêtre, pertes simultanées, verdict.</summary>
    private MultiSnapshot BuildSnapshot()
    {
        if (_lanes.Count == 0)
        {
            return MultiSnapshot.Empty with { Rounds = _finishedRounds };
        }

        var views = _lanes.Select(l => new LaneView(l.Definition, l.Store, l.FirstRound, l.Address is not null, l.IsLan)).ToArray();
        var destination = _lanes.FindIndex(l => l.Definition.Role == LaneRole.Destination);
        var to = _roundOffsets.Count;
        var from = WindowStart();
        var windows = LocalizationAnalyzer.Window(views, destination, from, to);

        var hostEvents = false;
        if (_host is { } host)
        {
            try
            {
                hostEvents = host.GetEvents(_c.Time.GetUtcNow() - Options.VerdictWindow).Count > 0;
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("PacketWatch : multi-cibles : événements du poste : {0}", ex.Message);
            }
        }

        var verdict = LocalizationAnalyzer.Decide(views, windows, destination, Options,
            LocalizationAnalyzer.MinSamples(Options.VerdictWindow, Options.Probe.IntervalMs), hostEvents);

        var lanes = new LaneSnapshot[_lanes.Count];
        for (var i = 0; i < lanes.Length; i++)
        {
            var lane = _lanes[i];
            var isDestination = i == destination;
            lanes[i] = new LaneSnapshot(
                lane.Definition,
                lane.Address,
                lane.FirstRound,
                lane.Statistics.Snapshot(),
                windows[i].LossPercent,
                isDestination ? null : windows[i].SimultaneousPercent,
                isDestination || lane.SimultaneousBase == 0 ? null : lane.SimultaneousLost * 100.0 / lane.SimultaneousBase);
        }

        return new MultiSnapshot(_finishedRounds, lanes, verdict);
    }

    /// <summary>Premier tour de la fenêtre glissante (instant d'envoi &gt; dernier envoi − fenêtre).</summary>
    private int WindowStart()
    {
        if (_roundOffsets.Count == 0)
        {
            return 0;
        }

        var limit = (long)_roundOffsets[^1] - (long)Options.VerdictWindow.TotalMilliseconds;
        int lo = 0, hi = _roundOffsets.Count - 1;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (_roundOffsets[mid] > limit)
            {
                hi = mid;
            }
            else
            {
                lo = mid + 1;
            }
        }

        return lo;
    }

    // ------------------------------------------------------------------ Pause / reprise / arrêt

    public void Pause()
    {
        lock (_gate)
        {
            if (_state != SessionState.Running || _stopping || _disposed)
            {
                return;
            }

            _paused = true;
            _resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            AddMarker(_roundOffsets.Count, MarkerKind.Paused, null);
            SetState(SessionState.Paused);
        }
    }

    public void Resume()
    {
        TaskCompletionSource? resume;
        lock (_gate)
        {
            if (_state != SessionState.Paused || _stopping || _disposed)
            {
                return;
            }

            _paused = false;
            resume = _resume;
            _resume = null;
            AddMarker(_roundOffsets.Count, MarkerKind.Resumed, _info?.Route);
            SetState(SessionState.Running);
        }

        resume?.TrySetResult();
    }

    public Task StopAsync()
    {
        TaskCompletionSource completion;
        lock (_gate)
        {
            if (_stopTask is not null)
            {
                return _stopTask;
            }

            switch (_state)
            {
                case SessionState.Running:
                case SessionState.Paused:
                    _stopping = true;
                    completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    _stopTask = completion.Task;
                    break;

                case SessionState.Starting:
                    _lifetime.Cancel(); // StartAsync retournera Cancelled
                    SetState(SessionState.Stopped);
                    return _stopTask = Task.CompletedTask;

                case SessionState.Idle:
                    SetState(SessionState.Stopped);
                    return _stopTask = Task.CompletedTask;

                default:
                    return _stopTask = Task.CompletedTask;
            }
        }

        _ = StopCoreAsync(completion);
        return completion.Task;
    }

    private async Task StopCoreAsync(TaskCompletionSource completion)
    {
        try
        {
            DetachNetworkMonitor();
            TaskCompletionSource? resume;
            lock (_gate)
            {
                _loopCts?.Cancel();
                resume = _resume;
            }

            resume?.TrySetCanceled();
            await AwaitQuietly(_loop).ConfigureAwait(false);
            Task[] pending;
            lock (_gate)
            {
                pending = _inFlight.ToArray();
            }

            await Task.WhenAll(pending).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
        finally
        {
            MultiSnapshot? last = null;
            lock (_gate)
            {
                if (_state != SessionState.Stopped)
                {
                    SetState(SessionState.Stopped);
                }

                try
                {
                    last = BuildSnapshot();
                }
                catch (Exception ex)
                {
                    ReportError(ex);
                }
            }

            Trace.TraceInformation("PacketWatch : multi-cibles arrêté : {0} tours, verdict {1}", last?.Rounds ?? 0, last?.Verdict.Zone);
            completion.TrySetResult();
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _stopping = true;
        }

        try
        {
            _lifetime.Cancel();
            _abort.Cancel(); // fermeture : on n'attend pas les réponses
            DetachNetworkMonitor();
            TaskCompletionSource? resume;
            lock (_gate)
            {
                _loopCts?.Cancel();
                resume = _resume;
            }

            resume?.TrySetCanceled();
            await AwaitQuietly(_loop).ConfigureAwait(false);
            Task[] pending;
            lock (_gate)
            {
                pending = _inFlight.ToArray();
            }

            foreach (var task in pending)
            {
                await AwaitQuietly(task).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch : libération du multi-cibles : {0}", ex);
        }

        HostMonitor? host;
        IDisposable[] senders;
        lock (_gate)
        {
            _state = SessionState.Stopped; // silencieux : l'abonné est en train de disparaître
            host = _host;
            senders = _senders.ToArray();
            _senders.Clear();
        }

        if (host is not null)
        {
            host.EventRaised -= OnHostEvent;
            DisposeQuietly(host);
        }

        DisposeQuietly(_monitor);
        foreach (var sender in senders)
        {
            DisposeQuietly(sender);
        }
    }

    // ------------------------------------------------------------------ Changements réseau

    private void OnNetworkChanged() => CheckRoute();

    /// <summary>Recalcule la route (carte imposée : relue, sources des couloirs mises à jour) ; marquage si elle a changé.</summary>
    internal void CheckRoute()
    {
        try
        {
            SessionInfo info;
            Lane[] lanes;
            PingSenderChoice choice;
            lock (_gate)
            {
                if (!IsActive)
                {
                    return;
                }

                info = _info!;
                lanes = _lanes.ToArray();
                choice = _choice;
            }

            var card = Options.SourceInterface;
            var bound = card is not null && choice == PingSenderChoice.Native;
            RouteInfo? route;
            InterfaceRoute? cardRoute = null;
            if (bound)
            {
                cardRoute = ResolveCard(card!, info.TargetAddress);
                route = cardRoute.IsOk ? cardRoute.Route : null;
                if (cardRoute.IsOk)
                {
                    foreach (var lane in lanes)
                    {
                        if (lane.Binding is not null && lane.Address is not null)
                        {
                            var source = ResolveCard(card!, lane.Address);
                            if (source.IsOk)
                            {
                                lane.Binding.Update(source.Source); // nouvelle adresse de la carte (bail DHCP)
                            }
                        }
                    }
                }
            }
            else
            {
                route = _c.Routes.Resolve(info.TargetAddress);
                Host_OnRouteChanged(route);
            }

            lock (_gate)
            {
                if (!IsActive)
                {
                    return;
                }

                if (cardRoute is { IsOk: true })
                {
                    _info = _info! with { SourceInterface = cardRoute.Card, Gateway = cardRoute.Gateway };
                }

                var previous = _info!.Route;
                MarkerKind? kind = (previous, route) switch
                {
                    (not null, null) => MarkerKind.NetworkLost,
                    (null, not null) => MarkerKind.NetworkRestored,
                    (not null, not null) when route.DiffersFrom(previous) => MarkerKind.RouteChanged,
                    _ => null,
                };

                if (kind is null)
                {
                    if (route is not null && route != previous)
                    {
                        _info = _info with { Route = route };
                    }

                    return;
                }

                _info = _info with { Route = route };
                AddMarker(_roundOffsets.Count, kind.Value, route);
                Trace.TraceInformation("PacketWatch : multi-cibles : {0}", kind.Value);
            }
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
    }

    private void Host_OnRouteChanged(RouteInfo? route)
    {
        HostMonitor? host;
        lock (_gate)
        {
            host = _host;
        }

        host?.OnRouteChanged(route); // automatique : la carte relevée suit la route
    }

    private void OnHostEvent(object? sender, HostEventArgs e)
    {
        try
        {
            lock (_gate)
            {
                if (!IsActive || !ReferenceEquals(sender, _host))
                {
                    return;
                }

                var ago = (_c.Time.GetUtcNow() - e.Event.Timestamp).TotalMilliseconds;
                var offset = NowOffsetMs() - (int)Math.Clamp(ago, 0, int.MaxValue);
                AddMarker(_roundOffsets.Count, MarkerKind.HostEvent, null, e.Event, Math.Max(0, offset));
            }
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
    }

    // ------------------------------------------------------------------ Outils

    private bool IsActive => (_state is SessionState.Running or SessionState.Paused) && !_stopping && !_disposed && _info is not null;

    private void DetachNetworkMonitor()
    {
        if (_monitor is { } monitor)
        {
            monitor.NetworkChanged -= OnNetworkChanged;
        }
    }

    private void AddMarker(int beforeRound, MarkerKind kind, RouteInfo? route, HostEvent? hostEvent = null, int? offsetMs = null)
    {
        var marker = new SessionMarker(beforeRound, offsetMs ?? NowOffsetMs(), kind, route, null, hostEvent);
        _markers.Add(marker);
        _saved = false;
        if (_info is not null)
        {
            Raise(MarkerAdded, new SessionMarkerEventArgs(marker, _info));
        }
    }

    private TimeSpan Elapsed() => _c.Time.GetElapsedTime(_clockStart);

    private int NowOffsetMs() => (int)Math.Clamp(Elapsed().TotalMilliseconds, 0, int.MaxValue);

    private void SetState(SessionState next)
    {
        var previous = _state;
        if (previous == next)
        {
            return;
        }

        _state = next;
        Raise(StateChanged, new SessionStateChangedEventArgs(previous, next));
    }

    private void Raise<T>(EventHandler<T>? handler, T args)
    {
        try
        {
            handler?.Invoke(this, args);
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch : abonné du multi-cibles : {0}", ex);
        }
    }

    private void Raise(EventHandler? handler, EventArgs args)
    {
        try
        {
            handler?.Invoke(this, args);
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch : abonné du multi-cibles : {0}", ex);
        }
    }

    private static void ReportError(Exception ex) => Trace.TraceError("PacketWatch : multi-cibles : {0}", ex);

    private void DisposeLanes(List<Lane> lanes)
    {
        foreach (var lane in lanes)
        {
            if (lane.Sender is not null && !ReferenceEquals(lane.Sender, _sharedSender))
            {
                _senders.Remove(lane.Sender);
                DisposeQuietly(lane.Sender);
            }
        }
    }

    private static string Describe(IEnumerable<Lane> lanes) =>
        string.Join(" → ", lanes.Select(l => $"{l.Definition.Label} ({l.Address?.ToString() ?? "non résolu"})"));

    private static async Task AwaitQuietly(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch : multi-cibles : {0}", ex);
        }
    }

    private static void DisposeQuietly(IDisposable? disposable)
    {
        try
        {
            disposable?.Dispose();
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch : libération : {0}", ex);
        }
    }

    /// <summary>État d'un couloir (sous le verrou de la session, sauf magasin et statistiques qui ont le leur).</summary>
    private sealed class Lane(LaneDefinition definition, IPAddress? address, int firstRound)
    {
        public LaneDefinition Definition { get; } = definition;

        public IPAddress? Address { get; } = address;

        public int FirstRound { get; set; } = firstRound;

        public bool IsLan { get; set; }

        public ResultStore Store { get; } = new();

        public StatisticsAccumulator Statistics { get; } = new();

        public IPingSender? Sender { get; set; }

        public SourceBinding? Binding { get; set; }

        public bool Removed { get; set; }

        public int SimultaneousBase { get; set; }

        public int SimultaneousLost { get; set; }

        /// <summary>Séquence des statistiques = tour − premier tour (le cumul démarre à l'ajout du couloir).</summary>
        public ProbeResult Rebase(in ProbeResult result) => result with { Sequence = result.Sequence - FirstRound };
    }
}

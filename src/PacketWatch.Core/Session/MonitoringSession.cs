using System.Diagnostics;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Host;
using PacketWatch.Core.Localization;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Session;

/// <summary>Composants assemblés par la fabrique pour une session.</summary>
internal sealed record SessionComponents(
    IDestinationResolver DestinationResolver,
    IRouteResolver RouteResolver,
    ISignalClassifier Classifier,
    IProbeScheduler Scheduler,
    INetworkChangeMonitor? NetworkMonitor,
    IWritableResultStore Store,
    IStatisticsAccumulator Statistics,
    IStabilityTracker Stability,
    TimeProvider Time,
    IDisposable? OwnedPingSender,
    Func<PathOptions, IPathTracker>? PathTrackerFactory = null,
    PingSenderChoice SenderChoice = PingSenderChoice.DotNet,
    SourceBinding? SourceBinding = null,
    IInterfaceRouteResolver? InterfaceRoutes = null,
    IHostMonitorRegistry? HostMonitors = null,
    Func<RouteInfo, string?>? HostInterfaceOf = null,
    Func<IPingSender>? PointSenderFactory = null);

/// <summary>
/// Un test de bout en bout (dossier §4.1, §6.3) : orchestre résolution, route, envois,
/// classification, stockage, statistiques, indicateur et lignes de marquage.
/// Lot 13 : pilote aussi le relevé du chemin (§V2.2.1) — création au démarrage, pause, reprise, arrêt,
/// redécouverte sur changement de route ou retour du réseau, marquage <see cref="MarkerKind.PathChanged"/>.
/// Lot 25 : carte imposée (<see cref="SessionOptions.SourceInterface"/>) — route, source et passerelle de la carte au démarrage
/// et à chaque changement réseau, adresse source des envois tenue à jour (<see cref="SourceBinding"/>), carte perdue →
/// « réseau indisponible » puis reprise à son retour.
/// Lot 27 : relevé du poste (<see cref="Host"/>) — carte de l'onglet acquise au démarrage (automatique : carte de la route, suivie
/// à chaque changement de route), un marquage <see cref="MarkerKind.HostEvent"/> par événement (horodatage converti en décalage),
/// référence libérée au <see cref="DisposeAsync"/> ; rien de changé si le relevé est désactivé (<c>--no-host</c>).
/// </summary>
/// <remarks>
/// <para>Un verrou unique sérialise le traitement des résultats, les marquages, les changements d'état
/// et la levée des événements : l'UI reçoit des instantanés toujours croissants.
/// Les gestionnaires doivent donc rester brefs et ne jamais attendre de façon synchrone le thread UI
/// (<c>Dispatcher.Post</c>, pas <c>Invoke</c>).</para>
/// <para>Les méthodes du planificateur ne sont jamais appelées sous ce verrou (pas d'interblocage
/// avec ses propres événements).</para>
/// </remarks>
internal sealed class MonitoringSession : IMonitoringSession
{
    /// <summary>Délai minimal entre deux revérifications de route déclenchées par un « réseau indisponible ».</summary>
    internal const int UnavailableRecheckMs = 1000;

    private static string UnexpectedErrorMessage => Lang.T("Une erreur inattendue s'est produite. Le test continue.",
        "An unexpected error occurred. The test continues.");

    private readonly object _gate = new();
    private readonly SessionComponents _c;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly List<SessionMarker> _markers = [];

    private SessionState _state = SessionState.Idle;
    private SessionInfo? _info;
    private long _clockStart;
    private int _lastSentOffset;
    private int _lastUnavailableCheckMs = int.MinValue;
    private bool _saved;
    private bool _stopping;
    private bool _disposed;
    private Task? _stopTask;
    private IPathTracker? _path;
    private HostMonitor? _host;
    private PointProber? _points;

    public MonitoringSession(SessionOptions options, SessionComponents components)
    {
        Options = options ?? throw new ArgumentNullException(nameof(options));
        _c = components ?? throw new ArgumentNullException(nameof(components));
    }

    public SessionOptions Options { get; }

    public SessionState State
    {
        get { lock (_gate) { return _state; } }
    }

    public SessionInfo? Info
    {
        get { lock (_gate) { return _info; } }
    }

    public IResultStore Results => _c.Store;

    public StatisticsSnapshot Statistics => _c.Statistics.Snapshot();

    public StabilityState Stability => _c.Stability.Current;

    public IPathTracker? Path
    {
        get { lock (_gate) { return _path; } }
    }

    public IHostMonitor? Host
    {
        get { lock (_gate) { return _host; } }
    }

    public IReadOnlyList<TestPoint> Points => PointView?.Points ?? [];

    public bool IsSaved
    {
        get { lock (_gate) { return _saved || (_c.Store.Count == 0 && _markers.Count == 0); } }
    }

    public event EventHandler<ProbeResultEventArgs>? ResultAvailable;
    public event EventHandler<SessionStateChangedEventArgs>? StateChanged;
    public event EventHandler<SessionMarkerEventArgs>? MarkerAdded;
    public event EventHandler<SessionErrorEventArgs>? ErrorOccurred;

    public IReadOnlyList<SessionMarker> GetMarkers()
    {
        lock (_gate)
        {
            return _markers.ToArray();
        }
    }

    public void MarkSaved()
    {
        lock (_gate)
        {
            _saved = true;
        }
    }

    // ------------------------------------------------------------------ Démarrage

    public async Task<StartError> StartAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_state != SessionState.Idle || _disposed)
            {
                return StartError.InvalidState;
            }

            SetState(SessionState.Starting);
        }

        if (!AreValid(Options.Probe))
        {
            return AbortStart(StartError.InvalidOptions);
        }

        var destination = Options.Destination?.Trim() ?? string.Empty;
        if (destination.Length == 0)
        {
            return AbortStart(StartError.EmptyDestination);
        }

        var card = Options.SourceInterface;
        if (card is not null && (_c.SenderChoice == PingSenderChoice.Unsupported || _c.InterfaceRoutes is null))
        {
            return AbortStart(StartError.InterfaceSelectionUnsupported);
        }

        var family = EffectiveFamily(Options.Family, card);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);

        ResolutionResult resolution;
        try
        {
            resolution = await _c.DestinationResolver
                .ResolveAsync(destination, family, linked.Token)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ReportError(ex);
            resolution = ResolutionResult.Fail(ResolutionError.Failed);
        }
        catch (OperationCanceledException)
        {
            resolution = ResolutionResult.Fail(ResolutionError.Failed);
        }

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
            try
            {
                cardRoute = _c.InterfaceRoutes!.Resolve(card, target);
            }
            catch (Exception ex)
            {
                ReportError(ex);
                cardRoute = InterfaceRoute.Fail(InterfaceRouteStatus.Unavailable, card);
            }

            var cardError = ToStartError(cardRoute.Status);
            if (cardError == StartError.None && _c.SenderChoice == PingSenderChoice.DotNet && !cardRoute.ViaAutomaticRoute)
            {
                cardError = StartError.InterfaceSelectionUnsupported; // --ping-dotnet : la route automatique ne passe pas par la carte
            }

            if (cardError != StartError.None)
            {
                return AbortStart(cardError);
            }

            if (_c.SenderChoice == PingSenderChoice.Native)
            {
                _c.SourceBinding?.Update(cardRoute.Source);
            }
        }

        RouteInfo? route;
        ThresholdProfile profile;
        try
        {
            route = IsCardBound ? cardRoute!.Route : _c.RouteResolver.Resolve(target);
            profile = _c.Classifier.SelectProfile(target);
        }
        catch (Exception ex)
        {
            ReportError(ex);
            return AbortStart(StartError.ResolutionFailed);
        }

        lock (_gate)
        {
            if (_state != SessionState.Starting || _disposed)
            {
                return StartError.Cancelled; // arrêtée ou libérée pendant la résolution
            }

            _info = new SessionInfo(Options.Destination ?? string.Empty, target, profile, _c.Time.GetLocalNow(), route)
            {
                SourceInterface = cardRoute?.Card,
                Gateway = cardRoute?.Gateway,
                Implementation = IsCardBound ? PingImplementation.Native : PingImplementation.DotNet,
            };
            _clockStart = _c.Time.GetTimestamp();
            StartPoints(target);
        }

        _c.Scheduler.ProbeSent += OnProbeSent;
        _c.Scheduler.ProbeCompleted += OnProbeCompleted;
        try
        {
            _c.Scheduler.Start(target, Options.Probe);
        }
        catch (Exception ex)
        {
            _c.Scheduler.ProbeSent -= OnProbeSent;
            _c.Scheduler.ProbeCompleted -= OnProbeCompleted;
            ReportError(ex);
            PointProber? points;
            lock (_gate)
            {
                _info = null;
                points = _points;
                _points = null;
            }

            if (points is not null)
            {
                await points.DisposeAsync().ConfigureAwait(false);
            }

            return AbortStart(StartError.InvalidState);
        }

        if (_c.NetworkMonitor is { } monitor)
        {
            monitor.NetworkChanged += OnNetworkChanged;
        }

        StartPath(target);
        StartHost(route);
        FindGateway();

        lock (_gate)
        {
            if (_state == SessionState.Starting)
            {
                SetState(SessionState.Running);
            }
        }

        return StartError.None;
    }

    /// <summary>
    /// Points interrogés en même temps que la destination (vue « Tous les points »), prêts avant le premier ping : l'historique
    /// est complet quand la vue s'ouvre. Un échec n'empêche pas le test. Appelé sous verrou.
    /// </summary>
    private void StartPoints(System.Net.IPAddress target)
    {
        if (_c.PointSenderFactory is not { } newSender)
        {
            return;
        }

        try
        {
            _points = new PointProber(newSender(), Options.Probe, _c.Classifier, target);
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
    }

    /// <summary>Passerelle lue sur la carte : la box est interrogée sans attendre le chemin (ni en dépendre avec <c>--no-path</c>).</summary>
    private void FindGateway()
    {
        if (PointView is not { } points)
        {
            return;
        }

        try
        {
            var gateways = HostView?.Current?.Gateways ?? [];
            points.UseGateway(Info?.Gateway is { } own ? [own, .. gateways] : gateways);
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
    }

    private void OnPathRound(object? sender, PathRoundEventArgs e)
    {
        try
        {
            PointView?.UsePath(e.Snapshot);
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
    }

    /// <summary>Crée et lance le relevé du chemin (§V2.2.1) ; un échec n'empêche pas le test.</summary>
    private void StartPath(System.Net.IPAddress target)
    {
        if (!Options.Path.Enabled || _c.PathTrackerFactory is null)
        {
            return;
        }

        IPathTracker? path = null;
        try
        {
            path = _c.PathTrackerFactory(Options.Path);
            path.PathChanged += OnPathChanged;
            path.RoundCompleted += OnPathRound;
            long clockStart;
            lock (_gate)
            {
                if (_state != SessionState.Starting || _disposed)
                {
                    path.PathChanged -= OnPathChanged;
                    path.RoundCompleted -= OnPathRound;
                    _ = path.DisposeAsync().AsTask();
                    return;
                }

                clockStart = _clockStart;
                _path = path;
            }

            path.Start(target, clockStart);
        }
        catch (Exception ex)
        {
            ReportError(ex);
            if (path is not null)
            {
                path.PathChanged -= OnPathChanged;
                path.RoundCompleted -= OnPathRound;
                lock (_gate)
                {
                    _path = null;
                }

                _ = path.DisposeAsync().AsTask();
            }
        }
    }

    /// <summary>Acquiert le relevé du poste de la carte de l'onglet (plan V3 §A3) ; un échec n'empêche pas le test.</summary>
    private void StartHost(RouteInfo? route)
    {
        if (!Options.Host.Enabled || _c.HostMonitors is not { } registry)
        {
            return;
        }

        HostMonitor? host = null;
        try
        {
            var locate = _c.HostInterfaceOf ?? (registry is HostMonitorRegistry r ? r.FindInterfaceId : _ => null);
            host = new HostMonitor(registry, Options.Host, locate, _c.Time, IsCardBound ? Options.SourceInterface : null);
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

                host.Dispose();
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

    /// <summary>Envois liés à la carte imposée (envoi natif) : route et source suivent la carte, pas la table de routage.</summary>
    private bool IsCardBound =>
        Options.SourceInterface is not null && _c.SenderChoice == PingSenderChoice.Native && _c.InterfaceRoutes is not null;

    /// <summary>
    /// Famille de résolution : celle demandée, sinon (automatique) la seule famille dans laquelle la carte imposée a une adresse
    /// utilisable — un nom à double pile vers une carte IPv4 seule se résout en IPv4.
    /// </summary>
    internal static AddressFamilyPreference EffectiveFamily(AddressFamilyPreference requested, SourceInterface? card)
    {
        if (card is null || requested != AddressFamilyPreference.Any)
        {
            return requested;
        }

        var v4 = card.AddressFor(System.Net.Sockets.AddressFamily.InterNetwork) is not null;
        var v6 = card.AddressFor(System.Net.Sockets.AddressFamily.InterNetworkV6) is { } a6 && !a6.IsIPv6LinkLocal;
        return (v4, v6) switch
        {
            (true, false) => AddressFamilyPreference.IPv4Only,
            (false, true) => AddressFamilyPreference.IPv6Only,
            _ => AddressFamilyPreference.Any,
        };
    }

    internal static StartError ToStartError(InterfaceRouteStatus status) => status switch
    {
        InterfaceRouteStatus.Ok => StartError.None,
        InterfaceRouteStatus.NoAddressForFamily => StartError.InterfaceNoAddressForFamily,
        InterfaceRouteStatus.NoRoute => StartError.InterfaceNoRoute,
        _ => StartError.InterfaceUnavailable,
    };

    internal static bool AreValid(ProbeOptions options) =>
        options is not null
        && ProbeOptions.AllowedIntervalsMs.Contains(options.IntervalMs)
        && options.TimeoutMs is >= 1 and <= 60_000
        && options.PacketSize is >= 0 and <= 65_500;

    // ------------------------------------------------------------------ Pause / reprise / arrêt

    public void Pause()
    {
        lock (_gate)
        {
            if (_state != SessionState.Running || _stopping)
            {
                return;
            }
        }

        _c.Scheduler.Pause();
        PathTracker?.Pause();
        var position = _c.Scheduler.NextSequence; // figé après Pause()

        lock (_gate)
        {
            if (_state != SessionState.Running || _stopping)
            {
                return;
            }

            AddMarker(position, MarkerKind.Paused, null);
            SetState(SessionState.Paused);
        }
    }

    public void Resume()
    {
        lock (_gate)
        {
            if (_state != SessionState.Paused || _stopping)
            {
                return;
            }
        }

        var position = _c.Scheduler.NextSequence; // aucun envoi en pause
        lock (_gate)
        {
            if (_state != SessionState.Paused || _stopping)
            {
                return;
            }

            AddMarker(position, MarkerKind.Resumed, null);
        }

        _c.Scheduler.Resume();
        PathTracker?.Resume();

        lock (_gate)
        {
            if (_state == SessionState.Paused && !_stopping)
            {
                SetState(SessionState.Running);
            }
        }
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
            var path = PathTracker;
            var pathStop = path?.StopAsync() ?? Task.CompletedTask;
            await _c.Scheduler.StopAsync().ConfigureAwait(false);
            await pathStop.ConfigureAwait(false);
            if (PointView is { } points)
            {
                await points.DrainAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
        finally
        {
            lock (_gate)
            {
                if (_state != SessionState.Stopped)
                {
                    SetState(SessionState.Stopped);
                }
            }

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

        _lifetime.Cancel();
        DetachNetworkMonitor();
        _c.Scheduler.ProbeSent -= OnProbeSent;
        _c.Scheduler.ProbeCompleted -= OnProbeCompleted;

        try
        {
            await _c.Scheduler.DisposeAsync().ConfigureAwait(false); // annule les pings en vol
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch : libération du planificateur : {0}", ex);
        }

        if (PathTracker is { } path)
        {
            path.PathChanged -= OnPathChanged;
            path.RoundCompleted -= OnPathRound;
            try
            {
                await path.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Trace.TraceError("PacketWatch : libération du relevé du chemin : {0}", ex);
            }
        }

        if (PointView is { } points)
        {
            try
            {
                await points.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Trace.TraceError("PacketWatch : libération des points de la route : {0}", ex);
            }
        }

        HostMonitor? host;
        lock (_gate)
        {
            _state = SessionState.Stopped; // silencieux : l'abonné est en train de disparaître
            host = _host;
        }

        if (host is not null)
        {
            host.EventRaised -= OnHostEvent;
            DisposeQuietly(host);
        }

        DisposeQuietly(_c.NetworkMonitor);
        DisposeQuietly(_c.OwnedPingSender);
    }

    // ------------------------------------------------------------------ Résultats

    private void OnProbeSent(ProbeResult pending)
    {
        try
        {
            lock (_gate)
            {
                if (_info is null || _disposed)
                {
                    return;
                }

                _c.Store.Append(pending);
                _c.Statistics.OnSent(pending);
                _points?.OnSent(pending);
                _lastSentOffset = pending.OffsetMs;
                var stability = _c.Stability.Evaluate(pending.OffsetMs);
                _saved = false;
                Raise(ResultAvailable, new ProbeResultEventArgs(pending, SignalLevel.Pending, _c.Statistics.Snapshot(), stability));
            }
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
    }

    private void OnProbeCompleted(ProbeResult result)
    {
        var recheckRoute = false;
        try
        {
            lock (_gate)
            {
                if (_info is null || _disposed)
                {
                    return;
                }

                var level = _c.Classifier.Classify(result, _info.Profile);
                _c.Store.Complete(result);
                _c.Statistics.OnCompleted(result);
                _c.Stability.OnCompleted(result, level);
                var stability = _c.Stability.Evaluate(_lastSentOffset);
                _saved = false;
                Raise(ResultAvailable, new ProbeResultEventArgs(result, level, _c.Statistics.Snapshot(), stability));

                // Filet de sécurité si la notification système de changement réseau n'arrive pas.
                if (result.Status == ProbeStatus.NetworkUnavailable
                    && _info.Route is not null
                    && (long)result.OffsetMs - _lastUnavailableCheckMs >= UnavailableRecheckMs)
                {
                    _lastUnavailableCheckMs = result.OffsetMs;
                    recheckRoute = true;
                }
            }
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }

        if (recheckRoute)
        {
            CheckRoute();
        }
    }

    // ------------------------------------------------------------------ Changements réseau

    private void OnNetworkChanged() => CheckRoute();

    /// <summary>Recalcule la route et ajoute une ligne de marquage si elle a changé (dossier §5.3, §7).</summary>
    internal void CheckRoute()
    {
        try
        {
            SessionInfo? info;
            lock (_gate)
            {
                if (!IsActive)
                {
                    return;
                }

                info = _info!;
            }

            RouteInfo? route;
            InterfaceRoute? cardRoute = null;
            if (IsCardBound)
            {
                cardRoute = _c.InterfaceRoutes!.Resolve(Options.SourceInterface!, info.TargetAddress);
                route = cardRoute.IsOk ? cardRoute.Route : null;
                if (cardRoute.IsOk)
                {
                    _c.SourceBinding?.Update(cardRoute.Source); // nouvelle adresse de la carte (bail DHCP) : envois suivants
                }
            }
            else
            {
                route = _c.RouteResolver.Resolve(info.TargetAddress);
                HostView?.OnRouteChanged(route); // automatique : la carte relevée suit la route
            }

            var position = _c.Scheduler.NextSequence;
            MarkerKind? kind;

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
                kind = (previous, route) switch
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
                        _info = _info with { Route = route }; // détail sans incidence (description, catégorie)
                    }

                    return;
                }

                _info = _info with { Route = route };
                AddMarker(position, kind.Value, route);
            }

            if (kind is MarkerKind.RouteChanged or MarkerKind.NetworkRestored)
            {
                PathTracker?.Rediscover(); // §V2.2.1 : nouvelle découverte à chaque changement de route
            }
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
    }

    /// <summary>Répondant d'un saut stabilisé sur une autre adresse : ligne de marquage (§V2.2.1).</summary>
    private void OnPathChanged(object? sender, PathChangedEventArgs e)
    {
        try
        {
            lock (_gate)
            {
                if (!IsActive || !ReferenceEquals(sender, _path))
                {
                    return;
                }
            }

            var position = _c.Scheduler.NextSequence;
            lock (_gate)
            {
                if (!IsActive)
                {
                    return;
                }

                AddMarker(position, MarkerKind.PathChanged, null, e.Change);
            }
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
    }

    /// <summary>Événement du poste : ligne de marquage à l'instant de l'événement (décalage de la session).</summary>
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
            }

            var position = _c.Scheduler.NextSequence;
            lock (_gate)
            {
                if (!IsActive)
                {
                    return;
                }

                var ago = (_c.Time.GetUtcNow() - e.Event.Timestamp).TotalMilliseconds;
                var offset = NowOffsetMs() - (int)Math.Clamp(ago, 0, int.MaxValue);
                AddMarker(position, MarkerKind.HostEvent, null, hostEvent: e.Event, offsetMs: Math.Max(0, offset));
            }
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
    }

    private HostMonitor? HostView
    {
        get { lock (_gate) { return _host; } }
    }

    private PointProber? PointView
    {
        get { lock (_gate) { return _points; } }
    }

    /// <summary>Relevé courant, lu sous verrou ; ses méthodes sont appelées hors verrou.</summary>
    private IPathTracker? PathTracker
    {
        get { lock (_gate) { return _path; } }
    }

    private bool IsActive => (_state is SessionState.Running or SessionState.Paused) && !_stopping && !_disposed && _info is not null;

    private void DetachNetworkMonitor()
    {
        if (_c.NetworkMonitor is { } monitor)
        {
            monitor.NetworkChanged -= OnNetworkChanged;
        }
    }

    // ------------------------------------------------------------------ Outils (sous verrou)

    private void AddMarker(int beforeSequence, MarkerKind kind, RouteInfo? route, PathChange? pathChange = null,
                           HostEvent? hostEvent = null, int? offsetMs = null)
    {
        var marker = new SessionMarker(beforeSequence, offsetMs ?? NowOffsetMs(), kind, route, pathChange, hostEvent);
        _markers.Add(marker);
        _saved = false;
        Raise(MarkerAdded, new SessionMarkerEventArgs(marker, _info!));
    }

    private int NowOffsetMs()
    {
        var elapsed = _c.Time.GetElapsedTime(_clockStart).TotalMilliseconds;
        return (int)Math.Clamp(elapsed, 0, int.MaxValue);
    }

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
            ReportError(ex);
        }
    }

    private void ReportError(Exception ex)
    {
        Trace.TraceError("PacketWatch : {0}", ex);
        try
        {
            ErrorOccurred?.Invoke(this, new SessionErrorEventArgs(UnexpectedErrorMessage));
        }
        catch (Exception inner)
        {
            Trace.TraceError("PacketWatch : abonné ErrorOccurred : {0}", inner);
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
}

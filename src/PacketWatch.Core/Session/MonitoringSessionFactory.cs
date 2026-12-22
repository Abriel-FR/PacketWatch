using PacketWatch.Core.Classification;
using PacketWatch.Core.Host;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Session;

/// <summary>
/// Assemble une session à partir des implémentations du Core (dossier §4.1).
/// Les services sans état sont partagés ; le reste est créé par session et libéré avec elle
/// (planificateur, émetteur de pings, surveillance réseau, magasin, statistiques, indicateur).
/// </summary>
public sealed class MonitoringSessionFactory : IMonitoringSessionFactory
{
    private readonly IDestinationResolver _destinationResolver;
    private readonly IRouteResolver _routeResolver;
    private readonly ISignalClassifier _classifier;
    private readonly Func<IPingSender> _pingSenderFactory;
    private readonly Func<IPingSender, IProbeScheduler> _schedulerFactory;
    private readonly Func<INetworkChangeMonitor>? _networkMonitorFactory;
    private readonly TimeProvider _time;
    private readonly StabilityThresholds _stabilityThresholds;
    private readonly Func<PathOptions, TimeProvider, IPathTracker>? _pathTrackerFactory;
    private readonly PingSenderPolicy _senderPolicy;
    private readonly Func<SourceBinding, IPingSender>? _boundPingSenderFactory;
    private readonly Func<PathOptions, TimeProvider, SourceBinding, IPathTracker>? _boundPathTrackerFactory;
    private readonly IInterfaceRouteResolver? _interfaceRoutes;
    private readonly IHostMonitorRegistry? _hostMonitors;
    private readonly Func<RouteInfo, string?>? _hostInterfaceOf;
    private readonly Func<SourceBinding?, IPingSender>? _pointSenderFactory;

    /// <remarks>
    /// Le planificateur créé par <c>schedulerFactory</c> ne possède pas l'émetteur : la session le libère.
    /// <c>networkMonitorFactory</c> à <c>null</c> : pas de suivi des changements réseau.
    /// <c>pathTrackerFactory</c> (lot 13) : relevé du chemin créé au démarrage de chaque session, avec l'horloge de la session ;
    /// <c>null</c> : pas de relevé (<see cref="IMonitoringSession.Path"/> reste <c>null</c>).
    /// Lot 25 (carte imposée, <see cref="SessionOptions.SourceInterface"/>) : <c>senderPolicy</c> choisit l'envoi
    /// (<see cref="PingSenderPolicy.Default"/> si <c>null</c>) ; envoi natif → <c>boundPingSenderFactory</c> et
    /// <c>boundPathTrackerFactory</c> reçoivent la liaison de source de la session (sans fabrique liée : choix non disponible ;
    /// sans relevé lié : pas de relevé du chemin, jamais un chemin relevé par une autre carte) ; <c>interfaceRoutes</c> résout
    /// la carte (sans lui : <see cref="StartError.InterfaceSelectionUnsupported"/>). Sans carte imposée : comportement inchangé.
    /// Lot 27 : <c>hostMonitors</c> fournit le relevé du poste partagé par carte (<c>null</c> : pas de relevé,
    /// <see cref="IMonitoringSession.Host"/> reste <c>null</c>) ; <c>hostInterfaceOf</c> rend la carte d'une route en automatique
    /// (<c>null</c> : <see cref="HostMonitorRegistry.FindInterfaceId"/> si le registre est celui du Core).
    /// <c>pointSenderFactory</c> : envoi vers la box, l'opérateur et Internet (<see cref="IMonitoringSession.Points"/>), lié à la
    /// carte imposée s'il y en a une ; <c>null</c> : seule la destination est interrogée.
    /// </remarks>
    public MonitoringSessionFactory(
        IDestinationResolver destinationResolver,
        IRouteResolver routeResolver,
        ISignalClassifier classifier,
        Func<IPingSender> pingSenderFactory,
        Func<IPingSender, IProbeScheduler> schedulerFactory,
        Func<INetworkChangeMonitor>? networkMonitorFactory = null,
        TimeProvider? timeProvider = null,
        StabilityThresholds? stabilityThresholds = null,
        Func<PathOptions, TimeProvider, IPathTracker>? pathTrackerFactory = null,
        PingSenderPolicy? senderPolicy = null,
        Func<SourceBinding, IPingSender>? boundPingSenderFactory = null,
        Func<PathOptions, TimeProvider, SourceBinding, IPathTracker>? boundPathTrackerFactory = null,
        IInterfaceRouteResolver? interfaceRoutes = null,
        IHostMonitorRegistry? hostMonitors = null,
        Func<RouteInfo, string?>? hostInterfaceOf = null,
        Func<SourceBinding?, IPingSender>? pointSenderFactory = null)
    {
        _destinationResolver = destinationResolver ?? throw new ArgumentNullException(nameof(destinationResolver));
        _routeResolver = routeResolver ?? throw new ArgumentNullException(nameof(routeResolver));
        _classifier = classifier ?? throw new ArgumentNullException(nameof(classifier));
        _pingSenderFactory = pingSenderFactory ?? throw new ArgumentNullException(nameof(pingSenderFactory));
        _schedulerFactory = schedulerFactory ?? throw new ArgumentNullException(nameof(schedulerFactory));
        _networkMonitorFactory = networkMonitorFactory;
        _time = timeProvider ?? TimeProvider.System;
        _stabilityThresholds = stabilityThresholds ?? StabilityThresholds.Default;
        _pathTrackerFactory = pathTrackerFactory;
        _senderPolicy = senderPolicy ?? PingSenderPolicy.Default;
        _boundPingSenderFactory = boundPingSenderFactory;
        _boundPathTrackerFactory = boundPathTrackerFactory;
        _interfaceRoutes = interfaceRoutes;
        _hostMonitors = hostMonitors;
        _hostInterfaceOf = hostInterfaceOf;
        _pointSenderFactory = pointSenderFactory;
    }

    /// <summary>Relevé du poste partagé (lot 27) ; <c>null</c> si non câblé.</summary>
    public IHostMonitorRegistry? HostMonitors => _hostMonitors;

    /// <summary>Politique d'envoi (lot 25).</summary>
    public PingSenderPolicy SenderPolicy => _senderPolicy;

    public IMonitoringSession Create(SessionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        IPingSender? sender = null;
        IProbeScheduler? scheduler = null;
        INetworkChangeMonitor? monitor = null;
        try
        {
            var choice = options.SourceInterface is null ? PingSenderChoice.DotNet : _senderPolicy.Choose(options.SourceInterface);
            SourceBinding? binding = null;
            Func<PathOptions, IPathTracker>? path = _pathTrackerFactory is { } p ? o => p(o, _time) : null;
            if (choice == PingSenderChoice.Native)
            {
                if (_boundPingSenderFactory is null)
                {
                    choice = PingSenderChoice.Unsupported;
                }
                else
                {
                    var bound = binding = new SourceBinding();
                    sender = _boundPingSenderFactory(bound);
                    path = _boundPathTrackerFactory is { } bp ? o => bp(o, _time, bound) : null;
                }
            }

            sender ??= _pingSenderFactory();
            scheduler = _schedulerFactory(sender);
            monitor = _networkMonitorFactory?.Invoke();

            return new MonitoringSession(options, new SessionComponents(
                _destinationResolver,
                _routeResolver,
                _classifier,
                scheduler,
                monitor,
                new ResultStore(),
                new StatisticsAccumulator(),
                new StabilityTracker(_stabilityThresholds),
                _time,
                sender,
                path,
                choice,
                binding,
                _interfaceRoutes,
                _hostMonitors,
                _hostInterfaceOf,
                _pointSenderFactory is { } point ? () => point(binding) : null));
        }
        catch
        {
            monitor?.Dispose();
            scheduler?.DisposeAsync().AsTask().GetAwaiter().GetResult();
            sender?.Dispose();
            throw;
        }
    }
}

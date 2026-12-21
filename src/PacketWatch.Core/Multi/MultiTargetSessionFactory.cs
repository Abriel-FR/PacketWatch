using PacketWatch.Core.Classification;
using PacketWatch.Core.Host;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;

namespace PacketWatch.Core.Multi;

/// <summary>
/// Assemble un multi-cibles (plan V3 §A2, lot 29) : résolution, routes, envois (automatique ou liés à la carte imposée, même politique
/// que les tests du lot 25), passerelle / DNS de la carte, découverte de l'opérateur, suivi réseau, relevé du poste.
/// </summary>
public sealed class MultiTargetSessionFactory : IMultiTargetSessionFactory
{
    private readonly IDestinationResolver _resolver;
    private readonly IRouteResolver _routes;
    private readonly ISignalClassifier _classifier;
    private readonly Func<IPingSender> _automaticSender;
    private readonly Func<SourceBinding, IPingSender>? _boundSender;
    private readonly PingSenderPolicy _policy;
    private readonly IInterfaceRouteResolver? _interfaceRoutes;
    private readonly IGatewayLocator? _gateways;
    private readonly IOperatorDiscovery? _operators;
    private readonly Func<INetworkChangeMonitor>? _networkMonitor;
    private readonly TimeProvider _time;
    private readonly IHostMonitorRegistry? _hostMonitors;
    private readonly Func<RouteInfo, string?>? _hostInterfaceOf;

    /// <remarks>
    /// <c>automaticSender</c> : un envoi partagé par les couloirs en automatique (route du système). <c>boundSender</c> : un envoi natif par
    /// couloir, lié à la source de la carte dans la famille du couloir (sans lui, carte imposée → <c>InterfaceSelectionUnsupported</c>).
    /// <c>gateways</c> / <c>operators</c> à <c>null</c> : pas de couloir « Passerelle » / « Opérateur ». <c>hostMonitors</c> à <c>null</c> :
    /// pas de relevé du poste (pas de renvoi vers « Poste »).
    /// </remarks>
    public MultiTargetSessionFactory(
        IDestinationResolver resolver,
        IRouteResolver routes,
        ISignalClassifier classifier,
        Func<IPingSender> automaticSender,
        Func<SourceBinding, IPingSender>? boundSender = null,
        PingSenderPolicy? policy = null,
        IInterfaceRouteResolver? interfaceRoutes = null,
        IGatewayLocator? gateways = null,
        IOperatorDiscovery? operators = null,
        Func<INetworkChangeMonitor>? networkMonitor = null,
        TimeProvider? timeProvider = null,
        IHostMonitorRegistry? hostMonitors = null,
        Func<RouteInfo, string?>? hostInterfaceOf = null)
    {
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        _routes = routes ?? throw new ArgumentNullException(nameof(routes));
        _classifier = classifier ?? throw new ArgumentNullException(nameof(classifier));
        _automaticSender = automaticSender ?? throw new ArgumentNullException(nameof(automaticSender));
        _boundSender = boundSender;
        _policy = policy ?? PingSenderPolicy.Default;
        _interfaceRoutes = interfaceRoutes;
        _gateways = gateways;
        _operators = operators;
        _networkMonitor = networkMonitor;
        _time = timeProvider ?? TimeProvider.System;
        _hostMonitors = hostMonitors;
        _hostInterfaceOf = hostInterfaceOf;
    }

    /// <summary>Politique d'envoi (lot 25).</summary>
    public PingSenderPolicy SenderPolicy => _policy;

    /// <summary>Relevé du poste partagé ; <c>null</c> si non câblé.</summary>
    public IHostMonitorRegistry? HostMonitors => _hostMonitors;

    public IMultiTargetSession Create(MultiTargetOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new MultiTargetSession(options, Components(autoRun: true));
    }

    /// <summary>Tests : tours pilotés (<see cref="MultiTargetSession.RunRoundAsync"/>).</summary>
    internal MultiTargetSession CreateManual(MultiTargetOptions options) => new(options, Components(autoRun: false));

    private MultiComponents Components(bool autoRun) => new(
        _resolver, _routes, _classifier, _automaticSender, _boundSender, _policy, _interfaceRoutes, _gateways, _operators,
        _networkMonitor, _time, _hostMonitors, _hostInterfaceOf, autoRun);
}

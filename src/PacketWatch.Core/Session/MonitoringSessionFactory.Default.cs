using PacketWatch.Core.Classification;
using PacketWatch.Core.Host;
using PacketWatch.Core.Multi;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;

namespace PacketWatch.Core.Session;

/// <summary>Câblage par défaut — seul fichier à ajuster si un constructeur des lots 1 à 3 diffère.</summary>
public static class MonitoringSessionFactoryDefaults
{
    /// <summary>DNS inverse partagé par toutes les sessions (cache commun, §V2.2.1).</summary>
    public static IReverseNameResolver ReverseNames { get; } = new ReverseNameResolver();

    /// <summary>Cartes imposables du poste (lot 25 : <c>--interface</c> ; lot 26 : liste « Interface »).</summary>
    public static IInterfaceCatalog Interfaces { get; } = new InterfaceCatalog();

    /// <summary>Relevé du poste partagé par carte entre tous les onglets (lot 27).</summary>
    public static HostMonitorRegistry HostMonitors { get; } = new();

    /// <summary>Fabrique câblée sur les implémentations réelles (lots 1 à 3, relevé du chemin du lot 13, fabricant du saut 1 du lot 16a, relevé du poste du lot 27).</summary>
    public static MonitoringSessionFactory Create() => Create(PingSenderPolicy.Default);

    /// <summary>
    /// Idem avec une politique d'envoi (lot 25) : carte imposée → <see cref="NativeIcmpSender"/> pour le ping et pour le chemin,
    /// liés à l'adresse de la carte ; option cachée <c>--ping-dotnet</c> → <see cref="PingSenderPolicy.ForceDotNet"/>.
    /// </summary>
    public static MonitoringSessionFactory Create(PingSenderPolicy policy)
    {
        var routes = new RouteResolver();
        return new(
            new DestinationResolver(),
            routes,
            new SignalClassifier(),
            () => new PingSender(),
            sender => new ProbeScheduler(sender),
            () => new NetworkChangeMonitor(),
            pathTrackerFactory: (options, time) => NewPathTracker(options, time, new TtlPingSender()),
            senderPolicy: policy ?? PingSenderPolicy.Default,
            boundPingSenderFactory: binding => new NativeIcmpSender(binding),
            boundPathTrackerFactory: (options, time, binding) => NewPathTracker(options, time, new NativeIcmpSender(binding)),
            interfaceRoutes: new InterfaceRouteResolver(routes),
            hostMonitors: HostMonitors);
    }

    /// <summary>
    /// Fabrique des multi-cibles (lot 29) : mêmes envois que les tests (automatique .NET ; carte imposée → <see cref="NativeIcmpSender"/>
    /// lié, un par couloir), passerelle / DNS de la carte, opérateur par la découverte du lot 13, relevé du poste partagé.
    /// </summary>
    public static MultiTargetSessionFactory CreateMulti(PingSenderPolicy? policy = null)
    {
        var routes = new RouteResolver();
        return new(
            new DestinationResolver(),
            routes,
            new SignalClassifier(),
            () => new PingSender(),
            boundSender: binding => new NativeIcmpSender(binding),
            policy: policy ?? PingSenderPolicy.Default,
            interfaceRoutes: new InterfaceRouteResolver(routes),
            gateways: new CardGatewayLocator(),
            operators: new PathOperatorDiscovery(binding => binding is null ? new TtlPingSender() : new NativeIcmpSender(binding)),
            networkMonitor: () => new NetworkChangeMonitor(),
            hostMonitors: HostMonitors);
    }

    private static PathTracker NewPathTracker(PathOptions options, TimeProvider time, ITtlPingSender sender) => new(
        options,
        sender,
        ReverseNames,
        SignalClassifier.Instance,
        time,
        ownsSender: true,
        NearbyDefaults.HopVendors);
}

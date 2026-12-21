using System.Net;
using Microsoft.Extensions.Time.Testing;
using PacketWatch.Core.Classification;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;
using PacketWatch.Core.Tests.Lot4;
using PacketWatch.Core.Tests.NetworkPath;

namespace PacketWatch.Core.Tests.Lot25;

internal sealed class FakeInterfaceRoutes : IInterfaceRouteResolver
{
    public Func<SourceInterface, IPAddress, InterfaceRoute> Next { get; set; } = Ok(Source);
    public int Calls { get; private set; }

    public static readonly IPAddress Source = IPAddress.Parse("192.168.1.50");
    public static readonly IPAddress Gateway = IPAddress.Parse("192.168.1.254");

    public static Func<SourceInterface, IPAddress, InterfaceRoute> Ok(IPAddress source, bool viaAutomatic = true) => (card, _) =>
        new InterfaceRoute(InterfaceRouteStatus.Ok, card with { Addresses = [source] }, source,
            new RouteInfo(source, card.Name, card.Description, card.Kind), Gateway, viaAutomatic);

    public static Func<SourceInterface, IPAddress, InterfaceRoute> Fail(InterfaceRouteStatus status) => (card, _) =>
        new InterfaceRoute(status, card, null, null, null, false);

    public InterfaceRoute Resolve(SourceInterface card, IPAddress target)
    {
        Calls++;
        return Next(card, target);
    }
}

/// <summary>Session liée à une carte imposée (lot 25) : démarrage, erreurs, carte perdue / retrouvée, adresse renouvelée.</summary>
public class CardSessionTests
{
    private static readonly SourceInterface Ethernet = new(
        Cards.EthernetId, 13, "Ethernet", "Realtek", InterfaceKind.Ethernet,
        [IPAddress.Parse("192.168.1.50"), IPAddress.Parse("2001:db8:1:2::8")]);

    private readonly FakeScheduler _scheduler = new();
    private readonly FakeDestinationResolver _resolver = new() { Result = ResolutionResult.Ok(IPAddress.Parse("8.8.8.8")) };
    private readonly FakeRouteResolver _routes = new();
    private readonly FakeNetworkMonitor _monitor = new();
    private readonly FakeInterfaceRoutes _cards = new();
    private readonly SourceBinding _binding = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 10, 25, 20, 0, 0, TimeSpan.FromHours(1)));
    private readonly List<SessionMarkerEventArgs> _markers = [];

    private MonitoringSession Create(SourceInterface? card = null, PingSenderChoice choice = PingSenderChoice.Native,
        AddressFamilyPreference family = AddressFamilyPreference.Any, bool withRoutes = true)
    {
        var options = new SessionOptions("dns.google") { SourceInterface = card ?? Ethernet, Family = family };
        var session = new MonitoringSession(options, new SessionComponents(
            _resolver, _routes, new FakeClassifier(), _scheduler, _monitor,
            new ResultStore(), new StatisticsAccumulator(), new StabilityTracker(), _time, new FakePingSender(),
            null, choice, _binding, withRoutes ? _cards : null));
        session.MarkerAdded += (_, e) => _markers.Add(e);
        return session;
    }

    [Fact]
    public async Task Start_with_card_shows_the_card_route_and_binds_the_source()
    {
        var session = Create();

        Assert.Equal(StartError.None, await session.StartAsync());

        var info = session.Info!;
        Assert.Equal(FakeInterfaceRoutes.Source, info.Route!.SourceAddress);
        Assert.Equal("Ethernet", info.Route.InterfaceName);
        Assert.Equal(FakeInterfaceRoutes.Gateway, info.Gateway);
        Assert.Equal(Cards.EthernetId, info.SourceInterface!.Id);
        Assert.Equal(PingImplementation.Native, info.Implementation);
        Assert.Same(ThresholdProfile.Internet, info.Profile);  // profil : celui de la cible
        Assert.Equal(FakeInterfaceRoutes.Source, _binding.Address);
        Assert.Equal(0, _routes.Calls);                          // la table de routage n'est pas consultée
        Assert.Equal(SessionState.Running, session.State);
    }

    [Theory]
    [InlineData(InterfaceRouteStatus.Unavailable, StartError.InterfaceUnavailable)]
    [InlineData(InterfaceRouteStatus.NoAddressForFamily, StartError.InterfaceNoAddressForFamily)]
    [InlineData(InterfaceRouteStatus.NoRoute, StartError.InterfaceNoRoute)]
    public async Task Card_errors_refuse_the_start(InterfaceRouteStatus status, StartError expected)
    {
        _cards.Next = FakeInterfaceRoutes.Fail(status);
        var session = Create();

        Assert.Equal(expected, await session.StartAsync());
        Assert.Equal(SessionState.Idle, session.State);
        Assert.Null(_scheduler.Target);
        Assert.Null(_binding.Address);
    }

    [Fact]
    public async Task Linux_refuses_without_resolving()
    {
        var session = Create(choice: PingSenderChoice.Unsupported);
        Assert.Equal(StartError.InterfaceSelectionUnsupported, await session.StartAsync());
        Assert.Equal(0, _resolver.Calls);
    }

    [Fact]
    public async Task Missing_card_resolver_is_unsupported()
    {
        var session = Create(withRoutes: false);
        Assert.Equal(StartError.InterfaceSelectionUnsupported, await session.StartAsync());
    }

    [Fact]
    public async Task Throwing_card_resolver_is_unavailable()
    {
        _cards.Next = (_, _) => throw new InvalidOperationException("boum");
        var session = Create();
        Assert.Equal(StartError.InterfaceUnavailable, await session.StartAsync());
    }

    [Fact]
    public async Task Ping_dotnet_with_card_needs_the_automatic_route_through_it()
    {
        _cards.Next = FakeInterfaceRoutes.Ok(FakeInterfaceRoutes.Source, viaAutomatic: false);
        Assert.Equal(StartError.InterfaceSelectionUnsupported, await Create(choice: PingSenderChoice.DotNet).StartAsync());

        _cards.Next = FakeInterfaceRoutes.Ok(FakeInterfaceRoutes.Source, viaAutomatic: true);
        var session = Create(choice: PingSenderChoice.DotNet);
        Assert.Equal(StartError.None, await session.StartAsync());
        Assert.Equal(Routes.Ethernet, session.Info!.Route);           // route automatique
        Assert.Equal(PingImplementation.DotNet, session.Info.Implementation);
        Assert.Null(_binding.Address);                                // aucune source imposée
    }

    [Theory]
    [InlineData(AddressFamilyPreference.Any, "192.168.1.50", null, AddressFamilyPreference.IPv4Only)]
    [InlineData(AddressFamilyPreference.Any, "2a01::8", null, AddressFamilyPreference.IPv6Only)]
    [InlineData(AddressFamilyPreference.Any, "192.168.1.50", "2a01::8", AddressFamilyPreference.Any)]
    [InlineData(AddressFamilyPreference.Any, "192.168.1.50", "fe80::1%13", AddressFamilyPreference.IPv4Only)]
    [InlineData(AddressFamilyPreference.IPv6Only, "192.168.1.50", null, AddressFamilyPreference.IPv6Only)]
    public void Resolution_family_follows_the_card(AddressFamilyPreference requested, string a, string? b, AddressFamilyPreference expected)
    {
        IPAddress[] addresses = b is null ? [IPAddress.Parse(a)] : [IPAddress.Parse(a), IPAddress.Parse(b)];
        var card = Ethernet with { Addresses = addresses };
        Assert.Equal(expected, MonitoringSession.EffectiveFamily(requested, card));
        Assert.Equal(requested, MonitoringSession.EffectiveFamily(requested, null));
    }

    [Fact]
    public async Task Family_forced_by_the_card_maps_to_interface_error()
    {
        _resolver.Result = ResolutionResult.Fail(ResolutionError.NoAddressForFamily);
        var v4Card = Ethernet with { Addresses = [IPAddress.Parse("192.168.1.50")] };

        Assert.Equal(StartError.InterfaceNoAddressForFamily, await Create(v4Card).StartAsync());
        Assert.Equal(AddressFamilyPreference.IPv4Only, _resolver.LastFamily);

        Assert.Equal(StartError.NoAddressForFamily, await Create(v4Card, family: AddressFamilyPreference.IPv6Only).StartAsync());
    }

    [Fact]
    public async Task Card_lost_then_back_gives_network_lost_and_restored()
    {
        var session = Create();
        await session.StartAsync();
        _scheduler.Send(0);

        _cards.Next = FakeInterfaceRoutes.Fail(InterfaceRouteStatus.Unavailable);
        _scheduler.Send(200);
        _scheduler.Complete(1, 200, ProbeStatus.NetworkUnavailable); // 1214 : réseau indisponible → nouvelle vérification

        Assert.Equal(MarkerKind.NetworkLost, Assert.Single(_markers).Marker.Kind);
        Assert.Null(session.Info!.Route);
        Assert.Equal(FakeInterfaceRoutes.Source, _binding.Address); // source conservée pendant l'absence

        _cards.Next = FakeInterfaceRoutes.Ok(FakeInterfaceRoutes.Source);
        _monitor.Raise();

        Assert.Equal([MarkerKind.NetworkLost, MarkerKind.NetworkRestored], _markers.Select(m => m.Marker.Kind));
        Assert.Equal("Ethernet", session.Info!.Route!.InterfaceName);
        Assert.Equal(SessionState.Running, session.State);
    }

    [Fact]
    public async Task Renewed_address_updates_the_binding_and_marks_a_route_change()
    {
        var session = Create();
        await session.StartAsync();
        var renewed = IPAddress.Parse("192.168.1.42");

        _cards.Next = FakeInterfaceRoutes.Ok(renewed);
        _monitor.Raise();

        Assert.Equal(renewed, _binding.Address);
        Assert.Equal(MarkerKind.RouteChanged, Assert.Single(_markers).Marker.Kind);
        Assert.Equal(renewed, session.Info!.Route!.SourceAddress);
        Assert.Equal([renewed], session.Info.SourceInterface!.Addresses);
    }

    [Fact]
    public async Task Unchanged_card_adds_no_marker()
    {
        var session = Create();
        await session.StartAsync();
        _monitor.Raise();
        _monitor.Raise();
        Assert.Empty(_markers);
        Assert.Equal(0, _routes.Calls);
    }

    [Fact]
    public async Task Without_card_the_session_is_unchanged()
    {
        var options = new SessionOptions("dns.google");
        var session = new MonitoringSession(options, new SessionComponents(
            _resolver, _routes, new FakeClassifier(), _scheduler, _monitor,
            new ResultStore(), new StatisticsAccumulator(), new StabilityTracker(), _time, new FakePingSender()));

        Assert.Equal(StartError.None, await session.StartAsync());
        Assert.Equal(Routes.Ethernet, session.Info!.Route);
        Assert.Null(session.Info.SourceInterface);
        Assert.Null(session.Info.Gateway);
        Assert.Equal(PingImplementation.DotNet, session.Info.Implementation);
        Assert.Equal(0, _cards.Calls);
    }
}

/// <summary>Fabrique : choix d'implémentation et câblage des envois liés (lot 25).</summary>
public class CardFactoryTests
{
    private static readonly SourceInterface Ethernet = new(
        Cards.EthernetId, 13, "Ethernet", "Realtek", InterfaceKind.Ethernet, [IPAddress.Parse("192.168.1.50")]);

    private readonly List<string> _created = [];
    private SourceBinding? _pingBinding;
    private SourceBinding? _pathBinding;

    private MonitoringSessionFactory Factory(bool windows, bool forceDotNet = false, bool bound = true) => new(
        new FakeDestinationResolver { Result = ResolutionResult.Ok(IPAddress.Parse("8.8.8.8")) },
        new FakeRouteResolver(),
        new FakeClassifier(),
        () => { _created.Add("dotnet"); return new FakePingSender(); },
        _ => new FakeScheduler(),
        pathTrackerFactory: (_, _) => { _created.Add("path-dotnet"); return new FakePathTracker(); },
        senderPolicy: new PingSenderPolicy(forceDotNet) { NativeSupported = windows },
        boundPingSenderFactory: bound ? b => { _created.Add("native"); _pingBinding = b; return new FakePingSender(); } : null,
        boundPathTrackerFactory: (_, _, b) => { _created.Add("path-native"); _pathBinding = b; return new FakePathTracker(); },
        interfaceRoutes: new FakeInterfaceRoutes());

    [Fact]
    public async Task Card_on_windows_uses_native_senders_sharing_one_binding()
    {
        await using var session = Factory(windows: true).Create(new SessionOptions("dns.google") { SourceInterface = Ethernet });

        Assert.Equal(StartError.None, await session.StartAsync());

        Assert.Equal(["native", "path-native"], _created);
        Assert.Same(_pingBinding, _pathBinding);
        Assert.Equal(FakeInterfaceRoutes.Source, _pingBinding!.Address);
        Assert.Equal(PingImplementation.Native, session.Info!.Implementation);
    }

    [Fact]
    public async Task Automatic_keeps_dotnet()
    {
        await using var session = Factory(windows: true).Create(new SessionOptions("dns.google"));
        Assert.Equal(StartError.None, await session.StartAsync());
        Assert.Equal(["dotnet", "path-dotnet"], _created);
    }

    [Fact]
    public async Task Ping_dotnet_option_keeps_dotnet_with_a_card()
    {
        await using var session = Factory(windows: true, forceDotNet: true).Create(new SessionOptions("dns.google") { SourceInterface = Ethernet });
        Assert.Equal(StartError.None, await session.StartAsync());
        Assert.Equal(["dotnet", "path-dotnet"], _created);
        Assert.Equal(PingImplementation.DotNet, session.Info!.Implementation);
    }

    [Fact]
    public async Task Linux_card_is_refused_cleanly()
    {
        await using var session = Factory(windows: false).Create(new SessionOptions("dns.google") { SourceInterface = Ethernet });
        Assert.Equal(StartError.InterfaceSelectionUnsupported, await session.StartAsync());
        Assert.Equal(SessionState.Idle, session.State);
    }

    [Fact]
    public async Task Native_without_bound_factory_is_unsupported()
    {
        await using var session = Factory(windows: true, bound: false).Create(new SessionOptions("dns.google") { SourceInterface = Ethernet });
        Assert.Equal(StartError.InterfaceSelectionUnsupported, await session.StartAsync());
    }

    [Fact]
    public void Defaults_expose_catalog_and_policy()
    {
        Assert.NotNull(MonitoringSessionFactoryDefaults.Interfaces);
        Assert.Equal(OperatingSystem.IsWindows(), MonitoringSessionFactoryDefaults.Interfaces.SupportsSelection);
        Assert.True(MonitoringSessionFactoryDefaults.Create(new PingSenderPolicy(true)).SenderPolicy.ForceDotNet);
        Assert.False(MonitoringSessionFactoryDefaults.Create().SenderPolicy.ForceDotNet);
    }
}

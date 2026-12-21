using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Time.Testing;
using PacketWatch.Core.Host;
using PacketWatch.Core.Multi;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Tests.Lot25;
using PacketWatch.Core.Tests.Lot4;

namespace PacketWatch.Core.Tests.Lot29;

/// <summary>Réseau simulé : une issue par adresse (succès 5 ms par défaut), modifiable entre deux tours ; envois journalisés.</summary>
internal sealed class FakeNetwork
{
    private readonly ConcurrentDictionary<string, PingOutcome> _outcomes = new();

    public ConcurrentQueue<(IPAddress Target, IPAddress? Source)> Sent { get; } = new();

    public ConcurrentBag<FakeLaneSender> Senders { get; } = [];

    public PingOutcome Default { get; set; } = new(ProbeStatus.Success, 5);

    public void Set(string address, ProbeStatus status, ushort rtt = 0) =>
        _outcomes[IPAddress.Parse(address).ToString()] = new PingOutcome(status, status == ProbeStatus.Success ? rtt : (ushort)0);

    public void Ok(string address, ushort rtt = 5) => Set(address, ProbeStatus.Success, rtt);

    public void Lose(params string[] addresses)
    {
        foreach (var a in addresses)
        {
            Set(a, ProbeStatus.Timeout);
        }
    }

    public void Reset() => _outcomes.Clear();

    public int Count(string address) => Sent.Count(s => s.Target.Equals(IPAddress.Parse(address)));

    public PingOutcome Answer(IPAddress target) => _outcomes.TryGetValue(target.ToString(), out var o) ? o : Default;
}

internal sealed class FakeLaneSender(FakeNetwork network, SourceBinding? binding = null) : IPingSender
{
    public SourceBinding? Binding { get; } = binding;

    public bool Disposed { get; private set; }

    public ValueTask<PingOutcome> SendAsync(IPAddress target, int timeoutMs, int packetSize, CancellationToken cancellationToken)
    {
        network.Sent.Enqueue((target, Binding?.Address));
        return ValueTask.FromResult(network.Answer(target));
    }

    public void Dispose() => Disposed = true;
}

internal sealed class MapResolver : IDestinationResolver
{
    public Dictionary<string, string> Names { get; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["srv.example"] = "93.184.216.34",
        ["nas.local"] = "192.168.1.20",
        ["v6.example"] = "2a00:1450:4007::64",
    };

    public TaskCompletionSource? Gate { get; set; }

    public List<AddressFamilyPreference> Families { get; } = [];

    public async Task<ResolutionResult> ResolveAsync(string input, AddressFamilyPreference family, CancellationToken cancellationToken)
    {
        Families.Add(family);
        if (Gate is not null)
        {
            try { await Gate.Task.WaitAsync(cancellationToken); }
            catch (OperationCanceledException) { return ResolutionResult.Fail(ResolutionError.Failed); }
        }

        if (string.IsNullOrWhiteSpace(input)) return ResolutionResult.Fail(ResolutionError.Empty);
        if (input.Contains(' ') || input.Contains('!')) return ResolutionResult.Fail(ResolutionError.InvalidInput);
        var text = Names.GetValueOrDefault(input.Trim(), input.Trim());
        if (!IPAddress.TryParse(text, out var address)) return ResolutionResult.Fail(ResolutionError.NotFound);
        if (family == AddressFamilyPreference.IPv4Only && address.AddressFamily != AddressFamily.InterNetwork
            || family == AddressFamilyPreference.IPv6Only && address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return ResolutionResult.Fail(ResolutionError.NoAddressForFamily);
        }

        return ResolutionResult.Ok(address);
    }
}

internal sealed class FakeGateways : IGatewayLocator
{
    public CardGateway Result { get; set; } = new("{ETH}", IPAddress.Parse("192.168.1.254"), [IPAddress.Parse("192.168.1.254")]);

    public List<(RouteInfo? Route, SourceInterface? Card, AddressFamily Family)> Calls { get; } = [];

    public CardGateway Locate(RouteInfo? route, SourceInterface? card, AddressFamily family)
    {
        Calls.Add((route, card, family));
        return Result;
    }
}

internal sealed class FakeOperators : IOperatorDiscovery
{
    public IPAddress? Result { get; set; } = IPAddress.Parse("80.10.20.1");

    public List<(IPAddress Target, IPAddress? Source)> Calls { get; } = [];

    public bool Throw { get; set; }

    public Task<IPAddress?> FindAsync(IPAddress target, SourceBinding? binding, CancellationToken cancellationToken)
    {
        Calls.Add((target, binding?.Address));
        if (Throw) throw new InvalidOperationException("découverte");
        return Task.FromResult(Result);
    }
}

internal sealed class FakeLease(string id) : IHostMonitor
{
    public string InterfaceId { get; } = id;
    public HostSnapshot? Current => null;
    public bool Disposed { get; private set; }
    public List<HostEvent> Events { get; } = [];
    public event EventHandler<HostEventArgs>? EventRaised;
    public IReadOnlyList<HostEvent> GetEvents(DateTimeOffset since) => Events.Where(e => e.Timestamp >= since).ToArray();
    public void Raise(HostEvent e) { Events.Add(e); EventRaised?.Invoke(this, new HostEventArgs(e)); }
    public void Dispose() => Disposed = true;
}

internal sealed class FakeRegistry : IHostMonitorRegistry
{
    public List<FakeLease> Leases { get; } = [];
    public IHostMonitor Acquire(string interfaceId, HostOptions options)
    {
        var lease = new FakeLease(interfaceId);
        Leases.Add(lease);
        return lease;
    }
}

/// <summary>Banc : fabrique câblée sur les faux, horloge fausse, tours pilotés.</summary>
internal sealed class MultiBench
{
    public static readonly SourceInterface Card = new(Cards.EthernetId, 13, "Ethernet", "Realtek", InterfaceKind.Ethernet,
        [IPAddress.Parse("192.168.1.50")]);

    public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 10, 26, 8, 0, 0, TimeSpan.Zero));
    public FakeNetwork Network { get; } = new();
    public MapResolver Resolver { get; } = new();
    public FakeRouteResolver Routes { get; } = new();
    public FakeGateways Gateways { get; } = new();
    public FakeOperators Operators { get; } = new();
    public FakeInterfaceRoutes CardRoutes { get; } = new();
    public FakeRegistry Registry { get; } = new();
    public List<FakeNetworkMonitor> Monitors { get; } = [];
    public PingSenderPolicy Policy { get; set; } = new() { NativeSupported = true };
    public bool WithBoundSender { get; set; } = true;
    public bool WithHost { get; set; } = true;
    public int AutomaticCreated { get; private set; }

    public MultiTargetSessionFactory Factory() => new(
        Resolver, Routes, new FakeClassifier(),
        () => { AutomaticCreated++; var s = new FakeLaneSender(Network); Network.Senders.Add(s); return s; },
        WithBoundSender ? b => { var s = new FakeLaneSender(Network, b); Network.Senders.Add(s); return s; } : null,
        Policy, CardRoutes, Gateways, Operators,
        () => { var m = new FakeNetworkMonitor(); Monitors.Add(m); return m; },
        Time,
        WithHost ? Registry : null,
        _ => "{ETH}");

    public MultiTargetSession Create(MultiTargetOptions options) => Factory().CreateManual(options);

    public MultiTargetSession Create(string destination = "srv.example", SourceInterface? card = null, int intervalMs = 200) =>
        Create(new MultiTargetOptions(destination) { SourceInterface = card, Probe = new ProbeOptions { IntervalMs = intervalMs } });

    public async Task<MultiTargetSession> StartAsync(string destination = "srv.example", SourceInterface? card = null, int intervalMs = 200)
    {
        var session = Create(destination, card, intervalMs);
        Assert.Equal(StartError.None, await session.StartAsync());
        return session;
    }

    /// <summary>Un tour, puis l'horloge avance d'un intervalle.</summary>
    public async Task RoundsAsync(MultiTargetSession session, int count, Action<int>? before = null)
    {
        for (var i = 0; i < count; i++)
        {
            before?.Invoke(i);
            await session.RunRoundAsync();
            Time.Advance(TimeSpan.FromMilliseconds(session.Options.Probe.IntervalMs));
        }
    }
}

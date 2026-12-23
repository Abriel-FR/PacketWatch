using System.Net;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Host;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;
using PacketWatch.Core.Wifi;

namespace PacketWatch.UiTests;

/// <summary>Test fictif de 60 s vers une destination à 12 équipements, avec une coupure de 2 s. Aucun accès au réseau.</summary>
internal sealed class ShownTest(SessionOptions options, StabilityState stability) : IMonitoringSession
{
    private readonly ResultStore _store = new();

    public SessionOptions Options { get; } = options;
    public SessionState State { get; private set; } = SessionState.Idle;
    public SessionInfo? Info { get; private set; }
    public IResultStore Results => _store;
    public StatisticsSnapshot Statistics => new(300, 290, 10, 9, 12, 60, 10, 20_000, 1.5);
    public StabilityState Stability => stability;
    public IPathTracker? Path { get; } = new LongPath();
    public IHostMonitor? Host => null;
    public bool IsSaved { get; private set; }

    /// <summary>La box répond toujours ; l'opérateur et Internet tombent avec la destination.</summary>
    public IReadOnlyList<TestPoint> Points { get; } =
    [
        new(TestPointRole.Gateway, IPAddress.Parse("192.168.1.254"), ThresholdProfile.Lan, 1, 0),
        new(TestPointRole.Operator, IPAddress.Parse("198.51.100.2"), ThresholdProfile.Internet, 2, 0),
        new(TestPointRole.Internet, IPAddress.Parse("1.1.1.1"), ThresholdProfile.Internet, 0, 0),
    ];

    public event EventHandler<ProbeResultEventArgs>? ResultAvailable { add { } remove { } }
    public event EventHandler<SessionStateChangedEventArgs>? StateChanged { add { } remove { } }
    public event EventHandler<SessionMarkerEventArgs>? MarkerAdded { add { } remove { } }
    public event EventHandler<SessionErrorEventArgs>? ErrorOccurred { add { } remove { } }

    public IReadOnlyList<SessionMarker> GetMarkers() => [];
    public void MarkSaved() => IsSaved = true;

    public Task<StartError> StartAsync(CancellationToken cancellationToken = default)
    {
        Info = new SessionInfo(Options.Destination, IPAddress.Parse("192.0.2.10"), ThresholdProfile.Internet,
            new DateTimeOffset(2026, 12, 22, 14, 2, 0, TimeSpan.Zero),
            new RouteInfo(IPAddress.Parse("192.168.1.50"), "Ethernet", "Ethernet", InterfaceKind.Ethernet));
        for (var i = 0; i < 300; i++)
        {
            _store.Append(new ProbeResult(i, i * 200, 0, ProbeStatus.Pending));
            _store.Complete(new ProbeResult(i, i * 200, 12, i is >= 100 and < 110 ? ProbeStatus.Timeout : ProbeStatus.Success));
            foreach (var point in Points)
            {
                var isLost = point.Role != TestPointRole.Gateway && i is >= 100 and < 110;
                point.OnSent(new ProbeResult(i, i * 200, 0, ProbeStatus.Pending));
                point.OnCompleted(new ProbeResult(i, i * 200, (ushort)(isLost ? 0 : 5), isLost ? ProbeStatus.Timeout : ProbeStatus.Success));
            }
        }

        State = SessionState.Running;
        return Task.FromResult(StartError.None);
    }

    public void Pause() => State = SessionState.Paused;
    public void Resume() => State = SessionState.Running;

    public Task StopAsync()
    {
        State = SessionState.Stopped;
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private sealed class LongPath : IPathTracker
    {
        public PathState State => PathState.Tracking;

        public event EventHandler<PathRoundEventArgs>? RoundCompleted { add { } remove { } }
        public event EventHandler<PathChangedEventArgs>? PathChanged { add { } remove { } }

        public PathSnapshot Snapshot() => new(PathState.Tracking, IPAddress.Parse("192.0.2.10"),
            [.. Enumerable.Range(1, 12).Select(Hop)], 60, true, 0, 0, []) { ReplyTtl = 44 };   // retour de 20 routeurs, contre 11 à l'aller

        public IHopSampleStore? GetSamples(int hop) => null;
        public void Start(IPAddress target, long clockStart) { }
        public void Pause() { }
        public void Resume() { }
        public void Rediscover() { }
        public Task StopAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        /// <summary>Équipements 5 à 7 muets : un point sans adresse, donc moins haut que les autres.</summary>
        private static PathHop Hop(int number)
        {
            if (number is >= 5 and <= 7)
                return new PathHop(number, [], null, HopRole.None, ThresholdProfile.Internet, true, false, StatisticsSnapshot.Empty, 0);

            var responder = new HopResponder(IPAddress.Parse(number switch
            {
                1 => "192.168.1.254",
                12 => "192.0.2.10",
                _ => $"198.51.100.{number}",
            }), null, null, 60, 59);
            var role = number switch { 1 => HopRole.Gateway, 12 => HopRole.Destination, _ => HopRole.None };
            return new PathHop(number, [responder], responder, role, number == 1 ? ThresholdProfile.Lan : ThresholdProfile.Internet,
                false, false, new StatisticsSnapshot(60, 60, 0, 1, number, 20, 0, null), 0);
        }
    }

    internal sealed class Factory(StabilityState stability = StabilityState.MajorInstability) : IMonitoringSessionFactory
    {
        public IMonitoringSession Create(SessionOptions options) => new ShownTest(options, stability);
    }

    internal sealed class NoTargets : INearbyTargetsProvider
    {
        public Task<NearbyTargetsSnapshot> GetTargetsAsync(IPAddress? reference, CancellationToken cancellationToken) =>
            new TaskCompletionSource<NearbyTargetsSnapshot>().Task.WaitAsync(cancellationToken);
    }

    internal sealed class NoWifi : IWifiScanner
    {
        public Task<WifiScanResult> ScanAsync(bool refresh, CancellationToken cancellationToken) =>
            new TaskCompletionSource<WifiScanResult>().Task.WaitAsync(cancellationToken);
    }

    internal sealed class NoCards : IInterfaceCatalog
    {
        public IReadOnlyList<SourceInterface> GetActive() => [];
        public bool SupportsSelection => true;
    }
}

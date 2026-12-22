using System.Net;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Host;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Saving;

/// <summary>
/// Test relu d'un fichier, vu comme un test terminé : l'écran et les exports le lisent comme les autres. Rien n'est envoyé sur le
/// réseau. Statistiques et indicateur sont recalculés à partir des mesures.
/// </summary>
public sealed class SavedSession : IMonitoringSession
{
    private readonly ResultStore _results = new();
    private readonly StatisticsAccumulator _statistics = new();
    private readonly IReadOnlyList<SessionMarker> _markers;

    /// <exception cref="InvalidDataException">Contenu incohérent.</exception>
    internal SavedSession(TestFileData data, string filePath)
    {
        FilePath = filePath;
        Options = data.Options;
        if (!MonitoringSession.AreValid(Options.Probe)) throw new InvalidDataException("Réglages du test invalides.");
        Info = data.Info with { StartedAt = data.Info.StartedAt.ToLocalTime() };   // heures affichées dans le fuseau de ce poste

        var pings = data.Pings.ToSamples();
        if (data.Pings.First != 0) throw new InvalidDataException("Premier ping absent.");
        var stability = new StabilityTracker();
        foreach (var ping in pings)
        {
            var pending = ping with { RttMs = 0, Status = ProbeStatus.Pending };
            _results.Append(pending);
            _statistics.OnSent(pending);
            if (ping.Status == ProbeStatus.Pending) continue;
            _results.Complete(ping);
            _statistics.OnCompleted(ping);
            stability.OnCompleted(ping, SignalClassifier.Instance.Classify(ping, Info.Profile));
        }

        Stability = pings.Length == 0 ? StabilityState.Unknown : stability.Evaluate(pings[^1].OffsetMs);
        _markers = data.Markers;
        if (_markers.Any(m => m is null || m.OffsetMs < 0 || m.BeforeSequence < 0 || m.BeforeSequence > pings.Length))
        {
            throw new InvalidDataException("Événement invalide.");
        }

        Points = [.. data.Points.Select(p => ToPoint(p, pings.Length)).OrderBy(p => p.Role)];
        Path = data.Path is { } path ? new SavedPath(path) : null;
        Host = data.Host is { } host ? new SavedHost(host) : null;
    }

    /// <summary>Fichier d'origine.</summary>
    public string FilePath { get; }

    public SessionOptions Options { get; }
    public SessionState State => SessionState.Stopped;
    public SessionInfo Info { get; }
    SessionInfo? IMonitoringSession.Info => Info;
    public IResultStore Results => _results;
    public StatisticsSnapshot Statistics => _statistics.Snapshot();
    public StabilityState Stability { get; }
    public IPathTracker? Path { get; }
    public IHostMonitor? Host { get; }
    public IReadOnlyList<TestPoint> Points { get; }
    public bool IsSaved => true;

    public event EventHandler<ProbeResultEventArgs>? ResultAvailable { add { } remove { } }
    public event EventHandler<SessionStateChangedEventArgs>? StateChanged { add { } remove { } }
    public event EventHandler<SessionMarkerEventArgs>? MarkerAdded { add { } remove { } }
    public event EventHandler<SessionErrorEventArgs>? ErrorOccurred { add { } remove { } }

    public IReadOnlyList<SessionMarker> GetMarkers() => _markers;
    public void MarkSaved() { }
    public Task<StartError> StartAsync(CancellationToken cancellationToken = default) => Task.FromResult(StartError.InvalidState);
    public void Pause() { }
    public void Resume() { }
    public Task StopAsync() => Task.CompletedTask;
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static TestPoint ToPoint(PointData data, int count)
    {
        var samples = data.Samples.ToSamples();
        if (data.Samples.First + samples.Length != count) throw new InvalidDataException("Point décalé par rapport à la destination.");
        var point = new TestPoint(data.Role, data.Address, data.Profile, data.Hop, data.Samples.First);
        foreach (var sample in samples)
        {
            point.OnSent(sample with { RttMs = 0, Status = ProbeStatus.Pending });
            if (sample.Status != ProbeStatus.Pending) point.OnCompleted(sample);
        }

        return point;
    }

    private sealed class SavedPath : IPathTracker
    {
        private readonly PathSnapshot _snapshot;
        private readonly Dictionary<int, HopSampleStore> _hops = [];

        public SavedPath(PathData data)
        {
            _snapshot = data.Snapshot with { State = PathState.Stopped };
            foreach (var hop in data.Hops)
            {
                var samples = hop.Samples.ToSamples();
                if (hop.Levels.Length != samples.Length || hop.Responders.Length != samples.Length
                    || hop.Samples.First + samples.Length > _snapshot.Rounds)
                {
                    throw new InvalidDataException("Saut incohérent.");
                }

                var responders = _snapshot.Hops.FirstOrDefault(h => h.Number == hop.Number)?.Responders.Count ?? HopSample.NoResponder;
                var store = new HopSampleStore(hop.Samples.First);
                for (var i = 0; i < samples.Length; i++)
                {
                    var level = (SignalLevel)checked((byte)(hop.Levels[i] - '0'));
                    if (!Enum.IsDefined(level)) throw new InvalidDataException("Mesure d'un saut invalide.");
                    var responder = hop.Responders[i];
                    store.Append(new HopSample(samples[i].Sequence, samples[i].OffsetMs, samples[i].RttMs, samples[i].Status, level,
                        responder >= 0 && responder < responders ? (byte)responder : HopSample.NoResponder));
                }

                _hops.Add(hop.Number, store);
            }
        }

        public PathState State => PathState.Stopped;
        public PathSnapshot Snapshot() => _snapshot;
        public IHopSampleStore? GetSamples(int hop) => _hops.GetValueOrDefault(hop);

        public event EventHandler<PathRoundEventArgs>? RoundCompleted { add { } remove { } }
        public event EventHandler<PathChangedEventArgs>? PathChanged { add { } remove { } }

        public void Start(IPAddress target, long clockStart) { }
        public void Pause() { }
        public void Resume() { }
        public void Rediscover() { }
        public Task StopAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class SavedHost(HostData data) : IHostMonitor, IHostInitialSnapshot
    {
        public string InterfaceId => data.InterfaceId;
        public HostSnapshot? Initial => data.Initial;
        public HostSnapshot? Current => data.Current;
        public IReadOnlyList<HostEvent> GetEvents(DateTimeOffset since) => [.. data.Events.Where(e => e.Timestamp >= since)];
        public event EventHandler<HostEventArgs>? EventRaised { add { } remove { } }
        public void Dispose() { }
    }
}

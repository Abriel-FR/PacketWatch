using System.Net;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Host;
using PacketWatch.Core.Multi;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Tests.Lot30;

/// <summary>Lot 30 : fabrique de faux multi-cibles pilotés par les tests de l'App.</summary>
internal sealed class FakeMultiFactory : IMultiTargetSessionFactory
{
    public List<FakeMultiSession> Sessions { get; } = [];
    public StartError Error { get; set; }
    public bool Throw { get; set; }

    public IMultiTargetSession Create(MultiTargetOptions options)
    {
        if (Throw) throw new InvalidOperationException("boom");
        var s = new FakeMultiSession(options, Error);
        Sessions.Add(s);
        return s;
    }
}

/// <summary>
/// Faux multi-cibles : couloirs par défaut Passerelle · DNS → Opérateur → Internet → Destination ; <see cref="Round"/> ajoute un
/// tour à tous les magasins et lève <see cref="RoundCompleted"/> avec l'instantané ; verdict et chiffres par couloir imposables.
/// </summary>
internal sealed class FakeMultiSession : IMultiTargetSession
{
    public static readonly RouteInfo Route = new(IPAddress.Parse("192.168.1.50"), "Ethernet", "Realtek", InterfaceKind.Ethernet);

    private readonly StartError _error;
    private readonly List<Lane> _lanes = [];
    private readonly List<SessionMarker> _markers = [];
    private SessionState _state = SessionState.Idle;
    private int _rounds;
    private int _custom;

    public sealed class Lane(LaneDefinition definition, IPAddress? address, int firstRound)
    {
        public LaneDefinition Definition { get; } = definition;
        public IPAddress? Address { get; } = address;
        public int FirstRound { get; } = firstRound;
        public ResultStore Store { get; } = new();
        public StatisticsSnapshot? Statistics { get; set; }
        public double WindowLoss { get; set; }
        public double? Simultaneous { get; set; }
        public double? SimultaneousTotal { get; set; }
    }

    public FakeMultiSession(MultiTargetOptions options, StartError error)
    {
        Options = options;
        _error = error;
    }

    public MultiTargetOptions Options { get; }
    public SessionState State => _state;
    public SessionInfo? Info { get; private set; }
    public IReadOnlyList<Lane> FakeLanes => _lanes;
    public LocalizationVerdict Verdict { get; set; } = LocalizationVerdict.Pending;
    public LaneError NextAddError { get; set; }
    public IPAddress? NextAddAddress { get; set; } = IPAddress.Parse("10.0.0.50");
    public bool Disposed { get; private set; }
    public bool Stopped { get; private set; }
    public bool ThrowOnSnapshot { get; set; }
    public int SnapshotReads { get; private set; }
    public IHostMonitor? HostMonitor { get; set; }
    public List<string> Added { get; } = [];

    public IReadOnlyList<LaneDefinition> Lanes => [.. _lanes.Select(l => l.Definition)];

    public IResultStore? GetResults(string laneId) => _lanes.FirstOrDefault(l => l.Definition.Id == laneId)?.Store;

    public MultiSnapshot Snapshot
    {
        get
        {
            SnapshotReads++;
            if (ThrowOnSnapshot) throw new InvalidOperationException("snapshot");
            return Build();
        }
    }

    public MultiSnapshot Build() => new(_rounds, [.. _lanes.Select(l => new LaneSnapshot(
        l.Definition, l.Address, l.FirstRound, l.Statistics ?? StatisticsSnapshot.Empty, l.WindowLoss,
        l.Definition.Role == LaneRole.Destination ? null : l.Simultaneous,
        l.Definition.Role == LaneRole.Destination ? null : l.SimultaneousTotal))], Verdict);

    public IReadOnlyList<SessionMarker> GetMarkers() => [.. _markers];
    public IHostMonitor? Host => HostMonitor;
    public bool IsSaved { get; private set; }
    public void MarkSaved() => IsSaved = true;

    public event EventHandler<MultiRoundEventArgs>? RoundCompleted;
    public event EventHandler<SessionStateChangedEventArgs>? StateChanged;
    public event EventHandler<SessionMarkerEventArgs>? MarkerAdded;
    public event EventHandler? LanesChanged;

    public Lane AddFake(string id, LaneRole role, string label, string? address, int firstRound = 0)
    {
        var lane = new Lane(new LaneDefinition(id, role, label, address ?? label) { MergedWithDns = role == LaneRole.Gateway },
                            address is null ? null : IPAddress.Parse(address), firstRound);
        for (var r = 0; r < _rounds; r++) lane.Store.Append(new ProbeResult(r, -1, 0, ProbeStatus.Pending));
        var at = _lanes.FindIndex(l => l.Definition.Role == LaneRole.Destination);
        if (role == LaneRole.Destination || at < 0) _lanes.Add(lane);
        else _lanes.Insert(at, lane);
        return lane;
    }

    public Task<StartError> StartAsync(CancellationToken cancellationToken = default)
    {
        if (_error != StartError.None) return Task.FromResult(_error);
        AddFake("gw", LaneRole.Gateway, "Passerelle · DNS", "192.168.1.254");
        AddFake("op", LaneRole.Operator, "Opérateur", "80.10.20.1");
        AddFake("net", LaneRole.Internet, "Internet", "1.1.1.1");
        var dst = IPAddress.TryParse(Options.Destination, out var ip) ? ip : IPAddress.Parse("203.0.113.40");
        AddFake("dst", LaneRole.Destination, Options.Destination, dst.ToString());
        Info = new SessionInfo(Options.Destination, dst, ThresholdProfile.Internet, DateTimeOffset.Now.AddSeconds(-30), Route)
        {
            SourceInterface = Options.SourceInterface,
        };
        _state = SessionState.Running;
        return Task.FromResult(StartError.None);
    }

    /// <summary>Un tour : un résultat par couloir (statut par identifiant, succès 5 ms par défaut).</summary>
    public void Round(IReadOnlyDictionary<string, (ProbeStatus Status, ushort Rtt)>? outcomes = null)
    {
        var round = _rounds;
        foreach (var l in _lanes)
        {
            if (l.Address is null || round < l.FirstRound)
            {
                l.Store.Append(new ProbeResult(round, -1, 0, ProbeStatus.Pending));
                continue;
            }

            var (status, rtt) = outcomes is not null && outcomes.TryGetValue(l.Definition.Id, out var o) ? o : (ProbeStatus.Success, (ushort)5);
            l.Store.Append(new ProbeResult(round, round * 200, 0, ProbeStatus.Pending));
            l.Store.Complete(new ProbeResult(round, round * 200, status == ProbeStatus.Success ? rtt : (ushort)0, status));
        }
        _rounds++;
        RoundCompleted?.Invoke(this, new MultiRoundEventArgs(_rounds, Build()));
    }

    public void Rounds(int count)
    {
        for (var i = 0; i < count; i++) Round();
    }

    public void Mark(MarkerKind kind)
    {
        var m = new SessionMarker(_rounds, _rounds * 200, kind);
        _markers.Add(m);
        MarkerAdded?.Invoke(this, new SessionMarkerEventArgs(m, Info!));
    }

    public void RaiseLanesChanged() => LanesChanged?.Invoke(this, EventArgs.Empty);

    public Task<LaneError> AddLaneAsync(string target, CancellationToken cancellationToken = default)
    {
        Added.Add(target);
        if (_state is not (SessionState.Running or SessionState.Paused)) return Task.FromResult(LaneError.InvalidState);
        if (NextAddError != LaneError.None) return Task.FromResult(NextAddError);
        if (_lanes.Count >= MultiTargetOptions.MaxLanes) return Task.FromResult(LaneError.TooManyLanes);
        AddFake($"c{++_custom}", LaneRole.Custom, target, NextAddAddress?.ToString(), _rounds);
        LanesChanged?.Invoke(this, EventArgs.Empty);
        return Task.FromResult(LaneError.None);
    }

    public LaneError RemoveLane(string laneId)
    {
        if (_state is not (SessionState.Running or SessionState.Paused)) return LaneError.InvalidState;
        var lane = _lanes.FirstOrDefault(l => l.Definition.Id == laneId);
        if (lane is null) return LaneError.UnknownLane;
        if (lane.Definition.Role == LaneRole.Destination) return LaneError.CannotRemoveDestination;
        _lanes.Remove(lane);
        LanesChanged?.Invoke(this, EventArgs.Empty);
        return LaneError.None;
    }

    public void Pause() => SetState(SessionState.Running, SessionState.Paused);
    public void Resume() => SetState(SessionState.Paused, SessionState.Running);

    private void SetState(SessionState from, SessionState to)
    {
        if (_state != from) return;
        _state = to;
        StateChanged?.Invoke(this, new SessionStateChangedEventArgs(from, to));
    }

    public Task StopAsync()
    {
        Stopped = true;
        if (Info is not null && _state != SessionState.Stopped)
        {
            var previous = _state;
            _state = SessionState.Stopped;
            StateChanged?.Invoke(this, new SessionStateChangedEventArgs(previous, SessionState.Stopped));
        }
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        if (Info is not null) _state = SessionState.Stopped;
        return ValueTask.CompletedTask;
    }
}

/// <summary>Faux relevé du poste (événements de la fenêtre pour « voir Poste »).</summary>
internal sealed class FakeHost : IHostMonitor
{
    public string InterfaceId => "{ETH}";
    public HostSnapshot? Current => null;
    public List<HostEvent> Events { get; } = [];
    public event EventHandler<HostEventArgs>? EventRaised { add { } remove { } }
    public IReadOnlyList<HostEvent> GetEvents(DateTimeOffset since) => [.. Events.Where(e => e.Timestamp >= since)];
    public void Dispose() { }
}

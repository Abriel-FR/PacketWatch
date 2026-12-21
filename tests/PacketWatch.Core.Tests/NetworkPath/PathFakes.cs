using System.Collections.Concurrent;
using System.Net;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Session;

namespace PacketWatch.Core.Tests.NetworkPath;

/// <summary>
/// Réseau simulé pour <see cref="ITtlPingSender"/> : routeurs aux TTL 1 à n (<c>null</c> = muet),
/// destination au TTL n + 1. Modifiable entre deux tours.
/// </summary>
internal sealed class FakeTtlNetwork : ITtlPingSender
{
    private readonly ConcurrentQueue<int> _ttls = new();

    public FakeTtlNetwork(IPAddress target, params string?[] routers)
    {
        Target = target;
        Routers = routers.Select(r => r is null ? null : IPAddress.Parse(r)).ToList();
    }

    public IPAddress Target { get; }

    /// <summary>Routeurs intermédiaires ; <c>null</c> = ne répond jamais.</summary>
    public List<IPAddress?> Routers { get; set; }

    public bool DestinationSilent { get; set; }

    public bool NetworkDown { get; set; }

    /// <summary>TTL qui expirent au prochain envoi (perte ponctuelle).</summary>
    public HashSet<int> Drop { get; } = [];

    /// <summary>Remplace la réponse d'un TTL (prioritaire).</summary>
    public Func<int, TtlPingOutcome?>? Override { get; set; }

    public ushort RttMs { get; set; } = 5;

    public bool Disposed { get; private set; }

    public int Calls => _ttls.Count;

    public IReadOnlyList<int> SentTtls => _ttls.ToArray();

    public ValueTask<TtlPingOutcome> SendAsync(IPAddress target, int ttl, int timeoutMs, int packetSize, CancellationToken cancellationToken)
    {
        _ttls.Enqueue(ttl);
        return ValueTask.FromResult(Answer(ttl));
    }

    private TtlPingOutcome Answer(int ttl)
    {
        if (NetworkDown)
        {
            return new TtlPingOutcome(ProbeStatus.NetworkUnavailable, null, false, 0);
        }

        if (Override?.Invoke(ttl) is { } forced)
        {
            return forced;
        }

        if (Drop.Contains(ttl))
        {
            return Timeout;
        }

        if (ttl <= Routers.Count)
        {
            return Routers[ttl - 1] is { } router ? new TtlPingOutcome(ProbeStatus.Success, router, false, RttMs) : Timeout;
        }

        return DestinationSilent ? Timeout : new TtlPingOutcome(ProbeStatus.Success, Target, true, RttMs);
    }

    public static TtlPingOutcome Timeout => new(ProbeStatus.Timeout, null, false, 0);

    public void Dispose() => Disposed = true;
}

internal sealed class FakeNames : IReverseNameResolver
{
    private readonly ConcurrentDictionary<IPAddress, string?> _known = new();

    public Dictionary<string, string> Names { get; } = [];

    public ConcurrentBag<IPAddress> Requested { get; } = [];

    public ValueTask<string?> ResolveAsync(IPAddress address, CancellationToken cancellationToken)
    {
        Requested.Add(address);
        var name = Names.TryGetValue(address.ToString(), out var n) ? n : null;
        _known[address] = name;
        return ValueTask.FromResult(name);
    }

    public bool TryGetCached(IPAddress address, out string? name) => _known.TryGetValue(address, out name);
}

/// <summary>Relevé factice pour les tests d'intégration à la session.</summary>
internal sealed class FakePathTracker : IPathTracker
{
    public PathState State { get; private set; } = PathState.Idle;
    public IPAddress? Target { get; private set; }
    public long ClockStart { get; private set; }
    public int StartCalls { get; private set; }
    public int PauseCalls { get; private set; }
    public int ResumeCalls { get; private set; }
    public int RediscoverCalls { get; private set; }
    public int StopCalls { get; private set; }
    public bool Disposed { get; private set; }
    public bool HasPathChangedSubscribers => PathChanged is not null;

    public event EventHandler<PathRoundEventArgs>? RoundCompleted;
    public event EventHandler<PathChangedEventArgs>? PathChanged;

    public PathSnapshot Snapshot() => PathSnapshot.Empty with { State = State };
    public IHopSampleStore? GetSamples(int hop) => null;

    public void Start(IPAddress target, long clockStart)
    {
        StartCalls++;
        Target = target;
        ClockStart = clockStart;
        State = PathState.Tracking;
    }

    public void Pause() { PauseCalls++; State = PathState.Paused; }
    public void Resume() { ResumeCalls++; State = PathState.Tracking; }
    public void Rediscover() => RediscoverCalls++;
    public Task StopAsync() { StopCalls++; State = PathState.Stopped; return Task.CompletedTask; }
    public ValueTask DisposeAsync() { Disposed = true; State = PathState.Stopped; return default; }

    public void RaisePathChanged(PathChange change, int offsetMs) => PathChanged?.Invoke(this, new PathChangedEventArgs(change, offsetMs));
    public void RaiseRound() => RoundCompleted?.Invoke(this, new PathRoundEventArgs(0, Snapshot()));
}

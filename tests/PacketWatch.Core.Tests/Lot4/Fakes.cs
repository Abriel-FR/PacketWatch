using System.Net;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;

namespace PacketWatch.Core.Tests.Lot4;

internal sealed class FakeScheduler : IProbeScheduler
{
    private int _next;

    public event Action<ProbeResult>? ProbeSent;
    public event Action<ProbeResult>? ProbeCompleted;

    public bool IsRunning { get; private set; }
    public bool IsPaused { get; private set; }
    public int NextSequence => Volatile.Read(ref _next);
    public IPAddress? Target { get; private set; }
    public ProbeOptions? Options { get; private set; }
    public int PauseCalls { get; private set; }
    public int ResumeCalls { get; private set; }
    public int StopCalls { get; private set; }
    public bool Disposed { get; private set; }
    public TaskCompletionSource StopGate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool BlockStop { get; set; }
    public Exception? StartThrows { get; set; }
    public bool HasSubscribers => ProbeSent is not null || ProbeCompleted is not null;

    public void Start(IPAddress target, ProbeOptions options)
    {
        if (StartThrows is not null) throw StartThrows;
        Target = target; Options = options; IsRunning = true;
    }

    public void Pause() { PauseCalls++; IsPaused = true; }
    public void Resume() { ResumeCalls++; IsPaused = false; }

    public Task StopAsync()
    {
        StopCalls++;
        IsRunning = false;
        return BlockStop ? StopGate.Task : Task.CompletedTask;
    }

    public ValueTask DisposeAsync() { Disposed = true; IsRunning = false; StopGate.TrySetResult(); return default; }

    /// <summary>Simule un envoi : retourne la séquence attribuée.</summary>
    public int Send(int offsetMs)
    {
        var seq = _next++;
        ProbeSent?.Invoke(new ProbeResult(seq, offsetMs, 0, ProbeStatus.Pending));
        return seq;
    }

    public void Complete(int seq, int offsetMs, ProbeStatus status, ushort rtt = 0) =>
        ProbeCompleted?.Invoke(new ProbeResult(seq, offsetMs, rtt, status));
}

internal sealed class FakeDestinationResolver : IDestinationResolver
{
    public ResolutionResult Result { get; set; } = ResolutionResult.Ok(IPAddress.Parse("192.168.1.1"));
    public TaskCompletionSource? Gate { get; set; }
    public string? LastInput { get; private set; }
    public AddressFamilyPreference LastFamily { get; private set; }
    public int Calls { get; private set; }

    public async Task<ResolutionResult> ResolveAsync(string input, AddressFamilyPreference family, CancellationToken cancellationToken)
    {
        Calls++; LastInput = input; LastFamily = family;
        if (Gate is not null)
        {
            try { await Gate.Task.WaitAsync(cancellationToken); }
            catch (OperationCanceledException) { return ResolutionResult.Fail(ResolutionError.Failed); }
        }
        return Result;
    }
}

internal sealed class FakeRouteResolver : IRouteResolver
{
    public RouteInfo? Route { get; set; } = Routes.Ethernet;
    public int Calls { get; private set; }
    public RouteInfo? Resolve(IPAddress destination) { Calls++; return Route; }
}

internal sealed class FakeNetworkMonitor : INetworkChangeMonitor
{
    public event Action? NetworkChanged;
    public bool Disposed { get; private set; }
    public bool HasSubscribers => NetworkChanged is not null;
    public void Raise() => NetworkChanged?.Invoke();
    public void Dispose() => Disposed = true;
}

internal sealed class FakePingSender : IPingSender
{
    public bool Disposed { get; private set; }
    public ValueTask<PingOutcome> SendAsync(IPAddress target, int timeoutMs, int packetSize, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new PingOutcome(ProbeStatus.Success, 1));
    public void Dispose() => Disposed = true;
}

/// <summary>Classifieur minimal conforme au §5.4 (le vrai est testé au lot 1).</summary>
internal sealed class FakeClassifier : ISignalClassifier
{
    public ThresholdProfile SelectProfile(IPAddress target) =>
        target.ToString().StartsWith("192.168.", StringComparison.Ordinal) ? ThresholdProfile.Lan : ThresholdProfile.Internet;

    public SignalLevel Classify(in ProbeResult result, ThresholdProfile profile) =>
        result.Status switch
        {
            ProbeStatus.Pending => SignalLevel.Pending,
            ProbeStatus.Success when result.RttMs < profile.MediumFromMs => SignalLevel.Good,
            ProbeStatus.Success when result.RttMs < profile.BadFromMs => SignalLevel.Medium,
            ProbeStatus.Success => SignalLevel.Bad,
            _ => SignalLevel.Lost,
        };
}

internal static class Routes
{
    public static RouteInfo Ethernet { get; } = new(IPAddress.Parse("192.168.1.25"), "Ethernet", "Intel", InterfaceKind.Ethernet);
    public static RouteInfo Vpn { get; } = new(IPAddress.Parse("10.99.0.12"), "VPN", "WireGuard", InterfaceKind.Vpn);
}

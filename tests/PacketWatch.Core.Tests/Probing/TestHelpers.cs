using System.Collections.Concurrent;
using System.Net;
using PacketWatch.Core.Probing;

namespace PacketWatch.Core.Tests.Probing;

/// <summary>Faux émetteur : chaque envoi attend que le test le termine.</summary>
internal sealed class ManualPingSender : IPingSender
{
    private readonly ConcurrentDictionary<int, TaskCompletionSource<PingOutcome>> _calls = new();
    private int _count;

    public int CallCount => Volatile.Read(ref _count);

    public int MaxConcurrent { get; private set; }

    private int _active;

    public async ValueTask<PingOutcome> SendAsync(IPAddress target, int timeoutMs, int packetSize, CancellationToken cancellationToken)
    {
        var index = Interlocked.Increment(ref _count) - 1;
        var tcs = _calls.GetOrAdd(index, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));
        var active = Interlocked.Increment(ref _active);
        lock (_calls) { MaxConcurrent = Math.Max(MaxConcurrent, active); }
        try
        {
            return await tcs.Task.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return new PingOutcome(ProbeStatus.Error, 0);
        }
        finally
        {
            Interlocked.Decrement(ref _active);
        }
    }

    public void Complete(int call, PingOutcome outcome) =>
        _calls.GetOrAdd(call, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult(outcome);

    public void CompleteAll(PingOutcome outcome)
    {
        for (var i = 0; i < CallCount; i++)
        {
            Complete(i, outcome);
        }
    }

    public void Dispose() { }
}

/// <summary>Faux émetteur à réponse immédiate ou différée (temps réel).</summary>
internal sealed class DelegatePingSender(Func<int, CancellationToken, ValueTask<PingOutcome>> send) : IPingSender
{
    private int _count;

    public ValueTask<PingOutcome> SendAsync(IPAddress target, int timeoutMs, int packetSize, CancellationToken cancellationToken) =>
        send(Interlocked.Increment(ref _count) - 1, cancellationToken);

    public void Dispose() { }
}

/// <summary>Journal thread-safe des événements du planificateur.</summary>
internal sealed class ProbeLog
{
    private readonly List<(string Kind, ProbeResult Result)> _events = [];

    public void Attach(IProbeScheduler scheduler)
    {
        scheduler.ProbeSent += r => { lock (_events) { _events.Add(("sent", r)); } };
        scheduler.ProbeCompleted += r => { lock (_events) { _events.Add(("done", r)); } };
    }

    public List<(string Kind, ProbeResult Result)> Events { get { lock (_events) { return [.. _events]; } } }

    public List<ProbeResult> Sent => Events.Where(e => e.Kind == "sent").Select(e => e.Result).ToList();

    public List<ProbeResult> Completed => Events.Where(e => e.Kind == "done").Select(e => e.Result).ToList();
}

internal static class Wait
{
    public static void For(Func<bool> condition, int timeoutMs = 5000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline)
            {
                throw new TimeoutException("Condition non atteinte.");
            }

            Thread.Sleep(1);
        }
    }

    /// <summary>
    /// Avance l'horloge factice après avoir laissé la boucle d'envoi se garer sur son délai :
    /// un délai créé après l'avance partirait de la nouvelle heure et décalerait l'échéance.
    /// </summary>
    public static void Advance(Microsoft.Extensions.Time.Testing.FakeTimeProvider time, TimeSpan delta)
    {
        Thread.Sleep(30);
        time.Advance(delta);
    }

    /// <summary>Laisse aux threads du pool le temps d'agir (pour vérifier qu'il ne se passe rien).</summary>
    public static void Settle() => Thread.Sleep(100);
}

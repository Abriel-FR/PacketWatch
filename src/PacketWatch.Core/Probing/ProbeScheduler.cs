using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;

namespace PacketWatch.Core.Probing;

/// <summary>
/// Cadence les pings sur l'intervalle, les numérote et les horodate (dossier §5.1).
/// </summary>
/// <remarks>
/// <para>
/// Cadence sur échéances absolues (début + n × intervalle) mesurées sur l'horloge monotone de
/// <see cref="TimeProvider"/> : la granularité du minuteur système (~15,6 ms sous Windows) décale
/// chaque envoi de quelques ms mais ne s'accumule jamais. En cas de retard d'au moins un intervalle
/// (machine en veille, charge), les créneaux manqués sont abandonnés : pas de rafale de rattrapage.
/// </para>
/// <para>
/// Après <see cref="Pause"/> ou le début de <see cref="StopAsync"/>, aucun nouveau numéro n'est attribué :
/// <see cref="NextSequence"/> lu à cet instant est donc une position de marquage fiable.
/// Les gestionnaires de <see cref="ProbeSent"/> sont appelés depuis la boucle d'envoi : ils doivent être brefs.
/// </para>
/// <para>Ne possède pas le <see cref="IPingSender"/> : sa libération incombe à l'appelant.</para>
/// </remarks>
public sealed class ProbeScheduler : IProbeScheduler
{
    /// <summary>Avance tolérée sur une échéance avant de se rendormir.</summary>
    private static readonly TimeSpan EarlyWakeTolerance = TimeSpan.FromMilliseconds(1);

    private readonly IPingSender _sender;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private readonly ConcurrentDictionary<int, Task> _inFlight = new();
    private readonly CancellationTokenSource _disposeCts = new();

    private CancellationTokenSource? _loopCts;
    private Task _loop = Task.CompletedTask;
    private Task? _stopTask;
    private TaskCompletionSource? _resumeSignal;
    private long _startTimestamp;
    private int _nextSequence;
    private bool _running;
    private bool _paused;
    private bool _disposed;

    public ProbeScheduler(IPingSender sender, TimeProvider? timeProvider = null)
    {
        _sender = sender ?? throw new ArgumentNullException(nameof(sender));
        _time = timeProvider ?? TimeProvider.System;
    }

    public event Action<ProbeResult>? ProbeSent;

    public event Action<ProbeResult>? ProbeCompleted;

    public bool IsRunning
    {
        get { lock (_gate) { return _running; } }
    }

    public bool IsPaused
    {
        get { lock (_gate) { return _paused; } }
    }

    public int NextSequence => Volatile.Read(ref _nextSequence);

    /// <summary>Nombre de pings actuellement en vol (diagnostic, tests).</summary>
    internal int InFlightCount => _inFlight.Count;

    public void Start(IPAddress target, ProbeOptions options)
    {
        ArgumentNullException.ThrowIfNull(target);
        Validate(options);

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_running)
            {
                throw new InvalidOperationException("Le planificateur est déjà démarré.");
            }

            _running = true;
            _paused = false;
            _resumeSignal = null;
            Volatile.Write(ref _nextSequence, 0);
            _startTimestamp = _time.GetTimestamp();
            _loopCts = new CancellationTokenSource();

            var token = _loopCts.Token;
            _loop = Task.Run(() => RunAsync(target, options, token), CancellationToken.None);
        }
    }

    public void Pause()
    {
        lock (_gate)
        {
            if (!_running || _paused || _stopTask is not null)
            {
                return;
            }

            _paused = true;
            _resumeSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    public void Resume()
    {
        TaskCompletionSource? signal;
        lock (_gate)
        {
            if (!_paused)
            {
                return;
            }

            _paused = false;
            signal = _resumeSignal;
            _resumeSignal = null;
        }

        signal?.TrySetResult();
    }

    public Task StopAsync()
    {
        lock (_gate)
        {
            if (_stopTask is not null)
            {
                return _stopTask;
            }

            if (!_running)
            {
                return Task.CompletedTask;
            }

            _paused = false;
            _resumeSignal = null;
            _loopCts!.Cancel();
            _stopTask = Task.Run(StopCoreAsync, CancellationToken.None);
            return _stopTask;
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        // Fermeture de la fenêtre : on n'attend pas les réponses, on annule les envois en vol.
        await _disposeCts.CancelAsync().ConfigureAwait(false);
        await StopAsync().ConfigureAwait(false);
        _disposeCts.Dispose();
    }

    internal static void Validate(ProbeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (!ProbeOptions.AllowedIntervalsMs.Contains(options.IntervalMs))
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.IntervalMs,
                $"Intervalle non autorisé ({string.Join(", ", ProbeOptions.AllowedIntervalsMs)} ms).");
        }

        if (options.TimeoutMs is < 1 or > 60_000)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.TimeoutMs, "Timeout hors de [1, 60000] ms.");
        }

        if (options.PacketSize is < 0 or > 65_500)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.PacketSize, "Taille de paquet hors de [0, 65500] octets.");
        }
    }

    private async Task RunAsync(IPAddress target, ProbeOptions options, CancellationToken token)
    {
        var interval = TimeSpan.FromMilliseconds(options.IntervalMs);
        var deadline = TimeSpan.Zero;

        try
        {
            while (true)
            {
                // Boucle : un minuteur peut se réveiller quelques ms trop tôt.
                TimeSpan wait;
                while ((wait = deadline - Elapsed()) > EarlyWakeTolerance)
                {
                    await Task.Delay(wait, _time, token).ConfigureAwait(false);
                }

                ProbeResult pending;
                Task? resume;
                lock (_gate)
                {
                    token.ThrowIfCancellationRequested();
                    resume = _paused ? _resumeSignal?.Task : null;
                    pending = resume is null ? Allocate() : default;
                }

                if (resume is not null)
                {
                    await resume.WaitAsync(token).ConfigureAwait(false);

                    // Reprise : envoi immédiat, la cadence repart de cet instant.
                    deadline = Elapsed();
                    continue;
                }

                Dispatch(pending, target, options);

                deadline = NextDeadline(deadline, interval, Elapsed());
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Arrêt demandé.
        }
    }

    /// <summary>Premier créneau (début + k × intervalle) strictement postérieur à <paramref name="now"/>, après <paramref name="current"/>.</summary>
    internal static TimeSpan NextDeadline(TimeSpan current, TimeSpan interval, TimeSpan now)
    {
        var next = current + interval;
        if (next <= now)
        {
            next += interval * ((now - next).Ticks / interval.Ticks + 1);
        }

        return next;
    }

    /// <summary>Attribue le numéro suivant ; appelé sous verrou.</summary>
    private ProbeResult Allocate()
    {
        var sequence = _nextSequence;
        Volatile.Write(ref _nextSequence, sequence + 1);
        var offset = (int)Math.Min(Elapsed().TotalMilliseconds, int.MaxValue);
        return new ProbeResult(sequence, offset, 0, ProbeStatus.Pending);
    }

    private void Dispatch(ProbeResult pending, IPAddress target, ProbeOptions options)
    {
        // ProbeSent avant le lancement de l'envoi : il précède toujours le ProbeCompleted correspondant.
        Raise(ProbeSent, pending);

        var abort = _disposeCts.Token;
        var task = Task.Run(() => ProbeAsync(pending, target, options, abort), CancellationToken.None);
        var sequence = pending.Sequence;
        _inFlight[sequence] = task;
        _ = task.ContinueWith(
            _ => _inFlight.TryRemove(sequence, out Task? _),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private async Task ProbeAsync(ProbeResult pending, IPAddress target, ProbeOptions options, CancellationToken abort)
    {
        PingOutcome outcome;
        try
        {
            outcome = await _sender.SendAsync(target, options.TimeoutMs, options.PacketSize, abort).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Trace.TraceError($"PacketWatch probe #{pending.Sequence}: {ex}");
            outcome = new PingOutcome(ProbeStatus.Error, 0);
        }

        if (abort.IsCancellationRequested)
        {
            // Session libérée : plus personne n'écoute.
            return;
        }

        var status = outcome.Status == ProbeStatus.Pending ? ProbeStatus.Error : outcome.Status;
        var rtt = status == ProbeStatus.Success ? outcome.RttMs : (ushort)0;
        Raise(ProbeCompleted, pending with { Status = status, RttMs = rtt });
    }

    private async Task StopCoreAsync()
    {
        try
        {
            await _loop.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Trace.TraceError($"PacketWatch scheduler loop: {ex}");
        }

        // La boucle est terminée : plus aucun envoi ne peut s'ajouter.
        await Task.WhenAll(_inFlight.Values).ConfigureAwait(false);

        lock (_gate)
        {
            _loopCts?.Dispose();
            _loopCts = null;
            _running = false;
            _stopTask = null;
        }
    }

    private TimeSpan Elapsed() => _time.GetElapsedTime(_startTimestamp);

    private static void Raise(Action<ProbeResult>? handler, ProbeResult result)
    {
        if (handler is null)
        {
            return;
        }

        try
        {
            handler(result);
        }
        catch (Exception ex)
        {
            // Un abonné défaillant ne doit pas interrompre la mesure.
            Trace.TraceError($"PacketWatch probe event handler: {ex}");
        }
    }
}

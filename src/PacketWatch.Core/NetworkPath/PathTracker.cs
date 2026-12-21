using System.Diagnostics;
using System.Net;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Session;

namespace PacketWatch.Core.NetworkPath;

/// <summary>
/// Relevé continu du chemin (§V2.2.1) : découverte (TTL 1 à <see cref="PathOptions.MaxHops"/> en parallèle),
/// puis un tour par <see cref="PathOptions.RoundIntervalMs"/>, redécouverte périodique, sur demande et quand un tour
/// révèle un chemin plus court ou plus long. La logique est dans <see cref="PathModel"/> ; cette classe gère la boucle,
/// les envois, le verrou et les événements.
/// </summary>
/// <remarks>
/// <para>Événements levés sur un thread du pool, hors du verrou du relevé.</para>
/// <para>Réseau indisponible (tout échoue en <see cref="ProbeStatus.NetworkUnavailable"/>) : les tours sont suspendus,
/// une découverte est retentée toutes les <see cref="RetryMs"/> ms ou sur <see cref="Rediscover"/>.</para>
/// </remarks>
public sealed class PathTracker : IPathTracker
{
    /// <summary>Délai de nouvelle tentative quand aucun saut n'est connu ou que le réseau est indisponible.</summary>
    internal const int RetryMs = 5000;

    private readonly object _gate = new();
    private readonly PathOptions _options;
    private readonly ITtlPingSender _sender;
    private readonly IReverseNameResolver? _names;
    private readonly Nearby.IHopVendorResolver? _vendors;
    private readonly ISignalClassifier _classifier;
    private readonly TimeProvider _time;
    private readonly bool _ownsSender;
    private readonly bool _autoRun;
    private readonly CancellationTokenSource _lifetime = new();

    private PathModel? _model;
    private long _clockStart;
    private bool _started;
    private bool _paused;
    private bool _stopped;
    private bool _disposed;
    private bool _rediscoverRequested;
    private Task _loop = Task.CompletedTask;
    private Task? _stopTask;
    private TaskCompletionSource _wake = NewWake();

    /// <param name="options">Paramètres du relevé.</param>
    /// <param name="sender">Émetteur à TTL.</param>
    /// <param name="names">DNS inverse partagé ; <c>null</c> = pas de noms.</param>
    /// <param name="classifier">Profil et catégorie par saut ; <c>null</c> = <see cref="SignalClassifier.Instance"/>.</param>
    /// <param name="timeProvider">Horloge de la session.</param>
    /// <param name="ownsSender">Libère <paramref name="sender"/> avec le relevé.</param>
    /// <param name="vendors">Fabricant du saut 1 (table des voisins, lot 16a) ; <c>null</c> = pas de fabricant.</param>
    public PathTracker(
        PathOptions options,
        ITtlPingSender sender,
        IReverseNameResolver? names = null,
        ISignalClassifier? classifier = null,
        TimeProvider? timeProvider = null,
        bool ownsSender = true,
        Nearby.IHopVendorResolver? vendors = null)
        : this(options, sender, names, classifier, timeProvider, ownsSender, autoRun: true, vendors)
    {
    }

    /// <summary>Tests : <paramref name="autoRun"/> à <c>false</c>, la boucle n'est pas lancée, le test appelle <see cref="RunStepAsync"/>.</summary>
    internal PathTracker(
        PathOptions options,
        ITtlPingSender sender,
        IReverseNameResolver? names,
        ISignalClassifier? classifier,
        TimeProvider? timeProvider,
        bool ownsSender,
        bool autoRun,
        Nearby.IHopVendorResolver? vendors = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _sender = sender ?? throw new ArgumentNullException(nameof(sender));
        _names = names;
        _vendors = vendors;
        _classifier = classifier ?? SignalClassifier.Instance;
        _time = timeProvider ?? TimeProvider.System;
        _ownsSender = ownsSender;
        _autoRun = autoRun;
    }

    public event EventHandler<PathRoundEventArgs>? RoundCompleted;
    public event EventHandler<PathChangedEventArgs>? PathChanged;

    public PathState State
    {
        get { lock (_gate) { return ComputeState(); } }
    }

    public PathSnapshot Snapshot()
    {
        lock (_gate)
        {
            return _model?.Snapshot(ComputeState(), _names, _vendors) ?? PathSnapshot.Empty with { State = ComputeState() };
        }
    }

    public IHopSampleStore? GetSamples(int hop)
    {
        lock (_gate)
        {
            return _model?.GetSamples(hop);
        }
    }

    public void Start(IPAddress target, long clockStart)
    {
        ArgumentNullException.ThrowIfNull(target);
        lock (_gate)
        {
            if (_started || _stopped)
            {
                throw new InvalidOperationException("Relevé du chemin déjà démarré.");
            }

            _started = true;
            _clockStart = clockStart;
            _model = new PathModel(target, _options, _classifier);
            if (_autoRun)
            {
                var token = _lifetime.Token;
                _loop = Task.Run(() => RunAsync(token));
            }
        }
    }

    public void Pause()
    {
        lock (_gate)
        {
            if (_started && !_stopped)
            {
                _paused = true;
            }
        }
    }

    public void Resume()
    {
        lock (_gate)
        {
            if (_paused && !_stopped)
            {
                _paused = false;
                Wake();
            }
        }
    }

    public void Rediscover()
    {
        lock (_gate)
        {
            // Suivi ou réseau indisponible ; en pause, la demande est mémorisée pour la reprise. Sans effet pendant la première découverte.
            if (_started && !_stopped && _model is { } m && (m.Discovered || m.Unavailable))
            {
                _rediscoverRequested = true;
                Wake();
            }
        }
    }

    public Task StopAsync()
    {
        lock (_gate)
        {
            if (_stopTask is not null)
            {
                return _stopTask;
            }

            _stopped = true;
            _lifetime.Cancel();
            Wake();
            _stopTask = WaitLoopAsync(_loop);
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

        await StopAsync().ConfigureAwait(false);
        if (_ownsSender)
        {
            try
            {
                _sender.Dispose();
            }
            catch (Exception ex)
            {
                Trace.TraceError("PacketWatch : libération de l'émetteur TTL : {0}", ex);
            }
        }
    }

    // ------------------------------------------------------------------ Boucle

    private async Task RunAsync(CancellationToken token)
    {
        try
        {
            await RunDiscoveryAsync(token).ConfigureAwait(false);
            var interval = TimeSpan.FromMilliseconds(Math.Max(1, _options.RoundIntervalMs));
            var next = _time.GetTimestamp();
            while (!token.IsCancellationRequested)
            {
                if (IsPaused)
                {
                    await WaitAsync(Timeout.InfiniteTimeSpan, token).ConfigureAwait(false);
                    next = _time.GetTimestamp();
                    continue;
                }

                await RunStepAsync(token).ConfigureAwait(false);

                next += (long)(interval.TotalSeconds * _time.TimestampFrequency);
                var now = _time.GetTimestamp();
                if (next <= now)
                {
                    next = now; // tour en retard (découverte, machine chargée) : on se recale sans rattrapage
                    continue;
                }

                await WaitAsync(_time.GetElapsedTime(now, next), token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch : relevé du chemin interrompu : {0}", ex);
        }
    }

    /// <summary>Une itération de la boucle : redécouverte si due, puis un tour. Sans effet en pause ou arrêté.</summary>
    internal async Task RunStepAsync(CancellationToken token = default)
    {
        bool discover;
        lock (_gate)
        {
            if (!_started || _stopped || _paused || _model is null)
            {
                return;
            }

            var m = _model;
            var now = NowOffsetMs();
            var sinceAttempt = m.LastDiscoveryAttemptOffsetMs is { } a ? (long)now - a : long.MaxValue;
            var sinceDiscovery = m.LastDiscoveryOffsetMs is { } d ? (long)now - d : long.MaxValue;
            discover = m.Unavailable || m.Length == 0
                ? _rediscoverRequested || sinceAttempt >= Math.Min(RetryMs, _options.RediscoveryIntervalMs)
                : !m.Discovered || _rediscoverRequested || m.RediscoveryHint || sinceDiscovery >= _options.RediscoveryIntervalMs;
        }

        if (discover)
        {
            await RunDiscoveryAsync(token).ConfigureAwait(false);
        }

        bool round;
        lock (_gate)
        {
            round = !_stopped && !_paused && _model is { Unavailable: false, Length: > 0 };
        }

        if (round)
        {
            await RunRoundAsync(token).ConfigureAwait(false);
        }
    }

    /// <summary>Découverte complète : TTL 1 à <see cref="PathOptions.MaxHops"/> en parallèle.</summary>
    internal async Task RunDiscoveryAsync(CancellationToken token = default)
    {
        PathModel model;
        lock (_gate)
        {
            if (_model is null || _stopped)
            {
                return;
            }

            model = _model;
            _rediscoverRequested = false;
            model.RediscoveryHint = false;
        }

        var offset = NowOffsetMs();
        var max = Math.Clamp(_options.MaxHops, 1, 255);
        var tasks = new Task<TtlPingOutcome>[max];
        for (var ttl = 1; ttl <= max; ttl++)
        {
            tasks[ttl - 1] = SendSafeAsync(model.Target, ttl, token);
        }

        var outcomes = await Task.WhenAll(tasks).ConfigureAwait(false);

        List<PathChange> changes;
        IReadOnlyList<IPAddress> fresh;
        lock (_gate)
        {
            if (_stopped || token.IsCancellationRequested)
            {
                return;
            }

            changes = model.ApplyDiscovery(outcomes, offset);
            fresh = model.DrainNewResponders();
        }

        ResolveNames(fresh);
        RaiseChanges(changes, offset);
    }

    private async Task RunRoundAsync(CancellationToken token)
    {
        PathModel model;
        int length;
        lock (_gate)
        {
            if (_model is null || _stopped)
            {
                return;
            }

            model = _model;
            length = model.Length;
        }

        var offset = NowOffsetMs();
        var tasks = new Task<TtlPingOutcome>[length];
        for (var ttl = 1; ttl <= length; ttl++)
        {
            tasks[ttl - 1] = SendSafeAsync(model.Target, ttl, token);
        }

        var outcomes = await Task.WhenAll(tasks).ConfigureAwait(false);

        List<PathChange> changes;
        IReadOnlyList<IPAddress> fresh;
        PathSnapshot snapshot;
        int round;
        lock (_gate)
        {
            if (_stopped || token.IsCancellationRequested)
            {
                return;
            }

            changes = model.ApplyRound(outcomes, offset);
            round = model.Rounds - 1;
            fresh = model.DrainNewResponders();
            snapshot = model.Snapshot(ComputeState(), _names, _vendors);
        }

        ResolveNames(fresh);
        RaiseChanges(changes, offset);
        Raise(RoundCompleted, new PathRoundEventArgs(round, snapshot));
    }

    private async Task<TtlPingOutcome> SendSafeAsync(IPAddress target, int ttl, CancellationToken token)
    {
        try
        {
            return await _sender.SendAsync(target, ttl, _options.TimeoutMs, _options.PacketSize, token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (ex is not OperationCanceledException)
            {
                Trace.TraceError("PacketWatch : envoi TTL {0} : {1}", ttl, ex);
            }

            return new TtlPingOutcome(ProbeStatus.Error, null, false, 0);
        }
    }

    // ------------------------------------------------------------------ Outils

    private bool IsPaused
    {
        get { lock (_gate) { return _paused; } }
    }

    /// <summary>État dérivé (appelé sous verrou).</summary>
    private PathState ComputeState() =>
        _stopped ? PathState.Stopped
        : !_started ? PathState.Idle
        : _paused ? PathState.Paused
        : _model!.Unavailable ? PathState.NetworkUnavailable
        : !_model.Discovered ? PathState.Discovering
        : PathState.Tracking;

    private int NowOffsetMs() => (int)Math.Clamp(_time.GetElapsedTime(_clockStart).TotalMilliseconds, 0, int.MaxValue);

    private async Task WaitAsync(TimeSpan delay, CancellationToken token)
    {
        Task wake;
        lock (_gate)
        {
            wake = _wake.Task;
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        var timer = Task.Delay(delay, _time, cts.Token);
        await Task.WhenAny(timer, wake).ConfigureAwait(false);
        cts.Cancel();
        token.ThrowIfCancellationRequested();
    }

    /// <summary>Réveille la boucle (sous verrou).</summary>
    private void Wake()
    {
        _wake.TrySetResult();
        _wake = NewWake();
    }

    private static TaskCompletionSource NewWake() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task WaitLoopAsync(Task loop)
    {
        try
        {
            await loop.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch : arrêt du relevé du chemin : {0}", ex);
        }
    }

    private void ResolveNames(IReadOnlyList<IPAddress> addresses)
    {
        if (_names is null || addresses.Count == 0)
        {
            return;
        }

        var token = _lifetime.Token;
        foreach (var address in addresses)
        {
            _ = _names.ResolveAsync(address, token).AsTask();
        }
    }

    private void RaiseChanges(List<PathChange> changes, int offsetMs)
    {
        foreach (var change in changes)
        {
            Raise(PathChanged, new PathChangedEventArgs(change, offsetMs));
        }
    }

    private void Raise<T>(EventHandler<T>? handler, T args)
    {
        try
        {
            handler?.Invoke(this, args);
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch : abonné du relevé du chemin : {0}", ex);
        }
    }
}

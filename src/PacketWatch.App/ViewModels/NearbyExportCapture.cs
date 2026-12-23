using System.Diagnostics;
using System.Net;
using PacketWatch.Core.Export;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.Wifi;

namespace PacketWatch.App.ViewModels;

/// <summary>Origine d'un relevé joint au rapport (journal, tests).</summary>
public enum NearbyCaptureOrigin
{
    /// <summary>Dernier relevé de l'accueil ou de l'onglet « Wi-Fi », fait pendant le test.</summary>
    DuringTest,
    /// <summary>Relevé fait au moment de l'export.</summary>
    AtExport,
    /// <summary>Relevé à l'export non terminé dans le délai : note en clair dans le rapport.</summary>
    TimedOut,
    /// <summary>Relevé à l'export en échec (détail au journal) : note en clair dans le rapport.</summary>
    Failed,
}

/// <summary>Instantané « Réseaux à proximité » joint au rapport, avec l'origine de chaque relevé.</summary>
public sealed record NearbyCaptureResult(NearbySnapshot Snapshot, NearbyCaptureOrigin Targets, NearbyCaptureOrigin Wifi)
{
    /// <summary>« cibles : relevé du test, Wi-Fi : délai dépassé » (journal).</summary>
    public string Describe() => $"cibles : {Name(Targets)}, Wi-Fi : {Name(Wifi)}";

    private static string Name(NearbyCaptureOrigin o) => o switch
    {
        NearbyCaptureOrigin.DuringTest => "relevé du test",
        NearbyCaptureOrigin.AtExport => "relevé à l'export",
        NearbyCaptureOrigin.TimedOut => "délai dépassé",
        _ => "échec",
    };
}

/// <summary>
/// Lot 22 : relevé « Réseaux à proximité » joint au rapport Excel (<c>source with { Nearby = … }</c>).
/// Cibles et Wi-Fi traités séparément, en parallèle : dernier relevé de l'onglet s'il a été fait pendant le test,
/// sinon relevé au moment de l'export (cibles : DNS inverse borné par le fournisseur ; Wi-Fi : analyse sans balayage).
/// Délai maximal par relevé : au-delà, le rapport l'écrit en clair (<see cref="NearbySnapshot.TargetsNote"/> /
/// <see cref="NearbySnapshot.WifiNote"/>). Ne lève que <see cref="OperationCanceledException"/> (fermeture de la fenêtre).
/// </summary>
public sealed class NearbyExportCapture
{
    /// <summary>Délai maximal du relevé des cibles (DNS inverse : 2 s chez le fournisseur).</summary>
    public static readonly TimeSpan DefaultTargetsTimeout = TimeSpan.FromSeconds(4);

    /// <summary>Délai maximal de l'analyse Wi-Fi (lecture de la dernière liste, sans balayage).</summary>
    public static readonly TimeSpan DefaultWifiTimeout = TimeSpan.FromSeconds(4);

    private readonly INearbyTargetsProvider _targets;
    private readonly IWifiScanner _wifi;
    private readonly Func<NearbyTargetsSnapshot?> _lastTargets;
    private readonly Func<WifiScanResult?> _lastWifi;
    private readonly TimeProvider _time;
    private readonly TimeSpan _targetsTimeout;
    private readonly TimeSpan _wifiTimeout;

    /// <param name="targets">Fournisseur des cibles (le même que l'onglet).</param>
    /// <param name="wifi">Analyse Wi-Fi (la même que l'onglet).</param>
    /// <param name="lastTargets">Dernier relevé des cibles de l'accueil (<see cref="NearbyViewModel.LastTargets"/>).</param>
    /// <param name="lastWifi">Dernière analyse Wi-Fi de l'onglet (<see cref="WifiViewModel.LastWifi"/>).</param>
    /// <param name="timeProvider">Horloge (fin d'un test en cours = maintenant).</param>
    /// <param name="targetsTimeout">Délai maximal du relevé des cibles à l'export ; <c>null</c> → <see cref="DefaultTargetsTimeout"/>.</param>
    /// <param name="wifiTimeout">Délai maximal de l'analyse Wi-Fi à l'export ; <c>null</c> → <see cref="DefaultWifiTimeout"/>.</param>
    public NearbyExportCapture(INearbyTargetsProvider targets, IWifiScanner wifi,
                               Func<NearbyTargetsSnapshot?> lastTargets, Func<WifiScanResult?> lastWifi,
                               TimeProvider? timeProvider = null, TimeSpan? targetsTimeout = null, TimeSpan? wifiTimeout = null)
    {
        _targets = targets ?? throw new ArgumentNullException(nameof(targets));
        _wifi = wifi ?? throw new ArgumentNullException(nameof(wifi));
        _lastTargets = lastTargets ?? throw new ArgumentNullException(nameof(lastTargets));
        _lastWifi = lastWifi ?? throw new ArgumentNullException(nameof(lastWifi));
        _time = timeProvider ?? TimeProvider.System;
        _targetsTimeout = targetsTimeout ?? DefaultTargetsTimeout;
        _wifiTimeout = wifiTimeout ?? DefaultWifiTimeout;
    }

    /// <summary>Bornes du test vues par l'instantané : fin = maintenant si le test est en cours ou en pause.</summary>
    public (DateTimeOffset Start, DateTimeOffset End) TestBounds(ExportSource source)
    {
        var start = source.Info.StartedAt;
        var running = source.State is Core.Session.SessionState.Running or Core.Session.SessionState.Paused;
        var end = running ? _time.GetUtcNow() : start.AddMilliseconds(Math.Max(0, source.CapturedOffsetMs));
        return (start, end);
    }

    /// <summary>Dernier relevé des cibles de l'onglet s'il a été fait pendant le test (sera repris tel quel), sinon <c>null</c>.</summary>
    public NearbyTargetsSnapshot? ReusableTargets(ExportSource source)
    {
        var (start, end) = TestBounds(source);
        var last = SafeRead(_lastTargets);
        return last is not null && During(last.CapturedAt, start, end) ? last : null;
    }

    /// <summary>Dernière analyse Wi-Fi de l'onglet si elle a été faite pendant le test (et n'a pas échoué), sinon <c>null</c>.</summary>
    public WifiScanResult? ReusableWifi(ExportSource source)
    {
        var (start, end) = TestBounds(source);
        var last = SafeRead(_lastWifi);
        return last is not null && last.Availability != WifiAvailability.Failed && During(last.CapturedAt, start, end) ? last : null;
    }

    /// <summary>Vrai si un relevé daté de <paramref name="at"/> a été fait pendant le test.</summary>
    internal static bool During(DateTimeOffset at, DateTimeOffset start, DateTimeOffset end) => at >= start && at <= end;

    /// <param name="source">Instantané du test (bornes, adresse de la destination pour la route examinée).</param>
    /// <param name="cancellationToken">Fermeture de la fenêtre ou « Annuler ».</param>
    public async Task<NearbyCaptureResult> CaptureAsync(ExportSource source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        var reference = source.Info.TargetAddress;

        var targetsTask = CaptureTargetsAsync(reference, ReusableTargets(source), cancellationToken);
        var wifiTask = CaptureWifiAsync(ReusableWifi(source), cancellationToken);
        await Task.WhenAll(targetsTask, wifiTask).ConfigureAwait(false);

        var (targets, tOrigin, tNote) = targetsTask.Result;
        var (wifi, wOrigin, wNote) = wifiTask.Result;
        return new NearbyCaptureResult(new NearbySnapshot(targets, wifi, tNote, wNote), tOrigin, wOrigin);
    }

    private async Task<(NearbyTargetsSnapshot?, NearbyCaptureOrigin, string?)> CaptureTargetsAsync(
        IPAddress reference, NearbyTargetsSnapshot? reusable, CancellationToken ct)
    {
        if (reusable is not null) return (reusable, NearbyCaptureOrigin.DuringTest, null);

        var (value, origin) = await WithTimeoutAsync(t => _targets.GetTargetsAsync(reference, t), _targetsTimeout, "relevé des cibles", ct)
            .ConfigureAwait(false);
        if (value is not null) value = NearbyDevices.CarryOver(value, SafeRead(_lastTargets));
        return (value, origin, Note(origin, _targetsTimeout));
    }

    private async Task<(WifiScanResult?, NearbyCaptureOrigin, string?)> CaptureWifiAsync(
        WifiScanResult? reusable, CancellationToken ct)
    {
        if (reusable is not null) return (reusable, NearbyCaptureOrigin.DuringTest, null);

        var (value, origin) = await WithTimeoutAsync(t => _wifi.ScanAsync(refresh: false, t), _wifiTimeout, "analyse Wi-Fi", ct)
            .ConfigureAwait(false);
        return (value, origin, Note(origin, _wifiTimeout));
    }

    /// <summary>Raison écrite dans le rapport : « Relevé des cibles indisponible : délai de 4 s dépassé au moment de l'export ».</summary>
    internal static string? Note(NearbyCaptureOrigin origin, TimeSpan timeout) => origin switch
    {
        NearbyCaptureOrigin.TimedOut =>
            Lang.T($"délai de {timeout.TotalSeconds.ToString("0.#", DisplayFormat.Culture)} s dépassé au moment de l'export",
                $"the {timeout.TotalSeconds.ToString("0.#", DisplayFormat.Culture)} s limit was exceeded at export time"),
        NearbyCaptureOrigin.Failed => Lang.T("erreur au moment de l'export (détail dans le journal)",
            "error at export time (details in the log)"),
        _ => null,
    };

    /// <summary>
    /// Attend au plus <paramref name="timeout"/> : au-delà, le relevé est annulé et abandonné (sans attendre qu'il s'arrête).
    /// L'annulation de <paramref name="ct"/> est propagée.
    /// </summary>
    private static async Task<(T? Value, NearbyCaptureOrigin Origin)> WithTimeoutAsync<T>(
        Func<CancellationToken, Task<T>> run, TimeSpan timeout, string what, CancellationToken ct) where T : class
    {
        ct.ThrowIfCancellationRequested();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task<T> task;
        try
        {
            task = run(cts.Token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Trace.TraceError("PacketWatch UI : export, {0} : {1}", what, ex);
            return (null, NearbyCaptureOrigin.Failed);
        }

        var delay = Task.Delay(timeout, ct);
        var first = await Task.WhenAny(task, delay).ConfigureAwait(false);
        if (first != task)
        {
            cts.Cancel();
            ObserveLater(task);
            ct.ThrowIfCancellationRequested();
            Trace.TraceWarning("PacketWatch : export, {0} : délai de {1} s dépassé", what, timeout.TotalSeconds);
            return (null, NearbyCaptureOrigin.TimedOut);
        }

        try
        {
            return (await task.ConfigureAwait(false), NearbyCaptureOrigin.AtExport);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : export, {0} : {1}", what, ex);
            return (null, NearbyCaptureOrigin.Failed);
        }
    }

    private static void ObserveLater(Task task) =>
        task.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

    private static T? SafeRead<T>(Func<T?> read) where T : class
    {
        try { return read(); }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : export, dernier relevé de l'onglet : {0}", ex);
            return null;
        }
    }
}

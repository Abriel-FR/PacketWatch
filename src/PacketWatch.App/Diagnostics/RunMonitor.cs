using System.Diagnostics;
using System.Globalization;
using Avalonia.Threading;
using PacketWatch.App.ViewModels;
using PacketWatch.Core.Multi;
using PacketWatch.Core.Session;

namespace PacketWatch.App.Diagnostics;

/// <summary>
/// Lot 18 : bilan périodique au journal pendant les tests (fluidité et mémoire sur la durée, recette « test d'une heure »).
/// Lot 26 : une ligne « Bilan » par onglet de test actif (« destination · carte ») ; lot 30 : aussi par onglet multi-cibles
/// (tours, couloirs, verdict, pertes de la destination).
/// </summary>
/// <remarks>
/// <para>Retard du thread UI : une minuterie de 500 ms mesure l'écart entre l'échéance et son exécution effective
/// (rendu, mise à jour des grilles et des panneaux chemin compris). Un retard ≥ 250 ms est compté comme « à-coup ».</para>
/// <para>Toutes les <see cref="ReportInterval"/>, si au moins un onglet a un test en cours ou en pause : une ligne INFO
/// « Bilan » par onglet actif (durée, pings, perte, tours et sauts du chemin, mémoire, retard UI max, à-coups), puis
/// remise à zéro des maxima. Une ligne est écrite à l'arrêt d'un test (« fin du test », pour cet onglet) et à la
/// fermeture (tous les onglets démarrés). Quelques lignes par heure et par onglet au plus.</para>
/// </remarks>
public sealed class RunMonitor : IDisposable
{
    /// <summary>Retard UI au-delà duquel un tic est compté comme à-coup visible.</summary>
    public static readonly TimeSpan StallThreshold = TimeSpan.FromMilliseconds(250);

    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(500);
    private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

    private readonly MainWindowViewModel _vm;
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Dictionary<object, string> _watched = new(ReferenceEqualityComparer.Instance);   // IMonitoringSession ou IMultiTargetSession
    private TimeSpan _lastTick;
    private TimeSpan _lastReport;
    private double _maxLagMs;
    private int _stalls;
    private int _ticks;
    private bool _disposed;

    public RunMonitor(MainWindowViewModel vm, TimeSpan? reportInterval = null)
    {
        _vm = vm;
        ReportInterval = reportInterval ?? TimeSpan.FromMinutes(10);
        _timer = new DispatcherTimer(Tick, DispatcherPriority.Background, OnTick);
        Sync();
        _lastTick = _clock.Elapsed;
        _timer.Start();
    }

    /// <summary>Intervalle entre deux bilans (10 min par défaut).</summary>
    public TimeSpan ReportInterval { get; }

    /// <summary>Retard UI maximal depuis le dernier bilan (ms).</summary>
    public double MaxLagMs => _maxLagMs;

    /// <summary>À-coups (retard ≥ <see cref="StallThreshold"/>) depuis le dernier bilan.</summary>
    public int Stalls => _stalls;

    public void Dispose()
    {
        if (_disposed) return;
        Sync();
        Report("fermeture");
        _disposed = true;
        _timer.Stop();
        foreach (var s in _watched.Keys) Unsubscribe(s);
        _watched.Clear();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        var now = _clock.Elapsed;
        var lag = (now - _lastTick - Tick).TotalMilliseconds;
        _lastTick = now;
        _ticks++;
        if (lag > _maxLagMs) _maxLagMs = lag;
        if (lag >= StallThreshold.TotalMilliseconds) _stalls++;

        Sync();
        if (now - _lastReport >= ReportInterval && _watched.Keys.Any(IsActive))
        {
            Report("bilan");
        }
    }

    /// <summary>Suit les sessions affichées par les onglets de test (ouverture, fermeture, nouveau démarrage).</summary>
    private void Sync()
    {
        var current = new Dictionary<object, string>(ReferenceEqualityComparer.Instance);
        foreach (var tab in _vm.TestTabs)
        {
            if (tab.DisplayedSession is { } s) current[s] = tab.Title;
        }
        foreach (var tab in _vm.MultiTabs)
        {
            if (tab.DisplayedSession is { } m) current[m] = tab.Title;
        }

        foreach (var old in _watched.Keys.Where(s => !current.ContainsKey(s)).ToArray())
        {
            if (IsActive(old)) continue;   // onglet en cours de fermeture : la ligne « fin du test » arrive à l'arrêt
            Unsubscribe(old);
            _watched.Remove(old);
        }

        foreach (var (s, title) in current)
        {
            if (!_watched.ContainsKey(s)) Subscribe(s);
            _watched[s] = title;
        }
    }

    private void Subscribe(object s)
    {
        if (s is IMonitoringSession t) t.StateChanged += OnStateChanged;
        else if (s is IMultiTargetSession m) m.StateChanged += OnStateChanged;
    }

    private void Unsubscribe(object s)
    {
        if (s is IMonitoringSession t) t.StateChanged -= OnStateChanged;
        else if (s is IMultiTargetSession m) m.StateChanged -= OnStateChanged;
    }

    private void OnStateChanged(object? sender, SessionStateChangedEventArgs e)
    {
        if (e.Current != SessionState.Stopped || sender is null) return;
        var session = sender;

        // Événement du Core (thread quelconque) : le bilan lit l'état sur le thread UI.
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || !_watched.ContainsKey(session)) return;
            Write(Describe("fin du test", session));
            Sync();
        });
    }

    private static bool IsActive(object s) => s switch
    {
        IMonitoringSession t => t.State is SessionState.Running or SessionState.Paused,
        IMultiTargetSession m => m.State is SessionState.Running or SessionState.Paused,
        _ => false,
    };

    private void ResetCounters()
    {
        _lastReport = _clock.Elapsed;
        _maxLagMs = 0;
        _stalls = 0;
        _ticks = 0;
    }

    /// <summary>Écrit une ligne de bilan par onglet démarré (« bilan » : actifs seulement), puis remet les maxima à zéro.</summary>
    internal void Report(string reason)
    {
        Write(Describe(reason));
        ResetCounters();
    }

    private static void Write(IEnumerable<string> lines)
    {
        try
        {
            foreach (var line in lines) FileLog.Write(TraceEventType.Information, line);
        }
        catch (Exception ex)
        {
            FileLog.Error("Bilan périodique impossible", ex);
        }
    }

    /// <summary>Lignes du bilan : une par onglet (périodique : tests en cours ou en pause ; sinon tous les tests démarrés).</summary>
    internal IReadOnlyList<string> Describe(string reason, object? only = null)
    {
        var lines = new List<string>();
        foreach (var (s, title) in _watched)
        {
            if (only is not null && !ReferenceEquals(s, only)) continue;
            if (only is null && reason == "bilan" && !IsActive(s)) continue;
            try
            {
                var line = s switch
                {
                    IMonitoringSession t => Describe(reason, t, title),
                    IMultiTargetSession m => DescribeMulti(reason, m, title, _watched.Count) + Machine(),
                    _ => null,
                };
                if (line is not null) lines.Add(line);
            }
            catch (Exception ex)
            {
                FileLog.Error("Bilan d'un onglet impossible", ex);
            }
        }

        return lines;
    }

    private string? Describe(string reason, IMonitoringSession s, string title)
    {
        if (s.Info is not { } info) return null;

        var elapsed = DateTimeOffset.Now - info.StartedAt;
        var st = s.Statistics;
        var path = s.Path?.Snapshot();
        using var process = Process.GetCurrentProcess();
        var privateMo = process.PrivateMemorySize64 / (1024.0 * 1024.0);
        var gcMo = GC.GetTotalMemory(forceFullCollection: false) / (1024.0 * 1024.0);

        var pathText = path is null
            ? "chemin désactivé"
            : string.Create(Fr, $"chemin {path.State}, {path.Hops.Count} sauts, {path.Rounds:N0} tours");

        return string.Create(Fr,
            $"Bilan ({reason}) : {title} depuis {(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}, {s.State} · pings {st.Sent:N0}, perte {st.LossPercent:0.00} % · {pathText} · onglets de test {_watched.Count} · mémoire privée {privateMo:0} Mo, tas GC {gcMo:0} Mo, GC gen2 {GC.CollectionCount(2)} · thread UI : retard max {_maxLagMs:0} ms, à-coups ≥ {StallThreshold.TotalMilliseconds:0} ms : {_stalls} sur {_ticks} tics");
    }

    /// <summary>Mémoire et fluidité du thread UI (fin des lignes de bilan multi-cibles).</summary>
    private string Machine()
    {
        using var process = Process.GetCurrentProcess();
        var privateMo = process.PrivateMemorySize64 / (1024.0 * 1024.0);
        var gcMo = GC.GetTotalMemory(forceFullCollection: false) / (1024.0 * 1024.0);
        return string.Create(Fr,
            $" · mémoire privée {privateMo:0} Mo, tas GC {gcMo:0} Mo, GC gen2 {GC.CollectionCount(2)} · thread UI : retard max {_maxLagMs:0} ms, à-coups ≥ {StallThreshold.TotalMilliseconds:0} ms : {_stalls} sur {_ticks} tics");
    }

    /// <summary>
    /// Lot 30 : début de la ligne « Bilan » d'un onglet multi-cibles : « Bilan (bilan) : 8.8.8.8 · Ethernet (multi-cibles)
    /// depuis 00:10:00, Running · tours 3 000, couloirs 4 · verdict : Pertes à partir de : accès opérateur · pertes
    /// destination (1 min) 3,40 % · onglets 2 ». <c>null</c> avant un démarrage réussi.
    /// </summary>
    internal static string? DescribeMulti(string reason, IMultiTargetSession s, string title, int tabs)
    {
        if (s.Info is not { } info) return null;
        var elapsed = DateTimeOffset.Now - info.StartedAt;
        var snapshot = s.Snapshot;
        var verdict = snapshot.Verdict;
        return string.Create(Fr,
            $"Bilan ({reason}) : {title} (multi-cibles) depuis {(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}, {s.State} · tours {snapshot.Rounds:N0}, couloirs {snapshot.Lanes.Count} · verdict : {MultiText.VerdictTitle(verdict.Zone)} · pertes destination ({MultiText.WindowLabel(s.Options.VerdictWindow)}) {verdict.DestinationLossPercent:0.00} % · onglets {tabs}");
    }
}

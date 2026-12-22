using System.Reflection;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Export.Xlsx;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Export;

/// <summary>
/// Implémentation de <see cref="IReportExporter"/> sur l'écrivain du lot 20 (<see cref="XlsxFile"/>) : écriture au fil de l'eau,
/// lecture des magasins par blocs, aucune donnée du test copiée en mémoire en dehors des index du CSV.
/// </summary>
public sealed partial class XlsxReportExporter : IReportExporter
{
    /// <summary>Pings par ligne de la grille (comme l'appli et le résumé <c>.txt</c>).</summary>
    public const int GridSymbols = 60;

    /// <summary>Pings par groupe (colonne étroite de séparation entre deux groupes).</summary>
    public const int GridGroup = 10;

    /// <summary>Événements listés au plus dans le récap (au-delà : une ligne « … et n autres »).</summary>
    public const int MaxListedEvents = 2_000;

    /// <summary>Lignes de données au plus dans l'onglet « Données » (en-tête en plus).</summary>
    public const int MaxDataRows = ExportOptions.ExcelMaxRows - 1;

    internal const int ProgressEvery = 256;
    private const int Block = 4096;

    private readonly CsvExporter _csv;
    private readonly ISignalClassifier _classifier;
    private readonly StabilityThresholds _thresholds;
    private readonly TimeProvider _time;
    private readonly string _version;
    private readonly string _machine;
    private readonly int _maxDataRows;

    /// <param name="csv">Exporteur CSV : instantané, fuseau, classement, lignes de l'onglet « Données ». Par défaut : heure locale.</param>
    /// <param name="thresholds">Seuils de l'indicateur (explication et coupures).</param>
    /// <param name="timeProvider">Date « Exporté le » et propriétés du document.</param>
    /// <param name="appVersion">Version écrite dans le récap ; par défaut celle du Core.</param>
    /// <param name="machineName">Poste écrit dans le récap ; par défaut <see cref="Environment.MachineName"/>.</param>
    public XlsxReportExporter(CsvExporter? csv = null, StabilityThresholds? thresholds = null, TimeProvider? timeProvider = null,
                              string? appVersion = null, string? machineName = null)
        : this(csv, thresholds, timeProvider, appVersion, machineName, MaxDataRows)
    {
    }

    /// <summary>Tests : limite de l'onglet « Données » réduite.</summary>
    internal XlsxReportExporter(CsvExporter? csv, StabilityThresholds? thresholds, TimeProvider? timeProvider,
                                string? appVersion, string? machineName, int maxDataRows)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxDataRows, 1);
        _csv = csv ?? new CsvExporter();
        _classifier = _csv.Classifier;
        _thresholds = thresholds ?? StabilityThresholds.Default;
        _time = timeProvider ?? TimeProvider.System;
        _version = appVersion ?? DefaultVersion();
        _machine = machineName ?? SafeMachineName();
        _maxDataRows = maxDataRows;
    }

    // ------------------------------------------------------------------ API

    /// <summary>Instantané de la session (identique au CSV).</summary>
    public ExportSource? Capture(IMonitoringSession session) => _csv.Capture(session);

    /// <summary>
    /// Lignes de données au plus dans l'onglet « Données » (<see cref="MaxDataRows"/> hors tests) : au-delà,
    /// <see cref="ExportError.TooManyRows"/>. Lot 22 : la fenêtre d'export compare <see cref="ReportEstimate.DataRows"/> à cette limite.
    /// </summary>
    public int DataRowLimit => _maxDataRows;

    public string SuggestFileName(SessionInfo info) => Path.ChangeExtension(_csv.SuggestFileName(info), ".xlsx");

    public ReportEstimate Estimate(ExportSource source, ExportOptions options)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(options);
        var ctx = new ReportContext(this, ExportSourceFilter.For(source, options), options);
        return EstimateCore(ctx);
    }

    private ReportEstimate EstimateCore(ReportContext ctx)
    {
        var gridRows = ctx.GridRowCount();
        var events = ctx.Events().Count;
        var listed = Math.Min(events, MaxListedEvents) + (events > MaxListedEvents ? 1 : 0);
        var hops = ctx.Source.Path?.Hops.Count ?? 0;
        var changes = ctx.PathChangeCount();
        long dataRows = ctx.Options.IncludeRawData ? _csv.Estimate(ctx.Source, ctx.Options).TotalRows : 0;
        var nearby = (ctx.Source.Nearby?.Targets?.Targets.Count ?? 0)
                     + (ctx.Source.Nearby?.Wifi?.Networks.Count ?? 0)
                     + (ctx.Source.Nearby?.Wifi?.Channels.Count ?? 0);
        var host = HostSheetRows(ctx.Source.Host);
        var points = PointsSheetRows(ctx);

        // En-têtes et blocs fixes (≈ 60 lignes), puis contenu variable (onglet « Poste » : lot 31).
        long total = 60 + gridRows + listed + hops + changes + nearby + host + points + (dataRows > 0 ? dataRows + 1 : 0);

        // Coefficients mesurés sur le rapport d'exemple (1 h à 200 ms, conteneur Linux, compression Optimal).
        double bytes = 9_000
                       + gridRows * 150.0
                       + listed * 40.0
                       + (hops + changes) * 120.0
                       + nearby * 90.0
                       + host * 60.0
                       + points * 150.0
                       + dataRows * 43.5;
        return new ReportEstimate(gridRows, events, hops, dataRows, total, (long)Math.Round(bytes));
    }

    public Task<ExportResult> ExportAsync(ExportSource source, ExportOptions options, string path,
                                          IProgress<ExportProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Task.Run(() => Export(source, options, path, progress, cancellationToken), CancellationToken.None);
    }

    private ExportResult Export(ExportSource source, ExportOptions options, string path,
                                IProgress<ExportProgress>? progress, CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            var ctx = new ReportContext(this, ExportSourceFilter.For(source, options), options);
            if (ctx.SeqEnd <= ctx.SeqStart && ctx.MarkersInPeriod == 0)
            {
                return new ExportResult(ExportError.NothingToExport, [], 0, Lang.T("Aucun ping ni événement dans la période choisie.",
                    "No ping or event in the chosen period."));
            }

            var estimate = EstimateCore(ctx);
            if (options.IncludeRawData && estimate.DataRows > _maxDataRows)
            {
                return new ExportResult(ExportError.TooManyRows, [], 0,
                    Lang.T($"Onglet « Données » : {estimate.DataRows} lignes, limite d'Excel {_maxDataRows} (réduire la période).",
                        $"“Data” sheet: {estimate.DataRows} rows, Excel limit {_maxDataRows} (shorten the period)."));
            }

            var counter = new RowCounter(progress, estimate.TotalRows, ct);
            var full = Path.GetFullPath(path);
            XlsxFile.Write(full, w =>
            {
                WriteRecap(w, ctx, counter);
                if (ctx.Source.Points.Count > 0) WritePoints(w, ctx, counter);
                WritePath(w, ctx, counter);
                WriteNearby(w, ctx, counter);
                if (ctx.Source.Host is { } host)
                {
                    WriteHost(w, new HostSheetContext(host, ctx.Zone, ctx.Source.Info.StartedAt, ctx.Source.Options?.Host), counter);
                }

                if (options.IncludeRawData) WriteData(w, ctx, counter);
            }, new XlsxWriterOptions { Created = _time.GetUtcNow() }, ct);

            progress?.Report(new ExportProgress(counter.Rows, counter.Rows));
            return new ExportResult(ExportError.None, [full], counter.Rows);
        }
        catch (Exception ex)
        {
            return ExportFailures.From(ex);
        }
    }

    /// <summary>Lignes écrites (tous onglets) : avancement et annulation régulière.</summary>
    internal sealed class RowCounter(IProgress<ExportProgress>? progress, long total, CancellationToken ct)
    {
        public long Rows { get; private set; }

        public void Add(int n = 1)
        {
            var before = Rows;
            Rows += n;
            if (before / ProgressEvery != Rows / ProgressEvery)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(new ExportProgress(Rows, Math.Max(total, Rows)));
            }
        }
    }

    // ------------------------------------------------------------------ Contexte d'un export

    /// <summary>Événement listé dans le récap (marquage ou coupure détectée dans les pings) ; origine : colonne « Origine » (lot 31).</summary>
    internal readonly record struct ReportEvent(int OffsetMs, string Label, bool IsGap, ExportOrigin Origin = ExportOrigin.Test);

    /// <summary>Ligne de la grille : pings [First, First + Count[, ou marquage si <paramref name="Marker"/> ≥ 0.</summary>
    internal readonly record struct GridLine(int First, int Count, int Marker);

    /// <summary>
    /// Statistiques de la période exportée (mêmes règles que <see cref="StatisticsSnapshot"/>) ; gigue = moyenne des écarts absolus
    /// entre RTT successifs reçus, pertes sautées (lot 25), <c>null</c> avant deux réponses.
    /// </summary>
    internal sealed record PeriodStats(long Sent, long Received, long Lost, int? Min, double? Avg, int? Max, int WorstStreak, int? WorstStreakOffsetMs,
                                       double? Jitter = null)
    {
        public long Completed => Received + Lost;
        public double LossPercent => Completed == 0 ? 0 : Lost * 100.0 / Completed;
    }

    /// <summary>Bornes et lectures communes aux onglets.</summary>
    internal sealed class ReportContext
    {
        private List<ReportEvent>? _events;
        private PeriodStats? _stats;

        public ReportContext(XlsxReportExporter owner, ExportSource source, ExportOptions options)
        {
            Owner = owner;
            Source = source;
            Options = options;
            Host = new HostEventIndex(source.Host);
            Machine = source.MachineName ?? owner._machine;
            Zone = owner._csv.TimeZone;
            Classifier = owner._classifier;
            Thresholds = owner._thresholds;
            Profile = source.Info.Profile;
            IntervalMs = source.Options?.Probe.IntervalMs ?? GuessInterval(source);
            From = options.FromOffsetMs ?? int.MinValue;
            To = options.ToOffsetMs ?? int.MaxValue;
            IsPartial = options.FromOffsetMs is not null || options.ToOffsetMs is not null;
            SeqStart = LowerBound(source, From);
            SeqEnd = LowerBound(source, To);
            var markers = source.Markers;
            MarkerStart = 0;
            while (MarkerStart < markers.Count && markers[MarkerStart].OffsetMs < From) MarkerStart++;
            MarkerEnd = MarkerStart;
            while (MarkerEnd < markers.Count && markers[MarkerEnd].OffsetMs < To) MarkerEnd++;
        }

        public XlsxReportExporter Owner { get; }
        public ExportSource Source { get; }

        /// <summary>Événements du poste : versions complétées et impact (lot 31).</summary>
        public HostEventIndex Host { get; }

        /// <summary>Poste écrit dans l'en-tête : <see cref="ExportSource.MachineName"/>, sinon celui de l'exporteur.</summary>
        public string Machine { get; }
        public ExportOptions Options { get; }
        public TimeZoneInfo Zone { get; }
        public ISignalClassifier Classifier { get; }
        public StabilityThresholds Thresholds { get; }
        public ThresholdProfile Profile { get; }
        public int IntervalMs { get; }
        public int From { get; }
        public int To { get; }
        public bool IsPartial { get; }

        /// <summary>Séquences de la période : [SeqStart, SeqEnd[.</summary>
        public int SeqStart { get; }
        public int SeqEnd { get; }

        /// <summary>Marquages de la période : [MarkerStart, MarkerEnd[.</summary>
        public int MarkerStart { get; }
        public int MarkerEnd { get; }
        public int MarkersInPeriod => MarkerEnd - MarkerStart;

        /// <summary>Début et fin effectifs de la période (ms depuis le démarrage).</summary>
        public int PeriodStartMs => Math.Max(0, From);
        public int PeriodEndMs => Math.Min(Source.CapturedOffsetMs, To);

        public DateTimeOffset At(int offsetMs) => TimeZoneInfo.ConvertTime(Source.Info.StartedAt.AddMilliseconds(offsetMs), Zone);

        public DateTime Local(int offsetMs) => At(offsetMs).DateTime;

        public string Clock(int offsetMs) => ReportFormat.Clock(At(offsetMs));

        /// <summary>Première séquence d'envoi ≥ <paramref name="offset"/> (les envois croissent avec la séquence).</summary>
        private static int LowerBound(ExportSource source, int offset)
        {
            int lo = 0, hi = source.PingCount;
            while (lo < hi)
            {
                var mid = (lo + hi) >>> 1;
                if (source.Results[mid].OffsetMs < offset) lo = mid + 1;
                else hi = mid;
            }

            return lo;
        }

        private static int GuessInterval(ExportSource source) =>
            source.PingCount >= 2 ? Math.Max(1, source.Results[1].OffsetMs - source.Results[0].OffsetMs) : 200;

        /// <summary>Lecture des pings de la période par blocs.</summary>
        public IEnumerable<ProbeResult[]> PingBlocks()
        {
            var buffer = new ProbeResult[Block];
            for (var seq = SeqStart; seq < SeqEnd;)
            {
                var n = Source.Results.CopyTo(seq, buffer.AsSpan(0, Math.Min(Block, SeqEnd - seq)));
                if (n == 0) yield break;
                yield return n == buffer.Length ? buffer : buffer[..n];
                seq += n;
            }
        }

        public PeriodStats Stats() => _stats ??= ComputeStats();

        private PeriodStats ComputeStats()
        {
            long sent = 0, received = 0, lost = 0, sum = 0;
            int? min = null, max = null, worstAt = null;
            int streak = 0, streakAt = 0, worst = 0;
            int previousRtt = -1;
            long jitterSum = 0, jitterCount = 0;
            foreach (var block in PingBlocks())
            {
                foreach (var r in block)
                {
                    sent++;
                    if (r.Status == ProbeStatus.Pending) continue;
                    if (r.IsSuccess)
                    {
                        received++;
                        sum += r.RttMs;
                        min = min is { } a ? Math.Min(a, r.RttMs) : r.RttMs;
                        max = max is { } b ? Math.Max(b, r.RttMs) : r.RttMs;
                        if (previousRtt >= 0)
                        {
                            jitterSum += Math.Abs(r.RttMs - previousRtt);
                            jitterCount++;
                        }

                        previousRtt = r.RttMs;
                        streak = 0;
                    }
                    else
                    {
                        lost++;
                        if (streak == 0) streakAt = r.OffsetMs;
                        streak++;
                        if (streak > worst)
                        {
                            worst = streak;
                            worstAt = streakAt;
                        }
                    }
                }
            }

            return new PeriodStats(sent, received, lost, min, received == 0 ? null : (double)sum / received, max, worst, worstAt,
                jitterCount == 0 ? null : (double)jitterSum / jitterCount);
        }

        /// <summary>Événements de la période, chronologiques : marquages (pause fusionnée avec sa reprise) et coupures.</summary>
        public IReadOnlyList<ReportEvent> Events() => _events ??= BuildEvents();

        private List<ReportEvent> BuildEvents()
        {
            var list = new List<ReportEvent>();
            var markers = Source.Markers;
            for (var i = MarkerStart; i < MarkerEnd; i++)
            {
                var m = markers[i];
                if (m.Kind == MarkerKind.Resumed && i > MarkerStart && PausePartner(i - 1) == i) continue;
                list.Add(new ReportEvent(m.OffsetMs, MarkerText(i), m.Kind is MarkerKind.Paused or MarkerKind.NetworkLost, ExportOrigins.Of(m)));
            }

            // Coupures : séries d'au moins OutageStreak échecs consécutifs.
            var threshold = Math.Max(1, Thresholds.OutageStreak);
            int run = 0, runStart = 0, runLast = 0;
            void Flush()
            {
                if (run >= threshold)
                {
                    var ms = runLast - runStart + IntervalMs;
                    list.Add(new ReportEvent(runStart,
                        Lang.T($"Coupure · {run} pings perdus consécutifs ({ReportFormat.Duration(ms)}, jusqu'à {Clock(runLast)})",
                            $"Outage · {run} consecutive pings lost ({ReportFormat.Duration(ms)}, until {Clock(runLast)})"), true,
                        ExportOrigin.Outage));
                }

                run = 0;
            }

            foreach (var block in PingBlocks())
            {
                foreach (var r in block)
                {
                    if (r.Status == ProbeStatus.Pending) continue;
                    if (r.IsSuccess)
                    {
                        Flush();
                        continue;
                    }

                    if (run == 0) runStart = r.OffsetMs;
                    runLast = r.OffsetMs;
                    run++;
                }
            }

            Flush();
            return [.. list.OrderBy(e => e.OffsetMs)];   // tri stable : marquage avant coupure à égalité
        }

        /// <summary>Reprise fusionnée avec la pause <paramref name="pauseIndex"/> (ligne unique dans la grille), ou -1.</summary>
        public int PausePartner(int pauseIndex)
        {
            var markers = Source.Markers;
            if (pauseIndex < 0 || pauseIndex >= markers.Count || markers[pauseIndex].Kind != MarkerKind.Paused) return -1;
            var next = pauseIndex + 1;
            return next < markers.Count && markers[next].Kind == MarkerKind.Resumed
                   && markers[next].BeforeSequence == markers[pauseIndex].BeforeSequence
                ? next
                : -1;
        }

        /// <summary>Libellé d'un marquage, comme la ligne de la grille (pause : durée et heure de reprise).</summary>
        public string MarkerText(int index)
        {
            var markers = Source.Markers;
            var m = markers[index];
            if (m.Kind != MarkerKind.Paused) return Host.Label(m);

            for (var j = index + 1; j < markers.Count; j++)
            {
                if (markers[j].Kind == MarkerKind.Paused) break;
                if (markers[j].Kind == MarkerKind.Resumed)
                {
                    return Lang.T($"Pause de {ReportFormat.Duration(markers[j].OffsetMs - m.OffsetMs)} · reprise à {Clock(markers[j].OffsetMs)}",
                        $"Paused for {ReportFormat.Duration(markers[j].OffsetMs - m.OffsetMs)} · resumed at {Clock(markers[j].OffsetMs)}");
                }
            }

            return Source.State == SessionState.Paused ? Lang.T("En pause", "Paused") : Lang.T("Pause (test arrêté pendant la pause)", "Pause (test stopped while paused)");
        }

        /// <summary>Lignes de la grille (données + marquages), même découpe que l'écriture.</summary>
        public long GridRowCount()
        {
            long rows = 0;
            foreach (var _ in GridLines()) rows++;
            return rows;
        }

        /// <summary>Marquages de la grille (une reprise est fusionnée avec sa pause) et lignes de <see cref="GridSymbols"/> pings, dans l'ordre.</summary>
        public IEnumerable<GridLine> GridLines()
        {
            var markers = Source.Markers;
            var seq = SeqStart;
            var mi = MarkerStart;
            while (true)
            {
                var next = mi < MarkerEnd ? Math.Clamp(markers[mi].BeforeSequence, seq, SeqEnd) : SeqEnd;
                for (; seq < next; seq = Math.Min(seq + GridSymbols, next))
                {
                    yield return new GridLine(seq, Math.Min(GridSymbols, next - seq), -1);
                }

                if (mi >= MarkerEnd) yield break;
                yield return new GridLine(seq, 0, mi);   // ligne coupée à chaque marquage (comme la grille de l'appli)
                var partner = PausePartner(mi);
                mi = partner > 0 && partner < MarkerEnd ? partner + 1 : mi + 1;
            }
        }

        public int HostMarkersInPeriod()
        {
            var n = 0;
            for (var i = MarkerStart; i < MarkerEnd; i++)
                if (Source.Markers[i].Kind == MarkerKind.HostEvent) n++;
            return n;
        }

        public int PathChangeCount()
        {
            var n = 0;
            for (var i = MarkerStart; i < MarkerEnd; i++)
                if (Source.Markers[i].Kind == MarkerKind.PathChanged) n++;
            return n;
        }
    }

    // ------------------------------------------------------------------ Divers

    private static string DefaultVersion()
    {
        var v = typeof(XlsxReportExporter).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrEmpty(v)) return typeof(XlsxReportExporter).Assembly.GetName().Version?.ToString(3) ?? "";
        var plus = v.IndexOf('+');   // retire le hachage de source ajouté par le SDK
        return plus > 0 ? v[..plus] : v;
    }

    private static string SafeMachineName()
    {
        try
        {
            return Environment.MachineName;
        }
        catch (InvalidOperationException)
        {
            return "";
        }
    }
}

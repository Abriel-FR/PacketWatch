using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Export.Xlsx;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Multi;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Export;

/// <summary>
/// Export d'un multi-cibles (plan V3 §A4, lot 31), <see cref="IMultiReportExporter"/> : rapport Excel (« Récap », « Couloirs »,
/// « Poste », « Données » facultatif) ou CSV (mêmes lignes que les « Données », découpage à la limite d'Excel comme au lot 15),
/// selon <see cref="ExportOptions.FileFormat"/>. Écriture au fil de l'eau, magasins lus par blocs, temporaire puis renommage,
/// annulation propre, aucune exception.
/// </summary>
public sealed partial class XlsxMultiReportExporter : IMultiReportExporter
{
    /// <summary>Tours par bloc de l'onglet « Couloirs » (comme la grille et les couloirs de l'appli).</summary>
    public const int BlockRounds = XlsxReportExporter.GridSymbols;

    /// <summary>Noms des onglets, dans l'ordre du classeur.</summary>
    public static string RecapSheet => XlsxReportExporter.RecapSheet;
    public static string LanesSheet => ExportNames.LanesSheet;
    public static string HostSheet => ExportNames.HostSheet;
    public static string DataSheet => XlsxReportExporter.DataSheet;

    /// <summary>Colonnes des « Données » et du CSV multi-cibles : une ligne par (tour, cible), puis les événements.</summary>
    public static readonly IReadOnlyList<string> DataColumns =
        ["horodatage", "decalage_ms", "type", "tour", ExportNames.TargetColumn, "ip", "rtt_ms", "categorie", "statut", "evenement",
         ExportNames.OriginColumn];

    /// <summary>Colonnes du tableau des couloirs du récap.</summary>
    internal static string[] LaneTableColumns =>
        [Lang.T("Cible", "Target"), Lang.T("Adresse", "Address"), Lang.T("Depuis le tour", "From round"), Lang.T("Envoyés", "Sent"), Lang.T("Perte cumul", "Total loss"), Lang.T("Perte 1 min", "Loss 1 min"), Lang.T("Moy. (ms)", "Avg (ms)"), "Max (ms)", Lang.T("Gigue (ms)", "Jitter (ms)"),
         Lang.T("Pertes simultanées 1 min", "Simultaneous losses 1 min"), Lang.T("Pertes simultanées cumul", "Total simultaneous losses"), Lang.T("Événements", "Events")];

    /// <summary>Lignes de données au plus par onglet « Données » / fichier CSV découpé (en-tête en plus).</summary>
    public const int MaxDataRows = ExportOptions.ExcelMaxRows - 1;

    private const int Block = 4096;

    private readonly TimeZoneInfo _zone;
    private readonly ISignalClassifier _classifier;
    private readonly StabilityThresholds _thresholds;
    private readonly TimeProvider _time;
    private readonly string _version;
    private readonly string _machine;
    private readonly int _maxDataRows;
    private readonly int _maxRowsPerFile;

    /// <param name="timeZone">Fuseau des horodatages ; heure locale par défaut.</param>
    /// <param name="classifier">Classement des pings et profil de chaque couloir.</param>
    /// <param name="thresholds">Seuils (coupures du récap).</param>
    /// <param name="timeProvider">Date « Exporté le », instant d'un instantané en cours.</param>
    /// <param name="appVersion">Version écrite dans le récap ; par défaut celle du Core.</param>
    /// <param name="machineName">Poste écrit dans le récap ; par défaut <see cref="Environment.MachineName"/>.</param>
    public XlsxMultiReportExporter(TimeZoneInfo? timeZone = null, ISignalClassifier? classifier = null, StabilityThresholds? thresholds = null,
                                   TimeProvider? timeProvider = null, string? appVersion = null, string? machineName = null)
        : this(timeZone, classifier, thresholds, timeProvider, appVersion, machineName, MaxDataRows, MaxDataRows)
    {
    }

    /// <summary>Tests : limites des « Données » et du découpage du CSV réduites.</summary>
    internal XlsxMultiReportExporter(TimeZoneInfo? timeZone, ISignalClassifier? classifier, StabilityThresholds? thresholds,
                                     TimeProvider? timeProvider, string? appVersion, string? machineName, int maxDataRows, int maxRowsPerFile)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxDataRows, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxRowsPerFile, 1);
        _zone = timeZone ?? TimeZoneInfo.Local;
        _classifier = classifier ?? SignalClassifier.Instance;
        _thresholds = thresholds ?? StabilityThresholds.Default;
        _time = timeProvider ?? TimeProvider.System;
        _version = appVersion ?? DefaultVersion();
        _machine = machineName ?? SafeMachineName();
        _maxDataRows = maxDataRows;
        _maxRowsPerFile = maxRowsPerFile;
    }

    /// <summary>Lignes de données au plus dans l'onglet « Données » (et par fichier CSV découpé).</summary>
    public int DataRowLimit => _maxDataRows;

    // ------------------------------------------------------------------ Instantané

    /// <summary>
    /// Instantané cohérent d'un multi-cibles (lot 31) : tableau et verdict d'abord (leur nombre de tours borne la lecture),
    /// puis les magasins des couloirs de ce tableau, les marquages et le relevé du poste ; <c>null</c> avant le démarrage.
    /// Ne lève jamais d'exception.
    /// </summary>
    public MultiExportSource? Capture(IMultiTargetSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        try
        {
            var info = session.Info;
            if (info is null) return null;
            var state = session.State;
            var snapshot = session.Snapshot;
            var rounds = snapshot.Rounds;
            var stores = new Dictionary<string, IResultStore>(StringComparer.Ordinal);
            foreach (var lane in snapshot.Lanes)
            {
                if (session.GetResults(lane.Lane.Id) is { } store) stores[lane.Lane.Id] = store;
            }

            var markers = session.GetMarkers();
            var options = session.Options;
            var destination = DestinationOf(snapshot);
            var dst = destination is not null ? stores.GetValueOrDefault(destination.Lane.Id) : null;

            var dataEnd = 0;
            if (dst is not null && rounds > 0 && Math.Min(rounds, dst.Count) is var n && n > 0 && dst[n - 1].OffsetMs >= 0)
            {
                dataEnd = dst[n - 1].OffsetMs + options.Probe.IntervalMs;
            }

            if (markers.Count > 0) dataEnd = Math.Max(dataEnd, markers[^1].OffsetMs);
            var captured = dataEnd;
            if (state is SessionState.Running or SessionState.Paused or SessionState.Starting)
            {
                var elapsed = (_time.GetUtcNow() - info.StartedAt).TotalMilliseconds;
                captured = (int)Math.Clamp(Math.Max(elapsed, dataEnd), 0, int.MaxValue);
            }

            var host = HostExportCapture.From(session.Host, options.Host, dst, rounds, info.StartedAt);
            return new MultiExportSource(info, snapshot, stores, rounds, markers, captured)
            {
                State = state,
                Options = options,
                Host = host,
            };
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("PacketWatch export : instantané du multi-cibles : {0}", ex);
            return null;
        }
    }

    internal static LaneSnapshot? DestinationOf(MultiSnapshot snapshot) =>
        snapshot.Lanes.LastOrDefault(l => l.Lane.Role == LaneRole.Destination) ?? snapshot.Lanes.LastOrDefault();

    // ------------------------------------------------------------------ API

    public string SuggestFileName(SessionInfo info, ExportFileFormat format)
    {
        ArgumentNullException.ThrowIfNull(info);
        var local = TimeZoneInfo.ConvertTime(info.StartedAt, _zone);
        var destination = string.IsNullOrWhiteSpace(info.Destination) ? info.TargetAddress.ToString() : info.Destination.Trim();
        var ext = format == ExportFileFormat.Csv ? ".csv" : ".xlsx";
        return $"PacketWatch_multi_{CsvExporter.SanitizeFileName(destination)}_{local.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture)}{ext}";
    }

    public ReportEstimate Estimate(MultiExportSource source, ExportOptions options)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(options);
        return EstimateCore(new MultiContext(this, ExportSourceFilter.For(source, options), options));
    }

    private ReportEstimate EstimateCore(MultiContext ctx)
    {
        var dataRows = ctx.DataRowCount();
        if (ctx.Options.FileFormat == ExportFileFormat.Csv)
        {
            var files = ctx.Options.SplitFiles && dataRows > _maxRowsPerFile ? (dataRows + _maxRowsPerFile - 1) / _maxRowsPerFile : 1;
            return new ReportEstimate(0, ctx.MarkersInPeriod, 0, dataRows, dataRows + files, 200 + dataRows * 80);
        }

        var gridRows = ctx.LaneSheetRowCount();
        var events = ctx.Events().Count;
        var listed = Math.Min(events, XlsxReportExporter.MaxListedEvents) + (events > XlsxReportExporter.MaxListedEvents ? 1 : 0);
        var host = XlsxReportExporter.HostSheetRows(ctx.Source.Host);
        long data = ctx.Options.IncludeRawData ? dataRows : 0;
        long total = 50 + ctx.Lanes.Count + listed + gridRows + host + (data > 0 ? data + 1 : 0);
        double bytes = 9_000 + gridRows * 150.0 + listed * 40.0 + ctx.Lanes.Count * 200.0 + host * 60.0 + data * 40.0;
        return new ReportEstimate(gridRows, events, 0, data, total, (long)Math.Round(bytes));
    }

    public Task<ExportResult> ExportAsync(MultiExportSource source, ExportOptions options, string path,
                                          IProgress<ExportProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Task.Run(() => Export(source, options, path, progress, cancellationToken), CancellationToken.None);
    }

    private ExportResult Export(MultiExportSource source, ExportOptions options, string path,
                                IProgress<ExportProgress>? progress, CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            var ctx = new MultiContext(this, ExportSourceFilter.For(source, options), options);
            if (ctx.RoundEnd <= ctx.RoundStart && ctx.MarkersInPeriod == 0)
            {
                return new ExportResult(ExportError.NothingToExport, [], 0, Lang.T("Aucun tour ni événement dans la période choisie.",
                    "No round or event in the chosen period."));
            }

            return options.FileFormat == ExportFileFormat.Csv
                ? ExportCsv(ctx, path, progress, ct)
                : ExportExcel(ctx, path, progress, ct);
        }
        catch (Exception ex)
        {
            return ExportFailures.From(ex);
        }
    }

    private ExportResult ExportExcel(MultiContext ctx, string path, IProgress<ExportProgress>? progress, CancellationToken ct)
    {
        var estimate = EstimateCore(ctx);
        if (ctx.Options.IncludeRawData && estimate.DataRows > _maxDataRows)
        {
            return new ExportResult(ExportError.TooManyRows, [], 0,
                Lang.T($"Onglet « Données » : {estimate.DataRows} lignes, limite d'Excel {_maxDataRows} (réduire la période).",
                    $"“Data” sheet: {estimate.DataRows} rows, Excel limit {_maxDataRows} (shorten the period)."));
        }

        var counter = new XlsxReportExporter.RowCounter(progress, estimate.TotalRows, ct);
        var full = Path.GetFullPath(path);
        XlsxFile.Write(full, w =>
        {
            WriteRecap(w, ctx, counter);
            WriteLanes(w, ctx, counter);
            if (ctx.Source.Host is { } host)
            {
                XlsxReportExporter.WriteHost(w, new HostSheetContext(host, _zone, ctx.Source.Info.StartedAt, ctx.Source.Options?.Host), counter);
            }

            if (ctx.Options.IncludeRawData) WriteData(w, ctx, counter);
        }, new XlsxWriterOptions { Created = _time.GetUtcNow() }, ct);

        progress?.Report(new ExportProgress(counter.Rows, counter.Rows));
        return new ExportResult(ExportError.None, [full], counter.Rows);
    }

    // ------------------------------------------------------------------ Divers

    private static string DefaultVersion()
    {
        var v = typeof(XlsxMultiReportExporter).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrEmpty(v)) return typeof(XlsxMultiReportExporter).Assembly.GetName().Version?.ToString(3) ?? "";
        var plus = v.IndexOf('+');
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

    // ------------------------------------------------------------------ Contexte d'un export

    /// <summary>Couloir exporté : instantané du tableau, magasin (peut manquer : couloir retiré entre-temps) et profil.</summary>
    internal sealed record LaneView(LaneSnapshot Snapshot, IResultStore? Store, ThresholdProfile Profile)
    {
        public LaneDefinition Lane => Snapshot.Lane;
        public string Label => Snapshot.Lane.Label;
        public string? Ip => Snapshot.Address?.ToString();

        /// <summary>Résultat du tour <paramref name="round"/> ; <c>null</c> si absent (avant l'ajout, non résolu, en vol).</summary>
        public ProbeResult? At(int round)
        {
            if (Store is null || Snapshot.Address is null || round < Snapshot.FirstRound || round >= Store.Count) return null;
            var r = Store[round];
            return r.Status == ProbeStatus.Pending || r.OffsetMs < 0 ? null : r;
        }
    }

    /// <summary>Événement du récap (marquage ou coupure de la destination).</summary>
    internal readonly record struct MultiEvent(int OffsetMs, string Label, ExportOrigin Origin);

    /// <summary>Bornes et lectures communes aux onglets et au CSV.</summary>
    internal sealed class MultiContext
    {
        private List<MultiEvent>? _events;
        private long? _dataRows;
        private int[]? _offsets;

        public MultiContext(XlsxMultiReportExporter owner, MultiExportSource source, ExportOptions options)
        {
            Owner = owner;
            Source = source;
            Options = options;
            Zone = owner._zone;
            Classifier = owner._classifier;
            Host = new HostEventIndex(source.Host);
            Machine = source.MachineName ?? owner._machine;
            IntervalMs = source.Options?.Probe.IntervalMs ?? ProbeOptions.DefaultIntervalMs;
            Lanes = source.Snapshot.Lanes
                .Select(l => new LaneView(l, source.LaneResults.GetValueOrDefault(l.Lane.Id),
                    l.Address is { } a ? owner._classifier.SelectProfile(a) : ThresholdProfile.Internet))
                .ToArray();
            var dst = DestinationOf(source.Snapshot);
            Destination = dst is null ? null : Lanes.First(l => ReferenceEquals(l.Snapshot, dst));
            Rounds = Math.Max(0, source.Rounds);
            From = options.FromOffsetMs ?? int.MinValue;
            To = options.ToOffsetMs ?? int.MaxValue;
            IsPartial = options.FromOffsetMs is not null || options.ToOffsetMs is not null;
            RoundStart = LowerBound(From);
            RoundEnd = LowerBound(To);
            var markers = source.Markers;
            MarkerStart = 0;
            while (MarkerStart < markers.Count && markers[MarkerStart].OffsetMs < From) MarkerStart++;
            MarkerEnd = MarkerStart;
            while (MarkerEnd < markers.Count && markers[MarkerEnd].OffsetMs < To) MarkerEnd++;
        }

        public XlsxMultiReportExporter Owner { get; }
        public MultiExportSource Source { get; }
        public ExportOptions Options { get; }
        public TimeZoneInfo Zone { get; }
        public ISignalClassifier Classifier { get; }
        public HostEventIndex Host { get; }
        public string Machine { get; }
        public int IntervalMs { get; }
        public IReadOnlyList<LaneView> Lanes { get; }
        public LaneView? Destination { get; }
        public int Rounds { get; }
        public int From { get; }
        public int To { get; }
        public bool IsPartial { get; }

        /// <summary>Tours de la période : [RoundStart, RoundEnd[.</summary>
        public int RoundStart { get; }
        public int RoundEnd { get; }

        /// <summary>Marquages de la période : [MarkerStart, MarkerEnd[.</summary>
        public int MarkerStart { get; }
        public int MarkerEnd { get; }
        public int MarkersInPeriod => MarkerEnd - MarkerStart;

        public int PeriodStartMs => Math.Max(0, From);
        public int PeriodEndMs => Math.Min(Source.CapturedOffsetMs, To);

        public DateTimeOffset At(int offsetMs) => TimeZoneInfo.ConvertTime(Source.Info.StartedAt.AddMilliseconds(offsetMs), Zone);

        public DateTime Local(int offsetMs) => At(offsetMs).DateTime;

        public string Clock(int offsetMs) => ReportFormat.Clock(At(offsetMs));

        /// <summary>Instant d'envoi du tour (commun à tous les couloirs) : premier couloir qui l'a sondé, sinon estimé.</summary>
        public int RoundOffset(int round)
        {
            _offsets ??= BuildOffsets();
            return round < _offsets.Length ? _offsets[round] : round * IntervalMs;
        }

        private int[] BuildOffsets()
        {
            var offsets = new int[Rounds];
            Array.Fill(offsets, -1);
            var buffer = new ProbeResult[Block];
            foreach (var lane in Destination is null ? Lanes : Lanes.Prepend(Destination))
            {
                if (lane.Store is not { } store) continue;
                var end = Math.Min(Rounds, store.Count);
                for (var r = 0; r < end;)
                {
                    var n = store.CopyTo(r, buffer.AsSpan(0, Math.Min(Block, end - r)));
                    if (n == 0) break;
                    for (var i = 0; i < n; i++)
                    {
                        if (offsets[r + i] < 0 && buffer[i].OffsetMs >= 0) offsets[r + i] = buffer[i].OffsetMs;
                    }

                    r += n;
                }
            }

            // Tours sans aucun résultat lisible (pas attendu) : interpolés pour rester croissants.
            for (var r = 0; r < offsets.Length; r++)
            {
                if (offsets[r] < 0) offsets[r] = r == 0 ? 0 : offsets[r - 1] + IntervalMs;
            }

            return offsets;
        }

        /// <summary>Premier tour envoyé à partir de <paramref name="offset"/> (les envois croissent avec le tour).</summary>
        private int LowerBound(int offset)
        {
            int lo = 0, hi = Rounds;
            while (lo < hi)
            {
                var mid = (lo + hi) >>> 1;
                if (RoundOffset(mid) < offset) lo = mid + 1;
                else hi = mid;
            }

            return lo;
        }

        /// <summary>Lecture des résultats d'un couloir sur [<paramref name="from"/>, <paramref name="to"/>[ par blocs (absents = <c>null</c>).</summary>
        public void ReadLane(LaneView lane, int from, int to, Span<ProbeResult?> into)
        {
            into.Clear();
            if (lane.Store is not { } store || lane.Snapshot.Address is null) return;
            var start = Math.Max(from, lane.Snapshot.FirstRound);
            var end = Math.Min(to, Math.Min(Rounds, store.Count));
            if (end <= start) return;
            var buffer = new ProbeResult[end - start];
            var n = store.CopyTo(start, buffer);
            for (var i = 0; i < n; i++)
            {
                var r = buffer[i];
                if (r.Status != ProbeStatus.Pending && r.OffsetMs >= 0) into[start - from + i] = r;
            }
        }

        /// <summary>Lignes des « Données » / du CSV : résultats lisibles des couloirs sur la période + marquages de la période.</summary>
        public long DataRowCount() => _dataRows ??= CountData();

        private long CountData()
        {
            long rows = MarkersInPeriod;
            var buffer = new ProbeResult[Block];
            foreach (var lane in Lanes)
            {
                if (lane.Store is not { } store || lane.Snapshot.Address is null) continue;
                var start = Math.Max(RoundStart, lane.Snapshot.FirstRound);
                var end = Math.Min(RoundEnd, store.Count);
                for (var r = start; r < end;)
                {
                    var n = store.CopyTo(r, buffer.AsSpan(0, Math.Min(Block, end - r)));
                    if (n == 0) break;
                    for (var i = 0; i < n; i++)
                    {
                        if (buffer[i].Status != ProbeStatus.Pending && buffer[i].OffsetMs >= 0) rows++;
                    }

                    r += n;
                }
            }

            return rows;
        }

        /// <summary>Lignes de l'onglet « Couloirs » (blocs + marquages), même découpe que l'écriture.</summary>
        public long LaneSheetRowCount()
        {
            long rows = 0;
            foreach (var item in Layout())
            {
                rows += item.MarkerIndex >= 0 ? 1 : 1 + Lanes.Count;
            }

            return rows;
        }

        /// <summary>Élément de l'onglet « Couloirs » : bloc de tours [First, End[ ou marquage commun.</summary>
        public readonly record struct LaneItem(int First, int End, int MarkerIndex);

        /// <summary>
        /// Découpe des couloirs : blocs de <see cref="BlockRounds"/> tours, alignés sur le tour commun et coupés à chaque marquage
        /// (pause, réseau, route, poste ; pause et reprise au même tour sur une seule ligne), comme l'onglet de l'appli.
        /// </summary>
        public IEnumerable<LaneItem> Layout()
        {
            var markers = Source.Markers;
            var round = RoundStart;
            var mi = MarkerStart;
            while (true)
            {
                var next = mi < MarkerEnd ? Math.Clamp(markers[mi].BeforeSequence, round, RoundEnd) : RoundEnd;
                while (round < next)
                {
                    var end = Math.Min(next, round + BlockRounds);
                    yield return new LaneItem(round, end, -1);
                    round = end;
                }

                if (mi >= MarkerEnd) yield break;
                yield return new LaneItem(round, round, mi);
                var partner = PausePartner(mi);
                mi = partner > 0 && partner < MarkerEnd ? partner + 1 : mi + 1;
            }
        }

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

        /// <summary>Libellé d'un marquage (pause : durée et heure de reprise ; poste : version complétée).</summary>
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

            return Source.State == SessionState.Paused ? Lang.T("En pause", "Paused") : Lang.T("Pause (diagnostic arrêté pendant la pause)", "Pause (diagnostic stopped while paused)");
        }

        /// <summary>Événements de la période : marquages (pause fusionnée avec sa reprise) et coupures de la destination.</summary>
        public IReadOnlyList<MultiEvent> Events() => _events ??= BuildEvents();

        private List<MultiEvent> BuildEvents()
        {
            var list = new List<MultiEvent>();
            var markers = Source.Markers;
            for (var i = MarkerStart; i < MarkerEnd; i++)
            {
                var m = markers[i];
                if (m.Kind == MarkerKind.Resumed && i > MarkerStart && PausePartner(i - 1) == i) continue;
                list.Add(new MultiEvent(m.OffsetMs, MarkerText(i), ExportOrigins.Of(m)));
            }

            if (Destination is { } dst)
            {
                var threshold = Math.Max(1, Owner._thresholds.OutageStreak);
                int run = 0, runStart = 0, runLast = 0;
                void Flush()
                {
                    if (run >= threshold)
                    {
                        var ms = runLast - runStart + IntervalMs;
                        list.Add(new MultiEvent(runStart,
                            Lang.T($"Coupure de la destination · {run} pings perdus consécutifs ({ReportFormat.Duration(ms)}, jusqu'à {Clock(runLast)})",
                                $"Destination outage · {run} consecutive pings lost ({ReportFormat.Duration(ms)}, until {Clock(runLast)})"),
                            ExportOrigin.Outage));
                    }

                    run = 0;
                }

                var buffer = new ProbeResult?[Block];
                for (var r = RoundStart; r < RoundEnd; r += Block)
                {
                    var n = Math.Min(Block, RoundEnd - r);
                    ReadLane(dst, r, r + n, buffer.AsSpan(0, n));
                    for (var i = 0; i < n; i++)
                    {
                        if (buffer[i] is not { } res) continue;
                        if (res.IsSuccess)
                        {
                            Flush();
                            continue;
                        }

                        if (run == 0) runStart = res.OffsetMs;
                        runLast = res.OffsetMs;
                        run++;
                    }
                }

                Flush();
            }

            return [.. list.OrderBy(e => e.OffsetMs)];
        }

        /// <summary>Événements de la période (hors coupures) dont l'origine est <paramref name="origin"/>.</summary>
        public int CountMarkers(ExportOrigin origin)
        {
            var n = 0;
            for (var i = MarkerStart; i < MarkerEnd; i++)
                if (ExportOrigins.Of(Source.Markers[i]) == origin) n++;
            return n;
        }

        /// <summary>
        /// Lignes des « Données » / du CSV dans l'ordre : pour chaque tour, les marquages qui le précèdent puis un résultat par
        /// couloir (ordre du tableau) ; marquages restants à la fin.
        /// </summary>
        public IEnumerable<MultiDataRow> DataRows()
        {
            var markers = Source.Markers;
            var mi = MarkerStart;
            var lanes = Lanes;
            var columns = new ProbeResult?[lanes.Count][];
            for (var l = 0; l < lanes.Count; l++) columns[l] = new ProbeResult?[Block];
            for (var r0 = RoundStart; r0 < RoundEnd; r0 += Block)
            {
                var n = Math.Min(Block, RoundEnd - r0);
                for (var l = 0; l < lanes.Count; l++) ReadLane(lanes[l], r0, r0 + n, columns[l].AsSpan(0, n));
                for (var i = 0; i < n; i++)
                {
                    var round = r0 + i;
                    while (mi < MarkerEnd && markers[mi].BeforeSequence <= round)
                    {
                        yield return EventRow(markers[mi++]);
                    }

                    for (var l = 0; l < lanes.Count; l++)
                    {
                        if (columns[l][i] is { } res) yield return PingRow(lanes[l], round, res);
                    }
                }
            }

            while (mi < MarkerEnd) yield return EventRow(markers[mi++]);
        }

        private MultiDataRow PingRow(LaneView lane, int round, in ProbeResult r) => new(
            r.OffsetMs, "ping", round, lane.Label, lane.Ip, r.IsSuccess ? r.RttMs : null,
            DataRowBuilder.Category(Classifier.Classify(r, lane.Profile)), DataRowBuilder.Status(r.Status), null,
            ExportNames.Origin(ExportOrigin.Test));

        private MultiDataRow EventRow(SessionMarker m) => new(
            m.OffsetMs, "evenement", m.BeforeSequence, null, m.PathChange?.Current?.ToString(), null, null, null, Host.Label(m),
            ExportOrigins.Name(m));
    }

    /// <summary>Ligne des « Données » / du CSV multi-cibles, dans l'ordre de <see cref="DataColumns"/>.</summary>
    internal readonly record struct MultiDataRow(int OffsetMs, string Type, int Round, string? Target, string? Ip, int? RttMs,
                                                 string? Category, string? Status, string? Event, string Origin);
}

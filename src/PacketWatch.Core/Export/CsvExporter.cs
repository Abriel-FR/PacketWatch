using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Localization;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Session;

namespace PacketWatch.Core.Export;

/// <summary>
/// Implémentation de <see cref="ICsvExporter"/> (§V2.3) : fusion au fil de l'eau des pings, des sauts et des marquages
/// par <c>decalage_ms</c>, lecture des magasins par blocs (<c>CopyTo</c>), écriture dans des temporaires puis renommage.
/// </summary>
public sealed class CsvExporter : ICsvExporter
{
    /// <summary>Lignes de données au plus par fichier découpé (en-tête en plus).</summary>
    public const int MaxDataRowsPerFile = ExportOptions.ExcelMaxRows - 1;

    internal const int BlockSize = 4096;
    private const int SampleRows = 48;

    private readonly TimeZoneInfo _timeZone;
    private readonly ISignalClassifier _classifier;
    private readonly TimeProvider _time;
    private readonly int _maxRowsPerFile;
    private readonly ConditionalWeakTable<ExportSource, SourceIndex> _indexes = new();

    /// <param name="timeZone">Fuseau de la colonne <c>horodatage</c> ; heure locale par défaut.</param>
    /// <param name="classifier">Profil des répondants des sauts.</param>
    /// <param name="timeProvider">Instant de l'instantané d'un test en cours.</param>
    public CsvExporter(TimeZoneInfo? timeZone = null, ISignalClassifier? classifier = null, TimeProvider? timeProvider = null)
        : this(timeZone, classifier, timeProvider, MaxDataRowsPerFile)
    {
    }

    /// <summary>Tests : taille de découpe réduite.</summary>
    internal CsvExporter(TimeZoneInfo? timeZone, ISignalClassifier? classifier, TimeProvider? timeProvider, int maxRowsPerFile)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxRowsPerFile, 1);
        _timeZone = timeZone ?? TimeZoneInfo.Local;
        _classifier = classifier ?? SignalClassifier.Instance;
        _time = timeProvider ?? TimeProvider.System;
        _maxRowsPerFile = maxRowsPerFile;
    }

    // ------------------------------------------------------------------ Instantané

    public ExportSource? Capture(IMonitoringSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        var info = session.Info;
        if (info is null) return null;

        var state = session.State;
        var stats = session.Statistics;

        // Chemin d'abord : son nombre de tours borne la lecture des magasins (un tour en cours est exclu).
        var tracker = session.Path;
        PathSnapshot? path = null;
        var hopSamples = new Dictionary<int, IHopSampleStore>();
        var rounds = 0;
        if (tracker is not null)
        {
            path = tracker.Snapshot();
            rounds = path.Rounds;
            var max = Math.Max(session.Options.Path.MaxHops, path.Hops.Count);
            for (var hop = 1; hop <= max; hop++)
            {
                if (tracker.GetSamples(hop) is { } store) hopSamples[hop] = store;
            }
        }

        // Même ordre de lecture que la grille : Count avant les marquages.
        var results = session.Results;
        var count = results.Count;
        var markers = session.GetMarkers();

        var dataEnd = count > 0 ? results[count - 1].OffsetMs + session.Options.Probe.IntervalMs : 0;
        if (markers.Count > 0) dataEnd = Math.Max(dataEnd, markers[^1].OffsetMs);
        foreach (var store in hopSamples.Values)
        {
            var end = Math.Min(store.EndRound, rounds);
            if (end > store.FirstRound) dataEnd = Math.Max(dataEnd, store[end - 1].OffsetMs + 1);
        }

        var captured = dataEnd;
        if (state is SessionState.Running or SessionState.Paused or SessionState.Starting)
        {
            var elapsed = (_time.GetUtcNow() - info.StartedAt).TotalMilliseconds;
            captured = (int)Math.Clamp(Math.Max(elapsed, dataEnd), 0, int.MaxValue);
        }

        // Lot 31 : relevé du poste (état au début / à l'export, événements complétés, corrélation des séquences figées).
        var host = HostExportCapture.From(session.Host, session.Options.Host, results, count, info.StartedAt);

        return new ExportSource(info, results, count, markers, path, hopSamples, rounds, captured, stats)
        {
            State = state,
            Stability = session.Stability,
            Options = session.Options,
            Host = host,
            Points = session.Points,
        };
    }

    // ------------------------------------------------------------------ Estimation

    public ExportEstimate Estimate(ExportSource source, ExportOptions options)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(options);
        source = ExportSourceFilter.For(source, options);

        var index = GetIndex(source);
        var (from, to) = Period(options);
        var fmt = new CsvRowFormatter(source, options.Format, _timeZone, _classifier);

        long pings = index.Pings.Count(from, to);
        long hops = 0;
        foreach (var h in index.Hops) hops += h.Count(from, to);
        long events = index.Events.Count(from, to);

        long total = 0;
        double bytes = 0;
        var sb = new StringBuilder(256);
        if (options.Content.HasFlag(ExportContent.Pings) && pings > 0)
        {
            total += pings;
            bytes += pings * AveragePingBytes(source, index.Pings, from, to, fmt, sb);
        }

        if (options.Content.HasFlag(ExportContent.Path) && hops > 0)
        {
            total += hops;
            bytes += hops * AverageHopBytes(source, index, from, to, fmt, sb);
        }

        if (options.Content.HasFlag(ExportContent.Events) && events > 0)
        {
            total += events;
            bytes += events * AverageEventBytes(source, index.Events, from, to, fmt, sb);
        }

        var files = FileCount(total, options);
        var perFile = Utf8(fmt.Header()) + 2 + (options.Format == CsvFormat.FrenchExcel ? 3 : 0);
        var estimated = total == 0 ? 0 : (long)Math.Round(bytes) + (long)perFile * files;
        return new ExportEstimate(pings, hops, events, total, estimated, files);
    }

    private int FileCount(long totalRows, ExportOptions options) =>
        options.SplitFiles && totalRows > _maxRowsPerFile
            ? (int)((totalRows + _maxRowsPerFile - 1) / _maxRowsPerFile)
            : 1;

    private static double AveragePingBytes(ExportSource source, OffsetIndex index, int from, int to,
                                           CsvRowFormatter fmt, StringBuilder sb)
    {
        var (lo, hi) = index.Range(from, to);
        long sum = 0;
        var n = 0;
        foreach (var i in Samples(lo, hi))
        {
            sb.Clear();
            fmt.Ping(sb, source.Results[index.Positions[i]]);
            sum += Utf8(sb) + 2;
            n++;
        }

        return n == 0 ? 0 : (double)sum / n;
    }

    private static double AverageHopBytes(ExportSource source, SourceIndex index, int from, int to,
                                          CsvRowFormatter fmt, StringBuilder sb)
    {
        long sum = 0;
        var n = 0;
        foreach (var h in index.Hops)
        {
            var (lo, hi) = h.Range(from, to);
            if (hi <= lo) continue;
            var store = source.HopSamples[h.Hop];
            foreach (var i in Samples(lo, hi, Math.Max(4, SampleRows / Math.Max(1, index.Hops.Length))))
            {
                sb.Clear();
                fmt.Hop(sb, h.Hop, store[h.Positions[i]]);
                sum += Utf8(sb) + 2;
                n++;
            }
        }

        return n == 0 ? 0 : (double)sum / n;
    }

    private static double AverageEventBytes(ExportSource source, OffsetIndex index, int from, int to,
                                            CsvRowFormatter fmt, StringBuilder sb)
    {
        var (lo, hi) = index.Range(from, to);
        long sum = 0;
        var n = 0;
        foreach (var i in Samples(lo, hi))
        {
            sb.Clear();
            fmt.Event(sb, source.Markers[index.Positions[i]]);
            sum += Utf8(sb) + 2;
            n++;
        }

        return n == 0 ? 0 : (double)sum / n;
    }

    /// <summary>Indices répartis régulièrement dans [lo, hi[.</summary>
    private static IEnumerable<int> Samples(int lo, int hi, int max = SampleRows)
    {
        var count = hi - lo;
        if (count <= 0) yield break;
        if (count <= max)
        {
            for (var i = lo; i < hi; i++) yield return i;
            yield break;
        }

        for (var k = 0; k < max; k++) yield return lo + (int)((long)k * (count - 1) / (max - 1));
    }

    private static int Utf8(StringBuilder sb)
    {
        var n = 0;
        foreach (var chunk in sb.GetChunks()) n += Encoding.UTF8.GetByteCount(chunk.Span);
        return n;
    }

    private static int Utf8(string s) => Encoding.UTF8.GetByteCount(s);

    private static (int From, int To) Period(ExportOptions options) =>
        (options.FromOffsetMs ?? int.MinValue, options.ToOffsetMs ?? int.MaxValue);

    private SourceIndex GetIndex(ExportSource source) => _indexes.GetValue(source, SourceIndex.Build);

    // ------------------------------------------------------------------ Lignes pour le rapport Excel (lot 21)

    /// <summary>Lignes « Données » du rapport : mêmes lignes, même ordre et mêmes valeurs que le CSV.</summary>
    internal RowMerger OpenRows(ExportSource source, ExportOptions options) => new(source, options, GetIndex(source));

    /// <summary>Valeurs des colonnes (communes au CSV et à l'onglet « Données »).</summary>
    internal DataRowBuilder RowBuilder(ExportSource source) => new(source, _timeZone, _classifier);

    /// <summary>Fuseau de la colonne <c>horodatage</c>.</summary>
    internal TimeZoneInfo TimeZone => _timeZone;

    /// <summary>Classement des pings et profils des répondants.</summary>
    internal ISignalClassifier Classifier => _classifier;

    // ------------------------------------------------------------------ Nom de fichier

    public string SuggestFileName(SessionInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        var local = TimeZoneInfo.ConvertTime(info.StartedAt, _timeZone);
        var destination = string.IsNullOrWhiteSpace(info.Destination) ? info.TargetAddress.ToString() : info.Destination.Trim();
        return $"PacketWatch_{SanitizeFileName(destination)}_{local.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture)}.csv";
    }

    /// <summary>Caractères interdits sous Windows (et <c>%</c> d'une IPv6 à zone) remplacés par <c>_</c>.</summary>
    internal static string SanitizeFileName(string value)
    {
        var invalid = System.IO.Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            sb.Append(c < 32 || c is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*' or '%'
                      || Array.IndexOf(invalid, c) >= 0 ? '_' : c);
        }

        var s = sb.ToString().TrimEnd('.', ' ');
        return s.Length == 0 ? "_" : s;
    }

    // ------------------------------------------------------------------ Aperçu

    /// <summary>En-tête puis au plus <paramref name="maxRows"/> lignes, telles qu'elles seront écrites (aperçu de la fenêtre).</summary>
    public IReadOnlyList<string> Preview(ExportSource source, ExportOptions options, int maxRows)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(options);
        source = ExportSourceFilter.For(source, options);

        var fmt = new CsvRowFormatter(source, options.Format, _timeZone, _classifier);
        var lines = new List<string>(maxRows + 1) { fmt.Header() };
        var sb = new StringBuilder(256);
        var merger = new RowMerger(source, options, GetIndex(source));
        var sink = new CsvLineSink(fmt, sb);
        while (lines.Count <= maxRows && merger.Next(sink))
        {
            lines.Add(sb.ToString());
        }

        return lines;
    }

    // ------------------------------------------------------------------ Export

    public Task<ExportResult> ExportAsync(
        ExportSource source,
        ExportOptions options,
        string csvPath,
        string? summaryText,
        IProgress<ExportProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(csvPath);
        return Task.Run(() => Export(source, options, csvPath, summaryText, progress, cancellationToken), CancellationToken.None);
    }

    private ExportResult Export(ExportSource source, ExportOptions options, string csvPath, string? summaryText,
                                IProgress<ExportProgress>? progress, CancellationToken ct)
    {
        var temps = new List<(string Temp, string Final)>();
        long written = 0;
        try
        {
            ct.ThrowIfCancellationRequested();
            source = ExportSourceFilter.For(source, options);
            var estimate = Estimate(source, options);
            if (estimate.TotalRows == 0)
            {
                return new ExportResult(ExportError.NothingToExport, [], 0, Lang.T("Aucune ligne dans la période ou le contenu choisis.",
                    "No row in the chosen period or content."));
            }

            var fullPath = System.IO.Path.GetFullPath(csvPath);
            var split = estimate.FileCount > 1;
            var encoding = new UTF8Encoding(options.Format == CsvFormat.FrenchExcel);
            var fmt = new CsvRowFormatter(source, options.Format, _timeZone, _classifier);
            var header = fmt.Header();
            var merger = new RowMerger(source, options, GetIndex(source));
            var sb = new StringBuilder(256);
            var sink = new CsvLineSink(fmt, sb);

            var fileNumber = 0;
            var more = merger.Next(sink);
            while (more)
            {
                fileNumber++;
                var final = split ? NumberedPath(fullPath, fileNumber) : fullPath;
                var temp = TempPath(final);
                temps.Add((temp, final));

                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
                using (var writer = new StreamWriter(stream, encoding, 1 << 16) { NewLine = "\r\n" })
                {
                    writer.WriteLine(header);
                    var inFile = 0;
                    while (more && (!split || inFile < _maxRowsPerFile))
                    {
                        writer.Write(sb);
                        writer.WriteLine();
                        inFile++;
                        written++;
                        if ((written & (BlockSize - 1)) == 0)
                        {
                            ct.ThrowIfCancellationRequested();
                            progress?.Report(new ExportProgress(written, estimate.TotalRows));
                        }

                        more = merger.Next(sink);
                    }
                }
            }

            if (options.IncludeSummary && summaryText is not null)
            {
                var final = System.IO.Path.ChangeExtension(fullPath, ".txt");
                var temp = TempPath(final);
                temps.Add((temp, final));
                File.WriteAllText(temp, NormalizeNewLines(summaryText), new UTF8Encoding(true));
            }

            ct.ThrowIfCancellationRequested();
            var files = new List<string>(temps.Count);
            foreach (var (temp, final) in temps)
            {
                File.Move(temp, final, overwrite: true);
                files.Add(final);
            }

            temps.Clear();
            progress?.Report(new ExportProgress(written, written));
            return new ExportResult(ExportError.None, files, written);
        }
        catch (Exception ex)
        {
            return ExportFailures.From(ex);
        }
        finally
        {
            foreach (var (temp, _) in temps) TryDelete(temp);
        }
    }

    internal static string NumberedPath(string path, int number)
    {
        var dir = System.IO.Path.GetDirectoryName(path) ?? "";
        var name = System.IO.Path.GetFileNameWithoutExtension(path);
        var ext = System.IO.Path.GetExtension(path);
        return System.IO.Path.Combine(dir, $"{name}_{number}{ext}");
    }

    private static string TempPath(string final)
    {
        var dir = System.IO.Path.GetDirectoryName(final) ?? "";
        return System.IO.Path.Combine(dir, $"~{System.IO.Path.GetFileName(final)}.{Guid.NewGuid():N}.tmp");
    }

    private static string NormalizeNewLines(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal);

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("PacketWatch export : temporaire non supprimé {0} : {1}", path, ex.Message);
        }
    }

    // ------------------------------------------------------------------ Index (comptages)

    /// <summary>Décalages des lignes exportables d'un flux (triés), et leur position (séquence, tour ou index du marquage).</summary>
    internal sealed class OffsetIndex(int hop, int[] offsets, int[] positions)
    {
        public int Hop { get; } = hop;
        public int[] Offsets { get; } = offsets;
        public int[] Positions { get; } = positions;

        public int Count(int from, int to)
        {
            var (lo, hi) = Range(from, to);
            return Math.Max(0, hi - lo);
        }

        public (int Lo, int Hi) Range(int from, int to) => (LowerBound(from), LowerBound(to));

        private int LowerBound(int value)
        {
            int lo = 0, hi = Offsets.Length;
            while (lo < hi)
            {
                var mid = (lo + hi) >>> 1;
                if (Offsets[mid] < value) lo = mid + 1;
                else hi = mid;
            }

            return lo;
        }
    }

    internal sealed class SourceIndex(OffsetIndex pings, OffsetIndex[] hops, OffsetIndex events)
    {
        public OffsetIndex Pings { get; } = pings;
        public OffsetIndex[] Hops { get; } = hops;
        public OffsetIndex Events { get; } = events;

        public static SourceIndex Build(ExportSource source)
        {
            var offsets = new List<int>(source.PingCount);
            var positions = new List<int>(source.PingCount);
            var buffer = new ProbeResult[BlockSize];
            for (var seq = 0; seq < source.PingCount;)
            {
                var n = source.Results.CopyTo(seq, buffer.AsSpan(0, Math.Min(BlockSize, source.PingCount - seq)));
                if (n == 0) break;
                for (var i = 0; i < n; i++)
                {
                    if (buffer[i].Status == ProbeStatus.Pending) continue;
                    offsets.Add(buffer[i].OffsetMs);
                    positions.Add(seq + i);
                }

                seq += n;
            }

            var pings = new OffsetIndex(0, [.. offsets], [.. positions]);

            var hops = new List<OffsetIndex>(source.HopSamples.Count);
            var samples = new HopSample[BlockSize];
            foreach (var (hop, store) in source.HopSamples.OrderBy(p => p.Key))
            {
                offsets.Clear();
                positions.Clear();
                var end = Math.Min(store.EndRound, source.PathRounds);
                for (var round = store.FirstRound; round < end;)
                {
                    var n = store.CopyTo(round, samples.AsSpan(0, Math.Min(BlockSize, end - round)));
                    if (n == 0) break;
                    for (var i = 0; i < n; i++)
                    {
                        if (samples[i].Status == ProbeStatus.Pending) continue;
                        offsets.Add(samples[i].OffsetMs);
                        positions.Add(round + i);
                    }

                    round += n;
                }

                hops.Add(new OffsetIndex(hop, [.. offsets], [.. positions]));
            }

            var events = new OffsetIndex(0,
                source.Markers.Select(m => m.OffsetMs).ToArray(),
                Enumerable.Range(0, source.Markers.Count).ToArray());
            return new SourceIndex(pings, [.. hops], events);
        }
    }

    // ------------------------------------------------------------------ Fusion

    /// <summary>Fusion des flux triés par <c>decalage_ms</c> ; à égalité : marquage, ping, puis sauts par numéro.</summary>
    internal sealed class RowMerger
    {
        private readonly PriorityQueue<Cursor, (int Offset, int Priority)> _queue = new();

        internal RowMerger(ExportSource source, ExportOptions options, SourceIndex index)
        {
            var (from, to) = Period(options);
            if (options.Content.HasFlag(ExportContent.Events))
            {
                Add(new EventCursor(source, index.Events.Range(from, to)));
            }

            if (options.Content.HasFlag(ExportContent.Pings))
            {
                Add(new PingCursor(source, index.Pings, from, to));
            }

            if (options.Content.HasFlag(ExportContent.Path))
            {
                foreach (var h in index.Hops)
                {
                    Add(new HopCursor(source, h, from, to));
                }
            }
        }

        private void Add(Cursor cursor)
        {
            if (cursor.MoveNext()) _queue.Enqueue(cursor, (cursor.Offset, cursor.Priority));
        }

        /// <summary>Transmet la ligne suivante à <paramref name="sink"/> ; <c>false</c> à la fin.</summary>
        public bool Next(IDataRowSink sink)
        {
            if (!_queue.TryDequeue(out var cursor, out _)) return false;
            cursor.Write(sink);
            Add(cursor);
            return true;
        }
    }

    private abstract class Cursor(int priority)
    {
        public int Priority { get; } = priority;
        public int Offset { get; protected set; }
        public abstract bool MoveNext();
        public abstract void Write(IDataRowSink sink);
    }

    private sealed class PingCursor : Cursor
    {
        private readonly ExportSource _source;
        private readonly int _to;
        private readonly ProbeResult[] _buffer = new ProbeResult[BlockSize];
        private int _next;
        private int _pos;
        private int _len;

        public PingCursor(ExportSource source, OffsetIndex index, int from, int to) : base(1)
        {
            _source = source;
            _to = to;
            var (lo, _) = index.Range(from, to);
            _next = lo < index.Positions.Length ? index.Positions[lo] : source.PingCount;
        }

        public override bool MoveNext()
        {
            while (true)
            {
                if (++_pos >= _len)
                {
                    if (_next >= _source.PingCount) return false;
                    _len = _source.Results.CopyTo(_next, _buffer.AsSpan(0, Math.Min(BlockSize, _source.PingCount - _next)));
                    if (_len == 0) return false;
                    _next += _len;
                    _pos = 0;
                }

                ref readonly var r = ref _buffer[_pos];
                if (r.Status == ProbeStatus.Pending) continue;
                if (r.OffsetMs >= _to) return false;
                Offset = r.OffsetMs;
                return true;
            }
        }

        public override void Write(IDataRowSink sink) => sink.Ping(_buffer[_pos]);
    }

    private sealed class HopCursor : Cursor
    {
        private readonly IHopSampleStore _store;
        private readonly int _hop;
        private readonly int _from;
        private readonly int _to;
        private readonly int _end;
        private readonly HopSample[] _buffer = new HopSample[BlockSize];
        private int _next;
        private int _pos;
        private int _len;

        public HopCursor(ExportSource source, OffsetIndex index, int from, int to) : base(2 + index.Hop)
        {
            _hop = index.Hop;
            _store = source.HopSamples[_hop];
            _from = from;
            _to = to;
            _end = Math.Min(_store.EndRound, source.PathRounds);
            var (lo, _) = index.Range(from, to);
            _next = lo < index.Positions.Length ? index.Positions[lo] : _end;
        }

        public override bool MoveNext()
        {
            while (true)
            {
                if (++_pos >= _len)
                {
                    if (_next >= _end) return false;
                    _len = _store.CopyTo(_next, _buffer.AsSpan(0, Math.Min(BlockSize, _end - _next)));
                    if (_len == 0) return false;
                    _next += _len;
                    _pos = 0;
                }

                ref readonly var s = ref _buffer[_pos];
                if (s.Status == ProbeStatus.Pending || s.OffsetMs < _from) continue;
                if (s.OffsetMs >= _to) return false;
                Offset = s.OffsetMs;
                return true;
            }
        }

        public override void Write(IDataRowSink sink) => sink.Hop(_hop, _buffer[_pos]);
    }

    private sealed class EventCursor(ExportSource source, (int Lo, int Hi) range) : Cursor(0)
    {
        private int _i = range.Lo - 1;

        public override bool MoveNext()
        {
            if (++_i >= range.Hi) return false;
            Offset = source.Markers[_i].OffsetMs;
            return true;
        }

        public override void Write(IDataRowSink sink) => sink.Event(source.Markers[_i]);
    }
}

/// <summary>Destinataire des lignes fusionnées (CSV ou onglet « Données » du rapport).</summary>
internal interface IDataRowSink
{
    void Ping(in ProbeResult r);
    void Hop(int hop, in HopSample s);
    void Event(SessionMarker m);
}

/// <summary>Valeurs d'une ligne de données (§V2.3.1), avant mise en forme : communes au CSV et au rapport Excel (lot 21).</summary>
internal struct DataRow
{
    public int OffsetMs;
    public string Type;
    public int? Hop;
    public string? Ip;
    public string? Name;
    public long? Sequence;
    public string? Status;
    public int? RttMs;
    public string? Category;
    public string? Profile;
    public string? Event;
    /// <summary>Colonne finale <c>origine</c> (lot 31) : test, chemin, poste, coupure.</summary>
    public string? Origin;
}

/// <summary>Calcul des valeurs des colonnes d'une ligne (§V2.3.1) : nom de la destination, répondant, profil, libellés.</summary>
internal sealed class DataRowBuilder
{
    internal static readonly string[] Columns =
        ["horodatage", "decalage_ms", "type", "saut", "ip", "nom", "sequence", "statut", "rtt_ms", "categorie", "profil", "evenement",
         ExportNames.OriginColumn];

    private static readonly string TestOrigin = ExportNames.Origin(ExportOrigin.Test);
    private static readonly string PathOrigin = ExportNames.Origin(ExportOrigin.Path);

    private readonly ExportSource _source;
    private readonly TimeZoneInfo _zone;
    private readonly ISignalClassifier _classifier;
    private readonly string _targetIp;
    private readonly string? _targetName;
    private readonly Dictionary<int, PathHop> _hops;
    private readonly Dictionary<IPAddress, string> _profiles = [];
    private readonly HostEventIndex _host;

    public DataRowBuilder(ExportSource source, TimeZoneInfo zone, ISignalClassifier classifier)
    {
        _source = source;
        _host = source.Host is null ? HostEventIndex.Empty : new HostEventIndex(source.Host);
        _zone = zone;
        _classifier = classifier;
        _targetIp = source.Info.TargetAddress.ToString();
        _hops = source.Path?.Hops.ToDictionary(h => h.Number) ?? [];
        _targetName = TargetName(source);
    }

    /// <summary>Nom saisi, ou DNS inverse de la destination si la saisie est une adresse.</summary>
    private static string? TargetName(ExportSource source)
    {
        var dest = source.Info.Destination?.Trim();
        if (!string.IsNullOrEmpty(dest) && !IPAddress.TryParse(dest, out _)) return dest;
        if (source.Path is null) return null;
        foreach (var hop in source.Path.Hops)
        {
            foreach (var r in hop.Responders)
            {
                if (r.Address.Equals(source.Info.TargetAddress) && !string.IsNullOrEmpty(r.HostName)) return r.HostName;
            }
        }

        return null;
    }

    /// <summary>Horodatage d'un décalage dans le fuseau de l'export.</summary>
    public DateTimeOffset Time(int offsetMs) => TimeZoneInfo.ConvertTime(_source.Info.StartedAt.AddMilliseconds(offsetMs), _zone);

    public DataRow Ping(in ProbeResult r)
    {
        var profile = _source.Info.Profile;
        return new DataRow
        {
            OffsetMs = r.OffsetMs,
            Type = "ping",
            Ip = _targetIp,
            Name = _targetName,
            Sequence = r.Sequence,
            Status = Status(r.Status),
            RttMs = r.IsSuccess ? r.RttMs : null,
            Category = Category(_classifier.Classify(r, profile)),
            Profile = profile.DisplayName,
            Origin = TestOrigin,
        };
    }

    public DataRow Hop(int hop, in HopSample s)
    {
        _hops.TryGetValue(hop, out var info);
        HopResponder? responder = info is not null && s.ResponderIndex != HopSample.NoResponder && s.ResponderIndex < info.Responders.Count
            ? info.Responders[s.ResponderIndex]
            : null;
        var silent = s.Level == SignalLevel.Silent;
        return new DataRow
        {
            OffsetMs = s.OffsetMs,
            Type = "saut",
            Hop = hop,
            Ip = responder?.Address.ToString(),
            Name = responder?.HostName,
            Sequence = s.Round,
            Status = silent ? "muet" : Status(s.Status),
            RttMs = s.IsSuccess ? s.RttMs : null,
            Category = silent ? null : Category(s.Level),
            Profile = silent ? null : responder is not null ? Profile(responder.Address) : info?.Profile.DisplayName,
            Origin = PathOrigin,
        };
    }

    public DataRow Event(SessionMarker m) => new()
    {
        OffsetMs = m.OffsetMs,
        Type = "evenement",
        Hop = m.PathChange?.Hop,
        Ip = m.PathChange?.Current?.ToString(),
        Event = _host.Label(m),
        Origin = ExportOrigins.Name(m),
    };

    private string Profile(IPAddress address)
    {
        if (!_profiles.TryGetValue(address, out var name))
        {
            name = _classifier.SelectProfile(address).DisplayName;
            _profiles[address] = name;
        }

        return name;
    }

    internal static string Status(ProbeStatus status) => status switch
    {
        ProbeStatus.Success => "ok",
        ProbeStatus.Timeout => "timeout",
        ProbeStatus.Unreachable => "injoignable",
        ProbeStatus.NetworkUnavailable => "reseau_indisponible",
        _ => "erreur",
    };

    internal static string? Category(SignalLevel level) => level switch
    {
        SignalLevel.Good => "bon",
        SignalLevel.Medium => "moyen",
        SignalLevel.Bad => "mauvais",
        SignalLevel.Lost => "perdu",
        _ => null,
    };
}

/// <summary>Mise en forme d'une ligne CSV (§V2.3.1) : colonnes, formats FR / international, échappement RFC 4180.</summary>
internal sealed class CsvRowFormatter
{
    internal static readonly string[] Columns = DataRowBuilder.Columns;

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private readonly CsvFormat _format;
    private readonly char _sep;
    private readonly DataRowBuilder _rows;

    public CsvRowFormatter(ExportSource source, CsvFormat format, TimeZoneInfo zone, ISignalClassifier classifier)
    {
        _format = format;
        _sep = format == CsvFormat.FrenchExcel ? ';' : ',';
        _rows = new DataRowBuilder(source, zone, classifier);
    }

    public string Header() => string.Join(_sep, Columns);

    public void Ping(StringBuilder sb, in ProbeResult r) => Write(sb, _rows.Ping(r));

    public void Hop(StringBuilder sb, int hop, in HopSample s) => Write(sb, _rows.Hop(hop, s));

    public void Event(StringBuilder sb, SessionMarker m) => Write(sb, _rows.Event(m));

    private void Write(StringBuilder sb, in DataRow row)
    {
        var t = _rows.Time(row.OffsetMs);
        sb.Append(_format == CsvFormat.FrenchExcel
            ? t.ToString("dd/MM/yyyy HH:mm:ss,fff", Inv)
            : t.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", Inv));
        sb.Append(_sep);
        Int(sb, row.OffsetMs);
        Field(sb, row.Type);
        Int(sb, row.Hop);
        Field(sb, row.Ip);
        Field(sb, row.Name);
        Int(sb, row.Sequence);
        Field(sb, row.Status);
        Int(sb, row.RttMs);
        Field(sb, row.Category);
        Field(sb, row.Profile);
        Field(sb, row.Event);
        Escape(sb, row.Origin, _sep);
    }

    private void Int(StringBuilder sb, long? value)
    {
        if (value is { } v) sb.Append(v.ToString(Inv));
        sb.Append(_sep);
    }

    private void Field(StringBuilder sb, string? value)
    {
        Escape(sb, value, _sep);
        sb.Append(_sep);
    }

    /// <summary>RFC 4180 : guillemets si séparateur, guillemet, CR ou LF ; guillemets internes doublés.</summary>
    internal static void Escape(StringBuilder sb, string? value, char sep)
    {
        if (string.IsNullOrEmpty(value)) return;
        if (value.AsSpan().IndexOfAny(sep, '"', '\r') < 0 && !value.Contains('\n'))
        {
            sb.Append(value);
            return;
        }

        sb.Append('"');
        foreach (var c in value)
        {
            if (c == '"') sb.Append('"');
            sb.Append(c);
        }

        sb.Append('"');
    }

    internal static string Status(ProbeStatus status) => DataRowBuilder.Status(status);

    internal static string? Category(SignalLevel level) => DataRowBuilder.Category(level);
}

/// <summary>Une ligne CSV par appel, dans un tampon vidé à chaque ligne.</summary>
internal sealed class CsvLineSink(CsvRowFormatter fmt, StringBuilder sb) : IDataRowSink
{
    public void Ping(in ProbeResult r)
    {
        sb.Clear();
        fmt.Ping(sb, r);
    }

    public void Hop(int hop, in HopSample s)
    {
        sb.Clear();
        fmt.Hop(sb, hop, s);
    }

    public void Event(SessionMarker m)
    {
        sb.Clear();
        fmt.Event(sb, m);
    }
}

/// <summary>Traduction des exceptions d'export en <see cref="ExportError"/> (CSV et rapport Excel).</summary>
internal static class ExportFailures
{
    public static ExportResult From(Exception ex) => ex switch
    {
        OperationCanceledException => new ExportResult(ExportError.Cancelled, [], 0),
        UnauthorizedAccessException => Failure(ExportError.AccessDenied, ex),
        IOException io when IsDiskFull(io) => Failure(ExportError.DiskFull, ex),
        IOException => Failure(ExportError.IoError, ex),
        _ => Failure(ExportError.Unexpected, ex),
    };

    private static ExportResult Failure(ExportError error, Exception ex)
    {
        Trace.TraceError("PacketWatch export : {0}", ex);
        return new ExportResult(error, [], 0, ex.ToString());
    }

    /// <summary>ERROR_DISK_FULL (112), ERROR_HANDLE_DISK_FULL (39) sous Windows ; ENOSPC (28) sous Linux.</summary>
    private static bool IsDiskFull(IOException ex)
    {
        if (!OperatingSystem.IsWindows()) return ex.HResult == 28;
        var code = ex.HResult & 0xFFFF;
        return code is 112 or 39;
    }
}

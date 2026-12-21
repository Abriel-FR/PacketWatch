using System.Globalization;
using System.Net;
using System.Xml.Linq;
using Microsoft.Extensions.Time.Testing;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Export;
using PacketWatch.Core.Host;
using PacketWatch.Core.Multi;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;
using PacketWatch.Core.Tests.Export.Xlsx;

namespace PacketWatch.Core.Tests.Lot31;

/// <summary>Lot 31 : jeux d'essai des exports (test avec relevé du poste, multi-cibles) et lecture des onglets.</summary>
internal static class Lot31Fixtures
{
    public static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("T+1", TimeSpan.FromHours(1), "T+1", "T+1");
    public static readonly DateTimeOffset Start = new(2026, 10, 25, 8, 15, 32, TimeSpan.FromHours(1));
    public static readonly IPAddress Target = IPAddress.Parse("8.8.8.8");
    public const int Interval = 200;

    public static DateTime Local(int offsetMs) => TimeZoneInfo.ConvertTime(Start.AddMilliseconds(offsetMs), Zone).DateTime;

    public static string Clock(int offsetMs) => Local(offsetMs).ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    public static RouteInfo Route { get; } = new(IPAddress.Parse("192.168.1.50"), "Ethernet", "Realtek PCIe GbE", InterfaceKind.Ethernet);

    public static SourceInterface Card { get; } = new("{ETH-1}", 13, "Ethernet", "Realtek PCIe GbE", InterfaceKind.Ethernet,
        [IPAddress.Parse("192.168.1.50")]);

    public static HostSnapshot Snapshot(int offsetMs, AdapterCounters counters, bool up = true, InterfaceKind kind = InterfaceKind.Ethernet,
                                        HostWifiState? wifi = null, string? mac = "68:A3:78:11:22:33") =>
        new(Start.AddMilliseconds(offsetMs), "{ETH-1}", kind == InterfaceKind.WiFi ? "Wi-Fi" : "Ethernet", kind, up,
            up ? 1_000_000_000 : null,
            up ? [IPAddress.Parse("192.168.1.50")] : [],
            up ? [IPAddress.Parse("192.168.1.254")] : [],
            up ? [IPAddress.Parse("192.168.1.254")] : [],
            up ? IPAddress.Parse("192.168.1.254") : null,
            up ? mac : null, up && mac is not null ? "Freebox SAS" : null, false, wifi, counters);

    // ------------------------------------------------------------------ Test avec relevé du poste

    /// <summary>
    /// Test de 112 pings : 50 bons, lien coupé (marquage levé sans durée, version complétée « (2 s) »), 6 pertes, lien rétabli,
    /// 56 bons ; DNS changés 10 s avant le démarrage (sans impact) ; série de 6 pertes liée, cause probable « lien réseau ».
    /// </summary>
    public sealed class TestFixture
    {
        public readonly ResultStore Results = new();
        public readonly List<SessionMarker> Markers = [];
        public HostEvent LinkDownRaised = null!;
        public HostEvent LinkDown = null!;
        public HostEvent LinkUp = null!;
        public HostEvent DnsBefore = null!;
        public HostExportSnapshot? Host;
        public SourceInterface? CardUsed = Card;
        public string? MachineName;

        public int Next => Results.Count == 0 ? 0 : Results[Results.Count - 1].OffsetMs + Interval;

        public TestFixture Ping(ushort rtt, ProbeStatus status = ProbeStatus.Success)
        {
            var seq = Results.Count;
            var t = Next;
            Results.Append(new ProbeResult(seq, t, 0, ProbeStatus.Pending));
            Results.Complete(new ProbeResult(seq, t, status == ProbeStatus.Success ? rtt : (ushort)0, status));
            return this;
        }

        public static TestFixture Sample()
        {
            var f = new TestFixture();
            for (var i = 0; i < 50; i++) f.Ping((ushort)(10 + i % 3 * 2));   // 10, 12, 14 : gigue 2 ou 4
            var downAt = f.Next;
            f.LinkDownRaised = new HostEvent(Start.AddMilliseconds(downAt), HostEventKind.LinkDown, "{ETH-1}", "1 Gb/s");
            f.LinkDown = f.LinkDownRaised with { Duration = TimeSpan.FromSeconds(2) };
            f.Markers.Add(new SessionMarker(f.Results.Count, downAt, MarkerKind.HostEvent, HostEvent: f.LinkDownRaised));
            for (var i = 0; i < 6; i++) f.Ping(0, ProbeStatus.Timeout);
            var upAt = f.Next;
            f.LinkUp = new HostEvent(Start.AddMilliseconds(upAt), HostEventKind.LinkUp, "{ETH-1}", null, "1 Gb/s")
            {
                Duration = TimeSpan.FromSeconds(2),
            };
            f.Markers.Add(new SessionMarker(f.Results.Count, upAt, MarkerKind.HostEvent, HostEvent: f.LinkUp));
            for (var i = 0; i < 56; i++) f.Ping(12);
            f.DnsBefore = new HostEvent(Start.AddSeconds(-10), HostEventKind.DnsChanged, "{ETH-1}", "1.1.1.1", "192.168.1.254");

            var series = new LossSeries(50, 6, downAt, f.LinkDown);
            var correlation = new HostCorrelation([series], [new HostEventImpact(f.LinkDown, 6), new HostEventImpact(f.LinkUp, 0)],
                HostEventCategory.Link);
            f.Host = new HostExportSnapshot(
                Snapshot(0, new AdapterCounters(10, 0, 3, null)),
                Snapshot(f.Next, new AdapterCounters(15, 0, 5, null)),
                [f.DnsBefore, f.LinkDown, f.LinkUp],
                correlation);
            return f;
        }

        public ExportSource Build(SessionState state = SessionState.Stopped)
        {
            var info = new SessionInfo("dns.google", Target, ThresholdProfile.Internet, Start, Route) { SourceInterface = CardUsed };
            return new ExportSource(info, Results, Results.Count, Markers.ToArray(), null, new Dictionary<int, PacketWatch.Core.NetworkPath.IHopSampleStore>(),
                0, Next, StatisticsSnapshot.Empty)
            {
                State = state,
                Stability = StabilityState.MajorInstability,
                Options = new SessionOptions("dns.google")
                {
                    Probe = new ProbeOptions { IntervalMs = Interval, TimeoutMs = 1000 },
                    Path = new PacketWatch.Core.NetworkPath.PathOptions { Enabled = false },
                },
                Host = Host,
                MachineName = MachineName,
            };
        }
    }

    // ------------------------------------------------------------------ Multi-cibles

    /// <summary>
    /// Multi-cibles de 130 tours vers 8.8.8.8 : passerelle · DNS, opérateur, Internet, cible ajoutée au tour 70 (10.0.0.50),
    /// destination ; pause au tour 60 (8 s), lien coupé (poste) au tour 100 ; l'opérateur et la destination perdent aux tours
    /// 90 à 99 → « accès opérateur ».
    /// </summary>
    public sealed class MultiFixture
    {
        public const int Rounds = 130;
        public const int AddedAt = 70;
        public const int PauseRound = 60;
        public const int PauseMs = 8_000;
        public const int HostRound = 100;

        public readonly Dictionary<string, ResultStore> Stores = [];
        public readonly List<SessionMarker> Markers = [];
        public readonly List<LaneSnapshot> Lanes = [];
        public HostExportSnapshot? Host;
        public HostEvent LinkDown = null!;
        public LocalizationVerdict Verdict = new(LocalizationZone.OperatorAccess, "op", 7.5, false);
        public SourceInterface? CardUsed { get; set; }

        public static int OffsetOf(int round) => round * Interval + (round >= PauseRound ? PauseMs : 0);

        public static MultiFixture Sample()
        {
            var f = new MultiFixture();
            (string Id, LaneRole Role, string Label, string Ip, int First)[] lanes =
            [
                ("gw", LaneRole.Gateway, "Passerelle · DNS", "192.168.1.254", 0),
                ("c1", LaneRole.Custom, "10.0.0.50", "10.0.0.50", AddedAt),
                ("op", LaneRole.Operator, "Opérateur", "80.10.20.1", 0),
                ("net", LaneRole.Internet, "Internet", "1.1.1.1", 0),
                ("dst", LaneRole.Destination, "8.8.8.8", "8.8.8.8", 0),
            ];
            foreach (var (id, role, label, ip, first) in lanes)
            {
                var store = new ResultStore();
                for (var r = 0; r < Rounds; r++)
                {
                    if (r < first)
                    {
                        store.Append(new ProbeResult(r, -1, 0, ProbeStatus.Pending));
                        continue;
                    }

                    var t = OffsetOf(r);
                    var lost = r is >= 90 and < 100 && (id == "op" || id == "net" || id == "dst");
                    var rtt = (ushort)(id switch { "gw" => 2, "c1" => 3, "op" => 8, "net" => 11, _ => 12 } + (r == 20 && id == "dst" ? 140 : 0));
                    store.Append(new ProbeResult(r, t, 0, ProbeStatus.Pending));
                    store.Complete(new ProbeResult(r, t, lost ? (ushort)0 : rtt, lost ? ProbeStatus.Timeout : ProbeStatus.Success));
                }

                f.Stores[id] = store;
                var sent = Rounds - first;
                var lostCount = id is "op" or "net" or "dst" ? 10 : 0;
                var stats = new StatisticsSnapshot(sent, sent - lostCount, lostCount, 2, 8.5, 152, lostCount, lostCount > 0 ? OffsetOf(90) : null, 1.2);
                var def = new LaneDefinition(id, role, label, ip) { MergedWithDns = id == "gw" };
                f.Lanes.Add(new LaneSnapshot(def, IPAddress.Parse(ip), first, stats, lostCount > 0 ? 7.5 : 0,
                    role == LaneRole.Destination ? null : lostCount > 0 ? 100 : 0, role == LaneRole.Destination ? null : lostCount > 0 ? 100 : 0));
            }

            f.Markers.Add(new SessionMarker(PauseRound, OffsetOf(PauseRound) - PauseMs + 10, MarkerKind.Paused));
            f.Markers.Add(new SessionMarker(PauseRound, OffsetOf(PauseRound) - 10, MarkerKind.Resumed));
            var raised = new HostEvent(Start.AddMilliseconds(OffsetOf(HostRound) - 50), HostEventKind.LinkDown, "{ETH-1}", "1 Gb/s");
            f.LinkDown = raised with { Duration = TimeSpan.FromSeconds(3) };
            f.Markers.Add(new SessionMarker(HostRound, OffsetOf(HostRound) - 50, MarkerKind.HostEvent, HostEvent: raised));
            f.Host = new HostExportSnapshot(Snapshot(0, new AdapterCounters(0, 0, 0, 0)), Snapshot(OffsetOf(Rounds), new AdapterCounters(0, 0, 0, 0)),
                [f.LinkDown], new HostCorrelation([], [new HostEventImpact(f.LinkDown, 0)], null));
            return f;
        }

        public MultiExportSource Build(SessionState state = SessionState.Stopped)
        {
            var info = new SessionInfo("8.8.8.8", Target, ThresholdProfile.Internet, Start, Route) { SourceInterface = CardUsed };
            var snapshot = new MultiSnapshot(Rounds, Lanes.ToArray(), Verdict);
            return new MultiExportSource(info, snapshot, Stores.ToDictionary(p => p.Key, p => (IResultStore)p.Value), Rounds,
                Markers.ToArray(), OffsetOf(Rounds))
            {
                State = state,
                Options = new MultiTargetOptions("8.8.8.8") { Probe = new ProbeOptions { IntervalMs = Interval, TimeoutMs = 1000 } },
                Host = Host,
            };
        }
    }

    // ------------------------------------------------------------------ Exporteurs

    public static XlsxReportExporter TestExporter(int maxDataRows = XlsxReportExporter.MaxDataRows) =>
        new(new CsvExporter(Zone, SignalClassifier.Instance, TimeProvider.System), StabilityThresholds.Default,
            new FakeTimeProvider(Start.AddHours(1)), "9.9.9", "TEST-PC", maxDataRows);

    public static CsvExporter Csv(int maxRowsPerFile = CsvExporter.MaxDataRowsPerFile) =>
        new(Zone, SignalClassifier.Instance, TimeProvider.System, maxRowsPerFile);

    public static XlsxMultiReportExporter MultiExporter(int maxDataRows = XlsxMultiReportExporter.MaxDataRows,
                                                        int maxRowsPerFile = XlsxMultiReportExporter.MaxDataRows, TimeProvider? time = null) =>
        new(Zone, SignalClassifier.Instance, StabilityThresholds.Default, time ?? new FakeTimeProvider(Start.AddHours(1)), "9.9.9", "TEST-PC",
            maxDataRows, maxRowsPerFile);
}

/// <summary>Lecture d'un onglet par cellule (même lecteur que les tests du lot 20).</summary>
internal sealed class SheetView
{
    private static readonly XNamespace Main = XlsxTestReader.Main;

    public SheetView(XlsxTestReader reader, string name)
    {
        var index = reader.Sheets().ToList().FindIndex(s => s.Name == name) + 1;
        if (index == 0) throw new Xunit.Sdk.XunitException($"Onglet « {name} » absent.");
        Cells = reader.Cells(index);
        Xml = reader.Sheet(index);
    }

    public Dictionary<string, XlsxTestReader.Cell> Cells { get; }
    public XDocument Xml { get; }

    public XlsxTestReader.Cell? this[string col, int row] => Cells.GetValueOrDefault(col + row.ToString(CultureInfo.InvariantCulture));

    public string? Text(string col, int row) => this[col, row]?.Value;

    public int Row(string text, string col = "A", bool prefix = false, int after = 0)
    {
        foreach (var c in Cells.Values.Where(c => RowOf(c.Ref) > after).OrderBy(c => RowOf(c.Ref)))
        {
            if (ColOf(c.Ref) != col || c.Value is null) continue;
            if (prefix ? c.Value.StartsWith(text, StringComparison.Ordinal) : c.Value == text) return RowOf(c.Ref);
        }

        throw new Xunit.Sdk.XunitException($"« {text} » absent de la colonne {col}.");
    }

    public bool Contains(string text) => Cells.Values.Any(c => c.Value is not null && c.Value.Contains(text, StringComparison.Ordinal));

    public IEnumerable<XlsxTestReader.Cell> RowCells(int row) =>
        Cells.Values.Where(c => RowOf(c.Ref) == row).OrderBy(c => ColumnIndex(ColOf(c.Ref)));

    public IReadOnlyList<string> Merges() =>
        Xml.Root!.Element(Main + "mergeCells")?.Elements(Main + "mergeCell").Select(e => (string)e.Attribute("ref")!).ToList() ?? [];

    public int MaxRow => Cells.Values.Select(c => RowOf(c.Ref)).DefaultIfEmpty(0).Max();

    public static int RowOf(string cellRef) => int.Parse(cellRef.AsSpan(cellRef.IndexOfAny("0123456789".ToCharArray())), CultureInfo.InvariantCulture);

    public static string ColOf(string cellRef) => cellRef[..cellRef.IndexOfAny("0123456789".ToCharArray())];

    public static int ColumnIndex(string letters) => letters.Aggregate(0, (n, ch) => n * 26 + (ch - 'A' + 1));

    public static string ColumnName(int index)
    {
        var s = "";
        while (index > 0)
        {
            var m = (index - 1) % 26;
            s = (char)('A' + m) + s;
            index = (index - 1) / 26;
        }

        return s;
    }

    public static DateTime Serial(string value) => DateTime.FromOADate(double.Parse(value, CultureInfo.InvariantCulture));
}

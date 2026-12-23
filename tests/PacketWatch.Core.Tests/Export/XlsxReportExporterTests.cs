using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using System.Xml.Linq;
using Microsoft.Extensions.Time.Testing;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Discovery;
using PacketWatch.Core.Export;
using PacketWatch.Core.Export.Xlsx;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;
using PacketWatch.Core.Tests.Export.Xlsx;
using PacketWatch.Core.Wifi;

namespace PacketWatch.Core.Tests.Export;

public sealed class XlsxReportExporterTests : IDisposable
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("T+1", TimeSpan.FromHours(1), "T+1", "T+1");
    private static readonly DateTimeOffset Start = new(2026, 10, 25, 8, 15, 32, TimeSpan.FromHours(1));
    private static readonly IPAddress Target = IPAddress.Parse("8.8.8.8");
    private static readonly XNamespace Main = XlsxTestReader.Main;
    private const int Interval = 200;

    private readonly string _dir = Directory.CreateTempSubdirectory("pw-report-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    // ------------------------------------------------------------------ Faux test, faux chemin, fausses cibles / faux Wi-Fi

    private sealed class Fake
    {
        public readonly ResultStore Results = new();
        public readonly List<SessionMarker> Markers = [];
        public readonly Dictionary<int, HopSampleStore> Stores = [];
        public readonly List<PathHop> Hops = [];
        public List<PathFinding> Findings = [];
        public int Rounds;
        public bool WithPath = true;
        public NearbySnapshot? Nearby;
        public SessionState State = SessionState.Stopped;
        public StabilityState Stability = StabilityState.Stable;

        public int Next => Results.Count == 0 ? 0 : Results[Results.Count - 1].OffsetMs + Interval;

        public Fake Pings(int count, ushort rtt = 12, ProbeStatus status = ProbeStatus.Success)
        {
            for (var i = 0; i < count; i++) Ping(rtt, status);
            return this;
        }

        public Fake Ping(ushort rtt, ProbeStatus status = ProbeStatus.Success, int? offset = null)
        {
            var seq = Results.Count;
            var t = offset ?? Next;
            Results.Append(new ProbeResult(seq, t, 0, ProbeStatus.Pending));
            if (status != ProbeStatus.Pending) Results.Complete(new ProbeResult(seq, t, rtt, status));
            return this;
        }

        public Fake Marker(MarkerKind kind, int offset, RouteInfo? route = null, PathChange? change = null)
        {
            Markers.Add(new SessionMarker(Results.Count, offset, kind, route, change));
            return this;
        }

        public Fake Hop(PathHop hop)
        {
            Hops.Add(hop);
            Stores[hop.Number] = new HopSampleStore(0);
            return this;
        }

        public Fake Sample(int hop, int round, int offset, ushort rtt, ProbeStatus status, SignalLevel level, byte responder = 0)
        {
            Stores[hop].Append(new HopSample(round, offset, rtt, status, level, status == ProbeStatus.Success ? responder : HopSample.NoResponder));
            Rounds = Math.Max(Rounds, round + 1);
            return this;
        }

        public ExportSource Build()
        {
            var route = new RouteInfo(IPAddress.Parse("192.168.1.25"), "Wi-Fi", "Intel Wi-Fi 6 AX201", InterfaceKind.WiFi);
            var info = new SessionInfo("dns.google", Target, ThresholdProfile.Internet, Start, route);
            var path = WithPath ? new PathSnapshot(PathState.Tracking, Target, Hops.ToArray(), Rounds, true, 2_000, 30_000, Findings)
            {
                Rediscoveries = 4,
            } : null;
            var stores = WithPath ? Stores.ToDictionary(p => p.Key, p => (IHopSampleStore)p.Value) : [];
            var end = Math.Max(Next, Markers.Count > 0 ? Markers[^1].OffsetMs : 0);
            return new ExportSource(info, Results, Results.Count, Markers.ToArray(), path, stores, WithPath ? Rounds : 0, end,
                StatisticsSnapshot.Empty)
            {
                State = State,
                Stability = Stability,
                Options = new SessionOptions("dns.google") { Probe = new ProbeOptions { IntervalMs = Interval, TimeoutMs = 1000 } },
                Nearby = Nearby,
            };
        }
    }

    private static PathHop HopOf(int number, string? address, string? name = null, string? vendor = null, HopRole role = HopRole.None,
                                 bool silent = false, double recentLoss = 0, StatisticsSnapshot? stats = null, params string[] more)
    {
        var responders = new List<HopResponder>();
        if (address is not null) responders.Add(new HopResponder(IPAddress.Parse(address), name, vendor, 100, 9));
        foreach (var m in more) responders.Add(new HopResponder(IPAddress.Parse(m), null, null, 50, 8));
        var profile = address is null ? ThresholdProfile.Internet : SignalClassifier.Instance.SelectProfile(IPAddress.Parse(address));
        return new PathHop(number, responders, silent ? null : responders.FirstOrDefault(), role, profile, silent, more.Length > 0,
            stats ?? new StatisticsSnapshot(10, 9, 1, 2, 3.5, 6, 1, 400), recentLoss);
    }

    /// <summary>Test complet : 130 pings (pertes, latences), pause, coupure réseau, changement de chemin, 3 sauts, cibles et Wi-Fi.</summary>
    private static Fake Sample()
    {
        var f = new Fake();
        f.Pings(10).Ping(80).Ping(200).Pings(3, 0, ProbeStatus.Timeout).Pings(55);   // séquences 0-69
        f.Marker(MarkerKind.Paused, f.Next + 50).Marker(MarkerKind.Resumed, f.Next + 12_050);
        for (var i = 0; i < 20; i++) f.Ping(15, ProbeStatus.Success, f.Next + (i == 0 ? 12_000 : 0));
        f.Marker(MarkerKind.NetworkLost, f.Next);
        f.Pings(6, 0, ProbeStatus.NetworkUnavailable);
        var route = new RouteInfo(IPAddress.Parse("192.168.1.25"), "Wi-Fi", null, InterfaceKind.WiFi);
        f.Marker(MarkerKind.NetworkRestored, f.Next, route);
        f.Marker(MarkerKind.PathChanged, f.Next + 1,
            change: new PathChange(2, IPAddress.Parse("198.51.100.42"), IPAddress.Parse("198.51.100.77")));
        f.Pings(10);

        f.Hop(HopOf(1, "192.168.1.254", "box.lan", "Freebox SAS", HopRole.Gateway))
         .Hop(HopOf(2, "198.51.100.77", null, null, HopRole.None, false, 12.5, null, "198.51.100.42"))
         .Hop(HopOf(3, null, silent: true, stats: new StatisticsSnapshot(0, 0, 0, null, null, null, 0, null)))
         .Hop(HopOf(4, "8.8.8.8", "dns.google", role: HopRole.Destination));
        for (var r = 0; r < 5; r++)
        {
            var t = r * 1000 + 4;
            f.Sample(1, r, t, 2, ProbeStatus.Success, SignalLevel.Good)
             .Sample(2, r, t, r == 3 ? (ushort)0 : (ushort)9, r == 3 ? ProbeStatus.Timeout : ProbeStatus.Success, r == 3 ? SignalLevel.Lost : SignalLevel.Good)
             .Sample(3, r, t, 0, ProbeStatus.Timeout, SignalLevel.Silent)
             .Sample(4, r, t, 12, ProbeStatus.Success, SignalLevel.Good);
        }

        f.Findings = [new PathFinding(PathFindingKind.NotPropagated, 2, 12.5, 0)];
        f.Nearby = new NearbySnapshot(Targets(), Wifi());
        return f;
    }

    private static NearbyTargetsSnapshot Targets() => new(Start.AddSeconds(10),
        new RouteInfo(IPAddress.Parse("192.168.1.25"), "Wi-Fi", null, InterfaceKind.WiFi),
        [
            new NearbyTarget(IPAddress.Parse("192.168.1.254"), TargetRoles.Gateway | TargetRoles.Dns, "box.lan",
                PhysicalAddress.Parse("F4-CA-E5-11-22-33"), new MacVendor("Freebox SAS", false), TimeSpan.FromSeconds(8), ThresholdProfile.Lan),
            new NearbyTarget(IPAddress.Parse("192.168.1.20"), TargetRoles.Neighbor, null,
                PhysicalAddress.Parse("06-11-22-33-44-55"), new MacVendor(null, true), TimeSpan.FromMinutes(3), ThresholdProfile.Lan),
            new NearbyTarget(IPAddress.Parse("1.1.1.1"), TargetRoles.InternetLandmark, "one.one.one.one", null, MacVendor.Unknown, null,
                ThresholdProfile.Internet),
        ]);

    private static WifiScanResult Wifi()
    {
        WifiNetwork Net(string ssid, string bssid, int rssi, int channel, int freq, WifiSecurity sec, bool connected) =>
            new(ssid, PhysicalAddress.Parse(bssid), rssi, WifiBand.Band2_4GHz, freq, channel,
                new WifiElementInfo(sec, 20, WifiStandard.WiFi4, 2, 144.4, new WpsDeviceInfo("TP-Link", "Archer C6", "2.0", null)),
                new MacVendor("TP-Link", false), connected, "Wi-Fi");
        var networks = new[]
        {
            Net("Maison", "F4CAE5112233", -48, 6, 2437, WifiSecurity.Wpa2, true),
            Net("Voisin", "286FB9AABBCC", -72, 6, 2437, WifiSecurity.Wpa2Wpa3, false),
            Net("Cafe-Libre", "001A2B000001", -85, 11, 2462, WifiSecurity.Open, false),
        };
        var channels = WifiChannelAnalyzer.Instance.ComputeOccupancy(networks);
        return new WifiScanResult(WifiAvailability.Available, Start.AddSeconds(10), networks, channels,
            new WifiConnection("Maison", networks[0].Bssid, "Wi-Fi", IPAddress.Parse("192.168.1.254")));
    }

    private static XlsxReportExporter Exporter(int maxDataRows = XlsxReportExporter.MaxDataRows, TimeProvider? time = null) =>
        new(new CsvExporter(Zone, SignalClassifier.Instance, time ?? TimeProvider.System), StabilityThresholds.Default,
            time ?? new FakeTimeProvider(Start.AddHours(1)), "9.9.9", "TEST-PC", maxDataRows);

    private async Task<(ExportResult Result, string Path)> ExportAsync(ExportSource source, ExportOptions? options = null,
        XlsxReportExporter? exporter = null, string name = "rapport.xlsx")
    {
        var path = Path.Combine(_dir, name);
        var result = await (exporter ?? Exporter()).ExportAsync(source, options ?? new ExportOptions(), path, null, CancellationToken.None);
        return (result, path);
    }

    // ------------------------------------------------------------------ Lecture des cellules

    private sealed class SheetView(Dictionary<string, XlsxTestReader.Cell> cells, XDocument xml)
    {
        public Dictionary<string, XlsxTestReader.Cell> Cells { get; } = cells;
        public XDocument Xml { get; } = xml;

        public XlsxTestReader.Cell? this[string col, int row] => Cells.GetValueOrDefault(col + row.ToString(CultureInfo.InvariantCulture));

        public string? Text(string col, int row) => this[col, row]?.Value;

        /// <summary>Première ligne dont la colonne <paramref name="col"/> vaut <paramref name="text"/> (ou commence par).</summary>
        public int Row(string text, string col = "A", bool prefix = false)
        {
            foreach (var c in Cells.Values.OrderBy(c => RowOf(c.Ref)))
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
    }

    private static SheetView Sheet(XlsxTestReader reader, int index) => new(reader.Cells(index), reader.Sheet(index));

    private static int RowOf(string cellRef) => int.Parse(cellRef.AsSpan(cellRef.IndexOfAny("0123456789".ToCharArray())), CultureInfo.InvariantCulture);

    private static string ColOf(string cellRef) => cellRef[..cellRef.IndexOfAny("0123456789".ToCharArray())];

    private static int ColumnIndex(string letters) => letters.Aggregate(0, (n, ch) => n * 26 + (ch - 'A' + 1));

    private static string ColumnName(int index)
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

    private static DateTime Serial(string value) => DateTime.FromOADate(double.Parse(value, CultureInfo.InvariantCulture));

    private static DateTime Local(int offsetMs) => TimeZoneInfo.ConvertTime(Start.AddMilliseconds(offsetMs), Zone).DateTime;

    /// <summary>Lignes de la grille : de la ligne qui suit « Début de ligne » jusqu'à la fin de l'onglet.</summary>
    private static List<int> GridRows(SheetView recap)
    {
        var first = recap.Row("Début de ligne") + 1;
        return recap.Cells.Values.Select(c => RowOf(c.Ref)).Where(r => r >= first).Distinct().Order().ToList();
    }

    // ------------------------------------------------------------------ Onglets

    [Fact]
    public async Task Sheets_are_written_in_order_without_data_by_default()
    {
        var (result, path) = await ExportAsync(Sample().Build());
        Assert.True(result.Success, result.Detail);
        Assert.Equal([path], result.Files);
        using var reader = new XlsxTestReader(path);
        Assert.Equal(["Récap", "Chemin réseau", "Réseaux à proximité"], reader.Sheets().Select(s => s.Name));
        Assert.False(new ExportOptions().IncludeRawData);
        Assert.Equal(ExportFileFormat.Excel, new ExportOptions().FileFormat);
    }

    [Fact]
    public async Task Data_sheet_is_added_last_when_requested()
    {
        var (result, path) = await ExportAsync(Sample().Build(), new ExportOptions { IncludeRawData = true });
        Assert.True(result.Success, result.Detail);
        using var reader = new XlsxTestReader(path);
        Assert.Equal(["Récap", "Chemin réseau", "Réseaux à proximité", "Données"], reader.Sheets().Select(s => s.Name));
    }

    // ------------------------------------------------------------------ Récap

    [Fact]
    public async Task Recap_header_shows_test_identity()
    {
        var (_, path) = await ExportAsync(Sample().Build());
        using var reader = new XlsxTestReader(path);
        var s = Sheet(reader, 1);

        Assert.Equal("PacketWatch — Rapport de test", s.Text("A", 1));
        Assert.Equal((int)XlsxStyle.Title, s["A", 1]!.Style);
        Assert.Equal("Exporté le 25/10/2026 09:15:32 · PacketWatch 9.9.9 · poste TEST-PC", s.Text("A", 2));
        Assert.Equal("dns.google", s.Text("B", s.Row("Destination")));
        Assert.Equal("8.8.8.8", s.Text("B", s.Row("IP cible")));
        Assert.Equal("192.168.1.25", s.Text("B", s.Row("IP source")));
        Assert.Equal("Wi-Fi — Intel Wi-Fi 6 AX201", s.Text("B", s.Row("Interface")));
        Assert.Equal("Internet (bon < 50 ms, mauvais ≥ 150 ms)", s.Text("B", s.Row("Profil")));
        Assert.Equal("200 ms, timeout 1000 ms", s.Text("B", s.Row("Intervalle")));
        Assert.Equal(Local(0), Serial(s.Text("B", s.Row("Début"))!));
        Assert.Equal((int)XlsxStyle.DateTime, s["B", s.Row("Début")]!.Style);
        Assert.Contains("B" + s.Row("Début") + ":K" + s.Row("Début"), s.Merges());
        Assert.Equal("Terminé", s.Text("B", s.Row("État")));
        Assert.Equal("PacketWatch 9.9.9", s.Text("B", s.Row("Version")));
        Assert.Equal("TEST-PC", s.Text("B", s.Row("Poste")));
        Assert.Throws<Xunit.Sdk.XunitException>(() => s.Row("Période exportée"));

        var source = Sample().Build();
        var fin = s.Row("Fin");
        Assert.Equal(Local(source.CapturedOffsetMs), Serial(s.Text("B", fin)!));
        var duree = s.Row("Durée");
        Assert.Equal(source.CapturedOffsetMs / 86_400_000.0, s["B", duree]!.Number, 9);
        Assert.Equal((int)XlsxStyle.Duration, s["B", duree]!.Style);
    }

    [Fact]
    public async Task Recap_metrics_count_the_pings_of_the_test()
    {
        var (_, path) = await ExportAsync(Sample().Build());
        using var reader = new XlsxTestReader(path);
        var s = Sheet(reader, 1);

        // 106 pings : 3 timeouts + 6 réseau indisponible = 9 pertes ; latences 12 (×75), 80, 200, 15 (×20).
        Assert.Equal(106, s["B", s.Row("Paquets envoyés")]!.Number);
        Assert.Equal(97, s["B", s.Row("Réponses")]!.Number);
        Assert.Equal(9, s["B", s.Row("Perdus")]!.Number);
        var loss = s.Row("Taux de perte");
        Assert.Equal(9 / 106.0, s["B", loss]!.Number, 9);
        Assert.Equal((int)XlsxStyle.Percent2, s["B", loss]!.Style);
        Assert.Equal(12, s["B", s.Row("Latence min (ms)")]!.Number);
        Assert.Equal(200, s["B", s.Row("Latence max (ms)")]!.Number);
        var expectedAvg = (12.0 * 75 + 80 + 200 + 15 * 20) / 97;
        Assert.Equal(expectedAvg, s["B", s.Row("Latence moyenne (ms)")]!.Number, 6);

        var worst = s.Row("Pire série de pertes");
        Assert.Equal(6, s["B", worst]!.Number);
        var lostAt = Sample().Build().Markers.Single(m => m.Kind == MarkerKind.NetworkLost).OffsetMs;
        Assert.Equal($"à {Local(lostAt):HH:mm:ss}", s.Text("M", worst));

        var state = s.Row("État", "A");
        var indicator = s.Row("Connexion stable", "B");
        Assert.True(indicator > state);
        Assert.Equal((int)XlsxStyle.GoodText, s["B", indicator]!.Style);
        Assert.True(s.Contains("Fenêtre glissante de 1 min."));
    }

    [Fact]
    public async Task Recap_lists_events_with_their_time()
    {
        var source = Sample().Build();
        var (_, path) = await ExportAsync(source);
        using var reader = new XlsxTestReader(path);
        var s = Sheet(reader, 1);

        var header = s.Row("Heure");
        Assert.Equal("Événement", s.Text("B", header));
        var labels = Enumerable.Range(header + 1, 5).Select(r => s.Text("B", r)).ToList();
        Assert.Equal("Pause de 12 s · reprise à " + Local(source.Markers[1].OffsetMs).ToString("HH:mm:ss", CultureInfo.InvariantCulture), labels[0]);
        Assert.Equal("Réseau perdu", labels[1]);
        Assert.StartsWith("Coupure · 6 pings perdus consécutifs", labels[2]);
        Assert.Equal("Réseau rétabli · 192.168.1.25 · Wi-Fi", labels[3]);
        Assert.Equal("Chemin modifié · saut 2 : 198.51.100.42 → 198.51.100.77", labels[4]);
        Assert.Equal(Local(source.Markers[0].OffsetMs), Serial(s.Text("A", header + 1)!));
        Assert.Equal((int)XlsxStyle.Time, s["A", header + 1]!.Style);
        Assert.DoesNotContain(labels, l => l == "Reprise");   // fusionnée avec la pause
    }

    // ------------------------------------------------------------------ Grille

    [Fact]
    public async Task Grid_has_60_cells_per_row_grouped_by_10_with_row_start_time()
    {
        var f = new Fake { WithPath = false };
        f.Pings(130);
        var (_, path) = await ExportAsync(f.Build());
        using var reader = new XlsxTestReader(path);
        var s = Sheet(reader, 1);

        var rows = GridRows(s);
        Assert.Equal(3, rows.Count);
        Assert.Equal([61, 61, 11], rows.Select(r => s.RowCells(r).Count()));
        Assert.Equal(Local(0), Serial(s.Text("A", rows[0])!));
        Assert.Equal(Local(60 * Interval), Serial(s.Text("A", rows[1])!));
        Assert.Equal(Local(120 * Interval), Serial(s.Text("A", rows[2])!));

        // Cases : B..K, M..V, … (une colonne étroite vide entre deux groupes) ; dernière case en BN.
        var cols = s.RowCells(rows[0]).Skip(1).Select(c => ColOf(c.Ref)).ToList();
        Assert.Equal("B", cols[0]);
        Assert.Equal("K", cols[9]);
        Assert.Equal("M", cols[10]);
        Assert.Equal("BN", cols[^1]);
        Assert.Equal(66, XlsxReportExporter.GridLastColumn);
        Assert.All(new[] { "L", "W", "AH", "AS", "BD" }, c => Assert.Null(s[c, rows[0]]));
        Assert.All(s.RowCells(rows[0]).Skip(1), c =>
        {
            Assert.Equal("|", c.Value);
            Assert.Equal((int)XlsxStyle.Good, c.Style);
        });
        Assert.Equal(["+0 s", "+2 s", "+4 s", "+6 s", "+8 s", "+10 s"],
            s.RowCells(s.Row("Début de ligne")).Skip(1).Select(c => c.Value));
    }

    [Fact]
    public async Task English_report_has_no_french_text_left()
    {
        using var _ = Lang.Scope(UiLanguage.English);
        var (result, path) = await ExportAsync(Sample().Build());
        Assert.True(result.Success, result.Detail);
        using var reader = new XlsxTestReader(path);

        Assert.Equal("Summary", reader.Sheets()[0].Name);
        for (var i = 1; i <= reader.Sheets().Count; i++)
        {
            Assert.DoesNotMatch("[éèêëàâçùûôîÉÀÊ]| : | %", reader.Sheets()[i - 1].Name);
            Assert.All(reader.Cells(i).Values.Where(c => c.Value is not null),
                c => Assert.DoesNotMatch("[éèêëàâçùûôîÉÀÊ]| : | %", c.Value!));
        }
    }

    [Fact]
    public async Task Grid_cells_use_the_symbol_and_style_of_each_category()
    {
        var f = new Fake { WithPath = false };
        f.Ping(12).Ping(80).Ping(200).Ping(0, ProbeStatus.Timeout);
        var (_, path) = await ExportAsync(f.Build());
        using var reader = new XlsxTestReader(path);
        var s = Sheet(reader, 1);
        var row = GridRows(s)[0];

        Assert.Equal(("|", (int)XlsxStyle.Good), (s.Text("B", row), s["B", row]!.Style));
        Assert.Equal(("|", (int)XlsxStyle.Medium), (s.Text("C", row), s["C", row]!.Style));
        Assert.Equal(("|", (int)XlsxStyle.Bad), (s.Text("D", row), s["D", row]!.Style));
        Assert.Equal(("|", (int)XlsxStyle.Lost), (s.Text("E", row), s["E", row]!.Style));
    }

    [Fact]
    public async Task Grid_rows_are_cut_at_markers_and_show_pauses_and_outages()
    {
        var source = Sample().Build();
        var (_, path) = await ExportAsync(source);
        using var reader = new XlsxTestReader(path);
        var s = Sheet(reader, 1);
        var rows = GridRows(s);

        // 60 + 10 pings, pause (fusionnée avec la reprise), 20 pings, réseau perdu, 6 pertes, réseau rétabli, chemin modifié, 10 pings.
        Assert.Equal(9, rows.Count);
        int[] cells = [61, 11, -1, 21, -1, 7, -1, -1, 11];
        for (var i = 0; i < rows.Count; i++)
        {
            if (cells[i] > 0)
            {
                Assert.Equal(cells[i], s.RowCells(rows[i]).Count());
                continue;
            }

            Assert.Equal((int)XlsxStyle.GapLabel, s["B", rows[i]]!.Style);
            Assert.Equal((int)XlsxStyle.GapLabel, s["BN", rows[i]]!.Style);
            Assert.Contains($"B{rows[i]}:BN{rows[i]}", s.Merges());
        }

        Assert.StartsWith("Pause de 12 s · reprise à", s.Text("B", rows[2]));
        Assert.Equal(Local(source.Markers[0].OffsetMs), Serial(s.Text("A", rows[2])!));
        Assert.Equal("Réseau perdu", s.Text("B", rows[4]));
        Assert.All(s.RowCells(rows[5]).Skip(1), c => Assert.Equal((int)XlsxStyle.Lost, c.Style));
        Assert.Equal("Réseau rétabli · 192.168.1.25 · Wi-Fi", s.Text("B", rows[6]));
        Assert.Equal("Chemin modifié · saut 2 : 198.51.100.42 → 198.51.100.77", s.Text("B", rows[7]));
    }

    [Fact]
    public async Task Pause_without_resume_is_written_like_the_grid()
    {
        var f = new Fake { WithPath = false, State = SessionState.Paused };
        f.Pings(5).Marker(MarkerKind.Paused, 1_000);
        var (_, path) = await ExportAsync(f.Build());
        using var reader = new XlsxTestReader(path);
        var s = Sheet(reader, 1);
        Assert.Equal("En pause", s.Text("B", GridRows(s)[1]));
    }

    // ------------------------------------------------------------------ Chemin réseau

    [Fact]
    public async Task Path_sheet_lists_hops_with_plan_columns()
    {
        var (_, path) = await ExportAsync(Sample().Build());
        using var reader = new XlsxTestReader(path);
        var s = Sheet(reader, 2);

        Assert.Equal("Chemin réseau", s.Text("A", 1));
        Assert.Equal("4 sauts · destination atteinte · stable depuis " + Local(2_000).ToString("HH:mm:ss", CultureInfo.InvariantCulture), s.Text("A", 2));
        var header = s.Row("n°");
        Assert.Equal(XlsxReportExporter.HopColumns, s.RowCells(header).Select(c => c.Value));

        var h1 = header + 1;
        Assert.Equal(["1", "192.168.1.254", "box.lan", "Freebox SAS", "Passerelle", "LAN", "10", "1"],
            s.RowCells(h1).Take(8).Select(c => c.Value));
        Assert.Equal(0.1, s["I", h1]!.Number, 9);
        Assert.Equal((int)XlsxStyle.Percent2, s["I", h1]!.Style);
        Assert.Equal(2, s["K", h1]!.Number);
        Assert.Equal(3.5, s["L", h1]!.Number);
        Assert.Equal(6, s["M", h1]!.Number);
        Assert.Equal("192.168.1.254 (box.lan) · 100 réponses", s.Text("O", h1));

        var h2 = header + 2;
        Assert.Equal(0.125, s["J", h2]!.Number, 9);
        Assert.Equal("2 adresses", s.Text("N", h2));
        Assert.Equal("198.51.100.77 · 100 réponses → 198.51.100.42 · 50 réponses", s.Text("O", h2));

        var h3 = header + 3;
        Assert.Equal("Ne répond pas", s.Text("B", h3));
        Assert.Equal("Muet", s.Text("E", h3));
        Assert.Equal("Muet", s.Text("N", h3));
        Assert.Null(s["I", h3]?.Value);
        Assert.Null(s["L", h3]?.Value);

        Assert.Equal("Destination", s.Text("E", header + 4));
    }

    [Fact]
    public async Task Path_sheet_writes_analysis_and_path_changes()
    {
        var source = Sample().Build();
        var (_, path) = await ExportAsync(source);
        using var reader = new XlsxTestReader(path);
        var s = Sheet(reader, 2);

        var analysis = s.Row("Analyse");
        Assert.Equal("Saut 2 : 13 % de pertes qui ne se retrouvent pas plus loin.", s.Text("A", analysis + 1));
        Assert.Equal("Le routeur limite ses réponses ICMP ; ce n'est pas une perte réelle sur le chemin.", s.Text("A", analysis + 2));
        Assert.Equal(PathText.Findings(source.Path!).Detail, s.Text("A", analysis + 2));
        Assert.Equal("Stable depuis : " + Local(2_000).ToString("HH:mm:ss", CultureInfo.InvariantCulture), s.Text("A", analysis + 3));
        Assert.StartsWith("Redécouvertes : 4 ", s.Text("A", s.Row("Redécouvertes", prefix: true)));

        var changes = s.Row("Heure");
        Assert.Equal(["Heure", "Saut", "Ancien répondant", "Nouveau répondant", "Explication"], s.RowCells(changes).Select(c => c.Value));
        var marker = source.Markers.Single(m => m.Kind == MarkerKind.PathChanged);
        Assert.Equal(Local(marker.OffsetMs), Serial(s.Text("A", changes + 1)!));
        Assert.Equal(["2", "198.51.100.42", "198.51.100.77"], s.RowCells(changes + 1).Skip(1).Take(3).Select(c => c.Value));
    }

    [Fact]
    public async Task Path_sheet_without_path_says_so()
    {
        var f = Sample();
        f.WithPath = false;
        var (result, path) = await ExportAsync(f.Build());
        Assert.True(result.Success);
        using var reader = new XlsxTestReader(path);
        Assert.Equal("Relevé du chemin désactivé pour ce test (option --no-path).", Sheet(reader, 2).Text("A", 2));
    }

    [Fact]
    public void Path_model_counts_rediscoveries()
    {
        var model = new PathModel(Target, new PathOptions(), SignalClassifier.Instance);
        TtlPingOutcome[] outcomes =
        [
            new(ProbeStatus.Success, IPAddress.Parse("192.168.1.254"), false, 1),
            new(ProbeStatus.Success, Target, true, 12),
        ];
        model.ApplyDiscovery(outcomes, 0);
        Assert.Equal(0, model.Snapshot(PathState.Tracking, null).Rediscoveries);
        model.ApplyDiscovery(outcomes, 30_000);
        model.ApplyDiscovery(outcomes, 60_000);
        Assert.Equal(2, model.Snapshot(PathState.Tracking, null).Rediscoveries);
    }

    // ------------------------------------------------------------------ Réseaux à proximité

    [Fact]
    public async Task Nearby_sheet_writes_targets_wifi_and_channels_with_capture_time()
    {
        var source = Sample().Build();
        var (_, path) = await ExportAsync(source);
        using var reader = new XlsxTestReader(path);
        var s = Sheet(reader, 3);

        var targets = s.Row("Cibles à tester");
        Assert.Equal("relevé à " + Local(10_000).ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " (pendant le test)", s.Text("B", targets));
        var header = s.Row("Rôle");
        Assert.Equal(XlsxReportExporter.TargetColumns, s.RowCells(header).Select(c => c.Value));
        Assert.Equal(["Passerelle · DNS", "192.168.1.254", "box.lan", "Freebox SAS", "F4:CA:E5:11:22:33", "8 s", "LAN"],
            s.RowCells(header + 1).Select(c => c.Value));
        Assert.Equal(["Équipement voisin", "192.168.1.20", "Nom inconnu", "adresse aléatoire possible", "06:11:22:33:44:55", "3 min", "LAN", "Téléphone ou tablette"],
            s.RowCells(header + 2).Select(c => c.Value));
        Assert.Equal(["Repère Internet", "1.1.1.1", "one.one.one.one", "Internet"], s.RowCells(header + 3).Select(c => c.Value));

        var wifi = s.Row("Wi-Fi");
        Assert.StartsWith("analyse à ", s.Text("B", wifi));
        Assert.Equal("Connecté à « Maison » (Wi-Fi) · passerelle 192.168.1.254", s.Text("B", s.Row("Réseau connecté")));
        var wh = s.Row("SSID");
        Assert.Equal(XlsxReportExporter.WifiColumns, s.RowCells(wh).Select(c => c.Value));
        Assert.Equal(["Maison", "F4:CA:E5:11:22:33", "TP-Link", "Archer C6 2.0", "WPA2", "Wi-Fi 4 (n)", "2,4 GHz", "6", "20", "-48", "144.4", "oui"],
            s.RowCells(wh + 1).Select(c => c.Value));
        Assert.Equal((int)XlsxStyle.Bold, s["A", wh + 1]!.Style);
        Assert.Equal("Ouvert", s.Text("E", wh + 3));
        Assert.Equal((int)XlsxStyle.BadText, s["E", wh + 3]!.Style);

        var synth = s.Row("Synthèse");
        Assert.Equal(WifiChannelAnalyzer.Summarize(source.Nearby!.Wifi!.Networks, source.Nearby.Wifi.Channels), s.Text("B", synth));
        var ch = s.Row("Bande");
        var channelRows = s.Cells.Values.Where(c => ColOf(c.Ref) == "B" && RowOf(c.Ref) > ch).Count();
        Assert.Equal(source.Nearby.Wifi.Channels.Count, channelRows);
        var six = Enumerable.Range(ch + 1, channelRows).Single(r => s.Text("B", r) == "6");
        Assert.Equal("oui", s.Text("D", six));
        Assert.True(s["C", six]!.Number >= 2);
    }

    [Fact]
    public async Task Nearby_sheet_names_the_recognized_devices()
    {
        var sample = Sample();
        var device = new DiscoveredDevice(IPAddress.Parse("192.168.1.20"), new DeviceIdentity(DeviceKind.Printer, "Bureau", "HP OfficeJet"));
        sample.Nearby = sample.Nearby! with { Targets = NearbyDevices.Apply(sample.Nearby.Targets!, [device]) };
        var (_, path) = await ExportAsync(sample.Build());
        using var reader = new XlsxTestReader(path);
        var s = Sheet(reader, 3);

        var row = s.Row("Rôle") + 2;
        Assert.Equal("Bureau", s.Text("C", row));
        Assert.Equal("Imprimante · HP OfficeJet", s.Text("H", row));
        Assert.Equal((int)XlsxStyle.Default, s["C", row]!.Style);
    }

    [Fact]
    public async Task Nearby_unavailability_is_written_in_plain_words()
    {
        var f = Sample();
        f.Nearby = new NearbySnapshot(null, WifiScanResult.Unavailable(WifiAvailability.NoAdapter, Start.AddHours(2)), "délai dépassé");
        var (_, path) = await ExportAsync(f.Build());
        using (var reader = new XlsxTestReader(path))
        {
            var s = Sheet(reader, 3);
            Assert.Equal("Relevé des cibles indisponible : délai dépassé", s.Text("A", s.Row("Cibles à tester") + 1));
            var wifi = s.Row("Wi-Fi");
            Assert.EndsWith("(au moment de l'export)", s.Text("B", wifi));
            Assert.Equal("Aucune carte Wi-Fi sur cette machine.", s.Text("A", wifi + 1));
            Assert.Equal((int)XlsxStyle.Bold, s["A", wifi + 1]!.Style);
            Assert.Equal("Aucun réseau Wi-Fi connecté.", s.Text("B", s.Row("Réseau connecté")));
            Assert.Throws<Xunit.Sdk.XunitException>(() => s.Row("SSID"));
        }

        f.Nearby = null;
        var (_, path2) = await ExportAsync(f.Build(), name: "sans-proximite.xlsx");
        using var reader2 = new XlsxTestReader(path2);
        var s2 = Sheet(reader2, 3);
        Assert.True(s2.Contains("Relevé des cibles non fourni avec cet export."));
        Assert.True(s2.Contains("Analyse Wi-Fi non fournie avec cet export."));
    }

    [Fact]
    public async Task Location_denied_keeps_the_connected_network()
    {
        var f = Sample();
        var c = new WifiConnection("Maison", null, "Wi-Fi", IPAddress.Parse("192.168.1.254"));
        f.Nearby = new NearbySnapshot(Targets(), new WifiScanResult(WifiAvailability.LocationDenied, Start, [], [], c));
        var (_, path) = await ExportAsync(f.Build());
        using var reader = new XlsxTestReader(path);
        var s = Sheet(reader, 3);
        Assert.True(s.Contains("l'autorisation de localisation est refusée"));
        Assert.Equal("Connecté à « Maison » (Wi-Fi) · passerelle 192.168.1.254", s.Text("B", s.Row("Réseau connecté")));
    }

    // ------------------------------------------------------------------ Données

    [Fact]
    public async Task Data_sheet_matches_the_csv_line_by_line()
    {
        var source = Sample().Build();
        await Data_sheet_matches_csv(source, new ExportOptions { IncludeRawData = true, IncludeSummary = false });
    }

    private async Task Data_sheet_matches_csv(ExportSource source, ExportOptions options, XlsxReportExporter? exporter = null)
    {
        var csvPath = Path.Combine(_dir, $"ref-{Guid.NewGuid():N}.csv");
        var csv = await new CsvExporter(Zone, SignalClassifier.Instance, TimeProvider.System)
            .ExportAsync(source, options with { FileFormat = ExportFileFormat.Csv }, csvPath, null, null, CancellationToken.None);
        Assert.True(csv.Success, csv.Detail);
        var lines = File.ReadAllText(csvPath, Encoding.UTF8).TrimStart('﻿').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        var (result, path) = await ExportAsync(source, options, exporter, $"data-{Guid.NewGuid():N}.xlsx");
        Assert.True(result.Success, result.Detail);
        using var reader = new XlsxTestReader(path);
        var index = reader.Sheets().ToList().FindIndex(x => x.Name == "Données") + 1;
        var s = Sheet(reader, index);

        Assert.Equal(lines.Length, s.Cells.Values.Select(c => RowOf(c.Ref)).Distinct().Count());
        Assert.Equal(lines[0], string.Join(';', s.RowCells(1).Select(c => c.Value)));
        Assert.All(s.RowCells(1), c => Assert.Equal((int)XlsxStyle.Header, c.Style));
        for (var r = 2; r <= lines.Length; r++)
        {
            var fields = new string[13];
            foreach (var c in s.RowCells(r))
            {
                var col = ColumnIndex(ColOf(c.Ref)) - 1;
                fields[col] = col == 0
                    ? Serial(c.Value!).ToString("dd/MM/yyyy HH:mm:ss,fff", CultureInfo.InvariantCulture)
                    : c.Value!;
                if (col == 0) Assert.Equal((int)XlsxStyle.DateTimeMs, c.Style);
                if (col is 1 or 3 or 6 or 8) Assert.Null(c.Type);   // nombres
            }

            Assert.Equal(lines[r - 1], string.Join(';', fields.Select(v => v ?? "")));
        }

        // Filtre automatique sur l'en-tête et volets figés sous l'en-tête.
        var xml = s.Xml.Root!;
        Assert.Equal($"A1:M{lines.Length}", (string)xml.Element(Main + "autoFilter")!.Attribute("ref")!);
        var pane = xml.Element(Main + "sheetViews")!.Element(Main + "sheetView")!.Element(Main + "pane")!;
        Assert.Equal("frozen", (string)pane.Attribute("state")!);
        Assert.Equal("A2", (string)pane.Attribute("topLeftCell")!);
    }

    [Fact]
    public async Task Data_sheet_follows_the_content_choices_like_the_csv()
    {
        await Data_sheet_matches_csv(Sample().Build(),
            new ExportOptions { IncludeRawData = true, IncludeSummary = false, Content = ExportContent.Pings | ExportContent.Events });
    }

    // ------------------------------------------------------------------ Période partielle

    [Fact]
    public async Task Partial_period_restricts_grid_metrics_events_and_data()
    {
        var source = Sample().Build();
        // Du 11e ping (2 000 ms, ping à 80 ms) au 30e exclu (6 000 ms) : 20 pings, dont 3 timeouts.
        var options = new ExportOptions { FromOffsetMs = 2_000, ToOffsetMs = 6_000, IncludeRawData = true, IncludeSummary = false };
        var (result, path) = await ExportAsync(source, options);
        Assert.True(result.Success, result.Detail);
        using (var reader = new XlsxTestReader(path))
        {
            var s = Sheet(reader, 1);
            Assert.Equal($"{Local(2_000):HH:mm:ss} → {Local(6_000):HH:mm:ss} (4 s)", s.Text("B", s.Row("Période exportée")));
            Assert.Equal("sur la période exportée", s.Text("B", s.Row("Mesures")));
            Assert.Equal(20, s["B", s.Row("Paquets envoyés")]!.Number);
            Assert.Equal(3, s["B", s.Row("Perdus")]!.Number);
            Assert.Equal(12, s["B", s.Row("Latence min (ms)")]!.Number);
            Assert.Equal(200, s["B", s.Row("Latence max (ms)")]!.Number);
            Assert.Equal("Aucun événement sur la période.", s.Text("B", s.Row("Heure") + 1));

            var rows = GridRows(s);
            Assert.Single(rows);
            Assert.Equal(Local(2_000), Serial(s.Text("A", rows[0])!));
            Assert.Equal(21, s.RowCells(rows[0]).Count());
            Assert.Equal(("|", (int)XlsxStyle.Medium), (s.Text("B", rows[0]), s["B", rows[0]]!.Style));
        }

        await Data_sheet_matches_csv(source, options);
    }

    // ------------------------------------------------------------------ Test en cours

    [Fact]
    public async Task Running_test_is_exported_from_a_snapshot_with_pending_pings()
    {
        var store = new ResultStore();
        for (var i = 0; i < 12; i++)
        {
            store.Append(new ProbeResult(i, i * Interval, 0, ProbeStatus.Pending));
            if (i < 10) store.Complete(new ProbeResult(i, i * Interval, 9, ProbeStatus.Success));
        }

        var time = new FakeTimeProvider(Start.AddMilliseconds(2_500));
        var info = new SessionInfo("dns.google", Target, ThresholdProfile.Internet, Start, null);
        var session = new StubSession(info, store, SessionState.Running);
        var exporter = Exporter(time: time);
        var source = exporter.Capture(session)!;
        store.Append(new ProbeResult(12, 12 * Interval, 0, ProbeStatus.Pending));   // le test continue après l'instantané

        Assert.Equal(SessionState.Running, source.State);
        Assert.Equal(StabilityState.MinorInstability, source.Stability);
        Assert.Equal(2_500, source.CapturedOffsetMs);

        var (result, path) = await ExportAsync(source, new ExportOptions { IncludeRawData = true }, exporter);
        Assert.True(result.Success, result.Detail);
        using (var reader = new XlsxTestReader(path))
        {
            var s = Sheet(reader, 1);
            Assert.Equal("En cours (rapport exporté pendant le test)", s.Text("B", s.Row("État")));
            Assert.Equal(Local(2_500), Serial(s.Text("B", s.Row("Fin (instantané)"))!));
            Assert.Equal(12, s["B", s.Row("Paquets envoyés")]!.Number);
            Assert.Equal(10, s["B", s.Row("Réponses")]!.Number);
            Assert.Equal("Réseau indisponible", s.Text("B", s.Row("IP source")));
            Assert.Equal((int)XlsxStyle.MediumText, s["B", s.Row("Instabilité légère", "B")]!.Style);

            var row = GridRows(s)[0];
            Assert.Equal(11, s.RowCells(row).Count());   // heure + 10 cases ; les 2 pings en vol restent vides
            Assert.Null(s["M", row]);
            Assert.Equal(10, Sheet(reader, 4).Cells.Values.Select(c => RowOf(c.Ref)).Distinct().Count() - 1);
        }

        await Data_sheet_matches_csv(source, new ExportOptions { IncludeRawData = true, IncludeSummary = false }, exporter);
    }

    // ------------------------------------------------------------------ Annulation et erreurs

    [Fact]
    public async Task Cancellation_during_export_removes_the_temporary_file_and_keeps_the_target()
    {
        var f = new Fake { WithPath = false };
        f.Pings(5_000);
        var target = Path.Combine(_dir, "rapport.xlsx");
        File.WriteAllText(target, "ancien");
        using var cts = new CancellationTokenSource();
        var reports = new List<ExportProgress>();
        var progress = new SyncProgress(p =>
        {
            reports.Add(p);
            cts.Cancel();
        });

        var result = await Exporter().ExportAsync(f.Build(), new ExportOptions { IncludeRawData = true }, target, progress, cts.Token);

        Assert.Equal(ExportError.Cancelled, result.Error);
        Assert.Empty(result.Files);
        Assert.NotEmpty(reports);
        Assert.Equal("ancien", File.ReadAllText(target));
        Assert.Equal(["rapport.xlsx"], Directory.GetFiles(_dir).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Cancellation_before_export_writes_nothing()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var target = Path.Combine(_dir, "rapport.xlsx");
        var result = await Exporter().ExportAsync(Sample().Build(), new ExportOptions(), target, null, cts.Token);
        Assert.Equal(ExportError.Cancelled, result.Error);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task Write_error_is_translated_and_leaves_no_temporary_file()
    {
        var target = Path.Combine(_dir, "dossier.xlsx");
        Directory.CreateDirectory(target);   // le renommage final échoue : la cible est un dossier
        var result = await Exporter().ExportAsync(Sample().Build(), new ExportOptions(), target, null, CancellationToken.None);

        Assert.Contains(result.Error, new[] { ExportError.IoError, ExportError.AccessDenied });
        Assert.NotNull(result.Detail);
        Assert.Empty(result.Files);
        Assert.True(Directory.Exists(target));
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task Missing_folder_is_an_io_error()
    {
        var target = Path.Combine(_dir, "absent", "rapport.xlsx");
        var result = await Exporter().ExportAsync(Sample().Build(), new ExportOptions(), target, null, CancellationToken.None);
        Assert.Equal(ExportError.IoError, result.Error);
        Assert.False(File.Exists(target));
    }

    [Fact]
    public async Task Empty_period_has_nothing_to_export()
    {
        var (result, path) = await ExportAsync(Sample().Build(), new ExportOptions { FromOffsetMs = 900_000 });
        Assert.Equal(ExportError.NothingToExport, result.Error);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Progress_ends_with_all_rows_written()
    {
        var f = new Fake { WithPath = false };
        f.Pings(3_000);
        var reports = new List<ExportProgress>();
        var result = await Exporter().ExportAsync(f.Build(), new ExportOptions { IncludeRawData = true },
            Path.Combine(_dir, "p.xlsx"), new SyncProgress(reports.Add), CancellationToken.None);
        Assert.True(result.Success);
        Assert.True(reports.Count > 2);
        Assert.Equal(new ExportProgress(result.RowsWritten, result.RowsWritten), reports[^1]);
        Assert.True(result.RowsWritten > 3_000 + 50);
    }

    // ------------------------------------------------------------------ Limite de lignes

    [Fact]
    public async Task Data_beyond_the_sheet_limit_is_refused_without_writing()
    {
        var f = Sample();
        var source = f.Build();
        var exporter = Exporter(maxDataRows: 100);   // 106 pings + 20 échantillons + 5 événements
        var (result, path) = await ExportAsync(source, new ExportOptions { IncludeRawData = true }, exporter);
        Assert.Equal(ExportError.TooManyRows, result.Error);
        Assert.Contains("réduire la période", result.Detail);
        Assert.False(File.Exists(path));
        Assert.Empty(Directory.GetFiles(_dir));

        // Sans l'onglet « Données », ou sur une période plus courte : accepté.
        Assert.True((await ExportAsync(source, new ExportOptions(), exporter, "sans.xlsx")).Result.Success);
        Assert.True((await ExportAsync(source, new ExportOptions { IncludeRawData = true, ToOffsetMs = 10_000 }, exporter, "court.xlsx")).Result.Success);
    }

    [Fact]
    public async Task Real_excel_limit_is_checked_before_writing()
    {
        var store = new ResultStore();
        for (var i = 0; i < ExportOptions.ExcelMaxRows; i++)
        {
            store.Append(new ProbeResult(i, i * 100, 0, ProbeStatus.Pending));
            store.Complete(new ProbeResult(i, i * 100, 5, ProbeStatus.Success));
        }

        var info = new SessionInfo("8.8.8.8", Target, ThresholdProfile.Internet, Start, null);
        var source = new ExportSource(info, store, store.Count, [], null, new Dictionary<int, IHopSampleStore>(), 0,
            ExportOptions.ExcelMaxRows * 100, StatisticsSnapshot.Empty);
        var exporter = new XlsxReportExporter(new CsvExporter(Zone), appVersion: "x", machineName: "y");

        var estimate = exporter.Estimate(source, new ExportOptions { IncludeRawData = true });
        Assert.Equal(ExportOptions.ExcelMaxRows, estimate.DataRows);
        Assert.True(estimate.ExceedsExcelLimit);
        Assert.False(exporter.Estimate(source, new ExportOptions { IncludeRawData = true, ToOffsetMs = 1_000_000 }).ExceedsExcelLimit);
        Assert.False(exporter.Estimate(source, new ExportOptions()).ExceedsExcelLimit);

        var path = Path.Combine(_dir, "trop.xlsx");
        var result = await exporter.ExportAsync(source, new ExportOptions { IncludeRawData = true }, path, null, CancellationToken.None);
        Assert.Equal(ExportError.TooManyRows, result.Error);
        Assert.False(File.Exists(path));
    }

    // ------------------------------------------------------------------ Estimation, nom proposé, textes partagés

    [Fact]
    public async Task Estimate_matches_the_written_report()
    {
        var source = Sample().Build();
        var options = new ExportOptions { IncludeRawData = true };
        var estimate = Exporter().Estimate(source, options);
        var csv = new CsvExporter(Zone).Estimate(source, options);

        Assert.Equal(csv.TotalRows, estimate.DataRows);
        Assert.Equal(4, estimate.HopRows);
        Assert.Equal(5, estimate.EventRows);
        Assert.False(estimate.ExceedsExcelLimit);
        Assert.Equal(0, Exporter().Estimate(source, new ExportOptions()).DataRows);

        var (result, path) = await ExportAsync(source, options);
        using var reader = new XlsxTestReader(path);
        Assert.Equal(estimate.GridRows, GridRows(Sheet(reader, 1)).Count);
        Assert.InRange(result.RowsWritten, estimate.TotalRows - 40, estimate.TotalRows + 40);
        var size = new FileInfo(path).Length;
        Assert.InRange(estimate.EstimatedBytes, size / 3, size * 3);
    }

    [Fact]
    public void Suggested_file_name_is_the_csv_name_with_xlsx()
    {
        var info = new SessionInfo("fe80::1%12", Target, ThresholdProfile.Internet, Start, null);
        Assert.Equal("PacketWatch_fe80__1_12_20261025-0815.xlsx", Exporter().SuggestFileName(info));
    }

    [Fact]
    public void Shared_texts_keep_the_app_wording()
    {
        Assert.Equal("1 h 02 min", ReportFormat.Duration(3_720_000));
        Assert.Equal("3 min 29 s", ReportFormat.Duration(209_000));
        Assert.Equal("0,4 %", ReportFormat.ShortPercent(0.4));
        Assert.Equal("12 %", ReportFormat.ShortPercent(12.4));
        Assert.Equal("0,64 %", ReportFormat.Percent(0.64));
        Assert.Equal("< 1 ms", ReportFormat.AvgRtt(0.01));
        Assert.Equal("Instabilité forte", ReportFormat.StabilityLabel(StabilityState.MajorInstability));
        Assert.Equal("Passerelle IPv6 · DNS", NearbyText.Role(TargetRoles.Gateway | TargetRoles.Dns, IPAddress.Parse("fe80::1")));
        Assert.Equal("Aucune carte Wi-Fi sur cette machine.", NearbyText.Availability(WifiAvailability.NoAdapter)!.Title);
        Assert.Null(NearbyText.Availability(WifiAvailability.Available));

        var empty = PathSnapshot.Empty with { Hops = [HopOf(1, "192.168.1.254")] };
        Assert.Equal(("", PathText.NoFinding), PathText.Findings(empty));
        var loss = empty with { Findings = [new PathFinding(PathFindingKind.LossFromHop, 5, 12, 11), new PathFinding(PathFindingKind.NotPropagated, 3, 40, 1)] };
        Assert.Equal(("Pertes à partir du saut 5 (12 %, destination 11 %)." + Environment.NewLine
                      + "Saut 3 : 40 % de pertes qui ne se retrouvent pas plus loin.",
                      "Une perte qui commence à un saut et se poursuit jusqu'à la destination désigne l'équipement en cause."),
            PathText.Findings(loss));

        var rules = StabilityExplanation.Rules(StabilityThresholds.Default);
        Assert.Equal(5, rules.Count);
        var w = new StabilityWindow(300, 0, 0, 0, 0, -1, 0, 59_800);
        var tooltip = StabilityExplanation.Tooltip(StabilityState.Stable, w, ThresholdProfile.Internet, StabilityThresholds.Default, 200, SessionState.Running);
        Assert.EndsWith(string.Join(Environment.NewLine, rules), tooltip);
        Assert.Contains(Environment.NewLine + Environment.NewLine, tooltip);
    }

    // ------------------------------------------------------------------ Outils

    private sealed class SyncProgress(Action<ExportProgress> action) : IProgress<ExportProgress>
    {
        public void Report(ExportProgress value) => action(value);
    }

    private sealed class StubSession(SessionInfo info, ResultStore store, SessionState state) : IMonitoringSession
    {
        public SessionOptions Options { get; } = new("dns.google");
        public SessionState State => state;
        public SessionInfo? Info => info;
        public IResultStore Results => store;
        public IReadOnlyList<SessionMarker> GetMarkers() => [];
        public StatisticsSnapshot Statistics => StatisticsSnapshot.Empty;
        public StabilityState Stability => StabilityState.MinorInstability;
        public IPathTracker? Path => null;
        public bool IsSaved => false;
        public void MarkSaved() { }
        public event EventHandler<ProbeResultEventArgs>? ResultAvailable { add { } remove { } }
        public event EventHandler<SessionStateChangedEventArgs>? StateChanged { add { } remove { } }
        public event EventHandler<SessionMarkerEventArgs>? MarkerAdded { add { } remove { } }
        public event EventHandler<SessionErrorEventArgs>? ErrorOccurred { add { } remove { } }
        public Task<StartError> StartAsync(CancellationToken cancellationToken = default) => Task.FromResult(StartError.None);
        public void Pause() { }
        public void Resume() { }
        public Task StopAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

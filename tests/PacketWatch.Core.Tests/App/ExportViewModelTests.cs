using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using PacketWatch.App.ViewModels;
using PacketWatch.App.Views;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Export;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;
using PacketWatch.Core.Tests.Export.Xlsx;
using PacketWatch.Core.Wifi;

namespace PacketWatch.Core.Tests.AppViewModels;

/// <summary>Lot 22 : fenêtre d'export (ViewModel, sans fenêtre) — format Excel / CSV, estimation, limite, réseaux à proximité.</summary>
public sealed class ExportViewModelTests : IDisposable
{
    private const int Interval = 200;
    private static readonly IPAddress Target = IPAddress.Parse("8.8.8.8");
    private static readonly RouteInfo Route = new(IPAddress.Parse("192.168.1.25"), "Ethernet", "Intel I219-V", InterfaceKind.Ethernet);

    private readonly string _dir = Directory.CreateTempSubdirectory("pw-export-vm-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    // ── Faux test ────────────────────────────────────────────────────────

    /// <summary>Faux test : <paramref name="pings"/> pings (une perte sur 20), une pause, 3 sauts ; en cours, démarré juste avant.</summary>
    private static ExportSource Source(int pings = 130, SessionState state = SessionState.Running, bool withPath = true,
                                       DateTimeOffset? start = null)
    {
        var results = new ResultStore();
        for (var i = 0; i < pings; i++)
        {
            var offset = i * Interval;
            results.Append(new ProbeResult(i, offset, 0, ProbeStatus.Pending));
            results.Complete(i % 20 == 7
                ? new ProbeResult(i, offset, 0, ProbeStatus.Timeout)
                : new ProbeResult(i, offset, (ushort)(10 + i % 5), ProbeStatus.Success));
        }

        var markers = new List<SessionMarker>
        {
            new(Math.Min(50, pings), Math.Min(50, pings) * Interval, MarkerKind.Paused, null),
            new(Math.Min(50, pings), Math.Min(50, pings) * Interval + 100, MarkerKind.Resumed, null),
        };

        var stores = new Dictionary<int, IHopSampleStore>();
        var hops = new List<PathHop>();
        var rounds = pings * Interval / 1000;
        if (withPath)
        {
            for (var n = 1; n <= 3; n++)
            {
                var address = n == 3 ? Target : IPAddress.Parse($"10.0.0.{n}");
                var store = new HopSampleStore(0);
                for (var r = 0; r < rounds; r++)
                {
                    store.Append(new HopSample(r, r * 1000 + 3, (ushort)(n * 4), ProbeStatus.Success, SignalLevel.Good, 0));
                }

                stores[n] = store;
                hops.Add(new PathHop(n, [new HopResponder(address, null, null, rounds, 4)], new HopResponder(address, null, null, rounds, 4),
                    n == 3 ? HopRole.Destination : HopRole.None, ThresholdProfile.Internet, false, false,
                    new StatisticsSnapshot(rounds, rounds, 0, 4, 6, 8, 0, null), 0));
            }
        }

        var info = new SessionInfo("dns.google", Target, ThresholdProfile.Internet, start ?? DateTimeOffset.Now.AddMilliseconds(-pings * Interval - 500), Route);
        var path = withPath ? new PathSnapshot(PathState.Tracking, Target, hops, rounds, true, 0, 0, []) : null;
        return new ExportSource(info, results, results.Count, markers, path, stores, withPath ? rounds : 0, pings * Interval,
            StatisticsSnapshot.Empty)
        {
            State = state,
            Stability = StabilityState.Stable,
            Options = new SessionOptions("dns.google") { Probe = new ProbeOptions { IntervalMs = Interval } },
        };
    }

    private static NearbyTargetsSnapshot Targets(DateTimeOffset at, string gateway = "192.168.1.254") => new(at, Route,
    [
        new NearbyTarget(IPAddress.Parse(gateway), TargetRoles.Gateway | TargetRoles.Dns, "box.lan",
            PhysicalAddress.Parse("F4-CA-E5-11-22-33"), new MacVendor("Freebox SAS", false), TimeSpan.FromSeconds(3), ThresholdProfile.Lan),
        new NearbyTarget(IPAddress.Parse("1.1.1.1"), TargetRoles.InternetLandmark, null, null, MacVendor.Unknown, null, ThresholdProfile.Internet),
    ]);

    private static WifiScanResult NoAdapter(DateTimeOffset at) => WifiScanResult.Unavailable(WifiAvailability.NoAdapter, at);

    private sealed class FakeTargets : INearbyTargetsProvider
    {
        public NearbyTargetsSnapshot Next { get; set; } = Targets(DateTimeOffset.Now, "192.168.1.1");
        public TaskCompletionSource? Gate { get; set; }
        public int Calls { get; private set; }
        public CancellationToken LastToken { get; private set; }

        public async Task<NearbyTargetsSnapshot> GetTargetsAsync(IPAddress? reference, CancellationToken cancellationToken)
        {
            Calls++;
            LastToken = cancellationToken;
            if (Gate is { } g) await g.Task.WaitAsync(cancellationToken);
            return Next with { CapturedAt = DateTimeOffset.Now };
        }
    }

    private sealed class FakeWifi : IWifiScanner
    {
        public WifiScanResult Next { get; set; } = NoAdapter(DateTimeOffset.Now);
        public TaskCompletionSource? Gate { get; set; }
        public List<bool> Refreshes { get; } = [];

        public async Task<WifiScanResult> ScanAsync(bool refresh, CancellationToken cancellationToken)
        {
            Refreshes.Add(refresh);
            if (Gate is { } g) await g.Task.WaitAsync(cancellationToken);
            return Next with { CapturedAt = DateTimeOffset.Now };
        }
    }

    private sealed class Harness
    {
        public FakeTargets TargetsProvider { get; } = new();
        public FakeWifi Wifi { get; } = new();
        public NearbyTargetsSnapshot? LastTargets { get; set; }
        public WifiScanResult? LastWifi { get; set; }
        public ExportSource Source { get; set; }
        public Func<ExportSource?>? Recapture { get; set; }
        public List<ExportResult?> Closed { get; } = [];
        public string? NextPath { get; set; }
        public List<(string Name, ExportFileFormat Format)> Picks { get; } = [];
        public TaskCompletionSource? PickGate { get; set; }
        public ExportViewModel Vm { get; }
        public NearbyExportCapture Capture { get; }

        public Harness(ExportSource? source = null, int maxDataRows = XlsxReportExporter.MaxDataRows,
                       ExportFileFormat format = ExportFileFormat.Excel, TimeSpan? timeout = null)
        {
            Source = source ?? ExportViewModelTests.Source();
            var csv = new CsvExporter();
            var report = new XlsxReportExporter(csv, null, null, "9.9.9", "TEST-PC", maxDataRows);
            Capture = new NearbyExportCapture(TargetsProvider, Wifi, () => LastTargets, () => LastWifi, null, timeout, timeout);
            Vm = new ExportViewModel(csv, Source, s => "résumé de test", () => Recapture?.Invoke() ?? Source, report, Capture, format);
            Vm.CloseRequested += (_, r) => Closed.Add(r);
            Vm.PickPathAsync = async (name, f) =>
            {
                Picks.Add((name, f));
                if (PickGate is { } g) await g.Task;
                return NextPath;
            };
        }
    }

    /// <summary>Démarrage à la seconde ronde (périodes saisies à la seconde sans fraction à retirer).</summary>
    private static DateTimeOffset WholeSecond()
    {
        var now = DateTimeOffset.Now.AddSeconds(-30);
        return now.AddTicks(-(now.Ticks % TimeSpan.TicksPerSecond));
    }

    private string PathFor(string name) => Path.Combine(_dir, name);

    private static string AllText(XlsxTestReader reader, int sheet) =>
        string.Join("\n", reader.Cells(sheet).Values.Select(c => c.Value ?? ""));

    // ── Format, cases et options ─────────────────────────────────────────

    [Fact]
    public void Default_format_is_excel_with_raw_data_unchecked_and_csv_options_hidden()
    {
        var h = new Harness();
        var vm = h.Vm;

        Assert.True(vm.IsExcel);
        Assert.False(vm.IsCsv);
        Assert.Equal(ExportFileFormat.Excel, vm.FileFormat);
        Assert.False(vm.IncludeRawData);
        Assert.False(vm.IsContentEnabled);    // contenu : onglet « Données » seulement
        Assert.False(vm.ShowColumns);
        Assert.False(vm.ShowSplitOption);
        Assert.EndsWith(".xlsx", vm.FileNameText);
        Assert.StartsWith("PacketWatch_dns.google_", vm.FileNameText);
        Assert.Empty(vm.Preview);
        Assert.Equal(
            [XlsxReportExporter.RecapSheet, XlsxReportExporter.PathSheet, XlsxReportExporter.NearbySheet, ExportNames.HostSheet,
             XlsxReportExporter.DataSheet],   // lot 32 : ligne « Poste » ajoutée
            vm.ReportSheets.Select(s => s.Name));
        Assert.False(vm.ReportSheets[4].IsIncluded);
        Assert.Contains("Données brutes", vm.ReportSheets[4].Detail);
        Assert.True(vm.ExportCommand.CanExecute(null));

        vm.IncludeRawData = true;
        Assert.True(vm.IsContentEnabled);
        Assert.True(vm.ShowColumns);
        Assert.True(vm.ReportSheets[4].IsIncluded);
    }

    [Fact]
    public void Csv_format_shows_summary_and_csv_options_with_csv_name()
    {
        var h = new Harness();
        var vm = h.Vm;
        vm.IsCsv = true;

        Assert.False(vm.IsExcel);
        Assert.Equal(ExportFileFormat.Csv, vm.FileFormat);
        Assert.True(vm.IsContentEnabled);
        Assert.True(vm.ShowColumns);
        Assert.True(vm.ShowSplitOption);
        Assert.EndsWith(".csv", vm.FileNameText);
        Assert.NotEmpty(vm.Preview);
        Assert.True(vm.Preview[0].IsHeader);
        Assert.Empty(vm.ReportSheets);
        Assert.Contains("résumé .txt", vm.EstimateText);

        vm.IsExcel = true;   // retour : le second bouton suit
        Assert.False(vm.IsCsv);
        Assert.EndsWith(".xlsx", vm.FileNameText);
    }

    [Fact]
    public void Format_remembered_by_the_main_window_is_proposed()
    {
        var h = new Harness(format: ExportFileFormat.Csv);
        Assert.True(h.Vm.IsCsv);
        Assert.EndsWith(".csv", h.Vm.FileNameText);
    }

    [Fact]
    public async Task Main_window_remembers_the_format_for_the_session_only()
    {
        var proposed = new List<ExportFileFormat>();
        MainWindowViewModel Main() => new(new StubFactory(), a => a(), vm =>
        {
            proposed.Add(vm.FileFormat);
            vm.IsCsv = true;   // l'utilisateur choisit CSV puis ferme sans exporter
            return Task.FromResult<ExportResult?>(null);
        }, new FakeTargets(), new FakeWifi());

        var main = Main();
        main.Destination = "dns.google";
        await main.StartCommand.ExecuteAsync(null);
        Assert.Equal(ExportFileFormat.Excel, main.ExportFormat);

        await main.ExportCommand.ExecuteAsync(null);
        await main.ExportCommand.ExecuteAsync(null);
        Assert.Equal([ExportFileFormat.Excel, ExportFileFormat.Csv], proposed);
        Assert.Equal(ExportFileFormat.Csv, main.ExportFormat);

        var next = Main();   // nouveau lancement : Excel
        Assert.Equal(ExportFileFormat.Excel, next.ExportFormat);
        await main.DisposeAsync();
        await next.DisposeAsync();
    }

    private sealed class StubFactory : IMonitoringSessionFactory
    {
        public IMonitoringSession Create(SessionOptions options) => new StubSession(options);
    }

    private sealed class StubSession(SessionOptions options) : IMonitoringSession
    {
        private readonly ResultStore _store = Fill();
        private SessionState _state = SessionState.Idle;

        private static ResultStore Fill()
        {
            var s = new ResultStore();
            for (var i = 0; i < 20; i++)
            {
                s.Append(new ProbeResult(i, i * Interval, 0, ProbeStatus.Pending));
                s.Complete(new ProbeResult(i, i * Interval, 12, ProbeStatus.Success));
            }
            return s;
        }

        public SessionOptions Options { get; } = options;
        public SessionState State => _state;
        public SessionInfo? Info { get; private set; }
        public IResultStore Results => _store;
        public IReadOnlyList<SessionMarker> GetMarkers() => [];
        public StatisticsSnapshot Statistics => StatisticsSnapshot.Empty;
        public StabilityState Stability => StabilityState.Stable;
        public IPathTracker? Path => null;
        public bool IsSaved { get; private set; }
        public void MarkSaved() => IsSaved = true;
        public event EventHandler<ProbeResultEventArgs>? ResultAvailable { add { } remove { } }
        public event EventHandler<SessionStateChangedEventArgs>? StateChanged { add { } remove { } }
        public event EventHandler<SessionMarkerEventArgs>? MarkerAdded { add { } remove { } }
        public event EventHandler<SessionErrorEventArgs>? ErrorOccurred { add { } remove { } }

        public Task<StartError> StartAsync(CancellationToken cancellationToken = default)
        {
            Info = new SessionInfo(Options.Destination, Target, ThresholdProfile.Internet, DateTimeOffset.Now.AddSeconds(-4), Route);
            _state = SessionState.Running;
            return Task.FromResult(StartError.None);
        }

        public void Pause() { }
        public void Resume() { }
        public Task StopAsync() { _state = SessionState.Stopped; return Task.CompletedTask; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    // ── Estimation ───────────────────────────────────────────────────────

    [Fact]
    public void Excel_estimate_counts_grid_events_hops_and_data_only_when_checked()
    {
        var h = new Harness();
        var vm = h.Vm;
        var report = new XlsxReportExporter(new CsvExporter());
        var expected = report.Estimate(h.Source, new ExportOptions());

        var e = vm.CurrentReportEstimate;
        Assert.Equal(expected.GridRows, e.GridRows);
        Assert.True(e.GridRows >= 3);           // 130 pings à 60 par ligne + ligne de pause
        Assert.Equal(3, e.HopRows);
        Assert.Equal(expected.EventRows, e.EventRows);
        Assert.Equal(0, e.DataRows);
        Assert.Contains("lignes de grille", vm.EstimateText);
        Assert.Contains("3 sauts", vm.EstimateText);
        Assert.DoesNotContain("Données", vm.EstimateText);
        Assert.Contains("environ", vm.EstimateText);

        vm.IncludeRawData = true;
        var csvRows = new CsvExporter().Estimate(h.Source, new ExportOptions()).TotalRows;
        Assert.Equal(csvRows, vm.CurrentReportEstimate.DataRows);
        Assert.Contains($"Données : {DisplayFormat.Count(csvRows)} lignes", vm.EstimateText);
        Assert.True(vm.CurrentReportEstimate.EstimatedBytes > e.EstimatedBytes);

        vm.IncludePings = false;   // le contenu ne touche que l'onglet « Données »
        Assert.True(vm.CurrentReportEstimate.DataRows < csvRows);
        Assert.Equal(e.GridRows, vm.CurrentReportEstimate.GridRows);
    }

    [Fact]
    public void Csv_estimate_follows_content_and_period()
    {
        var h = new Harness(Source(start: WholeSecond()), format: ExportFileFormat.Csv);
        var vm = h.Vm;
        var all = vm.CurrentCsvEstimate;
        Assert.Equal(130, all.PingRows);
        Assert.Equal(2, all.EventRows);
        Assert.Equal(3 * 26, all.HopRows);
        Assert.Equal(130 + 2 + 78, all.TotalRows);
        Assert.StartsWith($"{DisplayFormat.Count(210)} lignes", vm.EstimateText);
        Assert.Equal("130 mesures", vm.PingsCountText);

        vm.IncludePath = false;
        Assert.Equal(132, vm.CurrentCsvEstimate.TotalRows);

        vm.IsRange = true;
        var start = h.Source.Info.StartedAt.ToLocalTime();
        vm.FromText = start.ToString("HH:mm:ss");
        vm.ToText = start.AddSeconds(9).ToString("HH:mm:ss");   // 10 s = 50 pings, la pause est à 10 s (exclue)
        Assert.Null(vm.PeriodError);
        Assert.Equal(50, vm.CurrentCsvEstimate.PingRows);
    }

    [Fact]
    public void Default_range_covers_the_whole_test_despite_the_start_fraction_of_second()
    {
        // Correctif du lot 15 : « De HH:mm:ss » par défaut (seconde du démarrage, tronquée) désignait le lendemain.
        var start = WholeSecond().AddMilliseconds(480);
        var h = new Harness(Source(start: start), format: ExportFileFormat.Csv);
        h.Vm.IsRange = true;
        Assert.Null(h.Vm.PeriodError);
        Assert.Equal(130, h.Vm.CurrentCsvEstimate.PingRows);
    }

    // ── Limite d'Excel ───────────────────────────────────────────────────

    [Fact]
    public void Data_over_excel_limit_shows_banner_and_disables_export_until_period_reduced_or_unchecked()
    {
        var h = new Harness(Source(start: WholeSecond()), maxDataRows: 100);
        var vm = h.Vm;
        Assert.False(vm.ExceedsLimit);
        Assert.True(vm.ExportCommand.CanExecute(null));

        vm.IncludeRawData = true;   // 210 lignes > 100
        Assert.True(vm.ExceedsLimit);
        Assert.False(vm.ShowSplitOption);
        Assert.Contains("Réduisez la période ou décochez « Données brutes »", vm.LimitText);
        Assert.False(vm.ExportCommand.CanExecute(null));

        vm.IncludeRawData = false;
        Assert.False(vm.ExceedsLimit);
        Assert.True(vm.ExportCommand.CanExecute(null));

        vm.IncludeRawData = true;
        Assert.False(vm.ExportCommand.CanExecute(null));
        vm.IsRange = true;
        var start = h.Source.Info.StartedAt.ToLocalTime();
        vm.FromText = start.ToString("HH:mm:ss");
        vm.ToText = start.AddSeconds(9).ToString("HH:mm:ss");
        Assert.False(vm.ExceedsLimit);
        Assert.True(vm.CurrentReportEstimate.DataRows <= 100);
        Assert.True(vm.ExportCommand.CanExecute(null));
    }

    [Fact]
    public void Csv_over_limit_keeps_lot_15_behaviour_with_split_option()
    {
        var h = new Harness(maxDataRows: 100, format: ExportFileFormat.Csv);
        Assert.False(h.Vm.ExceedsLimit);   // la limite du CSV reste celle d'Excel (1 048 576)
        Assert.True(h.Vm.ShowSplitOption);
        Assert.True(h.Vm.ExportCommand.CanExecute(null));
    }

    // ── Réseaux à proximité ──────────────────────────────────────────────

    [Fact]
    public async Task Nearby_reuses_tab_readings_made_during_the_test()
    {
        var h = new Harness();
        var during = h.Source.Info.StartedAt.AddSeconds(5);
        h.LastTargets = Targets(during);
        h.LastWifi = NoAdapter(during);

        var r = await h.Capture.CaptureAsync(h.Source, CancellationToken.None);

        Assert.Equal(NearbyCaptureOrigin.DuringTest, r.Targets);
        Assert.Equal(NearbyCaptureOrigin.DuringTest, r.Wifi);
        Assert.Same(h.LastTargets, r.Snapshot.Targets);
        Assert.Same(h.LastWifi, r.Snapshot.Wifi);
        Assert.Equal(0, h.TargetsProvider.Calls);
        Assert.Empty(h.Wifi.Refreshes);
        h.Vm.IsCsv = true;     // la fenêtre s'ouvre d'ordinaire après les relevés : recalcul
        h.Vm.IsExcel = true;
        Assert.Contains("cibles relevées à", h.Vm.ReportSheets[2].Detail);
        Assert.Contains("(pendant le test)", h.Vm.ReportSheets[2].Detail);
    }

    [Fact]
    public async Task Nearby_reads_again_at_export_when_tab_readings_predate_the_test()
    {
        var h = new Harness();
        var before = h.Source.Info.StartedAt.AddMinutes(-1);
        h.LastTargets = Targets(before);
        h.LastWifi = NoAdapter(before);

        var r = await h.Capture.CaptureAsync(h.Source, CancellationToken.None);

        Assert.Equal(NearbyCaptureOrigin.AtExport, r.Targets);
        Assert.Equal(NearbyCaptureOrigin.AtExport, r.Wifi);
        Assert.Equal(1, h.TargetsProvider.Calls);
        Assert.Equal([false], h.Wifi.Refreshes);   // analyse, sans balayage
        Assert.Equal("192.168.1.1", r.Snapshot.Targets!.Targets[0].Address.ToString());
        Assert.Null(r.Snapshot.TargetsNote);
        Assert.Contains("au moment de l'export", h.Vm.ReportSheets[2].Detail);
    }

    [Fact]
    public async Task Nearby_reading_after_a_stopped_test_is_not_reused()
    {
        var start = DateTimeOffset.Now.AddHours(-2);
        var h = new Harness(Source(state: SessionState.Stopped, start: start));
        h.LastTargets = Targets(start.AddMinutes(30));   // après la fin (26 s de test)
        h.LastWifi = NoAdapter(start.AddSeconds(10));    // pendant

        var r = await h.Capture.CaptureAsync(h.Source, CancellationToken.None);

        Assert.Equal(NearbyCaptureOrigin.AtExport, r.Targets);
        Assert.Equal(NearbyCaptureOrigin.DuringTest, r.Wifi);
    }

    [Fact]
    public async Task Nearby_timeout_is_written_in_clear_and_never_blocks()
    {
        var h = new Harness(timeout: TimeSpan.FromMilliseconds(200));
        h.TargetsProvider.Gate = new TaskCompletionSource();   // ne répond jamais
        h.Wifi.Gate = new TaskCompletionSource();

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var r = await h.Capture.CaptureAsync(h.Source, CancellationToken.None);

        Assert.True(watch.ElapsedMilliseconds < 3_000);
        Assert.Equal(NearbyCaptureOrigin.TimedOut, r.Targets);
        Assert.Equal(NearbyCaptureOrigin.TimedOut, r.Wifi);
        Assert.Null(r.Snapshot.Targets);
        Assert.Null(r.Snapshot.Wifi);
        Assert.Equal("délai de 0,2 s dépassé au moment de l'export", r.Snapshot.TargetsNote);
        Assert.Equal(r.Snapshot.TargetsNote, r.Snapshot.WifiNote);
        Assert.True(h.TargetsProvider.LastToken.IsCancellationRequested);   // relevé abandonné
        Assert.Equal("cibles : délai dépassé, Wi-Fi : délai dépassé", r.Describe());
    }

    [Fact]
    public async Task Nearby_capture_is_cancelled_cleanly()
    {
        var h = new Harness();
        h.TargetsProvider.Gate = new TaskCompletionSource();
        using var cts = new CancellationTokenSource();
        var task = h.Capture.CaptureAsync(h.Source, cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.True(h.TargetsProvider.LastToken.IsCancellationRequested);
    }

    // ── Export de bout en bout ───────────────────────────────────────────

    [Fact]
    public async Task Excel_export_writes_the_report_with_nearby_snapshot()
    {
        var h = new Harness();
        h.LastTargets = Targets(h.Source.Info.StartedAt.AddSeconds(5));   // relevé de l'onglet pendant le test
        h.NextPath = PathFor("rapport.xlsx");
        h.Vm.IncludeSummary = true;   // ignoré en Excel

        await h.Vm.ExportCommand.ExecuteAsync(null);

        var result = Assert.Single(h.Closed);
        Assert.NotNull(result);
        Assert.True(result!.Success, result.Detail);
        Assert.Equal([h.NextPath], result.Files);
        Assert.Equal(ExportFileFormat.Excel, h.Picks[0].Format);
        Assert.EndsWith(".xlsx", h.Picks[0].Name);
        Assert.False(File.Exists(Path.ChangeExtension(h.NextPath, ".txt")));
        Assert.Equal(0, h.TargetsProvider.Calls);
        Assert.Equal([false], h.Wifi.Refreshes);   // Wi-Fi jamais analysé dans l'onglet → analyse à l'export

        using var reader = new XlsxTestReader(h.NextPath);
        Assert.Equal(
            [XlsxReportExporter.RecapSheet, XlsxReportExporter.PathSheet, XlsxReportExporter.NearbySheet],
            reader.Sheets().Select(s => s.Name));
        var nearby = AllText(reader, 3);
        Assert.Contains("192.168.1.254", nearby);
        Assert.Contains("(pendant le test)", nearby);
        Assert.Contains("(au moment de l'export)", nearby);
        Assert.Contains("Aucune carte Wi-Fi", nearby);
        Assert.Contains("dns.google", AllText(reader, 1));
        Assert.False(h.Vm.IsExporting);
    }

    [Fact]
    public async Task Excel_export_with_raw_data_adds_the_data_sheet()
    {
        var h = new Harness { };
        h.NextPath = PathFor("avec-donnees.xlsx");
        h.Vm.IncludeRawData = true;
        await h.Vm.ExportCommand.ExecuteAsync(null);

        Assert.True(h.Closed.Single()!.Success);
        using var reader = new XlsxTestReader(h.NextPath);
        Assert.Equal(4, reader.Sheets().Count);
        Assert.Equal(XlsxReportExporter.DataSheet, reader.Sheets()[3].Name);
        var dataRows = reader.Sheet(4).Descendants(XlsxTestReader.Main + "row").Count();
        Assert.Equal(1 + 210, dataRows);
    }

    [Fact]
    public async Task Csv_export_writes_csv_and_summary_as_in_lot_15()
    {
        var h = new Harness(format: ExportFileFormat.Csv);
        h.NextPath = PathFor("donnees.csv");
        await h.Vm.ExportCommand.ExecuteAsync(null);

        var result = h.Closed.Single()!;
        Assert.True(result.Success, result.Detail);
        Assert.Equal(2, result.Files.Count);
        Assert.Equal(ExportFileFormat.Csv, h.Picks[0].Format);
        Assert.EndsWith(".csv", h.Picks[0].Name);
        var lines = File.ReadAllLines(h.NextPath, Encoding.UTF8);
        Assert.StartsWith("horodatage;decalage_ms;type", lines[0].TrimStart('﻿'));
        Assert.Equal(1 + 210, lines.Length);
        Assert.Equal("résumé de test", File.ReadAllText(Path.ChangeExtension(h.NextPath, ".txt")).TrimStart('﻿'));
        Assert.Equal(0, h.TargetsProvider.Calls);   // pas de relevé pour le CSV
        Assert.Empty(h.Wifi.Refreshes);
        Assert.Equal("Export enregistré : donnees.csv + résumé .txt (210 lignes)", MainWindowViewModel.SavedMessage(result));
    }

    [Fact]
    public async Task Export_uses_the_snapshot_taken_at_click()
    {
        var h = new Harness(format: ExportFileFormat.Csv);
        h.Recapture = () => Source(150);   // le test a continué
        h.NextPath = PathFor("repris.csv");
        h.Vm.IncludeSummary = false;
        await h.Vm.ExportCommand.ExecuteAsync(null);

        Assert.Equal(1 + 150 + 2 + 90, File.ReadAllLines(h.NextPath).Length);
    }

    [Fact]
    public async Task Cancel_during_nearby_reading_closes_without_file()
    {
        var h = new Harness();
        h.TargetsProvider.Gate = new TaskCompletionSource();
        h.NextPath = PathFor("annule.xlsx");

        var task = h.Vm.ExportCommand.ExecuteAsync(null);
        await WaitUntil(() => h.Vm.IsExporting);
        Assert.Equal("Relevé des réseaux à proximité…", h.Vm.ProgressText);
        Assert.True(h.Vm.IsProgressIndeterminate);
        Assert.True(h.Vm.CancelIfExporting());   // la croix
        await task;

        Assert.Equal([null], h.Closed);
        Assert.False(File.Exists(h.NextPath));
        Assert.Empty(Directory.GetFiles(_dir));
        Assert.True(h.TargetsProvider.LastToken.IsCancellationRequested);
        Assert.False(h.Vm.IsExporting);
    }

    [Fact]
    public async Task Closing_the_save_dialog_cancels_the_nearby_reading_and_keeps_the_window()
    {
        var h = new Harness();
        h.TargetsProvider.Gate = new TaskCompletionSource();
        h.NextPath = null;   // boîte annulée

        await h.Vm.ExportCommand.ExecuteAsync(null);

        Assert.Empty(h.Closed);
        Assert.Equal(1, h.TargetsProvider.Calls);   // lancé dès le clic
        Assert.True(h.TargetsProvider.LastToken.IsCancellationRequested);
        Assert.True(h.Vm.ExportCommand.CanExecute(null));
    }

    [Fact]
    public async Task Abandon_when_the_window_closes_cancels_the_reading()
    {
        var h = new Harness();
        h.TargetsProvider.Gate = new TaskCompletionSource();
        h.PickGate = new TaskCompletionSource();
        h.NextPath = PathFor("ferme.xlsx");

        var task = h.Vm.ExportCommand.ExecuteAsync(null);
        await WaitUntil(() => h.TargetsProvider.Calls == 1);
        h.Vm.Abandon();
        h.PickGate.SetResult();
        await task;

        Assert.True(h.TargetsProvider.LastToken.IsCancellationRequested);
        Assert.False(File.Exists(h.NextPath));
    }

    [Fact]
    public async Task Write_error_is_returned_and_translated()
    {
        var h = new Harness();
        h.NextPath = Path.Combine(_dir, "absent", "rapport.xlsx");   // dossier inexistant
        await h.Vm.ExportCommand.ExecuteAsync(null);

        var result = h.Closed.Single()!;
        Assert.False(result.Success);
        Assert.NotEqual(ExportError.Cancelled, result.Error);
        Assert.NotNull(result.Detail);
        Assert.StartsWith("Export impossible", MainWindowViewModel.ExportErrorMessage(result.Error));
        Assert.Empty(Directory.GetFiles(_dir, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Too_many_rows_on_return_keeps_the_window_open_with_the_banner()
    {
        var h = new Harness(maxDataRows: 250);
        h.Vm.IncludeRawData = true;   // 210 lignes : sous la limite à l'ouverture
        Assert.True(h.Vm.ExportCommand.CanExecute(null));
        h.Recapture = () => Source(400);   // le test a continué : > 250
        h.NextPath = PathFor("trop.xlsx");

        await h.Vm.ExportCommand.ExecuteAsync(null);

        Assert.Empty(h.Closed);
        Assert.False(File.Exists(h.NextPath));
        Assert.True(h.Vm.ExceedsLimit);
        Assert.NotNull(h.Vm.ExportMessage);
        Assert.False(h.Vm.ExportCommand.CanExecute(null));

        h.Vm.IncludeRawData = false;
        Assert.True(h.Vm.ExportCommand.CanExecute(null));
        Assert.Contains("Données brutes", MainWindowViewModel.ExportErrorMessage(ExportError.TooManyRows));
    }

    [Fact]
    public void Saved_message_for_a_report_has_no_summary()
    {
        var r = new ExportResult(ExportError.None, [Path.Combine("x", "PacketWatch_8.8.8.8.xlsx")], 1234);
        Assert.Equal($"Export enregistré : PacketWatch_8.8.8.8.xlsx ({DisplayFormat.Count(1234)} lignes)", MainWindowViewModel.SavedMessage(r));
    }

    [Fact]
    public void Missing_extension_is_added_by_the_window()
    {
        Assert.Equal("rapport.xlsx", ExportWindow.EnsureExtension("rapport", ".xlsx"));
        Assert.Equal("rapport.xlsx", ExportWindow.EnsureExtension("rapport.xlsx", ".xlsx"));
        Assert.Equal("donnees.csv", ExportWindow.EnsureExtension("donnees.csv", ".xlsx"));
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.ElapsedMilliseconds > 5_000) throw new TimeoutException();
            await Task.Delay(10);
        }
    }
}

using System.Net;
using PacketWatch.App.ViewModels;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Export;
using PacketWatch.Core.Host;
using PacketWatch.Core.Multi;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Tests.Export.Xlsx;
using PacketWatch.Core.Tests.Lot26;
using PacketWatch.Core.Tests.Lot30;
using PacketWatch.Core.Wifi;

namespace PacketWatch.Core.Tests.Lot32;

/// <summary>Lot 32 (plan V3 §A4) : fenêtre d'export par onglet (test / multi-cibles), fermeture avec export, « Tout exporter… ».</summary>
public sealed class ExportAppTests : IDisposable
{
    private static readonly SourceInterface Ethernet = new(
        "{11111111-1111-1111-1111-111111111111}", 13, "Ethernet", "Realtek PCIe GbE", InterfaceKind.Ethernet, [IPAddress.Parse("192.168.1.50")]);

    private static readonly SourceInterface Wifi2 = new(
        "{22222222-2222-2222-2222-222222222222}", 21, "Wi-Fi 2", "Clé USB 5 GHz", InterfaceKind.WiFi, [IPAddress.Parse("192.168.50.12")]);

    private readonly string _dir = Directory.CreateTempSubdirectory("pw-lot32-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    // ── Faux ─────────────────────────────────────────────────────────────

    private sealed class CountingTargets : INearbyTargetsProvider
    {
        public int Calls;
        public bool Block { get; set; }

        public Task<NearbyTargetsSnapshot> GetTargetsAsync(IPAddress? reference, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            if (Block) return new TaskCompletionSource<NearbyTargetsSnapshot>().Task.WaitAsync(cancellationToken);
            return Task.FromResult(new NearbyTargetsSnapshot(DateTimeOffset.Now.AddHours(-1), null, []));   // jamais « pendant le test »
        }
    }

    private sealed class CountingWifi : IWifiScanner
    {
        public int Calls;

        public Task<WifiScanResult> ScanAsync(bool refresh, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(WifiScanResult.Unavailable(WifiAvailability.NoAdapter, DateTimeOffset.Now.AddHours(-1)));
        }
    }

    private sealed class Harness
    {
        public TestTabsTests.FakeFactory Tests { get; } = new();
        public FakeMultiFactory Multi { get; } = new();
        public CountingTargets Targets { get; } = new();
        public CountingWifi Wifi { get; } = new();
        public List<ExportViewModel> Windows { get; } = [];
        public Func<ExportViewModel, Task<ExportResult?>> OnShow { get; set; }
        public string? Folder { get; set; }
        public MainWindowViewModel Vm { get; }

        public Harness(string? folder, bool withExport = true, bool withFolderPicker = true, XlsxMultiReportExporter? multiReport = null)
        {
            Folder = folder;
            OnShow = _ => Task.FromResult<ExportResult?>(new ExportResult(ExportError.None, ["/tmp/x.xlsx"], 20));
            Vm = new MainWindowViewModel(Tests, a => a(),
                withExport ? vm => { Windows.Add(vm); return OnShow(vm); } : null,
                Targets, Wifi, null, new TestTabsTests.StubCatalog(true, Ethernet, Wifi2), Multi,
                withFolderPicker ? () => Task.FromResult(Folder) : null, multiReport);
        }

        public async Task<TestTabViewModel> Test(string destination, SourceInterface? card = null)
        {
            var tab = Vm.OpenTestTab(destination, card)!;
            await tab.StartCommand.ExecuteAsync(null);
            return tab;
        }

        public async Task<(MultiTargetTabViewModel Tab, FakeMultiSession Session)> MultiTab(string destination = "8.8.8.8", int rounds = 30,
                                                                                         SourceInterface? card = null)
        {
            var tab = Vm.OpenMultiTab(destination, card)!;
            await tab.StartCommand.ExecuteAsync(null);
            var s = Multi.Sessions[^1];
            s.Rounds(rounds);
            return (tab, s);
        }
    }

    private static FakeMultiSession StartedMulti(int rounds, string destination = "8.8.8.8")
    {
        var s = new FakeMultiSession(new MultiTargetOptions(destination), StartError.None);
        s.StartAsync().GetAwaiter().GetResult();
        s.Rounds(rounds);
        return s;
    }

    private static XlsxMultiReportExporter SmallReport(int maxDataRows, int maxRowsPerFile = 1_000_000) =>
        new(null, null, null, null, null, null, maxDataRows, maxRowsPerFile);

    private static ExportViewModel MultiWindow(FakeMultiSession s, XlsxMultiReportExporter? report = null,
                                               ExportFileFormat format = ExportFileFormat.Excel)
    {
        report ??= new XlsxMultiReportExporter();
        return new ExportViewModel(report, report.Capture(s)!, () => report.Capture(s), format);
    }

    private static async Task<ExportResult?> RunExport(ExportViewModel vm, string path)
    {
        var closed = new TaskCompletionSource<ExportResult?>();
        vm.CloseRequested += (_, r) => closed.TrySetResult(r);
        vm.PickPathAsync = (_, _) => Task.FromResult<string?>(path);
        await vm.ExportCommand.ExecuteAsync(null);
        return closed.Task.IsCompleted ? await closed.Task : null;
    }

    private static IReadOnlyList<string> SheetNames(string path)
    {
        using var reader = new XlsxTestReader(path);
        return [.. reader.Sheets().Select(s => s.Name)];
    }

    // ── A. Fenêtre d'export : multi-cibles ───────────────────────────────

    [Fact]
    public async Task Multi_window_has_title_sheets_and_multi_file_name()
    {
        var h = new Harness(_dir);
        var (tab, _) = await h.MultiTab("8.8.8.8", 30, Ethernet);
        await tab.ExportCommand.ExecuteAsync(null);

        var vm = Assert.Single(h.Windows);
        Assert.True(vm.IsMulti);
        Assert.Equal("Exporter : 8.8.8.8 · Ethernet", vm.Title);
        Assert.False(vm.ShowContent);
        Assert.False(vm.ShowSummaryOption);
        Assert.Equal([XlsxMultiReportExporter.RecapSheet, XlsxMultiReportExporter.LanesSheet, ExportNames.HostSheet,
                      XlsxMultiReportExporter.DataSheet], vm.ReportSheets.Select(s => s.Name));
        Assert.DoesNotContain(vm.ReportSheets, s => s.Name == XlsxReportExporter.NearbySheet);
        Assert.Contains("non fourni", vm.ReportSheets[2].Detail);   // pas de relevé du poste
        Assert.False(vm.ReportSheets[3].IsIncluded);
        Assert.StartsWith("PacketWatch_multi_8.8.8.8_", vm.FileNameText);
        Assert.EndsWith(".xlsx", vm.FileNameText);
        Assert.Contains(XlsxMultiReportExporter.DataColumns[4], vm.Columns.Select(c => c.Name));   // « cible »
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public void Multi_window_estimate_matches_the_core_and_counts_data_rows()
    {
        var s = StartedMulti(130);
        var report = new XlsxMultiReportExporter();
        var vm = MultiWindow(s, report);

        var source = report.Capture(s)!;
        Assert.Equal(report.Estimate(source, new ExportOptions()).GridRows, vm.CurrentReportEstimate.GridRows);
        Assert.Contains("4 cibles", vm.EstimateText);
        Assert.True(vm.ExportCommand.CanExecute(null));

        vm.IncludeRawData = true;
        Assert.True(vm.CurrentReportEstimate.DataRows >= 130 * 4);
        Assert.Contains("Données :", vm.EstimateText);
        Assert.True(vm.ReportSheets[3].IsIncluded);
        Assert.True(vm.ShowColumns);
    }

    [Fact]
    public void Multi_window_data_over_excel_limit_shows_banner_and_disables_export()
    {
        var vm = MultiWindow(StartedMulti(100), SmallReport(150));
        Assert.False(vm.ExceedsLimit);

        vm.IncludeRawData = true;   // 400 lignes > 150
        Assert.True(vm.ExceedsLimit);
        Assert.False(vm.ShowSplitOption);
        Assert.Contains("limite d'Excel", vm.LimitText);
        Assert.False(vm.ExportCommand.CanExecute(null));

        vm.IncludeRawData = false;
        Assert.False(vm.ExceedsLimit);
        Assert.True(vm.ExportCommand.CanExecute(null));
    }

    [Fact]
    public async Task Multi_window_too_many_rows_on_return_keeps_window_open()
    {
        var s = StartedMulti(100);
        var vm = MultiWindow(s, SmallReport(600));
        vm.IncludeRawData = true;   // 400 lignes à l'ouverture
        Assert.True(vm.ExportCommand.CanExecute(null));

        s.Rounds(100);              // le diagnostic a continué : 800 lignes au clic
        var closed = false;
        vm.CloseRequested += (_, _) => closed = true;
        var path = Path.Combine(_dir, "m.xlsx");
        vm.PickPathAsync = (_, _) => Task.FromResult<string?>(path);
        await vm.ExportCommand.ExecuteAsync(null);

        Assert.False(closed);
        Assert.False(File.Exists(path));
        Assert.True(vm.ExceedsLimit);
        Assert.Contains("le diagnostic a continué", vm.ExportMessage);
        Assert.False(vm.ExportCommand.CanExecute(null));
    }

    [Fact]
    public async Task Multi_window_csv_french_then_international()
    {
        var vm = MultiWindow(StartedMulti(20), format: ExportFileFormat.Csv);
        Assert.True(vm.IsCsv);
        Assert.False(vm.ShowPreview);
        Assert.True(vm.ShowSheets);
        Assert.Equal("Contenu du fichier", vm.SheetsHeader);
        Assert.EndsWith(".csv", vm.FileNameText);
        Assert.True(vm.ShowSplitOption);
        Assert.False(vm.ExceedsLimit);

        var fr = Path.Combine(_dir, "fr.csv");
        var result = await RunExport(vm, fr);
        Assert.True(result?.Success);
        var header = File.ReadLines(fr).First();
        Assert.Contains(";cible;", header);
        Assert.EndsWith(";origine", header);

        var vm2 = MultiWindow(StartedMulti(20), format: ExportFileFormat.Csv);
        vm2.IsInternational = true;
        var intl = Path.Combine(_dir, "intl.csv");
        Assert.True((await RunExport(vm2, intl))?.Success);
        Assert.Contains(",cible,", File.ReadLines(intl).First());
    }

    [Fact]
    public async Task Multi_window_csv_over_limit_can_split_into_numbered_files()
    {
        var vm = MultiWindow(StartedMulti(60), SmallReport(100, 100), ExportFileFormat.Csv);   // 240 lignes
        Assert.True(vm.ExceedsLimit);
        Assert.True(vm.ShowSplitOption);
        Assert.Contains("Découper en 3 fichiers", vm.SplitText);

        vm.SplitFiles = true;
        Assert.Contains("_1.csv … _3.csv", vm.FileNameText);
        var result = await RunExport(vm, Path.Combine(_dir, "split.csv"));
        Assert.True(result?.Success);
        Assert.Equal(3, result!.Files.Count);
        Assert.All(result.Files, f => Assert.True(File.Exists(f)));
    }

    // ── A. Fenêtre d'export : test (onglet « Poste ») ────────────────────

    [Fact]
    public async Task Test_window_has_title_with_card_and_host_line()
    {
        var h = new Harness(_dir);
        var tab = await h.Test("10.0.0.1", Wifi2);
        await tab.ExportCommand.ExecuteAsync(null);

        var vm = Assert.Single(h.Windows);
        Assert.False(vm.IsMulti);
        Assert.True(vm.ShowContent);
        Assert.Equal("Exporter : 10.0.0.1 · Wi-Fi 2", vm.Title);
        Assert.Equal(ExportNames.HostSheet, vm.ReportSheets[3].Name);
        Assert.Contains("non fourni", vm.ReportSheets[3].Detail);
        Assert.Equal(XlsxReportExporter.DataSheet, vm.ReportSheets[4].Name);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public void Host_line_describes_no_host_events_and_missing_monitor()
    {
        Assert.Contains("--no-host", ExportViewModel.HostLine(HostExportSnapshot.Off, new ExportOptions()).Detail);
        Assert.True(ExportViewModel.HostLine(HostExportSnapshot.Off, new ExportOptions()).IsIncluded);

        var missing = ExportViewModel.HostLine(null, new ExportOptions());
        Assert.False(missing.IsIncluded);
        Assert.Contains("non fourni", missing.Detail);

        var ev = new HostEvent(DateTimeOffset.Now, HostEventKind.LinkDown, "id");
        var host = new HostExportSnapshot(null, null, [ev, ev with { Kind = HostEventKind.LinkUp }], null);
        var line = ExportViewModel.HostLine(host, new ExportOptions());
        Assert.Contains("2 événements", line.Detail);
        Assert.False(ExportViewModel.HostLine(host, new ExportOptions { IncludeHost = false }).IsIncluded);
    }

    [Fact]
    public void Title_falls_back_to_address_and_automatic()
    {
        var info = new SessionInfo("  ", IPAddress.Parse("1.2.3.4"), ThresholdProfile.Internet, DateTimeOffset.Now, null);
        Assert.Equal("Exporter : 1.2.3.4 · Automatique", ExportViewModel.TitleFor(info));
    }

    // ── B. Export d'un multi-cibles depuis l'onglet et le bandeau ────────

    [Fact]
    public async Task Multi_tab_export_success_marks_saved_and_shows_confirmation()
    {
        var h = new Harness(_dir);
        var (tab, s) = await h.MultiTab();
        Assert.True(tab.CanExportNow);
        h.Vm.Shared.ExportFormat = ExportFileFormat.Csv;
        h.OnShow = vm =>
        {
            Assert.True(vm.IsCsv);   // format commun aux onglets
            vm.IsExcel = true;
            return Task.FromResult<ExportResult?>(new ExportResult(ExportError.None, [Path.Combine(_dir, "a.xlsx")], 120));
        };

        await tab.ExportCommand.ExecuteAsync(null);
        Assert.True(s.IsSaved);
        Assert.StartsWith("Exporté", tab.ExportLabel);
        Assert.Contains("Export enregistré : a.xlsx", tab.Info);
        Assert.Equal(ExportFileFormat.Excel, h.Vm.Shared.ExportFormat);
        Assert.False(tab.NeedsCloseConfirmation && !tab.IsActive);
        await h.Vm.DisposeAsync();
    }

    [Theory]
    [InlineData(ExportError.AccessDenied, "accès refusé")]
    [InlineData(ExportError.DiskFull, "disque est plein")]
    [InlineData(ExportError.TooManyRows, "limite d'Excel")]
    [InlineData(ExportError.NothingToExport, "Rien à exporter")]
    [InlineData(ExportError.Unexpected, "erreur inattendue")]
    public async Task Multi_tab_export_errors_are_shown_cleanly(ExportError error, string text)
    {
        var h = new Harness(_dir) { OnShow = _ => Task.FromResult<ExportResult?>(new ExportResult(error, [], 0, "détail technique")) };
        var (tab, s) = await h.MultiTab();
        await tab.ExportCommand.ExecuteAsync(null);

        Assert.False(s.IsSaved);
        Assert.Contains(text, tab.LastError);
        Assert.DoesNotContain("détail technique", tab.LastError);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Closing_a_multi_offers_export_and_closes_only_after_a_saved_file()
    {
        var h = new Harness(_dir) { OnShow = _ => Task.FromResult<ExportResult?>(null) };   // d'abord annulé
        var (tab, s) = await h.MultiTab();
        await h.Vm.CloseTabCommand.ExecuteAsync(tab);
        Assert.Same(tab, h.Vm.PendingClose);
        Assert.True(h.Vm.PendingCloseCanExport);
        Assert.True(h.Vm.ConfirmCloseExportCommand.CanExecute(null));

        await h.Vm.ConfirmCloseExportCommand.ExecuteAsync(null);   // annulé : onglet et question conservés
        Assert.Contains(tab, h.Vm.Tabs);
        Assert.Same(tab, h.Vm.PendingClose);

        h.OnShow = _ => Task.FromResult<ExportResult?>(new ExportResult(ExportError.IoError, [], 0));
        await h.Vm.ConfirmCloseExportCommand.ExecuteAsync(null);   // échec : idem, message propre
        Assert.Contains(tab, h.Vm.Tabs);
        Assert.Contains("erreur d'écriture", tab.LastError);

        h.OnShow = _ => Task.FromResult<ExportResult?>(new ExportResult(ExportError.None, [Path.Combine(_dir, "b.xlsx")], 10));
        await h.Vm.ConfirmCloseExportCommand.ExecuteAsync(null);
        Assert.DoesNotContain(tab, h.Vm.Tabs);
        Assert.Null(h.Vm.PendingClose);
        Assert.True(s.IsSaved);
        Assert.True(s.Disposed);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Stopped_and_exported_multi_closes_without_question()
    {
        var h = new Harness(_dir);
        var (tab, s) = await h.MultiTab();
        await tab.StopCommand.ExecuteAsync(null);
        await tab.ExportCommand.ExecuteAsync(null);
        Assert.True(s.IsSaved);

        await h.Vm.CloseTabCommand.ExecuteAsync(tab);
        Assert.Null(h.Vm.PendingClose);
        Assert.DoesNotContain(tab, h.Vm.Tabs);
        await h.Vm.DisposeAsync();
    }

    // ── C. Tout exporter… ────────────────────────────────────────────────

    [Fact]
    public async Task Export_all_is_disabled_without_a_started_tab_or_folder_picker()
    {
        var h = new Harness(_dir);
        Assert.False(h.Vm.CanExportAll);
        Assert.False(h.Vm.ExportAllCommand.CanExecute(null));
        Assert.Equal(MainWindowViewModel.ExportAllDisabledTooltip, h.Vm.ExportAllTooltip);

        var tab = h.Vm.OpenTestTab("10.0.0.1", null)!;   // ouvert, pas démarré
        Assert.False(h.Vm.CanExportAll);
        await tab.StartCommand.ExecuteAsync(null);
        Assert.True(h.Vm.CanExportAll);
        Assert.True(h.Vm.ExportAllCommand.CanExecute(null));

        await h.Vm.CloseTabCommand.ExecuteAsync(tab);
        await h.Vm.ConfirmCloseDiscardCommand.ExecuteAsync(null);
        Assert.False(h.Vm.CanExportAll);

        var none = new Harness(_dir, withFolderPicker: false);
        await none.Test("10.0.0.1");
        Assert.False(none.Vm.CanExportAll);
        await h.Vm.DisposeAsync();
        await none.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Export_all_writes_one_excel_file_per_tab_with_default_settings_and_marks_saved()
    {
        var h = new Harness(_dir);
        var t1 = await h.Test("10.0.0.1");
        var t2 = await h.Test("10.0.0.2", Ethernet);
        var (m, ms) = await h.MultiTab("8.8.8.8", 40);

        await h.Vm.ExportAllCommand.ExecuteAsync(null);

        var files = Directory.GetFiles(_dir).Select(Path.GetFileName).Order().ToArray();
        Assert.Equal(3, files.Length);
        Assert.All(files, f => Assert.EndsWith(".xlsx", f));
        Assert.Contains(files, f => f!.StartsWith("PacketWatch_10.0.0.1_", StringComparison.Ordinal));
        Assert.Contains(files, f => f!.StartsWith("PacketWatch_10.0.0.2_", StringComparison.Ordinal));
        Assert.Contains(files, f => f!.StartsWith("PacketWatch_multi_8.8.8.8_", StringComparison.Ordinal));

        var test = Directory.GetFiles(_dir, "PacketWatch_10.0.0.1_*")[0];
        Assert.DoesNotContain(XlsxReportExporter.DataSheet, SheetNames(test));       // réglages par défaut : sans « Données »
        Assert.Contains(XlsxReportExporter.NearbySheet, SheetNames(test));
        var multi = Directory.GetFiles(_dir, "PacketWatch_multi_*")[0];
        Assert.Equal([XlsxMultiReportExporter.RecapSheet, XlsxMultiReportExporter.LanesSheet], SheetNames(multi));

        Assert.True(h.Tests.Sessions[0].IsSaved);
        Assert.True(h.Tests.Sessions[1].IsSaved);
        Assert.True(ms.IsSaved);
        Assert.Contains("Export enregistré", t1.Info);
        Assert.Contains("Export enregistré", m.Info);
        Assert.Contains("3 fichiers enregistrés, 0 échec", h.Vm.ExportAllMessage);
        Assert.False(h.Vm.ExportAllHasFailures);
        Assert.False(h.Vm.IsExportingAll);
        Assert.Empty(h.Windows);   // aucune fenêtre d'export ouverte
        Assert.NotNull(t2);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Export_all_suffixes_duplicate_and_existing_names()
    {
        var h = new Harness(_dir);
        await h.Test("10.0.0.1");
        await h.Test("10.0.0.1", Ethernet);   // même destination : même nom proposé

        var source = new CsvExporter().Capture(h.Tests.Sessions[0])!;
        var proposed = new XlsxReportExporter().SuggestFileName(source.Info);
        File.WriteAllText(Path.Combine(_dir, proposed), "existant");

        var summary = await h.Vm.ExportAllToAsync(_dir);
        Assert.Equal(2, summary.Saved);
        var stem = Path.GetFileNameWithoutExtension(proposed);
        Assert.Equal("existant", File.ReadAllText(Path.Combine(_dir, proposed)));   // jamais écrasé
        Assert.True(File.Exists(Path.Combine(_dir, $"{stem}_2.xlsx")));
        Assert.True(File.Exists(Path.Combine(_dir, $"{stem}_3.xlsx")));
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public void Unique_path_skips_used_names_and_existing_files()
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Assert.Equal(Path.Combine(_dir, "a.csv"), MainWindowViewModel.UniquePath(_dir, "a.csv", used));
        Assert.Equal(Path.Combine(_dir, "A_2.csv"), MainWindowViewModel.UniquePath(_dir, "A.csv", used));   // « a.csv » déjà pris
        Directory.CreateDirectory(Path.Combine(_dir, "b.xlsx"));
        Assert.Equal(Path.Combine(_dir, "b_2.xlsx"), MainWindowViewModel.UniquePath(_dir, "b.xlsx", used));
    }

    [Fact]
    public async Task Export_all_uses_the_last_chosen_format_for_every_file()
    {
        var h = new Harness(_dir);
        await h.Test("10.0.0.1");
        await h.MultiTab("8.8.8.8", 10);
        h.Vm.Shared.ExportFormat = ExportFileFormat.Csv;
        var (targets, wifi) = (h.Targets.Calls, h.Wifi.Calls);   // relevés de l'onglet d'accueil au lancement

        var summary = await h.Vm.ExportAllToAsync(_dir);
        Assert.Equal(2, summary.Saved);
        Assert.All(Directory.GetFiles(_dir), f => Assert.EndsWith(".csv", f));
        Assert.Empty(Directory.GetFiles(_dir, "*.txt"));   // pas de résumé
        Assert.Equal(targets, h.Targets.Calls);            // CSV : pas de « Réseaux à proximité »
        Assert.Equal(wifi, h.Wifi.Calls);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Export_all_takes_nearby_once_and_shares_it_between_test_files()
    {
        var h = new Harness(_dir);
        await h.Test("10.0.0.1");
        await h.Test("10.0.0.2");
        await h.Test("10.0.0.3");
        await h.MultiTab();
        var (targets, wifi) = (h.Targets.Calls, h.Wifi.Calls);   // relevés de l'onglet d'accueil au lancement

        var summary = await h.Vm.ExportAllToAsync(_dir);
        Assert.Equal(4, summary.Saved);
        Assert.Equal(targets + 1, h.Targets.Calls);   // un seul relevé pour les 3 fichiers de test
        Assert.Equal(wifi + 1, h.Wifi.Calls);
        Assert.Contains(h.Vm.LastExportAllLog, l => l.Contains("partagé par 3 fichier(s) de test", StringComparison.Ordinal));
        foreach (var f in Directory.GetFiles(_dir, "PacketWatch_10.*"))
        {
            Assert.Contains(XlsxReportExporter.NearbySheet, SheetNames(f));
        }

        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Export_all_cancel_keeps_written_files_and_leaves_no_temporary()
    {
        var h = new Harness(_dir);
        await h.Test("10.0.0.1");
        await h.Test("10.0.0.2");
        await h.Test("10.0.0.3");
        h.Vm.ExportAllFileStarting = i =>
        {
            if (i == 1) h.Vm.CancelExportAllCommand.Execute(null);
        };

        var summary = await h.Vm.ExportAllToAsync(_dir);
        Assert.True(summary.Cancelled);
        Assert.Equal(1, summary.Saved);
        var files = Directory.GetFiles(_dir);
        Assert.Single(files);
        Assert.StartsWith("PacketWatch_10.0.0.1_", Path.GetFileName(files[0]));
        Assert.True(h.Tests.Sessions[0].IsSaved);
        Assert.False(h.Tests.Sessions[1].IsSaved);
        Assert.Contains("annulé", h.Vm.ExportAllMessage);
        Assert.Contains("1 fichier enregistré", h.Vm.ExportAllMessage);
        Assert.False(h.Vm.IsExportingAll);
        Assert.True(h.Vm.CanExportAll);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Export_all_cancel_during_nearby_writes_nothing()
    {
        var h = new Harness(_dir);
        h.Targets.Block = true;
        await h.Test("10.0.0.1");
        var run = h.Vm.ExportAllToAsync(_dir);
        Assert.True(h.Vm.IsExportingAll);
        Assert.True(h.Vm.ExportAllProgressText.Contains("réseaux à proximité", StringComparison.Ordinal), h.Vm.ExportAllProgressText);
        h.Vm.CancelExportAllCommand.Execute(null);

        var summary = await run;
        Assert.True(summary.Cancelled);
        Assert.Equal(0, summary.Saved);
        Assert.Empty(Directory.GetFiles(_dir));
        Assert.False(h.Tests.Sessions[0].IsSaved);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Export_all_partial_failure_is_counted_and_others_are_written()
    {
        var h = new Harness(_dir);
        await h.Test("10.0.0.1");
        var (_, broken) = await h.MultiTab("8.8.8.8", 10);
        await h.MultiTab("9.9.9.9", 10);
        broken.ThrowOnSnapshot = true;   // instantané impossible

        var summary = await h.Vm.ExportAllToAsync(_dir);
        Assert.Equal(2, summary.Saved);
        Assert.Equal(1, summary.Failed);
        Assert.Equal(2, Directory.GetFiles(_dir).Length);
        Assert.False(broken.IsSaved);
        Assert.Contains("2 fichiers enregistrés, 1 échec", h.Vm.ExportAllMessage);
        Assert.True(h.Vm.ExportAllHasFailures);
        Assert.Contains("instantané indisponible", h.Vm.ExportAllMessageTooltip);
        Assert.DoesNotContain("Exception", h.Vm.ExportAllMessageTooltip);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Export_all_writes_one_log_line_per_file_and_a_summary()
    {
        var h = new Harness(_dir);
        var t = await h.Test("10.0.0.1");
        var (m, _) = await h.MultiTab("8.8.8.8", 10);

        await h.Vm.ExportAllToAsync(_dir);
        var log = h.Vm.LastExportAllLog;
        var perFile = log.Where(l => l.Contains("· onglet «", StringComparison.Ordinal)).ToArray();
        Assert.Equal(2, perFile.Length);
        Assert.Contains(perFile, l => l.Contains($"« {t.Title} »", StringComparison.Ordinal) && l.Contains(_dir, StringComparison.Ordinal)
                                      && l.Contains(" lignes", StringComparison.Ordinal) && l.Contains(" ms", StringComparison.Ordinal)
                                      && l.EndsWith("réussi", StringComparison.Ordinal));
        Assert.Contains(perFile, l => l.Contains($"« {m.Title} »", StringComparison.Ordinal));
        Assert.Contains(log, l => l.Contains("2 fichiers enregistrés, 0 échec", StringComparison.Ordinal));
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Export_all_from_the_command_asks_for_a_folder_and_does_nothing_if_cancelled()
    {
        var h = new Harness(null);
        await h.Test("10.0.0.1");
        await h.Vm.ExportAllCommand.ExecuteAsync(null);   // boîte annulée
        Assert.Empty(Directory.GetFiles(_dir));
        Assert.Null(h.Vm.ExportAllMessage);
        Assert.False(h.Tests.Sessions[0].IsSaved);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public void Summary_text_counts_files_failures_skipped_and_cancel()
    {
        Assert.Equal("Tout exporter : 1 fichier enregistré, 0 échec",
            MainWindowViewModel.SummaryText(new ExportAllSummary(1, 0, 0, false, [])));
        Assert.Equal("Tout exporter : 3 fichiers enregistrés, 2 échecs · 1 onglet sans données · annulé (fichiers déjà écrits conservés)",
            MainWindowViewModel.SummaryText(new ExportAllSummary(3, 2, 1, true, [])));
    }
}

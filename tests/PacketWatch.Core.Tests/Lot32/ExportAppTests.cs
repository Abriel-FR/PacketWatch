using System.Net;
using PacketWatch.App.ViewModels;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Export;
using PacketWatch.Core.Host;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Tests.Export.Xlsx;
using PacketWatch.Core.Tests.Lot26;
using PacketWatch.Core.Wifi;

namespace PacketWatch.Core.Tests.Lot32;

/// <summary>Lot 32 (plan V3 §A4) : fenêtre d'export par onglet, fermeture avec export, « Tout exporter… ».</summary>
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
        public CountingTargets Targets { get; } = new();
        public CountingWifi Wifi { get; } = new();
        public List<ExportViewModel> Windows { get; } = [];
        public Func<ExportViewModel, Task<ExportResult?>> OnShow { get; set; }
        public string? Folder { get; set; }
        public MainWindowViewModel Vm { get; }

        public Harness(string? folder, bool withExport = true, bool withFolderPicker = true)
        {
            Folder = folder;
            OnShow = _ => Task.FromResult<ExportResult?>(new ExportResult(ExportError.None, ["/tmp/x.xlsx"], 20));
            Vm = new MainWindowViewModel(Tests, a => a(),
                withExport ? vm => { Windows.Add(vm); return OnShow(vm); } : null,
                Targets, Wifi, null, new TestTabsTests.StubCatalog(true, Ethernet, Wifi2),
                withFolderPicker ? () => Task.FromResult(Folder) : null);
        }

        public async Task<TestTabViewModel> Test(string destination, SourceInterface? card = null)
        {
            var tab = Vm.OpenTestTab(destination, card)!;
            await tab.StartCommand.ExecuteAsync(null);
            return tab;
        }
    }

    private static IReadOnlyList<string> SheetNames(string path)
    {
        using var reader = new XlsxTestReader(path);
        return [.. reader.Sheets().Select(s => s.Name)];
    }

    // ── A. Fenêtre d'export : test (onglet « Poste ») ────────────────────

    [Fact]
    public async Task Test_window_has_title_with_card_and_host_line()
    {
        var h = new Harness(_dir);
        var tab = await h.Test("10.0.0.1", Wifi2);
        await tab.ExportCommand.ExecuteAsync(null);

        var vm = Assert.Single(h.Windows);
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

        await h.Vm.ExportAllCommand.ExecuteAsync(null);

        var files = Directory.GetFiles(_dir).Select(Path.GetFileName).Order().ToArray();
        Assert.Equal(2, files.Length);
        Assert.All(files, f => Assert.EndsWith(".xlsx", f));
        Assert.Contains(files, f => f!.StartsWith("PacketWatch_10.0.0.1_", StringComparison.Ordinal));
        Assert.Contains(files, f => f!.StartsWith("PacketWatch_10.0.0.2_", StringComparison.Ordinal));

        var test = Directory.GetFiles(_dir, "PacketWatch_10.0.0.1_*")[0];
        Assert.DoesNotContain(XlsxReportExporter.DataSheet, SheetNames(test));       // réglages par défaut : sans « Données »
        Assert.Contains(XlsxReportExporter.NearbySheet, SheetNames(test));

        Assert.True(h.Tests.Sessions[0].IsSaved);
        Assert.True(h.Tests.Sessions[1].IsSaved);
        Assert.Contains("Export enregistré", t1.Info);
        Assert.Contains("Export enregistré", t2.Info);
        Assert.Contains("2 fichiers enregistrés, 0 échec", h.Vm.ExportAllMessage);
        Assert.False(h.Vm.ExportAllHasFailures);
        Assert.False(h.Vm.IsExportingAll);
        Assert.Empty(h.Windows);   // aucune fenêtre d'export ouverte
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
        await h.Test("10.0.0.2");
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
        var (targets, wifi) = (h.Targets.Calls, h.Wifi.Calls);   // relevés de l'onglet d'accueil au lancement

        var summary = await h.Vm.ExportAllToAsync(_dir);
        Assert.Equal(3, summary.Saved);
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
        await h.Test("10.0.0.2");
        await h.Test("10.0.0.3");
        var broken = h.Tests.Sessions[1];
        broken.IsBroken = true;   // instantané impossible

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
        var m = await h.Test("10.0.0.2");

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

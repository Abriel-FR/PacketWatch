using System.Net;
using PacketWatch.App;
using PacketWatch.App.ViewModels;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Export;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;
using PacketWatch.Core.Wifi;

namespace PacketWatch.Core.Tests.Lot26;

/// <summary>Lot 26 (plan V3 §A1) : onglets de test — ordre, limite, ouverture / bascule / fermeture, carte, ligne de commande.</summary>
public class TestTabsTests
{
    private static readonly SourceInterface Ethernet = new(
        "{11111111-1111-1111-1111-111111111111}", 13, "Ethernet", "Realtek PCIe GbE", InterfaceKind.Ethernet, [IPAddress.Parse("192.168.1.50")]);

    private static readonly SourceInterface Wifi2 = new(
        "{22222222-2222-2222-2222-222222222222}", 21, "Wi-Fi 2", "TP-Link USB 5 GHz", InterfaceKind.WiFi, [IPAddress.Parse("192.168.50.12")]);

    private static readonly RouteInfo Route = new(IPAddress.Parse("192.168.1.50"), "Ethernet", "Realtek", InterfaceKind.Ethernet);

    // ── Harnais ──────────────────────────────────────────────────────────

    private sealed class Harness
    {
        public FakeFactory Factory { get; } = new();
        public StubCatalog Catalog { get; }
        public List<ExportFileFormat> ExportProposed { get; } = [];
        public ExportResult? ExportOutcome { get; set; } = new(ExportError.None, ["/tmp/x.xlsx"], 20);
        public List<string> OpenedUris { get; } = [];
        public MainWindowViewModel Vm { get; }

        public Harness(bool windows = true, INearbyTargetsProvider? targets = null, IWifiScanner? wifi = null)
        {
            Catalog = new StubCatalog(windows, Ethernet, Wifi2);
            Vm = new MainWindowViewModel(Factory, a => a(), vm =>
            {
                ExportProposed.Add(vm.FileFormat);
                vm.IsCsv = true;
                return Task.FromResult<ExportResult?>(ExportOutcome);
            }, targets ?? new SilentTargets(), wifi ?? new SilentWifi(), OpenedUris.Add, Catalog);
        }

        public async Task<TestTabViewModel> StartedTab(string destination, SourceInterface? card = null)
        {
            var tab = Vm.OpenTestTab(destination, card)!;
            await tab.StartCommand.ExecuteAsync(null);
            return tab;
        }
    }

    internal sealed class StubCatalog(bool windows, params SourceInterface[] cards) : IInterfaceCatalog
    {
        public List<SourceInterface> Cards { get; } = [.. cards];
        public IReadOnlyList<SourceInterface> GetActive() => windows ? [.. Cards] : [];
        public bool SupportsSelection => windows;
    }

    private sealed class SilentTargets : INearbyTargetsProvider
    {
        public Task<NearbyTargetsSnapshot> GetTargetsAsync(IPAddress? reference, CancellationToken cancellationToken) =>
            new TaskCompletionSource<NearbyTargetsSnapshot>().Task.WaitAsync(cancellationToken);
    }

    private sealed class SilentWifi : IWifiScanner
    {
        public Task<WifiScanResult> ScanAsync(bool refresh, CancellationToken cancellationToken) =>
            new TaskCompletionSource<WifiScanResult>().Task.WaitAsync(cancellationToken);
    }

    private sealed class FixedTargets(NearbyTargetsSnapshot snapshot) : INearbyTargetsProvider
    {
        public Task<NearbyTargetsSnapshot> GetTargetsAsync(IPAddress? reference, CancellationToken cancellationToken) =>
            Task.FromResult(snapshot);
    }

    private sealed class FixedWifi(WifiScanResult result) : IWifiScanner
    {
        public Task<WifiScanResult> ScanAsync(bool refresh, CancellationToken cancellationToken) => Task.FromResult(result);
    }

    internal sealed class FakeFactory : IMonitoringSessionFactory
    {
        public List<FakeSession> Sessions { get; } = [];
        public StartError Error { get; set; }

        public IMonitoringSession Create(SessionOptions options)
        {
            var s = new FakeSession(options, Error);
            Sessions.Add(s);
            return s;
        }
    }

    internal sealed class FakeSession(SessionOptions options, StartError error) : IMonitoringSession
    {
        private readonly ResultStore _store = Fill();
        private SessionState _state = SessionState.Idle;

        private static ResultStore Fill()
        {
            var s = new ResultStore();
            for (var i = 0; i < 20; i++)
            {
                s.Append(new ProbeResult(i, i * 200, 0, ProbeStatus.Pending));
                s.Complete(new ProbeResult(i, i * 200, 12, ProbeStatus.Success));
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
        public bool Disposed { get; private set; }
        public void MarkSaved() => IsSaved = true;
        public event EventHandler<ProbeResultEventArgs>? ResultAvailable { add { } remove { } }
        public event EventHandler<SessionStateChangedEventArgs>? StateChanged { add { } remove { } }
        public event EventHandler<SessionMarkerEventArgs>? MarkerAdded { add { } remove { } }
        public event EventHandler<SessionErrorEventArgs>? ErrorOccurred { add { } remove { } }

        public Task<StartError> StartAsync(CancellationToken cancellationToken = default)
        {
            if (error != StartError.None) return Task.FromResult(error);
            var target = IPAddress.TryParse(Options.Destination, out var ip) ? ip : IPAddress.Parse("10.20.30.40");
            Info = new SessionInfo(Options.Destination, target, ThresholdProfile.Internet, DateTimeOffset.Now.AddSeconds(-4), Route);
            _state = SessionState.Running;
            return Task.FromResult(StartError.None);
        }

        public void Pause() { if (_state == SessionState.Running) _state = SessionState.Paused; }
        public void Resume() { if (_state == SessionState.Paused) _state = SessionState.Running; }
        public Task StopAsync() { if (Info is not null) _state = SessionState.Stopped; return Task.CompletedTask; }
        public ValueTask DisposeAsync() { Disposed = true; _state = Info is null ? _state : SessionState.Stopped; return ValueTask.CompletedTask; }
    }

    // ── Ordre et ouverture ───────────────────────────────────────────────

    [Fact]
    public async Task Nearby_tab_is_first_selected_and_not_closable_at_launch()
    {
        var h = new Harness();
        Assert.Single(h.Vm.Tabs);
        Assert.Same(h.Vm.NearbyTab, h.Vm.Tabs[0]);
        Assert.Same(h.Vm.NearbyTab, h.Vm.SelectedTab);
        Assert.True(h.Vm.NearbyTab.IsSelected);
        Assert.False(h.Vm.NearbyTab.IsClosable);
        Assert.Equal("Réseaux à proximité", h.Vm.NearbyTab.Title);
        Assert.Null(h.Vm.CurrentTest);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Help_button_opens_the_included_guide()
    {
        var opened = new List<string>();
        var vm = new MainWindowViewModel(new FakeFactory(), a => a(), null, new SilentTargets(), new SilentWifi(), opened.Add,
            new StubCatalog(true), writeGuide: () => "guide.html");
        vm.OpenGuideCommand.Execute(null);

        Assert.Equal(["guide.html"], opened);
        await vm.DisposeAsync();
    }

    [Fact]
    public async Task Help_button_falls_back_to_the_guide_on_github()
    {
        var h = new Harness();
        h.Vm.OpenGuideCommand.Execute(null);

        Assert.Equal(["https://github.com/Abriel-FR/PacketWatch/blob/main/docs/guide-utilisateur.html"], h.OpenedUris);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task New_test_opens_an_empty_automatic_tab_after_the_others_and_selects_it()
    {
        var h = new Harness();
        await h.StartedTab("8.8.8.8");
        h.Vm.NewTestCommand.Execute(null);

        Assert.Equal(3, h.Vm.Tabs.Count);
        var tab = Assert.IsType<TestTabViewModel>(h.Vm.Tabs[2]);
        Assert.Same(tab, h.Vm.SelectedTab);
        Assert.True(tab.IsSelected);
        Assert.False(h.Vm.Tabs[1].IsSelected);
        Assert.True(tab.WantsFocus);
        Assert.Equal("Nouveau test · Automatique", tab.Title);
        Assert.Null(tab.SourceInterface);
        Assert.Single(h.Factory.Sessions);   // aucun test lancé par « + »
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Tabs_keep_the_opening_order_after_nearby()
    {
        var h = new Harness();
        var a = h.Vm.OpenTestTab("a.local", null)!;
        var b = h.Vm.OpenTestTab("b.local", Ethernet)!;
        var c = h.Vm.OpenTestTab("c.local", null)!;
        Assert.Equal([h.Vm.NearbyTab, a, b, c], h.Vm.Tabs);
        Assert.Equal([a, b, c], h.Vm.TestTabs);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Title_is_destination_and_card_and_follows_the_typed_destination()
    {
        var h = new Harness();
        var tab = h.Vm.OpenTestTab("", Ethernet)!;
        Assert.Equal("Nouveau test · Ethernet", tab.Title);
        tab.Destination = "srv-prod-01";
        Assert.Equal("srv-prod-01 · Ethernet", tab.Title);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Pastille_appears_once_the_test_is_started()
    {
        var h = new Harness();
        var tab = h.Vm.OpenTestTab("8.8.8.8", null)!;
        Assert.False(tab.HasState);
        await tab.StartCommand.ExecuteAsync(null);
        Assert.True(tab.HasState);
        Assert.Equal(StabilityState.Stable, tab.Stability);
        Assert.Contains("en cours", tab.TabTooltip, StringComparison.Ordinal);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Selecting_a_tab_marks_only_that_tab()
    {
        var h = new Harness();
        var a = h.Vm.OpenTestTab("a", null)!;
        var b = h.Vm.OpenTestTab("b", null)!;
        h.Vm.SelectTabCommand.Execute(a);
        Assert.Same(a, h.Vm.SelectedTab);
        Assert.True(a.IsSelected);
        Assert.False(b.IsSelected);
        Assert.False(h.Vm.NearbyTab.IsSelected);
        h.Vm.SelectTabCommand.Execute(h.Vm.NearbyTab);
        Assert.Same(a, h.Vm.CurrentTest);   // dernier onglet de test affiché
        await h.Vm.DisposeAsync();
    }

    // ── Limite de 6 onglets ──────────────────────────────────────────────

    [Fact]
    public async Task Six_test_tabs_at_most_then_plus_is_disabled_with_an_explanation()
    {
        var h = new Harness();
        for (var i = 0; i < 6; i++) Assert.NotNull(h.Vm.OpenTestTab($"10.0.0.{i}", null));

        Assert.False(h.Vm.CanAddTest);
        Assert.False(h.Vm.NewTestCommand.CanExecute(null));
        Assert.Contains("6 onglets de test au plus", h.Vm.AddTestTooltip, StringComparison.Ordinal);
        Assert.Null(h.Vm.OpenTestTab("10.0.0.9", null));
        Assert.Equal(7, h.Vm.Tabs.Count);
        Assert.Equal(MainWindowViewModel.TabLimitMessage, h.Vm.Notice);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Closing_a_tab_below_the_limit_reenables_plus_and_clears_the_warning()
    {
        var h = new Harness();
        for (var i = 0; i < 6; i++) h.Vm.OpenTestTab($"10.0.0.{i}", null);
        h.Vm.OpenTestTab("10.0.0.9", null);
        await h.Vm.CloseTabCommand.ExecuteAsync(h.Vm.TestTabs[0]);   // jamais démarré : fermeture directe

        Assert.True(h.Vm.CanAddTest);
        Assert.True(h.Vm.NewTestCommand.CanExecute(null));
        Assert.Null(h.Vm.Notice);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Multi_target_entry_is_enabled_since_lot_30()
    {
        // Lot 30 : l'entrée du menu « + », grisée au lot 26, ouvre désormais un onglet multi-cibles (Lot30/MultiTabTests).
        var h = new Harness();
        Assert.True(h.Vm.NewMultiTargetCommand.CanExecute(null));
        Assert.Equal("Nouveau diagnostic multi-cibles", h.Vm.MultiTargetText);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Nearby_tester_at_the_limit_stays_on_nearby_and_warns()
    {
        var h = new Harness();
        for (var i = 0; i < 6; i++) h.Vm.OpenTestTab($"10.0.0.{i}", null);
        h.Vm.SelectedTab = h.Vm.NearbyTab;

        await h.Vm.TestNearbyAsync(new NearbyTestRequest("192.168.1.254", null));

        Assert.Same(h.Vm.NearbyTab, h.Vm.SelectedTab);
        Assert.Equal(6, h.Vm.TestTabs.Count);
        Assert.Equal(MainWindowViewModel.TabLimitMessage, h.Vm.Notice);
        await h.Vm.DisposeAsync();
    }

    // ── Fermeture ────────────────────────────────────────────────────────

    [Fact]
    public async Task Tab_never_started_closes_without_confirmation()
    {
        var h = new Harness();
        var tab = h.Vm.OpenTestTab("8.8.8.8", null)!;
        Assert.False(tab.NeedsCloseConfirmation);
        await h.Vm.CloseTabCommand.ExecuteAsync(tab);
        Assert.Null(h.Vm.PendingClose);
        Assert.DoesNotContain(tab, h.Vm.Tabs);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Running_test_asks_for_confirmation_and_selects_the_tab()
    {
        var h = new Harness();
        var tab = await h.StartedTab("8.8.8.8");
        h.Vm.SelectedTab = h.Vm.NearbyTab;

        await h.Vm.CloseTabCommand.ExecuteAsync(tab);

        Assert.Same(tab, h.Vm.PendingClose);
        Assert.Same(tab, h.Vm.SelectedTab);
        Assert.Contains("en cours", h.Vm.PendingCloseText, StringComparison.Ordinal);
        Assert.Contains(tab, h.Vm.Tabs);
        Assert.True(h.Vm.ConfirmCloseExportCommand.CanExecute(null));
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Cancel_keeps_the_tab_and_its_test_running()
    {
        var h = new Harness();
        var tab = await h.StartedTab("8.8.8.8");
        await h.Vm.CloseTabCommand.ExecuteAsync(tab);
        h.Vm.CancelCloseCommand.Execute(null);

        Assert.Null(h.Vm.PendingClose);
        Assert.Contains(tab, h.Vm.Tabs);
        Assert.Equal(SessionState.Running, h.Factory.Sessions[0].State);
        Assert.False(h.Factory.Sessions[0].Disposed);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Close_without_export_stops_the_session_and_removes_the_tab()
    {
        var h = new Harness();
        var tab = await h.StartedTab("8.8.8.8");
        await h.Vm.CloseTabCommand.ExecuteAsync(tab);
        await h.Vm.ConfirmCloseDiscardCommand.ExecuteAsync(null);

        Assert.DoesNotContain(tab, h.Vm.Tabs);
        Assert.Null(h.Vm.PendingClose);
        Assert.True(h.Factory.Sessions[0].Disposed);
        Assert.Equal(SessionState.Stopped, h.Factory.Sessions[0].State);
        Assert.Empty(h.ExportProposed);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Close_with_export_saves_then_closes()
    {
        var h = new Harness();
        var tab = await h.StartedTab("8.8.8.8");
        await h.Vm.CloseTabCommand.ExecuteAsync(tab);
        await h.Vm.ConfirmCloseExportCommand.ExecuteAsync(null);

        Assert.Single(h.ExportProposed);
        Assert.True(h.Factory.Sessions[0].IsSaved);
        Assert.DoesNotContain(tab, h.Vm.Tabs);
        Assert.Null(h.Vm.PendingClose);
        Assert.True(h.Factory.Sessions[0].Disposed);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Close_with_export_cancelled_keeps_the_tab_and_the_question()
    {
        var h = new Harness();
        h.ExportOutcome = null;   // fenêtre d'export fermée sans exporter
        var tab = await h.StartedTab("8.8.8.8");
        await h.Vm.CloseTabCommand.ExecuteAsync(tab);
        await h.Vm.ConfirmCloseExportCommand.ExecuteAsync(null);

        Assert.Contains(tab, h.Vm.Tabs);
        Assert.Same(tab, h.Vm.PendingClose);
        Assert.False(h.Factory.Sessions[0].Disposed);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Close_with_export_failure_keeps_the_tab_and_shows_the_error()
    {
        var h = new Harness();
        h.ExportOutcome = new ExportResult(ExportError.DiskFull, [], 0);
        var tab = await h.StartedTab("8.8.8.8");
        await h.Vm.CloseTabCommand.ExecuteAsync(tab);
        await h.Vm.ConfirmCloseExportCommand.ExecuteAsync(null);

        Assert.Contains(tab, h.Vm.Tabs);
        Assert.Contains("disque est plein", tab.LastError, StringComparison.Ordinal);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Stopped_and_exported_test_closes_directly()
    {
        var h = new Harness();
        var tab = await h.StartedTab("8.8.8.8");
        await tab.StopCommand.ExecuteAsync(null);
        await tab.ExportCommand.ExecuteAsync(null);
        Assert.False(tab.NeedsCloseConfirmation);

        await h.Vm.CloseTabCommand.ExecuteAsync(tab);
        Assert.Null(h.Vm.PendingClose);
        Assert.DoesNotContain(tab, h.Vm.Tabs);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Stopped_but_not_exported_test_asks_for_confirmation()
    {
        var h = new Harness();
        var tab = await h.StartedTab("8.8.8.8");
        await tab.StopCommand.ExecuteAsync(null);

        await h.Vm.CloseTabCommand.ExecuteAsync(tab);
        Assert.Same(tab, h.Vm.PendingClose);
        Assert.Contains("n'ont pas été exportés", h.Vm.PendingCloseText, StringComparison.Ordinal);
        Assert.DoesNotContain("en cours", h.Vm.PendingCloseText, StringComparison.Ordinal);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Closing_the_selected_tab_selects_its_left_neighbour()
    {
        var h = new Harness();
        var a = h.Vm.OpenTestTab("a", null)!;
        var b = h.Vm.OpenTestTab("b", null)!;
        h.Vm.OpenTestTab("c", null);
        h.Vm.SelectedTab = b;
        await h.Vm.CloseTabCommand.ExecuteAsync(b);
        Assert.Same(a, h.Vm.SelectedTab);

        await h.Vm.CloseTabCommand.ExecuteAsync(a);
        Assert.Same(h.Vm.NearbyTab, h.Vm.SelectedTab);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Nearby_tab_cannot_be_closed()
    {
        var h = new Harness();
        await h.Vm.CloseTabCommand.ExecuteAsync(h.Vm.NearbyTab);
        Assert.Contains(h.Vm.NearbyTab, h.Vm.Tabs);
        Assert.Null(h.Vm.PendingClose);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Start_on_a_finished_test_replaces_it_without_confirmation()
    {
        var h = new Harness();
        var tab = await h.StartedTab("8.8.8.8");
        await tab.StopCommand.ExecuteAsync(null);
        await tab.StartCommand.ExecuteAsync(null);

        Assert.Equal(2, h.Factory.Sessions.Count);
        Assert.Same(h.Factory.Sessions[1], tab.DisplayedSession);
        Assert.True(h.Factory.Sessions[0].Disposed);
        Assert.Equal(2, h.Vm.Tabs.Count);
        await h.Vm.DisposeAsync();
    }

    // ── Tests parallèles ─────────────────────────────────────────────────

    [Fact]
    public async Task Three_tests_run_in_parallel_independently()
    {
        var h = new Harness();
        var a = await h.StartedTab("8.8.8.8");
        var b = await h.StartedTab("8.8.8.8", Ethernet);
        var c = await h.StartedTab("192.168.1.254");

        a.TogglePauseCommand.Execute(null);
        Assert.Equal(SessionState.Paused, h.Factory.Sessions[0].State);
        Assert.Equal(SessionState.Running, h.Factory.Sessions[1].State);
        Assert.Equal(SessionState.Running, h.Factory.Sessions[2].State);
        Assert.Null(h.Factory.Sessions[0].Options.SourceInterface);
        Assert.Equal(Ethernet.Id, h.Factory.Sessions[1].Options.SourceInterface!.Id);
        Assert.Equal(["8.8.8.8 · Automatique", "8.8.8.8 · Ethernet", "192.168.1.254 · Automatique"], new[] { a.Title, b.Title, c.Title });
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Closing_the_window_stops_every_session()
    {
        var h = new Harness();
        await h.StartedTab("8.8.8.8");
        await h.StartedTab("1.1.1.1");
        var idle = h.Vm.OpenTestTab("9.9.9.9", null)!;

        await h.Vm.DisposeAsync();

        Assert.All(h.Factory.Sessions, s => Assert.True(s.Disposed));
        Assert.All(h.Factory.Sessions, s => Assert.Equal(SessionState.Stopped, s.State));
        Assert.False(idle.StartCommand.CanExecute(null));
        Assert.False(h.Vm.CanAddTest);
    }

    // ── « Tester » depuis Réseaux à proximité ────────────────────────────

    [Fact]
    public async Task Nearby_tester_opens_a_started_tab_with_the_matching_card()
    {
        var h = new Harness();
        await h.Vm.TestNearbyAsync(new NearbyTestRequest("192.168.50.1", "Wi-Fi 2"));

        var tab = Assert.Single(h.Vm.TestTabs);
        Assert.Same(tab, h.Vm.SelectedTab);
        Assert.Equal(Wifi2.Id, tab.SourceInterface!.Id);
        Assert.Equal(Wifi2.Id, h.Factory.Sessions[0].Options.SourceInterface!.Id);
        Assert.Equal(SessionState.Running, h.Factory.Sessions[0].State);
        Assert.Equal("192.168.50.1 · Wi-Fi 2", tab.Title);
        Assert.Null(tab.Notice);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Unknown_card_falls_back_to_automatic_with_a_warning_in_the_tab()
    {
        var h = new Harness();
        await h.Vm.TestNearbyAsync(new NearbyTestRequest("192.168.60.1", "Wi-Fi 7"));

        var tab = Assert.Single(h.Vm.TestTabs);
        Assert.Null(tab.SourceInterface);
        Assert.Null(h.Factory.Sessions[0].Options.SourceInterface);
        Assert.Contains("Carte « Wi-Fi 7 » introuvable", tab.Notice, StringComparison.Ordinal);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Same_destination_and_card_switches_to_the_existing_tab()
    {
        var h = new Harness();
        await h.Vm.TestNearbyAsync(new NearbyTestRequest("192.168.50.1", "Wi-Fi 2"));
        var first = h.Vm.TestTabs[0];
        h.Vm.SelectedTab = h.Vm.NearbyTab;

        await h.Vm.TestNearbyAsync(new NearbyTestRequest("192.168.50.1", "wi-fi 2"));

        Assert.Single(h.Vm.TestTabs);
        Assert.Same(first, h.Vm.SelectedTab);
        Assert.Single(h.Factory.Sessions);   // pas de nouveau test
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Same_destination_with_another_card_opens_a_new_tab()
    {
        var h = new Harness();
        await h.Vm.TestNearbyAsync(new NearbyTestRequest("8.8.8.8", null));
        await h.Vm.TestNearbyAsync(new NearbyTestRequest("8.8.8.8", "Ethernet"));

        Assert.Equal(2, h.Vm.TestTabs.Count);
        Assert.Equal(2, h.Factory.Sessions.Count);
        Assert.Same(h.Vm.TestTabs[1], h.Vm.SelectedTab);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Destination_comparison_ignores_case_and_spaces()
    {
        var h = new Harness();
        await h.Vm.TestNearbyAsync(new NearbyTestRequest("Box.Lan", null));
        h.Vm.SelectedTab = h.Vm.NearbyTab;
        await h.Vm.TestNearbyAsync(new NearbyTestRequest(" box.lan ", null));
        Assert.Single(h.Vm.TestTabs);
        Assert.Same(h.Vm.TestTabs[0], h.Vm.SelectedTab);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Linux_nearby_tester_uses_automatic_without_warning()
    {
        var h = new Harness(windows: false);
        await h.Vm.TestNearbyAsync(new NearbyTestRequest("192.168.1.254", "wlan0"));
        var tab = Assert.Single(h.Vm.TestTabs);
        Assert.Null(tab.SourceInterface);
        Assert.Null(tab.Notice);
        Assert.Equal("192.168.1.254 · Automatique", tab.Title);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Nearby_target_tester_imposes_the_route_card_and_shows_see_the_test()
    {
        var targets = new FixedTargets(new NearbyTargetsSnapshot(DateTimeOffset.Now, Route,
            [new NearbyTarget(IPAddress.Parse("192.168.1.254"), TargetRoles.Gateway, "box.lan", null, MacVendor.Unknown, null, ThresholdProfile.Lan)]));
        var h = new Harness(targets: targets);
        // « Réseaux à proximité » activé au lancement : relevés déjà faits (fournisseurs synchrones).
        var row = Assert.Single(h.Vm.Nearby.Targets);
        Assert.Equal("Tester", row.ActionText);

        await h.Vm.Nearby.TestTargetCommand.ExecuteAsync(row);

        var tab = Assert.Single(h.Vm.TestTabs);
        Assert.Equal(Ethernet.Id, tab.SourceInterface!.Id);
        Assert.True(row.IsCurrent);
        Assert.True(row.CanTest);
        Assert.Equal("Voir le test", row.ActionText);

        h.Vm.SelectedTab = h.Vm.NearbyTab;
        await h.Vm.Nearby.TestTargetCommand.ExecuteAsync(row);   // bascule sur l'onglet existant
        Assert.Same(tab, h.Vm.SelectedTab);
        Assert.Single(h.Factory.Sessions);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Wifi_gateway_tester_imposes_the_connected_wifi_card()
    {
        var wifi = new FixedWifi(new WifiScanResult(WifiAvailability.Available, DateTimeOffset.Now, [], [],
            new WifiConnection("Maison-5G", null, "Wi-Fi 2", IPAddress.Parse("192.168.50.1"))));
        var h = new Harness(wifi: wifi);
        // « Réseaux à proximité » activé au lancement : relevés déjà faits (fournisseurs synchrones).

        await h.Vm.Nearby.TestGatewayCommand.ExecuteAsync(null);

        var tab = Assert.Single(h.Vm.TestTabs);
        Assert.Equal(Wifi2.Id, tab.SourceInterface!.Id);
        Assert.Equal("192.168.50.1", h.Factory.Sessions[0].Options.Destination);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Stopped_tab_no_longer_marks_its_target_as_current()
    {
        var targets = new FixedTargets(new NearbyTargetsSnapshot(DateTimeOffset.Now, Route,
            [new NearbyTarget(IPAddress.Parse("192.168.1.254"), TargetRoles.Gateway, null, null, MacVendor.Unknown, null, ThresholdProfile.Lan)]));
        var h = new Harness(targets: targets);
        // « Réseaux à proximité » activé au lancement : relevés déjà faits (fournisseurs synchrones).
        await h.Vm.TestNearbyAsync(new NearbyTestRequest("192.168.1.254", null));
        Assert.True(h.Vm.Nearby.Targets[0].IsCurrent);

        await h.Vm.TestTabs[0].StopCommand.ExecuteAsync(null);
        Assert.False(h.Vm.Nearby.Targets[0].IsCurrent);
        await h.Vm.DisposeAsync();
    }

    // ── Liste « Interface » ──────────────────────────────────────────────

    [Fact]
    public async Task Interface_list_starts_with_automatic_then_active_cards()
    {
        var h = new Harness();
        var tab = h.Vm.OpenTestTab("8.8.8.8", null)!;

        Assert.Equal(
            ["Automatique (route)", "Ethernet (index 13, 192.168.1.50) · Ethernet", "Wi-Fi 2 (index 21, 192.168.50.12) · Wi-Fi"],
            tab.Interfaces.Select(i => i.Label));
        Assert.True(tab.SelectedInterfaceChoice!.IsAutomatic);
        Assert.True(tab.CanChooseInterface);
        Assert.Equal("Realtek PCIe GbE", tab.Interfaces[1].Tooltip);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Chosen_card_changes_the_title_and_is_passed_to_the_session()
    {
        var h = new Harness();
        var tab = h.Vm.OpenTestTab("8.8.8.8", null)!;
        tab.SelectedInterfaceChoice = tab.Interfaces[2];

        Assert.Equal("8.8.8.8 · Wi-Fi 2", tab.Title);
        await tab.StartCommand.ExecuteAsync(null);
        Assert.Equal(Wifi2.Id, h.Factory.Sessions[0].Options.SourceInterface!.Id);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Interface_list_is_locked_while_the_test_runs()
    {
        var h = new Harness();
        var tab = await h.StartedTab("8.8.8.8");
        Assert.False(tab.CanChooseInterface);
        Assert.False(tab.CanEditSettings);

        await tab.StopCommand.ExecuteAsync(null);
        Assert.True(tab.CanChooseInterface);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Linux_interface_list_is_disabled_with_an_explanation()
    {
        var h = new Harness(windows: false);
        var tab = h.Vm.OpenTestTab("8.8.8.8", Ethernet)!;   // carte ignorée sous Linux

        Assert.False(tab.SupportsInterfaceSelection);
        Assert.False(tab.CanChooseInterface);
        Assert.Single(tab.Interfaces);
        Assert.Null(tab.SourceInterface);
        Assert.Equal("Choix de la carte non disponible sous Linux", tab.InterfaceListTooltip);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Refresh_keeps_the_chosen_card_and_marks_it_missing()
    {
        var h = new Harness();
        var tab = h.Vm.OpenTestTab("8.8.8.8", Wifi2)!;
        h.Catalog.Cards.Remove(Wifi2);

        tab.RefreshInterfacesCommand.Execute(null);

        Assert.Equal(Wifi2.Id, tab.SourceInterface!.Id);
        Assert.EndsWith("— absente", tab.SelectedInterfaceChoice!.Label, StringComparison.Ordinal);
        Assert.Equal(3, tab.Interfaces.Count);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Card_start_error_names_the_card_of_the_tab()
    {
        var h = new Harness();
        h.Factory.Error = StartError.InterfaceUnavailable;
        var tab = h.Vm.OpenTestTab("8.8.8.8", Ethernet)!;
        await tab.StartCommand.ExecuteAsync(null);

        Assert.Equal("Carte « Ethernet » indisponible (absente ou déconnectée).", tab.DestinationError);
        Assert.False(tab.HasState);
        Assert.False(tab.NeedsCloseConfirmation);
        await h.Vm.DisposeAsync();
    }

    // ── Ligne de commande et réglages communs ────────────────────────────

    [Fact]
    public async Task Command_line_destination_opens_a_started_test_tab_with_its_card()
    {
        var h = new Harness();
        h.Vm.ApplyCommandLine(CommandLineOptions.Parse(["8.8.8.8", "--interface", "Ethernet"]));
        Assert.Empty(h.Vm.TestTabs);   // rien avant l'ouverture de la fenêtre

        await h.Vm.StartFromCommandLineAsync();

        var tab = Assert.Single(h.Vm.TestTabs);
        Assert.Same(tab, h.Vm.SelectedTab);
        Assert.Equal("8.8.8.8 · Ethernet", tab.Title);
        Assert.Equal(SessionState.Running, h.Factory.Sessions[0].State);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Command_line_without_destination_stays_on_nearby()
    {
        var h = new Harness();
        h.Vm.ApplyCommandLine(CommandLineOptions.Parse(["--no-path"]));
        await h.Vm.StartFromCommandLineAsync();
        Assert.Empty(h.Vm.TestTabs);
        Assert.Same(h.Vm.NearbyTab, h.Vm.SelectedTab);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Command_line_options_apply_to_every_tab()
    {
        var h = new Harness();
        h.Vm.ApplyCommandLine(CommandLineOptions.Parse(["--timeout", "2000", "-4", "--no-path", "--interval", "500", "--ping-dotnet"]));
        var a = await h.StartedTab("8.8.8.8");
        var b = await h.StartedTab("1.1.1.1", Ethernet);

        foreach (var s in h.Factory.Sessions)
        {
            Assert.Equal(2000, s.Options.Probe.TimeoutMs);
            Assert.Equal(500, s.Options.Probe.IntervalMs);
            Assert.Equal(AddressFamilyPreference.IPv4Only, s.Options.Family);
            Assert.False(s.Options.Path.Enabled);
        }
        Assert.False(a.IsPathEnabled);
        Assert.Contains("envoi .NET forcé", b.IntervalTooltip, StringComparison.Ordinal);
        Assert.Contains("timeout 2000 ms", b.IntervalTooltip, StringComparison.Ordinal);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Manual_start_clears_the_command_line_warning()
    {
        var h = new Harness();
        h.Vm.ApplyCommandLine(CommandLineOptions.Parse(["--interval", "333"]));
        Assert.NotNull(h.Vm.Notice);
        var tab = h.Vm.OpenTestTab("8.8.8.8", null)!;
        await tab.StartCommand.ExecuteAsync(null);
        Assert.Null(h.Vm.Notice);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Export_format_is_common_to_all_tabs()
    {
        var h = new Harness();
        var a = await h.StartedTab("8.8.8.8");
        var b = await h.StartedTab("1.1.1.1");
        await a.ExportCommand.ExecuteAsync(null);   // l'utilisateur passe en CSV
        await b.ExportCommand.ExecuteAsync(null);

        Assert.Equal([ExportFileFormat.Excel, ExportFileFormat.Csv], h.ExportProposed);
        Assert.Equal(ExportFileFormat.Csv, h.Vm.ExportFormat);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Path_hidden_state_and_width_are_common_to_all_tabs()
    {
        var h = new Harness();
        var a = h.Vm.OpenTestTab("8.8.8.8", null)!;
        var b = h.Vm.OpenTestTab("1.1.1.1", null)!;
        Assert.Equal(600, h.Vm.Shared.PathPanelWidth);
        Assert.Same(a.Shared, b.Shared);

        a.Path.HideCommand.Execute(null);
        Assert.True(b.Path.IsHidden);
        var c = h.Vm.OpenTestTab("9.9.9.9", null)!;
        Assert.True(c.Path.IsHidden);

        c.Path.ShowCommand.Execute(null);
        Assert.False(a.Path.IsHidden);
        Assert.False(b.Path.IsHidden);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Main_window_members_follow_the_current_test_tab()
    {
        var h = new Harness();
        h.Factory.Error = StartError.ResolutionFailed;
        var a = h.Vm.OpenTestTab("introuvable.local", null)!;
        await a.StartCommand.ExecuteAsync(null);
        Assert.Equal("Impossible de résoudre ce nom.", h.Vm.DestinationError);
        Assert.Equal("introuvable.local", h.Vm.Destination);

        h.Vm.OpenTestTab("8.8.8.8", null);
        Assert.Null(h.Vm.DestinationError);
        Assert.Equal("8.8.8.8", h.Vm.Destination);
        await h.Vm.DisposeAsync();
    }
}

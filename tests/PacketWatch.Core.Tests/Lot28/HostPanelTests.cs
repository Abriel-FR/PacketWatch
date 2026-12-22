using System.Net;
using PacketWatch.App;
using PacketWatch.App.Controls;
using PacketWatch.App.ViewModels;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Export;
using PacketWatch.Core.Host;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;
using PacketWatch.Core.Tests.Lot26;
using PacketWatch.Core.Tests.NetworkPath;

namespace PacketWatch.Core.Tests.Lot28;

/// <summary>
/// Lot 28 (plan V3 §A3, maquette planche 1) : panneau segmenté « Chemin réseau | Poste », segment « Poste » (cause probable,
/// état, compteurs, événements), marquages bleus + infobulle, indicateur enrichi, gigue.
/// </summary>
public class HostPanelTests
{
    private const string Eth = "{ETH-0013}";
    private const string Wlan = "{WLAN-0021}";
    private static readonly DateTimeOffset T0 = new(2026, 10, 25, 8, 41, 36, TimeSpan.FromHours(1));
    private static readonly RouteInfo Route = new(IPAddress.Parse("192.168.1.50"), "Ethernet", "Realtek", InterfaceKind.Ethernet);

    // ── Faux ─────────────────────────────────────────────────────────────

    internal sealed class FakeHost : IHostMonitor
    {
        private readonly List<HostEvent> _events = [];

        public string InterfaceId { get; set; } = Eth;
        public HostSnapshot? Current { get; set; } = Snapshot();
        public int GetEventsCalls { get; private set; }
        public bool Disposed { get; private set; }
        public bool HasSubscribers => EventRaised is not null;

        public event EventHandler<HostEventArgs>? EventRaised;

        public IReadOnlyList<HostEvent> GetEvents(DateTimeOffset since)
        {
            GetEventsCalls++;
            return _events.Where(e => e.Timestamp >= since).ToArray();
        }

        public HostEvent Raise(HostEvent e)
        {
            _events.Add(e);
            EventRaised?.Invoke(this, new HostEventArgs(e));
            return e;
        }

        /// <summary>Version complétée (durée d'une coupure…), comme <c>EventUpdated</c> du lot 27.</summary>
        public void Complete(HostEvent before, HostEvent after) => _events[_events.IndexOf(before)] = after;

        public void Dispose() => Disposed = true;
    }

    internal sealed class HostSession(SessionOptions options, FakeHost? host, bool withPath) : IMonitoringSession
    {
        private readonly ResultStore _store = new();
        private readonly List<SessionMarker> _markers = [];

        public SessionOptions Options { get; } = options;
        public SessionState State { get; private set; } = SessionState.Idle;
        public SessionInfo? Info { get; private set; }
        public IResultStore Results => _store;
        public IReadOnlyList<SessionMarker> GetMarkers() => _markers;
        public StatisticsSnapshot Statistics { get; set; } = StatisticsSnapshot.Empty;
        public StabilityState Stability { get; set; } = StabilityState.Stable;
        public IPathTracker? Path { get; } = withPath && options.Path.Enabled ? new FakePathTracker() : null;
        public IHostMonitor? Host { get; } = options.Host.Enabled ? host : null;
        public bool IsSaved { get; private set; }
        public void MarkSaved() => IsSaved = true;
        public event EventHandler<ProbeResultEventArgs>? ResultAvailable { add { } remove { } }
        public event EventHandler<SessionStateChangedEventArgs>? StateChanged { add { } remove { } }
        public event EventHandler<SessionMarkerEventArgs>? MarkerAdded { add { } remove { } }
        public event EventHandler<SessionErrorEventArgs>? ErrorOccurred { add { } remove { } }

        /// <summary>Ajoute des pings (200 ms) : <c>true</c> = réponse 12 ms, <c>false</c> = délai dépassé.</summary>
        public void Add(params bool[] ok)
        {
            foreach (var success in ok)
            {
                var seq = _store.Count;
                _store.Append(new ProbeResult(seq, seq * 200, 0, ProbeStatus.Pending));
                _store.Complete(new ProbeResult(seq, seq * 200, 12, success ? ProbeStatus.Success : ProbeStatus.Timeout));
            }
        }

        public void AddPending()
        {
            var seq = _store.Count;
            _store.Append(new ProbeResult(seq, seq * 200, 0, ProbeStatus.Pending));
        }

        public void CompleteAt(int seq, bool success) =>
            _store.Complete(new ProbeResult(seq, seq * 200, 12, success ? ProbeStatus.Success : ProbeStatus.Timeout));

        public void Mark(HostEvent e) =>
            _markers.Add(new SessionMarker(_store.Count, (int)(e.Timestamp - T0).TotalMilliseconds, MarkerKind.HostEvent, HostEvent: e));

        public Task<StartError> StartAsync(CancellationToken cancellationToken = default)
        {
            Info = new SessionInfo(Options.Destination, IPAddress.Parse("8.8.8.8"), ThresholdProfile.Internet, T0, Route);
            State = SessionState.Running;
            return Task.FromResult(StartError.None);
        }

        public void Pause() { }
        public void Resume() { }
        public Task StopAsync() { State = SessionState.Stopped; return Task.CompletedTask; }
        public ValueTask DisposeAsync() { State = SessionState.Stopped; return ValueTask.CompletedTask; }
    }

    private sealed class HostFactory : IMonitoringSessionFactory
    {
        public FakeHost? NextHost { get; set; } = new();
        public bool WithPath { get; set; } = true;
        public List<HostSession> Sessions { get; } = [];

        public IMonitoringSession Create(SessionOptions options)
        {
            var s = new HostSession(options, NextHost, WithPath);
            Sessions.Add(s);
            return s;
        }
    }

    private sealed class Bench
    {
        public HostFactory Factory { get; } = new();
        public MainWindowViewModel Vm { get; }

        public Bench(bool windows = true)
        {
            Vm = new MainWindowViewModel(Factory, a => a(), null, new SilentTargets(), new SilentWifi(), null,
                new TestTabsTests.StubCatalog(windows));
            Vm.Shared.HostRefreshInterval = Timeout.InfiniteTimeSpan;   // rafraîchissement explicite
            Vm.Shared.IsWindows = windows;
        }

        public async Task<(TestTabViewModel Tab, HostSession Session, FakeHost Host)> Started(string destination = "8.8.8.8")
        {
            var host = new FakeHost();
            Factory.NextHost = host;
            var tab = Vm.OpenTestTab(destination, null)!;
            await tab.StartCommand.ExecuteAsync(null);
            return (tab, Factory.Sessions[^1], host);
        }
    }

    private sealed class SilentTargets : Core.Nearby.INearbyTargetsProvider
    {
        public Task<Core.Nearby.NearbyTargetsSnapshot> GetTargetsAsync(IPAddress? reference, CancellationToken cancellationToken) =>
            new TaskCompletionSource<Core.Nearby.NearbyTargetsSnapshot>().Task.WaitAsync(cancellationToken);
    }

    private sealed class SilentWifi : Core.Wifi.IWifiScanner
    {
        public Task<Core.Wifi.WifiScanResult> ScanAsync(bool refresh, CancellationToken cancellationToken) =>
            new TaskCompletionSource<Core.Wifi.WifiScanResult>().Task.WaitAsync(cancellationToken);
    }

    private static HostSnapshot Snapshot(string id = Eth, string? name = "Ethernet", InterfaceKind kind = InterfaceKind.Ethernet,
                                         bool up = true, long? speed = 1_000_000_000, AdapterCounters? counters = null,
                                         HostWifiState? wifi = null, IPAddress? dhcp = null) =>
        new(T0, id, name, kind, up, speed,
            [IPAddress.Parse("192.168.1.50")], [IPAddress.Parse("192.168.1.254")], [IPAddress.Parse("192.168.1.254")],
            dhcp ?? IPAddress.Parse("192.168.1.254"), "68:A3:78:11:22:33", "Freebox SAS", false, wifi,
            counters ?? new AdapterCounters(10, 0, 0, 0));

    private static HostEvent Ev(double seconds, HostEventKind kind, string? previous = null, string? current = null) =>
        new(T0.AddSeconds(seconds), kind, Eth, previous, current);

    /// <summary>Deux séries de 5 pertes, chacune 1 s après une coupure du lien : cause probable « lien réseau ».</summary>
    private static void TwoLinkedSeries(HostSession s, FakeHost h)
    {
        h.Raise(Ev(1, HostEventKind.LinkDown, "1 Gb/s"));
        s.Add(true, true, true, true, true, true, true, true, true, true);   // 0–1,8 s
        s.Add(false, false, false, false, false);                            // 2,0–2,8 s
        s.Add(Enumerable.Repeat(true, 25).ToArray());                        // 3,0–7,8 s
        h.Raise(Ev(8, HostEventKind.LinkDown, "1 Gb/s"));
        s.Add(true, true, true, true, true);                                 // 8,0–8,8 s
        s.Add(false, false, false, false, false);                            // 9,0–9,8 s
        s.Add(true);
    }

    // ── A. Panneau segmenté ──────────────────────────────────────────────

    [Fact]
    public async Task Side_panel_shows_path_segment_by_default_and_both_segments_are_selectable()
    {
        var b = new Bench();
        var (tab, _, _) = await b.Started();

        Assert.True(tab.Side.IsShown);
        Assert.True(tab.Side.CanSelectPath);
        Assert.Equal(SidePanelSegment.Path, tab.Side.Segment);
        Assert.True(tab.Side.IsPathSegment);

        tab.Side.SelectHostCommand.Execute(null);
        Assert.True(tab.Side.IsHostSegment);
        Assert.False(tab.Side.IsPathSegment);
        Assert.Equal(SidePanelSegment.Host, b.Vm.Shared.PanelSegment);
        await b.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Segment_choice_is_common_to_all_tabs_like_width_and_hidden_state()
    {
        var b = new Bench();
        var (first, _, _) = await b.Started();
        var (second, _, _) = await b.Started("1.1.1.1");

        second.Side.SelectHostCommand.Execute(null);
        Assert.True(first.Side.IsHostSegment);

        first.Side.HideCommand.Execute(null);
        Assert.False(second.Side.IsShown);
        Assert.True(second.Side.CanShow);
        Assert.True(second.Path.IsHidden);           // même état que « Masquer » du chemin

        second.Side.ShowCommand.Execute(null);
        Assert.True(first.Side.IsShown);
        Assert.False(first.Path.IsHidden);
        await b.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Hiding_from_the_path_panel_hides_the_whole_side_panel()
    {
        var b = new Bench();
        var (tab, _, _) = await b.Started();

        tab.Path.HideCommand.Execute(null);
        Assert.False(tab.Side.IsShown);
        Assert.True(tab.Side.CanShow);
        Assert.Equal("Chemin réseau", tab.Side.ShowLabel);

        tab.Side.ShowCommand.Execute(null);
        Assert.True(tab.Side.IsShown);
        Assert.True(tab.Path.IsShown);
        await b.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Badge_counts_the_events_of_the_test()
    {
        var b = new Bench();
        var (tab, _, host) = await b.Started();
        Assert.False(tab.Side.HasBadge);

        host.Raise(Ev(1, HostEventKind.LinkDown, "1 Gb/s"));
        host.Raise(Ev(9, HostEventKind.LinkUp, null, "1 Gb/s"));   // EventRaised → rafraîchissement (postToUi synchrone)

        Assert.Equal(2, tab.Side.Badge);
        Assert.True(tab.Side.HasBadge);
        await b.Vm.DisposeAsync();
    }

    [Fact]
    public async Task No_path_shows_host_segment_and_greys_out_path_segment()
    {
        var b = new Bench();
        b.Vm.Shared.PathEnabled = false;
        var (tab, _, _) = await b.Started();

        Assert.True(tab.Side.IsShown);
        Assert.False(tab.Side.CanSelectPath);
        Assert.True(tab.Side.IsHostSegment);
        Assert.Equal(SidePanelViewModel.PathDisabledTooltip, tab.Side.PathSegmentTooltip);
        Assert.Equal(SidePanelSegment.Path, b.Vm.Shared.PanelSegment);   // le choix commun n'est pas modifié

        tab.Side.SelectPathCommand.Execute(null);
        Assert.True(tab.Side.IsHostSegment);

        tab.Side.HideCommand.Execute(null);
        Assert.True(tab.Side.CanShow);
        Assert.Equal("Poste", tab.Side.ShowLabel);
        await b.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Panel_is_absent_before_the_first_test()
    {
        var b = new Bench();
        var tab = b.Vm.OpenTestTab("8.8.8.8", null)!;
        Assert.False(tab.Side.IsShown);
        Assert.False(tab.Side.CanShow);
        Assert.False(tab.Host.IsAttached);
        await b.Vm.DisposeAsync();
    }

    // ── B. Segment « Poste » ─────────────────────────────────────────────

    [Fact]
    public async Task No_host_shows_disabled_message()
    {
        var b = new Bench();
        b.Vm.Shared.HostEnabled = false;
        var (tab, _, _) = await b.Started();

        Assert.True(tab.Host.IsAttached);
        Assert.False(tab.Host.IsMonitored);   // ni légende « ◆ », ni « relevé chaque seconde »
        Assert.Equal(HostPanelViewModel.DisabledText, tab.Host.Message);
        Assert.False(tab.Host.HasContent);
        Assert.False(tab.Side.HasBadge);
        await b.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Enabled_without_monitor_shows_unavailable_message()
    {
        var b = new Bench();
        b.Factory.NextHost = null;
        var tab = b.Vm.OpenTestTab("8.8.8.8", null)!;
        await tab.StartCommand.ExecuteAsync(null);

        Assert.Equal(HostPanelViewModel.UnavailableText, tab.Host.Message);
        Assert.False(tab.Host.HasContent);
        await b.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Automatic_without_card_waits_for_the_route_then_shows_the_card()
    {
        var b = new Bench();
        var (tab, _, host) = await b.Started();
        host.InterfaceId = "";
        host.Current = null;
        tab.Host.Refresh();
        Assert.Equal(HostPanelViewModel.WaitingRouteText, tab.Host.Message);
        Assert.False(tab.Host.HasContent);

        host.InterfaceId = Eth;
        host.Current = Snapshot();
        tab.Host.Refresh();
        Assert.Null(tab.Host.Message);
        Assert.True(tab.Host.HasContent);
        Assert.Equal("État actuel · Ethernet", tab.Host.StateTitle);
        await b.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Current_state_lists_card_link_addresses_gateway_mac_dns_dhcp_and_vpn()
    {
        var b = new Bench();
        var (tab, _, _) = await b.Started();
        var rows = tab.Host.State.ToDictionary(r => r.Label);

        Assert.True(tab.Host.IsMonitored);
        Assert.Equal("Ethernet · Ethernet", rows["Carte"].Value);
        Assert.Equal("établi · 1 Gb/s", rows["Lien"].Value);
        Assert.Equal("192.168.1.50", rows["Adresses"].Value);
        Assert.Equal("192.168.1.254", rows["Passerelle"].Value);
        Assert.Equal("MAC 68:A3:78:11:22:33 (Freebox SAS)", rows["Passerelle"].Note);
        Assert.Equal("192.168.1.254", rows["DNS"].Value);
        Assert.Equal("serveur 192.168.1.254", rows["DHCP"].Value);
        Assert.Equal("aucun", rows["VPN"].Value);
        Assert.False(rows.ContainsKey("Wi-Fi"));   // carte filaire
        await b.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Link_down_is_shown_in_orange()
    {
        var b = new Bench();
        var (tab, _, host) = await b.Started();
        host.Current = Snapshot(up: false, speed: null);
        tab.Host.Refresh();

        var link = tab.Host.State.Single(r => r.Label == "Lien");
        Assert.Equal("coupé", link.Value);
        Assert.True(link.IsAlert);
        await b.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Wifi_card_shows_ssid_bssid_and_signal()
    {
        var b = new Bench();
        var (tab, _, host) = await b.Started();
        host.InterfaceId = Wlan;
        host.Current = Snapshot(Wlan, "Wi-Fi", InterfaceKind.WiFi, wifi: new HostWifiState("Box-5G", "F4:CA:E5:11:22:33", -62, 36));
        tab.Host.Refresh();

        var wifi = tab.Host.State.Single(r => r.Label == "Wi-Fi");
        Assert.Equal("Box-5G (F4:CA:E5:11:22:33) · −62 dBm · canal 36", wifi.Value);
        Assert.False(wifi.IsAlert);
        await b.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Counters_show_the_difference_since_the_start_in_orange_when_positive()
    {
        var b = new Bench();
        var (tab, _, host) = await b.Started();   // premier relevé : 10 reçus en erreur
        Assert.True(tab.Host.HasCounters);
        Assert.All(tab.Host.Counters, c => Assert.Equal("0", c.Value));
        Assert.All(tab.Host.Counters, c => Assert.False(c.IsAlert));

        host.Current = Snapshot(counters: new AdapterCounters(24, 0, 0, 0));
        tab.Host.Refresh();

        Assert.Equal("Reçus en erreur", tab.Host.Counters[0].Name);
        Assert.Equal("14", tab.Host.Counters[0].Value);
        Assert.True(tab.Host.Counters[0].IsAlert);
        Assert.False(tab.Host.Counters[1].IsAlert);
        await b.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Missing_counters_are_hidden_and_block_hidden_when_none_is_readable()
    {
        var b = new Bench();
        var host = new FakeHost { Current = Snapshot(counters: new AdapterCounters(0, null, 0, null)) };
        b.Factory.NextHost = host;
        var tab = b.Vm.OpenTestTab("8.8.8.8", null)!;
        await tab.StartCommand.ExecuteAsync(null);

        Assert.True(tab.Host.Counters[0].IsVisible);
        Assert.False(tab.Host.Counters[1].IsVisible);
        Assert.True(tab.Host.Counters[2].IsVisible);
        Assert.False(tab.Host.Counters[3].IsVisible);

        host.Current = Snapshot(counters: AdapterCounters.Unavailable);
        tab.Host.Refresh();
        Assert.False(tab.Host.HasCounters);
        await b.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Counters_baseline_restarts_when_the_followed_card_changes()
    {
        var b = new Bench();
        var (tab, _, host) = await b.Started();
        host.Current = Snapshot(counters: new AdapterCounters(13, 0, 0, 0));
        tab.Host.Refresh();
        Assert.Equal("3", tab.Host.Counters[0].Value);

        host.InterfaceId = Wlan;   // automatique : la route passe par une autre carte
        host.Current = Snapshot(Wlan, "Wi-Fi", InterfaceKind.WiFi, counters: new AdapterCounters(500, 0, 0, 0));
        tab.Host.Refresh();
        Assert.Equal("0", tab.Host.Counters[0].Value);
        await b.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Event_list_shows_time_label_and_impact()
    {
        var b = new Bench();
        var (tab, session, host) = await b.Started();
        TwoLinkedSeries(session, host);
        tab.Host.Refresh();

        Assert.Equal(2, tab.Host.Events.Count);
        var first = tab.Host.Events[0];
        Assert.Equal(T0.AddSeconds(1).ToLocalTime().ToString("HH:mm:ss"), first.Time);
        Assert.Equal("Lien coupé", first.Label);
        Assert.Equal("5 pertes dans les 5 s", first.Impact);
        Assert.True(first.IsImpactAlert);
        Assert.Contains("Catégorie : lien réseau", first.Tooltip);
        Assert.True(tab.Host.HasEvents);
        await b.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Event_without_losses_has_a_muted_impact()
    {
        var b = new Bench();
        var (tab, session, host) = await b.Started();
        session.Add(Enumerable.Repeat(true, 50).ToArray());
        host.Raise(Ev(2, HostEventKind.DnsChanged, "192.168.1.254", "1.1.1.1"));

        var row = Assert.Single(tab.Host.Events);
        Assert.Equal("aucune perte dans les 5 s", row.Impact);
        Assert.False(row.IsImpactAlert);
        await b.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Event_list_uses_the_completed_version()
    {
        var b = new Bench();
        var (tab, _, host) = await b.Started();
        var down = host.Raise(Ev(1, HostEventKind.LinkDown, "1 Gb/s"));
        Assert.Equal("Lien coupé", tab.Host.Events[0].Label);

        host.Complete(down, down with { Duration = TimeSpan.FromSeconds(8) });
        tab.Host.Refresh();
        Assert.Equal("Lien coupé (8 s)", tab.Host.Events[0].Label);
        Assert.Contains("Durée : 8 s", tab.Host.Events[0].Tooltip);
        await b.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Probable_cause_box_appears_only_with_a_cause()
    {
        var b = new Bench();
        var (tab, session, host) = await b.Started();
        host.Raise(Ev(1, HostEventKind.LinkDown, "1 Gb/s"));
        session.Add(Enumerable.Repeat(true, 10).ToArray());
        session.Add(false, false, false, false, false);   // une seule série : pas de cause
        tab.Host.Refresh();
        Assert.False(tab.Host.HasCause);
        Assert.Null(tab.Host.CauseTitle);

        session.Add(Enumerable.Repeat(true, 25).ToArray());
        host.Raise(Ev(8, HostEventKind.LinkDown, "1 Gb/s"));
        session.Add(true, true, true, true, true, false, false, false, false, false, true);
        tab.Host.Refresh();

        Assert.True(tab.Host.HasCause);
        Assert.Equal("Cause probable : lien réseau", tab.Host.CauseTitle);
        Assert.Equal("2 séries de pertes, toutes précédées d'un événement du poste (5 s)", tab.Host.CauseDetail);
        await b.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Unlinked_losses_give_no_probable_cause()
    {
        var b = new Bench();
        var (tab, session, host) = await b.Started();
        host.Raise(Ev(0.1, HostEventKind.DnsChanged, "a", "b"));
        session.Add(Enumerable.Repeat(true, 50).ToArray());
        session.Add(false, false, false, true, false, false, false, true);   // 2 séries, 10 s après l'événement
        tab.Host.Refresh();

        Assert.Equal(2, tab.Host.Correlation!.Series.Count);
        Assert.False(tab.Host.HasCause);
        await b.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Linux_hides_dhcp_and_wifi_without_error()
    {
        var b = new Bench(windows: false);
        var host = new FakeHost
        {
            InterfaceId = Wlan,
            Current = Snapshot(Wlan, "wlan0", InterfaceKind.WiFi, dhcp: null, counters: new AdapterCounters(0, 0, null, null)),
        };
        b.Factory.NextHost = host;
        var tab = b.Vm.OpenTestTab("8.8.8.8", null)!;
        await tab.StartCommand.ExecuteAsync(null);

        Assert.True(tab.Host.HasContent);
        Assert.DoesNotContain(tab.Host.State, r => r.Label is "DHCP" or "Wi-Fi");
        Assert.Equal(2, tab.Host.Counters.Count(c => c.IsVisible));
        Assert.Null(tab.LastError);
        await b.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Host_events_are_followed_and_released_with_the_tab()
    {
        var b = new Bench();
        var (tab, _, host) = await b.Started();
        Assert.True(host.HasSubscribers);

        await b.Vm.CloseTabCommand.ExecuteAsync(tab);
        await b.Vm.ConfirmCloseDiscardCommand.ExecuteAsync(null);
        Assert.False(host.HasSubscribers);
        await b.Vm.DisposeAsync();
    }

    // ── Corrélation tenue à jour ─────────────────────────────────────────

    [Fact]
    public void Tracker_matches_the_core_correlator_on_random_tests()
    {
        var random = new Random(28);
        var options = new HostOptions();
        for (var run = 0; run < 20; run++)
        {
            var store = new ResultStore();
            var events = new List<HostEvent>();
            var tracker = new HostCorrelationTracker();
            tracker.Reset(store);
            HostCorrelation? last = null;
            for (var seq = 0; seq < 600; seq++)
            {
                var fail = random.NextDouble() < (seq % 100 < 20 ? 0.6 : 0.03);
                store.Append(new ProbeResult(seq, seq * 200, 0, ProbeStatus.Pending));
                store.Complete(new ProbeResult(seq, seq * 200, 10, fail ? ProbeStatus.Timeout : ProbeStatus.Success));
                if (random.NextDouble() < 0.01) events.Add(new HostEvent(T0.AddMilliseconds(seq * 200 + 100), (HostEventKind)random.Next(0, 15), Eth));
                if (seq % 37 == 0) last = tracker.Update(store.Count, events, T0, options);   // lectures partielles
            }

            last = tracker.Update(store.Count, events, T0, options);
            var expected = HostCorrelator.Instance.Correlate(store, store.Count, events, T0, options);
            Assert.Equal(expected.Series, last.Series);
            Assert.Equal(expected.Impacts, last.Impacts);
            Assert.Equal(expected.ProbableCause, last.ProbableCause);
        }
    }

    [Fact]
    public void Tracker_reads_only_new_results_and_waits_for_pings_in_flight()
    {
        var b = new HostSession(new SessionOptions("8.8.8.8"), null, false);
        b.Add(true, false, false, false);
        b.AddPending();                // en vol : la série reste ouverte
        b.Add(false, true);
        var tracker = new HostCorrelationTracker();
        tracker.Reset(b.Results);

        var c = tracker.Update(b.Results.Count, [], T0, new HostOptions());
        Assert.Equal(4, tracker.Scanned);
        Assert.Equal(3, Assert.Single(c.Series).Length);

        b.CompleteAt(4, success: false);
        c = tracker.Update(b.Results.Count, [], T0, new HostOptions());
        Assert.Equal(7, tracker.Scanned);
        Assert.Equal(5, Assert.Single(c.Series).Length);
    }

    // ── C. Marquages bleus ───────────────────────────────────────────────

    [Fact]
    public void Host_markers_are_drawn_in_blue()
    {
        var brush = Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(GridBrushes.Fallback.ForMarker(MarkerKind.HostEvent));
        Assert.Equal(Avalonia.Media.Color.Parse("#58A6FF"), brush.Color);
        Assert.NotEqual(GridBrushes.Fallback.Muted, GridBrushes.Fallback.ForMarker(MarkerKind.HostEvent));
    }

    [Fact]
    public async Task Host_marker_tooltip_shows_completed_event_detail_and_impact()
    {
        var host = new FakeHost();
        var s = new HostSession(new SessionOptions("8.8.8.8"), host, false);
        await s.StartAsync();
        s.Add(Enumerable.Repeat(true, 10).ToArray());
        var change = host.Raise(Ev(2, HostEventKind.SpeedChanged, "1 Gb/s", "100 Mb/s"));
        s.Mark(change);
        s.Add(false, false, true, false, true, true);
        s.Add(Enumerable.Repeat(true, 30).ToArray());
        host.Complete(change, change with { Count = 2 });

        var layout = new SignalGridLayout();
        layout.Update(s.Results, s.Results.Count, s.GetMarkers(), ThresholdProfile.Internet, SignalClassifier.Instance);
        var rowIndex = Enumerable.Range(0, layout.RowCount).Single(r => layout[r].Kind != GridRowKind.Data);
        var (title, detail) = SignalGridText.MarkerTooltip(layout, layout[rowIndex], s.Info!, s.State, s);

        Assert.Equal($"{ReportFormat.Clock(T0.AddSeconds(2))} · Vitesse changée : 1 Gb/s → 100 Mb/s", title);
        Assert.Equal(string.Join(Environment.NewLine,
            "Catégorie : lien réseau", "Détail : 1 Gb/s → 100 Mb/s", "Nombre : 2", "Impact : 3 pertes dans les 5 s"), detail);
        Assert.Equal(MarkerLabels.For(s.GetMarkers()[0]), SignalGridText.MarkerLabel(layout, layout[rowIndex], s.Info!, s.State));
    }

    [Fact]
    public void Losses_around_a_marker_use_the_correlation_bounds()
    {
        var s = new HostSession(new SessionOptions("8.8.8.8"), null, false);
        s.Add(false, true, true, true, true, true, false, false, true, true);   // échecs à 0 s (hors fenêtre), 1,2 et 1,4 s
        s.Add(true, true, true, true, true, true, true, true, true, true);       // 2,0 → 3,8 s
        var marker = new SessionMarker(s.Results.Count, 4_000, MarkerKind.HostEvent);
        s.Add(Enumerable.Repeat(false, 26).ToArray());                            // 4,0 → 9,0 s : tous dans [+0 ; +5 s]
        s.Add(false, false);                                                     // 9,2 et 9,4 s : hors fenêtre

        // [événement − 3 s (tolérance de détection, lot 28a) ; événement + 5 s]
        Assert.Equal(2 + 26, HostEventFormat.LossesAround(s.Results, marker, new HostOptions()));
    }

    [Fact]
    public void Poste_recording_of_25_10_gives_link_as_probable_cause()
    {
        // Lot 28a : séquence réelle du poste (CSV du 26/10 00:11) — release / renew DHCP puis carte désactivée,
        // « Lien coupé » détecté 1,14 s après la première perte (raté de 139 ms avec l'ancienne tolérance de 1 s).
        var host = new FakeHost();
        var s = new HostSession(new SessionOptions("8.8.8.8"), host, false);
        s.Add(Enumerable.Repeat(true, 1442).ToArray());                               // jusqu'à 288,2 s
        foreach (var kind in new[] { HostEventKind.AddressChanged, HostEventKind.GatewayChanged, HostEventKind.DnsChanged })
            host.Raise(new HostEvent(T0.AddMilliseconds(288_251), kind, Eth));
        s.Add(Enumerable.Repeat(false, 24).ToArray());                                // 288,4 → 293,0 s
        foreach (var kind in new[] { HostEventKind.DnsChanged, HostEventKind.AddressChanged, HostEventKind.GatewayChanged })
            host.Raise(new HostEvent(T0.AddMilliseconds(293_252), kind, Eth));
        s.Add(Enumerable.Repeat(true, 2733 - 1466).ToArray());                        // jusqu'à 546,4 s
        host.Raise(new HostEvent(T0.AddMilliseconds(364_249), HostEventKind.DnsChanged, Eth));
        host.Raise(new HostEvent(T0.AddMilliseconds(389_251), HostEventKind.DnsChanged, Eth));
        s.Add(Enumerable.Repeat(false, 55).ToArray());                                // 546,6 → 557,4 s
        host.Raise(new HostEvent(T0.AddMilliseconds(547_746), HostEventKind.LinkDown, Eth, "1 Gb/s"));
        host.Raise(new HostEvent(T0.AddMilliseconds(557_802), HostEventKind.LinkUp, Eth, null, "1 Gb/s") { Duration = TimeSpan.FromSeconds(10) });
        s.Add(Enumerable.Repeat(true, 20).ToArray());

        var events = host.GetEvents(DateTimeOffset.MinValue);
        var core = HostCorrelator.Instance.Correlate(s.Results, s.Results.Count, events, T0, new HostOptions());
        var tracker = new HostCorrelationTracker();
        tracker.Reset(s.Results);
        var app = tracker.Update(s.Results.Count, events, T0, new HostOptions());

        foreach (var c in new[] { core, app })
        {
            Assert.Equal(2, c.Series.Count);
            Assert.Equal(2, c.LinkedCount);
            Assert.Equal(HostEventCategory.AddressDhcp, c.Series[0].Cause!.Category);
            Assert.Equal(HostEventKind.LinkDown, c.Series[1].Cause!.Kind);
            Assert.Equal(HostEventCategory.Link, c.ProbableCause);   // égalité 1–1 : la plus récente
        }

        Assert.Equal("2 séries de pertes, toutes précédées d'un événement du poste (5 s)", HostText.CorrelationSummary(core));
    }

    [Fact]
    public void Event_detail_without_values_lists_only_category()
    {
        var detail = HostEventFormat.Detail(Ev(1, HostEventKind.ResumedFromSleep) with { Duration = TimeSpan.FromSeconds(31) }, null);
        Assert.Equal("Catégorie : mise en veille" + Environment.NewLine + "Durée : 31 s", detail);
    }

    // ── D. Indicateur enrichi ────────────────────────────────────────────

    [Fact]
    public async Task Indicator_mentions_the_probable_cause()
    {
        var b = new Bench();
        var (tab, session, host) = await b.Started();
        session.Stability = StabilityState.MajorInstability;
        TwoLinkedSeries(session, host);
        tab.Host.Refresh();   // cause probable → indicateur recalculé

        Assert.EndsWith("· cause probable : lien réseau", tab.StabilityDetail);
        Assert.Contains("Cause probable : lien réseau", tab.StabilityTooltip);
        await b.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Indicator_text_is_unchanged_without_probable_cause()
    {
        var b = new Bench();
        var (tab, session, _) = await b.Started();
        session.Stability = StabilityState.MinorInstability;
        session.Add(true, false, true, true);
        tab.Host.Refresh();
        tab.TogglePauseCommand.Execute(null);   // Refresh() de l'onglet

        var info = session.Info!;
        var window = StabilityExplanation.Analyze(session.Results, info.Profile, SignalClassifier.Instance, StabilityThresholds.Default);
        Assert.Equal("· " + StabilityExplanation.Detail(StabilityState.MinorInstability, window, info.Profile, StabilityThresholds.Default, 200),
                     tab.StabilityDetail);
        Assert.Equal(StabilityExplanation.Tooltip(StabilityState.MinorInstability, window, info.Profile, StabilityThresholds.Default, 200, session.State),
                     tab.StabilityTooltip);
        await b.Vm.DisposeAsync();
    }

    // ── E. Gigue ────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null, "—")]
    [InlineData(2.43, "2,4 ms")]
    [InlineData(0.0, "0,0 ms")]
    [InlineData(123.6, "124 ms")]
    public void Jitter_format(double? value, string expected) => Assert.Equal(expected, DisplayFormat.Jitter(value));

    [Fact]
    public async Task Jitter_is_shown_in_the_statistics_bar_and_in_the_text_summary()
    {
        var b = new Bench();
        var (tab, session, _) = await b.Started();
        Assert.Equal("—", tab.JitterText);

        session.Add(true, true, true);
        session.Statistics = new StatisticsSnapshot(3, 3, 3, 12, 12, 12, 0, null, 2.4);
        tab.TogglePauseCommand.Execute(null);   // Refresh() de l'onglet
        Assert.Equal("2,4 ms", tab.JitterText);

        var text = ResultsReport.Build(session, SignalClassifier.Instance, StabilityThresholds.Default);
        Assert.Contains("Gigue : 2,4 ms", text);
        await b.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Text_summary_is_written_in_english()
    {
        var b = new Bench();
        var (_, session, _) = await b.Started();
        session.Add(true, true, true);
        session.Statistics = new StatisticsSnapshot(3, 3, 3, 12, 12, 12, 0, null, 2.4);
        using (Lang.Scope(UiLanguage.English))
        {
            var text = ResultsReport.Build(session, SignalClassifier.Instance, StabilityThresholds.Default);
            Assert.Contains("Jitter", text, StringComparison.Ordinal);
            Assert.Contains("2.4 ms", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Gigue", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Pertes", text, StringComparison.Ordinal);
        }

        await b.Vm.DisposeAsync();
    }
}

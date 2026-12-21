using System.Net;
using PacketWatch.App;
using PacketWatch.App.Controls;
using PacketWatch.App.Diagnostics;
using PacketWatch.App.ViewModels;
using PacketWatch.Core.Host;
using PacketWatch.Core.Multi;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;
using PacketWatch.Core.Tests.Lot26;

namespace PacketWatch.Core.Tests.Lot30;

/// <summary>Lot 30 (plan V3 §A2, maquette planche 2) : onglet multi-cibles de l'App.</summary>
public class MultiTabTests
{
    private static readonly SourceInterface Ethernet = new(
        "{11111111-1111-1111-1111-111111111111}", 13, "Ethernet", "Realtek PCIe GbE", InterfaceKind.Ethernet, [IPAddress.Parse("192.168.1.50")]);

    private sealed class Harness
    {
        public TestTabsTests.FakeFactory Tests { get; } = new();
        public FakeMultiFactory Multi { get; } = new();
        public List<Action> Queue { get; } = [];
        public MainWindowViewModel Vm { get; }

        /// <param name="windows">Faux : plateforme sans choix de carte (Linux).</param>
        /// <param name="queued">Vrai : les actions du thread UI attendent <see cref="Drain"/> (rafraîchissement coalescé).</param>
        public Harness(bool windows = true, bool queued = false)
        {
            Vm = new MainWindowViewModel(Tests, queued ? Queue.Add : a => a(), null, new NoTargets(), new NoWifi(), null,
                                         new TestTabsTests.StubCatalog(windows, Ethernet), Multi);
        }

        public void Drain()
        {
            while (Queue.Count > 0)
            {
                var a = Queue[0];
                Queue.RemoveAt(0);
                a();
            }
        }

        public async Task<(MultiTargetTabViewModel Tab, FakeMultiSession Session)> Started(string destination = "8.8.8.8", SourceInterface? card = null)
        {
            var tab = Vm.OpenMultiTab(destination, card)!;
            await tab.StartCommand.ExecuteAsync(null);
            return (tab, Multi.Sessions[^1]);
        }
    }

    private sealed class NoTargets : Core.Nearby.INearbyTargetsProvider
    {
        public Task<Core.Nearby.NearbyTargetsSnapshot> GetTargetsAsync(IPAddress? reference, CancellationToken cancellationToken) =>
            new TaskCompletionSource<Core.Nearby.NearbyTargetsSnapshot>().Task.WaitAsync(cancellationToken);
    }

    private sealed class NoWifi : Core.Wifi.IWifiScanner
    {
        public Task<Core.Wifi.WifiScanResult> ScanAsync(bool refresh, CancellationToken cancellationToken) =>
            new TaskCompletionSource<Core.Wifi.WifiScanResult>().Task.WaitAsync(cancellationToken);
    }

    private static StatisticsSnapshot Stats(long sent, long lost, double? avg = 5, int? max = 9, double? jitter = 1.2) =>
        new(sent, sent - lost, lost, 1, avg, max, 0, null, jitter);

    // ── Menu « + » et limite commune ─────────────────────────────────────

    [Fact]
    public async Task Plus_menu_opens_an_empty_multi_tab_with_focus()
    {
        var h = new Harness();
        h.Vm.NewMultiTargetCommand.Execute(null);

        var tab = Assert.IsType<MultiTargetTabViewModel>(h.Vm.Tabs[1]);
        Assert.Same(tab, h.Vm.SelectedTab);
        Assert.True(tab.WantsFocus);
        Assert.True(tab.IsMulti);
        Assert.Equal("Nouveau multi-cibles · Automatique", tab.Title);
        Assert.Empty(h.Multi.Sessions);
        Assert.Equal([tab], h.Vm.MultiTabs);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Limit_of_six_is_shared_by_tests_and_multi_targets()
    {
        var h = new Harness();
        for (var i = 0; i < 3; i++) h.Vm.OpenTestTab($"10.0.0.{i}", null);
        for (var i = 0; i < 3; i++) h.Vm.OpenMultiTab($"10.0.1.{i}", null);

        Assert.False(h.Vm.CanAddTest);
        Assert.False(h.Vm.NewMultiTargetCommand.CanExecute(null));
        Assert.False(h.Vm.NewTestCommand.CanExecute(null));
        Assert.Null(h.Vm.OpenMultiTab("x", null));
        Assert.Equal(MainWindowViewModel.TabLimitMessage, h.Vm.Notice);
        Assert.Null(h.Vm.OpenTestTab("y", null));
        Assert.Equal(MainWindowViewModel.TabLimitMessage, h.Vm.AddTestTooltip);

        await h.Vm.CloseTabCommand.ExecuteAsync(h.Vm.MultiTabs[0]);   // jamais démarré : fermeture directe
        Assert.True(h.Vm.CanAddTest);
        Assert.True(h.Vm.NewMultiTargetCommand.CanExecute(null));
        Assert.Null(h.Vm.Notice);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Title_is_destination_and_card_and_dot_follows_the_verdict()
    {
        var h = new Harness();
        var tab = h.Vm.OpenMultiTab("", Ethernet)!;
        Assert.Equal("Nouveau multi-cibles · Ethernet", tab.Title);
        Assert.False(tab.HasState);
        tab.Destination = "8.8.8.8";
        await tab.StartCommand.ExecuteAsync(null);
        var s = h.Multi.Sessions[0];

        Assert.Equal("8.8.8.8 · Ethernet", tab.Title);
        Assert.True(tab.HasState);
        Assert.Equal(LocalizationZone.Pending, tab.Dot);
        s.Verdict = new LocalizationVerdict(LocalizationZone.OperatorAccess, "op", 3.4, false);
        s.Round();
        Assert.Equal(LocalizationZone.OperatorAccess, tab.Dot);
        Assert.Contains("accès opérateur", tab.TabTooltip, StringComparison.Ordinal);
        await h.Vm.DisposeAsync();
    }

    // ── Démarrage ────────────────────────────────────────────────────────

    [Fact]
    public async Task Start_uses_the_tab_settings_and_the_shared_command_line_options()
    {
        var h = new Harness();
        h.Vm.ApplyCommandLine(CommandLineOptions.Parse(["--timeout", "1500", "-4", "--no-host"]));
        var tab = h.Vm.OpenMultiTab("8.8.8.8", Ethernet)!;
        tab.SelectedInterval = tab.Intervals.First(i => i.Milliseconds == 500);
        await tab.StartCommand.ExecuteAsync(null);

        var o = Assert.Single(h.Multi.Sessions).Options;
        Assert.Equal("8.8.8.8", o.Destination);
        Assert.Equal(500, o.Probe.IntervalMs);
        Assert.Equal(1500, o.Probe.TimeoutMs);
        Assert.Equal(AddressFamilyPreference.IPv4Only, o.Family);
        Assert.Equal(Ethernet.Id, o.SourceInterface?.Id);
        Assert.False(o.Host.Enabled);
        Assert.True(tab.IsActive);
        Assert.False(tab.CanEditSettings);
        Assert.Equal("Diagnostic en cours", tab.StatusText);
        Assert.Equal("192.168.1.50", tab.SourceText);
        await h.Vm.DisposeAsync();
    }

    [Theory]
    [InlineData(StartError.ResolutionFailed, "Impossible de résoudre ce nom.")]
    [InlineData(StartError.InvalidDestination, "Adresse IP ou nom d'hôte invalide.")]
    [InlineData(StartError.InterfaceUnavailable, "Carte « Ethernet » indisponible (absente ou déconnectée).")]
    [InlineData(StartError.InterfaceNoRoute, "La carte « Ethernet » n'a pas de route vers cette destination (ni passerelle, ni réseau local commun).")]
    public async Task Start_errors_are_shown_cleanly_and_the_session_is_released(StartError error, string message)
    {
        var h = new Harness();
        h.Multi.Error = error;
        var tab = h.Vm.OpenMultiTab("srv.local", Ethernet)!;
        await tab.StartCommand.ExecuteAsync(null);

        Assert.Equal(message, tab.DestinationError);
        Assert.True(h.Multi.Sessions[0].Disposed);
        Assert.False(tab.IsActive);
        Assert.Null(tab.DisplayedSession);
        Assert.True(tab.StartCommand.CanExecute(null));
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Factory_exception_becomes_a_short_message()
    {
        var h = new Harness();
        h.Multi.Throw = true;
        var tab = h.Vm.OpenMultiTab("8.8.8.8", null)!;
        await tab.StartCommand.ExecuteAsync(null);

        Assert.NotNull(tab.LastError);
        Assert.DoesNotContain("boom", tab.LastError, StringComparison.Ordinal);
        Assert.Contains("Erreur inattendue", tab.LastError, StringComparison.Ordinal);
        await h.Vm.DisposeAsync();
    }

    // ── Puces, ajout, retrait ────────────────────────────────────────────

    [Fact]
    public async Task Chips_show_label_and_address_with_a_cross_except_on_the_destination()
    {
        var h = new Harness();
        var tab = h.Vm.OpenMultiTab("8.8.8.8", null)!;
        Assert.False(tab.HasLanes);
        Assert.Contains("passerelle", tab.BeforeStartText, StringComparison.Ordinal);
        await tab.StartCommand.ExecuteAsync(null);
        var s = h.Multi.Sessions[0];
        s.AddFake("c9", LaneRole.Custom, "nas.local", null);   // non résolu
        s.RaiseLanesChanged();

        Assert.True(tab.HasLanes);
        Assert.Equal(["gw", "op", "net", "c9", "dst"], tab.Chips.Select(c => c.Id));
        Assert.Equal("Passerelle · DNS", tab.Chips[0].Label);
        Assert.Equal("192.168.1.254", tab.Chips[0].AddressText);
        Assert.True(tab.Chips[0].CanRemove);
        Assert.False(tab.Chips[^1].CanRemove);
        var unresolved = tab.Chips[3];
        Assert.True(unresolved.IsUnresolved);
        Assert.Equal("non résolue", unresolved.AddressText);
        Assert.Equal(MultiText.UnresolvedTooltip, unresolved.Tooltip);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Add_lane_success_closes_the_field_and_adds_a_chip()
    {
        var h = new Harness();
        var (tab, s) = await h.Started();
        tab.BeginAddCommand.Execute(null);
        Assert.True(tab.IsAdding);
        tab.NewLaneTarget = "  10.0.0.50 ";
        await tab.AddLaneCommand.ExecuteAsync(null);

        Assert.Equal(["10.0.0.50"], s.Added);
        Assert.False(tab.IsAdding);
        Assert.Equal("", tab.NewLaneTarget);
        Assert.Null(tab.LaneErrorText);
        Assert.Equal(5, tab.Chips.Count);
        Assert.Equal("c1", tab.Chips[3].Id);
        await h.Vm.DisposeAsync();
    }

    [Theory]
    [InlineData(LaneError.TooManyLanes, "6 cibles au plus")]
    [InlineData(LaneError.Duplicate, "déjà suivie")]
    [InlineData(LaneError.InvalidTarget, "invalide")]
    [InlineData(LaneError.ResolutionFailed, "Impossible de résoudre")]
    [InlineData(LaneError.NoAddressForFamily, "famille de la destination")]
    [InlineData(LaneError.InvalidState, "en cours ou en pause")]
    public async Task Add_lane_errors_have_a_clean_message_and_keep_the_field(LaneError error, string expected)
    {
        var h = new Harness();
        var (tab, s) = await h.Started();
        s.NextAddError = error;
        tab.BeginAddCommand.Execute(null);
        tab.NewLaneTarget = "nas.local";
        await tab.AddLaneCommand.ExecuteAsync(null);

        Assert.Contains(expected, tab.LaneErrorText, StringComparison.Ordinal);
        Assert.True(tab.IsAdding);
        Assert.Equal("nas.local", tab.NewLaneTarget);
        Assert.Equal(4, tab.Chips.Count);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Remove_lane_and_refusals_have_clean_messages()
    {
        var h = new Harness();
        var (tab, _) = await h.Started();
        tab.RemoveLaneCommand.Execute(tab.Chips.First(c => c.Id == "op"));
        Assert.Equal(["gw", "net", "dst"], tab.Chips.Select(c => c.Id));
        Assert.Equal(["gw", "net", "dst"], tab.Rows.Select(r => r.Id));
        Assert.Null(tab.LaneErrorText);

        tab.RemoveLaneCommand.Execute(tab.Chips.First(c => c.Id == "dst"));
        Assert.Equal(MultiText.LaneErrorMessage(LaneError.CannotRemoveDestination), tab.LaneErrorText);
        tab.RemoveLaneCommand.Execute(new LaneChipViewModel("zz"));
        Assert.Equal("Cette cible n'est plus suivie.", tab.LaneErrorText);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Add_is_disabled_at_six_lanes_before_start_and_after_stop()
    {
        var h = new Harness();
        var tab = h.Vm.OpenMultiTab("8.8.8.8", null)!;
        Assert.False(tab.CanAddLane);
        await tab.StartCommand.ExecuteAsync(null);
        var s = h.Multi.Sessions[0];
        Assert.True(tab.CanAddLane);

        s.AddFake("c1", LaneRole.Custom, "a", "10.0.0.1");
        s.AddFake("c2", LaneRole.Custom, "b", "10.0.0.2");
        s.RaiseLanesChanged();
        Assert.Equal(6, tab.Chips.Count);
        Assert.False(tab.CanAddLane);
        Assert.Equal(MultiText.AddLimitTooltip, tab.AddLaneTooltip);

        tab.RemoveLaneCommand.Execute(tab.Chips[0]);
        Assert.True(tab.CanAddLane);
        await tab.StopCommand.ExecuteAsync(null);
        Assert.False(tab.CanAddLane);
        await h.Vm.DisposeAsync();
    }

    // ── Bandeau verdict et chaîne ────────────────────────────────────────

    [Theory]
    [InlineData(LocalizationZone.Pending, null, "Analyse en cours…", MultiTone.Neutral)]
    [InlineData(LocalizationZone.None, null, "Aucune perte à localiser", MultiTone.Ok)]
    [InlineData(LocalizationZone.LocalNetwork, "gw", "Pertes à partir de : réseau local", MultiTone.Warn)]
    [InlineData(LocalizationZone.OperatorAccess, "op", "Pertes à partir de : accès opérateur", MultiTone.Warn)]
    [InlineData(LocalizationZone.BeyondOperator, "net", "Pertes à partir de : au-delà de l'opérateur", MultiTone.Warn)]
    [InlineData(LocalizationZone.DestinationSide, null, "Pertes côté destination", MultiTone.Warn)]
    public async Task Banner_shows_each_zone(LocalizationZone zone, string? lane, string title, MultiTone tone)
    {
        var h = new Harness();
        var (tab, s) = await h.Started();
        s.Verdict = new LocalizationVerdict(zone, lane, zone == LocalizationZone.None ? 0.4 : 3.4, false);
        if (lane is not null) s.FakeLanes.First(l => l.Definition.Id == lane).Simultaneous = 96;
        s.Round();

        Assert.Equal(title, tab.VerdictTitle);
        Assert.Equal(tone, tab.VerdictTone);
        Assert.Equal(zone, tab.VerdictZone);
        if (zone != LocalizationZone.Pending)
            Assert.Contains(zone == LocalizationZone.None ? "0,40 %" : "3,40 %", tab.VerdictDetail, StringComparison.Ordinal);
        if (lane is not null) Assert.Contains("96,00 %", tab.VerdictDetail, StringComparison.Ordinal);
        Assert.False(tab.ShowHostLink);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Host_link_is_offered_when_the_verdict_suggests_it()
    {
        var h = new Harness();
        var (tab, s) = await h.Started();
        var host = new FakeHost();
        host.Events.Add(new HostEvent(DateTimeOffset.Now.AddSeconds(-5), HostEventKind.LinkDown, "{ETH}"));
        s.HostMonitor = host;
        s.Verdict = new LocalizationVerdict(LocalizationZone.LocalNetwork, "gw", 5, true);
        s.Round();

        Assert.True(tab.ShowHostLink);
        Assert.Equal("voir Poste", tab.HostLinkText);
        Assert.True(tab.IsHostMonitored);
        tab.ToggleHostListCommand.Execute(null);
        Assert.True(tab.IsHostListOpen);
        Assert.Contains("Lien coupé", Assert.Single(tab.HostEvents), StringComparison.Ordinal);

        s.Verdict = new LocalizationVerdict(LocalizationZone.LocalNetwork, "gw", 5, false);
        s.Round();
        Assert.False(tab.ShowHostLink);
        Assert.False(tab.IsHostListOpen);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Chain_goes_from_the_host_to_the_destination_and_highlights_the_cause()
    {
        var h = new Harness();
        var (tab, s) = await h.Started();
        s.FakeLanes[1].WindowLoss = 3.1;
        s.FakeLanes[2].WindowLoss = 3.3;
        s.FakeLanes[3].WindowLoss = 3.4;
        foreach (var l in s.FakeLanes) l.Statistics = Stats(300, 3);
        s.Verdict = new LocalizationVerdict(LocalizationZone.OperatorAccess, "op", 3.4, false);
        s.Round();

        Assert.Equal(["Ce poste", "Passerelle", "Opérateur", "Internet", "Destination"], tab.Chain.Select(n => n.Label));
        Assert.Equal("192.168.1.50", tab.Chain[0].Value);
        Assert.False(tab.Chain[0].HasLink);
        Assert.Equal([false, false, true, false, false], tab.Chain.Select(n => n.IsCause));
        Assert.Equal([MultiTone.Ok, MultiTone.Warn, MultiTone.Neutral, MultiTone.Neutral], tab.Chain.Skip(1).Select(n => n.LinkTone));
        Assert.Equal(MultiTone.Ok, tab.Chain[1].Tone);
        Assert.Equal(MultiTone.Warn, tab.Chain[2].Tone);
        Assert.Equal("3,1 %", tab.Chain[2].Value);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Chain_highlights_the_destination_side_is_green_without_loss_and_grey_while_pending()
    {
        var h = new Harness();
        var (tab, s) = await h.Started();
        s.Round();
        Assert.All(tab.Chain, n => Assert.Equal(MultiTone.Neutral, n.Tone));
        Assert.All(tab.Chain.Skip(1), n => Assert.Equal(MultiTone.Neutral, n.LinkTone));

        s.Verdict = new LocalizationVerdict(LocalizationZone.None, null, 0, false);
        s.Round();
        Assert.All(tab.Chain.Skip(1), n => Assert.Equal(MultiTone.Ok, n.LinkTone));
        Assert.DoesNotContain(tab.Chain, n => n.IsCause);

        s.Verdict = new LocalizationVerdict(LocalizationZone.DestinationSide, null, 4, false);
        s.Round();
        Assert.True(tab.Chain[^1].IsCause);
        Assert.Equal(MultiTone.Warn, tab.Chain[^1].LinkTone);
        await h.Vm.DisposeAsync();
    }

    // ── Tableau ──────────────────────────────────────────────────────────

    [Fact]
    public async Task Table_shows_each_lane_and_turns_orange_above_the_thresholds()
    {
        var h = new Harness();
        var (tab, s) = await h.Started();
        var gw = s.FakeLanes[0];
        gw.Statistics = Stats(1800, 0, avg: 1.2, max: 41, jitter: 0.4);
        gw.Simultaneous = 0;
        gw.SimultaneousTotal = 0;
        var op = s.FakeLanes[1];
        op.Statistics = Stats(1800, 56, avg: 84, max: 187, jitter: 3.9);   // Internet : moyen ≥ 50 ms, mauvais ≥ 150 ms
        op.WindowLoss = 3.1;
        op.Simultaneous = 96;
        op.SimultaneousTotal = 90;
        s.Round();

        var row0 = tab.Rows[0];
        Assert.Equal("Passerelle · DNS", row0.Label);
        Assert.Equal(DisplayFormat.Count(1800), row0.SentText);
        Assert.Equal("0,00 %", row0.LossText);
        Assert.False(row0.LossWarn);
        Assert.False(row0.MaxWarn);   // LAN : 41 ms < 50 ms
        Assert.Equal("0,4 ms", row0.JitterText);
        Assert.Equal("0,00 % / 0,00 %", row0.SimultaneousText);

        var row1 = tab.Rows[1];
        Assert.Equal("3,11 %", row1.LossText);
        Assert.True(row1.LossWarn);
        Assert.Equal("3,10 %", row1.WindowLossText);
        Assert.True(row1.WindowLossWarn);
        Assert.True(row1.AvgWarn);
        Assert.True(row1.MaxWarn);
        Assert.Equal("96,00 % / 90,00 %", row1.SimultaneousText);
        Assert.True(row1.SimultaneousWarn);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Table_shows_a_dash_without_simultaneous_losses_and_for_the_destination()
    {
        var h = new Harness();
        var (tab, s) = await h.Started();
        s.FakeLanes[0].Statistics = Stats(10, 0);
        s.FakeLanes[3].Statistics = Stats(10, 0);
        s.FakeLanes[3].Simultaneous = 50;   // ignoré pour la destination
        s.Round();

        Assert.Equal("—", tab.Rows[0].SimultaneousText);
        Assert.Equal("—", tab.Rows[3].SimultaneousText);
        Assert.False(tab.Rows[3].SimultaneousWarn);
        Assert.Equal("—", tab.Rows[2].LossText);   // jamais envoyé
        await h.Vm.DisposeAsync();
    }

    // ── Couloirs (blocs de 60 tours) ─────────────────────────────────────

    [Fact]
    public async Task Lanes_are_cut_in_blocks_of_sixty_common_rounds()
    {
        var h = new Harness();
        var (_, s) = await h.Started();
        var lost = new Dictionary<string, (ProbeStatus, ushort)> { ["op"] = (ProbeStatus.Timeout, 0), ["dst"] = (ProbeStatus.Timeout, 0) };
        for (var r = 0; r < 70; r++) s.Round(r == 14 ? lost : null);
        var model = new LaneGridModel();
        model.Attach(s);
        Assert.True(model.Update(null));

        Assert.Equal(2, model.Layout.RowCount);
        Assert.Equal((0, 60), (model.Layout[0].Start, model.Layout[0].Length));
        Assert.Equal((60, 10), (model.Layout[1].Start, model.Layout[1].Length));
        var gw = model.LineText(model.Lanes[0], 0, 60);
        var op = model.LineText(model.Lanes[1], 0, 60);
        var dst = model.LineText(model.Lanes[3], 0, 60);
        Assert.Equal(new string('|', 60), gw);
        Assert.Equal('X', op[14]);
        Assert.Equal('X', dst[14]);
        Assert.Equal(op.IndexOf('X'), dst.IndexOf('X'));   // même tour = même colonne
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Rounds_before_a_lane_was_added_are_blank_with_an_explaining_tooltip()
    {
        var h = new Harness();
        var (_, s) = await h.Started();
        s.Rounds(5);
        s.AddFake("c1", LaneRole.Custom, "nas.local", "10.0.0.50", firstRound: 5);
        s.Rounds(5);
        var model = new LaneGridModel();
        model.Attach(s);
        model.Update(null);

        var lane = model.Lanes.First(l => l.Lane.Id == "c1");
        Assert.Equal("     |||||", model.LineText(lane, 0, 10));
        Assert.Contains("ajoutée au tour 6", model.CellTooltip(lane, 2), StringComparison.Ordinal);
        Assert.Contains("5 ms", model.CellTooltip(lane, 7), StringComparison.Ordinal);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Common_markers_split_the_blocks_and_width_reflows_by_groups_of_ten()
    {
        var h = new Harness();
        var (_, s) = await h.Started();
        s.Rounds(30);
        s.Mark(MarkerKind.Paused);
        s.Mark(MarkerKind.Resumed);
        s.Rounds(50);
        var model = new LaneGridModel();
        model.Attach(s);
        model.Update(null);

        Assert.Equal([GridRowKind.Data, GridRowKind.Pause, GridRowKind.Data],
                     Enumerable.Range(0, model.Layout.RowCount).Select(r => model.Layout[r].Kind));
        Assert.Equal((30, 50), (model.Layout[2].Start, model.Layout[2].Length));

        Assert.True(model.Layout.SetRowSymbols(40));   // zone étroite : blocs de 40 tours (lot 19)
        model.Update(null);
        Assert.Equal([(0, 30), (30, 40), (70, 10)],
                     Enumerable.Range(0, model.Layout.RowCount).Where(r => model.Layout[r].Kind == GridRowKind.Data)
                               .Select(r => (model.Layout[r].Start, model.Layout[r].Length)));
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Cell_tooltip_gives_time_latency_or_cause()
    {
        var h = new Harness();
        var (_, s) = await h.Started();
        s.Round(new Dictionary<string, (ProbeStatus, ushort)> { ["net"] = (ProbeStatus.Timeout, 0), ["op"] = (ProbeStatus.Success, 12) });
        s.AddFake("c1", LaneRole.Custom, "nas.local", null);
        var model = new LaneGridModel();
        model.Attach(s);
        model.Update(null);

        var op = model.CellTooltip(model.Lanes[1], 0);
        Assert.Contains("Opérateur (80.10.20.1)", op, StringComparison.Ordinal);
        Assert.Contains("12 ms", op, StringComparison.Ordinal);
        Assert.Contains("tour 1", op, StringComparison.Ordinal);
        Assert.Contains("Perdu · aucune réponse", model.CellTooltip(model.Lanes[2], 0), StringComparison.Ordinal);
        Assert.Contains("non résolue", model.CellTooltip(model.Lanes.First(l => l.Lane.Id == "c1"), 0), StringComparison.Ordinal);
        await h.Vm.DisposeAsync();
    }

    // ── Ouverture dans un onglet de test, fermeture ──────────────────────

    [Fact]
    public async Task Open_destination_in_a_test_tab_uses_the_same_card_and_switches_if_open()
    {
        var h = new Harness();
        var (tab, _) = await h.Started("8.8.8.8", Ethernet);
        await tab.OpenInTestCommand.ExecuteAsync(null);

        var test = Assert.Single(h.Vm.TestTabs);
        Assert.Same(test, h.Vm.SelectedTab);
        Assert.Equal(Ethernet.Id, test.TestCard?.Id);
        Assert.True(test.IsActive);   // démarré

        h.Vm.SelectedTab = tab;
        await tab.OpenInTestCommand.ExecuteAsync(null);
        Assert.Single(h.Vm.TestTabs);
        Assert.Same(test, h.Vm.SelectedTab);
        Assert.Single(h.Tests.Sessions);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Closing_a_running_multi_asks_without_export_then_discards()
    {
        var h = new Harness();
        var (tab, s) = await h.Started();
        await h.Vm.CloseTabCommand.ExecuteAsync(tab);

        Assert.Same(tab, h.Vm.PendingClose);
        Assert.False(h.Vm.PendingCloseCanExport);
        Assert.False(h.Vm.ConfirmCloseExportCommand.CanExecute(null));
        Assert.Contains("multi-cibles", h.Vm.PendingCloseText, StringComparison.Ordinal);
        Assert.Contains(tab, h.Vm.Tabs);

        await h.Vm.ConfirmCloseDiscardCommand.ExecuteAsync(null);
        Assert.DoesNotContain(tab, h.Vm.Tabs);
        Assert.True(s.Stopped);
        Assert.True(s.Disposed);
        Assert.Same(h.Vm.NearbyTab, h.Vm.SelectedTab);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Closing_never_started_is_direct_and_a_stopped_unexported_one_asks()
    {
        var h = new Harness();
        var idle = h.Vm.OpenMultiTab("1.1.1.1", null)!;
        await h.Vm.CloseTabCommand.ExecuteAsync(idle);
        Assert.Null(h.Vm.PendingClose);
        Assert.DoesNotContain(idle, h.Vm.Tabs);

        var (tab, _) = await h.Started();
        await tab.StopCommand.ExecuteAsync(null);
        Assert.False(tab.IsActive);
        Assert.Contains("non exporté", tab.TabTooltip, StringComparison.Ordinal);
        await h.Vm.CloseTabCommand.ExecuteAsync(tab);
        Assert.Same(tab, h.Vm.PendingClose);
        h.Vm.CancelCloseCommand.Execute(null);
        Assert.Null(h.Vm.PendingClose);
        Assert.Contains(tab, h.Vm.Tabs);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Window_close_stops_tests_and_multi_targets()
    {
        var h = new Harness();
        var (_, s) = await h.Started();
        var test = h.Vm.OpenTestTab("8.8.4.4", null)!;
        await test.StartCommand.ExecuteAsync(null);
        await h.Vm.DisposeAsync();

        Assert.True(s.Disposed);
        Assert.True(h.Tests.Sessions[0].Disposed);
    }

    // ── Linux, pause, rafraîchissement, journal ──────────────────────────

    [Fact]
    public async Task Linux_greys_the_interface_list()
    {
        var h = new Harness(windows: false);
        var tab = h.Vm.OpenMultiTab("8.8.8.8", Ethernet)!;
        Assert.False(tab.SupportsInterfaceSelection);
        Assert.False(tab.CanChooseInterface);
        Assert.Equal(TestTabViewModel.LinuxInterfaceTooltip, tab.InterfaceListTooltip);
        Assert.Equal([InterfaceChoice.Automatic], tab.Interfaces);
        Assert.Null(tab.SourceInterface);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Pause_and_resume_follow_the_session()
    {
        var h = new Harness();
        var (tab, s) = await h.Started();
        tab.TogglePauseCommand.Execute(null);
        Assert.Equal(SessionState.Paused, s.State);
        Assert.True(tab.IsPaused);
        Assert.Equal("En pause", tab.StatusText);
        Assert.True(tab.CanAddLane);   // ajout possible en pause
        tab.TogglePauseCommand.Execute(null);
        Assert.False(tab.IsPaused);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Rounds_are_coalesced_into_one_post_showing_the_last_round()
    {
        var h = new Harness(queued: true);
        var tab = h.Vm.OpenMultiTab("8.8.8.8", null)!;
        var start = tab.StartCommand.ExecuteAsync(null);
        h.Drain();
        await start;
        var s = h.Multi.Sessions[0];
        var reads = s.SnapshotReads;

        for (var i = 0; i < 25; i++) s.Round();
        Assert.Single(h.Queue);
        s.Verdict = new LocalizationVerdict(LocalizationZone.None, null, 0, false);
        s.Round();
        Assert.Single(h.Queue);
        h.Drain();

        Assert.Equal(26, tab.GridSnapshot!.Rounds);
        Assert.Equal("Aucune perte à localiser", tab.VerdictTitle);
        Assert.Equal(reads, s.SnapshotReads);   // instantané du tour : pas de relecture

        s.RaiseLanesChanged();   // couloirs changés : relecture
        h.Drain();
        Assert.Equal(reads + 1, s.SnapshotReads);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Refresh_errors_are_caught_and_shown_briefly()
    {
        var h = new Harness();
        var (tab, s) = await h.Started();
        s.ThrowOnSnapshot = true;
        s.RaiseLanesChanged();

        Assert.NotNull(tab.LastError);
        Assert.DoesNotContain("snapshot", tab.LastError, StringComparison.Ordinal);
        Assert.Contains("le diagnostic continue", tab.LastError, StringComparison.Ordinal);
        await h.Vm.DisposeAsync();
    }

    [Fact]
    public async Task Run_monitor_line_describes_a_multi_target_tab()
    {
        var h = new Harness();
        var (tab, s) = await h.Started();
        s.Verdict = new LocalizationVerdict(LocalizationZone.OperatorAccess, "op", 3.4, false);
        s.Rounds(3);

        var line = RunMonitor.DescribeMulti("bilan", s, tab.Title, 2);
        Assert.NotNull(line);
        Assert.StartsWith("Bilan (bilan) : 8.8.8.8 · Automatique (multi-cibles) depuis 00:00:", line, StringComparison.Ordinal);
        Assert.Contains("tours 3, couloirs 4", line, StringComparison.Ordinal);
        Assert.Contains("verdict : Pertes à partir de : accès opérateur", line, StringComparison.Ordinal);
        Assert.Contains("pertes destination (1 min) 3,40 %", line, StringComparison.Ordinal);
        Assert.Null(RunMonitor.DescribeMulti("bilan", new FakeMultiSession(new MultiTargetOptions("x"), StartError.None), "x", 1));
        await h.Vm.DisposeAsync();
    }
}

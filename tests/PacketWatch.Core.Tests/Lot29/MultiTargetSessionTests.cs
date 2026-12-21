using System.Net;
using Microsoft.Extensions.Time.Testing;
using PacketWatch.Core.Host;
using PacketWatch.Core.Multi;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Tests.Lot25;

namespace PacketWatch.Core.Tests.Lot29;

/// <summary>Lot 29 : session multi-cibles (ordonnanceur commun, magasins, statistiques, verdict, ajout / retrait, carte, réseau, libération).</summary>
public class MultiTargetSessionTests
{
    private const string Gw = "192.168.1.254";
    private const string Op = "80.10.20.1";
    private const string Net = "1.1.1.1";
    private const string Dst = "93.184.216.34";

    private static string[] Ids(IMultiTargetSession s) => s.Lanes.Select(l => l.Id).ToArray();

    // ------------------------------------------------------------------ Démarrage et couloirs

    [Fact]
    public async Task Start_builds_default_lanes_from_nearest_to_farthest()
    {
        var bench = new MultiBench();
        var session = bench.Create();
        var changes = 0;
        session.LanesChanged += (_, _) => changes++;

        Assert.Equal(StartError.None, await session.StartAsync());

        Assert.Equal(SessionState.Running, session.State);
        Assert.Equal(["gw", "op", "net", "dst"], Ids(session));
        Assert.True(session.Lanes[0].MergedWithDns);
        Assert.Equal(IPAddress.Parse(Dst), session.Info!.TargetAddress);
        Assert.Equal(PingImplementation.DotNet, session.Info.Implementation);
        Assert.Equal(1, changes);
        Assert.Equal(IPAddress.Parse(Dst), bench.Operators.Calls.Single().Target);
        Assert.Null(bench.Operators.Calls.Single().Source);
        Assert.Equal(1, bench.AutomaticCreated); // un envoi partagé en automatique
        Assert.Same(MultiSnapshot.Empty.Verdict, session.Snapshot.Verdict);
    }

    [Fact]
    public async Task Operator_not_found_or_failing_leaves_lane_out()
    {
        var bench = new MultiBench();
        bench.Operators.Result = null;
        Assert.Equal(["gw", "net", "dst"], Ids(await bench.StartAsync()));

        var failing = new MultiBench();
        failing.Operators.Throw = true;
        Assert.Equal(["gw", "net", "dst"], Ids(await failing.StartAsync()));
    }

    [Fact]
    public async Task Imposed_lanes_are_used_as_given()
    {
        var bench = new MultiBench();
        var session = bench.Create(new MultiTargetOptions("srv.example")
        {
            Lanes = [new LaneDefinition("a", LaneRole.Custom, "NAS", "nas.local"), new LaneDefinition("b", LaneRole.Internet, "Q9", "9.9.9.9")],
        });

        Assert.Equal(StartError.None, await session.StartAsync());

        Assert.Equal(["a", "b", "dst"], Ids(session)); // destination ajoutée en dernier
        Assert.Empty(bench.Operators.Calls);
        Assert.Empty(bench.Gateways.Calls);
        Assert.Equal(IPAddress.Parse("192.168.1.20"), session.Snapshot.Lanes[0].Address);
    }

    [Fact]
    public async Task Unresolvable_imposed_lane_is_kept_in_error_and_never_pinged()
    {
        var bench = new MultiBench();
        var session = bench.Create(new MultiTargetOptions("srv.example")
        {
            Lanes = [new LaneDefinition("x", LaneRole.Custom, "inconnu", "absent.example"), new LaneDefinition("dst", LaneRole.Destination, "srv", "srv.example")],
        });
        await session.StartAsync();
        await bench.RoundsAsync(session, 3);

        var lane = session.Snapshot.Lanes[0];
        Assert.Null(lane.Address);
        Assert.Equal(0, lane.Statistics.Sent);
        Assert.Equal(3, session.GetResults("x")!.Count); // tours alignés, emplacements absents
        Assert.Equal(-1, session.GetResults("x")![0].OffsetMs);
        Assert.Equal(3, bench.Network.Count(Dst));
    }

    [Theory]
    [InlineData("", StartError.EmptyDestination)]
    [InlineData("bad name!", StartError.InvalidDestination)]
    [InlineData("absent.example", StartError.ResolutionFailed)]
    public async Task Start_errors_are_reported_cleanly(string destination, StartError expected)
    {
        var bench = new MultiBench();
        var session = bench.Create(destination);
        Assert.Equal(expected, await session.StartAsync());
        Assert.Equal(SessionState.Idle, session.State);
        Assert.Empty(session.Lanes);
        Assert.Equal(StartError.InvalidState, await (await bench.StartAsync()).StartAsync());
    }

    [Fact]
    public async Task Invalid_interval_is_refused()
    {
        var session = new MultiBench().Create(intervalMs: 300);
        Assert.Equal(StartError.InvalidOptions, await session.StartAsync());
    }

    // ------------------------------------------------------------------ Ordonnanceur commun et magasins

    [Fact]
    public async Task Each_round_pings_every_lane_at_the_same_instant()
    {
        var bench = new MultiBench();
        var session = await bench.StartAsync();
        var completed = new List<int>();
        session.RoundCompleted += (_, e) => completed.Add(e.Round);

        await bench.RoundsAsync(session, 5);

        Assert.Equal([0, 1, 2, 3, 4], completed);
        foreach (var id in Ids(session))
        {
            var store = session.GetResults(id)!;
            Assert.Equal(5, store.Count);
            for (var r = 0; r < 5; r++)
            {
                Assert.Equal(r, store[r].Sequence);
                Assert.Equal(r * 200, store[r].OffsetMs); // même instant pour tous les couloirs
                Assert.Equal(ProbeStatus.Success, store[r].Status);
            }
        }

        Assert.Equal(20, bench.Network.Sent.Count);
        Assert.Equal(5, session.Snapshot.Rounds);
        Assert.Null(session.GetResults("zz"));
    }

    [Fact]
    public async Task Automatic_loop_follows_interval_on_fake_clock()
    {
        var bench = new MultiBench();
        var session = bench.Factory().Create(new MultiTargetOptions("srv.example") { Probe = new ProbeOptions { IntervalMs = 500 } });
        var rounds = 0;
        session.RoundCompleted += (_, _) => Interlocked.Increment(ref rounds);
        Assert.Equal(StartError.None, await session.StartAsync());

        await WaitUntil(() => Volatile.Read(ref rounds) >= 1);
        for (var i = 0; i < 4; i++)
        {
            var expected = i + 2;
            await WaitUntil(() => bench.Network.Sent.Count >= 4 * (expected - 1));
            bench.Time.Advance(TimeSpan.FromMilliseconds(500));
            await WaitUntil(() => Volatile.Read(ref rounds) >= expected);
        }

        await session.StopAsync();
        var store = session.GetResults("dst")!;
        Assert.Equal(5, store.Count);
        Assert.Equal([0, 500, 1000, 1500, 2000], Enumerable.Range(0, 5).Select(r => store[r].OffsetMs));
        Assert.Equal(store[3].OffsetMs, session.GetResults("gw")![3].OffsetMs);
        await session.DisposeAsync();
    }

    [Fact]
    public async Task Pause_stops_rounds_and_adds_markers()
    {
        var bench = new MultiBench();
        var session = await bench.StartAsync();
        await bench.RoundsAsync(session, 2);

        session.Pause();
        Assert.Equal(SessionState.Paused, session.State);
        await bench.RoundsAsync(session, 3);
        Assert.Equal(2, session.GetResults("dst")!.Count);

        session.Resume();
        await bench.RoundsAsync(session, 1);
        Assert.Equal(SessionState.Running, session.State);
        Assert.Equal(3, session.GetResults("dst")!.Count);
        Assert.Equal([MarkerKind.Paused, MarkerKind.Resumed], session.GetMarkers().Select(m => m.Kind));
        Assert.All(session.GetMarkers(), m => Assert.Equal(2, m.BeforeSequence));
    }

    [Fact]
    public async Task Lane_statistics_include_jitter()
    {
        var bench = new MultiBench();
        var session = await bench.StartAsync();
        ushort[] rtts = [10, 14, 12, 20];
        await bench.RoundsAsync(session, 5, i =>
        {
            if (i < 4) bench.Network.Ok(Dst, rtts[i]); else bench.Network.Lose(Dst);
        });

        var dst = session.Snapshot.Lanes.Single(l => l.Lane.Role == LaneRole.Destination).Statistics;
        Assert.Equal(5, dst.Sent);
        Assert.Equal(1, dst.Lost);
        Assert.Equal(20, dst.LossPercent);
        Assert.Equal(14, dst.AvgRttMs);
        Assert.Equal(20, dst.MaxRttMs);
        Assert.Equal((4 + 2 + 8) / 3.0, dst.JitterMs!.Value, 6);
        Assert.Equal(0, session.Snapshot.Lanes[0].Statistics.Lost);
    }

    // ------------------------------------------------------------------ Pertes simultanées et verdict

    [Fact]
    public async Task Simultaneous_losses_window_and_total()
    {
        var bench = new MultiBench();
        var session = await bench.StartAsync(intervalMs: 1000);

        // 10 tours : 4 pertes de la destination, dont 2 au même tour qu'une perte de la passerelle.
        await bench.RoundsAsync(session, 10, i =>
        {
            bench.Network.Reset();
            if (i is 1 or 3 or 5 or 7) bench.Network.Lose(Dst);
            if (i is 1 or 3) bench.Network.Lose(Gw);
        });

        var gw = session.Snapshot.Lanes[0];
        Assert.Equal(50, gw.SimultaneousPercent);
        Assert.Equal(50, gw.SimultaneousPercentTotal);
        Assert.Equal(0, session.Snapshot.Lanes[1].SimultaneousPercent);
        Assert.Null(session.Snapshot.Lanes[^1].SimultaneousPercent);
        Assert.Null(session.Snapshot.Lanes[^1].SimultaneousPercentTotal);

        // 61 s sans perte : la fenêtre ne voit plus les pertes, le cumul les garde.
        bench.Network.Reset();
        await bench.RoundsAsync(session, 61);
        gw = session.Snapshot.Lanes[0];
        Assert.Null(gw.SimultaneousPercent);
        Assert.Equal(0, gw.WindowLossPercent);
        Assert.Equal(50, gw.SimultaneousPercentTotal);
    }

    [Fact]
    public async Task Verdict_points_to_local_network_when_gateway_loses_with_destination()
    {
        var bench = new MultiBench();
        var session = await bench.StartAsync();
        MultiSnapshot? last = null;
        session.RoundCompleted += (_, e) => last = e.Snapshot;

        await bench.RoundsAsync(session, 99, i => { bench.Network.Reset(); if (i % 10 == 0) bench.Network.Lose(Gw, Op, Net, Dst); });
        Assert.Equal(LocalizationZone.Pending, last!.Verdict.Zone);

        await bench.RoundsAsync(session, 1);
        Assert.Equal(LocalizationZone.LocalNetwork, last.Verdict.Zone);
        Assert.Equal("gw", last.Verdict.FirstLossyLaneId);
        Assert.Equal(10, last.Verdict.DestinationLossPercent);
        Assert.False(last.Verdict.SuggestHostCheck);
        Assert.Equal(last.Verdict, session.Snapshot.Verdict);
    }

    [Theory]
    [InlineData(new[] { Op, Net, Dst }, LocalizationZone.OperatorAccess, "op")]
    [InlineData(new[] { Net, Dst }, LocalizationZone.BeyondOperator, "net")]
    [InlineData(new[] { Dst }, LocalizationZone.DestinationSide, null)]
    [InlineData(new string[0], LocalizationZone.None, null)]
    public async Task Verdict_for_each_zone(string[] losing, LocalizationZone zone, string? lane)
    {
        var bench = new MultiBench();
        var session = await bench.StartAsync();
        await bench.RoundsAsync(session, 100, i => { bench.Network.Reset(); if (i % 20 == 0) bench.Network.Lose(losing); });

        var verdict = session.Snapshot.Verdict;
        Assert.Equal(zone, verdict.Zone);
        Assert.Equal(lane, verdict.FirstLossyLaneId);
    }

    [Fact]
    public async Task Gateway_in_cause_with_host_event_suggests_host_check()
    {
        var bench = new MultiBench();
        var session = await bench.StartAsync();
        var lease = bench.Registry.Leases.Single();
        Assert.Equal("{ETH}", lease.InterfaceId);
        lease.Raise(new HostEvent(bench.Time.GetUtcNow(), HostEventKind.LinkDown, "{ETH}"));

        await bench.RoundsAsync(session, 100, i => { bench.Network.Reset(); if (i % 10 == 0) bench.Network.Lose(Gw, Dst); });

        Assert.True(session.Snapshot.Verdict.SuggestHostCheck);
        Assert.Contains(session.GetMarkers(), m => m.Kind == MarkerKind.HostEvent);
        Assert.NotNull(session.Host);
    }

    [Fact]
    public async Task Without_host_monitoring_no_host_and_no_suggestion()
    {
        var bench = new MultiBench { WithHost = false };
        var session = await bench.StartAsync();
        Assert.Null(session.Host);

        var disabled = new MultiBench();
        var s2 = disabled.Create(new MultiTargetOptions("srv.example") { Host = new HostOptions { Enabled = false } });
        await s2.StartAsync();
        Assert.Null(s2.Host);
        Assert.Empty(disabled.Registry.Leases);
    }

    // ------------------------------------------------------------------ Réseau perdu / rétabli

    [Fact]
    public async Task Network_unavailable_is_not_counted_as_loss_to_locate()
    {
        var bench = new MultiBench();
        var session = await bench.StartAsync();
        bench.Routes.Route = null;
        await bench.RoundsAsync(session, 100, _ =>
        {
            foreach (var a in new[] { Gw, Op, Net, Dst }) bench.Network.Set(a, ProbeStatus.NetworkUnavailable);
        });

        var snap = session.Snapshot;
        Assert.Equal(LocalizationZone.Pending, snap.Verdict.Zone); // aucun résultat compté
        Assert.Equal(0, snap.Lanes[^1].WindowLossPercent);
        Assert.Equal(100, snap.Lanes[^1].Statistics.Lost); // cumul : comme un test (« Perdu · réseau indisponible »)
        Assert.Contains(session.GetMarkers(), m => m.Kind == MarkerKind.NetworkLost); // revérification sur « réseau indisponible »

        bench.Routes.Route = Lot4.Routes.Ethernet;
        bench.Network.Reset();
        bench.Monitors.Single().Raise();
        Assert.Equal(MarkerKind.NetworkRestored, session.GetMarkers()[^1].Kind);
        Assert.NotNull(session.Info!.Route);
    }

    [Fact]
    public async Task Route_change_adds_marker_and_moves_host()
    {
        var bench = new MultiBench();
        var session = await bench.StartAsync();
        bench.Routes.Route = Lot4.Routes.Vpn;
        bench.Monitors.Single().Raise();
        Assert.Equal(MarkerKind.RouteChanged, session.GetMarkers().Last(m => m.Kind != MarkerKind.HostEvent).Kind);
        Assert.Equal("VPN", session.Info!.Route!.InterfaceName);
    }

    // ------------------------------------------------------------------ Carte imposée

    [Fact]
    public async Task Imposed_card_on_windows_binds_one_native_sender_per_lane()
    {
        var bench = new MultiBench();
        var session = await bench.StartAsync(card: MultiBench.Card);

        Assert.Equal(PingImplementation.Native, session.Info!.Implementation);
        Assert.Equal("Ethernet", session.Info.SourceInterface!.Name);
        Assert.Equal(0, bench.AutomaticCreated);
        Assert.Equal(FakeInterfaceRoutes.Source, bench.Operators.Calls.Single().Source); // découverte liée à la carte
        Assert.Equal(MultiBench.Card.Id, bench.Gateways.Calls.Single().Card!.Id);

        await bench.RoundsAsync(session, 1);
        Assert.Equal(4, bench.Network.Senders.Count);
        Assert.All(bench.Network.Sent, s => Assert.Equal(FakeInterfaceRoutes.Source, s.Source));
        Assert.Equal(MultiBench.Card.Id, bench.Registry.Leases.Single().InterfaceId); // relevé du poste : carte imposée
    }

    [Fact]
    public async Task Imposed_card_on_linux_is_unsupported()
    {
        var bench = new MultiBench { Policy = new PingSenderPolicy { NativeSupported = false } };
        Assert.Equal(StartError.InterfaceSelectionUnsupported, await bench.Create(card: MultiBench.Card).StartAsync());

        var noBound = new MultiBench { WithBoundSender = false };
        Assert.Equal(StartError.InterfaceSelectionUnsupported, await noBound.Create(card: MultiBench.Card).StartAsync());
        Assert.Empty(noBound.Resolver.Families); // refus avant la résolution
    }

    [Fact]
    public async Task Ping_dotnet_with_card_requires_automatic_route_through_it()
    {
        var bench = new MultiBench { Policy = new PingSenderPolicy(ForceDotNet: true) { NativeSupported = true } };
        bench.CardRoutes.Next = FakeInterfaceRoutes.Ok(FakeInterfaceRoutes.Source, viaAutomatic: false);
        Assert.Equal(StartError.InterfaceSelectionUnsupported, await bench.Create(card: MultiBench.Card).StartAsync());

        bench.CardRoutes.Next = FakeInterfaceRoutes.Ok(FakeInterfaceRoutes.Source, viaAutomatic: true);
        var session = bench.Create(card: MultiBench.Card);
        Assert.Equal(StartError.None, await session.StartAsync());
        Assert.Equal(PingImplementation.DotNet, session.Info!.Implementation);
    }

    [Theory]
    [InlineData(InterfaceRouteStatus.Unavailable, StartError.InterfaceUnavailable)]
    [InlineData(InterfaceRouteStatus.NoRoute, StartError.InterfaceNoRoute)]
    [InlineData(InterfaceRouteStatus.NoAddressForFamily, StartError.InterfaceNoAddressForFamily)]
    public async Task Card_errors_are_start_errors(InterfaceRouteStatus status, StartError expected)
    {
        var bench = new MultiBench();
        bench.CardRoutes.Next = FakeInterfaceRoutes.Fail(status);
        Assert.Equal(expected, await bench.Create(card: MultiBench.Card).StartAsync());
    }

    [Fact]
    public async Task Card_family_drives_resolution()
    {
        var bench = new MultiBench();
        await bench.Create("v6.example", MultiBench.Card).StartAsync();
        Assert.Equal(AddressFamilyPreference.IPv4Only, bench.Resolver.Families[0]); // carte IPv4 seule
    }

    [Fact]
    public async Task Card_lost_and_back_updates_sources()
    {
        var bench = new MultiBench();
        var session = await bench.StartAsync(card: MultiBench.Card);

        bench.CardRoutes.Next = FakeInterfaceRoutes.Fail(InterfaceRouteStatus.Unavailable);
        bench.Monitors.Single().Raise();
        Assert.Equal(MarkerKind.NetworkLost, session.GetMarkers()[^1].Kind);
        Assert.Null(session.Info!.Route);

        var renewed = IPAddress.Parse("192.168.1.9");
        bench.CardRoutes.Next = FakeInterfaceRoutes.Ok(renewed);
        bench.Monitors.Single().Raise();
        Assert.Equal(MarkerKind.NetworkRestored, session.GetMarkers()[^1].Kind);

        await bench.RoundsAsync(session, 1);
        Assert.All(bench.Network.Sent, s => Assert.Equal(renewed, s.Source));
    }

    // ------------------------------------------------------------------ Ajout / retrait à chaud

    [Fact]
    public async Task Added_lane_starts_at_next_round_without_counting_earlier_rounds()
    {
        var bench = new MultiBench();
        var session = await bench.StartAsync();
        await bench.RoundsAsync(session, 3);

        Assert.Equal(LaneError.None, await session.AddLaneAsync(" 9.9.9.9 "));
        await bench.RoundsAsync(session, 2);

        Assert.Equal(["gw", "op", "net", "c1", "dst"], Ids(session)); // public : avant la destination
        var lane = session.Snapshot.Lanes.Single(l => l.Lane.Id == "c1");
        Assert.Equal(3, lane.FirstRound);
        Assert.Equal(LaneRole.Custom, lane.Lane.Role);
        Assert.Equal("9.9.9.9", lane.Lane.Label);
        Assert.Equal(2, lane.Statistics.Sent);
        Assert.Equal(0, lane.Statistics.Lost);
        var store = session.GetResults("c1")!;
        Assert.Equal(5, store.Count);
        Assert.Equal(-1, store[0].OffsetMs);
        Assert.Equal(ProbeStatus.Success, store[3].Status);
        Assert.Equal(store[3].OffsetMs, session.GetResults("dst")![3].OffsetMs);
    }

    [Fact]
    public async Task Added_private_target_is_placed_after_gateway()
    {
        var session = await new MultiBench().StartAsync();
        Assert.Equal(LaneError.None, await session.AddLaneAsync("nas.local"));
        Assert.Equal(["gw", "c1", "op", "net", "dst"], Ids(session));
        Assert.Equal(IPAddress.Parse("192.168.1.20"), session.Snapshot.Lanes[1].Address);
    }

    [Theory]
    [InlineData("", LaneError.InvalidTarget)]
    [InlineData("bad name!", LaneError.InvalidTarget)]
    [InlineData("absent.example", LaneError.ResolutionFailed)]
    [InlineData("1.1.1.1", LaneError.Duplicate)]
    [InlineData("srv.example", LaneError.Duplicate)]
    public async Task Add_errors(string target, LaneError expected)
    {
        var session = await new MultiBench().StartAsync();
        Assert.Equal(expected, await session.AddLaneAsync(target));
        Assert.Equal(4, session.Lanes.Count);
    }

    [Fact]
    public async Task Six_lanes_at_most()
    {
        var session = await new MultiBench().StartAsync();
        Assert.Equal(LaneError.None, await session.AddLaneAsync("9.9.9.9"));
        Assert.Equal(LaneError.None, await session.AddLaneAsync("8.8.8.8"));
        Assert.Equal(LaneError.TooManyLanes, await session.AddLaneAsync("8.8.4.4"));
        Assert.Equal(MultiTargetOptions.MaxLanes, session.Lanes.Count);
    }

    [Fact]
    public async Task Add_with_card_without_family_address_is_refused()
    {
        var bench = new MultiBench();
        var session = await bench.StartAsync(card: MultiBench.Card);
        bench.CardRoutes.Next = FakeInterfaceRoutes.Fail(InterfaceRouteStatus.NoAddressForFamily);
        Assert.Equal(LaneError.NoAddressForFamily, await session.AddLaneAsync("8.8.8.8"));
    }

    [Fact]
    public async Task Add_or_remove_outside_running_is_refused()
    {
        var bench = new MultiBench();
        var session = bench.Create();
        Assert.Equal(LaneError.InvalidState, await session.AddLaneAsync("9.9.9.9"));
        Assert.Equal(LaneError.InvalidState, session.RemoveLane("gw"));

        await session.StartAsync();
        await session.StopAsync();
        Assert.Equal(LaneError.InvalidState, await session.AddLaneAsync("9.9.9.9"));
        Assert.Equal(LaneError.InvalidState, session.RemoveLane("gw"));
    }

    [Fact]
    public async Task Remove_lane_and_destination_guard()
    {
        var bench = new MultiBench();
        var session = await bench.StartAsync();
        var changes = 0;
        session.LanesChanged += (_, _) => changes++;
        await bench.RoundsAsync(session, 2);

        Assert.Equal(LaneError.None, session.RemoveLane("op"));
        Assert.Equal(LaneError.CannotRemoveDestination, session.RemoveLane("dst"));
        Assert.Equal(LaneError.UnknownLane, session.RemoveLane("op"));
        Assert.Null(session.GetResults("op"));
        Assert.Equal(1, changes);

        await bench.RoundsAsync(session, 1);
        Assert.Equal(2, bench.Network.Count(Op));
        Assert.Equal(3, session.GetResults("dst")!.Count);
        Assert.Equal(LaneError.None, await session.AddLaneAsync(Op)); // place libérée, même adresse acceptée
    }

    // ------------------------------------------------------------------ Arrêt, libération, robustesse

    [Fact]
    public async Task Stop_is_idempotent_and_keeps_results()
    {
        var bench = new MultiBench();
        var session = await bench.StartAsync();
        await bench.RoundsAsync(session, 2);

        var stop = session.StopAsync();
        Assert.Same(stop, session.StopAsync());
        await stop;
        Assert.Equal(SessionState.Stopped, session.State);
        await bench.RoundsAsync(session, 2);
        Assert.Equal(2, session.GetResults("dst")!.Count);
        Assert.Equal(2, session.Snapshot.Rounds);
        Assert.False(session.IsSaved);
        session.MarkSaved();
        Assert.True(session.IsSaved);
    }

    [Fact]
    public async Task Dispose_is_idempotent_and_releases_everything()
    {
        var bench = new MultiBench();
        var session = await bench.StartAsync(card: MultiBench.Card);
        await bench.RoundsAsync(session, 1);

        await session.DisposeAsync();
        await session.DisposeAsync();

        Assert.Equal(SessionState.Stopped, session.State);
        Assert.All(bench.Network.Senders, s => Assert.True(s.Disposed));
        Assert.True(bench.Monitors.Single().Disposed);
        Assert.False(bench.Monitors.Single().HasSubscribers);
        Assert.True(bench.Registry.Leases.Single().Disposed);
        Assert.Equal(LaneError.InvalidState, await session.AddLaneAsync("9.9.9.9"));
    }

    [Fact]
    public async Task Dispose_during_start_cancels_it()
    {
        var bench = new MultiBench();
        bench.Resolver.Gate = new TaskCompletionSource();
        var session = bench.Create();
        var start = session.StartAsync();
        await session.DisposeAsync();
        bench.Resolver.Gate.SetResult();
        Assert.NotEqual(StartError.None, await start);
        Assert.Empty(session.Lanes);
    }

    [Fact]
    public async Task Stop_during_start_returns_cancelled()
    {
        var bench = new MultiBench();
        bench.Resolver.Gate = new TaskCompletionSource();
        var session = bench.Create();
        var start = session.StartAsync();
        await session.StopAsync();
        Assert.Equal(StartError.Cancelled, await start);
        Assert.Equal(SessionState.Stopped, session.State);
    }

    [Fact]
    public async Task Throwing_subscribers_do_not_break_the_diagnostic()
    {
        var bench = new MultiBench();
        var session = bench.Create();
        session.RoundCompleted += (_, _) => throw new InvalidOperationException("abonné");
        session.StateChanged += (_, _) => throw new InvalidOperationException("abonné");
        session.LanesChanged += (_, _) => throw new InvalidOperationException("abonné");
        session.MarkerAdded += (_, _) => throw new InvalidOperationException("abonné");

        Assert.Equal(StartError.None, await session.StartAsync());
        await bench.RoundsAsync(session, 2);
        session.Pause();
        session.Resume();
        Assert.Equal(LaneError.None, await session.AddLaneAsync("9.9.9.9"));
        Assert.Equal(2, session.GetResults("dst")!.Count);
    }

    [Fact]
    public async Task Failing_sender_becomes_a_loss_not_an_exception()
    {
        var bench = new MultiBench();
        var factory = new MultiTargetSessionFactory(bench.Resolver, bench.Routes, new Lot4.FakeClassifier(), () => new ThrowingSender(),
            timeProvider: bench.Time);
        var session = factory.CreateManual(new MultiTargetOptions(Dst));
        Assert.Equal(StartError.None, await session.StartAsync());
        Assert.Equal(["net", "dst"], Ids(session));
        await session.RunRoundAsync();
        Assert.Equal(ProbeStatus.Error, session.GetResults("dst")![0].Status);
        Assert.Equal(1, session.Snapshot.Lanes[^1].Statistics.Lost);
    }

    [Fact]
    public void Default_factory_is_wired()
    {
        var factory = MonitoringSessionFactoryDefaults.CreateMulti();
        Assert.Same(MonitoringSessionFactoryDefaults.HostMonitors, factory.HostMonitors);
        Assert.Same(PingSenderPolicy.Default, factory.SenderPolicy);
        var forced = MonitoringSessionFactoryDefaults.CreateMulti(new PingSenderPolicy(ForceDotNet: true));
        Assert.True(forced.SenderPolicy.ForceDotNet);
        IMultiTargetSessionFactory contract = factory;
        var session = contract.Create(new MultiTargetOptions("127.0.0.1"));
        Assert.Equal(SessionState.Idle, session.State);
        Assert.Equal(LaneError.InvalidState, session.RemoveLane("dst"));
    }

    private sealed class ThrowingSender : IPingSender
    {
        public ValueTask<PingOutcome> SendAsync(IPAddress target, int timeoutMs, int packetSize, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("envoi");

        public void Dispose() { }
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var limit = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < limit, "délai dépassé");
            await Task.Delay(5);
        }
    }
}

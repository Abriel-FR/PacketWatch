using PacketWatch.Core.Multi;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Tests.Lot29;

/// <summary>Lot 29 : fenêtre, pertes simultanées, verdict (chaque zone, Pending, seuils).</summary>
public class LocalizationAnalyzerTests
{
    private static readonly MultiTargetOptions Options = new("srv.example");

    /// <summary>« . » réponse, « X » perte, « n » réseau indisponible, « p » en vol, « _ » absent (avant l'ajout).</summary>
    private static LaneView View(LaneRole role, string pattern, bool isLan = false, bool hasAddress = true)
    {
        var store = new ResultStore();
        var first = pattern.TakeWhile(c => c == '_').Count();
        for (var r = 0; r < pattern.Length; r++)
        {
            var status = pattern[r] switch
            {
                '.' => ProbeStatus.Success,
                'X' => ProbeStatus.Timeout,
                'n' => ProbeStatus.NetworkUnavailable,
                _ => ProbeStatus.Pending,
            };
            var offset = pattern[r] == '_' ? -1 : r * 200;
            store.Append(new ProbeResult(r, offset, 0, ProbeStatus.Pending));
            store.Complete(new ProbeResult(r, offset, 5, status));
        }

        return new LaneView(new LaneDefinition(role.ToString(), role, role.ToString(), "x"), store, first, hasAddress, isLan);
    }

    private static string Repeat(string block, int times) => string.Concat(Enumerable.Repeat(block, times));

    private static LocalizationVerdict Decide(int minSamples, bool hostEvents, params LaneView[] lanes)
    {
        var dst = Array.FindIndex(lanes, l => l.Lane.Role == LaneRole.Destination);
        var windows = LocalizationAnalyzer.Window(lanes, dst, 0, lanes[dst].Store.Count);
        return LocalizationAnalyzer.Decide(lanes, windows, dst, Options, minSamples, hostEvents);
    }

    [Theory]
    [InlineData(ProbeStatus.Success, 5, 0, "Ok")]
    [InlineData(ProbeStatus.Timeout, 5, 0, "Lost")]
    [InlineData(ProbeStatus.Unreachable, 5, 0, "Lost")]
    [InlineData(ProbeStatus.Error, 5, 0, "Lost")]
    [InlineData(ProbeStatus.NetworkUnavailable, 5, 0, "Neutral")]
    [InlineData(ProbeStatus.Pending, 5, 0, "Pending")]
    [InlineData(ProbeStatus.Success, 5, 6, "Absent")]
    public void Outcome_mapping(ProbeStatus status, int round, int firstRound, string expected) =>
        Assert.Equal(expected, LocalizationAnalyzer.Outcome(new ProbeResult(round, 100, 5, status), round, firstRound).ToString());

    [Fact]
    public void Absent_placeholder_is_never_counted()
    {
        Assert.Equal(LaneOutcome.Absent, LocalizationAnalyzer.Outcome(new ProbeResult(3, -1, 0, ProbeStatus.Pending), 3, 0));
        var w = LocalizationAnalyzer.Window([View(LaneRole.Custom, "___X."), View(LaneRole.Destination, "XXXX.")], 1, 0, 5);
        Assert.Equal(2, w[0].Completed);
        Assert.Equal(50, w[0].LossPercent);
    }

    [Fact]
    public void Window_loss_ignores_network_unavailable_and_pending()
    {
        var w = LocalizationAnalyzer.Window([View(LaneRole.Destination, "..X.nnnp")], 0, 0, 8);
        Assert.Equal(new LaneWindow(4, 1, 0, 0), w[0]);
        Assert.Equal(25, w[0].LossPercent);
    }

    [Fact]
    public void Window_range_is_respected()
    {
        var w = LocalizationAnalyzer.Window([View(LaneRole.Destination, "XXXX....")], 0, 4, 8);
        Assert.Equal(0, w[0].LossPercent);
        Assert.Equal(4, w[0].Completed);
        Assert.Empty(LocalizationAnalyzer.Window([], -1, 0, 0));
    }

    [Fact]
    public void Simultaneous_losses_are_share_of_destination_losses()
    {
        //                         gw           dst
        var lanes = new[] { View(LaneRole.Gateway, "X.XX..X."), View(LaneRole.Destination, "X.X.X.X.") };
        var w = LocalizationAnalyzer.Window(lanes, 1, 0, 8);
        Assert.Equal(4, w[0].SimultaneousBase); // 4 pertes de la destination
        Assert.Equal(3, w[0].SimultaneousLost); // 3 au même tour qu'une perte de la passerelle
        Assert.Equal(75, w[0].SimultaneousPercent);
        Assert.Null(w[1].SimultaneousPercent);
    }

    [Fact]
    public void Simultaneous_ignores_rounds_where_lane_has_no_result()
    {
        var lanes = new[] { View(LaneRole.Custom, "__nX"), View(LaneRole.Destination, "XXXX") };
        var w = LocalizationAnalyzer.Window(lanes, 1, 0, 4);
        Assert.Equal(1, w[0].SimultaneousBase);
        Assert.Equal(100, w[0].SimultaneousPercent);
        Assert.Null(LocalizationAnalyzer.Window([View(LaneRole.Gateway, "XX"), View(LaneRole.Destination, "..")], 1, 0, 2)[0].SimultaneousPercent);
    }

    [Theory]
    [InlineData(100, 100)]
    [InlineData(200, 100)]
    [InlineData(500, 100)]
    [InlineData(1000, 60)]
    public void Minimum_samples_follow_interval(int intervalMs, int expected) =>
        Assert.Equal(expected, LocalizationAnalyzer.MinSamples(TimeSpan.FromSeconds(60), intervalMs));

    [Fact]
    public void Verdict_is_pending_until_enough_destination_results()
    {
        var v = Decide(100, false, View(LaneRole.Gateway, Repeat("X", 99)), View(LaneRole.Destination, Repeat("X", 99)));
        Assert.Same(LocalizationVerdict.Pending, v);
        Assert.Equal(LocalizationZone.Pending, Decide(10, false, View(LaneRole.Destination, Repeat("n", 50))).Zone);
    }

    [Fact]
    public void Below_one_percent_at_destination_nothing_to_locate()
    {
        var v = Decide(100, false, View(LaneRole.Gateway, Repeat("X", 200)), View(LaneRole.Destination, "X" + Repeat(".", 199)));
        Assert.Equal(LocalizationZone.None, v.Zone);
        Assert.Null(v.FirstLossyLaneId);
        Assert.Equal(0.5, v.DestinationLossPercent);
    }

    [Fact]
    public void Exactly_one_percent_at_destination_is_located()
    {
        var dst = "X" + Repeat(".", 99);
        var v = Decide(100, false, View(LaneRole.Gateway, dst), View(LaneRole.Destination, dst));
        Assert.Equal(LocalizationZone.LocalNetwork, v.Zone);
        Assert.Equal("Gateway", v.FirstLossyLaneId);
        Assert.Equal(1, v.DestinationLossPercent);
    }

    private static readonly string Lossy = Repeat("X.........", 10); // 10 %
    private static readonly string Clean = Repeat(".", 100);

    [Fact]
    public void First_lossy_lane_gives_zone()
    {
        Assert.Equal(LocalizationZone.LocalNetwork, Decide(100, false,
            View(LaneRole.Gateway, Lossy, isLan: true), View(LaneRole.Operator, Lossy), View(LaneRole.Destination, Lossy)).Zone);
        Assert.Equal(LocalizationZone.OperatorAccess, Decide(100, false,
            View(LaneRole.Gateway, Clean, isLan: true), View(LaneRole.Operator, Lossy), View(LaneRole.Internet, Lossy), View(LaneRole.Destination, Lossy)).Zone);
        Assert.Equal(LocalizationZone.BeyondOperator, Decide(100, false,
            View(LaneRole.Gateway, Clean), View(LaneRole.Operator, Clean), View(LaneRole.Internet, Lossy), View(LaneRole.Destination, Lossy)).Zone);
    }

    [Fact]
    public void No_intermediate_lane_in_cause_means_destination_side()
    {
        var v = Decide(100, false, View(LaneRole.Gateway, Clean), View(LaneRole.Internet, Clean), View(LaneRole.Destination, Lossy));
        Assert.Equal(LocalizationZone.DestinationSide, v.Zone);
        Assert.Null(v.FirstLossyLaneId);
        Assert.Equal(10, v.DestinationLossPercent);
    }

    [Fact]
    public void Lane_losses_not_simultaneous_are_ignored()
    {
        // Passerelle : 10 % de pertes, mais jamais aux mêmes tours que la destination.
        var gw = Repeat(".X........", 10);
        var v = Decide(100, false, View(LaneRole.Gateway, gw), View(LaneRole.Destination, Lossy));
        Assert.Equal(LocalizationZone.DestinationSide, v.Zone);
    }

    [Fact]
    public void Thresholds_are_inclusive()
    {
        // Destination : 2 pertes sur 100 ; passerelle : 1 perte (1 %), au même tour qu'une des deux (50 %).
        var dst = "XX" + Repeat(".", 98);
        var gw = "X." + Repeat(".", 98);
        Assert.Equal(LocalizationZone.LocalNetwork, Decide(100, false, View(LaneRole.Gateway, gw), View(LaneRole.Destination, dst)).Zone);

        var strict = Options with { SimultaneousPercent = 51 };
        var lanes = new[] { View(LaneRole.Gateway, gw), View(LaneRole.Destination, dst) };
        var windows = LocalizationAnalyzer.Window(lanes, 1, 0, 100);
        Assert.Equal(LocalizationZone.DestinationSide, LocalizationAnalyzer.Decide(lanes, windows, 1, strict, 100, false).Zone);
    }

    [Fact]
    public void Lane_without_address_is_skipped()
    {
        var v = Decide(100, false, View(LaneRole.Gateway, Lossy, hasAddress: false), View(LaneRole.Destination, Lossy));
        Assert.Equal(LocalizationZone.DestinationSide, v.Zone);
    }

    [Fact]
    public void Custom_lane_zone_depends_on_address_scope()
    {
        Assert.Equal(LocalizationZone.LocalNetwork, Decide(100, false, View(LaneRole.Custom, Lossy, isLan: true), View(LaneRole.Destination, Lossy)).Zone);
        Assert.Equal(LocalizationZone.BeyondOperator, Decide(100, false, View(LaneRole.Custom, Lossy), View(LaneRole.Destination, Lossy)).Zone);
    }

    [Fact]
    public void Gateway_in_cause_with_host_events_suggests_host_check()
    {
        Assert.True(Decide(100, true, View(LaneRole.Gateway, Lossy), View(LaneRole.Destination, Lossy)).SuggestHostCheck);
        Assert.False(Decide(100, false, View(LaneRole.Gateway, Lossy), View(LaneRole.Destination, Lossy)).SuggestHostCheck);
        Assert.False(Decide(100, true, View(LaneRole.Gateway, Clean), View(LaneRole.Operator, Lossy), View(LaneRole.Destination, Lossy)).SuggestHostCheck);
        Assert.False(Decide(100, true, View(LaneRole.Gateway, Clean), View(LaneRole.Destination, Lossy)).SuggestHostCheck);
    }

    [Fact]
    public void Missing_destination_is_pending()
    {
        var lanes = new[] { View(LaneRole.Gateway, Lossy) };
        Assert.Same(LocalizationVerdict.Pending, LocalizationAnalyzer.Decide(lanes, LocalizationAnalyzer.Window(lanes, -1, 0, 100), -1, Options, 1, false));
    }
}

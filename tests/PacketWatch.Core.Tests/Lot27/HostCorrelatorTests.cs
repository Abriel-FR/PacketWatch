using PacketWatch.Core.Classification;
using PacketWatch.Core.Export;
using PacketWatch.Core.Host;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Tests.Lot27;

/// <summary>Corrélation pertes ↔ événements, cause probable, libellés et reprise par l'indicateur (lot 27).</summary>
public class HostCorrelatorTests
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 25, 20, 0, 0, TimeSpan.Zero);
    private const int Interval = 200;

    /// <summary>« . » réponse, « X » perte, « ? » en vol ; un ping toutes les 200 ms.</summary>
    private static ResultStore Store(string pattern)
    {
        var store = new ResultStore();
        for (var i = 0; i < pattern.Length; i++)
        {
            store.Append(new ProbeResult(i, i * Interval, 0, ProbeStatus.Pending));
            var status = pattern[i] switch { '.' => ProbeStatus.Success, 'X' => ProbeStatus.Timeout, _ => ProbeStatus.Pending };
            if (status != ProbeStatus.Pending) store.Complete(new ProbeResult(i, i * Interval, 10, status));
        }

        return store;
    }

    private static HostEvent At(int offsetMs, HostEventKind kind) => new(T0.AddMilliseconds(offsetMs), kind, "eth");

    private static HostCorrelation Run(string pattern, params HostEvent[] events)
    {
        var store = Store(pattern);
        return HostCorrelator.Instance.Correlate(store, store.Count, events, T0, new HostOptions());
    }

    private static string Pattern(params (int Count, char C)[] parts) => string.Concat(parts.Select(p => new string(p.C, p.Count)));

    [Fact]
    public void Series_need_three_consecutive_losses()
    {
        var c = Run("..X..XX...XXX..XXXX.");
        Assert.Equal([10, 15], c.Series.Select(s => s.StartSequence));
        Assert.Equal([3, 4], c.Series.Select(s => s.Length));
        Assert.Equal(2000, c.Series[0].StartOffsetMs);
    }

    [Fact]
    public void Pending_results_do_not_break_a_series()
    {
        var c = Run("..X?XX..");
        Assert.Equal(3, Assert.Single(c.Series).Length);
    }

    [Fact]
    public void Trailing_series_is_counted()
    {
        var c = Run("....XXX");
        Assert.Single(c.Series);
    }

    [Fact]
    public void Series_preceded_within_five_seconds_is_linked()
    {
        // Série à 10 s ; événement à 6 s (4 s avant) → liée.
        var e = At(6000, HostEventKind.LinkDown);
        var c = Run(Pattern((50, '.'), (5, 'X'), (10, '.')), e);
        var s = Assert.Single(c.Series);
        Assert.True(s.IsLinked);
        Assert.Same(e, s.Cause);
    }

    [Fact]
    public void Event_more_than_five_seconds_before_is_not_linked()
    {
        var c = Run(Pattern((50, '.'), (5, 'X'), (10, '.')), At(4000, HostEventKind.LinkDown));
        Assert.False(Assert.Single(c.Series).IsLinked);
    }

    [Fact]
    public void Event_detected_within_the_detection_tolerance_after_the_first_loss_is_linked()
    {
        // Câble débranché / carte désactivée : le ping échoue avant le relevé (lot 28a : tolérance 3 s, +1,14 s mesuré).
        var c = Run(Pattern((50, '.'), (5, 'X'), (10, '.')), At(10_800, HostEventKind.LinkDown));
        Assert.True(Assert.Single(c.Series).IsLinked);

        var measured = Run(Pattern((50, '.'), (10, 'X'), (10, '.')), At(11_200, HostEventKind.LinkDown));
        Assert.True(Assert.Single(measured.Series).IsLinked);

        var late = Run(Pattern((50, '.'), (20, 'X'), (10, '.')), At(13_200, HostEventKind.LinkDown));
        Assert.False(Assert.Single(late.Series).IsLinked);
    }

    [Fact]
    public void Cause_is_the_last_event_in_the_window()
    {
        var first = At(6000, HostEventKind.DnsChanged);
        var last = At(9000, HostEventKind.WifiAccessPointChanged);
        var c = Run(Pattern((50, '.'), (5, 'X')), last, first);
        Assert.Same(last, Assert.Single(c.Series).Cause);
    }

    [Fact]
    public void Link_event_in_the_window_wins_over_a_later_address_change()
    {
        // Lot 28a : un lien coupé explique la perte d'adresse, jamais l'inverse.
        var link = At(9_800, HostEventKind.LinkDown);
        var address = At(10_100, HostEventKind.AddressChanged);
        var c = Run(Pattern((50, '.'), (5, 'X')), address, link);
        Assert.Same(link, Assert.Single(c.Series).Cause);
    }

    [Fact]
    public void Probable_cause_needs_two_series_and_half_linked()
    {
        var pattern = Pattern((50, '.'), (5, 'X'), (100, '.'), (5, 'X'), (100, '.'));
        var one = Run(Pattern((50, '.'), (5, 'X')), At(9000, HostEventKind.LinkDown));
        Assert.Null(one.ProbableCause);                         // une seule série

        var half = Run(pattern, At(9000, HostEventKind.LinkDown));
        Assert.Equal(50, half.LinkedPercent);
        Assert.Equal(HostEventCategory.Link, half.ProbableCause);

        var none = Run(pattern);
        Assert.Null(none.ProbableCause);
    }

    [Fact]
    public void Probable_cause_below_half_is_withheld()
    {
        var pattern = Pattern((50, '.'), (5, 'X'), (100, '.'), (5, 'X'), (100, '.'), (5, 'X'), (10, '.'));
        var c = Run(pattern, At(9000, HostEventKind.LinkDown));
        Assert.Equal(1, c.LinkedCount);
        Assert.Null(c.ProbableCause);
    }

    [Fact]
    public void Most_frequent_category_wins()
    {
        // Séries à 10 s, 31 s, 52 s : Wi-Fi, Wi-Fi, lien.
        var pattern = Pattern((50, '.'), (5, 'X'), (100, '.'), (5, 'X'), (100, '.'), (5, 'X'), (10, '.'));
        var c = Run(pattern,
            At(9000, HostEventKind.WifiAccessPointChanged),
            At(30_000, HostEventKind.WifiSignalWeak),
            At(51_000, HostEventKind.LinkDown));
        Assert.Equal(HostEventCategory.Wifi, c.ProbableCause);
    }

    [Fact]
    public void Tie_goes_to_the_most_recent_category()
    {
        var pattern = Pattern((50, '.'), (5, 'X'), (100, '.'), (5, 'X'), (10, '.'));
        var c = Run(pattern, At(9000, HostEventKind.WifiAccessPointChanged), At(30_000, HostEventKind.ResumedFromSleep));
        Assert.Equal(HostEventCategory.Sleep, c.ProbableCause);
    }

    [Fact]
    public void Impacts_count_losses_in_the_five_seconds_after_each_event()
    {
        var e1 = At(9000, HostEventKind.LinkDown);
        var e2 = At(20_000, HostEventKind.DnsChanged);
        var c = Run(Pattern((50, '.'), (8, 'X'), (100, '.')), e1, e2);
        Assert.Equal(8, c.Impacts.Single(i => i.Event == e1).LossesWithin);
        Assert.Equal(0, c.Impacts.Single(i => i.Event == e2).LossesWithin);
        Assert.Equal("8 pertes dans les 5 s", HostText.Impact(c.Impacts[0]));
        Assert.Equal("aucune perte dans les 5 s", HostText.Impact(c.Impacts[1]));
    }

    [Fact]
    public void Events_before_the_test_link_but_have_no_impact_row()
    {
        var before = At(-2000, HostEventKind.ResumedFromSleep);
        var c = Run("XXX....", before);
        Assert.True(Assert.Single(c.Series).IsLinked);
        Assert.Empty(c.Impacts);
    }

    [Fact]
    public void Count_limits_the_results_considered()
    {
        var store = Store("....XXX");
        var c = HostCorrelator.Instance.Correlate(store, 4, [], T0, new HostOptions());
        Assert.Empty(c.Series);
        Assert.Null(c.ProbableCause);
    }

    [Fact]
    public void Outage_shorter_threshold_counts_as_a_series()
    {
        var store = Store("..XX..");
        var c = new HostCorrelator(new StabilityThresholds { OutageStreak = 2 }).Correlate(store, store.Count, [], T0, new HostOptions());
        Assert.Single(c.Series);
    }

    [Fact]
    public void Summary_and_probable_cause_texts()
    {
        var pattern = Pattern((50, '.'), (5, 'X'), (100, '.'), (5, 'X'), (10, '.'));
        var c = Run(pattern, At(9000, HostEventKind.LinkDown), At(30_000, HostEventKind.LinkDown));
        Assert.Equal("Cause probable : lien réseau", HostText.ProbableCause(c));
        Assert.Equal("2 séries de pertes, toutes précédées d'un événement du poste (5 s)", HostText.CorrelationSummary(c));
        var half = Run(pattern, At(9000, HostEventKind.LinkDown));
        Assert.Equal("1 série de pertes sur 2 précédée d'un événement du poste (5 s)", HostText.CorrelationSummary(half));
        Assert.Null(HostText.ProbableCause(HostCorrelation.Empty));
        Assert.Null(HostText.CorrelationSummary(null));
    }

    [Fact]
    public void Stability_detail_appends_the_probable_cause_only_when_present()
    {
        var w = new StabilityWindow(300, 10, 0, 5, 0, -1, 0, 59_800);
        var thresholds = StabilityThresholds.Default;
        var plain = StabilityExplanation.Detail(StabilityState.MajorInstability, w, ThresholdProfile.Internet, thresholds, Interval);
        var pattern = Pattern((50, '.'), (5, 'X'), (100, '.'), (5, 'X'), (10, '.'));
        var c = Run(pattern, At(9000, HostEventKind.LinkDown), At(30_000, HostEventKind.LinkDown));

        Assert.Equal(plain, StabilityExplanation.Detail(StabilityState.MajorInstability, w, ThresholdProfile.Internet, thresholds, Interval, null));
        Assert.Equal(plain, StabilityExplanation.Detail(StabilityState.MajorInstability, w, ThresholdProfile.Internet, thresholds, Interval, HostCorrelation.Empty));
        Assert.Equal(plain + " · cause probable : lien réseau",
            StabilityExplanation.Detail(StabilityState.MajorInstability, w, ThresholdProfile.Internet, thresholds, Interval, c));
        Assert.Equal("aucune perte sur 1 min",
            StabilityExplanation.Detail(StabilityState.Stable, new StabilityWindow(300, 0, 0, 0, 0, -1, 0, 59_800), ThresholdProfile.Internet, thresholds, Interval, c));
    }

    [Fact]
    public void Stability_tooltip_inserts_the_probable_cause()
    {
        var w = new StabilityWindow(300, 10, 0, 5, 0, -1, 0, 59_800);
        var thresholds = StabilityThresholds.Default;
        var plain = StabilityExplanation.Tooltip(StabilityState.MajorInstability, w, ThresholdProfile.Internet, thresholds, Interval, SessionState.Running);
        Assert.Equal(plain, StabilityExplanation.Tooltip(StabilityState.MajorInstability, w, ThresholdProfile.Internet, thresholds, Interval, SessionState.Running, null));

        var pattern = Pattern((50, '.'), (5, 'X'), (100, '.'), (5, 'X'), (10, '.'));
        var c = Run(pattern, At(9000, HostEventKind.LinkDown), At(30_000, HostEventKind.LinkDown));
        var tip = StabilityExplanation.Tooltip(StabilityState.MajorInstability, w, ThresholdProfile.Internet, thresholds, Interval, SessionState.Running, c);
        Assert.Contains("Cause probable : lien réseau", tip, StringComparison.Ordinal);
        Assert.Contains("• 2 séries de pertes, toutes précédées", tip, StringComparison.Ordinal);
        Assert.EndsWith(plain[plain.IndexOf("Stable :", StringComparison.Ordinal)..], tip, StringComparison.Ordinal);
    }
}

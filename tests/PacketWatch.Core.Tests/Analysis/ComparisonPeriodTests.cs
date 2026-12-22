using System.Net;
using PacketWatch.App.ViewModels;
using PacketWatch.Core.Analysis;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Localization;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Saving;
using PacketWatch.Core.Session;
using static PacketWatch.Core.Tests.Analysis.RecapFixtures;

namespace PacketWatch.Core.Tests.Analysis;

/// <summary>Zoom du comparateur : toutes les mesures suivent la période choisie.</summary>
public sealed class ComparisonPeriodTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pw-period-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>Un ping toutes les 200 ms ; <paramref name="gapAt"/> : ping précédé de 30 s sans envoi.</summary>
    private static SavedSession Session(string pattern, int gapAt = int.MaxValue, IReadOnlyList<SessionMarker>? markers = null,
        IReadOnlyList<PointData>? points = null, PathData? path = null) =>
        new(new TestFileData(TestFile.Format, TestFile.Version, T0, new SessionOptions(Info.Destination) { Probe = new ProbeOptions { IntervalMs = 200 } },
            Info, Columns(pattern, gapAt), markers ?? [], points ?? [], path, null), "test.pwtest");

    private static SampleColumns Columns(string pattern, int gapAt = int.MaxValue)
    {
        var pings = Pings(pattern);
        return SampleColumns.From(0, Enumerable.Range(0, pings.Count).Select(i => pings[i] with { OffsetMs = i * 200 + (i >= gapAt ? 30_000 : 0) }).ToArray());
    }

    private static string Good(int seconds) => new('.', seconds * 5);

    private static string Lost(int seconds) => new('x', seconds * 5);

    private static TimeWindow Seconds(int start, int end) => new(start * 1000, end * 1000);

    // ── Mesures ──────────────────────────────────────────────────────────

    [Fact]
    public void Only_the_pings_of_the_period_count()
    {
        var session = Session(Good(120) + Lost(6) + Good(114));

        var before = TestMeasures.From(session, Seconds(60, 120));
        Assert.Equal((300, 0, 0, 60_000), (before.Statistics.Completed, before.Statistics.Lost, before.Outages, before.MeasuredMs));

        var during = TestMeasures.From(session, Seconds(100, 123));
        Assert.Equal((115, 15, 1, 3000), (during.Statistics.Completed, during.Statistics.Lost, during.Outages, during.LongestOutageMs));
        Assert.Equal(1, TestMeasures.From(session).Outages);
    }

    [Fact]
    public void Curve_keeps_the_times_of_the_test_and_shows_more_detail()
    {
        var session = Session(Good(3600));

        var curve = TestMeasures.From(session, Seconds(1800, 1860)).Curve;

        Assert.Equal((600, 3_600_000), (curve.StepMs, curve.DurationMs));
        Assert.All(curve.Points, p => Assert.InRange(p.OffsetMs, 1_800_000 - curve.StepMs, 1_860_000));
        Assert.Equal(6000, TestMeasures.From(session).Curve.StepMs);
    }

    [Fact]
    public void Network_loss_wider_than_the_period_is_cut_at_its_edges()
    {
        var session = Session(Good(200), gapAt: 500, markers:
        [
            new SessionMarker(500, 100_000, MarkerKind.NetworkLost),
            new SessionMarker(500, 130_000, MarkerKind.NetworkRestored),
        ]);

        var inside = TestMeasures.From(session, Seconds(110, 120));
        Assert.Equal((0, 1, 10_000), (inside.Statistics.Completed, inside.Outages, inside.LongestOutageMs));
        Assert.Equal("Aucune mesure sur cette période.", inside.Synthesis.Headline);
        Assert.Equal(10_000, TestMeasures.From(session, Seconds(120, 180)).LongestOutageMs);
        Assert.Equal(20_000, TestMeasures.From(session, Seconds(60, 120)).LongestOutageMs);
        Assert.Equal(0, TestMeasures.From(session, Seconds(140, 200)).Outages);
    }

    [Fact]
    public void A_point_silent_during_the_period_only_is_down_not_mute()
    {
        PointData Point(TestPointRole role, string address, string pattern) => new(role, IPAddress.Parse(address), ThresholdProfile.Internet, 1, Columns(pattern));
        var session = Session(Good(200), points: [Point(TestPointRole.Gateway, "192.168.1.254", Good(100) + Lost(100)), Point(TestPointRole.Operator, "203.0.113.1", Lost(200))]);

        var points = TestMeasures.From(session, Seconds(110, 190)).Points;

        Assert.Equal([(true, 400L), (false, 400L)], points.Select(p => (p.HasReplied, p.Statistics.Lost)));
    }

    [Fact]
    public void Path_is_measured_again_over_the_period()
    {
        // 200 relevés, un par seconde : la box ralentit et perd pendant la seconde moitié.
        var samples = Enumerable.Range(0, 200).Select(i => new ProbeResult(i, i * 1000, (ushort)(i < 100 ? 2 : 50), i is >= 100 and < 110 ? ProbeStatus.Timeout : ProbeStatus.Success)).ToArray();
        var levels = new string([.. samples.Select(s => (char)('0' + (int)(s.IsSuccess ? SignalLevel.Good : SignalLevel.Lost)))]);
        var responders = samples.Select(s => s.IsSuccess ? 0 : -1).ToArray();
        var session = Session(Good(200), path: new PathData(KnownPath() with { Rounds = 200 }, [new HopData(1, SampleColumns.From(0, samples), levels, responders)]));

        var first = Assert.Single(TestMeasures.From(session, Seconds(0, 100)).Path!.Hops);
        var second = Assert.Single(TestMeasures.From(session, Seconds(100, 200)).Path!.Hops);

        Assert.Equal((2.0, 0.0), (first.Statistics.AvgRttMs, first.Statistics.LossPercent));
        Assert.Equal((50.0, 10.0), (second.Statistics.AvgRttMs, second.Statistics.LossPercent));
        Assert.Equal("192.168.1.254", second.Current!.Address.ToString());
    }

    // ── Conclusion ───────────────────────────────────────────────────────

    private static ComparisonResult Compare(string reference, string compared, TimeWindow window) =>
        TestComparison.Compare(TestMeasures.From(Session(reference), window), TestMeasures.From(Session(compared), window));

    [Fact]
    public void Conclusion_changes_with_the_period()
    {
        var reference = Good(300) + string.Concat(Enumerable.Repeat(Good(28) + Lost(2), 10));

        var calm = Compare(reference, Good(600), Seconds(0, 300));
        var bad = Compare(reference, Good(600), Seconds(300, 600));

        Assert.Equal((ComparisonVerdict.Same, ComparisonVerdict.Better), (calm.Verdict, bad.Verdict));
        Assert.Equal("Période : de 5:00 à 10:00, depuis le début de chaque test", bad.Period);
        Assert.Null(TestComparison.Compare(TestMeasures.From(Session(reference)), TestMeasures.From(Session(Good(600)))).Period);
    }

    [Fact]
    public void Short_or_empty_periods_say_why_there_is_no_conclusion()
    {
        Assert.StartsWith("La période choisie est courte.", Compare(Good(300), Good(300), Seconds(10, 40)).Text, StringComparison.Ordinal);
        Assert.Equal("Aucune réponse sur cette période.", Compare(Lost(300), Lost(300), Seconds(60, 200)).Headline);

        var ended = Compare(Good(300), Good(100), Seconds(120, 240));
        Assert.StartsWith("Le test comparé a trop peu de mesures sur cette période.", ended.Text, StringComparison.Ordinal);
        Assert.All(ended.Rows, r => Assert.Equal("—", r.Compared));
        Assert.All(ended.Rows, r => Assert.Equal(ComparisonTrend.None, r.Trend));
    }

    // ── Temps écrits ─────────────────────────────────────────────────────

    [Theory]
    [InlineData("3:20", 200)]
    [InlineData(" 5 ", 300)]
    [InlineData("1:03:20", 3800)]
    [InlineData("90:00", 5400)]
    public void Times_are_read(string text, int seconds)
    {
        Assert.True(ElapsedTime.TryParse(text, out var ms));
        Assert.Equal(seconds * 1000, ms);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("3:75")]
    [InlineData("-1")]
    [InlineData("1:2:3:4")]
    [InlineData("99999999")]
    [InlineData("abc")]
    public void Other_texts_are_refused(string? text) => Assert.False(ElapsedTime.TryParse(text, out _));

    [Fact]
    public void Times_are_written_like_they_are_read()
    {
        Assert.Equal(["0:00", "3:20", "59:59", "1:03:20"], new[] { 0, 200_900, 3_599_999, 3_800_000 }.Select(ms => ElapsedTime.Format(ms)));
    }

    // ── Onglet ───────────────────────────────────────────────────────────

    private async Task<ComparisonTabViewModel> Tab()
    {
        var tab = new ComparisonTabViewModel(() => Task.FromResult<string?>(null));
        await tab.Reference.LoadAsync(Save("reference.pwtest", Good(300) + string.Concat(Enumerable.Repeat(Good(28) + Lost(2), 10))));
        await tab.Compared.LoadAsync(Save("compare.pwtest", Good(500)));
        return tab;
    }

    private string Save(string name, string pattern)
    {
        var path = Path.Combine(_dir, name);
        Assert.True(TestFile.Write(Session(pattern), path).Success);
        return path;
    }

    [Fact]
    public async Task Period_changes_every_figure_and_can_be_left()
    {
        var tab = await Tab();
        Assert.Equal(("0:00", "10:00"), (tab.PeriodStart, tab.PeriodEnd));
        Assert.False(tab.ResetPeriodCommand.CanExecute(null));

        await tab.SelectPeriodAsync(new TimeWindow(60_400, 239_300));   // à la souris : arrondi à la seconde

        Assert.Equal(new TimeWindow(60_000, 240_000), tab.Period);
        Assert.Equal(("1:00", "4:00"), (tab.PeriodStart, tab.PeriodEnd));
        Assert.Contains("3 min · 900 pings", tab.Reference.Details, StringComparison.Ordinal);
        Assert.Equal(ComparisonVerdict.Same, tab.Result!.Verdict);
        Assert.Contains("Période : de 1:00 à 4:00", tab.CopyText(), StringComparison.Ordinal);

        await tab.ResetPeriodCommand.ExecuteAsync(null);
        Assert.Null(tab.Period);
        Assert.Contains("10 min · 3000 pings", tab.Reference.Details, StringComparison.Ordinal);
        Assert.Equal(ComparisonVerdict.Better, tab.Result!.Verdict);
    }

    [Fact]
    public async Task Written_period_is_checked()
    {
        var tab = await Tab();

        (tab.PeriodStart, tab.PeriodEnd) = ("5", "8:20");
        await tab.ApplyPeriodCommand.ExecuteAsync(null);
        Assert.Equal((new TimeWindow(300_000, 500_000), null), (tab.Period, tab.PeriodError));

        foreach (var (start, end, error) in new[] { ("abc", "4:00", "Écrivez les temps"), ("12:00", "13:00", "s'arrête à 10:00"), ("4:00", "3:00", "au moins 5 secondes") })
        {
            (tab.PeriodStart, tab.PeriodEnd) = (start, end);
            await tab.ApplyPeriodCommand.ExecuteAsync(null);
            Assert.Contains(error, tab.PeriodError, StringComparison.Ordinal);
            Assert.Equal(new TimeWindow(300_000, 500_000), tab.Period);
        }

        (tab.PeriodStart, tab.PeriodEnd) = ("0:00", "20:00");   // au-delà de la fin : toute la durée
        await tab.ApplyPeriodCommand.ExecuteAsync(null);
        Assert.Equal((null, "10:00", null), (tab.Period, tab.PeriodEnd, tab.PeriodError));
    }

    [Fact]
    public async Task Swap_keeps_the_period_and_another_test_leaves_it()
    {
        var tab = await Tab();
        await tab.SelectPeriodAsync(Seconds(300, 500));

        tab.SwapCommand.Execute(null);
        Assert.Equal((Seconds(300, 500), ComparisonVerdict.Worse), (tab.Period!.Value, tab.Result!.Verdict));

        await tab.Compared.LoadAsync(Save("autre.pwtest", Good(120)));
        Assert.Null(tab.Period);
        Assert.Null(tab.Result!.Period);
        Assert.Equal("8:20", tab.PeriodEnd);
        Assert.Contains("8 min 20 s · 2500 pings", tab.Reference.Details, StringComparison.Ordinal);
    }

    [Fact]
    public void Period_exists_in_english()
    {
        using var _ = Lang.Scope(UiLanguage.English);
        Assert.Equal("Period: from 1:00 to 3:00, from the start of each test", Compare(Good(300), Good(300), Seconds(60, 180)).Period);
    }
}

using PacketWatch.App.Controls;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Tests.AppViewModels;

/// <summary>Lot 19 : la découpe en lignes suit la largeur de la grille (groupes de 10 entiers, 240 au plus).</summary>
public sealed class SignalGridLayoutTests
{
    private static ResultStore Store(int count)
    {
        var store = new ResultStore();
        for (var i = 0; i < count; i++)
            store.Append(new ProbeResult(i, i * 100, (ushort)(i % 7 == 0 ? 0 : 5), i % 7 == 0 ? ProbeStatus.Timeout : ProbeStatus.Success));
        return store;
    }

    private static SignalGridLayout Build(IResultStore store, int count, IReadOnlyList<SessionMarker> markers, int symbols)
    {
        var layout = new SignalGridLayout();
        layout.SetRowSymbols(symbols);
        layout.Update(store, count, markers, ThresholdProfile.Lan, SignalClassifier.Instance);
        return layout;
    }

    private static List<(GridRowKind Kind, int Start, int Length)> Rows(SignalGridLayout layout) =>
        Enumerable.Range(0, layout.RowCount).Select(r => (layout[r].Kind, layout[r].Start, layout[r].Length)).ToList();

    [Fact]
    public void Default_is_60_pings_per_row()
    {
        var layout = new SignalGridLayout();
        Assert.Equal(60, layout.RowSymbols);
        Assert.Equal(6, layout.RowGroups);
        Assert.False(layout.SetRowSymbols(60));
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(25, 20)]
    [InlineData(40, 40)]
    [InlineData(99, 90)]
    [InlineData(999, 240)]
    public void Row_width_is_whole_groups_between_10_and_240(int requested, int expected)
    {
        var layout = new SignalGridLayout();
        layout.SetRowSymbols(requested);
        Assert.Equal(expected, layout.RowSymbols);
    }

    [Fact]
    public void Narrower_rows_cut_the_same_pings_into_more_rows()
    {
        var store = Store(125);
        var layout = Build(store, 125, [], 40);
        Assert.Equal([(GridRowKind.Data, 0, 40), (GridRowKind.Data, 40, 40), (GridRowKind.Data, 80, 40), (GridRowKind.Data, 120, 5)], Rows(layout));
    }

    [Theory]
    [InlineData("..x....x..", false)]
    [InlineData("..xx...xx.", false)]
    [InlineData("...xxx....", true)]
    public void Only_three_losses_in_a_row_are_an_outage(string pattern, bool outage)
    {
        var store = new ResultStore();
        for (var i = 0; i < pattern.Length; i++)
            store.Append(new ProbeResult(i, i * 200, (ushort)(pattern[i] == 'x' ? 0 : 5), pattern[i] == 'x' ? ProbeStatus.Timeout : ProbeStatus.Success));

        Assert.Equal(outage, Build(store, pattern.Length, [], 10)[0].HasOutage);
    }

    [Fact]
    public void Widest_rows_count_every_ping()
    {
        var store = Store(500);
        var layout = Build(store, 500, [], 240);
        Assert.Equal([(GridRowKind.Data, 0, 240), (GridRowKind.Data, 240, 240), (GridRowKind.Data, 480, 20)], Rows(layout));
        Assert.True(layout[0].Settled);
        Assert.Equal(240, layout[0].Done);
        Assert.Equal(35, layout[0].Lost);   // séquences 0, 7… 238
    }

    [Fact]
    public void Changing_the_width_rebuilds_the_rows_from_the_first_ping_with_markers_in_place()
    {
        var store = Store(150);
        IReadOnlyList<SessionMarker> markers = [new(70, 7000, MarkerKind.RouteChanged)];
        var layout = Build(store, 150, markers, 60);
        Assert.Equal([(GridRowKind.Data, 0, 60), (GridRowKind.Data, 60, 10), (GridRowKind.Marker, 0, 0),
                      (GridRowKind.Data, 70, 60), (GridRowKind.Data, 130, 20)], Rows(layout));

        var version = layout.Version;
        Assert.True(layout.SetRowSymbols(30));
        Assert.Equal(0, layout.RowCount);
        Assert.NotEqual(version, layout.Version);

        layout.Update(store, 150, markers, ThresholdProfile.Lan, SignalClassifier.Instance);
        Assert.Equal([(GridRowKind.Data, 0, 30), (GridRowKind.Data, 30, 30), (GridRowKind.Data, 60, 10), (GridRowKind.Marker, 0, 0),
                      (GridRowKind.Data, 70, 30), (GridRowKind.Data, 100, 30), (GridRowKind.Data, 130, 20)], Rows(layout));
    }

    [Fact]
    public void Rows_are_settled_and_counted_against_the_current_width()
    {
        var store = Store(50);
        var layout = Build(store, 50, [], 20);
        Assert.True(layout[0].Settled);
        Assert.True(layout[1].Settled);
        Assert.False(layout[2].Settled);   // ligne en cours (10 sur 20)
        Assert.Equal(20, layout[0].Done);
        Assert.Equal(3, layout[0].Lost);   // séquences 0, 7, 14
    }

    [Fact]
    public void Live_row_keeps_growing_after_a_width_change()
    {
        var store = Store(200);
        var layout = Build(store, 75, [], 60);
        layout.SetRowSymbols(50);
        layout.Update(store, 75, [], ThresholdProfile.Lan, SignalClassifier.Instance);
        layout.Update(store, 112, [], ThresholdProfile.Lan, SignalClassifier.Instance);
        Assert.Equal([(GridRowKind.Data, 0, 50), (GridRowKind.Data, 50, 50), (GridRowKind.Data, 100, 12)], Rows(layout));
    }

    [Fact]
    public void Row_of_a_sequence_finds_the_data_row_or_the_next_one()
    {
        var store = Store(150);
        IReadOnlyList<SessionMarker> markers = [new(70, 7000, MarkerKind.RouteChanged)];
        var layout = Build(store, 150, markers, 30);
        Assert.Equal(0, layout.RowOfSequence(0));
        Assert.Equal(1, layout.RowOfSequence(45));
        Assert.Equal(4, layout.RowOfSequence(70));
        Assert.Equal(6, layout.RowOfSequence(149));
        Assert.Equal(-1, layout.RowOfSequence(150));
    }
}

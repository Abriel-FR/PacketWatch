using PacketWatch.App.Controls;
using PacketWatch.App.ViewModels;

namespace PacketWatch.Core.Tests.AppViewModels;

/// <summary>Lot 19 : séparateur grille / chemin et nombre de tours des mini-grilles (calculs purs, sans fenêtre).</summary>
public sealed class PathPanelLayoutTests
{
    private const double Cell = 7.8;   // Cascadia Mono / DejaVu Sans Mono en 13 px, à 0,1 px près

    /// <summary>Largeur de la zone des sauts pour un panneau de <paramref name="panel"/> px.</summary>
    private static double Hops(double panel) => panel - PathPanelLayout.PanelChrome;

    [Fact]
    public void Default_panel_shows_the_minimum_30_rounds()
    {
        Assert.Equal(30, PathPanelLayout.Rounds(Hops(PathPanelLayout.DefaultPanelWidth), Cell, 30));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Unknown_width_falls_back_to_the_minimum(double width)
    {
        Assert.Equal(30, PathPanelLayout.Rounds(width, Cell, 30));
    }

    [Fact]
    public void Unknown_cell_width_falls_back_to_the_minimum()
    {
        Assert.Equal(30, PathPanelLayout.Rounds(900, 0, 30));
        Assert.Equal(30, PathPanelLayout.Rounds(900, double.NaN, 30));
    }

    [Fact]
    public void Narrow_panel_never_goes_below_the_minimum()
    {
        Assert.Equal(30, PathPanelLayout.Rounds(Hops(300), Cell, 30));
    }

    [Fact]
    public void Rounds_grow_with_the_panel_and_never_decrease()
    {
        var previous = 0;
        for (var panel = 400.0; panel <= 2400; panel += 7)
        {
            var n = PathPanelLayout.Rounds(Hops(panel), Cell, 30);
            Assert.True(n >= previous, $"{panel} px : {n} < {previous}");
            previous = n;
        }

        Assert.True(previous > 200);
    }

    [Theory]
    [InlineData(700)]
    [InlineData(900)]
    [InlineData(1300)]
    public void Wider_panel_fills_the_space_left_by_the_equipment_column(double panel)
    {
        var row = Hops(panel) - PathPanelLayout.RowChrome;
        var n = PathPanelLayout.Rounds(Hops(panel), Cell, 30);
        Assert.True(n > 30);

        var equipment = row - PathPanelLayout.FixedColumns - n * Cell;
        Assert.InRange(equipment, PathPanelLayout.EquipmentMinWidth, PathPanelLayout.EquipmentMaxWidth + Cell);
        Assert.True(equipment - Cell < Math.Clamp(row * PathPanelLayout.EquipmentShare,
                                                  PathPanelLayout.EquipmentMinWidth, PathPanelLayout.EquipmentMaxWidth));
    }

    [Fact]
    public void Very_wide_panel_is_capped()
    {
        Assert.Equal(PathPanelLayout.MaxRounds, PathPanelLayout.Rounds(100_000, Cell, 30));
    }

    [Fact]
    public void Minimum_panel_fits_30_rounds_and_a_readable_equipment_column()
    {
        var min = PathPanelLayout.MinPanelWidth(Cell, 30);
        var row = Hops(min) - PathPanelLayout.RowChrome;
        Assert.True(row - PathPanelLayout.FixedColumns - 30 * Cell >= PathPanelLayout.EquipmentHardMinWidth);
        Assert.InRange(min, 500, PathPanelLayout.DefaultPanelWidth);
    }

    [Theory]
    [InlineData(600, 1356, 600)]    // fenêtre par défaut : largeur choisie
    [InlineData(900, 1356, 900)]
    [InlineData(1200, 1356, 984)]   // la grille garde 360 px
    [InlineData(300, 1356, 560)]    // jamais sous le minimum du panneau
    [InlineData(800, 800, 560)]     // zone trop étroite : le panneau garde son minimum
    [InlineData(0, 1356, 600)]      // largeur inconnue → défaut
    [InlineData(700, double.PositiveInfinity, 700)]
    public void Panel_width_is_clamped_between_its_minimum_and_the_grid_minimum(double preferred, double area, double expected)
    {
        Assert.Equal(expected, PathPanelLayout.ClampPanelWidth(preferred, area, 560));
    }

    [Fact]
    public void Window_minimum_leaves_room_for_both_minimums_only_when_the_panel_is_shown()
    {
        Assert.Equal(PathPanelLayout.BaseWindowMinWidth, PathPanelLayout.MinWindowWidth(false, 560));
        Assert.Equal(24 + 360 + 12 + 560, PathPanelLayout.MinWindowWidth(true, 560));
    }

    [Fact]
    public void View_model_follows_the_available_rounds_with_a_minimum_of_30()
    {
        using var vm = new PathPanelViewModel(a => a());
        Assert.Equal(30, vm.DisplayedRounds);
        Assert.Equal("−30 s", vm.RangeText);

        vm.SetAvailableRounds(75);
        Assert.Equal(75, vm.DisplayedRounds);
        Assert.Equal("−75 s", vm.RangeText);

        vm.SetAvailableRounds(12);
        Assert.Equal(30, vm.DisplayedRounds);

        vm.SetAvailableRounds(5000);
        Assert.Equal(PathPanelLayout.MaxRounds, vm.DisplayedRounds);
    }

    [Fact]
    public void Blank_cells_keep_the_mini_grid_width()
    {
        var blank = PathCells.Blank(42);
        Assert.Equal(42, blank.Length);
        Assert.Equal(42, blank.Samples.Count);
        Assert.All(blank.Samples, s => Assert.Null(s));
        Assert.Null(blank.Describe(0));
        Assert.Same(PathCells.Empty, PathCells.Blank(0));
    }
}

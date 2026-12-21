using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using PacketWatch.App.Controls;
using PacketWatch.App.ViewModels;

namespace PacketWatch.App.Views;

/// <summary>Panneau « Chemin réseau » (§V2.2.2) ; logique dans <see cref="PathPanelViewModel"/>.</summary>
/// <remarks>
/// Lot 19 : la largeur de la zone des sauts (glisser du séparateur, redimensionnement de la fenêtre) donne le nombre de
/// tours des mini-grilles (<see cref="PathPanelLayout.Rounds"/>), transmis au modèle de vue.
/// </remarks>
public sealed partial class PathPanel : UserControl
{
    private double _cellWidth;

    public PathPanel()
    {
        InitializeComponent();
        HopsScroller.SizeChanged += (_, e) => PushRounds(e.NewSize.Width);
    }

    /// <summary>Largeur d'une case des mini-grilles (police à chasse fixe de l'application, taille 13).</summary>
    internal static double MiniGridCellWidth(StyledElement anchor) =>
        anchor.TryFindResource("MonoFont", out var font) && font is FontFamily family
            ? PathMiniGrid.CellWidth(family, PathPanelLayout.MiniGridFontSize)
            : PathMiniGrid.CellWidth(FontFamily.Default, PathPanelLayout.MiniGridFontSize);

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        PushRounds(HopsScroller.Bounds.Width);
    }

    private void PushRounds(double width)
    {
        if (DataContext is not PathPanelViewModel vm || width <= 0) return;
        if (_cellWidth <= 0) _cellWidth = MiniGridCellWidth(this);
        vm.SetAvailableRounds(PathPanelLayout.Rounds(width, _cellWidth, 1));
    }
}

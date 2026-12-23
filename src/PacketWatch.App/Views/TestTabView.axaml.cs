using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PacketWatch.App.Controls;
using PacketWatch.App.ViewModels;

namespace PacketWatch.App.Views;

/// <summary>
/// Lot 26 : contenu d'un onglet de test. Reprend la gestion du séparateur grille / chemin du lot 19 (auparavant dans
/// <c>MainWindow</c>) ; la largeur choisie est commune à tous les onglets (<see cref="TestTabShared"/>).
/// </summary>
public sealed partial class TestTabView : UserControl
{
    /// <summary>Largeurs à partir desquelles la barre de contrôle a la place des libellés « Enregistrer » et « Exporter ».</summary>
    private const double SaveLabelMinWidth = 1200, ExportLabelMinWidth = 900;

    /// <summary>Largeur à partir de laquelle les lignes « Ping » et « Port » ont leur nom à gauche de la route.</summary>
    private const double LaneNameMinWidth = 1000, LaneNameWidth = 112;

    private TestTabViewModel? _tab;
    private SidePanelViewModel? _side;
    private TestTabShared? _shared;
    private double _minPathWidth;
    private bool _dragging;

    public TestTabView()
    {
        InitializeComponent();
        PathSplitter.DragStarted += (_, _) => _dragging = true;
        PathSplitter.DragCompleted += OnSplitterDragCompleted;
        // Le séparateur (Thumb) marque l'appui comme traité : pas de DoubleTapped. Double-clic lu en tunnel.
        PathSplitter.AddHandler(PointerPressedEvent, OnSplitterPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        SignalArea.SizeChanged += (_, _) => ApplyPanelLayout();
        RouteArea.SizeChanged += (_, e) => _tab?.Route.SetAvailableWidth(e.NewSize.Width);
        SizeChanged += (_, e) =>
        {
            SaveLabel.IsVisible = e.NewSize.Width >= SaveLabelMinWidth;
            ExportText.IsVisible = e.NewSize.Width >= ExportLabelMinWidth;
            PingLaneName.Width = PortLaneName.Width = e.NewSize.Width >= LaneNameMinWidth ? LaneNameWidth : 0;
        };
        // Liste « Interface » relue à l'ouverture (carte branchée / débranchée depuis l'ouverture de l'onglet).
        InterfaceBox.DropDownOpened += (_, _) => _tab?.RefreshInterfacesCommand.Execute(null);
        // Entrée dans le champ « Port » : teste le service, sans relancer le test (« Démarrer » est le bouton par défaut).
        ServicePortBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || _tab?.Service.RetestCommand is not { } retest || !retest.CanExecute(null)) return;
            retest.Execute(null);
            e.Handled = true;
        };
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_side is not null) _side.PropertyChanged -= OnSideChanged;
        if (_shared is not null) _shared.PropertyChanged -= OnSharedChanged;
        _tab = DataContext as TestTabViewModel;
        _side = _tab?.Side;
        _shared = _tab?.Shared;
        if (_side is not null) _side.PropertyChanged += OnSideChanged;
        if (_shared is not null) _shared.PropertyChanged += OnSharedChanged;
        _tab?.Route.SetAvailableWidth(RouteArea.Bounds.Width);
        ShowOpenPoint();
        ApplyPanelLayout();
        FocusIfRequested();
    }

    /// <summary>Clic sur un point de la route : détail du poste, ou chemin réseau pour les autres points.</summary>
    private void OnRoutePointClick(object? sender, RoutedEventArgs e)
    {
        if (_side is null || sender is not Control { DataContext: RoutePointViewModel point }) return;
        (point.IsComputer ? _side.ShowHostCommand : _side.ShowPathCommand).Execute(null);
    }

    private void ShowOpenPoint()
    {
        if (_tab is not null && _side is not null) _tab.Route.IsComputerOpen = _side.IsHost;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ApplyPanelLayout();
        FocusIfRequested();
    }

    /// <summary>Onglet ouvert par « + » : focus sur la destination (§6.1).</summary>
    private void FocusIfRequested()
    {
        if (_tab is not { WantsFocus: true } tab || VisualRoot is null) return;
        tab.WantsFocus = false;
        Dispatcher.UIThread.Post(() => DestinationBox.Focus(), DispatcherPriority.Loaded);
    }

    private void OnSideChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SidePanelViewModel.Segment)) return;
        ShowOpenPoint();
        ApplyPanelLayout();
    }

    private void OnSharedChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TestTabShared.SidePanelWidth)) ApplyPanelLayout();
    }

    private void OnSplitterDragCompleted(object? sender, VectorEventArgs e)
    {
        _dragging = false;
        // Simple clic (dont chaque clic d'un double-clic) : rien n'a bougé, la largeur choisie reste.
        var panel = SignalArea.ColumnDefinitions[2];
        if (Math.Abs(e.Vector.X) >= 1 && panel.ActualWidth > 0 && _shared is not null) _shared.SidePanelWidth = Math.Round(panel.ActualWidth);
        ApplyPanelLayout();
    }

    private void OnSplitterPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.ClickCount != 2 || !e.GetCurrentPoint(PathSplitter).Properties.IsLeftButtonPressed) return;
        if (_shared is not null) _shared.SidePanelWidth = PathPanelLayout.DefaultPanelWidth;
        ApplyPanelLayout();
    }

    /// <summary>
    /// Colonne du panneau : largeur choisie, ramenée entre le minimum de son contenu et ce que laisse la grille (≥ 360 px).
    /// Le chemin réseau demande plus de place que le récapitulatif. Pendant le glisser, le séparateur pilote seul la colonne
    /// (bornée par les <c>MinWidth</c>). Fixe aussi la largeur minimale de la fenêtre.
    /// </summary>
    private void ApplyPanelLayout()
    {
        if (_dragging) return;
        try
        {
            if (_minPathWidth <= 0)
                _minPathWidth = PathPanelLayout.MinPanelWidth(PathPanel.MiniGridCellWidth(this), new Core.NetworkPath.PathOptions().DisplayedRounds);

            var min = _side?.IsPath == true ? _minPathWidth : PathPanelLayout.MinRecapWidth;
            if (TopLevel.GetTopLevel(this) is Window window) window.MinWidth = PathPanelLayout.MinWindowWidth(min);

            var panel = SignalArea.ColumnDefinitions[2];
            panel.MinWidth = min;
            var preferred = _shared?.SidePanelWidth ?? PathPanelLayout.DefaultPanelWidth;
            SetWidth(panel, PathPanelLayout.ClampPanelWidth(preferred, SignalArea.Bounds.Width, min));
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : séparateur : {0}", ex);
        }
    }

    private static void SetWidth(ColumnDefinition column, double pixels)
    {
        if (column.Width.IsAbsolute && Math.Abs(column.Width.Value - pixels) < 0.5) return;
        column.Width = new GridLength(pixels, GridUnitType.Pixel);
    }
}

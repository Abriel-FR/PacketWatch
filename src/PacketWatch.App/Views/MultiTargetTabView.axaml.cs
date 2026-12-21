using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Threading;
using PacketWatch.App.ViewModels;

namespace PacketWatch.App.Views;

/// <summary>Lot 30 : contenu d'un onglet multi-cibles (maquette planche 2).</summary>
public sealed partial class MultiTargetTabView : UserControl
{
    /// <summary>Bordure du maillon en cause : 2 px, sinon 1 px.</summary>
    public static readonly IValueConverter CauseThickness =
        new FuncValueConverter<bool, Thickness>(cause => new Thickness(cause ? 2 : 1));

    private MultiTargetTabViewModel? _tab;

    public MultiTargetTabView()
    {
        InitializeComponent();
        // Liste « Interface » relue à l'ouverture (comme l'onglet de test).
        InterfaceBox.DropDownOpened += (_, _) => _tab?.RefreshInterfacesCommand.Execute(null);
        NewLaneBox.KeyDown += OnNewLaneKeyDown;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_tab is not null) _tab.PropertyChanged -= OnTabChanged;
        _tab = DataContext as MultiTargetTabViewModel;
        if (_tab is not null) _tab.PropertyChanged += OnTabChanged;
        FocusIfRequested();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        FocusIfRequested();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_tab is not null) _tab.PropertyChanged -= OnTabChanged;
        _tab = null;
    }

    private void FocusIfRequested()
    {
        if (_tab is not { WantsFocus: true } tab || VisualRoot is null) return;
        tab.WantsFocus = false;
        Dispatcher.UIThread.Post(() => DestinationBox.Focus(), DispatcherPriority.Loaded);
    }

    private void OnTabChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MultiTargetTabViewModel.IsAdding) && _tab is { IsAdding: true })
            Dispatcher.UIThread.Post(() => NewLaneBox.Focus(), DispatcherPriority.Loaded);
    }

    /// <summary>Entrée = « Ajouter », Échap = « Annuler » dans le champ « + Ajouter ».</summary>
    private void OnNewLaneKeyDown(object? sender, KeyEventArgs e)
    {
        if (_tab is null) return;
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _ = _tab.AddLaneCommand.ExecuteAsync(null);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _tab.CancelAddCommand.Execute(null);
        }
    }
}

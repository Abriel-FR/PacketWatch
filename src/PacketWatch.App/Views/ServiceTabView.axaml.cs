using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using PacketWatch.App.ViewModels;

namespace PacketWatch.App.Views;

/// <summary>Sprint 4 : contenu de l'onglet « Tester un service ».</summary>
public sealed partial class ServiceTabView : UserControl
{
    public ServiceTabView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        FocusIfRequested();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        FocusIfRequested();
    }

    private void FocusIfRequested()
    {
        if (DataContext is not ServiceTabViewModel { WantsFocus: true } tab || VisualRoot is null) return;
        tab.WantsFocus = false;
        Dispatcher.UIThread.Post(() => AddressBox.Focus(), DispatcherPriority.Loaded);
    }
}

using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using PacketWatch.App.ViewModels;
using PacketWatch.Core.Analysis;

namespace PacketWatch.App.Views;

/// <summary>Contenu d'un onglet « Comparaison » (sprint 6).</summary>
public sealed partial class ComparisonView : UserControl
{
    public ComparisonView()
    {
        InitializeComponent();
    }

    private async void OnPeriodSelected(object? sender, TimeWindow period)
    {
        if (DataContext is ComparisonTabViewModel tab) await tab.SelectPeriodAsync(period);
    }

    private async void OnPeriodReset(object? sender, EventArgs e)
    {
        if (DataContext is ComparisonTabViewModel tab) await tab.SelectPeriodAsync(null);
    }

    private async void OnCopyClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ComparisonTabViewModel tab || tab.CopyText() is not { } text
            || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        try
        {
            await clipboard.SetTextAsync(text);
            tab.IsCopied = true;
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : copie de la comparaison : {0}", ex);
        }
    }
}

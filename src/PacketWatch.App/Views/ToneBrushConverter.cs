using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;
using PacketWatch.App.ViewModels;
using PacketWatch.Core.Analysis;

namespace PacketWatch.App.Views;

/// <summary>Couleur d'un point ou d'une ligne de la route (<see cref="RouteTone"/>) de la synthèse (<see cref="RecapTone"/>) et d'un écart (<see cref="ComparisonTrend"/>).</summary>
public sealed class ToneBrushConverter : IValueConverter
{
    public static ToneBrushConverter Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var key = value switch
        {
            RouteTone.Good or RecapTone.Good => "SignalGoodBrush",
            RouteTone.Medium or RecapTone.Warning => "SignalMediumBrush",
            RouteTone.Bad or RecapTone.Bad => "SignalBadBrush",
            RouteTone.Lost => "SignalLostBrush",
            RouteTone.Silent => "SignalSilentBrush",
            ComparisonTrend.Better => "SignalGoodBrush",
            ComparisonTrend.Worse => "SignalBadBrush",
            ComparisonTrend.Unconfirmed => "SignalMediumBrush",
            ComparisonTrend => "MutedTextBrush",
            _ => "TextBrush",
        };
        return Application.Current?.TryGetResource(key, null, out var brush) == true ? brush : Brushes.Gray;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

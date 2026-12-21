using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;
using PacketWatch.Core.Multi;
using PacketWatch.Core.Statistics;

namespace PacketWatch.App.Views;

/// <summary>Couleur du voyant d'état (dossier §6.5) ; lot 30 : aussi la zone du verdict multi-cibles (pastille de l'onglet).</summary>
public sealed class StabilityBrushConverter : IValueConverter
{
    public static StabilityBrushConverter Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var key = value switch
        {
            StabilityState.Stable => "SignalGoodBrush",
            StabilityState.MinorInstability => "SignalMediumBrush",
            StabilityState.MajorInstability => "SignalLostBrush",
            StabilityState.Outage => "OutageBrush",
            LocalizationZone.None => "SignalGoodBrush",
            LocalizationZone.Pending => "OutageBrush",
            LocalizationZone.LocalNetwork or LocalizationZone.OperatorAccess
                or LocalizationZone.BeyondOperator or LocalizationZone.DestinationSide => "SignalBadBrush",
            _ => null,
        };
        return key is not null && Application.Current?.TryGetResource(key, null, out var brush) == true
            ? brush
            : Brushes.Transparent;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;
using PacketWatch.App.ViewModels;

namespace PacketWatch.App.Views;

/// <summary>
/// Lot 30 : couleur d'un élément du multi-cibles (couleurs existantes). Vert = <c>SignalGoodBrush</c>, orange =
/// <c>SignalBadBrush</c> ; neutre = <c>MutedTextBrush</c> (texte) ou <c>PanelBorderBrush</c> (paramètre « line » : traits, bordures).
/// Paramètre « warnOnly » : vert et neutre rendus comme du texte normal (cases du tableau). « bg » / « border » : fond et
/// bordure du bandeau verdict (maquette planche 2 : #2D1F12 / #9E6A03 en orange).
/// </summary>
public sealed class MultiToneBrushConverter : IValueConverter
{
    public static MultiToneBrushConverter Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var mode = parameter as string;
        var tone = value switch
        {
            MultiTone t => t,
            bool warn => warn ? MultiTone.Warn : MultiTone.Neutral,
            _ => MultiTone.Neutral,
        };

        if (mode is "bg" or "border")
        {
            var hex = (mode, tone) switch
            {
                ("bg", MultiTone.Warn) => "#2D1F12",
                ("bg", MultiTone.Ok) => "#0F2417",
                ("border", MultiTone.Warn) => "#9E6A03",
                ("border", MultiTone.Ok) => "#238636",
                _ => null,
            };
            if (hex is not null) return new SolidColorBrush(Color.Parse(hex));
            var panel = mode == "bg" ? "PanelBrush" : "PanelBorderBrush";
            return Application.Current?.TryGetResource(panel, null, out var p) == true ? p : Brushes.Transparent;
        }

        if (mode == "warnOnly" && tone != MultiTone.Warn)
            return Application.Current?.TryGetResource("TextFillColorPrimaryBrush", null, out var text) == true
                ? text
                : new SolidColorBrush(Color.Parse("#E6EDF3"));

        var key = tone switch
        {
            MultiTone.Ok => "SignalGoodBrush",
            MultiTone.Warn => "SignalBadBrush",
            _ => mode == "line" ? "PanelBorderBrush" : "MutedTextBrush",
        };
        return Application.Current?.TryGetResource(key, null, out var brush) == true ? brush : Brushes.Gray;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

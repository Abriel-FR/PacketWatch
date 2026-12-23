using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using PacketWatch.Core.Discovery;

namespace PacketWatch.App.Views;

/// <summary>Dessin d'un appareil (<see cref="DeviceKind"/>), au trait, dans un carré de 24.</summary>
public sealed class DeviceIconConverter : IValueConverter
{
    public static DeviceIconConverter Instance { get; } = new();

    private static readonly Dictionary<DeviceKind, Geometry> Drawn = [];

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var kind = value as DeviceKind? ?? DeviceKind.Unknown;
        if (!Drawn.TryGetValue(kind, out var icon)) Drawn[kind] = icon = Geometry.Parse(PathOf(kind));
        return icon;
    }

    private static string PathOf(DeviceKind kind) => kind switch
    {
        DeviceKind.Router => "M3,13 H21 V20 H3 Z M7,16.5 H7.1 M11,16.5 H11.1 M17,13 V5",
        DeviceKind.Printer => "M7,9 V3 H17 V9 M7,17 H4 V9 H20 V17 H17 M7,14 H17 V21 H7 Z",
        DeviceKind.Television or DeviceKind.MediaPlayer => "M3,4 H21 V17 H3 Z M8,21 H16",
        DeviceKind.Speaker => "M6,3 H18 V21 H6 Z M12,11 A3,3 0 1 0 12,17 A3,3 0 1 0 12,11 Z M12,7 H12.1",
        DeviceKind.Nas => "M4,3 H20 V11 H4 Z M4,13 H20 V21 H4 Z M8,7 H8.1 M8,17 H8.1",
        DeviceKind.Camera => "M3,7 H16 V17 H3 Z M16,11 L21,8 V16 L16,13",
        DeviceKind.SmartHome => "M3,11 L12,4 L21,11 M6,9.5 V20 H18 V9.5 M12,13 V16",
        DeviceKind.GameConsole => "M3,8 H21 V17 H3 Z M7,12.5 H10 M8.5,11 V14 M16,12.5 H16.1",
        DeviceKind.Phone => "M7,2.5 H17 V21.5 H7 Z M11,18.5 H13",
        DeviceKind.Computer => "M4,5 H20 V16 H4 Z M2,20 H22",
        _ => "M12,3 A9,9 0 1 0 12,21 A9,9 0 1 0 12,3 Z M9.5,9.5 A2.5,2.5 0 1 1 13.1,11.8 C12.3,12.2 12,12.7 12,13.5 M12,17 H12.1",
    };

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

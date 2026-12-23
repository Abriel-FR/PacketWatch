using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using PacketWatch.Core.Service;

namespace PacketWatch.App.ViewModels;

/// <summary>Un point de la ligne du port, sous le point de même rang de la route du ping.</summary>
/// <param name="Text">« laisse passer », « dernier à répondre », « rien reçu ».</param>
/// <param name="IsKey">Grand anneau, comme sur la route du ping.</param>
/// <param name="IsReached">La connexion est arrivée jusqu'ici ; sinon anneau vide, sans ligne.</param>
/// <param name="IsRefused">Point rouge : c'est ici que la connexion est refusée.</param>
/// <param name="IsCut">La connexion s'arrête après ce point : tirets et croix rouges.</param>
internal sealed record LanePoint(string Text, bool IsKey, bool IsReached, bool IsRefused, bool IsCut);

/// <summary>Ligne « Port 1433 » sous la route du ping : jusqu'où va la connexion au service testé.</summary>
public sealed partial class ServiceLaneViewModel : ObservableObject
{
    public ObservableCollection<LanePointViewModel> Points { get; } = [];

    /// <summary>Un port a été testé et sa route est connue.</summary>
    [ObservableProperty] public partial bool IsVisible { get; private set; }

    /// <summary>« Port 1433 ».</summary>
    [ObservableProperty] public partial string Name { get; private set; } = "";
    [ObservableProperty] public partial string State { get; private set; } = "";
    [ObservableProperty] public partial string PingState { get; private set; } = "";
    [ObservableProperty] public partial string Tooltip { get; private set; } = "";

    internal void Show(ServiceRoute? route, IReadOnlyList<RoutePoint> pingPoints)
    {
        var points = route is null ? [] : Build(route, pingPoints);
        while (Points.Count > points.Count) Points.RemoveAt(Points.Count - 1);
        for (var i = 0; i < points.Count; i++)
        {
            if (i == Points.Count) Points.Add(new LanePointViewModel());
            Points[i].Update(points[i], i == 0 ? null : points[i - 1], i == points.Count - 1 ? null : points[i + 1]);
        }

        IsVisible = points.Count > 0;
        if (route is null) return;
        Name = PortName(route.Port);
        State = ServiceRouteText.Lane(route);
        PingState = ServiceRouteText.PingLane(route);
        Tooltip = ServiceRouteText.Title(route);
    }

    internal static string PortName(int port) => $"Port {port.ToString(DisplayFormat.Culture)}";

    /// <summary>Même nombre de points que la route du ping, regroupements compris.</summary>
    internal static IReadOnlyList<LanePoint> Build(ServiceRoute route, IReadOnlyList<RoutePoint> pingPoints)
    {
        var last = 0;
        for (var i = 1; i < pingPoints.Count - 1; i++)
        {
            if (pingPoints[i].FirstHop <= route.LastHop) last = i;
        }

        var goesThrough = route.Verdict is ServiceRouteVerdict.Passes or ServiceRouteVerdict.RefusedAtServer;
        return [.. pingPoints.Select((p, i) =>
        {
            var isDestination = i == pingPoints.Count - 1;
            var isReached = goesThrough || (!isDestination && i <= last);
            var isLast = route.StopsAfterLast && i == last;
            return new LanePoint(ServiceRouteText.Point(route, p.IsComputer, isDestination, isReached, isLast, p.IsGroup), p.IsKey, isReached,
                isDestination && route.Verdict == ServiceRouteVerdict.RefusedAtServer, isLast);
        })];
    }
}

/// <summary>Un point de la ligne du port à l'écran, mis à jour sur place.</summary>
public sealed partial class LanePointViewModel : ObservableObject
{
    [ObservableProperty] public partial string Text { get; private set; } = "";
    [ObservableProperty] public partial RouteTone Tone { get; private set; }

    /// <summary>Un seul des quatre dessins du point est visible.</summary>
    [ObservableProperty] public partial bool IsKeyReached { get; private set; }
    [ObservableProperty] public partial bool IsSmallReached { get; private set; }
    [ObservableProperty] public partial bool IsKeyEmpty { get; private set; }
    [ObservableProperty] public partial bool IsSmallEmpty { get; private set; }

    /// <summary>Ligne pleine ou tirets rouges, à gauche et à droite du point ; ni l'un ni l'autre au-delà du blocage.</summary>
    [ObservableProperty] public partial bool HasLineBefore { get; private set; }
    [ObservableProperty] public partial bool HasLineAfter { get; private set; }
    [ObservableProperty] public partial bool IsCutBefore { get; private set; }
    [ObservableProperty] public partial bool IsCutAfter { get; private set; }

    internal void Update(LanePoint point, LanePoint? previous, LanePoint? next)
    {
        Text = point.Text;
        Tone = point.IsRefused ? RouteTone.Lost : point.IsReached ? RouteTone.Good : RouteTone.Silent;
        IsKeyReached = point is { IsReached: true, IsKey: true };
        IsSmallReached = point is { IsReached: true, IsKey: false };
        IsKeyEmpty = point is { IsReached: false, IsKey: true };
        IsSmallEmpty = point is { IsReached: false, IsKey: false };
        HasLineBefore = previous is not null && point.IsReached;
        HasLineAfter = next is { IsReached: true };
        IsCutBefore = previous is { IsCut: true };
        IsCutAfter = point.IsCut;
    }
}

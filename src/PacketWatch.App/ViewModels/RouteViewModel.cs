using System.Collections.ObjectModel;
using System.Net;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Export;
using PacketWatch.Core.Host;
using PacketWatch.Core.Localization;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Service;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.App.ViewModels;

/// <summary>Couleur d'un point de la route.</summary>
public enum RouteTone
{
    /// <summary>Ne répond pas au ping, ou pas encore mesuré.</summary>
    Silent,
    Good,
    Medium,
    Bad,
    Lost,
}

/// <summary>Un point de la route, prêt à afficher.</summary>
/// <param name="Name">« Ce poste », « Box », « Opérateur », « Relais », « 4 équipements », « Destination ».</param>
/// <param name="Address">Adresse ; vide pour un groupe ou un équipement jamais entendu.</param>
/// <param name="Detail">« 6 ms, perte 0,3 % », « ne répond pas au ping ».</param>
/// <param name="Tone">Couleur du point.</param>
/// <param name="IsKey">Point principal : grand anneau. Sinon petit point.</param>
/// <param name="Tooltip">Détail au survol.</param>
internal sealed record RoutePoint(string Name, string Address, string Detail, RouteTone Tone, bool IsKey, string Tooltip)
{
    /// <summary>Ouvre le détail du poste ; les autres points ouvrent le chemin réseau.</summary>
    public bool IsComputer { get; init; }

    /// <summary>Premier équipement du point (ou du groupe) ; 0 pour ce poste et la destination.</summary>
    public int FirstHop { get; init; }

    /// <summary>Plusieurs équipements réunis en un point.</summary>
    public bool IsGroup { get; init; }
}

/// <summary>Mesures lues pour dessiner la route.</summary>
internal sealed record RouteInput(SessionInfo Info, StatisticsSnapshot Statistics)
{
    public StabilityState Stability { get; init; }

    /// <summary>Perte de la destination sur la dernière minute, comme les autres points.</summary>
    public double RecentLossPercent { get; init; }

    /// <summary>Chemin ; <c>null</c> sans relevé (<c>--no-path</c>).</summary>
    public PathSnapshot? Path { get; init; }

    public HostSnapshot? Host { get; init; }

    /// <summary>Le poste est la cause probable des pertes.</summary>
    public bool IsHostSuspected { get; init; }

    /// <summary>Repère Internet interrogé avec la destination ; <c>null</c> pour une destination du réseau local.</summary>
    public TestPoint? Internet { get; init; }

    /// <summary>Route du port testé ; <c>null</c> sans service.</summary>
    public ServiceRoute? Service { get; init; }

    public double LossThresholdPercent { get; init; } = new PathOptions().HopLossPercent;
}

/// <summary>
/// Route horizontale du test : ce poste, la box, l'opérateur, les relais, la destination. Une route plus longue que la place
/// disponible regroupe ses points intermédiaires (« 4 équipements ») ; le détail complet reste dans « Chemin réseau ».
/// </summary>
public sealed partial class RouteViewModel : ObservableObject
{
    /// <summary>Largeur nécessaire à un point (une adresse IPv4 complète et sa mesure).</summary>
    public const double PointWidth = 142;

    /// <summary>Ce poste, un groupe, la destination.</summary>
    internal const int MinPoints = 3;

    private static readonly ISignalClassifier Classifier = SignalClassifier.Instance;

    private RouteInput? _input;
    private int _capacity = 6;
    private double _width;

    /// <summary>Hauteur prise par la branche Internet au-dessus des points.</summary>
    private const double BranchHeight = 24;

    /// <summary>Centre d'un point, depuis le bord gauche de sa case.</summary>
    private const double PointCenter = 13.5;

    public ObservableCollection<RoutePointViewModel> Points { get; } = [];

    /// <summary>Seconde ligne : la connexion au port testé.</summary>
    public ServiceLaneViewModel Lane { get; } = new();

    /// <summary>Un test est affiché.</summary>
    [ObservableProperty] public partial bool HasRoute { get; private set; }

    /// <summary>Largeur d'un point : sous la route, la zone « Carte et compteurs » s'arrête avec « Ce poste ».</summary>
    [ObservableProperty] public partial double CellWidth { get; private set; } = double.NaN;

    /// <summary>Le détail du poste est ouvert : le nom « Ce poste » est mis en avant.</summary>
    public bool IsComputerOpen
    {
        get;
        set
        {
            field = value;
            foreach (var point in Points) point.IsOpen = value && point.IsComputer;
        }
    }

    // Branche Internet : elle quitte la route à l'opérateur (ou au dernier point connu avant lui).
    [ObservableProperty] public partial bool HasBranch { get; private set; }
    [ObservableProperty] public partial Thickness BranchMargin { get; private set; }
    [ObservableProperty] public partial double BranchLength { get; private set; }
    [ObservableProperty] public partial Thickness PointsMargin { get; private set; }
    [ObservableProperty] public partial string BranchAddress { get; private set; } = "";
    [ObservableProperty] public partial string BranchDetail { get; private set; } = "";
    [ObservableProperty] public partial string BranchTooltip { get; private set; } = "";
    [ObservableProperty] public partial RouteTone BranchTone { get; private set; }
    [ObservableProperty] public partial RouteTone BranchLine { get; private set; }

    /// <summary>Largeur disponible, donnée par la vue : fixe le nombre de points affichés.</summary>
    public void SetAvailableWidth(double width)
    {
        if (!(width > 0) || double.IsInfinity(width)) return;
        if (Math.Abs(width - _width) < 0.5) return;
        _width = width;
        _capacity = Math.Max(MinPoints, (int)(width / PointWidth));
        Show(_input);
    }

    /// <summary>Met à jour les points sur place ; <c>null</c> : aucun test.</summary>
    internal void Show(RouteInput? input)
    {
        _input = input;
        IReadOnlyList<RoutePoint> points = input is null ? [] : Build(input, _capacity);
        while (Points.Count > points.Count) Points.RemoveAt(Points.Count - 1);
        for (var i = 0; i < points.Count; i++)
        {
            if (i == Points.Count) Points.Add(new RoutePointViewModel());
            Points[i].Update(points[i], i == 0 ? null : points[i - 1], i == points.Count - 1 ? null : points[i + 1]);
            Points[i].IsOpen = IsComputerOpen && points[i].IsComputer;
        }

        HasRoute = points.Count > 0;
        CellWidth = HasRoute && _width > 0 ? _width / points.Count : double.NaN;
        ShowBranch(input?.Internet, points);
        Lane.Show(input?.Service, points);
    }

    private void ShowBranch(TestPoint? internet, IReadOnlyList<RoutePoint> points)
    {
        HasBranch = internet is not null && _width > 0;
        PointsMargin = new Thickness(0, HasBranch ? BranchHeight : 0, 0, 0);
        if (internet is null || !HasBranch) return;

        var from = BranchStart(points);
        var cell = _width / points.Count;
        var length = points.Count - from > 3 ? cell : cell / 2;   // près du bord droit, le texte a besoin de place
        BranchLength = length;
        BranchMargin = new Thickness(from * cell + PointCenter, 0, 0, 0);
        var loss = internet.RecentLossPercent();
        BranchAddress = internet.Address.ToString();
        BranchDetail = !internet.HasReplied ? NoReply : Measure(internet.Statistics.AvgRttMs, loss);
        BranchTone = Tone(internet, loss >= _input!.LossThresholdPercent);
        BranchLine = RoutePointViewModel.Line(points[from].Tone, BranchTone);
        BranchTooltip = Lang.T($"Internet · {internet.Address} · repère interrogé en même temps que la destination, pour savoir si une coupure touche tout Internet",
            $"Internet · {internet.Address} · reference pinged at the same time as the destination, to tell whether an outage affects the whole Internet");
    }

    /// <summary>L'opérateur ; à défaut le dernier point principal avant la destination (la box, ou ce poste).</summary>
    internal static int BranchStart(IReadOnlyList<RoutePoint> points)
    {
        for (var i = points.Count - 2; i > 0; i--)
        {
            if (points[i].IsKey) return i;
        }

        return 0;
    }

    private static RouteTone Tone(TestPoint point, bool isLosing)
    {
        if (!point.HasReplied) return RouteTone.Silent;
        if (isLosing) return RouteTone.Bad;
        return point.Statistics.AvgRttMs is not { } avg || avg < point.Profile.MediumFromMs ? RouteTone.Good
            : avg < point.Profile.BadFromMs ? RouteTone.Medium
            : RouteTone.Bad;
    }

    /// <summary>Points de la route, au plus <paramref name="capacity"/> (et au moins <see cref="MinPoints"/>).</summary>
    internal static IReadOnlyList<RoutePoint> Build(RouteInput input, int capacity)
    {
        ArgumentNullException.ThrowIfNull(input);
        var hops = Hops(input);
        var room = Math.Max(MinPoints, capacity) - 2;   // hors poste et destination

        // Du moins au plus groupé, jusqu'à ce que la route tienne.
        var groups = Group(hops, h => h.Hop.IsSilent);
        if (groups.Count > room) groups = Shorten(groups, room);
        if (groups.Count > room) groups = Group(hops, h => !h.Point.IsKey);
        if (groups.Count > room) groups = Group(hops, h => h.Hop.Number != 1);
        if (groups.Count > room) groups = Group(hops, _ => true);

        return [Computer(input), .. groups.Select(Merge), Destination(input)];
    }

    // ── Points ───────────────────────────────────────────────────────────

    private sealed record Step(PathHop Hop, RoutePoint Point);

    private static RoutePoint Computer(RouteInput input)
    {
        var route = input.Info.Route;
        var card = route is null ? Lang.T("réseau indisponible", "network unavailable") : DisplayFormat.InterfaceLabel(route);
        var speed = HostText.Speed(input.Host?.SpeedBitsPerSecond);
        var tone = route is null || input.Host is { IsUp: false } ? RouteTone.Lost
            : input.IsHostSuspected ? RouteTone.Bad
            : RouteTone.Good;
        return new RoutePoint(Lang.T("Ce poste", "This computer"), route?.SourceAddress.ToString() ?? "",
            speed is null ? card : $"{card}, {speed}", tone, true,
            (route is null ? "" : route.SourceAddress + Environment.NewLine)
            + Lang.T("Cliquer pour voir l'état de la carte réseau et les événements de ce poste.",
                "Click to see the network card status and this computer's events.")) { IsComputer = true };
    }

    private static RoutePoint Destination(RouteInput input)
    {
        var st = input.Statistics;
        var detail = st.Completed == 0 ? Lang.T("en attente", "waiting")
            : st.Received == 0 ? NoReply
            : Measure(st.AvgRttMs, input.RecentLossPercent);
        var tone = st.Completed == 0 ? RouteTone.Silent : input.Stability switch
        {
            StabilityState.Stable => RouteTone.Good,
            StabilityState.MinorInstability => RouteTone.Medium,
            StabilityState.MajorInstability => RouteTone.Bad,
            StabilityState.Outage => RouteTone.Lost,
            _ => RouteTone.Silent,
        };
        return new RoutePoint("Destination", input.Info.TargetAddress.ToString(), detail, tone, true,
            $"{input.Info.Destination} · {input.Info.TargetAddress}");
    }

    private static List<Step> Hops(RouteInput input)
    {
        var steps = new List<Step>();
        if (input.Path is not { } path) return steps;
        var operatorFound = false;
        foreach (var hop in path.Hops)
        {
            if (hop.Role == HopRole.Destination) continue;
            var address = hop.Responders.MaxBy(r => r.LastRound)?.Address;
            var isPublic = address is not null && Classifier.SelectProfile(address).Kind == ThresholdProfileKind.Internet;
            var isGateway = hop.Role == HopRole.Gateway;
            var isOperator = isPublic && !isGateway && !operatorFound;   // en IPv6, la box a une adresse publique
            operatorFound |= isOperator;

            var name = isGateway ? PointText.Name(TestPointRole.Gateway)
                : hop.IsSilent ? Lang.T("Équipement muet", "Silent device")
                : isOperator ? PointText.Name(TestPointRole.Operator)
                : hop.Role == HopRole.PrivateNetwork ? Lang.T("Réseau privé", "Private network")
                : Lang.T("Relais", "Relay");
            var detail = hop.IsSilent ? NoReply : Measure(hop.Statistics.AvgRttMs, hop.RecentLossPercent);
            var point = new RoutePoint(name, address?.ToString() ?? "", detail, Tone(hop, input), isGateway || (isOperator && !hop.IsSilent), Describe(hop, address, detail)) { FirstHop = hop.Number };
            steps.Add(new Step(hop, point));
        }

        return steps;
    }

    private static RouteTone Tone(PathHop hop, RouteInput input)
    {
        if (hop.IsSilent || hop.Statistics.Completed == 0) return RouteTone.Silent;
        if (hop.RecentLossPercent >= input.LossThresholdPercent)
        {
            // Un routeur qui limite ses réponses perd des pings sans gêner la suite : ce n'est pas une panne.
            var real = input.Path!.Findings.Any(f => f.Kind == PathFindingKind.LossFromHop && hop.Number >= f.Hop);
            return real ? RouteTone.Bad : RouteTone.Medium;
        }

        return hop.Statistics.AvgRttMs is not { } avg ? RouteTone.Silent
            : avg < hop.Profile.MediumFromMs ? RouteTone.Good
            : avg < hop.Profile.BadFromMs ? RouteTone.Medium
            : RouteTone.Bad;
    }

    private static string Describe(PathHop hop, IPAddress? address, string detail)
    {
        var responder = hop.Responders.MaxBy(r => r.LastRound);
        var line = Lang.T($"Équipement {hop.Number}", $"Device {hop.Number}");
        if (address is not null) line += $" · {address}";
        if (!string.IsNullOrEmpty(responder?.HostName)) line += $" · {responder.HostName}";
        if (!string.IsNullOrEmpty(responder?.Vendor)) line += $" · {responder.Vendor}";
        return line + $" · {detail}";
    }

    // ── Regroupement ─────────────────────────────────────────────────────

    /// <summary>Réunit les équipements qui se suivent et que <paramref name="canMerge"/> accepte.</summary>
    private static List<List<Step>> Group(List<Step> steps, Func<Step, bool> canMerge)
    {
        var groups = new List<List<Step>>();
        foreach (var step in steps)
        {
            if (groups.Count > 0 && canMerge(step) && canMerge(groups[^1][^1])) groups[^1].Add(step);
            else groups.Add([step]);
        }

        return groups;
    }

    /// <summary>
    /// Réunit juste assez de relais voisins pour tenir dans <paramref name="room"/> points, au milieu de leur plus longue suite ;
    /// route inchangée si aucune suite n'est assez longue.
    /// </summary>
    private static List<List<Step>> Shorten(List<List<Step>> groups, int room)
    {
        int bestStart = 0, bestLength = 0, start = 0;
        for (var i = 0; i < groups.Count; i++)
        {
            if (groups[i][0].Point.IsKey) start = i + 1;
            else if (i + 1 - start > bestLength) (bestStart, bestLength) = (start, i + 1 - start);
        }

        var merged = groups.Count - room + 1;
        if (merged > bestLength) return groups;
        var from = bestStart + (bestLength - merged) / 2;
        return [.. groups.Take(from), [.. groups.Skip(from).Take(merged).SelectMany(g => g)], .. groups.Skip(from + merged)];
    }

    private static RoutePoint Merge(List<Step> group)
    {
        if (group.Count == 1) return group[0].Point;
        var answering = group.Where(s => !s.Hop.IsSilent).ToArray();
        var name = answering.Length == 0
            ? Lang.T($"{group.Count} équipements muets", $"{group.Count} silent devices")
            : Lang.T($"{group.Count} équipements", $"{group.Count} devices");
        var detail = answering.Length == 0 ? NoReply
            : Measure(answering[^1].Hop.Statistics.AvgRttMs, answering.Max(s => s.Hop.RecentLossPercent));
        return new RoutePoint(name, "", detail, group.Max(s => s.Point.Tone), false,
            string.Join(Environment.NewLine, group.Select(s => s.Point.Tooltip))) { FirstHop = group[0].Hop.Number, IsGroup = true };
    }

    // ── Textes ───────────────────────────────────────────────────────────

    private static string NoReply => Lang.T("ne répond pas au ping", "does not reply to pings");

    private static string Measure(double? average, double lossPercent) =>
        Lang.T($"{DisplayFormat.AvgRtt(average)}, perte {ReportFormat.ShortPercent(lossPercent)}",
            $"{DisplayFormat.AvgRtt(average)}, loss {ReportFormat.ShortPercent(lossPercent)}");
}

/// <summary>Un point de la route à l'écran, mis à jour sur place.</summary>
public sealed partial class RoutePointViewModel : ObservableObject
{
    [ObservableProperty] public partial string Name { get; private set; } = "";
    [ObservableProperty] public partial string Address { get; private set; } = "";
    [ObservableProperty] public partial bool HasAddress { get; private set; }
    [ObservableProperty] public partial string Detail { get; private set; } = "";
    [ObservableProperty] public partial string Tooltip { get; private set; } = "";
    [ObservableProperty] public partial RouteTone Tone { get; private set; }

    /// <summary>Couleur de la ligne qui arrive au point, et de celle qui en part.</summary>
    [ObservableProperty] public partial RouteTone LineBefore { get; private set; }
    [ObservableProperty] public partial RouteTone LineAfter { get; private set; }

    [ObservableProperty] public partial bool IsKey { get; private set; }
    [ObservableProperty] public partial bool IsFirst { get; private set; }
    [ObservableProperty] public partial bool IsLast { get; private set; }

    /// <summary>« Ce poste » : le clic ouvre le détail du poste, pas le chemin réseau.</summary>
    public bool IsComputer { get; private set; }

    /// <summary>Son détail est affiché à droite.</summary>
    [ObservableProperty] public partial bool IsOpen { get; internal set; }

    internal void Update(RoutePoint point, RoutePoint? previous, RoutePoint? next)
    {
        Name = point.Name;
        Address = point.Address;
        HasAddress = point.Address.Length > 0;
        Detail = point.Detail;
        Tooltip = point.Tooltip;
        Tone = point.Tone;
        IsKey = point.IsKey;
        IsComputer = point.IsComputer;
        IsFirst = previous is null;
        IsLast = next is null;
        LineBefore = previous is null ? RouteTone.Silent : Line(previous.Tone, point.Tone);
        LineAfter = next is null ? RouteTone.Silent : Line(point.Tone, next.Tone);
    }

    /// <summary>Grise de part et d'autre d'un équipement muet ; une simple lenteur ne colore que le point.</summary>
    internal static RouteTone Line(RouteTone from, RouteTone to) =>
        from == RouteTone.Silent || to == RouteTone.Silent ? RouteTone.Silent
        : to == RouteTone.Medium ? RouteTone.Good
        : to;
}

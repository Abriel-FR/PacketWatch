using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PacketWatch.Core.Export;
using PacketWatch.Core.Host;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.Routing;

namespace PacketWatch.App.ViewModels;

/// <summary>État de la connexion à l'accueil : une phrase, et la route ce poste, box, Internet. À utiliser sur le thread UI.</summary>
public sealed partial class ConnectionViewModel : ObservableObject
{
    private readonly IConnectionChecker? _checker;
    private CancellationTokenSource? _cts;
    private DateTime? _checkedAt;   // null : aucun contrôle, ou le dernier a échoué

    /// <param name="checker">Contrôle de la connexion ; <c>null</c> : aucun, la zone reste masquée.</param>
    public ConnectionViewModel(IConnectionChecker? checker)
    {
        _checker = checker;
        Points = [new(), new(), new()];
        Show(null);
    }

    /// <summary>Dernier contrôle terminé ; <c>null</c> avant le premier.</summary>
    public ConnectionReport? Report { get; private set; }

    public bool IsAvailable => _checker is not null;

    [ObservableProperty] public partial string Title { get; private set; } = "";
    [ObservableProperty] public partial string Detail { get; private set; } = "";
    [ObservableProperty] public partial RouteTone Tone { get; private set; }

    /// <summary>« Vérifié à 18:24:05 » ; vide avant le premier contrôle.</summary>
    [ObservableProperty] public partial string TimeText { get; private set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand))]
    public partial bool IsChecking { get; private set; }

    /// <summary>Ce poste, la box, Internet.</summary>
    public IReadOnlyList<RoutePointViewModel> Points { get; }

    private bool CanCheck() => IsAvailable && !IsChecking;

    /// <summary>Quelques pings vers la box et Internet ; le résultat précédent reste affiché en attendant.</summary>
    [RelayCommand(CanExecute = nameof(CanCheck))]
    internal async Task CheckAsync()
    {
        if (_checker is null) return;
        Cancel();
        var cts = _cts = new CancellationTokenSource();
        IsChecking = true;
        try
        {
            var report = await _checker.CheckAsync(cts.Token);
            if (cts.IsCancellationRequested) return;
            ShowChecked(report, DateTime.Now);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : contrôle de la connexion : {0}", ex);
            _checkedAt = null;
            Title = Lang.T("Contrôle impossible", "Check failed");
            Detail = Lang.T("L'état de la connexion n'a pas pu être lu. Vous pouvez quand même lancer un test.",
                "The connection status could not be read. You can still start a test.");
            Tone = RouteTone.Silent;
        }
        finally
        {
            if (ReferenceEquals(_cts, cts)) IsChecking = false;
        }
    }

    /// <summary>Accueil quitté ou fenêtre fermée : contrôle abandonné.</summary>
    public void Cancel()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        IsChecking = false;
    }

    /// <summary>Changement de langue : reprend le dernier contrôle de <paramref name="previous"/>.</summary>
    /// <returns>Faux si un contrôle reste à faire.</returns>
    internal bool TakeOver(ConnectionViewModel previous)
    {
        if (previous.Report is not { } report || previous._checkedAt is not { } at) return !IsAvailable;
        ShowChecked(report, at);
        return !previous.IsChecking;
    }

    private void ShowChecked(ConnectionReport report, DateTime at)
    {
        Report = report;
        _checkedAt = at;
        Show(report);
        TimeText = Lang.T($"Vérifié à {at:HH:mm:ss}", $"Checked at {at:HH:mm:ss}");
    }

    private void Show(ConnectionReport? report)
    {
        (Title, Detail, Tone) = Describe(report);
        IReadOnlyList<RoutePoint> points = [Computer(report), Box(report), Internet(report)];
        for (var i = 0; i < points.Count; i++)
            Points[i].Update(points[i], i == 0 ? null : points[i - 1], i == points.Count - 1 ? null : points[i + 1]);
    }

    internal static (string Title, string Detail, RouteTone Tone) Describe(ConnectionReport? report) => report?.Verdict switch
    {
        null => (Lang.T("Vérification…", "Checking…"), Lang.T("Quelques pings vers la box et Internet.", "A few pings to the router and the Internet."), RouteTone.Silent),
        ConnectionVerdict.Good when report.IsInternetReachedByTcp => (Lang.T("Internet répond", "The Internet responds"),
            Lang.T("Ce réseau bloque le ping vers Internet : un test par ping y montrera des pertes.",
                "This network blocks pings to the Internet: a ping test will show losses there."), RouteTone.Good),
        ConnectionVerdict.Good when report.Gateway is { Address: not null, HasReplied: false } => (Lang.T("Tout va bien", "All good"),
            Lang.T("Internet répond normalement. La box ignore les pings, ce qui n'est pas une panne.",
                "The Internet responds normally. The router ignores pings, which is not a fault."), RouteTone.Good),
        ConnectionVerdict.Good => (Lang.T("Tout va bien", "All good"),
            report.Gateway.Address is null ? Lang.T("Internet répond normalement.", "The Internet responds normally.")
                : Lang.T("La box et Internet répondent normalement.", "The router and the Internet respond normally."), RouteTone.Good),
        ConnectionVerdict.Unstable => (Lang.T("Connexion irrégulière", "Uneven connection"), Unstable(report), RouteTone.Medium),
        ConnectionVerdict.NoInternet => (Lang.T("Internet ne répond pas", "The Internet does not respond"),
            report.Gateway.HasReplied
                ? Lang.T("La box répond, mais rien ne répond après elle. Voyez ses voyants ou votre opérateur ; en entreprise, un pare-feu peut bloquer ce contrôle.",
                    "The router responds, but nothing does beyond it. Check its lights or your provider; in a company, a firewall can block this check.")
                : Lang.T("Ce poste a une route vers Internet, mais rien n'y répond.", "This computer has a route to the Internet, but nothing responds."),
            RouteTone.Lost),
        ConnectionVerdict.GatewaySilent => (Lang.T("La box ne répond pas", "The router does not respond"),
            report.Route?.Kind == InterfaceKind.WiFi
                ? Lang.T("Le poste est relié, mais la box reste muette. Vérifiez le Wi-Fi, puis la box.", "The computer is connected, but the router stays silent. Check the Wi-Fi, then the router.")
                : Lang.T("Le poste est relié, mais la box reste muette. Vérifiez le câble, puis la box.", "The computer is connected, but the router stays silent. Check the cable, then the router."),
            RouteTone.Lost),
        ConnectionVerdict.NoRoute => (Lang.T("Pas de route vers Internet", "No route to the Internet"),
            Lang.T("Ce poste est relié à un réseau, mais aucune box n'y mène à Internet.", "This computer is on a network, but no router there leads to the Internet."), RouteTone.Lost),
        _ => (Lang.T("Poste déconnecté", "Computer disconnected"),
            Lang.T("Aucune carte réseau n'est reliée. Branchez un câble ou activez le Wi-Fi.", "No network card is connected. Plug in a cable or turn on Wi-Fi."), RouteTone.Lost),
    };

    /// <summary>Le point le plus proche qui pose problème : la suite en dépend.</summary>
    private static string Unstable(ConnectionReport report)
    {
        var isBox = report.Gateway.IsUnstable;
        var point = isBox ? report.Gateway : report.Internet;
        var what = point.Lost > 0
            ? isBox ? Lang.T($"{point.Lost} ping perdu sur {point.Sent} vers la box.", $"{point.Lost} of {point.Sent} pings to the router lost.")
                : Lang.T($"{point.Lost} ping perdu sur {point.Sent} vers Internet.", $"{point.Lost} of {point.Sent} pings to the Internet lost.")
            : isBox ? Lang.T("La box répond lentement.", "The router responds slowly.")
                : Lang.T("Internet répond lentement.", "The Internet responds slowly.");
        if (point.Lost > 1) what = what.Replace("ping perdu", "pings perdus", StringComparison.Ordinal);
        return what + Lang.T(" Un test de quelques minutes dira si cela dure.", " A test of a few minutes will show whether it lasts.");
    }

    // ── Points ───────────────────────────────────────────────────────────

    private static RoutePoint Computer(ConnectionReport? report)
    {
        var name = Lang.T("Ce poste", "This computer");
        if (report is null) return new RoutePoint(name, "", "", RouteTone.Silent, true, name);
        if (report.Route is not { } route)
            return new RoutePoint(name, "", report.HasNetwork ? Lang.T("réseau sans Internet", "network without Internet") : Lang.T("aucun réseau", "no network"),
                report.HasNetwork ? RouteTone.Good : RouteTone.Lost, true, name);
        var card = DisplayFormat.InterfaceLabel(route);
        var speed = HostText.Speed(report.SpeedBitsPerSecond);
        return new RoutePoint(name, route.SourceAddress.ToString(), speed is null ? card : $"{card}, {speed}", RouteTone.Good, true, name);
    }

    private static RoutePoint Box(ConnectionReport? report)
    {
        var name = Lang.T("Box", "Router");
        if (report is null) return new RoutePoint(name, "", "", RouteTone.Silent, true, name);
        var check = report.Gateway;
        if (check.Address is not { } address)
            return new RoutePoint(name, "", Lang.T("aucune box connue", "no known router"), RouteTone.Silent, true, name);
        var isFault = report.Verdict == ConnectionVerdict.GatewaySilent;
        return new RoutePoint(name, address.ToString(), Measure(check, isFault), ToneOf(check, isFault), true, name);
    }

    private static RoutePoint Internet(ConnectionReport? report)
    {
        if (report is null) return new RoutePoint("Internet", "", "", RouteTone.Silent, true, "Internet");
        var check = report.Internet;
        var address = check.Address?.ToString() ?? "";
        if (check.Sent == 0) return new RoutePoint("Internet", address, Lang.T("non vérifié", "not checked"), RouteTone.Silent, true, "Internet");
        if (report.IsInternetReachedByTcp)
            return new RoutePoint("Internet", address, Lang.T("répond sur le port 443", "responds on port 443"), RouteTone.Good, true, "Internet");
        // Une box muette suffit à expliquer le silence d'Internet : une seule panne en rouge.
        return new RoutePoint("Internet", address, Measure(check, true), ToneOf(check, report.Verdict == ConnectionVerdict.NoInternet), true, "Internet");
    }

    private static RouteTone ToneOf(PointCheck check, bool isFault) =>
        !check.HasReplied ? isFault ? RouteTone.Lost : RouteTone.Silent
        : check.IsUnstable ? RouteTone.Medium
        : RouteTone.Good;

    private static string Measure(PointCheck check, bool isFault) =>
        check.HasReplied ? Lang.T($"{DisplayFormat.AvgRtt(check.AvgRttMs)}, perte {ReportFormat.ShortPercent(check.LossPercent)}",
                $"{DisplayFormat.AvgRtt(check.AvgRttMs)}, loss {ReportFormat.ShortPercent(check.LossPercent)}")
        : isFault ? Lang.T("aucune réponse", "no reply")
        : Lang.T("ne répond pas au ping", "does not reply to pings");
}

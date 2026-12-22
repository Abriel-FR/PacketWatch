using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using CommunityToolkit.Mvvm.ComponentModel;
using PacketWatch.Core.Host;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Saving;
using PacketWatch.Core.Session;

namespace PacketWatch.App.ViewModels;

/// <summary>
/// Lot 28 (plan V3 §A3, maquette planche 1) : segment « Poste » du panneau de droite, un par onglet de test. Encart
/// « Cause probable », état actuel de la carte, 4 compteurs depuis le début du test, liste des événements avec leur impact.
/// </summary>
/// <remarks>
/// Rafraîchi sur le thread UI à chaque <see cref="IHostMonitor.EventRaised"/> (coalescé) et toutes les secondes (état,
/// compteurs, corrélation). La corrélation est tenue à jour par <see cref="HostCorrelationTracker"/> : seuls les nouveaux
/// résultats sont lus, jamais tout le test.
/// </remarks>
public sealed partial class HostPanelViewModel : ObservableObject, IDisposable
{
    internal static string DisabledText => Lang.T("Relevé du poste désactivé (--no-host)",
        "Computer monitoring disabled (--no-host)");
    internal static string UnavailableText => Lang.T("Relevé du poste non disponible", "Computer monitoring not available");
    internal static string WaitingRouteText => Lang.T("En attente de la route…", "Waiting for the route…");
    internal static string NoEventText => Lang.T("Aucun événement depuis le début du test.",
        "No event since the start of the test.");

    private readonly Action<Action> _postToUi;
    private readonly TimeSpan _refreshInterval;
    private readonly bool _isWindows;
    private readonly Timer? _timer;
    private readonly HostCorrelationTracker _tracker = new();

    private IMonitoringSession? _session;
    private IHostMonitor? _host;
    private string? _baselineCard;
    private Core.Host.AdapterCounters? _baseline;
    private int _refreshPending;
    private int _lastCount = -1;
    private int _lastEventsSignature;
    private bool _disposed;

    /// <param name="postToUi">Planifie une action sur le thread UI.</param>
    /// <param name="refreshInterval">Rafraîchissement périodique ; <see cref="Timeout.InfiniteTimeSpan"/> = aucun (tests).</param>
    /// <param name="isWindows">Plateforme (Linux : DHCP et Wi-Fi absents) ; <c>null</c> = plateforme réelle.</param>
    public HostPanelViewModel(Action<Action> postToUi, TimeSpan? refreshInterval = null, bool? isWindows = null)
    {
        _postToUi = postToUi ?? throw new ArgumentNullException(nameof(postToUi));
        _refreshInterval = refreshInterval ?? TimeSpan.FromSeconds(1);
        _isWindows = isWindows ?? OperatingSystem.IsWindows();
        if (_refreshInterval > TimeSpan.Zero && _refreshInterval != Timeout.InfiniteTimeSpan)
        {
            _timer = new Timer(_ => PostRefresh(), null, Timeout.Infinite, Timeout.Infinite);
        }

        foreach (var (name, _) in CounterNames) Counters.Add(new HostCounterViewModel(name));
    }

    private static (string Name, Func<Core.Host.AdapterCounters, long?> Read)[] CounterNames =>
    [
        (Lang.T("Reçus en erreur", "Received with errors"), c => c.ReceivedErrors),
        (Lang.T("Reçus rejetés", "Received and discarded"), c => c.ReceivedDiscarded),
        (Lang.T("Envoyés en erreur", "Sent with errors"), c => c.SentErrors),
        (Lang.T("Envoyés rejetés", "Sent and discarded"), c => c.SentDiscarded),
    ];

    // ── État du segment ──────────────────────────────────────────────────

    /// <summary>Un test est affiché (le segment a quelque chose à dire, ne serait-ce qu'un message).</summary>
    [ObservableProperty] public partial bool IsAttached { get; private set; }

    /// <summary>Relevé du poste actif pour le test affiché (légende « ◆ événement du poste », mention « relevé chaque seconde »).</summary>
    [ObservableProperty] public partial bool IsMonitored { get; private set; }

    /// <summary>Message à la place du contenu : « --no-host », relevé indisponible, en attente de la route.</summary>
    [ObservableProperty] public partial string? Message { get; private set; }

    /// <summary>Relevé présent avec une carte : état, compteurs et événements affichés.</summary>
    [ObservableProperty] public partial bool HasContent { get; private set; }

    /// <summary>Nombre d'événements du test (badge du segment).</summary>
    [ObservableProperty] public partial int EventCount { get; private set; }

    /// <summary>Badge affiché (au moins un événement).</summary>
    [ObservableProperty] public partial bool HasBadge { get; private set; }

    // ── Cause probable ──────────────────────────────────────────────────

    [ObservableProperty] public partial bool HasCause { get; private set; }

    /// <summary>« Cause probable : lien réseau ».</summary>
    [ObservableProperty] public partial string? CauseTitle { get; private set; }

    /// <summary>« 2 séries de pertes, toutes précédées d'un événement du poste (5 s) ».</summary>
    [ObservableProperty] public partial string? CauseDetail { get; private set; }

    /// <summary>Dernière corrélation calculée ; <c>null</c> sans relevé.</summary>
    public HostCorrelation? Correlation { get; private set; }

    /// <summary>La cause probable a changé (l'onglet recalcule le texte de l'indicateur).</summary>
    public event EventHandler? CorrelationChanged;

    // ── État actuel, compteurs, événements ─────────────────────────────

    /// <summary>Titre de l'état : « État actuel · Ethernet ».</summary>
    [ObservableProperty] public partial string StateTitle { get; private set; } = Lang.T("État actuel", "Current status");

    public ObservableCollection<HostStateRow> State { get; } = [];

    public ObservableCollection<HostCounterViewModel> Counters { get; } = [];

    /// <summary>Au moins un compteur lisible (Linux : partiel ; aucun → bloc masqué).</summary>
    [ObservableProperty] public partial bool HasCounters { get; private set; }

    public ObservableCollection<HostEventRowViewModel> Events { get; } = [];

    [ObservableProperty] public partial bool HasEvents { get; private set; }

    // ── Rattachement (thread UI) ─────────────────────────────────────────

    /// <summary>Suit le test affiché ; <c>null</c> pour aucun test.</summary>
    public void Attach(IMonitoringSession? session)
    {
        Detach();
        _session = session;
        _host = session?.Host;
        _tracker.Reset(session?.Results);
        _baseline = null;
        _baselineCard = null;
        if (session is SavedSession && _host is IHostInitialSnapshot { Initial: { } initial })
        {
            // Test rouvert : ses compteurs ne bougent plus, l'écart se calcule depuis l'état au début du test.
            _baseline = initial.Counters;
            _baselineCard = initial.InterfaceId;
        }

        _lastCount = -1;
        _lastEventsSignature = 0;
        Correlation = null;
        if (_host is { } host)
        {
            host.EventRaised += OnHostEvent;
            _timer?.Change(_refreshInterval, _refreshInterval);
        }

        Refresh();
    }

    private void Detach()
    {
        _timer?.Change(Timeout.Infinite, Timeout.Infinite);
        if (_host is not null) _host.EventRaised -= OnHostEvent;
        _host = null;
        _session = null;
    }

    private void OnHostEvent(object? sender, HostEventArgs e)
    {
        if (ReferenceEquals(sender, _host) || sender is null) PostRefresh();
    }

    private void PostRefresh()
    {
        if (Interlocked.Exchange(ref _refreshPending, 1) == 1) return;   // déjà planifié
        _postToUi(() =>
        {
            Volatile.Write(ref _refreshPending, 0);
            if (!_disposed) Refresh();
        });
    }

    /// <summary>Relit l'état, les événements et la corrélation (thread UI).</summary>
    internal void Refresh()
    {
        try
        {
            RefreshCore();
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : segment « Poste » : {0}", ex);
        }
    }

    private void RefreshCore()
    {
        var session = _session;
        IsAttached = session?.Info is not null;
        IsMonitored = IsAttached && session!.Options.Host.Enabled && _host is not null;
        if (session?.Info is not { } info)
        {
            Clear(null);
            return;
        }

        if (!session.Options.Host.Enabled)
        {
            Clear(DisabledText);
            return;
        }

        if (_host is not { } host)
        {
            Clear(UnavailableText);
            return;
        }

        var events = host.GetEvents(DateTimeOffset.MinValue);
        EventCount = events.Count;
        HasBadge = events.Count > 0;

        var cardId = host.InterfaceId;
        var current = host.Current;
        if (string.IsNullOrEmpty(cardId))
        {
            Message = WaitingRouteText;
            HasContent = false;
        }
        else
        {
            Message = null;
            HasContent = true;
            ApplyState(current);
            ApplyCounters(cardId, current);
        }

        ApplyCorrelation(session, info, events);
        ApplyEvents(events);
    }

    private void Clear(string? message)
    {
        Message = message;
        HasContent = false;
        EventCount = 0;
        HasBadge = false;
        HasCause = false;
        CauseTitle = CauseDetail = null;
        State.Clear();
        StateTitle = Lang.T("État actuel", "Current status");
        foreach (var c in Counters) c.Set(null);
        HasCounters = false;
        Events.Clear();
        HasEvents = false;
        SetCorrelation(null);
    }

    // ── Cause probable ──────────────────────────────────────────────────

    private void ApplyCorrelation(IMonitoringSession session, SessionInfo info, IReadOnlyList<HostEvent> events)
    {
        // Recalcul seulement si le test a avancé ou si les événements ont changé (version complétée comprise).
        var count = session.Results.Count;
        var signature = Signature(events);
        if (Correlation is not null && count == _lastCount && signature == _lastEventsSignature) return;
        _lastCount = count;
        _lastEventsSignature = signature;

        var correlation = _tracker.Update(count, events, info.StartedAt, session.Options.Host);
        SetCorrelation(correlation);
        var title = HostText.ProbableCause(correlation);
        HasCause = title is not null;
        CauseTitle = title;
        CauseDetail = title is null ? null : HostText.CorrelationSummary(correlation, session.Options.Host);
    }

    private void SetCorrelation(HostCorrelation? correlation)
    {
        var before = Correlation?.ProbableCause;
        var hadSeries = Correlation?.Series.Count ?? 0;
        var hadLinked = Correlation?.LinkedCount ?? 0;
        Correlation = correlation;
        if (before != correlation?.ProbableCause
            || (correlation?.ProbableCause is not null && (hadSeries != correlation.Series.Count || hadLinked != correlation.LinkedCount)))
        {
            CorrelationChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private static int Signature(IReadOnlyList<HostEvent> events)
    {
        var hash = new HashCode();
        hash.Add(events.Count);
        foreach (var e in events)
        {
            hash.Add(e.Timestamp);
            hash.Add(e.Kind);
            hash.Add(e.Duration);
            hash.Add(e.Count);
        }

        return hash.ToHashCode();
    }

    // ── État actuel ────────────────────────────────────────────────────

    private void ApplyState(HostSnapshot? s)
    {
        var title = _session is SavedSession ? Lang.T("État à l'enregistrement", "Status when saved") : Lang.T("État actuel", "Current status");
        var rows = new List<HostStateRow>(8);
        if (s is null)
        {
            StateTitle = title;
            rows.Add(new HostStateRow(Lang.T("Carte", "Card"), Lang.T("absente ou illisible", "missing or unreadable"), null, true));
        }
        else
        {
            StateTitle = title + " · " + (s.InterfaceName ?? Lang.T("carte absente", "card missing"));
            rows.Add(new HostStateRow(Lang.T("Carte", "Card"), s.InterfaceName is null ? Lang.T("absente", "missing") : $"{s.InterfaceName} · {KindName(s.Kind)}", null, s.InterfaceName is null));
            var speed = HostText.Speed(s.SpeedBitsPerSecond);
            rows.Add(s.IsUp
                ? new HostStateRow(Lang.T("Lien", "Link"), speed is null ? Lang.T("établi", "up") : Lang.T($"établi · {speed}", $"up · {speed}"), null, false)
                : new HostStateRow(Lang.T("Lien", "Link"), Lang.T("coupé", "down"), null, true));
            rows.Add(new HostStateRow(Lang.T("Adresses", "Addresses"), List(s.Addresses), null, false, Mono: true));
            var gateway = List(s.Gateways);
            string? macNote = s.GatewayMac is { } mac
                ? "MAC " + mac + (s.GatewayVendor is { } vendor ? $" ({vendor})" : "")
                : null;
            rows.Add(new HostStateRow(Lang.T("Passerelle", "Gateway"), gateway, macNote, false, Mono: true));
            rows.Add(new HostStateRow("DNS", List(s.DnsServers), null, false, Mono: true));
            if (_isWindows)
            {
                rows.Add(new HostStateRow("DHCP", s.DhcpServer is { } dhcp ? Lang.T("serveur ", "server ") + dhcp : Lang.T("non (adresse fixe)", "no (static address)"), null, false));
            }

            rows.Add(new HostStateRow("VPN", s.VpnActive ? Lang.T("actif", "active") : Lang.T("aucun", "none"), null, false));
            if (_isWindows && s.Wifi is { } wifi && s.Kind == InterfaceKind.WiFi)
            {
                var parts = new List<string>(3) { HostText.Wifi(wifi) };
                if (wifi.RssiDbm is { } rssi) parts.Add(HostText.Dbm(rssi));
                if (wifi.Channel is { } channel) parts.Add(Lang.T("canal ", "channel ") + channel.ToString(DisplayFormat.Culture));
                rows.Add(new HostStateRow("Wi-Fi", string.Join(" · ", parts), null, !wifi.IsConnected));
            }
        }

        if (rows.SequenceEqual(State)) return;
        State.Clear();
        foreach (var r in rows) State.Add(r);
    }

    private static string KindName(InterfaceKind kind) => Core.Export.MarkerLabels.KindName(kind);

    /// <summary>Une adresse par ligne, IPv4 d'abord : une carte a souvent plusieurs longues adresses IPv6.</summary>
    private static string List(IReadOnlyList<IPAddress> values) =>
        values.Count == 0 ? DisplayFormat.None
            : string.Join(Environment.NewLine, values.OrderBy(v => v.AddressFamily == AddressFamily.InterNetworkV6).Select(v => v.ToString()));

    // ── Compteurs ──────────────────────────────────────────────────────

    private void ApplyCounters(string cardId, HostSnapshot? current)
    {
        var counters = current?.Counters;
        if (counters is not null && !string.Equals(current!.InterfaceId, cardId, StringComparison.OrdinalIgnoreCase)) counters = null;

        // Référence = premier relevé de la carte suivie (nouvelle référence si la carte change, en automatique).
        if (counters is not null && (_baseline is null || !string.Equals(_baselineCard, cardId, StringComparison.OrdinalIgnoreCase)))
        {
            _baseline = counters;
            _baselineCard = cardId;
        }

        var delta = counters is not null && _baseline is not null ? counters.Minus(_baseline) : null;
        var any = false;
        for (var i = 0; i < Counters.Count; i++)
        {
            long? value = counters is null || CounterNames[i].Read(counters) is null ? null : delta is null ? null : CounterNames[i].Read(delta);
            Counters[i].Set(value);
            any |= Counters[i].IsVisible;
        }

        HasCounters = any;
    }

    // ── Événements ─────────────────────────────────────────────────────

    private void ApplyEvents(IReadOnlyList<HostEvent> events)
    {
        var impacts = Correlation?.Impacts ?? [];
        var options = _session?.Options.Host;
        var ordered = events.OrderBy(e => e.Timestamp).ToArray();
        while (Events.Count > ordered.Length) Events.RemoveAt(Events.Count - 1);
        for (var i = 0; i < ordered.Length; i++)
        {
            var e = ordered[i];
            HostEventImpact? impact = null;
            foreach (var candidate in impacts)
            {
                if (SameEvent(candidate.Event, e)) { impact = candidate; break; }
            }

            if (i == Events.Count) Events.Add(new HostEventRowViewModel());
            Events[i].Set(e, impact, options);
        }

        HasEvents = ordered.Length > 0;
    }

    /// <summary>Même événement (une version complétée garde horodatage, type et carte).</summary>
    private static bool SameEvent(HostEvent a, HostEvent b) =>
        ReferenceEquals(a, b)
        || (a.Timestamp == b.Timestamp && a.Kind == b.Kind && string.Equals(a.InterfaceId, b.InterfaceId, StringComparison.OrdinalIgnoreCase));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Detach();
        _timer?.Dispose();
    }
}

/// <summary>Ligne de l'état actuel : « Passerelle  192.168.1.254 · MAC 68:A3:… (Freebox SAS) ».</summary>
/// <param name="Label">Libellé (colonne de gauche).</param>
/// <param name="Value">Valeur.</param>
/// <param name="Note">Précision grisée après la valeur ; <c>null</c> si aucune.</param>
/// <param name="IsAlert">Valeur en orange (lien coupé, carte absente, Wi-Fi déconnecté).</param>
/// <param name="Mono">Police à chasse fixe (adresses).</param>
public sealed record HostStateRow(string Label, string Value, string? Note, bool IsAlert, bool Mono = false)
{
    public bool HasNote => Note is not null;
}

/// <summary>Compteur d'erreurs de la carte depuis le début du test (orange si &gt; 0, masqué si illisible).</summary>
public sealed partial class HostCounterViewModel(string name) : ObservableObject
{
    public string Name { get; } = name;

    [ObservableProperty] public partial string Value { get; private set; } = DisplayFormat.None;
    [ObservableProperty] public partial bool IsVisible { get; private set; }
    [ObservableProperty] public partial bool IsAlert { get; private set; }

    /// <summary>Écart depuis le début ; <c>null</c> = compteur absent (masqué).</summary>
    internal void Set(long? delta)
    {
        IsVisible = delta is not null;
        IsAlert = delta is > 0;
        Value = delta is { } v ? DisplayFormat.Count(v) : DisplayFormat.None;
    }
}

/// <summary>Ligne de la liste des événements : heure, libellé (version complétée), impact.</summary>
public sealed partial class HostEventRowViewModel : ObservableObject
{
    [ObservableProperty] public partial string Time { get; private set; } = "";
    [ObservableProperty] public partial string Label { get; private set; } = "";

    /// <summary>« 3 pertes dans les 5 s » ; « — » sans impact calculé (événement antérieur au test).</summary>
    [ObservableProperty] public partial string Impact { get; private set; } = DisplayFormat.None;

    /// <summary>Au moins une perte dans la fenêtre : impact en orange.</summary>
    [ObservableProperty] public partial bool IsImpactAlert { get; private set; }

    [ObservableProperty] public partial string Tooltip { get; private set; } = "";

    /// <summary>Événement affiché (version complétée).</summary>
    public HostEvent? Event { get; private set; }

    internal void Set(HostEvent e, HostEventImpact? impact, HostOptions? options)
    {
        Event = e;
        Time = HostEventFormat.Clock(e);
        Label = HostText.Label(e);
        Impact = impact is null ? DisplayFormat.None : HostText.Impact(impact, options);
        IsImpactAlert = impact is { LossesWithin: > 0 };
        Tooltip = HostEventFormat.Detail(e, impact?.LossesWithin, options);
    }
}

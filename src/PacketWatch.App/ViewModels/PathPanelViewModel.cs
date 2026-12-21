using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PacketWatch.App.Controls;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Export;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Session;

namespace PacketWatch.App.ViewModels;

/// <summary>
/// Panneau « Chemin réseau » (§V2.2.2) à droite de la grille. Rafraîchi à chaque <see cref="IPathTracker.RoundCompleted"/>
/// (instantané fourni par l'événement, repassé sur le thread UI, coalescé) ; seuls les <see cref="DisplayedRounds"/>
/// derniers tours de chaque saut sont copiés depuis les magasins. Hors tours (découverte, pause, réseau indisponible),
/// l'instantané est relu au plus une fois par seconde.
/// </summary>
/// <remarks>
/// Lot 19 : <see cref="DisplayedRounds"/> suit la largeur du panneau (<see cref="SetAvailableRounds"/>, appelé par la vue) ;
/// au moins <c>PathOptions.DisplayedRounds</c> (30). Un changement réapplique aussitôt le dernier instantané,
/// sans attendre le tour suivant : les mini-grilles suivent le séparateur pendant le glisser.
/// </remarks>
public sealed partial class PathPanelViewModel : ObservableObject, IDisposable
{
    private const int StaleAfterMs = 1500;

    private readonly Action<Action> _postToUi;
    private readonly Timer _timer;

    private IMonitoringSession? _session;
    private IPathTracker? _tracker;
    private SessionInfo? _info;
    private PathSnapshot? _pending;
    private PathSnapshot? _last;
    private HopSample[] _buffer = [];
    private int _availableRounds;
    private long _lastApplyTick;
    private int _stalePending;
    private bool _disposed;

    private readonly PathVisibility? _visibility;

    /// <param name="postToUi">Planifie une action sur le thread UI.</param>
    /// <param name="visibility">Lot 26 : état « masqué » commun à tous les onglets de test ; <c>null</c> → propre au panneau.</param>
    public PathPanelViewModel(Action<Action> postToUi, PathVisibility? visibility = null)
    {
        _postToUi = postToUi;
        _timer = new Timer(OnTimer, null, Timeout.Infinite, Timeout.Infinite);
        _visibility = visibility;
        if (visibility is not null)
        {
            IsHidden = visibility.IsHidden;
            visibility.PropertyChanged += OnVisibilityChanged;
        }
    }

    private void OnVisibilityChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_disposed || _visibility is null || IsHidden == _visibility.IsHidden) return;
        IsHidden = _visibility.IsHidden;
        UpdateVisibility();
    }

    public ObservableCollection<HopRowViewModel> Hops { get; } = [];

    /// <summary>Relevé actif pour le test affiché (faux avec <c>--no-path</c> ou avant le premier test).</summary>
    [ObservableProperty] public partial bool IsAvailable { get; private set; }

    /// <summary>Panneau masqué par l'utilisateur (conservé d'un test à l'autre).</summary>
    [ObservableProperty] public partial bool IsHidden { get; private set; }

    /// <summary>Panneau affiché : relevé actif et non masqué.</summary>
    [ObservableProperty] public partial bool IsShown { get; private set; }

    /// <summary>Bouton « Chemin réseau » de réaffichage.</summary>
    [ObservableProperty] public partial bool CanShow { get; private set; }

    [ObservableProperty] public partial string HeaderText { get; private set; } = "";
    [ObservableProperty] public partial string? HeaderTooltip { get; private set; }

    /// <summary>Message à la place des sauts (découverte, aucun saut).</summary>
    [ObservableProperty] public partial string? EmptyText { get; private set; }

    [ObservableProperty] public partial string FindingTitle { get; private set; } = "";
    [ObservableProperty] public partial string FindingDetail { get; private set; } = "";
    [ObservableProperty] public partial bool HasFinding { get; private set; }

    /// <summary>Tours affichés par chaque mini-grille (colonne de droite = dernier tour).</summary>
    [ObservableProperty] public partial int DisplayedRounds { get; private set; } = new PathOptions().DisplayedRounds;

    /// <summary>Titre de la colonne des mini-grilles côté ancien (« −30 s » : un tour par seconde).</summary>
    [ObservableProperty] public partial string RangeText { get; private set; } = RangeLabel(new PathOptions().DisplayedRounds);

    /// <summary>Seuil d'affichage orange de la perte d'un saut.</summary>
    public double LossThresholdPercent { get; private set; } = new PathOptions().HopLossPercent;

    // ── Rattachement au test affiché (thread UI) ─────────────────────────

    /// <summary>Suit le test affiché ; <c>null</c> pour aucun test.</summary>
    public void Attach(IMonitoringSession? session)
    {
        Detach();
        _session = session;
        _tracker = session?.Path;
        _info = session?.Info;
        if (session is not null) LossThresholdPercent = session.Options.Path.HopLossPercent;

        if (_tracker is { } t && session is not null)
        {
            t.RoundCompleted += OnRoundCompleted;
            session.StateChanged += OnSessionEvent;
            session.MarkerAdded += OnSessionEvent;
            _timer.Change(1000, 1000);
        }

        Hops.Clear();
        UpdateDisplayedRounds();
        IsAvailable = _tracker is not null;
        UpdateVisibility();
        RefreshFromTracker();
    }

    private void Detach()
    {
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
        if (_tracker is { } t) t.RoundCompleted -= OnRoundCompleted;
        if (_session is { } s)
        {
            s.StateChanged -= OnSessionEvent;
            s.MarkerAdded -= OnSessionEvent;
        }

        _tracker = null;
        _session = null;
        _info = null;
        _last = null;
        Volatile.Write(ref _pending, null);
    }

    // ── Largeur du panneau (lot 19) ──────────────────────────────────────

    /// <summary>
    /// Tours que la largeur actuelle du panneau permet d'afficher (thread UI). Ramené au minimum des options ;
    /// s'il change, le dernier instantané est réappliqué immédiatement.
    /// </summary>
    public void SetAvailableRounds(int rounds)
    {
        _availableRounds = rounds;
        if (UpdateDisplayedRounds() && _last is { } last && !_disposed)
        {
            try
            {
                Apply(last);
            }
            catch (Exception ex)
            {
                Trace.TraceError("PacketWatch UI : chemin réseau : {0}", ex);
            }
        }
    }

    private bool UpdateDisplayedRounds()
    {
        var min = Math.Max(1, _session?.Options.Path.DisplayedRounds ?? new PathOptions().DisplayedRounds);
        var n = Math.Clamp(_availableRounds, min, Math.Max(min, PathPanelLayout.MaxRounds));
        if (n == DisplayedRounds) return false;
        DisplayedRounds = n;
        RangeText = RangeLabel(n);
        return true;
    }

    /// <summary>« −30 s », « −75 s » (un tour par seconde).</summary>
    internal static string RangeLabel(int rounds) => "\u2212" + rounds.ToString(DisplayFormat.Fr) + " s";

    // ── Commandes ────────────────────────────────────────────────────────

    [RelayCommand]
    private void Hide()
    {
        IsHidden = true;
        if (_visibility is not null) _visibility.IsHidden = true;
        UpdateVisibility();
    }

    [RelayCommand]
    private void Show()
    {
        IsHidden = false;
        if (_visibility is not null) _visibility.IsHidden = false;
        UpdateVisibility();
    }

    [RelayCommand(CanExecute = nameof(CanRediscover))]
    private void Rediscover()
    {
        try
        {
            _tracker?.Rediscover();
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : relance du chemin : {0}", ex);
        }

        RefreshFromTracker();
    }

    private bool CanRediscover() =>
        _tracker is not null && _session?.State is SessionState.Running or SessionState.Paused;

    private void UpdateVisibility()
    {
        IsShown = IsAvailable && !IsHidden;
        CanShow = IsAvailable && IsHidden;
    }

    // ── Événements du Core (hors thread UI) ──────────────────────────────

    private void OnRoundCompleted(object? sender, PathRoundEventArgs e)
    {
        if (Interlocked.Exchange(ref _pending, e.Snapshot) is not null) return;   // un rafraîchissement est déjà planifié
        _postToUi(() =>
        {
            var snapshot = Interlocked.Exchange(ref _pending, null);
            if (snapshot is not null && !_disposed && ReferenceEquals(sender, _tracker)) Apply(snapshot);
        });
    }

    private void OnSessionEvent(object? sender, EventArgs e) => PostStaleRefresh(sender);

    private void OnTimer(object? state)
    {
        if (Environment.TickCount64 - Volatile.Read(ref _lastApplyTick) >= StaleAfterMs) PostStaleRefresh(_session);
    }

    private void PostStaleRefresh(object? sender)
    {
        if (Interlocked.Exchange(ref _stalePending, 1) == 1) return;
        _postToUi(() =>
        {
            Volatile.Write(ref _stalePending, 0);
            if (!_disposed && sender is not null && ReferenceEquals(sender, _session)) RefreshFromTracker();
        });
    }

    // ── Rafraîchissement (thread UI) ───────────────────────────────────────

    private void RefreshFromTracker()
    {
        RediscoverCommand.NotifyCanExecuteChanged();
        if (_tracker is not { } t)
        {
            HeaderText = "";
            EmptyText = null;
            HasFinding = false;
            return;
        }

        try
        {
            Apply(t.Snapshot());
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : chemin réseau : {0}", ex);
        }
    }

    private void Apply(PathSnapshot snapshot)
    {
        Volatile.Write(ref _lastApplyTick, Environment.TickCount64);
        if (_tracker is not { } tracker) return;
        _last = snapshot;
        if (snapshot.State == PathState.Stopped) _timer.Change(Timeout.Infinite, Timeout.Infinite);   // plus rien ne bougera
        _info ??= _session?.Info;
        var info = _info;

        ApplyHeader(snapshot, info);
        ApplyFindings(snapshot);

        var hops = snapshot.Hops;
        while (Hops.Count > hops.Count) Hops.RemoveAt(Hops.Count - 1);

        var displayed = DisplayedRounds;
        var start = snapshot.Rounds - displayed;   // colonne de droite = dernier tour (« maint. »), même en début de test
        var timeoutMs = _session?.Options.Path.TimeoutMs ?? 1000;
        if (_buffer.Length < displayed) _buffer = new HopSample[displayed];
        var buffer = _buffer;

        for (var i = 0; i < hops.Count; i++)
        {
            var hop = hops[i];
            var cells = PathCells.Blank(displayed);
            if (info is not null && tracker.GetSamples(hop.Number) is { } store)
            {
                var n = store.CopyTo(Math.Max(0, start), buffer.AsSpan(0, displayed));
                cells = PathCells.Build(buffer.AsSpan(0, n), start, displayed, info, hop, timeoutMs);
            }

            if (i < Hops.Count) Hops[i].Update(hop, snapshot, cells, LossThresholdPercent);
            else
            {
                var row = new HopRowViewModel();
                row.Update(hop, snapshot, cells, LossThresholdPercent);
                Hops.Add(row);
            }
        }

        RediscoverCommand.NotifyCanExecuteChanged();
    }

    private void ApplyHeader(PathSnapshot s, SessionInfo? info)
    {
        var parts = new List<string>();
        if (s.Hops.Count > 0) parts.Add(s.Hops.Count == 1 ? "1 saut" : $"{s.Hops.Count} sauts");

        switch (s.State)
        {
            case PathState.Idle:
            case PathState.Discovering:
                parts.Add("découverte du chemin…");
                break;
            case PathState.Paused:
                parts.Add("en pause");
                break;
            case PathState.Stopped:
                parts.Add("relevé arrêté");
                break;
            case PathState.NetworkUnavailable:
                parts.Add("réseau indisponible");
                break;
        }

        if (s.StableSinceOffsetMs is { } stable && info is not null && s.Hops.Count > 0)
            parts.Add("stable depuis " + SignalGridText.Clock(SignalGridText.At(info, stable)));

        HeaderText = string.Join(" · ", parts);
        HeaderTooltip = "Un relevé par seconde : un ping par saut, TTL = numéro du saut."
            + (s.LastDiscoveryOffsetMs is { } d && info is not null
                ? Environment.NewLine + $"Dernière découverte complète : {SignalGridText.Clock(SignalGridText.At(info, d))}"
                : "")
            + Environment.NewLine + "Nouvelle découverte toutes les 30 s, à chaque changement de route et sur « Relancer ».";

        EmptyText = s.Hops.Count > 0 ? null
            : s.State switch
            {
                PathState.Idle or PathState.Discovering => "Découverte du chemin en cours…",
                PathState.NetworkUnavailable => "Réseau indisponible : le relevé reprendra au retour du réseau.",
                PathState.Paused => "Relevé en pause.",
                PathState.Stopped => "Relevé arrêté.",
                _ => "Aucun équipement du chemin ne répond pour l'instant (nouvel essai toutes les 5 s).",
            };
    }

    private void ApplyFindings(PathSnapshot s)
    {
        // Textes communs avec le rapport Excel (Core, lot 21).
        var (title, detail) = PathText.Findings(s);
        HasFinding = s.Findings.Count > 0;
        FindingTitle = title;
        FindingDetail = detail;
    }

    /// <summary>« 12 % », « 0,4 % », « 0 % ».</summary>
    internal static string LossPercent(double value) => ReportFormat.ShortPercent(value);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_visibility is not null) _visibility.PropertyChanged -= OnVisibilityChanged;
        Detach();
        _timer.Dispose();
    }
}

/// <summary>Lot 26 : état « masqué » du panneau « Chemin réseau », commun à tous les onglets de test (lancement en cours seulement).</summary>
public sealed partial class PathVisibility : ObservableObject
{
    [ObservableProperty] public partial bool IsHidden { get; set; }
}

/// <summary>Une ligne du panneau « Chemin réseau » (§V2.2.2).</summary>
public sealed partial class HopRowViewModel : ObservableObject
{
    [ObservableProperty] public partial string Number { get; private set; } = "";
    [ObservableProperty] public partial string Address { get; private set; } = "";
    [ObservableProperty] public partial bool IsMuted { get; private set; }
    [ObservableProperty] public partial string? Role { get; private set; }
    [ObservableProperty] public partial bool HasRole { get; private set; }
    [ObservableProperty] public partial bool IsAlternating { get; private set; }
    [ObservableProperty] public partial string? AlternatingTooltip { get; private set; }
    [ObservableProperty] public partial string Name { get; private set; } = "";
    [ObservableProperty] public partial bool IsDestination { get; private set; }
    [ObservableProperty] public partial PathCells Cells { get; private set; } = PathCells.Empty;
    [ObservableProperty] public partial string Average { get; private set; } = DisplayFormat.None;
    [ObservableProperty] public partial string Loss { get; private set; } = DisplayFormat.None;
    [ObservableProperty] public partial bool IsLossHigh { get; private set; }
    [ObservableProperty] public partial string Tooltip { get; private set; } = "";

    internal void Update(PathHop hop, PathSnapshot snapshot, PathCells cells, double lossThreshold)
    {
        var responder = hop.Current ?? LastResponder(hop);
        Number = hop.Number.ToString(DisplayFormat.Fr);
        IsMuted = hop.IsSilent;
        Address = hop.IsSilent && responder is null ? "Ne répond pas" : responder?.Address.ToString() ?? "Ne répond pas";
        Role = PathText.RoleName(hop);
        HasRole = Role is not null;
        IsDestination = hop.Role == HopRole.Destination;
        IsAlternating = hop.IsAlternating && !hop.IsSilent;
        AlternatingTooltip = IsAlternating ? "Répondants qui alternent (équilibrage de charge) :" + Environment.NewLine
                                             + string.Join(Environment.NewLine, hop.Responders.Select(ResponderLine))
                                           : null;

        var names = new List<string>(2);
        if (hop.IsSilent) names.Add("Aucune réponse ICMP : routeur muet, trafic transmis");
        else
        {
            if (!string.IsNullOrEmpty(responder?.HostName)) names.Add(responder.HostName);
            if (!string.IsNullOrEmpty(responder?.Vendor)) names.Add(responder.Vendor);
        }
        Name = string.Join(" · ", names);

        Cells = cells;
        var st = hop.Statistics;
        Average = hop.IsSilent && st.Received == 0 ? DisplayFormat.None : DisplayFormat.AvgRtt(st.AvgRttMs);
        Loss = hop.IsSilent ? DisplayFormat.None : PathPanelViewModel.LossPercent(hop.RecentLossPercent);
        IsLossHigh = !hop.IsSilent && hop.RecentLossPercent >= lossThreshold;
        Tooltip = BuildTooltip(hop, responder, snapshot);
    }

    private static HopResponder? LastResponder(PathHop hop)
    {
        HopResponder? best = null;
        foreach (var r in hop.Responders)
            if (best is null || r.LastRound > best.LastRound) best = r;
        return best;
    }

    private static string ResponderLine(HopResponder r) =>
        $"  {r.Address}{(string.IsNullOrEmpty(r.HostName) ? "" : " (" + r.HostName + ")")} · {DisplayFormat.Count(r.Replies)} réponse{(r.Replies > 1 ? "s" : "")}";

    private static string BuildTooltip(PathHop hop, HopResponder? responder, PathSnapshot snapshot)
    {
        var nl = Environment.NewLine;
        var sb = new StringBuilder();
        sb.Append($"Saut {hop.Number}");
        if (responder is not null) sb.Append(" · ").Append(responder.Address);
        if (!string.IsNullOrEmpty(responder?.HostName)) sb.Append(" (").Append(responder.HostName).Append(')');
        sb.Append(nl);

        if (hop.IsSilent)
        {
            sb.Append("Saut muet : ce routeur ne répond pas aux pings qui lui sont adressés mais transmet le trafic.")
              .Append(nl).Append("Ses absences de réponse ne comptent pas comme pertes.");
            if (hop.Statistics.Received > 0) sb.Append(nl);
        }

        var st = hop.Statistics;
        if (!hop.IsSilent || st.Received > 0)
        {
            sb.Append($"Envoyés {DisplayFormat.Count(st.Sent)} · réponses {DisplayFormat.Count(st.Received)} · perdus {DisplayFormat.Count(st.Lost)} ({DisplayFormat.Percent(st.LossPercent)})")
              .Append(nl)
              .Append($"Min {DisplayFormat.Rtt(st.MinRttMs)} · moy. {DisplayFormat.AvgRtt(st.AvgRttMs)} · max {DisplayFormat.Rtt(st.MaxRttMs)}")
              .Append(nl)
              .Append($"Perte sur la dernière minute : {PathPanelViewModel.LossPercent(hop.RecentLossPercent)}")
              .Append(nl)
              .Append($"Profil {hop.Profile.DisplayName} (bon < {hop.Profile.MediumFromMs} ms, mauvais ≥ {hop.Profile.BadFromMs} ms)");
        }

        if (hop.Responders.Count > 1)
        {
            sb.Append(nl).Append("Répondants :");
            foreach (var r in hop.Responders) sb.Append(nl).Append(ResponderLine(r));
        }

        if (hop.Role == HopRole.Destination && !snapshot.DestinationReached)
            sb.Append(nl).Append("La destination ne répond pas au ping.");
        return sb.ToString();
    }
}

/// <summary>
/// Mini-grille d'un saut : les <see cref="Length"/> derniers tours, alignés sur le numéro de tour commun
/// (colonne 0 = tour <see cref="StartRound"/>). Immuable : une nouvelle instance par tour.
/// </summary>
public sealed class PathCells
{
    public static PathCells Empty { get; } = new([], 0, 0, null, null, 1000);

    /// <summary>Mini-grille sans données de <paramref name="length"/> cases (saut sans magasin) : garde l'alignement.</summary>
    internal static PathCells Blank(int length) => length <= 0 ? Empty : new(new HopSample?[length], 0, length, null, null, 1000);

    private PathCells(HopSample?[] cells, int startRound, int length, SessionInfo? info, PathHop? hop, int timeoutMs)
    {
        Samples = cells;
        StartRound = startRound;
        Length = length;
        Info = info;
        Hop = hop;
        TimeoutMs = timeoutMs;
    }

    /// <summary>Une case par colonne ; <c>null</c> si le saut n'existait pas à ce tour.</summary>
    public IReadOnlyList<HopSample?> Samples { get; }
    public int StartRound { get; }
    public int Length { get; }
    internal SessionInfo? Info { get; }
    internal PathHop? Hop { get; }
    internal int TimeoutMs { get; }

    internal static PathCells Build(ReadOnlySpan<HopSample> samples, int startRound, int length,
                                    SessionInfo info, PathHop hop, int timeoutMs)
    {
        var cells = new HopSample?[length];
        foreach (var s in samples)
        {
            var c = s.Round - startRound;
            if ((uint)c < (uint)length) cells[c] = s;
        }

        return new PathCells(cells, startRound, length, info, hop, timeoutMs);
    }

    /// <summary>Infobulle d'une case : (titre, détail) ; <c>null</c> si vide.</summary>
    internal (string Title, string Detail, SignalLevel Level)? Describe(int column)
    {
        if ((uint)column >= (uint)Samples.Count || Samples[column] is not { } s || Info is null || Hop is null) return null;

        var title = $"{SignalGridText.ClockMs(SignalGridText.At(Info, s.OffsetMs))} · saut {Hop.Number}";
        string detail = s.Status switch
        {
            _ when s.Level == SignalLevel.Silent => "Pas de réponse · saut muet (non compté comme perte)",
            Core.Probing.ProbeStatus.Pending => "En attente de réponse…",
            Core.Probing.ProbeStatus.Success => (s.RttMs == 0 ? "< 1 ms" : $"{s.RttMs} ms") + " · " + SignalGridText.LevelName(s.Level),
            Core.Probing.ProbeStatus.Timeout => $"Perdu · aucune réponse sous {TimeoutMs} ms",
            Core.Probing.ProbeStatus.Unreachable => "Perdu · destination injoignable",
            Core.Probing.ProbeStatus.NetworkUnavailable => "Perdu · réseau indisponible",
            _ => "Perdu · erreur d'envoi",
        };

        if (s.ResponderIndex != HopSample.NoResponder && s.ResponderIndex < Hop.Responders.Count
            && (Hop.Responders.Count > 1 || Hop.IsAlternating))
            detail += " · " + Hop.Responders[s.ResponderIndex].Address;
        return (title, detail, s.Level);
    }
}

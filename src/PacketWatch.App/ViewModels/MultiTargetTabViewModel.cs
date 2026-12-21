using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PacketWatch.App.Diagnostics;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Export;
using PacketWatch.Core.Host;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Multi;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.App.ViewModels;

/// <summary>
/// Lot 30 (plan V3 §A2, maquette planche 2) : onglet « diagnostic multi-cibles » — barre destination + puces des couloirs,
/// bandeau verdict + chaîne Poste → Destination, tableau par couloir, couloirs en blocs de 60 tours (<c>LaneGrid</c>),
/// « Ouvrir la destination dans un onglet de test ». Mêmes règles que l'onglet de test : les événements de la session ne
/// servent que de signal, l'état est relu sur le thread UI, un seul rafraîchissement en vol (instantané du dernier tour
/// mis de côté, comme le chemin du lot 14). Lot 32 : export (fenêtre d'export de l'onglet, « Tout exporter… »).
/// </summary>
public sealed partial class MultiTargetTabViewModel : TabViewModel, IAsyncDisposable
{
    private const string None = DisplayFormat.None;
    internal const string HostNodeId = "host";

    private readonly MultiTabServices _services;
    private readonly ISignalClassifier _classifier = SignalClassifier.Instance;

    private IMultiTargetSession? _session;   // diagnostic affiché
    private IMultiTargetSession? _starting;  // diagnostic en démarrage (l'ancien reste affiché)
    private SourceInterface? _card;
    private MultiSnapshot? _roundSnapshot;   // instantané joint au dernier RoundCompleted, pas encore affiché
    private int _fullRead;                   // 1 : couloirs / état / marquages changés → relire la session
    private int _refreshPending;
    private bool _stopping;
    private bool _disposed;
    private bool _refreshingInterfaces;
    private bool _laneBusy;
    private bool _exportOpen;
    private int _exportStamp;
    private static string ExportIdleLabel => Lang.T("Exporter", "Export");

    internal MultiTargetTabViewModel(MultiTabServices services, string? destination, SourceInterface? card, int intervalMs)
    {
        _services = services;
        Intervals = services.Intervals;
        SelectedInterval = Intervals.FirstOrDefault(i => i.Milliseconds == intervalMs)
                           ?? Intervals.First(i => i.Milliseconds == ProbeOptions.DefaultIntervalMs);
        Destination = destination?.Trim() ?? "";
        SupportsInterfaceSelection = services.Interfaces.SupportsSelection;
        InterfaceListTooltip = SupportsInterfaceSelection
            ? Lang.T("Carte réseau utilisée pour ce diagnostic (modifiable diagnostic arrêté)",
                "Network card used for this diagnostic (can be changed when the diagnostic is stopped)")
            : TestTabViewModel.LinuxInterfaceTooltip;
        LoadInterfaces(SupportsInterfaceSelection ? card : null);
        IntervalTooltip = BuildIntervalTooltip();
        Dot = LocalizationZone.Pending;
        Refresh();
    }

    public override bool IsClosable => true;

    public override bool IsMulti => true;

    /// <summary>La pastille suit le verdict, pas l'indicateur de stabilité.</summary>
    protected override void OnStabilityDot(StabilityState value)
    {
    }

    /// <summary>Demande de focus sur la destination (onglet ouvert par « + »), consommée par la vue.</summary>
    public bool WantsFocus { get; internal set; }

    /// <summary>Réglages communs (ligne de commande, plateforme).</summary>
    public TestTabShared Shared => _services.Shared;

    // ── Barre ────────────────────────────────────────────────────────────

    public IReadOnlyList<IntervalOption> Intervals { get; }

    [ObservableProperty] public partial string Destination { get; set; } = "";
    [ObservableProperty] public partial IntervalOption SelectedInterval { get; set; }
    [ObservableProperty] public partial string? DestinationError { get; set; }
    [ObservableProperty] public partial string IntervalTooltip { get; set; } = "";
    [ObservableProperty] public partial bool CanEditSettings { get; set; }
    [ObservableProperty] public partial bool IsPaused { get; set; }

    /// <summary>Diagnostic en démarrage, en cours ou en pause (croix → confirmation).</summary>
    [ObservableProperty] public partial bool IsActive { get; private set; }

    public ObservableCollection<InterfaceChoice> Interfaces { get; } = [];
    [ObservableProperty] public partial InterfaceChoice? SelectedInterfaceChoice { get; set; }
    public bool SupportsInterfaceSelection { get; }
    [ObservableProperty] public partial bool CanChooseInterface { get; private set; }
    public string InterfaceListTooltip { get; }

    /// <summary>Carte imposée au prochain démarrage ; <c>null</c> = automatique.</summary>
    public SourceInterface? SourceInterface => _card;

    // ── Puces et ajout ───────────────────────────────────────────────────

    /// <summary>Couloirs du diagnostic affiché, du plus proche au plus lointain.</summary>
    public ObservableCollection<LaneChipViewModel> Chips { get; } = [];

    /// <summary>Puces affichées (diagnostic démarré) ; sinon texte « Cibles proposées au démarrage… ».</summary>
    [ObservableProperty] public partial bool HasLanes { get; private set; }

    public string BeforeStartText => MultiText.BeforeStart;

    /// <summary>Champ « + Ajouter » ouvert.</summary>
    [ObservableProperty] public partial bool IsAdding { get; set; }
    [ObservableProperty] public partial string NewLaneTarget { get; set; } = "";
    [ObservableProperty] public partial string? LaneErrorText { get; set; }

    /// <summary>« + Ajouter » actif : diagnostic en cours ou en pause, moins de 6 couloirs.</summary>
    [ObservableProperty] public partial bool CanAddLane { get; private set; }
    [ObservableProperty] public partial string AddLaneTooltip { get; private set; } = MultiText.AddTooltip;

    // ── Connexion ────────────────────────────────────────────────────────

    [ObservableProperty] public partial string TargetText { get; set; } = None;
    [ObservableProperty] public partial string SourceText { get; set; } = None;
    [ObservableProperty] public partial string InterfaceText { get; set; } = None;
    [ObservableProperty] public partial string? InterfaceTooltip { get; set; }
    [ObservableProperty] public partial string StartedText { get; set; } = None;

    // ── Bandeau verdict ──────────────────────────────────────────────────

    [ObservableProperty] public partial LocalizationZone VerdictZone { get; private set; } = LocalizationZone.Pending;
    [ObservableProperty] public partial string VerdictTitle { get; private set; } = MultiText.PendingTitle;
    [ObservableProperty] public partial string VerdictDetail { get; private set; } = "";
    [ObservableProperty] public partial MultiTone VerdictTone { get; private set; }

    /// <summary>Renvoi « voir Poste » (<see cref="LocalizationVerdict.SuggestHostCheck"/>).</summary>
    [ObservableProperty] public partial bool ShowHostLink { get; private set; }

    /// <summary>Liste des événements du poste de la fenêtre, ouverte par « voir Poste ».</summary>
    [ObservableProperty] public partial bool IsHostListOpen { get; set; }
    public ObservableCollection<string> HostEvents { get; } = [];
    public string HostLinkText => MultiText.HostLink;
    public string HostHint => MultiText.HostHint;

    /// <summary>Poste → Passerelle → Opérateur → Internet → … → Destination.</summary>
    public ObservableCollection<ChainNodeViewModel> Chain { get; } = [];

    // ── Tableau ──────────────────────────────────────────────────────────

    public ObservableCollection<LaneRowViewModel> Rows { get; } = [];

    // ── Couloirs (LaneGrid) ──────────────────────────────────────────────

    [ObservableProperty] public partial IMultiTargetSession? DisplayedSession { get; private set; }

    /// <summary>Dernier instantané affiché : chaque nouvelle valeur fait relire les tours à la grille des couloirs.</summary>
    [ObservableProperty] public partial MultiSnapshot? GridSnapshot { get; private set; }

    /// <summary>Légende « ◆ événement du poste ».</summary>
    [ObservableProperty] public partial bool IsHostMonitored { get; private set; }

    // ── Barre d'état ─────────────────────────────────────────────────────

    [ObservableProperty] public partial string StatusText { get; set; } = "";
    [ObservableProperty] public partial string? LastError { get; set; }
    [ObservableProperty] public partial string? LastErrorTooltip { get; set; }
    [ObservableProperty] public partial string? Notice { get; set; }
    [ObservableProperty] public partial string? NoticeTooltip { get; set; }

    /// <summary>Lot 32 : confirmation du dernier export (« Export enregistré : … »), si ni erreur ni avertissement.</summary>
    [ObservableProperty] public partial string? Info { get; set; }
    [ObservableProperty] public partial string? InfoTooltip { get; set; }
    [ObservableProperty] public partial string ExportLabel { get; set; } = ExportIdleLabel;

    // ── Identité ─────────────────────────────────────────────────────────

    public string TestDestination => (_starting ?? _session)?.Options.Destination.Trim() ?? Destination.Trim();

    public SourceInterface? TestCard => _starting is not null || _session is not null
        ? (_starting ?? _session)!.Options.SourceInterface
        : _card;

    /// <summary>Fermeture à confirmer : diagnostic actif, ou résultats non exportés.</summary>
    public bool NeedsCloseConfirmation => !_disposed && (IsActive || _session is { Info: not null, IsSaved: false });

    /// <summary>Lot 32 : « Exporter » de l'onglet et du bandeau de fermeture disponible (diagnostic démarré, fenêtre fournie).</summary>
    public bool CanExportNow => CanExport();

    /// <summary>Lot 32 : diagnostic démarré (« Tout exporter… » le prend en compte).</summary>
    internal bool HasExportData => !_disposed && _session?.Info is not null;

    /// <summary>Diagnostic affiché (« Tout exporter… »).</summary>
    internal IMultiTargetSession? ExportSession => _disposed ? null : _session;

    private bool CanExport() => !_disposed && !_exportOpen && _services.ShowExport is not null && _session?.Info is not null;

    /// <summary>Lot 32 : fenêtre d'export de l'onglet (format commun), <c>MarkSaved()</c> si un fichier a été enregistré.</summary>
    [RelayCommand(CanExecute = nameof(CanExport))]
    private Task ExportAsync() => ExportAndReportAsync();

    /// <summary>Export de l'onglet ; vrai si un fichier a été enregistré (bandeau de fermeture « Exporter »).</summary>
    internal async Task<bool> ExportAndReportAsync()
    {
        if (_session is not { Info: not null } s || _services.ShowExport is null || _exportOpen || _disposed) return false;

        ExportResult? result;
        _exportOpen = true;
        UpdateCommands();
        try
        {
            var report = _services.MultiReport;
            var source = report.Capture(s);
            if (source is null)
            {
                LastError = Lang.T($"{DateTime.Now:HH:mm:ss} — Export impossible : instantané du diagnostic indisponible.",
                    $"{DateTime.Now:HH:mm:ss} — Export failed: the diagnostic's data could not be read.");
                return false;
            }

            var vm = new ExportViewModel(report, source, () => report.Capture(s), _services.Shared.ExportFormat, Title);
            try
            {
                result = await _services.ShowExport(vm);
            }
            finally
            {
                _services.Shared.ExportFormat = vm.FileFormat;   // mémorisé même si la fenêtre est fermée sans exporter
                vm.Abandon();
            }
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : export multi-cibles : {0}", ex);
            LastError = Lang.T($"{DateTime.Now:HH:mm:ss} — Export impossible : erreur inattendue.",
                $"{DateTime.Now:HH:mm:ss} — Export failed: unexpected error.");
            return false;
        }
        finally
        {
            _exportOpen = false;
            UpdateCommands();
        }

        if (result is null || _disposed) return false;   // annulé
        if (!result.Success)
        {
            if (result.Detail is not null) Trace.TraceError("PacketWatch UI : export ({0}) : {1}", result.Error, result.Detail);
            LastError = $"{DateTime.Now:HH:mm:ss} — {MainWindowViewModel.ExportErrorMessage(result.Error)}";
            return false;
        }

        MarkExported(s, result);
        return true;
    }

    /// <summary>Export réussi (fenêtre ou « Tout exporter… ») : état « non exporté » levé, confirmation dans la barre d'état.</summary>
    internal void MarkExported(IMultiTargetSession s, ExportResult result)
    {
        try { s.MarkSaved(); }
        catch (Exception ex) { Trace.TraceError("PacketWatch UI : {0}", ex); }
        if (_disposed) return;
        LastError = null;
        Info = $"{DateTime.Now:HH:mm:ss} — {MainWindowViewModel.SavedMessage(result)}";
        InfoTooltip = string.Join(Environment.NewLine, result.Files);
        ExportLabel = Lang.T("Exporté", "Exported");
        var stamp = ++_exportStamp;
        _ = RestoreExportLabelAsync(stamp);
        UpdateTitle();
    }

    private async Task RestoreExportLabelAsync(int stamp)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(2.5)); }
        catch (Exception ex) { Trace.TraceError("PacketWatch UI : {0}", ex); }
        _services.PostToUi(() =>
        {
            if (stamp == _exportStamp) ExportLabel = ExportIdleLabel;
        });
    }

    // ── Liste « Interface » (mêmes règles que le lot 26) ─────────────────

    [RelayCommand]
    private void RefreshInterfaces()
    {
        if (_disposed || !CanChooseInterface) return;
        LoadInterfaces(_card);
    }

    private void LoadInterfaces(SourceInterface? keep)
    {
        _refreshingInterfaces = true;
        try
        {
            var choices = new List<InterfaceChoice> { InterfaceChoice.Automatic };
            InterfaceChoice? selected = null;
            if (SupportsInterfaceSelection)
            {
                IReadOnlyList<SourceInterface> cards;
                try { cards = _services.Interfaces.GetActive(); }
                catch (Exception ex)
                {
                    Trace.TraceError("PacketWatch UI : liste des cartes : {0}", ex);
                    cards = [];
                }

                foreach (var card in cards)
                {
                    var choice = InterfaceChoice.For(card);
                    choices.Add(choice);
                    if (keep is not null && string.Equals(card.Id, keep.Id, StringComparison.OrdinalIgnoreCase)) selected = choice;
                }

                if (keep is not null && selected is null)
                {
                    selected = InterfaceChoice.For(keep, missing: true);
                    choices.Add(selected);
                }
            }

            Interfaces.Clear();
            foreach (var c in choices) Interfaces.Add(c);
            selected ??= InterfaceChoice.Automatic;
            SelectedInterfaceChoice = selected;
            _card = selected.Card;
        }
        finally
        {
            _refreshingInterfaces = false;
        }

        OnPropertyChanged(nameof(SourceInterface));
    }

    partial void OnSelectedInterfaceChoiceChanged(InterfaceChoice? value)
    {
        if (_refreshingInterfaces || _disposed || value is null) return;
        _card = value.Card;
        OnPropertyChanged(nameof(SourceInterface));
        UpdateTitle();
    }

    partial void OnDestinationChanged(string value)
    {
        if (_session is null && _starting is null) UpdateTitle();
        OpenInTestCommand.NotifyCanExecuteChanged();
    }

    private string BuildIntervalTooltip()
    {
        var shared = _services.Shared;
        var extras = new List<string>();
        if (shared.TimeoutMs != ProbeOptions.DefaultTimeoutMs) extras.Add($"timeout {shared.TimeoutMs} ms");
        if (shared.Family == AddressFamilyPreference.IPv4Only) extras.Add(Lang.T("IPv4 forcé", "IPv4 forced"));
        if (shared.Family == AddressFamilyPreference.IPv6Only) extras.Add(Lang.T("IPv6 forcé", "IPv6 forced"));
        if (!shared.HostEnabled) extras.Add(Lang.T("relevé du poste désactivé", "computer monitoring disabled"));
        if (shared.PingDotNet) extras.Add(Lang.T("envoi .NET forcé", ".NET sending forced"));
        var text = Lang.T("Intervalle entre deux tours (un ping par cible, au même instant)",
            "Interval between two rounds (one ping per target, at the same moment)");
        return extras.Count == 0 ? text : Lang.T($"{text} · {string.Join(" · ", extras)} (ligne de commande)",
            $"{text} · {string.Join(" · ", extras)} (command line)");
    }

    // ── Commandes ────────────────────────────────────────────────────────

    private SessionState DisplayedState => _session?.State ?? SessionState.Idle;
    private bool HasActiveSession => DisplayedState is SessionState.Running or SessionState.Paused;

    private bool CanStart() => !_disposed && _starting is null && !HasActiveSession;
    private bool CanTogglePause() => !_stopping && HasActiveSession;
    private bool CanStop() => !_stopping && (_starting is not null || HasActiveSession);
    private bool CanOpenInTest() => !_disposed && TestDestination.Length > 0;

    /// <summary>« Démarrer » : un diagnostic terminé dans cet onglet est remplacé sans confirmation (comme un test).</summary>
    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        Notice = NoticeTooltip = null;
        StartRequested?.Invoke(this, EventArgs.Empty);
        await BeginStartAsync();
    }

    /// <summary>Démarrage demandé par l'utilisateur : la fenêtre efface les avertissements de lancement.</summary>
    internal event EventHandler? StartRequested;

    /// <summary>Démarrage sans effacer les avertissements.</summary>
    internal Task StartNowAsync() => BeginStartAsync();

    [RelayCommand(CanExecute = nameof(CanTogglePause))]
    private void TogglePause()
    {
        if (_session is not { } s) return;
        try
        {
            if (s.State == SessionState.Running) s.Pause();
            else if (s.State == SessionState.Paused) s.Resume();
        }
        catch (Exception ex)
        {
            ReportUnexpected(ex);
        }
        Refresh();
    }

    [RelayCommand(CanExecute = nameof(CanStop))]
    private async Task StopAsync()
    {
        if (_starting is { } starting)
        {
            try { await starting.StopAsync(); }
            catch (Exception ex) { ReportUnexpected(ex); }
            return;
        }
        if (_session is not { } s) return;

        _stopping = true;
        Refresh();
        try { await s.StopAsync(); }
        catch (Exception ex) { ReportUnexpected(ex); }
        finally
        {
            _stopping = false;
            Refresh();
        }
    }

    /// <summary>« Ouvrir la destination dans un onglet de test » : même carte ; bascule si un onglet identique existe.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenInTest))]
    private async Task OpenInTestAsync()
    {
        try
        {
            await _services.OpenTest(TestDestination, TestCard);
        }
        catch (Exception ex)
        {
            ReportUnexpected(ex);
        }
    }

    private async Task BeginStartAsync()
    {
        if (!CanStart()) return;
        DestinationError = null;
        LastError = null;
        LaneErrorText = null;

        var shared = _services.Shared;
        shared.NoteInterval(SelectedInterval.Milliseconds);
        IMultiTargetSession session;
        try
        {
            session = _services.Factory.Create(new MultiTargetOptions(Destination ?? "")
            {
                Probe = new ProbeOptions { IntervalMs = SelectedInterval.Milliseconds, TimeoutMs = shared.TimeoutMs },
                Family = shared.Family,
                SourceInterface = _card,
                Host = new HostOptions { Enabled = shared.HostEnabled },
            });
        }
        catch (Exception ex)
        {
            ReportUnexpected(ex);
            return;
        }

        _starting = session;
        Refresh();

        StartError error;
        try
        {
            error = await session.StartAsync();
        }
        catch (Exception ex)
        {
            ReportUnexpected(ex);
            error = StartError.InvalidState;
        }
        finally
        {
            _starting = null;
        }

        if (_disposed || error != StartError.None)
        {
            await DisposeQuietlyAsync(session);
            if (!_disposed)
            {
                DestinationError = StartErrorText.Message(error, session.Options.SourceInterface?.Name, shared.Family,
                                                          SelectedInterval.ToString(), shared.TimeoutMs);
                Refresh();
            }
            return;
        }

        var previous = _session;
        Detach(previous);
        _session = session;
        DisplayedSession = session;
        Volatile.Write(ref _roundSnapshot, null);
        Attach(session);
        IsAdding = false;
        NewLaneTarget = "";
        IsHostListOpen = false;
        Refresh();
        await DisposeQuietlyAsync(previous);
    }

    // ── Ajout / retrait de couloirs ──────────────────────────────────────

    [RelayCommand]
    private void BeginAdd()
    {
        if (!CanAddLane) return;
        LaneErrorText = null;
        IsAdding = true;
    }

    [RelayCommand]
    private void CancelAdd()
    {
        IsAdding = false;
        NewLaneTarget = "";
        LaneErrorText = null;
    }

    /// <summary>« Ajouter » : IP ou FQDN ; message propre pour chaque refus, champ conservé pour corriger.</summary>
    [RelayCommand]
    private async Task AddLaneAsync()
    {
        if (_session is not { } s || _laneBusy || _disposed) return;
        _laneBusy = true;
        LaneErrorText = null;
        Core.Multi.LaneError error;
        try
        {
            error = await s.AddLaneAsync(NewLaneTarget?.Trim() ?? "");
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : ajout d'une cible : {0}", ex);
            error = Core.Multi.LaneError.InvalidState;
        }
        finally
        {
            _laneBusy = false;
        }

        if (_disposed || !ReferenceEquals(s, _session)) return;
        if (error == Core.Multi.LaneError.None)
        {
            IsAdding = false;
            NewLaneTarget = "";
        }
        else
        {
            LaneErrorText = MultiText.LaneErrorMessage(error);
        }
        RequestFullRead();
        Refresh();
    }

    /// <summary>« × » d'une puce (toute cible sauf la destination).</summary>
    [RelayCommand]
    private void RemoveLane(LaneChipViewModel? chip)
    {
        if (chip is null || _session is not { } s || _disposed) return;
        Core.Multi.LaneError error;
        try
        {
            error = s.RemoveLane(chip.Id);
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : retrait d'une cible : {0}", ex);
            error = Core.Multi.LaneError.InvalidState;
        }

        LaneErrorText = MultiText.LaneErrorMessage(error);
        RequestFullRead();
        Refresh();
    }

    [RelayCommand]
    private void ToggleHostList() => IsHostListOpen = !IsHostListOpen && ShowHostLink;

    // ── Événements du Core (hors thread UI) ──────────────────────────────

    private void Attach(IMultiTargetSession s)
    {
        s.RoundCompleted += OnRoundCompleted;
        s.StateChanged += OnSessionSignal;
        s.MarkerAdded += OnSessionSignal;
        s.LanesChanged += OnSessionSignal;
    }

    private void Detach(IMultiTargetSession? s)
    {
        if (s is null) return;
        s.RoundCompleted -= OnRoundCompleted;
        s.StateChanged -= OnSessionSignal;
        s.MarkerAdded -= OnSessionSignal;
        s.LanesChanged -= OnSessionSignal;
    }

    private void OnRoundCompleted(object? sender, MultiRoundEventArgs e)
    {
        Volatile.Write(ref _roundSnapshot, e.Snapshot);   // le dernier tour l'emporte
        Schedule(sender);
    }

    private void OnSessionSignal(object? sender, EventArgs e)
    {
        RequestFullRead();
        Schedule(sender);
    }

    private void RequestFullRead() => Volatile.Write(ref _fullRead, 1);

    /// <summary>Un seul rafraîchissement en vol, quel que soit le nombre d'événements reçus entre-temps.</summary>
    private void Schedule(object? sender)
    {
        if (Interlocked.Exchange(ref _refreshPending, 1) == 1) return;
        try
        {
            _services.PostToUi(() =>
            {
                Volatile.Write(ref _refreshPending, 0);
                if (!_disposed && ReferenceEquals(sender, _session)) Refresh();
            });
        }
        catch (Exception ex)
        {
            Volatile.Write(ref _refreshPending, 0);
            Trace.TraceError("PacketWatch UI : multi-cibles : {0}", ex);
        }
    }

    // ── Rafraîchissement (thread UI) ─────────────────────────────────────

    private void Refresh()
    {
        try
        {
            RefreshCore();
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : multi-cibles (affichage) : {0}", ex);
            LastError = Lang.T($"{DateTime.Now:HH:mm:ss} — Erreur inattendue d'affichage, le diagnostic continue.",
                $"{DateTime.Now:HH:mm:ss} — Unexpected display error, the diagnostic keeps running.");
        }
    }

    private void RefreshCore()
    {
        var s = _session;
        var state = DisplayedState;
        IsPaused = state == SessionState.Paused;
        CanEditSettings = !_disposed && _starting is null && !HasActiveSession;
        CanChooseInterface = CanEditSettings && SupportsInterfaceSelection;
        StatusText = _starting is not null ? Lang.T("Résolution des cibles…", "Resolving the targets…")
            : _stopping ? Lang.T("Arrêt en cours…", "Stopping…")
            : state switch
            {
                SessionState.Running => Lang.T("Diagnostic en cours", "Diagnostic running"),
                SessionState.Paused => Lang.T("En pause", "Paused"),
                SessionState.Stopped => Lang.T("Diagnostic terminé", "Diagnostic finished"),
                _ => Lang.T("Prêt", "Ready"),
            };

        ApplyInfo(s?.Info);
        var snapshot = s?.Info is null ? null : ReadSnapshot(s);
        IsHostMonitored = s?.Host is not null;
        ApplyLanes(s, snapshot);
        ApplyVerdict(s, snapshot);
        IsActive = _starting is not null || HasActiveSession;
        UpdateAddState(snapshot);
        UpdateTitle();
        UpdateCommands();
        GridSnapshot = snapshot;
    }

    /// <summary>Instantané du dernier tour s'il est le plus récent signal ; sinon relu (couloir ajouté, pause…).</summary>
    private MultiSnapshot ReadSnapshot(IMultiTargetSession s)
    {
        var round = Interlocked.Exchange(ref _roundSnapshot, null);
        if (Interlocked.Exchange(ref _fullRead, 0) == 1 || round is null) return s.Snapshot;
        return round;
    }

    private void ApplyInfo(SessionInfo? info)
    {
        if (info is null)
        {
            TargetText = SourceText = InterfaceText = StartedText = None;
            InterfaceTooltip = null;
            return;
        }

        TargetText = info.TargetAddress.ToString();
        StartedText = DisplayFormat.StartedAt(info);
        if (info.Route is { } route)
        {
            SourceText = route.SourceAddress.ToString();
            InterfaceText = DisplayFormat.InterfaceLabel(route);
            InterfaceTooltip = route.InterfaceDescription;
        }
        else
        {
            SourceText = Lang.T("Réseau indisponible", "Network unavailable");
            InterfaceText = None;
            InterfaceTooltip = null;
        }
    }

    private void ApplyLanes(IMultiTargetSession? s, MultiSnapshot? snapshot)
    {
        if (s is null || snapshot is null)
        {
            HasLanes = false;
            Chips.Clear();
            Rows.Clear();
            return;
        }

        HasLanes = true;
        var lanes = snapshot.Lanes;
        Sync(Chips, lanes.Select(l => l.Lane.Id).ToArray(), id => new LaneChipViewModel(id));
        Sync(Rows, lanes.Select(l => l.Lane.Id).ToArray(), id => new LaneRowViewModel(id));
        var options = s.Options;
        for (var i = 0; i < lanes.Count; i++)
        {
            var lane = lanes[i];
            var chip = Chips[i];
            chip.Label = lane.Lane.Label;
            chip.AddressText = MultiText.Address(lane.Address);
            chip.IsUnresolved = lane.Address is null;
            chip.CanRemove = lane.Lane.Role != LaneRole.Destination;
            chip.Tooltip = lane.Address is null ? MultiText.UnresolvedTooltip
                : lane.Lane.Role == LaneRole.Destination ? MultiText.DestinationChipTooltip
                : $"{lane.Lane.Label} · {lane.Lane.Target}";

            ApplyRow(Rows[i], lane, options);
        }
    }

    private void ApplyRow(LaneRowViewModel row, LaneSnapshot lane, MultiTargetOptions options)
    {
        var st = lane.Statistics;
        var profile = lane.Address is null ? ThresholdProfile.Internet : _classifier.SelectProfile(lane.Address);
        row.Label = lane.Lane.Label;
        row.AddressText = MultiText.Address(lane.Address);
        row.IsUnresolved = lane.Address is null;
        var measured = lane.Address is not null && st.Sent > 0;
        row.SentText = lane.Address is null ? None : DisplayFormat.Count(st.Sent);
        row.LossText = measured && st.Completed > 0 ? DisplayFormat.Percent(st.LossPercent) : None;
        row.LossWarn = measured && st.Completed > 0 && st.LossPercent >= options.LaneLossPercent;
        row.WindowLossText = measured ? DisplayFormat.Percent(lane.WindowLossPercent) : None;
        row.WindowLossWarn = measured && lane.WindowLossPercent >= options.LaneLossPercent;
        row.AvgText = DisplayFormat.AvgRtt(st.AvgRttMs);
        row.AvgWarn = st.AvgRttMs is { } avg && avg >= profile.MediumFromMs;
        row.MaxText = DisplayFormat.Rtt(st.MaxRttMs);
        row.MaxWarn = st.MaxRttMs is { } max && max >= profile.BadFromMs;
        row.JitterText = DisplayFormat.Jitter(st.JitterMs);
        row.SimultaneousText = lane.Lane.Role == LaneRole.Destination
            ? None
            : MultiText.Simultaneous(lane.SimultaneousPercent, lane.SimultaneousPercentTotal);
        row.SimultaneousWarn = lane.Lane.Role != LaneRole.Destination
                               && lane.SimultaneousPercent is { } p && p >= options.SimultaneousPercent;
    }

    private void ApplyVerdict(IMultiTargetSession? s, MultiSnapshot? snapshot)
    {
        if (s is null || snapshot is null)
        {
            VerdictZone = LocalizationZone.Pending;
            VerdictTitle = MultiText.PendingTitle;
            VerdictDetail = _starting is not null ? Lang.T("Construction des cibles (passerelle, opérateur, Internet)…",
                "Building the targets (gateway, provider, Internet)…") : MultiText.BeforeStartVerdict;
            VerdictTone = MultiTone.Neutral;
            ShowHostLink = false;
            IsHostListOpen = false;
            HostEvents.Clear();
            Chain.Clear();
            Dot = LocalizationZone.Pending;
            HasState = _starting is not null;
            return;
        }

        var verdict = snapshot.Verdict;
        VerdictZone = verdict.Zone;
        VerdictTitle = MultiText.VerdictTitle(verdict.Zone);
        VerdictDetail = MultiText.VerdictDetail(snapshot, s.Options);
        VerdictTone = MultiText.VerdictTone(verdict.Zone);
        Dot = verdict.Zone;
        HasState = true;

        ShowHostLink = verdict.SuggestHostCheck;
        if (!ShowHostLink) IsHostListOpen = false;
        ApplyHostEvents(s);
        ApplyChain(s, snapshot);
    }

    private void ApplyHostEvents(IMultiTargetSession s)
    {
        if (!ShowHostLink)
        {
            if (HostEvents.Count > 0) HostEvents.Clear();
            return;
        }

        IReadOnlyList<HostEvent> events;
        try
        {
            events = s.Host?.GetEvents(DateTimeOffset.Now - s.Options.VerdictWindow) ?? [];
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : événements du poste : {0}", ex);
            events = [];
        }

        var lines = events.Select(e => $"{HostEventFormat.Clock(e)} · {HostText.Label(e)}").ToArray();
        if (lines.SequenceEqual(HostEvents)) return;
        HostEvents.Clear();
        foreach (var l in lines) HostEvents.Add(l);
    }

    private void ApplyChain(IMultiTargetSession s, MultiSnapshot snapshot)
    {
        var lanes = snapshot.Lanes;
        var verdict = snapshot.Verdict;
        var ids = new string[lanes.Count + 1];
        ids[0] = HostNodeId;
        for (var i = 0; i < lanes.Count; i++) ids[i + 1] = lanes[i].Lane.Id;
        Sync(Chain, ids, id => new ChainNodeViewModel(id));

        var causeIndex = -1;
        for (var i = 0; i < lanes.Count; i++)
        {
            var l = lanes[i].Lane;
            if ((verdict.FirstLossyLaneId is { } id && l.Id == id)
                || (verdict.Zone == LocalizationZone.DestinationSide && l.Role == LaneRole.Destination))
            {
                causeIndex = i + 1;
                break;
            }
        }

        var pending = verdict.Zone == LocalizationZone.Pending;
        var host = Chain[0];
        host.Label = Lang.T("Ce poste", "This computer");
        host.Value = s.Info?.Route?.SourceAddress.ToString() ?? None;
        host.Tone = pending ? MultiTone.Neutral : MultiTone.Ok;
        host.IsCause = false;
        host.HasLink = false;
        host.Tooltip = s.Info?.Route is { } route ? DisplayFormat.InterfaceLabel(route) : Lang.T("Réseau indisponible",
            "Network unavailable");

        for (var i = 0; i < lanes.Count; i++)
        {
            var lane = lanes[i];
            var node = Chain[i + 1];
            var index = i + 1;
            node.Label = MultiText.NodeLabel(lane.Lane);
            node.Value = lane.Address is null ? Lang.T("non résolue", "unresolved")
                : lane.Statistics.Sent == 0 ? None
                : ReportFormatPercent(lane.WindowLossPercent);
            node.Tone = pending || lane.Address is null ? MultiTone.Neutral
                : lane.WindowLossPercent >= s.Options.LaneLossPercent ? MultiTone.Warn
                : MultiTone.Ok;
            node.IsCause = index == causeIndex;
            node.HasLink = true;
            node.LinkTone = pending ? MultiTone.Neutral
                : causeIndex < 0 ? MultiTone.Ok
                : index < causeIndex ? MultiTone.Ok
                : index == causeIndex ? MultiTone.Warn
                : MultiTone.Neutral;
            node.Tooltip = Lang.T($"{lane.Lane.Label} · {MultiText.Address(lane.Address)} · pertes sur {MultiText.WindowLabel(s.Options.VerdictWindow)}",
                $"{lane.Lane.Label} · {MultiText.Address(lane.Address)} · losses over {MultiText.WindowLabel(s.Options.VerdictWindow)}");
        }
    }

    private static string ReportFormatPercent(double value) => Core.Export.ReportFormat.ShortPercent(value);

    /// <summary>Met la collection à l'image des identifiants (objets conservés par identifiant, ordre suivi).</summary>
    private static void Sync<T>(ObservableCollection<T> items, IReadOnlyList<string> ids, Func<string, T> create) where T : class
    {
        static string IdOf(T item) => item switch
        {
            LaneChipViewModel c => c.Id,
            LaneRowViewModel r => r.Id,
            ChainNodeViewModel n => n.Id,
            _ => "",
        };

        if (items.Count == ids.Count && items.Select(IdOf).SequenceEqual(ids)) return;
        var existing = items.ToDictionary(IdOf);
        items.Clear();
        foreach (var id in ids) items.Add(existing.TryGetValue(id, out var item) ? item : create(id));
    }

    private void UpdateAddState(MultiSnapshot? snapshot)
    {
        var count = snapshot?.Lanes.Count ?? 0;
        var running = HasActiveSession && !_stopping;
        CanAddLane = !_disposed && running && count < MultiTargetOptions.MaxLanes;
        AddLaneTooltip = running && count >= MultiTargetOptions.MaxLanes ? MultiText.AddLimitTooltip : MultiText.AddTooltip;
        if (!CanAddLane && IsAdding && !running) IsAdding = false;
    }

    /// <summary>Titre « destination · carte » (« Automatique » sans carte) et infobulle de l'onglet.</summary>
    private void UpdateTitle()
    {
        var destination = TestDestination;
        var card = TestCard?.Name ?? TestTabViewModel.AutomaticName;
        Title = $"{(destination.Length == 0 ? MultiText.NewTitle : destination)} · {card}";
        var label = _starting is not null ? Lang.T("résolution…", "resolving…")
            : _stopping ? Lang.T("arrêt…", "stopping…")
            : _session?.Info is null ? Lang.T("prêt", "ready")
            : DisplayedState switch
            {
                SessionState.Running => Lang.T("en cours", "running"),
                SessionState.Paused => Lang.T("en pause", "paused"),
                _ => _session.IsSaved ? Lang.T("terminé", "finished") : Lang.T("terminé, non exporté", "finished, not exported"),
            };
        TabTooltip = Lang.T($"Multi-cibles {Title} — {label}",
            $"Multi-target {Title} — {label}") + (_session?.Info is null ? "" : $" · {VerdictTitle}");
    }

    private void UpdateCommands()
    {
        StartCommand.NotifyCanExecuteChanged();
        TogglePauseCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        OpenInTestCommand.NotifyCanExecuteChanged();
        ExportCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanExportNow));
    }

    partial void OnLastErrorChanged(string? value) =>
        LastErrorTooltip = value is null ? null
            : FileLog.IsEnabled ? $"{value}\n\nDétails techniques dans le journal :\n{FileLog.CurrentFile}"
            : value;

    /// <summary>Exception interceptée par le filet de sécurité du thread UI : message court.</summary>
    internal void ReportUnhandledError()
    {
        if (_disposed) return;
        LastError = Lang.T($"{DateTime.Now:HH:mm:ss} — Erreur inattendue, l'application continue.",
            $"{DateTime.Now:HH:mm:ss} — Unexpected error, the application keeps running.");
    }

    private void ReportUnexpected(Exception ex)
    {
        Trace.TraceError("PacketWatch UI : multi-cibles : {0}", ex);
        LastError = Lang.T($"{DateTime.Now:HH:mm:ss} — Erreur inattendue, le diagnostic peut être relancé.",
            $"{DateTime.Now:HH:mm:ss} — Unexpected error, the diagnostic can be restarted.");
    }

    private static async Task DisposeQuietlyAsync(IMultiTargetSession? s)
    {
        if (s is null) return;
        try { await s.DisposeAsync(); }
        catch (Exception ex) { Trace.TraceError("PacketWatch UI : {0}", ex); }
    }

    /// <summary>Fermeture de l'onglet ou de la fenêtre : arrêt propre des pings. Idempotent.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        UpdateCommands();
        IsActive = false;

        var starting = _starting;
        if (starting is not null)
        {
            try { await starting.StopAsync(); } catch (Exception ex) { Trace.TraceError("PacketWatch UI : {0}", ex); }
            await DisposeQuietlyAsync(starting);
        }

        var session = _session;
        _session = null;
        Detach(session);
        if (session is not null)
        {
            try { await session.StopAsync(); } catch (Exception ex) { Trace.TraceError("PacketWatch UI : {0}", ex); }
        }
        await DisposeQuietlyAsync(session);
    }
}

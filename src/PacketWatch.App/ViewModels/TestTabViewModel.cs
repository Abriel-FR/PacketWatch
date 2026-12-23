using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PacketWatch.App.Diagnostics;
using PacketWatch.App.Settings;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Export;
using PacketWatch.Core.Host;
using PacketWatch.Core.Localization;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Saving;
using PacketWatch.Core.Service;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.App.ViewModels;

/// <summary>
/// Lot 26 (plan V3 §A1) : un onglet de test — destination, intervalle, carte, session, grille, statistiques, chemin,
/// indicateur, export et état « non exporté ». Reprend tel quel le comportement de l'ancien onglet « Test » de
/// <see cref="MainWindowViewModel"/> (§6.1, §6.3) ; seule la confirmation « Effacer et démarrer » disparaît
/// (un nouveau test s'ouvre dans un nouvel onglet). Les événements de la session ne servent que de signal :
/// l'état est relu sur le thread UI, une seule fois par lot d'événements (rafraîchissement coalescé).
/// </summary>
public sealed partial class TestTabViewModel : TabViewModel, IAsyncDisposable
{
    private const string None = DisplayFormat.None;
    private const int RecapIntervalMs = 1000;
    private static string ExportIdleLabel => Lang.T("Exporter les données", "Export data");
    internal static string NewTestTitle => Lang.T("Nouveau test", "New test");
    internal static string AutomaticName => Lang.T("Automatique", "Automatic");
    internal static string LinuxInterfaceTooltip => Lang.T("Choix de la carte non disponible sous Linux",
        "Choosing the network card is not available on Linux");
    private static readonly TimeSpan ExportFeedbackDuration = TimeSpan.FromSeconds(2.5);

    private readonly TestTabServices _services;
    private readonly ISignalClassifier _classifier = SignalClassifier.Instance;
    private readonly StabilityThresholds _thresholds = StabilityThresholds.Default;

    private IMonitoringSession? _session;   // test affiché
    private IMonitoringSession? _starting;  // test en cours de démarrage (l'ancien reste affiché)
    private SourceInterface? _card;         // carte choisie ; null = automatique (route)
    private bool _stopping;
    private bool _disposed;
    private bool _refreshingInterfaces;
    private int _refreshPending;
    private string? _askedDestination;      // saisie du test affiché, port compris (« Derniers tests »)
    private int _exportStamp;
    private double _recentLossPercent;      // perte de la destination sur la fenêtre de l'indicateur
    private long _recapTick = -RecapIntervalMs;
    private bool _exportOpen;
    private bool _saving;

    internal TestTabViewModel(TestTabServices services, string? destination, SourceInterface? card, int intervalMs)
    {
        _services = services;
        Intervals = services.Intervals;
        SelectedInterval = Intervals.FirstOrDefault(i => i.Milliseconds == intervalMs)
                           ?? Intervals.First(i => i.Milliseconds == ProbeOptions.DefaultIntervalMs);
        Destination = destination?.Trim() ?? "";
        Path = new PathPanelViewModel(services.PostToUi);
        Path.SnapshotChanged += OnPathChanged;
        Host = new HostPanelViewModel(services.PostToUi, services.Shared.HostRefreshInterval, services.Shared.IsWindows);
        Host.CorrelationChanged += OnCorrelationChanged;
        Service = new ServiceLineViewModel(services.ServiceTester, services.RouteTracer, services.RouterReplies, services.PostToUi, RetestServiceAsync);
        Service.RouteChanged += OnServiceRouteChanged;
        Path.Service = Service;
        IsPathEnabled = services.Shared.PathEnabled;
        SupportsInterfaceSelection = services.Interfaces.SupportsSelection;
        InterfaceListTooltip = SupportsInterfaceSelection
            ? Lang.T("Carte réseau utilisée pour ce test (modifiable test arrêté)",
                "Network card used for this test (can be changed when the test is stopped)")
            : LinuxInterfaceTooltip;
        LoadInterfaces(SupportsInterfaceSelection ? card : null);
        IntervalTooltip = BuildIntervalTooltip();
        Refresh();
    }

    /// <summary>Réglages communs à tous les onglets (largeur du panneau chemin, format d'export…).</summary>
    public TestTabShared Shared => _services.Shared;

    public override bool IsClosable => true;

    /// <summary>Demande de focus sur la destination (onglet ouvert par « + »), consommée par la vue.</summary>
    public bool WantsFocus { get; internal set; }

    /// <summary>Démarrage demandé par l'utilisateur (« Démarrer ») : la fenêtre efface les avertissements de lancement.</summary>
    internal event EventHandler? StartRequested;

    // ── Barre de contrôle ────────────────────────────────────────────────

    public IReadOnlyList<IntervalOption> Intervals { get; }

    [ObservableProperty] public partial string Destination { get; set; } = "";
    [ObservableProperty] public partial IntervalOption SelectedInterval { get; set; }
    [ObservableProperty] public partial string? DestinationError { get; set; }
    [ObservableProperty] public partial string IntervalTooltip { get; set; } = "";

    /// <summary>Destination, intervalle et carte modifiables : aucun test actif ni en démarrage.</summary>
    [ObservableProperty] public partial bool CanEditSettings { get; set; }
    [ObservableProperty] public partial bool IsPaused { get; set; }

    /// <summary>Test en démarrage, en cours ou en pause (croix → confirmation).</summary>
    [ObservableProperty] public partial bool IsActive { get; private set; }

    // ── Liste « Interface » (plan V3 §A1) ─────────────────────────────────

    /// <summary>« Automatique (route) » puis les cartes actives (<see cref="IInterfaceCatalog"/>).</summary>
    public ObservableCollection<InterfaceChoice> Interfaces { get; } = [];

    [ObservableProperty] public partial InterfaceChoice? SelectedInterfaceChoice { get; set; }

    /// <summary>Faux sous Linux : liste grisée.</summary>
    public bool SupportsInterfaceSelection { get; }

    /// <summary>Liste modifiable : plateforme compatible et test arrêté.</summary>
    [ObservableProperty] public partial bool CanChooseInterface { get; private set; }

    public string InterfaceListTooltip { get; }

    /// <summary>Carte imposée au prochain démarrage ; <c>null</c> = automatique.</summary>
    public SourceInterface? SourceInterface => _card;

    // ── Informations de connexion ───────────────────────────────────────

    [ObservableProperty] public partial string TargetText { get; set; } = None;
    [ObservableProperty] public partial string SourceText { get; set; } = None;
    [ObservableProperty] public partial string InterfaceText { get; set; } = None;
    [ObservableProperty] public partial string? InterfaceTooltip { get; set; }
    [ObservableProperty] public partial string StartedText { get; set; } = None;

    /// <summary>Sprint 4 : ligne « Service » (DNS, ping, port, HTTPS) au-dessus de la grille.</summary>
    public ServiceLineViewModel Service { get; }

    // ── Légende ──────────────────────────────────────────────────────────

    [ObservableProperty] public partial string ProfileText { get; set; } = "";
    [ObservableProperty] public partial string GoodText { get; set; } = Lang.T("bon", "good");
    [ObservableProperty] public partial string MediumText { get; set; } = Lang.T("moyen", "fair");
    [ObservableProperty] public partial string BadText { get; set; } = Lang.T("mauvais", "poor");

    // ── Statistiques ─────────────────────────────────────────────────────

    [ObservableProperty] public partial string SentText { get; set; } = None;
    [ObservableProperty] public partial string ReceivedText { get; set; } = None;
    [ObservableProperty] public partial string LostText { get; set; } = None;

    /// <summary>« 5 sur 1 520 » : pings perdus sur pings envoyés.</summary>
    [ObservableProperty] public partial string LostOfSentText { get; private set; } = None;

    [ObservableProperty] public partial bool HasLosses { get; private set; }
    [ObservableProperty] public partial string LossPercentText { get; set; } = None;
    [ObservableProperty] public partial string MinText { get; set; } = None;
    [ObservableProperty] public partial string AvgText { get; set; } = None;
    [ObservableProperty] public partial string MaxText { get; set; } = None;
    [ObservableProperty] public partial string WorstStreakText { get; set; } = None;

    /// <summary>Lot 28 : « 2,4 ms » ; « — » avant deux réponses.</summary>
    [ObservableProperty] public partial string JitterText { get; set; } = None;

    // ── Barre d'état ─────────────────────────────────────────────────────

    [ObservableProperty] public partial string StabilityText { get; set; } = "";

    /// <summary>Précision chiffrée sous le titre (« 2 pertes sur 1 min. ») ; vide si rien à préciser.</summary>
    [ObservableProperty] public partial string StabilityDetail { get; set; } = "";

    /// <summary>Infobulle du voyant : chiffres de la fenêtre glissante et règles (§6.5).</summary>
    [ObservableProperty] public partial string? StabilityTooltip { get; set; }

    [ObservableProperty] public partial string StatusText { get; set; } = "";

    /// <summary>Grand titre du test : l'indicateur, ou l'état (« Prêt », « Résolution… ») tant qu'il n'y a rien à juger.</summary>
    [ObservableProperty] public partial string DiagnosisText { get; private set; } = "";

    /// <summary>« Test en cours, démarré le 22/12/2026 14:02:00 » ; vide sans test.</summary>
    [ObservableProperty] public partial string ProgressText { get; private set; } = "";
    [ObservableProperty] public partial string? LastError { get; set; }

    /// <summary>Infobulle de la dernière erreur : le message, plus l'emplacement du journal technique (§7).</summary>
    [ObservableProperty] public partial string? LastErrorTooltip { get; set; }

    /// <summary>Avertissement propre à l'onglet (carte introuvable…) : affiché sans bloquer, effacé au prochain démarrage manuel.</summary>
    [ObservableProperty] public partial string? Notice { get; set; }
    [ObservableProperty] public partial string? NoticeTooltip { get; set; }

    /// <summary>Confirmation du dernier export (« Export enregistré : … ») ; affichée sans erreur ni avertissement.</summary>
    [ObservableProperty] public partial string? Info { get; set; }
    [ObservableProperty] public partial string? InfoTooltip { get; set; }

    [ObservableProperty] public partial string ExportLabel { get; set; } = ExportIdleLabel;

    // ── Grille de signal (lot 7) et chemin réseau (lot 14) ───────────────

    /// <summary>Test affiché par <c>SignalGrid</c> ; suit <c>_session</c>.</summary>
    [ObservableProperty] public partial IMonitoringSession? DisplayedSession { get; private set; }

    /// <summary>Vue de la grille : « Tous les points » (vrai) ou « Destination » ; propre à l'onglet.</summary>
    [ObservableProperty] public partial bool ShowPoints { get; private set; }

    [RelayCommand]
    private void ViewDestination() => ShowPoints = false;

    [RelayCommand]
    private void ViewPoints() => ShowPoints = true;

    /// <summary>Au moins un autre point est interrogé : le choix de la vue est proposé.</summary>
    [ObservableProperty] public partial bool HasPoints { get; private set; }

    /// <summary>Détail « Chemin réseau » du panneau de droite.</summary>
    public PathPanelViewModel Path { get; }

    /// <summary>Lot 28 : détail « Ce poste » du panneau de droite.</summary>
    public HostPanelViewModel Host { get; }

    /// <summary>Panneau de droite : récapitulatif, ou détail ouvert par un clic sur la route.</summary>
    public SidePanelViewModel Side { get; } = new();

    /// <summary>Route horizontale, de ce poste à la destination.</summary>
    public RouteViewModel Route { get; } = new();

    /// <summary>« Ce qui s'est passé » et « Synthèse ».</summary>
    public RecapViewModel Recap { get; } = new();

    /// <summary>Légende « · saut muet (chemin) » : relevé du chemin actif pour ce lancement.</summary>
    [ObservableProperty] public partial bool IsPathEnabled { get; private set; }

    // ── Identité de l'onglet ─────────────────────────────────────────────

    /// <summary>Destination du test affiché (ou saisie si aucun test).</summary>
    public string TestDestination => (_starting ?? _session)?.Options.Destination.Trim() ?? Destination.Trim();

    /// <summary>Carte du test affiché (ou choisie si aucun test) ; <c>null</c> = automatique.</summary>
    public SourceInterface? TestCard => _starting is not null || _session is not null
        ? (_starting ?? _session)!.Options.SourceInterface
        : _card;

    /// <summary>Même destination (sans casse) et même carte (Id ; automatique = automatique) : « Tester » bascule sur cet onglet. Un test rouvert ne mesure plus rien : jamais.</summary>
    public bool Matches(string destination, SourceInterface? card) =>
        !IsReopened && string.Equals(TestDestination, destination.Trim(), StringComparison.OrdinalIgnoreCase)
        && string.Equals(TestCard?.Id, card?.Id, StringComparison.OrdinalIgnoreCase);

    /// <summary>L'onglet affiche un test relu d'un fichier : lecture seule, il ne peut ni être relancé ni modifié.</summary>
    public bool IsReopened => _session is SavedSession;

    /// <summary>Fermeture à confirmer : test en cours (ou en démarrage), ou résultats ni enregistrés ni exportés.</summary>
    public bool NeedsCloseConfirmation => !_disposed && (IsActive || _session is { Info: not null, IsSaved: false });

    /// <summary>Cible du test actif (« Voir le test » à l'accueil) ; <c>null</c> sinon.</summary>
    internal System.Net.IPAddress? ActiveTarget => HasActiveTest ? _session?.Info?.TargetAddress : null;

    /// <summary>Fichier où le test affiché a été enregistré ; <c>null</c> sinon.</summary>
    [ObservableProperty] public partial string? SavedPath { get; private set; }

    /// <summary>Ligne de « Derniers tests » du test affiché ; <c>null</c> sans test démarré, ou pour un test rouvert.</summary>
    internal RecentTest? ToRecent()
    {
        if (_askedDestination is not { } destination || IsReopened || _session is not { Info: { } info } session) return null;
        var statistics = session.Statistics;
        var count = session.Results.Count;
        return new RecentTest
        {
            Destination = destination,
            Card = session.Options.SourceInterface?.Name,
            UsedCard = info.Route is { } route ? DisplayFormat.InterfaceLabel(route) : null,
            StartedAt = info.StartedAt,
            DurationMs = count == 0 ? 0 : session.Results[count - 1].OffsetMs,
            LossPercent = statistics.Completed == 0 ? null : statistics.LossPercent,
            IsPortBlocked = Service.Steps[(int)ServiceStep.Port].IsFailed,
            SavedPath = SavedPath,
        };
    }

    /// <summary>Saisie à garder pour relancer le test : hôte et port, sans le reste d'une adresse web (elle peut contenir un secret).</summary>
    private static string AskedDestination(string destination, ServiceTarget? service) =>
        service is null ? destination.Trim()
        : service.UsesHttps && service.Port is not (443 or 8443) ? "https://" + service.Label
        : service.Label;

    // ── Liste « Interface » ──────────────────────────────────────────────

    /// <summary>Relit les cartes actives (ouverture de la liste) ; la carte choisie reste sélectionnée, marquée « absente » si elle a disparu.</summary>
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
        if (_refreshingInterfaces || _disposed) return;
        if (value is null)
        {
            // Liste vidée par le contrôle : la carte choisie reste celle d'avant.
            return;
        }

        _card = value.Card;
        OnPropertyChanged(nameof(SourceInterface));
        UpdateTitle(DisplayedState);
    }

    partial void OnDestinationChanged(string value)
    {
        if (_session is null && _starting is null) UpdateTitle(DisplayedState);
    }

    private string BuildIntervalTooltip()
    {
        var shared = _services.Shared;
        var extras = new List<string>();
        if (shared.TimeoutMs != ProbeOptions.DefaultTimeoutMs) extras.Add($"timeout {shared.TimeoutMs} ms");
        if (shared.Family == AddressFamilyPreference.IPv4Only) extras.Add(Lang.T("IPv4 forcé", "IPv4 forced"));
        if (shared.Family == AddressFamilyPreference.IPv6Only) extras.Add(Lang.T("IPv6 forcé", "IPv6 forced"));
        if (!shared.PathEnabled) extras.Add(Lang.T("chemin réseau désactivé", "network path disabled"));
        if (!shared.HostEnabled) extras.Add(Lang.T("relevé du poste désactivé", "computer monitoring disabled"));
        if (shared.PingDotNet) extras.Add(Lang.T("envoi .NET forcé", ".NET sending forced"));
        return extras.Count == 0
            ? Lang.T("Intervalle entre deux pings", "Interval between two pings")
            : Lang.T($"Intervalle entre deux pings · {string.Join(" · ", extras)} (ligne de commande)",
                $"Interval between two pings · {string.Join(" · ", extras)} (command line)");
    }

    // ── Commandes ────────────────────────────────────────────────────────

    private SessionState DisplayedState => _session?.State ?? SessionState.Idle;
    private bool HasActiveTest => DisplayedState is SessionState.Running or SessionState.Paused;

    private bool CanStart() => !_disposed && !IsReopened && _starting is null && !HasActiveTest;
    private bool CanTogglePause() => !_stopping && HasActiveTest;
    private bool CanStop() => !_stopping && (_starting is not null || HasActiveTest);
    private bool CanExport() => !_disposed && !_exportOpen && _services.ShowExport is not null && _session?.Info is not null;

    private bool CanSave() => !_disposed && !_saving && !IsReopened && _services.PickSavePath is not null && _session?.Info is not null;

    /// <summary>« Enregistrer » de la confirmation de fermeture disponible.</summary>
    public bool CanSaveNow => CanSave();

    /// <summary>« Exporter » de la confirmation de fermeture disponible.</summary>
    public bool CanExportNow => CanExport();

    /// <summary>
    /// « Démarrer » : lance le test de l'onglet. Un test terminé dans cet onglet est remplacé sans confirmation
    /// (lot 26 : pour garder un test, en ouvrir un autre avec « + »).
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        DestinationError = null;
        Notice = NoticeTooltip = null;   // les avertissements ne concernent plus ce nouveau test
        StartRequested?.Invoke(this, EventArgs.Empty);
        await BeginStartAsync();
    }

    [RelayCommand(CanExecute = nameof(CanTogglePause))]
    private void TogglePause()
    {
        if (_session is not { } s) return;
        if (s.State == SessionState.Running) s.Pause();
        else if (s.State == SessionState.Paused) s.Resume();
        Refresh();
    }

    [RelayCommand(CanExecute = nameof(CanStop))]
    private async Task StopAsync()
    {
        Service.Stop();
        if (_starting is { } starting)
        {
            await starting.StopAsync();   // annule la résolution : StartAsync retourne Cancelled
            return;
        }
        if (_session is not { } s) return;

        _stopping = true;
        Refresh();
        try
        {
            await s.StopAsync();          // attend les pings en vol (≤ timeout + 1 s)
        }
        catch (Exception ex)
        {
            ReportUnexpected(ex);
        }
        finally
        {
            _stopping = false;
            Refresh();
        }
    }

    /// <summary>« Enregistrer » : le test, tel qu'il est au moment de l'écriture, dans un fichier que PacketWatch sait rouvrir.</summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private Task SaveAsync() => SaveAndReportAsync();

    /// <summary>Enregistrement de l'onglet ; vrai si le fichier est écrit (confirmation de fermeture « Enregistrer »).</summary>
    internal async Task<bool> SaveAndReportAsync()
    {
        if (!CanSave() || _session is not { Info: { } info } s || _services.PickSavePath is not { } pickPath) return false;

        ExportResult result;
        _saving = true;
        UpdateCommands();
        try
        {
            var path = await pickPath(TestFile.SuggestFileName(info));
            if (path is null || _disposed) return false;   // annulé
            result = await Task.Run(() => TestFile.Write(s, path));
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : enregistrement : {0}", ex);
            result = new ExportResult(ExportError.Unexpected, [], 0);
        }
        finally
        {
            _saving = false;
            UpdateCommands();
        }

        if (_disposed) return result.Success;
        if (!result.Success)
        {
            LastError = $"{DateTime.Now:HH:mm:ss} — {SaveErrorMessage(result.Error)}";
            return false;
        }

        s.MarkSaved();
        if (ReferenceEquals(s, _session)) SavedPath = result.Files[0];
        LastError = null;
        var name = System.IO.Path.GetFileName(result.Files[0]);
        Info = $"{DateTime.Now:HH:mm:ss} — " + Lang.T($"Test enregistré : {name}", $"Test saved: {name}");
        InfoTooltip = result.Files[0];
        Refresh();
        return true;
    }

    private static string SaveErrorMessage(ExportError error) => error switch
    {
        ExportError.AccessDenied => Lang.T("Enregistrement impossible : accès refusé à ce dossier ou à ce fichier.",
            "Could not save the test: access to this folder or file is denied."),
        ExportError.DiskFull => Lang.T("Enregistrement impossible : le disque est plein.", "Could not save the test: the disk is full."),
        ExportError.NothingToExport => Lang.T("Rien à enregistrer pour l'instant : aucun ping terminé.", "Nothing to save yet: no ping has finished."),
        ExportError.IoError => Lang.T("Enregistrement impossible : erreur d'écriture du fichier.", "Could not save the test: the file could not be written."),
        _ => Lang.T("Enregistrement impossible : erreur inattendue.", "Could not save the test: unexpected error."),
    };

    /// <summary>
    /// §V2.3 : instantané du test, fenêtre d'export (format commun à tous les onglets), puis <c>MarkSaved()</c>
    /// si l'export a réussi. Le test continue pendant l'export.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanExport))]
    private Task ExportAsync() => ExportAndReportAsync();

    /// <summary>Export de l'onglet ; vrai si un fichier a été enregistré (confirmation de fermeture « Exporter »).</summary>
    internal async Task<bool> ExportAndReportAsync()
    {
        if (_session is not { Info: not null } s || _services.ShowExport is null || _exportOpen || _disposed) return false;

        ExportResult? result;
        _exportOpen = true;
        UpdateCommands();
        try
        {
            var source = _services.Exporter.Capture(s);
            if (source is null) return false;
            var vm = new ExportViewModel(_services.Exporter, source,
                exported => ResultsReport.Build(s, _classifier, _thresholds, exported.Path),
                () => _services.Exporter.Capture(s), _services.Report,
                s is SavedSession ? null : _services.NearbyCapture,   // un relevé d'aujourd'hui n'a rien à faire dans un ancien test
                _services.Shared.ExportFormat,
                Title);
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
            Trace.TraceError("PacketWatch UI : export : {0}", ex);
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

    /// <summary>Lot 32 : export réussi (fenêtre ou « Tout exporter… ») : état « non exporté » levé, confirmation dans la barre d'état.</summary>
    internal void MarkExported(IMonitoringSession s, ExportResult result)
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
    }

    /// <summary>Lot 32 : test démarré (« Tout exporter… » le prend en compte).</summary>
    internal bool HasExportData => !_disposed && _session?.Info is not null;

    /// <summary>Test affiché (« Tout exporter… »).</summary>
    internal IMonitoringSession? ExportSession => _disposed ? null : _session;

    private async Task RestoreExportLabelAsync(int stamp)
    {
        try { await Task.Delay(ExportFeedbackDuration); }
        catch (Exception ex) { Trace.TraceError("PacketWatch UI : {0}", ex); }
        _services.PostToUi(() =>
        {
            if (stamp == _exportStamp) ExportLabel = ExportIdleLabel;
        });
    }

    /// <summary>Démarrage sans effacer les avertissements (ouverture depuis la ligne de commande, l'accueil ou l'onglet « Wi-Fi »).</summary>
    internal Task StartNowAsync() => BeginStartAsync();

    private async Task BeginStartAsync()
    {
        if (!CanStart()) return;
        DestinationError = null;
        LastError = null;
        Info = InfoTooltip = null;

        var shared = _services.Shared;
        shared.NoteInterval(SelectedInterval.Milliseconds);
        var service = Service.Read(Destination);   // « srv:3389 », « https://… » : le ping n'a besoin que de l'hôte
        IMonitoringSession session;
        try
        {
            session = _services.Factory.Create(new SessionOptions(service?.Host ?? Destination ?? "")
            {
                Probe = new ProbeOptions { IntervalMs = SelectedInterval.Milliseconds, TimeoutMs = shared.TimeoutMs },
                Family = shared.Family,
                Path = new PathOptions { Enabled = shared.PathEnabled },
                Host = new HostOptions { Enabled = shared.HostEnabled },
                SourceInterface = _card,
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
                DestinationError = StartErrorMessage(error, session.Options.SourceInterface);
                Refresh();
                if (service is not null && error is (StartError.ResolutionFailed or StartError.NoAddressForFamily)) StartService(service, null);
            }
            return;
        }

        // Succès : le nouveau test remplace l'ancien de cet onglet, qui n'est libéré qu'à ce moment
        // (une saisie erronée ne fait donc rien perdre).
        SavedPath = null;
        _askedDestination = AskedDestination(Destination ?? "", service);
        var previous = Show(session);
        if (service is not null) StartService(service, session);
        await DisposeQuietlyAsync(previous);
    }

    /// <summary>Affiche un test relu d'un fichier, en lecture seule. Destination, carte et intervalle sont ceux du test.</summary>
    internal void Reopen(SavedSession session)
    {
        Destination = session.Options.Destination;
        SelectedInterval = Intervals.FirstOrDefault(i => i.Milliseconds == session.Options.Probe.IntervalMs) ?? SelectedInterval;
        ShowSavedInterface(session.Options.SourceInterface);
        Show(session);
    }

    /// <summary>La carte du test, même absente de ce poste : la liste ne sert plus à choisir.</summary>
    private void ShowSavedInterface(SourceInterface? card)
    {
        _refreshingInterfaces = true;
        var choice = card is null ? InterfaceChoice.Automatic : InterfaceChoice.For(card);
        Interfaces.Clear();
        Interfaces.Add(choice);
        SelectedInterfaceChoice = choice;
        _card = card;
        _refreshingInterfaces = false;
        OnPropertyChanged(nameof(SourceInterface));
    }

    /// <summary>Remplace le test affiché et rend le précédent, à libérer.</summary>
    private IMonitoringSession? Show(IMonitoringSession session)
    {
        var previous = _session;
        Detach(previous);
        _session = session;
        DisplayedSession = session;
        OnPropertyChanged(nameof(IsReopened));
        Attach(session);
        _recapTick = -RecapIntervalMs;
        Recap.Attach(session);
        Path.Attach(session);
        Host.Attach(session);
        Refresh();
        return previous;
    }

    /// <summary>« Tester » de la ligne « Service » : port du champ, destination du test affiché (en cours ou terminé).</summary>
    private Task RetestServiceAsync() =>
        !_disposed && _session is { } session && Service.Read(session.Options.Destination, useDefaultPort: true) is { } service
            ? RunServiceAsync(service, session)
            : Task.CompletedTask;

    private void StartService(ServiceTarget service, IMonitoringSession? session) => _ = RunServiceAsync(service, session);

    /// <summary>Même adresse et même carte que le test ; sans session (nom non résolu), la ligne montre l'étape DNS.</summary>
    private Task RunServiceAsync(ServiceTarget service, IMonitoringSession? session) =>
        Service.RunAsync(service, new ServiceTestOptions
        {
            Family = _services.Shared.Family,
            PingTimeoutMs = _services.Shared.TimeoutMs,
            Address = session?.Info?.TargetAddress,
            Source = session?.Options.SourceInterface is null ? null : session.Info?.Route?.SourceAddress,
        }, session?.Path is { } path ? token => WaitForPathAsync(path, token) : null);

    /// <summary>Route du ping ; au démarrage du test, elle n'est connue qu'après une à deux secondes. <c>null</c> si elle tarde trop.</summary>
    private static async Task<PathSnapshot?> WaitForPathAsync(IPathTracker path, CancellationToken cancellationToken)
    {
        const int stepMs = 200, maxMs = 8000;
        for (var waited = 0; ; waited += stepMs)
        {
            var snapshot = path.Snapshot();
            if (snapshot.Hops.Count > 0) return snapshot;
            if (snapshot.State == PathState.Stopped || waited >= maxMs) return null;
            await Task.Delay(stepMs, cancellationToken);
        }
    }

    /// <summary>Route du port connue ou effacée. Un blocage ouvre le détail, sauf si l'utilisateur regarde déjà autre chose que la synthèse.</summary>
    private void OnServiceRouteChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        Path.ShowServiceRoute();
        if (Service.Route is { IsBlocked: true } && Side.IsRecap) Side.ShowPathCommand.Execute(null);
        Refresh();
    }

    // ── Événements du Core (hors thread UI, sous le verrou de la session) ──

    private void Attach(IMonitoringSession s)
    {
        s.ResultAvailable += OnSessionChanged;
        s.StateChanged += OnSessionChanged;
        s.MarkerAdded += OnSessionChanged;
        s.ErrorOccurred += OnSessionError;
    }

    private void Detach(IMonitoringSession? s)
    {
        if (s is null) return;
        s.ResultAvailable -= OnSessionChanged;
        s.StateChanged -= OnSessionChanged;
        s.MarkerAdded -= OnSessionChanged;
        s.ErrorOccurred -= OnSessionError;
    }

    private void OnSessionChanged(object? sender, EventArgs e)
    {
        if (Interlocked.Exchange(ref _refreshPending, 1) == 1) return;   // un rafraîchissement est déjà planifié
        _services.PostToUi(() =>
        {
            Volatile.Write(ref _refreshPending, 0);
            if (!_disposed && ReferenceEquals(sender, _session)) Refresh();
        });
    }

    private void OnSessionError(object? sender, SessionErrorEventArgs e)
    {
        var at = DateTime.Now;
        _services.PostToUi(() =>
        {
            if (!_disposed) LastError = $"{at:HH:mm:ss} — {e.Message}";
        });
    }

    // ── Rafraîchissement (thread UI) ───────────────────────────────────────

    private void Refresh()
    {
        var s = _session;
        var state = DisplayedState;

        IsPaused = state == SessionState.Paused;
        CanEditSettings = CanStart();
        CanChooseInterface = CanEditSettings && SupportsInterfaceSelection;
        Service.HasTest = !_disposed && !IsReopened && s?.Info is not null;
        HasPoints = s?.Points.Count > 0;

        StatusText = _starting is not null ? Lang.T("Résolution de la destination…", "Resolving the destination…")
            : _stopping ? Lang.T("Arrêt en cours…", "Stopping…")
            : state switch
            {
                SessionState.Running => Lang.T("Test en cours", "Test running"),
                SessionState.Paused => Lang.T("En pause", "Paused"),
                SessionState.Stopped when IsReopened => Lang.T("Test enregistré", "Saved test"),
                SessionState.Stopped => Lang.T("Test terminé", "Test finished"),
                _ => Lang.T("Prêt", "Ready"),
            };

        ApplyInfo(s?.Info);
        ApplyStatistics(s?.Info is null ? null : s.Statistics);
        ApplyStability(s);
        DiagnosisText = _starting is not null || StabilityText.Length == 0 ? StatusText : StabilityText;
        ProgressText = s?.Info is null ? "" : Lang.T($"{StatusText}, démarré le {StartedText}", $"{StatusText}, started {StartedText}");
        ApplyRoute(s);
        ApplyRecap(s, state);
        IsActive = _starting is not null || HasActiveTest;
        UpdateTitle(state);

        UpdateCommands();
    }

    /// <summary>
    /// Titre « destination · carte » (« Automatique » sans carte), pastille et infobulle de l'onglet. Un test rouvert porte sa date
    /// à la place de la carte : elle distingue deux tests de la même destination.
    /// </summary>
    private void UpdateTitle(SessionState state)
    {
        var destination = TestDestination;
        var saved = _starting is null ? _session as SavedSession : null;
        var detail = saved?.Info.StartedAt.ToString(Lang.T("dd/MM HH:mm", "MM-dd HH:mm"), DisplayFormat.Culture)
                     ?? TestCard?.Name ?? AutomaticName;
        Title = $"{(destination.Length == 0 ? NewTestTitle : destination)} · {detail}";
        HasState = _starting is not null || _session?.Info is not null;

        var label = _starting is not null ? Lang.T("résolution…", "resolving…")
            : _stopping ? Lang.T("arrêt…", "stopping…")
            : _session?.Info is null ? Lang.T("prêt", "ready")
            : saved is not null ? Lang.T($"test enregistré, {System.IO.Path.GetFileName(saved.FilePath)}", $"saved test, {System.IO.Path.GetFileName(saved.FilePath)}")
            : state switch
            {
                SessionState.Running => Lang.T("en cours", "running"),
                SessionState.Paused => Lang.T("en pause", "paused"),
                _ => _session.IsSaved ? Lang.T("terminé", "finished") : Lang.T("terminé, non enregistré", "finished, not saved"),
            };
        TabTooltip = $"{Title} — {label}";
    }

    private void ApplyInfo(SessionInfo? info)
    {
        if (info is null)
        {
            TargetText = SourceText = InterfaceText = StartedText = None;
            ProfileText = "";
            InterfaceTooltip = null;
            GoodText = Lang.T("bon", "good");
            MediumText = Lang.T("moyen", "fair");
            BadText = Lang.T("mauvais", "poor");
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

        var p = info.Profile;
        ProfileText = Lang.T($"Profil {p.DisplayName}", $"{p.DisplayName} profile");
        GoodText = $"< {p.MediumFromMs} ms";
        MediumText = $"{p.MediumFromMs}–{p.BadFromMs - 1} ms";
        BadText = $"≥ {p.BadFromMs} ms";
    }

    private void ApplyStatistics(StatisticsSnapshot? st)
    {
        if (st is null)
        {
            HasLosses = false;
            SentText = ReceivedText = LostText = LostOfSentText = LossPercentText = MinText = AvgText = MaxText = WorstStreakText = JitterText = None;
            return;
        }

        SentText = DisplayFormat.Count(st.Sent);
        ReceivedText = DisplayFormat.Count(st.Received);
        LostText = DisplayFormat.Count(st.Lost);
        HasLosses = st.Lost > 0;
        LostOfSentText = Lang.T($"{LostText} sur {SentText}", $"{LostText} of {SentText}");
        LossPercentText = DisplayFormat.Percent(st.LossPercent);
        MinText = DisplayFormat.Rtt(st.MinRttMs);      // « < 1 ms » comme la grille (relevé de recette du lot 7)
        AvgText = DisplayFormat.AvgRtt(st.AvgRttMs);
        MaxText = DisplayFormat.Rtt(st.MaxRttMs);
        WorstStreakText = DisplayFormat.WorstStreak(st, _session?.Info);
        JitterText = DisplayFormat.Jitter(st.JitterMs);
    }

    /// <summary>Voyant (§6.5) : état du Core + précision chiffrée et infobulle recalculées sur la fenêtre de 60 s.</summary>
    private void ApplyStability(IMonitoringSession? s)
    {
        if (s?.Info is not { } info)
        {
            Stability = StabilityState.Unknown;
            StabilityText = "";
            StabilityDetail = "";
            StabilityTooltip = null;
            return;
        }

        Stability = s.Stability;
        StabilityText = DisplayFormat.StabilityLabel(Stability);

        try
        {
            var intervalMs = s.Options.Probe.IntervalMs;
            var window = StabilityExplainer.Analyze(s.Results, info.Profile, _classifier, _thresholds);
            _recentLossPercent = window.LossPercent;
            var correlation = Host.Correlation;   // lot 28 : cause probable du poste (texte inchangé sans cause)
            var detail = StabilityExplainer.Detail(Stability, window, info.Profile, _thresholds, intervalMs, correlation);
            StabilityDetail = detail.Length == 0 ? "" : char.ToUpper(detail[0], DisplayFormat.Culture) + detail[1..] + ".";
            StabilityTooltip = StabilityExplainer.Tooltip(Stability, window, info.Profile, _thresholds, intervalMs, s.State,
                                                          correlation, s.Options.Host);
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : indicateur : {0}", ex);
            StabilityDetail = "";
            StabilityTooltip = null;
        }

        // Le ping va bien, le service non : c'est ce qui compte. Des pertes ou une coupure restent annoncées d'abord.
        if (Service.Route is { IsBlocked: true, IsPingReached: true } route
            && s.Stability is (StabilityState.Stable or StabilityState.MinorInstability or StabilityState.Unknown))
        {
            Stability = StabilityState.MajorInstability;   // pastille rouge
            StabilityText = Lang.T("Service bloqué", "Service blocked");
            StabilityDetail = Lang.T($"Le ping va au bout, mais pas le port {route.Port}.", $"The ping goes through, but not port {route.Port}.");
        }
    }

    /// <summary>Cause probable recalculée par le segment « Poste » (thread UI) : texte de l'indicateur mis à jour.</summary>
    private void OnCorrelationChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        ApplyStability(_session);
        ApplyRoute(_session);
    }

    private void OnPathChanged(object? sender, EventArgs e)
    {
        if (!_disposed) ApplyRoute(_session);
    }

    private void ApplyRoute(IMonitoringSession? s)
    {
        try
        {
            Route.Show(s?.Info is not { } info ? null : new RouteInput(info, s.Statistics)
            {
                Stability = s.Stability,
                RecentLossPercent = _recentLossPercent,
                Path = Path.Snapshot,
                Host = s.Host?.Current,
                IsHostSuspected = Host.HasCause,
                LossThresholdPercent = Path.LossThresholdPercent,
                Service = Service.Route,
                Internet = s.Points.FirstOrDefault(p => p.Role == TestPointRole.Internet),
            });
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : route : {0}", ex);
        }
    }

    /// <summary>Au plus une fois par seconde pendant le test ; toujours en pause et à l'arrêt, où plus rien ne suivrait.</summary>
    private void ApplyRecap(IMonitoringSession? s, SessionState state)
    {
        if (s?.Info is null) return;
        var now = Environment.TickCount64;
        if (state == SessionState.Running && now - _recapTick < RecapIntervalMs) return;
        _recapTick = now;
        try
        {
            Recap.Update(Path.Snapshot, Host.Correlation);
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : récapitulatif : {0}", ex);
        }
    }

    private void UpdateCommands()
    {
        StartCommand.NotifyCanExecuteChanged();
        TogglePauseCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        ExportCommand.NotifyCanExecuteChanged();
        SaveCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanExportNow));
    }

    // ── Libellés ───────────────────────────────────────────────────────────

    private string? StartErrorMessage(StartError error, SourceInterface? card) =>
        StartErrorText.Message(error, card?.Name, _services.Shared.Family, SelectedInterval.ToString(), _services.Shared.TimeoutMs);

    partial void OnLastErrorChanged(string? value) =>
        LastErrorTooltip = value is null ? null
            : FileLog.IsEnabled ? $"{value}\n\nDétails techniques dans le journal :\n{FileLog.CurrentFile}"
            : value;

    /// <summary>Exception interceptée par le filet de sécurité du thread UI (§7) : message court dans la barre d'état.</summary>
    internal void ReportUnhandledError()
    {
        if (_disposed) return;
        LastError = Lang.T($"{DateTime.Now:HH:mm:ss} — Erreur inattendue, l'application continue.",
            $"{DateTime.Now:HH:mm:ss} — Unexpected error, the application keeps running.");
    }

    private void ReportUnexpected(Exception ex)
    {
        Trace.TraceError("PacketWatch UI : {0}", ex);
        LastError = Lang.T($"{DateTime.Now:HH:mm:ss} — Erreur inattendue, le test peut être relancé.",
            $"{DateTime.Now:HH:mm:ss} — Unexpected error, the test can be restarted.");
    }

    private static async Task DisposeQuietlyAsync(IMonitoringSession? s)
    {
        if (s is null) return;
        try { await s.DisposeAsync(); }
        catch (Exception ex) { Trace.TraceError("PacketWatch UI : {0}", ex); }
    }

    /// <summary>Fermeture de l'onglet ou de la fenêtre : arrêt propre des sondes (§6.3). Idempotent.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        Service.HasTest = false;
        Service.Stop();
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
        Path.SnapshotChanged -= OnPathChanged;
        Path.Dispose();
        Host.CorrelationChanged -= OnCorrelationChanged;
        Host.Dispose();
        if (session is not null)
        {
            try { await session.StopAsync(); } catch (Exception ex) { Trace.TraceError("PacketWatch UI : {0}", ex); }
        }
        await DisposeQuietlyAsync(session);
    }
}

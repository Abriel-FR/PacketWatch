using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Export;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Multi;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Service;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;
using PacketWatch.Core.Wifi;

namespace PacketWatch.App.ViewModels;

/// <summary>Valeur de la liste « Intervalle ».</summary>
public sealed record IntervalOption(int Milliseconds)
{
    public override string ToString() => $"{Milliseconds} ms";
}

/// <summary>
/// Fenêtre principale (dossier §6.1, §6.3 ; lot 26, plan V3 §A1) : liste d'onglets. « Réseaux à proximité » toujours en
/// premier (affiché au lancement), puis un onglet par test (<see cref="TestTabViewModel"/>, <see cref="MaxTestTabs"/> au plus),
/// puis « + » (Nouveau test · Nouveau diagnostic multi-cibles, lot 30 : <see cref="MultiTargetTabViewModel"/>). Chaque onglet
/// porte sa session (sauf « Tester un service », sprint 4 : <see cref="ServiceTabViewModel"/>) ; tous partagent la limite de <see cref="MaxTestTabs"/> onglets actifs ; les options de la ligne de commande, le format d'export, la largeur et l'état « masqué » du panneau chemin
/// sont communs (<see cref="Shared"/>).
/// </summary>
/// <remarks>
/// Les membres <see cref="Destination"/>, <see cref="StartCommand"/>, <see cref="ExportCommand"/>, <see cref="DestinationError"/>
/// s'appliquent à l'onglet de test courant (<see cref="CurrentTest"/>) : compatibilité avec la ligne de commande et les
/// tests des lots précédents (sans onglet de test, « Démarrer » en ouvre un).
/// </remarks>
public sealed partial class MainWindowViewModel : ObservableObject, IAsyncDisposable
{
    /// <summary>Onglets actifs au plus (tests, multi-cibles et services).</summary>
    public const int MaxTestTabs = 6;

    internal static string TabLimitMessage => Lang.T("6 onglets de test au plus : fermez un onglet pour en ouvrir un autre.",
        "6 test tabs at most: close a tab to open another one.");
    internal static string MultiTargetMenuText => Lang.T("Nouveau diagnostic multi-cibles", "New multi-target diagnostic");

    /// <summary>Page GitHub du guide utilisateur, dans la langue affichée : secours du bouton « ? » si le guide inclus ne peut pas être écrit.</summary>
    internal static string GuideUrl => "https://github.com/Abriel-FR/PacketWatch/blob/main/docs/" + UserGuide.FileName;

    private readonly Action<string>? _openUri;
    private readonly Action<UiLanguage>? _switchLanguage;
    private readonly Func<string?>? _writeGuide;
    private readonly Action<Action> _postToUi;
    private readonly TestTabServices _services;
    private readonly MultiTabServices _multiServices;
    private readonly IInterfaceCatalog _interfaces;
    private readonly IServiceTester _serviceTester;
    private bool _disposed;
    private string _draftDestination = "";
    private SourceInterface? _commandLineInterface;   // --interface (lot 25) ; null = automatique
    private TestTabViewModel? _lastTest;              // dernier onglet de test affiché (référence de « Réseaux à proximité »)

    /// <param name="factory">Fabrique de sessions du Core.</param>
    /// <param name="postToUi">Planifie une action sur le thread UI (<c>Dispatcher.UIThread.Post</c>, jamais <c>Invoke</c>).</param>
    /// <param name="showExport">Ouvre la fenêtre d'export en modal (fournie par l'App) et rend l'issue, <c>null</c> si annulé ;
    /// <c>null</c> désactive « Exporter les données ».</param>
    /// <param name="nearbyTargets">Lot 17 : relevé des cibles de « Réseaux à proximité » ; <c>null</c> → <see cref="NearbyDefaults.CreateTargetsProvider"/>.</param>
    /// <param name="wifiScanner">Lot 17 : analyse Wi-Fi ; <c>null</c> → <see cref="NearbyDefaults.CreateWifiScanner"/>.</param>
    /// <param name="openUri">Ouvre un lien <c>ms-settings:</c> ou <c>https:</c> (fourni par l'App).</param>
    /// <param name="interfaces">Lot 25 / 26 : cartes de la liste « Interface » et de <c>--interface</c> ; <c>null</c> → <see cref="MonitoringSessionFactoryDefaults.Interfaces"/>.</param>
    /// <param name="multiFactory">Lot 30 : fabrique des multi-cibles ; <c>null</c> → <see cref="MonitoringSessionFactoryDefaults.CreateMulti"/>.</param>
    /// <param name="pickFolder">Lot 32 : boîte native de choix d'un dossier (« Tout exporter… »), <c>null</c> si annulé ;
    /// <c>null</c> désactive « Tout exporter… ».</param>
    /// <param name="multiReport">Lot 32 : rapport multi-cibles ; <c>null</c> → <c>new XlsxMultiReportExporter()</c>.</param>
    /// <param name="switchLanguage">Sprint 2 : rouvre la fenêtre dans la langue demandée (fourni par l'App).</param>
    /// <param name="writeGuide">Écrit le guide inclus et rend son chemin, <c>null</c> en cas d'échec (fourni par l'App).</param>
    /// <param name="serviceTester">Sprint 4 : test d'un service ; <c>null</c> → <c>new ServiceTester()</c>.</param>
    public MainWindowViewModel(IMonitoringSessionFactory factory, Action<Action> postToUi,
                               Func<ExportViewModel, Task<ExportResult?>>? showExport = null,
                               INearbyTargetsProvider? nearbyTargets = null, IWifiScanner? wifiScanner = null,
                               Action<string>? openUri = null, IInterfaceCatalog? interfaces = null,
                               IMultiTargetSessionFactory? multiFactory = null,
                               Func<Task<string?>>? pickFolder = null, XlsxMultiReportExporter? multiReport = null,
                               Action<UiLanguage>? switchLanguage = null, Func<string?>? writeGuide = null,
                               IServiceTester? serviceTester = null)
    {
        _switchLanguage = switchLanguage;
        _writeGuide = writeGuide;
        _postToUi = postToUi;
        _serviceTester = serviceTester ?? new ServiceTester();
        _pickFolder = pickFolder;
        _openUri = openUri;
        _interfaces = interfaces ?? MonitoringSessionFactoryDefaults.Interfaces;
        var intervals = ProbeOptions.AllowedIntervalsMs.Select(ms => new IntervalOption(ms)).ToArray();
        var targets = nearbyTargets ?? NearbyDefaults.CreateTargetsProvider();
        var wifi = wifiScanner ?? NearbyDefaults.CreateWifiScanner();
        Nearby = new NearbyViewModel(targets, wifi, TestNearbyAsync, openUri);
        var exporter = new CsvExporter();
        var report = new XlsxReportExporter(exporter, StabilityThresholds.Default);
        var capture = new NearbyExportCapture(targets, wifi, () => Nearby.LastTargets, () => Nearby.LastWifi);
        _services = new TestTabServices(factory, postToUi, showExport, exporter, report, capture, _interfaces, Shared, intervals);
        _multiServices = new MultiTabServices(multiFactory ?? MonitoringSessionFactoryDefaults.CreateMulti(), postToUi, _interfaces,
                                              Shared, intervals, OpenTestFromMultiAsync, showExport,
                                              multiReport ?? new XlsxMultiReportExporter(thresholds: StabilityThresholds.Default));

        NearbyTab = new NearbyTabViewModel(Nearby);
        Tabs.Add(NearbyTab);
        IntervalTooltip = BuildIntervalTooltip();
        UpdateAddState();
        SelectedTab = NearbyTab;   // onglet d'accueil, ouvert au lancement (relevés lancés)
    }

    /// <summary>Bouton « ? » : ouvre le guide utilisateur dans le navigateur.</summary>
    [RelayCommand]
    private void OpenGuide() => _openUri?.Invoke(_writeGuide?.Invoke() ?? GuideUrl);

    // ── Langue (sprint 2) ────────────────────────────────────────────────

    /// <summary>Langue affichée : mot en évidence sur le bouton « ENG / FR ».</summary>
    public bool IsEnglish { get; } = Lang.IsEnglish;

    public string LanguageTooltip { get; } = Lang.T("Passer l'application en anglais", "Switch the application to French");

    /// <summary>
    /// Bouton « ENG / FR » : la fenêtre se rouvre aussitôt dans l'autre langue. Avec un onglet de test ouvert, rien n'est
    /// interrompu : le choix est enregistré pour le prochain lancement (un second clic l'annule).
    /// </summary>
    [RelayCommand]
    private void ToggleLanguage()
    {
        if (_disposed) return;
        var displayed = IsEnglish ? UiLanguage.English : UiLanguage.French;
        var other = IsEnglish ? UiLanguage.French : UiLanguage.English;
        if (ActiveTabCount == 0)
        {
            Shared.Language = other;
            _switchLanguage?.Invoke(other);
            return;
        }

        Shared.Language = Shared.Language == displayed ? other : displayed;
        NoticeTooltip = null;
        Notice = Shared.Language == displayed
            ? Lang.T("Changement de langue annulé.", "Language change canceled.")
            : Lang.T("L'anglais sera utilisé au prochain lancement : vos onglets de test restent ouverts.",
                     "French will be used at the next launch: your test tabs stay open.");
    }

    // ── Onglets ──────────────────────────────────────────────────────────

    /// <summary>« Réseaux à proximité », puis les onglets de test dans l'ordre d'ouverture.</summary>
    public ObservableCollection<TabViewModel> Tabs { get; } = [];

    /// <summary>Onglet « Réseaux à proximité » (toujours <c>Tabs[0]</c>).</summary>
    public NearbyTabViewModel NearbyTab { get; }

    /// <summary>Contenu de l'onglet « Réseaux à proximité ».</summary>
    public NearbyViewModel Nearby { get; }

    /// <summary>Onglets de test, dans l'ordre.</summary>
    public IReadOnlyList<TestTabViewModel> TestTabs => [.. Tabs.OfType<TestTabViewModel>()];

    /// <summary>Lot 30 : onglets multi-cibles, dans l'ordre.</summary>
    public IReadOnlyList<MultiTargetTabViewModel> MultiTabs => [.. Tabs.OfType<MultiTargetTabViewModel>()];

    /// <summary>Onglets comptés dans la limite de <see cref="MaxTestTabs"/> : tous sauf « Réseaux à proximité ».</summary>
    private int ActiveTabCount => Tabs.Count(t => t is not NearbyTabViewModel);

    /// <summary>Réglages communs à tous les onglets de test.</summary>
    public TestTabShared Shared { get; } = new();

    [ObservableProperty] public partial TabViewModel? SelectedTab { get; set; }

    /// <summary>Onglet de test affiché, sinon le dernier affiché (ou le dernier ouvert) ; <c>null</c> sans onglet de test.</summary>
    public TestTabViewModel? CurrentTest =>
        SelectedTab as TestTabViewModel
        ?? (_lastTest is not null && Tabs.Contains(_lastTest) ? _lastTest : Tabs.OfType<TestTabViewModel>().LastOrDefault());

    /// <summary>« + » actif : moins de <see cref="MaxTestTabs"/> onglets.</summary>
    [ObservableProperty] public partial bool CanAddTest { get; private set; }

    /// <summary>Infobulle de « + » (explication de la limite quand il est grisé).</summary>
    [ObservableProperty] public partial string AddTestTooltip { get; private set; } = "";

    /// <summary>Libellé du choix multi-cibles du menu « + » (actif depuis le lot 30).</summary>
    public string MultiTargetText => MultiTargetMenuText;

    partial void OnSelectedTabChanged(TabViewModel? oldValue, TabViewModel? newValue)
    {
        if (oldValue is not null) oldValue.IsSelected = false;
        if (newValue is not null) newValue.IsSelected = true;
        if (newValue is TestTabViewModel test) _lastTest = test;
        OnPropertyChanged(nameof(CurrentTest));
        OnPropertyChanged(nameof(Destination));
        OnPropertyChanged(nameof(DestinationError));
        if (_disposed) return;

        if (ReferenceEquals(newValue, NearbyTab))
        {
            _ = ActivateNearbyAsync();
        }
        else if (ReferenceEquals(oldValue, NearbyTab))
        {
            Nearby.Deactivate();   // relevés en cours annulés à la sortie de l'onglet
        }
    }

    private async Task ActivateNearbyAsync()
    {
        try
        {
            await Nearby.ActivateAsync(CurrentTest?.DisplayedSession?.Info?.TargetAddress);
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : réseaux à proximité : {0}", ex);
        }
    }

    [RelayCommand]
    private void SelectTab(TabViewModel? tab)
    {
        if (tab is not null && Tabs.Contains(tab)) SelectedTab = tab;
    }

    /// <summary>« + » → « Nouveau test » : onglet vide (automatique), focus sur la destination.</summary>
    [RelayCommand(CanExecute = nameof(CanAddTest))]
    private void NewTest()
    {
        var tab = OpenTestTab("", null);
        if (tab is not null) tab.WantsFocus = true;
    }

    /// <summary>« + » → « Nouveau diagnostic multi-cibles » (lot 30) : onglet vide (automatique), focus sur la destination.</summary>
    [RelayCommand(CanExecute = nameof(CanAddTest))]
    private void NewMultiTarget()
    {
        var tab = OpenMultiTab("", null);
        if (tab is not null) tab.WantsFocus = true;
    }

    /// <summary>« + » → « Tester un service » (sprint 4) : onglet vide, focus sur l'adresse.</summary>
    [RelayCommand(CanExecute = nameof(CanAddTest))]
    private void NewService()
    {
        if (_disposed) return;
        var tab = new ServiceTabViewModel(_serviceTester, _postToUi, Shared) { WantsFocus = true };
        Tabs.Add(tab);
        UpdateAddState();
        SelectedTab = tab;
    }

    /// <summary>
    /// Lot 30 : ouvre un onglet multi-cibles (sélectionné) après les onglets existants ; <c>null</c> si la limite commune
    /// est atteinte (même avertissement que pour un test).
    /// </summary>
    public MultiTargetTabViewModel? OpenMultiTab(string? destination, SourceInterface? card)
    {
        if (_disposed) return null;
        if (ActiveTabCount >= MaxTestTabs)
        {
            Notice = TabLimitMessage;
            NoticeTooltip = null;
            return null;
        }

        var tab = new MultiTargetTabViewModel(_multiServices, destination, card, Shared.IntervalMs);
        tab.StartRequested += OnTestStartRequested;
        tab.PropertyChanged += OnExportableTabChanged;
        Tabs.Add(tab);
        UpdateAddState();
        SelectedTab = tab;
        return tab;
    }

    /// <summary>
    /// Lot 30 : « Ouvrir la destination dans un onglet de test » d'un multi-cibles — même carte ; un onglet de test
    /// identique (destination + carte) est affiché, sinon un nouvel onglet s'ouvre et démarre (limite : avertissement).
    /// </summary>
    internal async Task OpenTestFromMultiAsync(string destination, SourceInterface? card)
    {
        if (_disposed || string.IsNullOrWhiteSpace(destination)) return;
        if (FindTestTab(destination, card) is { } existing)
        {
            SelectedTab = existing;
            return;
        }

        var tab = OpenTestTab(destination, card);
        if (tab is not null) await tab.StartNowAsync();
    }

    /// <summary>
    /// Ouvre un onglet de test (sélectionné) après les onglets existants ; <c>null</c> si la limite est atteinte
    /// (avertissement dans la barre des onglets).
    /// </summary>
    public TestTabViewModel? OpenTestTab(string? destination, SourceInterface? card, string? notice = null)
    {
        if (_disposed) return null;
        if (ActiveTabCount >= MaxTestTabs)
        {
            Notice = TabLimitMessage;
            NoticeTooltip = null;
            return null;
        }

        var tab = new TestTabViewModel(_services, destination, card, Shared.IntervalMs) { Notice = notice, NoticeTooltip = notice };
        tab.PropertyChanged += OnTestTabChanged;
        tab.PropertyChanged += OnExportableTabChanged;
        tab.StartRequested += OnTestStartRequested;
        Tabs.Add(tab);
        UpdateAddState();
        SelectedTab = tab;
        return tab;
    }

    /// <summary>Onglet de test de même destination et même carte, s'il est ouvert.</summary>
    public TestTabViewModel? FindTestTab(string destination, SourceInterface? card) =>
        Tabs.OfType<TestTabViewModel>().FirstOrDefault(t => t.Matches(destination, card));

    private void OnTestTabChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TestTabViewModel.IsActive) or nameof(TestTabViewModel.DisplayedSession))
        {
            UpdateNearbyTargets();
        }
        if (e.PropertyName == nameof(TestTabViewModel.DestinationError) && ReferenceEquals(sender, CurrentTest))
        {
            OnPropertyChanged(nameof(DestinationError));
        }
    }

    private void OnTestStartRequested(object? sender, EventArgs e) => Notice = NoticeTooltip = null;

    private void UpdateAddState()
    {
        var count = ActiveTabCount;
        CanAddTest = !_disposed && count < MaxTestTabs;
        AddTestTooltip = CanAddTest ? Lang.T("Nouveau test, diagnostic multi-cibles ou test d'un service (nouvel onglet)",
            "New test, multi-target diagnostic or service test (new tab)") : TabLimitMessage;
        NewTestCommand.NotifyCanExecuteChanged();
        NewMultiTargetCommand.NotifyCanExecuteChanged();
        NewServiceCommand.NotifyCanExecuteChanged();
        if (CanAddTest && Notice == TabLimitMessage) Notice = NoticeTooltip = null;
        UpdateExportAllState();
    }

    /// <summary>« Test en cours » de Réseaux à proximité : cibles des onglets de test actifs.</summary>
    private void UpdateNearbyTargets()
    {
        if (_disposed) return;
        var targets = new List<IPAddress>();
        foreach (var t in Tabs.OfType<TestTabViewModel>())
        {
            if (t.ActiveTarget is { } a) targets.Add(a);
        }
        Nearby.SetCurrentTargets(targets);
    }

    // ── Fermeture d'un onglet ────────────────────────────────────────────

    /// <summary>Onglet dont la fermeture attend une réponse (« Exporter », « Fermer sans exporter », « Annuler »).</summary>
    /// <remarks>Lot 30 : onglet de test ou multi-cibles (type de base).</remarks>
    [ObservableProperty] public partial TabViewModel? PendingClose { get; private set; }

    [ObservableProperty] public partial string PendingCloseText { get; private set; } = "";

    /// <summary>Bouton « Exporter » du bandeau (lot 32 : test et multi-cibles, si la fenêtre d'export est fournie).</summary>
    [ObservableProperty] public partial bool PendingCloseCanExport { get; private set; }

    /// <summary>Croix : test (ou multi-cibles) en cours ou non exporté → confirmation ; sinon fermeture immédiate.</summary>
    [RelayCommand]
    private async Task CloseTabAsync(TabViewModel? tab)
    {
        if (tab is null || !tab.IsClosable || !Tabs.Contains(tab) || _disposed) return;
        if (tab is ServiceTabViewModel)
        {
            await RemoveTabAsync(tab);   // test ponctuel, rien à exporter
            return;
        }

        if (tab is MultiTargetTabViewModel multi)
        {
            if (!multi.NeedsCloseConfirmation)
            {
                await RemoveTabAsync(multi);
                return;
            }

            SelectedTab = multi;
            PendingCloseCanExport = multi.CanExportNow;   // lot 32 : « Exporter » proposé comme pour un test
            PendingCloseText = multi.IsActive
                ? Lang.T($"Le diagnostic multi-cibles « {multi.Title} » est en cours et ses mesures n'ont pas été exportées. Fermer l'onglet arrête le diagnostic.",
                    $"The multi-target diagnostic “{multi.Title}” is running and its measurements have not been exported. Closing the tab stops the diagnostic.")
                : Lang.T($"Les mesures du diagnostic multi-cibles « {multi.Title} » n'ont pas été exportées.",
                    $"The measurements of the multi-target diagnostic “{multi.Title}” have not been exported.");
            PendingClose = multi;
            UpdateCloseCommands();
            return;
        }

        if (tab is not TestTabViewModel test) return;
        if (!test.NeedsCloseConfirmation)
        {
            await RemoveTabAsync(test);
            return;
        }

        SelectedTab = test;
        PendingCloseText = test.IsActive
            ? Lang.T($"Le test « {test.Title} » est en cours et ses résultats n'ont pas été exportés. Fermer l'onglet arrête le test.",
                $"The test “{test.Title}” is running and its results have not been exported. Closing the tab stops the test.")
            : Lang.T($"Les résultats du test « {test.Title} » n'ont pas été exportés.",
                $"The results of the test “{test.Title}” have not been exported.");
        PendingCloseCanExport = true;
        PendingClose = test;
        UpdateCloseCommands();
    }

    private bool CanConfirmCloseExport() =>
        PendingClose is TestTabViewModel { CanExportNow: true } or MultiTargetTabViewModel { CanExportNow: true };

    /// <summary>« Exporter » : fenêtre d'export de l'onglet (test ou multi-cibles), fermeture si un fichier a été enregistré.</summary>
    [RelayCommand(CanExecute = nameof(CanConfirmCloseExport))]
    private async Task ConfirmCloseExportAsync()
    {
        var tab = PendingClose;
        var saved = tab switch
        {
            TestTabViewModel test => await test.ExportAndReportAsync(),
            MultiTargetTabViewModel multi => await multi.ExportAndReportAsync(),
            _ => false,
        };
        if (tab is null) return;
        if (!saved || !ReferenceEquals(PendingClose, tab)) return;   // annulé ou échec : l'onglet reste, la confirmation aussi
        ClearPendingClose();
        await RemoveTabAsync(tab);
    }

    /// <summary>« Fermer sans exporter ».</summary>
    [RelayCommand]
    private async Task ConfirmCloseDiscardAsync()
    {
        if (PendingClose is not { } tab) return;
        ClearPendingClose();
        await RemoveTabAsync(tab);
    }

    [RelayCommand]
    private void CancelClose() => ClearPendingClose();

    private void ClearPendingClose()
    {
        PendingClose = null;
        PendingCloseText = "";
        PendingCloseCanExport = false;
        UpdateCloseCommands();
    }

    private void UpdateCloseCommands()
    {
        ConfirmCloseExportCommand.NotifyCanExecuteChanged();
    }

    private async Task RemoveTabAsync(TabViewModel tab)
    {
        var index = Tabs.IndexOf(tab);
        if (index < 0) return;
        if (ReferenceEquals(PendingClose, tab)) ClearPendingClose();

        if (tab is TestTabViewModel test)
        {
            test.PropertyChanged -= OnTestTabChanged;
            test.StartRequested -= OnTestStartRequested;
        }
        else if (tab is MultiTargetTabViewModel multi)
        {
            multi.StartRequested -= OnTestStartRequested;
        }
        tab.PropertyChanged -= OnExportableTabChanged;
        var wasSelected = ReferenceEquals(SelectedTab, tab);
        Tabs.RemoveAt(index);
        if (ReferenceEquals(_lastTest, tab)) _lastTest = null;
        if (wasSelected) SelectedTab = Tabs[index - 1];   // onglet de gauche (« Réseaux à proximité » au pire)
        UpdateAddState();
        OnPropertyChanged(nameof(CurrentTest));

        try { await ((IAsyncDisposable)tab).DisposeAsync(); }   // arrêt propre des sondes de l'onglet
        catch (Exception ex) { Trace.TraceError("PacketWatch UI : fermeture d'onglet : {0}", ex); }
        UpdateNearbyTargets();
    }

    // ── « Tester » depuis Réseaux à proximité ────────────────────────────

    /// <summary>
    /// « Tester » (cible ou « Tester la passerelle ») : nouvel onglet avec la carte correspondante imposée
    /// (<see cref="InterfaceCatalog.Find"/>) ; carte introuvable → automatique + avertissement dans l'onglet ;
    /// même destination + même carte déjà ouverte → bascule sur l'onglet existant.
    /// </summary>
    public async Task TestNearbyAsync(NearbyTestRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_disposed || string.IsNullOrWhiteSpace(request.Destination)) return;

        string? notice = null;
        SourceInterface? card = null;
        if (!string.IsNullOrWhiteSpace(request.InterfaceName) && _interfaces.SupportsSelection)
        {
            card = InterfaceCatalog.Find(ActiveCards(), request.InterfaceName);
            if (card is null) notice = Lang.T($"Carte « {request.InterfaceName} » introuvable : interface automatique utilisée.",
                $"Network card “{request.InterfaceName}” not found: automatic interface used.");
        }

        if (FindTestTab(request.Destination, card) is { } existing)
        {
            SelectedTab = existing;
            return;
        }

        var tab = OpenTestTab(request.Destination, card, notice);
        if (tab is null) return;   // limite atteinte : « Réseaux à proximité » reste affiché, avertissement
        await tab.StartNowAsync();
    }

    /// <summary>« Tester » sans carte (compatibilité lot 17) : destination en automatique.</summary>
    public Task TestTargetAsync(string destination) => TestNearbyAsync(new NearbyTestRequest(destination, null));

    private IReadOnlyList<SourceInterface> ActiveCards()
    {
        try { return _interfaces.GetActive(); }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : liste des cartes : {0}", ex);
            return [];
        }
    }

    // ── Ligne de commande (§6.4) ─────────────────────────────────────────

    /// <summary>Avertissements de la ligne de commande et de la barre des onglets (limite atteinte) : affichés sans bloquer.</summary>
    [ObservableProperty] public partial string? Notice { get; set; }
    [ObservableProperty] public partial string? NoticeTooltip { get; set; }

    /// <summary>Options de la ligne de commande appliquées à tous les onglets (rappel au survol de l'avertissement).</summary>
    [ObservableProperty] public partial string IntervalTooltip { get; set; } = "";

    /// <summary>Applique les options de lancement. À appeler avant l'ouverture de la fenêtre.</summary>
    public void ApplyCommandLine(CommandLineOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        _draftDestination = options.Destination?.Trim() ?? "";
        if (options.IntervalSpecified) Shared.IntervalMs = options.IntervalMs;
        Shared.TimeoutMs = options.TimeoutMs;
        Shared.Family = options.Family;
        Shared.PathEnabled = !options.NoPath;
        Shared.PingDotNet = options.PingDotNet;
        Shared.HostEnabled = !options.NoHost;

        var messages = new List<string>(options.Warnings);
        _commandLineInterface = options.Interface is { } wanted ? FindInterface(wanted, messages) : null;
        IntervalTooltip = BuildIntervalTooltip();
        OnPropertyChanged(nameof(Destination));
        if (options.ShowHelp) messages.Insert(0, Lang.T("Aide de la ligne de commande : survolez ce message.",
            "Command-line help: hover over this message."));
        if (messages.Count == 0)
        {
            Notice = NoticeTooltip = null;
            return;
        }

        Notice = messages.Count == 1 ? messages[0] : Lang.T($"{messages[0]} (+{messages.Count - 1} autre(s), survolez pour le détail)",
            $"{messages[0]} (+{messages.Count - 1} more, hover for details)");
        NoticeTooltip = string.Join(Environment.NewLine, messages) + Environment.NewLine + Environment.NewLine + CommandLineOptions.Usage;
    }

    /// <summary>Carte imposée par <c>--interface</c> (lot 25), <c>null</c> = automatique.</summary>
    public SourceInterface? SourceInterface => _commandLineInterface;

    /// <summary>Recherche la carte de <c>--interface</c> ; inconnue ou plateforme sans choix → avertissement, automatique.</summary>
    private SourceInterface? FindInterface(string wanted, List<string> messages)
    {
        if (!_interfaces.SupportsSelection)
        {
            messages.Add(Lang.T("Choix de la carte non disponible sous Linux : --interface ignoré, interface automatique utilisée.",
                "Choosing the network card is not available on Linux: --interface ignored, automatic interface used."));
            return null;
        }

        var cards = ActiveCards();
        var card = InterfaceCatalog.Find(cards, wanted);
        if (card is not null) return card;

        var available = cards.Count == 0 ? Lang.T("aucune carte active",
            "no active network card") : string.Join(", ", cards.Select(InterfaceCatalog.Describe));
        messages.Add(Lang.T($"Carte « {wanted} » inconnue : interface automatique utilisée. Cartes disponibles : {available}.",
            $"Unknown network card “{wanted}”: automatic interface used. Available cards: {available}."));
        return null;
    }

    /// <summary>
    /// Destination en ligne de commande : ouvre directement un onglet de test (carte de <c>--interface</c>) et le démarre.
    /// À appeler une fois la fenêtre affichée.
    /// </summary>
    public async Task StartFromCommandLineAsync()
    {
        if (string.IsNullOrWhiteSpace(_draftDestination) || _disposed) return;
        var tab = OpenTestTab(_draftDestination, _commandLineInterface);
        if (tab is not null) await tab.StartNowAsync();
    }

    private string BuildIntervalTooltip()
    {
        var extras = new List<string>();
        if (Shared.TimeoutMs != ProbeOptions.DefaultTimeoutMs) extras.Add($"timeout {Shared.TimeoutMs} ms");
        if (Shared.Family == AddressFamilyPreference.IPv4Only) extras.Add(Lang.T("IPv4 forcé", "IPv4 forced"));
        if (Shared.Family == AddressFamilyPreference.IPv6Only) extras.Add(Lang.T("IPv6 forcé", "IPv6 forced"));
        if (!Shared.PathEnabled) extras.Add(Lang.T("chemin réseau désactivé", "network path disabled"));
        if (!Shared.HostEnabled) extras.Add(Lang.T("relevé du poste désactivé", "computer monitoring disabled"));
        if (_commandLineInterface is not null) extras.Add(Lang.T($"carte imposée : {_commandLineInterface.Name}",
            $"forced card: {_commandLineInterface.Name}"));
        if (Shared.PingDotNet) extras.Add(Lang.T("envoi .NET forcé", ".NET sending forced"));
        return extras.Count == 0
            ? Lang.T("Intervalle entre deux pings", "Interval between two pings")
            : Lang.T($"Intervalle entre deux pings · {string.Join(" · ", extras)} (ligne de commande)",
                $"Interval between two pings · {string.Join(" · ", extras)} (command line)");
    }

    // ── Compatibilité : onglet de test courant ───────────────────────────

    /// <summary>Destination de l'onglet de test courant ; sans onglet, celle du prochain « Démarrer ».</summary>
    public string Destination
    {
        get => CurrentTest?.Destination ?? _draftDestination;
        set
        {
            if (CurrentTest is { } tab) tab.Destination = value ?? "";
            else _draftDestination = value ?? "";
            OnPropertyChanged();
        }
    }

    /// <summary>Erreur de démarrage de l'onglet de test courant.</summary>
    public string? DestinationError => CurrentTest?.DestinationError;

    /// <summary>Format proposé à la prochaine ouverture de la fenêtre d'export (dernier choix, tous onglets).</summary>
    public ExportFileFormat ExportFormat => Shared.ExportFormat;

    /// <summary>« Démarrer » de l'onglet de test courant ; sans onglet de test, en ouvre un (carte de <c>--interface</c>).</summary>
    [RelayCommand]
    private async Task StartAsync()
    {
        var tab = CurrentTest ?? OpenTestTab(_draftDestination, _commandLineInterface);
        if (tab is null) return;
        if (tab.StartCommand.CanExecute(null)) await tab.StartCommand.ExecuteAsync(null);
    }

    /// <summary>« Exporter les données » de l'onglet de test courant.</summary>
    [RelayCommand]
    private async Task ExportAsync()
    {
        if (CurrentTest is { } tab && tab.ExportCommand.CanExecute(null)) await tab.ExportCommand.ExecuteAsync(null);
    }

    // ── Libellés d'export (partagés par les onglets) ─────────────────────

    /// <summary>« Export enregistré : x.xlsx (1 234 lignes) », « … x_1.csv … (3 fichiers) + résumé .txt (…) ».</summary>
    internal static string SavedMessage(ExportResult result)
    {
        var data = result.Files.Where(f => !f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)).ToArray();
        var hasSummary = data.Length < result.Files.Count;
        var names = data.Length > 1
            ? Lang.T($"{System.IO.Path.GetFileName(data[0])} … ({data.Length} fichiers)",
                $"{System.IO.Path.GetFileName(data[0])} … ({data.Length} files)")
            : System.IO.Path.GetFileName(data.Length > 0 ? data[0] : result.Files[0]);
        return Lang.T($"Export enregistré : {names}", $"Export saved: {names}") + (hasSummary ? Lang.T(" + résumé .txt", " + .txt summary") : "")
               + Lang.T($" ({DisplayFormat.Count(result.RowsWritten)} lignes)",
                   $" ({DisplayFormat.Count(result.RowsWritten)} rows)");
    }

    internal static string ExportErrorMessage(ExportError error) => error switch
    {
        ExportError.TooManyRows => Lang.T("Export impossible : l'onglet « Données » dépasse la limite d'Excel. Réduisez la période ou décochez « Données brutes ».",
            "Export failed: the “Data” sheet exceeds the Excel limit. Shorten the period or clear “Raw data”."),
        ExportError.AccessDenied => Lang.T("Export impossible : accès refusé à ce dossier ou à ce fichier.",
            "Export failed: access to this folder or file is denied."),
        ExportError.DiskFull => Lang.T("Export impossible : le disque est plein.", "Export failed: the disk is full."),
        ExportError.IoError => Lang.T("Export impossible : erreur d'écriture du fichier (ouvert dans Excel ?).",
            "Export failed: could not write the file (is it open in Excel?)."),
        ExportError.NothingToExport => Lang.T("Rien à exporter avec ce contenu et cette période.",
            "Nothing to export with this content and this period."),
        _ => Lang.T("Export impossible : erreur inattendue.", "Export failed: unexpected error."),
    };

    // ── Erreurs et fermeture ─────────────────────────────────────────────

    /// <summary>
    /// Exception interceptée par le filet de sécurité du thread UI (§7) : déjà journalisée par l'appelant,
    /// seul un message court s'affiche (onglet de test courant, sinon barre des onglets). À appeler sur le thread UI.
    /// </summary>
    public void ReportUnhandledError()
    {
        if (_disposed) return;
        if (SelectedTab is MultiTargetTabViewModel multi) multi.ReportUnhandledError();
        else if (CurrentTest is { } tab) tab.ReportUnhandledError();
        else Notice = Lang.T($"{DateTime.Now:HH:mm:ss} — Erreur inattendue, l'application continue.",
            $"{DateTime.Now:HH:mm:ss} — Unexpected error, the application keeps running.");
    }

    /// <summary>Fermeture de la fenêtre : arrêt propre de toutes les sessions (§6.3), en parallèle. Idempotent.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        ClearPendingClose();
        UpdateAddState();

        var tabs = Tabs.OfType<TestTabViewModel>().ToArray();
        foreach (var t in tabs)
        {
            t.PropertyChanged -= OnTestTabChanged;
            t.StartRequested -= OnTestStartRequested;
        }

        var multis = Tabs.OfType<MultiTargetTabViewModel>().ToArray();
        foreach (var m in multis) m.StartRequested -= OnTestStartRequested;
        foreach (var t in Tabs) t.PropertyChanged -= OnExportableTabChanged;
        CancelExportAllInternal();

        Nearby.Dispose();
        try
        {
            await Task.WhenAll(tabs.Select(t => t.DisposeAsync().AsTask()).Concat(multis.Select(m => m.DisposeAsync().AsTask()))
                                              .Concat(Tabs.OfType<ServiceTabViewModel>().Select(s => s.DisposeAsync().AsTask())));
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : fermeture : {0}", ex);
        }
    }
}

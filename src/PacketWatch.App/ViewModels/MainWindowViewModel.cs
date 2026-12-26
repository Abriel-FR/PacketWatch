using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PacketWatch.App.Settings;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Export;
using PacketWatch.Core.Host;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Discovery;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Saving;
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
/// Fenêtre principale (dossier §6.1, §6.3 ; lot 26, plan V3 §A1) : liste d'onglets. « Accueil » (affiché au
/// lancement) et « Wi-Fi », toujours en premier, puis un onglet par test (<see cref="TestTabViewModel"/>, <see cref="MaxTestTabs"/> au plus),
/// puis « + » (nouveau test). Chaque onglet porte sa session ; les options de la ligne de commande, le format d'export, la largeur du panneau de droite
/// sont communs (<see cref="Shared"/>).
/// </summary>
/// <remarks>
/// Les membres <see cref="Destination"/>, <see cref="StartCommand"/>, <see cref="ExportCommand"/>, <see cref="DestinationError"/>
/// s'appliquent à l'onglet de test courant (<see cref="CurrentTest"/>) : compatibilité avec la ligne de commande et les
/// tests des lots précédents (sans onglet de test, « Démarrer » en ouvre un).
/// </remarks>
public sealed partial class MainWindowViewModel : ObservableObject, IAsyncDisposable
{
    /// <summary>Onglets de test au plus.</summary>
    public const int MaxTestTabs = 6;

    internal static string TabLimitMessage => Lang.T("6 onglets de test au plus : fermez un onglet pour en ouvrir un autre.",
        "6 test tabs at most: close a tab to open another one.");

    /// <summary>Page GitHub du guide utilisateur, dans la langue affichée : secours du bouton « ? » si le guide inclus ne peut pas être écrit.</summary>
    internal static string GuideUrl => "https://github.com/Abriel-FR/PacketWatch/blob/main/docs/" + UserGuide.FileName;

    private readonly Action<string>? _openUri;
    private readonly Action<UiLanguage>? _switchLanguage;
    private readonly Func<string?>? _writeGuide;
    private readonly Func<Task<string?>>? _pickTestFile;
    private readonly TestTabServices _services;
    private readonly IInterfaceCatalog _interfaces;
    private bool _disposed;
    private bool _keepsReadings;   // changement de langue : relevés repris, pas relancés
    private string _draftDestination = "";
    private SourceInterface? _commandLineInterface;   // --interface (lot 25) ; null = automatique
    private TestTabViewModel? _lastTest;              // dernier onglet de test affiché (route examinée à l'accueil)

    /// <param name="factory">Fabrique de sessions du Core.</param>
    /// <param name="postToUi">Planifie une action sur le thread UI (<c>Dispatcher.UIThread.Post</c>, jamais <c>Invoke</c>).</param>
    /// <param name="showExport">Ouvre la fenêtre d'export en modal (fournie par l'App) et rend l'issue, <c>null</c> si annulé ;
    /// <c>null</c> désactive « Exporter les données ».</param>
    /// <param name="nearbyTargets">Lot 17 : relevé des appareils de l'accueil ; <c>null</c> → <see cref="NearbyDefaults.CreateTargetsProvider"/>.</param>
    /// <param name="wifiScanner">Lot 17 : analyse Wi-Fi ; <c>null</c> → <see cref="NearbyDefaults.CreateWifiScanner"/>.</param>
    /// <param name="openUri">Ouvre un lien <c>ms-settings:</c> ou <c>https:</c> (fourni par l'App).</param>
    /// <param name="interfaces">Lot 25 / 26 : cartes de la liste « Interface » et de <c>--interface</c> ; <c>null</c> → <see cref="MonitoringSessionFactoryDefaults.Interfaces"/>.</param>
    /// <param name="pickFolder">Lot 32 : boîte native de choix d'un dossier (« Tout exporter… »), <c>null</c> si annulé ;
    /// <c>null</c> désactive « Tout exporter… ».</param>
    /// <param name="switchLanguage">Sprint 2 : affiche la fenêtre dans la langue demandée (fourni par l'App).</param>
    /// <param name="writeGuide">Écrit le guide inclus et rend son chemin, <c>null</c> en cas d'échec (fourni par l'App).</param>
    /// <param name="serviceTester">Sprint 4 : ligne « Service » des onglets de test ; <c>null</c> → <c>new ServiceTester()</c>.</param>
    /// <param name="pickSavePath">Sprint 5 : boîte native d'enregistrement d'un test (nom proposé), <c>null</c> si annulé ;
    /// <c>null</c> désactive « Enregistrer ».</param>
    /// <param name="pickTestFile">Sprint 5 : boîte native de choix d'un test à rouvrir, <c>null</c> si annulé ; <c>null</c> désactive « Ouvrir » et « Comparer ».</param>
    /// <param name="deviceDiscovery">Sprint 7 : recherche des appareils ; <c>null</c> → recherche réelle avec le relevé réel des cibles, aucune avec un relevé fourni.</param>
    /// <param name="routeTracer">Recherche de l'endroit où un port est bloqué ; <c>null</c> → <c>new ServiceRouteTracer()</c>.</param>
    /// <param name="routerReplies">Règle du pare-feu Windows pour cette recherche ; <c>null</c> → <c>new RouterReplyPermission()</c>.</param>
    /// <param name="connectionChecker">État de la connexion à l'accueil ; <c>null</c> → contrôle réel avec le relevé réel des cibles, aucun avec un relevé fourni.</param>
    /// <param name="recentTests">Derniers tests ; <c>null</c> → liste gardée en mémoire seulement.</param>
    /// <param name="knownDevices">Appareils déjà vus ; <c>null</c> → liste gardée en mémoire seulement.</param>
    /// <param name="previous">Changement de langue : ViewModel remplacé, dont l'onglet affiché, la saisie et les relevés terminés sont repris ; <c>null</c> au lancement.</param>
    public MainWindowViewModel(IMonitoringSessionFactory factory, Action<Action> postToUi,
                               Func<ExportViewModel, Task<ExportResult?>>? showExport = null,
                               INearbyTargetsProvider? nearbyTargets = null, IWifiScanner? wifiScanner = null,
                               Action<string>? openUri = null, IInterfaceCatalog? interfaces = null,
                               Func<Task<string?>>? pickFolder = null,
                               Action<UiLanguage>? switchLanguage = null, Func<string?>? writeGuide = null,
                               IServiceTester? serviceTester = null,
                               Func<string, Task<string?>>? pickSavePath = null, Func<Task<string?>>? pickTestFile = null,
                               IDeviceDiscovery? deviceDiscovery = null,
                               IServiceRouteTracer? routeTracer = null, IRouterReplyPermission? routerReplies = null,
                               IConnectionChecker? connectionChecker = null, RecentTestsStore? recentTests = null,
                               KnownDevicesStore? knownDevices = null, MainWindowViewModel? previous = null)
    {
        _pickTestFile = pickTestFile;
        _switchLanguage = switchLanguage;
        _writeGuide = writeGuide;
        _pickFolder = pickFolder;
        _openUri = openUri;
        _interfaces = interfaces ?? MonitoringSessionFactoryDefaults.Interfaces;
        var intervals = ProbeOptions.AllowedIntervalsMs.Select(ms => new IntervalOption(ms)).ToArray();
        var targets = nearbyTargets ?? NearbyDefaults.CreateTargetsProvider();
        var wifi = wifiScanner ?? NearbyDefaults.CreateWifiScanner();
        Nearby = new NearbyViewModel(targets, TestNearbyAsync,
            deviceDiscovery ?? (nearbyTargets is null ? NearbyDefaults.CreateDeviceDiscovery() : null), knownDevices);
        Wifi = new WifiViewModel(wifi, TestNearbyAsync, openUri, OtherRoute);
        Home = new HomeViewModel(Nearby,
            new ConnectionViewModel(connectionChecker ?? (nearbyTargets is null ? NearbyDefaults.CreateConnectionChecker() : null)),
            new RecentTestsViewModel(recentTests ?? new RecentTestsStore(null), RestartAsync, OpenTestFileAsync, IsRunning),
            _interfaces, (destination, card) => TestAsync(destination, card));
        var exporter = new CsvExporter();
        var report = new XlsxReportExporter(exporter, StabilityThresholds.Default);
        var capture = new NearbyExportCapture(targets, wifi, () => Nearby.LastTargets, () => Wifi.LastWifi);
        _services = new TestTabServices(factory, postToUi, showExport, exporter, report, capture, _interfaces, Shared, intervals,
                                        serviceTester ?? new ServiceTester(), routeTracer ?? new ServiceRouteTracer(),
                                        routerReplies ?? new RouterReplyPermission(), pickSavePath);

        HomeTab = new HomeTabViewModel(Home);
        WifiTab = new WifiTabViewModel(Wifi);
        Tabs.Add(HomeTab);
        Tabs.Add(WifiTab);
        IntervalTooltip = BuildIntervalTooltip();
        UpdateAddState();
        if (previous is null) SelectedTab = HomeTab;   // ouvert au lancement (relevés lancés)
        else TakeOver(previous);
    }

    /// <summary>Reprend l'affichage de <paramref name="previous"/> dans la langue courante ; seuls les relevés qu'il n'a pas terminés sont relancés.</summary>
    private void TakeOver(MainWindowViewModel previous)
    {
        // L'accueil d'abord : l'onglet Wi-Fi sans carte décrit la connexion d'après lui.
        var isHomeReady = Home.TakeOver(previous.Home);
        var isWifiReady = Wifi.TakeOver(previous.Wifi);
        var isWifi = ReferenceEquals(previous.SelectedTab, previous.WifiTab);
        _keepsReadings = isWifi ? isWifiReady : isHomeReady;
        SelectedTab = isWifi ? WifiTab : HomeTab;
        _keepsReadings = false;
    }

    /// <summary>Connexion du poste, pour l'onglet Wi-Fi sans carte : le contrôle de l'accueil, ou à défaut la liste des appareils (sans le débit).</summary>
    private OtherRoute? OtherRoute()
    {
        var report = Home.Connection.Report;
        if ((report?.Route ?? Nearby.LastTargets?.Route) is not { } route) return null;
        var gateway = report?.Gateway.Address ?? Nearby.LastTargets?.Targets.FirstOrDefault(t => t.Roles.HasFlag(TargetRoles.Gateway))?.Address;
        var card = DisplayFormat.InterfaceLabel(route);
        var speed = HostText.Speed(report?.SpeedBitsPerSecond);
        return new OtherRoute(speed is null ? card : $"{card}, {speed}", route.InterfaceName, route.Kind == InterfaceKind.Ethernet, gateway?.ToString());
    }

    /// <summary>Bouton « ? » : ouvre le guide utilisateur dans le navigateur.</summary>
    [RelayCommand]
    private void OpenGuide() => _openUri?.Invoke(_writeGuide?.Invoke() ?? GuideUrl);

    // ── Langue (sprint 2) ────────────────────────────────────────────────

    /// <summary>Langue affichée : mot en évidence sur le bouton « ENG / FR ».</summary>
    public bool IsEnglish { get; } = Lang.IsEnglish;

    public string LanguageTooltip { get; } = Lang.T("Passer l'application en anglais", "Switch the application to French");

    /// <summary>
    /// Bouton « ENG / FR » : la fenêtre passe aussitôt à l'autre langue. Avec un onglet de test ou de comparaison ouvert, rien n'est
    /// interrompu : le choix est enregistré pour le prochain lancement (un second clic l'annule).
    /// </summary>
    [RelayCommand]
    private void ToggleLanguage()
    {
        if (_disposed) return;
        var displayed = IsEnglish ? UiLanguage.English : UiLanguage.French;
        var other = IsEnglish ? UiLanguage.French : UiLanguage.English;
        if (Tabs.All(t => !t.IsClosable))
        {
            Shared.Language = other;
            _switchLanguage?.Invoke(other);
            return;
        }

        Shared.Language = Shared.Language == displayed ? other : displayed;
        NoticeTooltip = null;
        Notice = Shared.Language == displayed
            ? Lang.T("Changement de langue annulé.", "Language change canceled.")
            : Lang.T("L'anglais sera utilisé au prochain lancement : vos onglets restent ouverts.",
                     "French will be used at the next launch: your tabs stay open.");
    }

    // ── Onglets ──────────────────────────────────────────────────────────

    /// <summary>« Accueil », « Wi-Fi », puis les onglets de test dans l'ordre d'ouverture.</summary>
    public ObservableCollection<TabViewModel> Tabs { get; } = [];

    /// <summary>Onglet « Accueil » (toujours <c>Tabs[0]</c>).</summary>
    public HomeTabViewModel HomeTab { get; }

    /// <summary>Onglet « Wi-Fi » (toujours <c>Tabs[1]</c>).</summary>
    public WifiTabViewModel WifiTab { get; }

    /// <summary>Contenu de l'onglet « Accueil ».</summary>
    public HomeViewModel Home { get; }

    /// <summary>Appareils du réseau, à l'accueil.</summary>
    public NearbyViewModel Nearby { get; }

    /// <summary>Contenu de l'onglet « Wi-Fi ».</summary>
    public WifiViewModel Wifi { get; }

    /// <summary>Onglets de test, dans l'ordre.</summary>
    public IReadOnlyList<TestTabViewModel> TestTabs => [.. Tabs.OfType<TestTabViewModel>()];

    /// <summary>Réglages communs à tous les onglets de test.</summary>
    public TestTabShared Shared { get; } = new();

    [ObservableProperty] public partial TabViewModel? SelectedTab { get; set; }

    /// <summary>Onglet de test affiché, sinon le dernier affiché (ou le dernier ouvert) ; <c>null</c> sans onglet de test.</summary>
    public TestTabViewModel? CurrentTest =>
        SelectedTab as TestTabViewModel
        ?? (_lastTest is not null && Tabs.Contains(_lastTest) ? _lastTest : Tabs.OfType<TestTabViewModel>().LastOrDefault());

    /// <summary>« + » actif : moins de <see cref="MaxTestTabs"/> onglets de test.</summary>
    [ObservableProperty] public partial bool CanAddTest { get; private set; }

    /// <summary>Infobulle du bouton « Ouvrir » (explication de la limite quand il est grisé).</summary>
    [ObservableProperty] public partial string OpenTestTooltip { get; private set; } = "";

    /// <summary>Infobulle de « + » (explication de la limite quand il est grisé).</summary>
    [ObservableProperty] public partial string AddTestTooltip { get; private set; } = "";

    partial void OnSelectedTabChanged(TabViewModel? oldValue, TabViewModel? newValue)
    {
        if (oldValue is not null) oldValue.IsSelected = false;
        if (newValue is not null) newValue.IsSelected = true;
        if (newValue is TestTabViewModel test) _lastTest = test;
        OnPropertyChanged(nameof(CurrentTest));
        OnPropertyChanged(nameof(Destination));
        OnPropertyChanged(nameof(DestinationError));
        if (_disposed) return;

        // Relevés en cours annulés à la sortie de l'onglet.
        if (ReferenceEquals(oldValue, HomeTab)) Home.Deactivate();
        else if (ReferenceEquals(oldValue, WifiTab)) Wifi.Deactivate();

        if (_keepsReadings) return;
        if (ReferenceEquals(newValue, HomeTab)) _ = ActivateAsync(ActivateHomeAsync);
        else if (ReferenceEquals(newValue, WifiTab)) _ = ActivateAsync(Wifi.ActivateAsync);
    }

    private Task ActivateHomeAsync()
    {
        NoteRecent(TestTabs);   // durée et perte des tests en cours
        return Home.ActivateAsync(CurrentTest?.DisplayedSession?.Info?.TargetAddress);
    }

    private static async Task ActivateAsync(Func<Task> activate)
    {
        try
        {
            await activate();
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : ouverture d'un onglet : {0}", ex);
        }
    }

    [RelayCommand]
    private void SelectTab(TabViewModel? tab)
    {
        if (tab is not null && Tabs.Contains(tab)) SelectedTab = tab;
    }

    /// <summary>« + » : onglet vide (automatique), focus sur la destination.</summary>
    [RelayCommand(CanExecute = nameof(CanAddTest))]
    private void NewTest()
    {
        var tab = OpenTestTab("", null);
        if (tab is not null) tab.WantsFocus = true;
    }

    private bool CanOpenTest() => CanAddTest && _pickTestFile is not null;

    /// <summary>« Ouvrir » : rouvre un test enregistré, dans un nouvel onglet.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenTest))]
    private async Task OpenTestAsync()
    {
        if (_pickTestFile is null) return;
        string? path;
        try
        {
            path = await _pickTestFile();
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : choix d'un test à rouvrir : {0}", ex);
            return;
        }

        if (path is null || _disposed) return;   // boîte annulée
        Notice = NoticeTooltip = null;
        await OpenTestFileAsync(path);
    }

    /// <summary>Rouvre le test de <paramref name="path"/> ; <c>null</c> avec un avertissement s'il est illisible ou si la limite est atteinte.</summary>
    internal async Task<TestTabViewModel?> OpenTestFileAsync(string path)
    {
        var reading = await Task.Run(() => TestFile.Read(path));
        if (_disposed) return null;
        if (reading.Session is not { } session)
        {
            Notice = ReadingErrorMessage(reading.Error, path);
            NoticeTooltip = Notice + Environment.NewLine + path;
            return null;
        }

        var tab = OpenTestTab(session.Options.Destination, null);
        tab?.Reopen(session);
        return tab;
    }

    internal static string ReadingErrorMessage(TestFileError error, string path)
    {
        var name = System.IO.Path.GetFileName(path);
        return error switch
        {
            TestFileError.CannotRead => Lang.T($"Impossible de lire « {name} ».", $"Could not read “{name}”."),
            TestFileError.NewerVersion => Lang.T($"« {name} » vient d'une version plus récente de PacketWatch.",
                $"“{name}” comes from a newer version of PacketWatch."),
            _ => Lang.T($"« {name} » n'est pas un test PacketWatch, ou le fichier est abîmé.",
                $"“{name}” is not a PacketWatch test, or the file is damaged."),
        };
    }

    // ── Comparaison (sprint 6) ───────────────────────────────────────────

    private bool CanCompare() => _pickTestFile is not null;

    /// <summary>« Comparer » : nouvel onglet de comparaison. Il n'envoie rien : la limite des onglets de test ne le concerne pas.</summary>
    [RelayCommand(CanExecute = nameof(CanCompare))]
    private void Compare()
    {
        if (_disposed || _pickTestFile is null) return;
        var tab = new ComparisonTabViewModel(_pickTestFile);
        Tabs.Add(tab);
        SelectedTab = tab;
    }

    /// <summary>
    /// Ouvre un onglet de test (sélectionné) après les onglets existants ; <c>null</c> si la limite est atteinte
    /// (avertissement dans la barre des onglets).
    /// </summary>
    public TestTabViewModel? OpenTestTab(string? destination, SourceInterface? card, string? notice = null)
    {
        if (_disposed) return null;
        if (TestTabs.Count >= MaxTestTabs)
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
        if (e.PropertyName is nameof(TestTabViewModel.IsActive) or nameof(TestTabViewModel.DisplayedSession) or nameof(TestTabViewModel.SavedPath)
            && sender is TestTabViewModel tab)
        {
            NoteRecent([tab]);
        }
        if (e.PropertyName == nameof(TestTabViewModel.DestinationError) && ReferenceEquals(sender, CurrentTest))
        {
            OnPropertyChanged(nameof(DestinationError));
        }
    }

    private void OnTestStartRequested(object? sender, EventArgs e) => Notice = NoticeTooltip = null;

    private void UpdateAddState()
    {
        var count = TestTabs.Count;
        CanAddTest = !_disposed && count < MaxTestTabs;
        AddTestTooltip = CanAddTest ? Lang.T("Nouveau test (nouvel onglet)", "New test (new tab)") : TabLimitMessage;
        OpenTestTooltip = CanAddTest ? Lang.T("Ouvrir un test enregistré", "Open a saved test") : TabLimitMessage;
        NewTestCommand.NotifyCanExecuteChanged();
        OpenTestCommand.NotifyCanExecuteChanged();
        if (CanAddTest && Notice == TabLimitMessage) Notice = NoticeTooltip = null;
        UpdateExportAllState();
    }

    /// <summary>« Voir le test » de l'accueil : cibles des onglets de test actifs.</summary>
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

    /// <summary>Onglet dont la fermeture attend une réponse (« Enregistrer », « Exporter », « Fermer quand même », « Annuler »).</summary>
    [ObservableProperty] public partial TestTabViewModel? PendingClose { get; private set; }

    [ObservableProperty] public partial string PendingCloseText { get; private set; } = "";

    /// <summary>Bouton « Exporter » du bandeau.</summary>
    [ObservableProperty] public partial bool PendingCloseCanExport { get; private set; }

    /// <summary>Croix : test en cours ou ni enregistré ni exporté → confirmation ; sinon fermeture immédiate.</summary>
    [RelayCommand]
    private async Task CloseTabAsync(TabViewModel? tab)
    {
        if (tab is ComparisonTabViewModel && !_disposed)
        {
            var index = Tabs.IndexOf(tab);
            if (index < 0) return;
            Tabs.RemoveAt(index);
            if (ReferenceEquals(SelectedTab, tab)) SelectLeftOf(index);
            return;
        }

        if (tab is not TestTabViewModel test || !Tabs.Contains(test) || _disposed) return;
        if (!test.NeedsCloseConfirmation)
        {
            await RemoveTabAsync(test);
            return;
        }

        SelectedTab = test;
        PendingCloseText = test.IsActive
            ? Lang.T($"Le test « {test.Title} » est en cours et ses résultats n'ont pas été exportés ni enregistrés. Fermer l'onglet arrête le test.",
                $"The test “{test.Title}” is running and its results have not been exported or saved. Closing the tab stops the test.")
            : Lang.T($"Les résultats du test « {test.Title} » n'ont pas été exportés ni enregistrés.",
                $"The results of the test “{test.Title}” have not been exported or saved.");
        PendingCloseCanExport = true;
        PendingClose = test;
        UpdateCloseCommands();
    }

    private bool CanConfirmCloseExport() => PendingClose is { CanExportNow: true };

    /// <summary>« Exporter » : fenêtre d'export de l'onglet du test, fermeture si un fichier a été enregistré.</summary>
    [RelayCommand(CanExecute = nameof(CanConfirmCloseExport))]
    private async Task ConfirmCloseExportAsync()
    {
        if (PendingClose is not { } tab) return;
        var saved = await tab.ExportAndReportAsync();
        if (!saved || !ReferenceEquals(PendingClose, tab)) return;   // annulé ou échec : l'onglet reste, la confirmation aussi
        ClearPendingClose();
        await RemoveTabAsync(tab);
    }

    private bool CanConfirmCloseSave() => PendingClose is { CanSaveNow: true };

    /// <summary>« Enregistrer » : fermeture si le fichier est écrit.</summary>
    [RelayCommand(CanExecute = nameof(CanConfirmCloseSave))]
    private async Task ConfirmCloseSaveAsync()
    {
        if (PendingClose is not { } tab) return;
        var saved = await tab.SaveAndReportAsync();
        if (!saved || !ReferenceEquals(PendingClose, tab)) return;   // annulé ou échec : l'onglet reste, la confirmation aussi
        ClearPendingClose();
        await RemoveTabAsync(tab);
    }

    /// <summary>« Fermer quand même ».</summary>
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
        ConfirmCloseSaveCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Onglet à gauche de celui qui vient d'être fermé ; l'accueil s'il n'en reste pas.</summary>
    private void SelectLeftOf(int index) => SelectedTab = Tabs[index - 1] is { IsClosable: true } left ? left : HomeTab;

    private async Task RemoveTabAsync(TestTabViewModel tab)
    {
        var index = Tabs.IndexOf(tab);
        if (index < 0) return;
        if (ReferenceEquals(PendingClose, tab)) ClearPendingClose();

        NoteRecent([tab]);
        tab.PropertyChanged -= OnTestTabChanged;
        tab.StartRequested -= OnTestStartRequested;
        tab.PropertyChanged -= OnExportableTabChanged;
        var wasSelected = ReferenceEquals(SelectedTab, tab);
        Tabs.RemoveAt(index);
        if (ReferenceEquals(_lastTest, tab)) _lastTest = null;
        if (wasSelected) SelectLeftOf(index);
        UpdateAddState();
        OnPropertyChanged(nameof(CurrentTest));

        try { await tab.DisposeAsync(); }   // arrêt propre des sondes de l'onglet
        catch (Exception ex) { Trace.TraceError("PacketWatch UI : fermeture d'onglet : {0}", ex); }
        UpdateNearbyTargets();
    }

    // ── « Tester » depuis l'accueil et l'onglet « Wi-Fi » ───────────────

    /// <summary>
    /// « Tester » (cible ou « Tester la passerelle ») : nouvel onglet avec la carte correspondante imposée
    /// (<see cref="InterfaceCatalog.Find"/>) ; carte introuvable → automatique + avertissement dans l'onglet ;
    /// même destination + même carte déjà ouverte → bascule sur l'onglet existant.
    /// </summary>
    public async Task TestNearbyAsync(NearbyTestRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_disposed || string.IsNullOrWhiteSpace(request.Destination)) return;

        var card = FindCard(request.InterfaceName, out var notice);
        if (FindTestTab(request.Destination, card) is { } existing)
        {
            SelectedTab = existing;
            return;
        }

        var tab = OpenTestTab(request.Destination, card, notice);
        if (tab is null) return;   // limite atteinte : l'onglet reste affiché, avertissement
        await tab.StartNowAsync();
    }

    /// <summary>Carte nommée ; <c>null</c> = automatique, avec un avertissement si elle a disparu.</summary>
    private SourceInterface? FindCard(string? name, out string? notice)
    {
        notice = null;
        if (string.IsNullOrWhiteSpace(name) || !_interfaces.SupportsSelection) return null;
        var card = InterfaceCatalog.Find(ActiveCards(), name);
        if (card is null) notice = Lang.T($"Carte « {name} » introuvable : interface automatique utilisée.",
            $"Network card “{name}” not found: automatic interface used.");
        return card;
    }

    /// <summary>Teste la saisie de l'accueil, port compris ; un même test déjà en cours est affiché au lieu d'être doublé.</summary>
    private async Task TestAsync(string destination, SourceInterface? card, string? notice = null)
    {
        if (_disposed) return;
        if (TestTabs.FirstOrDefault(t => t.IsActive && t.ToRecent() is { } r
                && r.HasSameTarget(new RecentTest { Destination = destination, Card = card?.Name })) is { } running)
        {
            SelectedTab = running;
            return;
        }

        if (OpenTestTab(destination, card, notice) is { } tab) await tab.StartNowAsync();
    }

    // ── Derniers tests ───────────────────────────────────────────────────

    private void NoteRecent(IReadOnlyList<TestTabViewModel> tabs) => Home.Recent.Note([.. tabs.Select(t => t.ToRecent()).OfType<RecentTest>()]);

    private TestTabViewModel? FindRunning(RecentTest test) => TestTabs.FirstOrDefault(t => t.IsActive && t.ToRecent()?.IsSameTest(test) == true);

    private bool IsRunning(RecentTest test) => FindRunning(test) is not null;

    /// <summary>« Relancer » : même destination, même port, même carte ; « Voir le test » s'il est encore en cours.</summary>
    private Task RestartAsync(RecentTest test)
    {
        if (FindRunning(test) is { } running)
        {
            SelectedTab = running;
            return Task.CompletedTask;
        }

        var card = FindCard(test.Card, out var notice);
        return TestAsync(test.Destination, card, notice);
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
    /// Destination en ligne de commande : ouvre directement un onglet de test (carte de <c>--interface</c>) et le démarre. Un
    /// fichier <c>.pwtest</c> (« Ouvrir avec » de Windows) est rouvert.
    /// À appeler une fois la fenêtre affichée.
    /// </summary>
    public async Task StartFromCommandLineAsync()
    {
        if (string.IsNullOrWhiteSpace(_draftDestination) || _disposed) return;
        if (TestFile.HasExtension(_draftDestination))
        {
            var path = _draftDestination;
            _draftDestination = "";
            await OpenTestFileAsync(path);
            return;
        }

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
        if (CurrentTest is { } tab) tab.ReportUnhandledError();
        else Notice = Lang.T($"{DateTime.Now:HH:mm:ss} — Erreur inattendue, l'application continue.",
            $"{DateTime.Now:HH:mm:ss} — Unexpected error, the application keeps running.");
    }

    /// <summary>Fermeture de la fenêtre : arrêt propre de toutes les sessions (§6.3), en parallèle. Idempotent.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        NoteRecent(TestTabs);
        _disposed = true;
        ClearPendingClose();
        UpdateAddState();

        var tabs = Tabs.OfType<TestTabViewModel>().ToArray();
        foreach (var t in tabs)
        {
            t.PropertyChanged -= OnTestTabChanged;
            t.StartRequested -= OnTestStartRequested;
        }

        foreach (var t in Tabs) t.PropertyChanged -= OnExportableTabChanged;
        CancelExportAllInternal();

        Home.Dispose();
        Wifi.Dispose();
        try
        {
            await Task.WhenAll(tabs.Select(t => t.DisposeAsync().AsTask()));
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : fermeture : {0}", ex);
        }
    }
}

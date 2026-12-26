using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using PacketWatch.App.Diagnostics;
using PacketWatch.App.Settings;
using PacketWatch.App.ViewModels;
using PacketWatch.App.Views;
using PacketWatch.Core.Export;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Saving;
using PacketWatch.Core.Session;

namespace PacketWatch.App;

public sealed class App : Application
{
    private readonly SettingsStore _store = new();
    private MainWindowViewModel? _viewModel;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        // §7 : une exception non interceptée sur le thread UI (gestionnaire d'événement, rendu, async void…)
        // ne ferme pas l'outil : détail au journal, message court dans la barre d'état, le test continue.
        Dispatcher.UIThread.UnhandledException += OnUiUnhandledException;

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var settings = _store.Load();
            Lang.Use(settings.Language);   // avant tout texte affiché, avertissements de la ligne de commande compris
            desktop.MainWindow = CreateWindow(desktop, settings, startTest: true);
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// Fenêtre principale et son ViewModel, dans la langue courante. <paramref name="startTest"/> est faux après un changement
    /// de langue : la destination de la ligne de commande n'est pas relancée.
    /// </summary>
    private MainWindow CreateWindow(IClassicDesktopStyleApplicationLifetime desktop, AppSettings settings, bool startTest)
    {
        // §6.4 : une option invalide est signalée dans la fenêtre, jamais bloquante.
        var options = CommandLineOptions.Parse(desktop.Args);
        if (!startTest) options = options with { Destination = null };

        MainWindow? window = null;
        var vm = new MainWindowViewModel(
            MonitoringSessionFactoryDefaults.Create(new PingSenderPolicy(options.PingDotNet)),
            action => Dispatcher.UIThread.Post(action),
            export => window is null
                ? Task.FromResult<ExportResult?>(null)
                : new ExportWindow { DataContext = export }.ShowDialog<ExportResult?>(window),
            openUri: OpenUri,
            pickFolder: () => window is null ? Task.FromResult<string?>(null) : PickFolderAsync(window),            // lot 32
            switchLanguage: language => { if (window is not null) SwitchLanguage(desktop, window, language); },
            writeGuide: () => UserGuide.Write(UserGuide.DefaultFolder),
            pickSavePath: name => window is null ? Task.FromResult<string?>(null) : PickSavePathAsync(window, name),
            pickTestFile: () => window is null ? Task.FromResult<string?>(null) : PickTestFileAsync(window),
            recentTests: new RecentTestsStore(SettingsStore.DefaultFolder),
            knownDevices: new KnownDevicesStore(SettingsStore.DefaultFolder));
        vm.Shared.Restore(settings);   // la ligne de commande passe après : elle a priorité
        vm.ApplyCommandLine(options);
        _viewModel = vm;

        window = new MainWindow { DataContext = vm };
        window.ApplySettings(settings);
        window.Closing += (_, _) => _store.Save(vm.Shared.Snapshot(window.CaptureSettings()));

        // Lot 18 / 26 : bilan périodique au journal (une ligne par onglet actif) ; dernier bilan avant l'arrêt des sondes.
        var monitor = new RunMonitor(vm);
        window.Closing += (_, _) => monitor.Dispose();
        if (!string.IsNullOrWhiteSpace(options.Destination))
        {
            // Lot 26 : avec une destination, un onglet de test s'ouvre et démarre, une fois la fenêtre affichée.
            window.Opened += async (_, _) =>
            {
                try { await vm.StartFromCommandLineAsync(); }
                catch (Exception ex) { Trace.TraceError("PacketWatch UI : {0}", ex); }
            };
        }
        return window;
    }

    /// <summary>
    /// Sprint 2 : ouvre une fenêtre dans <paramref name="language"/> à la place de <paramref name="current"/> (sans onglet
    /// de test, voir <see cref="MainWindowViewModel"/>). La nouvelle s'affiche d'abord : l'application ne se ferme pas entre les deux.
    /// </summary>
    private void SwitchLanguage(IClassicDesktopStyleApplicationLifetime desktop, MainWindow current, UiLanguage language)
    {
        if (current.DataContext is not MainWindowViewModel vm) return;
        Lang.Use(language);
        var next = CreateWindow(desktop, vm.Shared.Snapshot(current.CaptureSettings()), startTest: false);
        next.WindowStartupLocation = WindowStartupLocation.Manual;
        next.Position = current.Position;
        desktop.MainWindow = next;
        next.Show();
        current.Close();
    }

    /// <summary>Lot 32 : « Tout exporter… » — boîte native de choix d'un dossier ; <c>null</c> si annulée ou sans chemin local.</summary>
    private static async Task<string?> PickFolderAsync(Window window)
    {
        var folders = await window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = Lang.T("Tout exporter : dossier des fichiers (un par onglet)", "Export all: folder for the files (one per tab)"),
            AllowMultiple = false,
        });
        return folders.Count == 0 ? null : folders[0].TryGetLocalPath();
    }

    private static FilePickerFileType TestFileType => new(Lang.T("Test PacketWatch", "PacketWatch test")) { Patterns = ["*" + TestFile.Extension] };

    /// <summary>Sprint 5 : « Enregistrer » — boîte native ; <c>null</c> si annulée ou sans chemin local.</summary>
    private static async Task<string?> PickSavePathAsync(Window window, string suggestedName)
    {
        var file = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Lang.T("Enregistrer le test", "Save the test"),
            SuggestedFileName = suggestedName,
            DefaultExtension = TestFile.Extension.TrimStart('.'),
            ShowOverwritePrompt = true,
            FileTypeChoices = [TestFileType],
        });
        var path = file?.TryGetLocalPath();
        return path is null || TestFile.HasExtension(path) ? path : path + TestFile.Extension;
    }

    /// <summary>Sprint 5 : « Ouvrir » — boîte native ; <c>null</c> si annulée ou sans chemin local.</summary>
    private static async Task<string?> PickTestFileAsync(Window window)
    {
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Lang.T("Ouvrir un test enregistré", "Open a saved test"),
            AllowMultiple = false,
            FileTypeFilter = [TestFileType],
        });
        return files.Count == 0 ? null : files[0].TryGetLocalPath();
    }

    /// <summary>Liens <c>ms-settings:</c> (lot 17, Windows uniquement) <c>https:</c> et guide utilisateur (fichier local) ; échec journalisé.</summary>
    private static void OpenUri(string uri)
    {
        if (!OperatingSystem.IsWindows() && !uri.StartsWith("https:", StringComparison.Ordinal) && !File.Exists(uri)) return;
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            FileLog.Error($"Ouverture de {uri} impossible", ex);
        }
    }

    private void OnUiUnhandledException(object? sender, DispatcherUnhandledExceptionEventArgs e)
    {
        FileLog.Error("Exception non interceptée sur le thread UI", e.Exception);
        e.Handled = true;
        try
        {
            _viewModel?.ReportUnhandledError();
        }
        catch (Exception ex)
        {
            FileLog.Error("Affichage de l'erreur impossible", ex);
        }
    }
}

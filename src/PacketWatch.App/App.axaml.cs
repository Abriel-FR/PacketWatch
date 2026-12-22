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
using PacketWatch.Core.Probing;
using PacketWatch.Core.Session;

namespace PacketWatch.App;

public sealed class App : Application
{
    private MainWindowViewModel? _viewModel;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        // §7 : une exception non interceptée sur le thread UI (gestionnaire d'événement, rendu, async void…)
        // ne ferme pas l'outil : détail au journal, message court dans la barre d'état, le test continue.
        Dispatcher.UIThread.UnhandledException += OnUiUnhandledException;

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // §6.4 : une option invalide est signalée dans la fenêtre, jamais bloquante.
            var options = CommandLineOptions.Parse(desktop.Args);

            MainWindow? window = null;
            var vm = new MainWindowViewModel(
                MonitoringSessionFactoryDefaults.Create(new PingSenderPolicy(options.PingDotNet)),
                action => Dispatcher.UIThread.Post(action),
                export => window is null
                    ? Task.FromResult<ExportResult?>(null)
                    : new ExportWindow { DataContext = export }.ShowDialog<ExportResult?>(window),
                openUri: OpenUri,
                multiFactory: MonitoringSessionFactoryDefaults.CreateMulti(new PingSenderPolicy(options.PingDotNet)),   // lot 30
                pickFolder: () => window is null ? Task.FromResult<string?>(null) : PickFolderAsync(window));          // lot 32
            var store = new SettingsStore();
            var settings = store.Load();
            vm.Shared.Restore(settings);   // la ligne de commande passe après : elle a priorité
            vm.ApplyCommandLine(options);
            _viewModel = vm;

            window = new MainWindow { DataContext = vm };
            window.ApplySettings(settings);
            window.Closing += (_, _) => store.Save(vm.Shared.Snapshot(window.CaptureSettings()));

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

            desktop.MainWindow = window;
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Lot 32 : « Tout exporter… » — boîte native de choix d'un dossier ; <c>null</c> si annulée ou sans chemin local.</summary>
    private static async Task<string?> PickFolderAsync(Window window)
    {
        var folders = await window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Tout exporter : dossier des fichiers (un par onglet)",
            AllowMultiple = false,
        });
        return folders.Count == 0 ? null : folders[0].TryGetLocalPath();
    }

    /// <summary>Liens <c>ms-settings:</c> (lot 17, Windows uniquement) et <c>https:</c> (guide utilisateur) ; échec journalisé.</summary>
    private static void OpenUri(string uri)
    {
        if (!OperatingSystem.IsWindows() && !uri.StartsWith("https:", StringComparison.Ordinal)) return;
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

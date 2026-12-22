using System.Diagnostics;
using Avalonia.Controls;
using PacketWatch.App.Settings;
using PacketWatch.App.ViewModels;

namespace PacketWatch.App.Views;

/// <summary>
/// Fenêtre principale : barre d'onglets (lot 26) et contenu de l'onglet affiché. Le séparateur grille / chemin (lot 19)
/// est géré par <see cref="TestTabView"/>.
/// </summary>
public sealed partial class MainWindow : Window
{
    private bool _shutdownStarted;
    private bool _canClose;

    public MainWindow()
    {
        InitializeComponent();
    }

    private AppSettings _settings = new();

    /// <summary>Taille enregistrée, ramenée à l'écran principal (écran externe débranché depuis) ; avant l'affichage.</summary>
    internal void ApplySettings(AppSettings settings)
    {
        _settings = settings;
        var (width, height) = (settings.WindowWidth, settings.WindowHeight);
        if (Screens.Primary is { Scaling: > 0 } screen)
        {
            width = Math.Min(width, screen.WorkingArea.Width / screen.Scaling);
            height = Math.Min(height, screen.WorkingArea.Height / screen.Scaling);
        }

        Width = Math.Max(width, AppSettings.MinWindowWidth);
        Height = Math.Max(height, AppSettings.MinWindowHeight);
        if (settings.WindowMaximized) WindowState = WindowState.Maximized;
    }

    /// <summary>Réglages de la fenêtre ; agrandie ou réduite, la dernière taille normale connue est gardée.</summary>
    internal AppSettings CaptureSettings()
    {
        if (WindowState == WindowState.Normal)
            _settings = _settings with { WindowWidth = Math.Round(Width), WindowHeight = Math.Round(Height), WindowMaximized = false };
        else if (WindowState == WindowState.Maximized)
            _settings = _settings with { WindowMaximized = true };
        return _settings;
    }

    /// <summary>Seule façon de quitter (§6.3) : la fermeture attend l'arrêt propre des sondes de tous les onglets.</summary>
    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_canClose || e.Cancel || DataContext is not MainWindowViewModel vm) return;

        e.Cancel = true;
        if (_shutdownStarted) return;
        _shutdownStarted = true;

        try
        {
            await vm.DisposeAsync();
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : {0}", ex);
        }

        _canClose = true;
        Close();
    }
}

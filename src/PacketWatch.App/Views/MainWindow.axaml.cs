using System.Diagnostics;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using PacketWatch.App.Controls;
using PacketWatch.App.Settings;
using PacketWatch.App.ViewModels;

namespace PacketWatch.App.Views;

/// <summary>
/// Fenêtre principale. Son contenu est un <see cref="MainView"/> : barre d'onglets (lot 26) et onglet affiché. Le séparateur grille / chemin (lot 19)
/// est géré par <see cref="TestTabView"/>.
/// </summary>
public sealed partial class MainWindow : Window
{
    /// <summary>Fondu entre les deux langues : assez long pour effacer la coupure, assez court pour rester immédiat.</summary>
    private static readonly TimeSpan FadeDuration = TimeSpan.FromMilliseconds(180);

    private MainView _view = new();
    private bool _shutdownStarted;
    private bool _canClose;

    public MainWindow()
    {
        InitializeComponent();
        ContentHost.Children.Add(_view);
    }

    /// <summary>
    /// Remplace le contenu par <paramref name="next"/>, dans la langue courante, sans fermer la fenêtre. Le nouveau contenu est placé
    /// sous l'ancien, qui s'efface en fondu : rien ne disparaît avant que la suite soit prête. L'ancien ViewModel est ensuite libéré.
    /// </summary>
    internal void ShowContent(MainWindowViewModel next)
    {
        var (old, previous) = (_view, DataContext as MainWindowViewModel);
        old.DataContext = previous;   // l'ancien contenu garde ses textes pendant le fondu
        old.IsHitTestVisible = false;
        RenderOptions.SetRequiresFullOpacityHandling(old, true);   // effacé d'un bloc, et non élément par élément
        old.Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = FadeDuration }];

        DataContext = next;
        MinWidth = PathPanelLayout.BaseWindowMinWidth;   // élargi par un onglet de test fermé depuis
        _view = new MainView();
        ContentHost.Children.Insert(0, _view);

        // Après le premier affichage du nouveau contenu : son chargement ne mange pas le début du fondu.
        Dispatcher.UIThread.Post(() =>
        {
            old.Opacity = 0;
            DispatcherTimer.RunOnce(() =>
            {
                ContentHost.Children.Remove(old);
                if (previous is not null) _ = previous.DisposeAsync().AsTask();
            }, FadeDuration + TimeSpan.FromMilliseconds(70));
        }, DispatcherPriority.Background);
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

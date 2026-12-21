using System.Diagnostics;
using Avalonia.Controls;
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

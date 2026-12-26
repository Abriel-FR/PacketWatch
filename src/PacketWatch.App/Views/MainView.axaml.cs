using Avalonia.Controls;

namespace PacketWatch.App.Views;

/// <summary>Contenu de la fenêtre principale : barre d'onglets et onglet affiché. Ses textes fixes sont lus à sa création, dans la langue courante.</summary>
public sealed partial class MainView : UserControl
{
    public MainView()
    {
        InitializeComponent();
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using PacketWatch.App.ViewModels;

namespace PacketWatch.App.Views;

/// <summary>Accueil. Une fenêtre étroite garde les appareils et les derniers tests côte à côte, avec moins de colonnes.</summary>
public sealed partial class HomeView : UserControl
{
    /// <summary>Largeur à partir de laquelle « Derniers tests » a la place de ses deux boutons à droite du texte.</summary>
    private const double WideMinWidth = 1200;

    private const double WideRecentWidth = 440, NarrowRecentWidth = 290;

    /// <summary>Largeurs de la liste des appareils à partir desquelles une colonne de plus est affichée.</summary>
    private const double ModelMinWidth = 600, SeenMinWidth = 710, MacMinWidth = 860;

    public HomeView()
    {
        InitializeComponent();
        SizeChanged += (_, e) => ApplyLayout(e.NewSize.Width);
        // Rien à tester : le bouton ramène à la saisie. La commande a déjà vidé le champ si elle a ouvert un test.
        TestButton.Click += (_, _) => { if (string.IsNullOrWhiteSpace(DestinationBox.Text)) DestinationBox.Focus(); };
        InterfaceBox.DropDownOpened += (_, _) => (DataContext as HomeViewModel)?.RefreshInterfacesCommand.Execute(null);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Dispatcher.UIThread.Post(() => DestinationBox.Focus(), DispatcherPriority.Loaded);
    }

    private void ApplyLayout(double width)
    {
        var isWide = width >= WideMinWidth;
        var recent = isWide ? WideRecentWidth : NarrowRecentWidth;
        Lists.ColumnDefinitions[1].Width = new GridLength(recent);
        Classes.Set("narrow", !isWide);
        Classes.Set("noModel", width - recent < ModelMinWidth);
        Classes.Set("noSeen", width - recent < SeenMinWidth);
        Classes.Set("noMac", width - recent < MacMinWidth);
    }
}

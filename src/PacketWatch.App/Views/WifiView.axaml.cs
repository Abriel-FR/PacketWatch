using Avalonia.Controls;

namespace PacketWatch.App.Views;

/// <summary>Onglet « Wi-Fi ». Une fenêtre étroite place le réseau connecté sous le conseil et garde les colonnes les plus utiles de la liste.</summary>
public sealed partial class WifiView : UserControl
{
    /// <summary>Largeur à partir de laquelle le conseil et le réseau connecté tiennent côte à côte.</summary>
    private const double WideMinWidth = 1180;

    /// <summary>Largeurs à partir desquelles une colonne de plus est affichée.</summary>
    private const double RateMinWidth = 940, VendorMinWidth = 1160, MacMinWidth = 1300;

    /// <summary>En dessous, la phrase d'aide du graphique n'a plus la place d'être lue.</summary>
    private const double HintMinWidth = 900;

    public WifiView()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            var width = e.NewSize.Width;
            Classes.Set("narrow", width < WideMinWidth);
            Classes.Set("noRate", width < RateMinWidth);
            Classes.Set("noVendor", width < VendorMinWidth);
            Classes.Set("noMac", width < MacMinWidth);
            Hint.IsVisible = width >= HintMinWidth;
        };
    }
}

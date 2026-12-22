using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace PacketWatch.App.ViewModels;

/// <summary>Contenu du panneau de droite.</summary>
public enum SidePanelSegment
{
    /// <summary>« Ce qui s'est passé » puis « Synthèse ».</summary>
    Recap,

    /// <summary>« Chemin réseau » (lot 14), ouvert par un point de la route.</summary>
    Path,

    /// <summary>« Poste » (lot 28), ouvert par « Ce poste ».</summary>
    Host,
}

/// <summary>
/// Panneau de droite d'un onglet de test : le récapitulatif, ou le détail ouvert par un clic sur la route. Propre à l'onglet
/// et jamais enregistré : un test s'ouvre toujours sur son récapitulatif.
/// </summary>
public sealed partial class SidePanelViewModel : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRecap), nameof(IsPath), nameof(IsHost), nameof(IsDetail))]
    public partial SidePanelSegment Segment { get; private set; }

    public bool IsRecap => Segment == SidePanelSegment.Recap;

    public bool IsPath => Segment == SidePanelSegment.Path;

    public bool IsHost => Segment == SidePanelSegment.Host;

    /// <summary>Détail ouvert : le bouton de retour au récapitulatif est affiché.</summary>
    public bool IsDetail => !IsRecap;

    [RelayCommand]
    private void ShowRecap() => Segment = SidePanelSegment.Recap;

    [RelayCommand]
    private void ShowPath() => Segment = SidePanelSegment.Path;

    [RelayCommand]
    private void ShowHost() => Segment = SidePanelSegment.Host;
}

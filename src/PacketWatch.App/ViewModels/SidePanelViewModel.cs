using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PacketWatch.Core.Localization;

namespace PacketWatch.App.ViewModels;

/// <summary>Lot 28 : segments du panneau de droite.</summary>
public enum SidePanelSegment
{
    /// <summary>« Chemin réseau » (lot 14).</summary>
    Path,

    /// <summary>« Poste » (lot 28).</summary>
    Host,
}

/// <summary>
/// Lot 28 (maquette planche 1) : panneau de droite à deux segments « Chemin réseau | Poste ». Le segment choisi, la largeur
/// et l'état masqué sont communs à tous les onglets (<see cref="TestTabShared"/>). « Masquer / Afficher » inchangé : même
/// état que le panneau chemin (<see cref="PathVisibility"/>).
/// </summary>
/// <remarks>
/// Sans relevé du chemin (<c>--no-path</c>), le segment « Chemin réseau » est grisé et « Poste » s'affiche ; le choix commun
/// n'est pas modifié (il revient dans les onglets qui ont un chemin).
/// </remarks>
public sealed partial class SidePanelViewModel : ObservableObject, IDisposable
{
    internal static string PathDisabledTooltip => Lang.T("Chemin réseau désactivé (--no-path)",
        "Network path disabled (--no-path)");

    private readonly TestTabShared _shared;
    private bool _disposed;

    public SidePanelViewModel(PathPanelViewModel path, HostPanelViewModel host, TestTabShared shared)
    {
        Path = path ?? throw new ArgumentNullException(nameof(path));
        Host = host ?? throw new ArgumentNullException(nameof(host));
        _shared = shared ?? throw new ArgumentNullException(nameof(shared));
        Path.PropertyChanged += OnChildChanged;
        Host.PropertyChanged += OnChildChanged;
        _shared.PropertyChanged += OnSharedChanged;
        _shared.PathVisibility.PropertyChanged += OnSharedChanged;
        Update();
    }

    public PathPanelViewModel Path { get; }

    public HostPanelViewModel Host { get; }

    /// <summary>Panneau affiché : un test (chemin ou poste) et non masqué.</summary>
    [ObservableProperty] public partial bool IsShown { get; private set; }

    /// <summary>Bouton de réaffichage dans la légende.</summary>
    [ObservableProperty] public partial bool CanShow { get; private set; }

    /// <summary>Libellé du bouton de réaffichage (« Chemin réseau », ou « Poste » sans chemin).</summary>
    [ObservableProperty] public partial string ShowLabel { get; private set; } = Lang.T("Chemin réseau", "Network path");

    /// <summary>Segment réellement affiché (« Poste » si le chemin est absent).</summary>
    [ObservableProperty] public partial SidePanelSegment Segment { get; private set; }

    [ObservableProperty] public partial bool IsPathSegment { get; private set; }

    [ObservableProperty] public partial bool IsHostSegment { get; private set; }

    /// <summary>Segment « Chemin réseau » sélectionnable (relevé du chemin actif).</summary>
    [ObservableProperty] public partial bool CanSelectPath { get; private set; }

    [ObservableProperty] public partial string PathSegmentTooltip { get; private set; } = Lang.T("Chemin réseau vers la destination",
        "Network path to the destination");

    /// <summary>Badge du segment « Poste » : nombre d'événements du test.</summary>
    public int Badge => Host.EventCount;

    public bool HasBadge => Host.HasBadge;

    [RelayCommand]
    private void SelectPath()
    {
        if (!CanSelectPath) return;
        _shared.PanelSegment = SidePanelSegment.Path;
    }

    [RelayCommand]
    private void SelectHost() => _shared.PanelSegment = SidePanelSegment.Host;

    /// <summary>« Masquer » (segment « Poste » ; celui du chemin passe par <see cref="PathPanelViewModel.HideCommand"/>).</summary>
    [RelayCommand]
    private void Hide() => _shared.PathVisibility.IsHidden = true;

    [RelayCommand]
    private void Show()
    {
        _shared.PathVisibility.IsHidden = false;
        if (Path.IsHidden) Path.ShowCommand.Execute(null);   // panneau chemin sans état commun
    }

    private void OnChildChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed) return;
        switch (e.PropertyName)
        {
            case nameof(PathPanelViewModel.IsAvailable):
            case nameof(PathPanelViewModel.IsHidden):
            case nameof(HostPanelViewModel.IsAttached):
                Update();
                break;
            case nameof(HostPanelViewModel.EventCount):
                OnPropertyChanged(nameof(Badge));
                break;
            case nameof(HostPanelViewModel.HasBadge):
                OnPropertyChanged(nameof(HasBadge));
                break;
        }
    }

    private void OnSharedChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed) return;
        if (e.PropertyName is nameof(TestTabShared.PanelSegment) or nameof(PathVisibility.IsHidden)) Update();
    }

    private void Update()
    {
        var hasPath = Path.IsAvailable;
        var hasContent = hasPath || Host.IsAttached;
        var hidden = _shared.PathVisibility.IsHidden || Path.IsHidden;
        IsShown = hasContent && !hidden;
        CanShow = hasContent && hidden;
        CanSelectPath = hasPath;
        PathSegmentTooltip = hasPath || !Host.IsAttached ? Lang.T("Chemin réseau vers la destination",
            "Network path to the destination") : PathDisabledTooltip;
        Segment = hasPath ? _shared.PanelSegment : SidePanelSegment.Host;
        IsPathSegment = Segment == SidePanelSegment.Path;
        IsHostSegment = Segment == SidePanelSegment.Host;
        ShowLabel = hasPath ? Lang.T("Chemin réseau", "Network path") : Lang.T("Poste", "Computer");
        if (hasPath && _shared.PanelSegment == SidePanelSegment.Host) ShowLabel = Lang.T("Poste", "Computer");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Path.PropertyChanged -= OnChildChanged;
        Host.PropertyChanged -= OnChildChanged;
        _shared.PropertyChanged -= OnSharedChanged;
        _shared.PathVisibility.PropertyChanged -= OnSharedChanged;
    }
}

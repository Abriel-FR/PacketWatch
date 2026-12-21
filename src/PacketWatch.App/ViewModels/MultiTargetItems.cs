using CommunityToolkit.Mvvm.ComponentModel;

namespace PacketWatch.App.ViewModels;

/// <summary>Lot 30 : puce d'un couloir dans la barre du multi-cibles (libellé, adresse, « × »).</summary>
public sealed partial class LaneChipViewModel(string id) : ObservableObject
{
    /// <summary>Identifiant du couloir (« gw », « op », « net », « dst », « c1 »…).</summary>
    public string Id { get; } = id;

    [ObservableProperty] public partial string Label { get; internal set; } = "";
    [ObservableProperty] public partial string AddressText { get; internal set; } = "";

    /// <summary>Adresse non résolue : puce grisée, infobulle explicative, couloir jamais sondé.</summary>
    [ObservableProperty] public partial bool IsUnresolved { get; internal set; }

    /// <summary>« × » visible : toute cible sauf la destination.</summary>
    [ObservableProperty] public partial bool CanRemove { get; internal set; }

    [ObservableProperty] public partial string? Tooltip { get; internal set; }
}

/// <summary>Lot 30 : ligne du tableau par couloir (envoyés, perte cumul + fenêtre, moy., max, gigue, pertes simultanées).</summary>
public sealed partial class LaneRowViewModel(string id) : ObservableObject
{
    public string Id { get; } = id;

    [ObservableProperty] public partial string Label { get; internal set; } = "";
    [ObservableProperty] public partial string AddressText { get; internal set; } = "";
    [ObservableProperty] public partial bool IsUnresolved { get; internal set; }
    [ObservableProperty] public partial string SentText { get; internal set; } = DisplayFormat.None;
    [ObservableProperty] public partial string LossText { get; internal set; } = DisplayFormat.None;
    [ObservableProperty] public partial bool LossWarn { get; internal set; }
    [ObservableProperty] public partial string WindowLossText { get; internal set; } = DisplayFormat.None;
    [ObservableProperty] public partial bool WindowLossWarn { get; internal set; }
    [ObservableProperty] public partial string AvgText { get; internal set; } = DisplayFormat.None;
    [ObservableProperty] public partial bool AvgWarn { get; internal set; }
    [ObservableProperty] public partial string MaxText { get; internal set; } = DisplayFormat.None;
    [ObservableProperty] public partial bool MaxWarn { get; internal set; }
    [ObservableProperty] public partial string JitterText { get; internal set; } = DisplayFormat.None;

    /// <summary>« 96,00 % / 90,00 % » (fenêtre / cumul) ; « — » pour la destination ou sans perte de la destination.</summary>
    [ObservableProperty] public partial string SimultaneousText { get; internal set; } = DisplayFormat.None;
    [ObservableProperty] public partial bool SimultaneousWarn { get; internal set; }
}

/// <summary>Lot 30 : maillon de la chaîne Poste → Passerelle → … → Destination du bandeau verdict.</summary>
public sealed partial class ChainNodeViewModel(string id) : ObservableObject
{
    /// <summary>« host » pour le poste, sinon l'identifiant du couloir.</summary>
    public string Id { get; } = id;

    [ObservableProperty] public partial string Label { get; internal set; } = "";

    /// <summary>Adresse source (poste) ou pertes sur la fenêtre (« 3,10 % »).</summary>
    [ObservableProperty] public partial string Value { get; internal set; } = "";

    [ObservableProperty] public partial MultiTone Tone { get; internal set; }

    /// <summary>Maillon désigné par le verdict (bordure orange).</summary>
    [ObservableProperty] public partial bool IsCause { get; internal set; }

    /// <summary>Trait avant ce maillon (absent pour le poste).</summary>
    [ObservableProperty] public partial bool HasLink { get; internal set; }

    [ObservableProperty] public partial MultiTone LinkTone { get; internal set; }

    [ObservableProperty] public partial string? Tooltip { get; internal set; }
}

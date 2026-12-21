using System.Net;
using PacketWatch.Core.Multi;

namespace PacketWatch.App.ViewModels;

/// <summary>Teinte d'un élément du multi-cibles (bandeau, maillon, case du tableau).</summary>
public enum MultiTone
{
    /// <summary>Gris : pas encore de verdict, maillon après celui en cause.</summary>
    Neutral,
    /// <summary>Vert : sous les seuils.</summary>
    Ok,
    /// <summary>Orange (#F0883E) : au-dessus des seuils, maillon en cause.</summary>
    Warn,
}

/// <summary>Lot 30 (plan V3 §A2, maquette planche 2) : textes du multi-cibles (bandeau, chaîne, puces, erreurs). fr-FR.</summary>
internal static class MultiText
{
    public const string NewTitle = "Nouveau multi-cibles";
    public const string PendingTitle = "Analyse en cours…";
    public const string NoneTitle = "Aucune perte à localiser";
    public const string DestinationSideTitle = "Pertes côté destination";
    public const string HostLink = "voir Poste";
    public const string HostHint = "Événements du poste dans la même minute : la cause peut être ce poste (lien, Wi-Fi, carte).";
    public const string BeforeStart = "Cibles proposées au démarrage : passerelle (· DNS), opérateur (premier saut public), Internet (1.1.1.1), destination.";
    public const string BeforeStartVerdict = "Démarrez le diagnostic : chaque tour interroge toutes les cibles au même instant, puis le verdict localise les pertes.";
    public const string AddTooltip = "Ajouter une cible (IP ou nom d'hôte), placée du plus proche au plus lointain";
    public const string AddLimitTooltip = "6 cibles au plus : retirez-en une pour en ajouter une autre.";
    public const string RemoveTooltip = "Retirer cette cible (ses mesures sont abandonnées)";
    public const string DestinationChipTooltip = "Destination du diagnostic : ne peut pas être retirée";
    public const string UnresolvedTooltip = "Adresse non résolue : cette cible n'est pas sondée.";

    /// <summary>Titre du bandeau.</summary>
    public static string VerdictTitle(LocalizationZone zone) => zone switch
    {
        LocalizationZone.Pending => PendingTitle,
        LocalizationZone.None => NoneTitle,
        LocalizationZone.LocalNetwork => "Pertes à partir de : réseau local",
        LocalizationZone.OperatorAccess => "Pertes à partir de : accès opérateur",
        LocalizationZone.BeyondOperator => "Pertes à partir de : au-delà de l'opérateur",
        LocalizationZone.DestinationSide => DestinationSideTitle,
        _ => PendingTitle,
    };

    /// <summary>Teinte du bandeau : gris en attente, vert sans perte, orange sinon.</summary>
    public static MultiTone VerdictTone(LocalizationZone zone) => zone switch
    {
        LocalizationZone.Pending => MultiTone.Neutral,
        LocalizationZone.None => MultiTone.Ok,
        _ => MultiTone.Warn,
    };

    /// <summary>Détail du bandeau (pourcentage de pertes de la destination, couloir en cause).</summary>
    public static string VerdictDetail(MultiSnapshot snapshot, MultiTargetOptions options)
    {
        var v = snapshot.Verdict;
        var window = WindowLabel(options.VerdictWindow);
        var dst = $"Pertes de la destination sur {window} : {DisplayFormat.Percent(v.DestinationLossPercent)}";
        switch (v.Zone)
        {
            case LocalizationZone.Pending:
                return $"Verdict après assez de tours sur la fenêtre de {window} (destination comprise).";
            case LocalizationZone.None:
                return $"{dst} (sous le seuil de {Number(options.MinDestinationLossPercent)} %).";
            case LocalizationZone.DestinationSide:
                return $"{dst}. Aucune cible intermédiaire ne perd en même temps que la destination.";
        }

        var lane = snapshot.Lanes.FirstOrDefault(l => l.Lane.Id == v.FirstLossyLaneId);
        if (lane is null) return dst + ".";
        var share = lane.SimultaneousPercent is { } p ? DisplayFormat.Percent(p) : DisplayFormat.None;
        return $"{dst}. {share} de ces pertes tombent au même tour qu'une perte de « {lane.Lane.Label} ».";
    }

    /// <summary>« 1 min », « 30 s ».</summary>
    public static string WindowLabel(TimeSpan window) =>
        window.TotalSeconds % 60 == 0 ? $"{(int)window.TotalMinutes} min" : $"{(int)window.TotalSeconds} s";

    /// <summary>Libellé court du maillon de la chaîne (Passerelle, Opérateur, Internet, nom saisi, Destination).</summary>
    public static string NodeLabel(LaneDefinition lane) => lane.Role switch
    {
        LaneRole.Gateway => "Passerelle",
        LaneRole.Operator => "Opérateur",
        LaneRole.Internet => "Internet",
        LaneRole.Destination => "Destination",
        _ => lane.Label,
    };

    /// <summary>Adresse de la puce et du tableau ; « non résolue » sans adresse.</summary>
    public static string Address(IPAddress? address) => address?.ToString() ?? "non résolue";

    /// <summary>Message d'un ajout / retrait refusé ; <c>null</c> pour <see cref="LaneError.None"/>.</summary>
    public static string? LaneErrorMessage(LaneError error) => error switch
    {
        LaneError.None => null,
        LaneError.TooManyLanes => AddLimitTooltip,
        LaneError.Duplicate => "Cette adresse est déjà suivie par une autre cible.",
        LaneError.InvalidTarget => "Adresse IP ou nom d'hôte invalide.",
        LaneError.ResolutionFailed => "Impossible de résoudre ce nom.",
        LaneError.NoAddressForFamily => "Aucune adresse de la famille de la destination (IPv4 / IPv6) pour cette cible.",
        LaneError.CannotRemoveDestination => "La destination ne peut pas être retirée.",
        LaneError.UnknownLane => "Cette cible n'est plus suivie.",
        LaneError.InvalidState => "Ajout ou retrait possible seulement pendant le diagnostic (en cours ou en pause).",
        _ => "Opération impossible.",
    };

    /// <summary>Pertes simultanées « 96 % / 90 % » (fenêtre / cumul) ; « — » si inconnu.</summary>
    public static string Simultaneous(double? window, double? total) =>
        window is null && total is null
            ? DisplayFormat.None
            : $"{(window is { } w ? DisplayFormat.Percent(w) : DisplayFormat.None)} / {(total is { } t ? DisplayFormat.Percent(t) : DisplayFormat.None)}";

    private static string Number(double value) => value.ToString("0.##", DisplayFormat.Fr);
}

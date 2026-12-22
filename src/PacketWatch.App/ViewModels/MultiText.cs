using PacketWatch.Core.Localization;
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
    public static string NewTitle => Lang.T("Nouveau multi-cibles", "New multi-target");
    public static string PendingTitle => Lang.T("Analyse en cours…", "Analyzing…");
    public static string NoneTitle => Lang.T("Aucune perte à localiser", "No loss to locate");
    public static string DestinationSideTitle => Lang.T("Pertes côté destination", "Losses on the destination side");
    public static string HostLink => Lang.T("voir Poste", "see Computer");
    public static string HostHint => Lang.T("Événements du poste dans la même minute : la cause peut être ce poste (lien, Wi-Fi, carte).",
        "Computer events in the same minute: the cause may be this computer (link, Wi-Fi, network card).");
    public static string BeforeStart => Lang.T("Cibles proposées au démarrage : passerelle (· DNS), opérateur (premier saut public), Internet (1.1.1.1), destination.",
        "Targets suggested at start: gateway (· DNS), provider (first public hop), Internet (1.1.1.1), destination.");
    public static string BeforeStartVerdict => Lang.T("Démarrez le diagnostic : chaque tour interroge toutes les cibles au même instant, puis le verdict localise les pertes.",
        "Start the diagnostic: each round pings all targets at the same moment, then the verdict locates the losses.");
    public static string AddTooltip => Lang.T("Ajouter une cible (IP ou nom d'hôte), placée du plus proche au plus lointain",
        "Add a target (IP or host name), placed from nearest to farthest");
    public static string AddLimitTooltip => Lang.T("6 cibles au plus : retirez-en une pour en ajouter une autre.",
        "6 targets at most: remove one to add another.");
    public static string RemoveTooltip => Lang.T("Retirer cette cible (ses mesures sont abandonnées)",
        "Remove this target (its measurements are discarded)");
    public static string DestinationChipTooltip => Lang.T("Destination du diagnostic : ne peut pas être retirée",
        "Destination of the diagnostic: cannot be removed");
    public static string UnresolvedTooltip => Lang.T("Adresse non résolue : cette cible n'est pas sondée.",
        "Address not resolved: this target is not pinged.");

    /// <summary>Titre du bandeau.</summary>
    public static string VerdictTitle(LocalizationZone zone) => zone switch
    {
        LocalizationZone.Pending => PendingTitle,
        LocalizationZone.None => NoneTitle,
        LocalizationZone.LocalNetwork => Lang.T("Pertes à partir de : réseau local", "Losses starting from: local network"),
        LocalizationZone.OperatorAccess => Lang.T("Pertes à partir de : accès opérateur", "Losses starting from: provider access"),
        LocalizationZone.BeyondOperator => Lang.T("Pertes à partir de : au-delà de l'opérateur",
            "Losses starting from: beyond the provider"),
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
        var dst = Lang.T($"Pertes de la destination sur {window} : {DisplayFormat.Percent(v.DestinationLossPercent)}",
            $"Destination losses over {window}: {DisplayFormat.Percent(v.DestinationLossPercent)}");
        switch (v.Zone)
        {
            case LocalizationZone.Pending:
                return Lang.T($"Verdict après assez de tours sur la fenêtre de {window} (destination comprise).",
                    $"Verdict once enough rounds are available over the {window} window (destination included).");
            case LocalizationZone.None:
                return Lang.T($"{dst} (sous le seuil de {Number(options.MinDestinationLossPercent)} %).",
                    $"{dst} (below the {Number(options.MinDestinationLossPercent)}% threshold).");
            case LocalizationZone.DestinationSide:
                return Lang.T($"{dst}. Aucune cible intermédiaire ne perd en même temps que la destination.",
                    $"{dst}. No intermediate target loses packets at the same time as the destination.");
        }

        var lane = snapshot.Lanes.FirstOrDefault(l => l.Lane.Id == v.FirstLossyLaneId);
        if (lane is null) return dst + ".";
        var share = lane.SimultaneousPercent is { } p ? DisplayFormat.Percent(p) : DisplayFormat.None;
        return Lang.T($"{dst}. {share} de ces pertes tombent au même tour qu'une perte de « {lane.Lane.Label} ».",
            $"{dst}. {share} of these losses fall in the same round as a loss of “{lane.Lane.Label}”.");
    }

    /// <summary>« 1 min », « 30 s ».</summary>
    public static string WindowLabel(TimeSpan window) =>
        window.TotalSeconds % 60 == 0 ? $"{(int)window.TotalMinutes} min" : $"{(int)window.TotalSeconds} s";

    /// <summary>Libellé court du maillon de la chaîne (Passerelle, Opérateur, Internet, nom saisi, Destination).</summary>
    public static string NodeLabel(LaneDefinition lane) => lane.Role switch
    {
        LaneRole.Gateway => Lang.T("Passerelle", "Gateway"),
        LaneRole.Operator => Lang.T("Opérateur", "Provider"),
        LaneRole.Internet => "Internet",
        LaneRole.Destination => "Destination",
        _ => lane.Label,
    };

    /// <summary>Adresse de la puce et du tableau ; « non résolue » sans adresse.</summary>
    public static string Address(IPAddress? address) => address?.ToString() ?? Lang.T("non résolue", "unresolved");

    /// <summary>Message d'un ajout / retrait refusé ; <c>null</c> pour <see cref="LaneError.None"/>.</summary>
    public static string? LaneErrorMessage(LaneError error) => error switch
    {
        LaneError.None => null,
        LaneError.TooManyLanes => AddLimitTooltip,
        LaneError.Duplicate => Lang.T("Cette adresse est déjà suivie par une autre cible.",
            "This address is already monitored by another target."),
        LaneError.InvalidTarget => Lang.T("Adresse IP ou nom d'hôte invalide.", "Invalid IP address or host name."),
        LaneError.ResolutionFailed => Lang.T("Impossible de résoudre ce nom.", "This name could not be resolved."),
        LaneError.NoAddressForFamily => Lang.T("Aucune adresse de la famille de la destination (IPv4 / IPv6) pour cette cible.",
            "No address of the destination's family (IPv4 / IPv6) for this target."),
        LaneError.CannotRemoveDestination => Lang.T("La destination ne peut pas être retirée.",
            "The destination cannot be removed."),
        LaneError.UnknownLane => Lang.T("Cette cible n'est plus suivie.", "This target is no longer monitored."),
        LaneError.InvalidState => Lang.T("Ajout ou retrait possible seulement pendant le diagnostic (en cours ou en pause).",
            "Adding or removing is only possible during the diagnostic (running or paused)."),
        _ => Lang.T("Opération impossible.", "Operation not possible."),
    };

    /// <summary>Pertes simultanées « 96 % / 90 % » (fenêtre / cumul) ; « — » si inconnu.</summary>
    public static string Simultaneous(double? window, double? total) =>
        window is null && total is null
            ? DisplayFormat.None
            : $"{(window is { } w ? DisplayFormat.Percent(w) : DisplayFormat.None)} / {(total is { } t ? DisplayFormat.Percent(t) : DisplayFormat.None)}";

    private static string Number(double value) => value.ToString("0.##", DisplayFormat.Culture);
}

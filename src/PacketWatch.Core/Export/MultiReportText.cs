using PacketWatch.Core.Localization;
using PacketWatch.Core.Multi;

namespace PacketWatch.Core.Export;

/// <summary>
/// Textes fr-FR du verdict d'un multi-cibles pour le rapport (lot 31) : mêmes libellés que le bandeau de l'onglet (lot 30),
/// chaîne « Ce poste → … → Destination » écrite en texte.
/// </summary>
public static class MultiReportText
{
    /// <summary>« Pertes à partir de : accès opérateur », « Aucune perte à localiser »…</summary>
    public static string VerdictTitle(LocalizationZone zone) => zone switch
    {
        LocalizationZone.None => Lang.T("Aucune perte à localiser", "No loss to locate"),
        LocalizationZone.LocalNetwork => Lang.T("Pertes à partir de : réseau local", "Losses starting from: local network"),
        LocalizationZone.OperatorAccess => Lang.T("Pertes à partir de : accès opérateur", "Losses starting from: provider access"),
        LocalizationZone.BeyondOperator => Lang.T("Pertes à partir de : au-delà de l'opérateur",
            "Losses starting from: beyond the provider"),
        LocalizationZone.DestinationSide => Lang.T("Pertes côté destination", "Losses on the destination side"),
        _ => Lang.T("Analyse en cours…", "Analyzing…"),
    };

    /// <summary>Détail du verdict : pertes de la destination sur la fenêtre et part simultanée du couloir en cause.</summary>
    public static string VerdictDetail(MultiSnapshot snapshot, MultiTargetOptions? options)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        options ??= new MultiTargetOptions("");
        var v = snapshot.Verdict;
        var window = WindowLabel(options.VerdictWindow);
        var dst = Lang.T($"Pertes de la destination sur {window} : {ReportFormat.Percent(v.DestinationLossPercent)}",
            $"Destination losses over {window}: {ReportFormat.Percent(v.DestinationLossPercent)}");
        switch (v.Zone)
        {
            case LocalizationZone.Pending:
                return Lang.T($"Verdict après assez de tours sur la fenêtre de {window} (destination comprise).",
                    $"Verdict once enough rounds are available over the {window} window (destination included).");
            case LocalizationZone.None:
                return Lang.T($"{dst} (sous le seuil de {options.MinDestinationLossPercent.ToString("0.##", ReportFormat.Culture)} %).",
                    $"{dst} (below the {options.MinDestinationLossPercent.ToString("0.##", ReportFormat.Culture)}% threshold).");
            case LocalizationZone.DestinationSide:
                return Lang.T($"{dst}. Aucune cible intermédiaire ne perd en même temps que la destination.",
                    $"{dst}. No intermediate target loses packets at the same time as the destination.");
        }

        var lane = snapshot.Lanes.FirstOrDefault(l => l.Lane.Id == v.FirstLossyLaneId);
        if (lane is null) return dst + ".";
        var share = lane.SimultaneousPercent is { } p ? ReportFormat.Percent(p) : ReportFormat.None;
        return Lang.T($"{dst}. {share} de ces pertes tombent au même tour qu'une perte de « {lane.Lane.Label} ».",
            $"{dst}. {share} of these losses fall in the same round as a loss of “{lane.Lane.Label}”.");
    }

    /// <summary>
    /// Chaîne en texte : « Ce poste (192.168.1.50) → Passerelle · DNS 0 % → [Opérateur 2,5 %] → Internet 2,7 % → Destination 2,8 % »,
    /// pertes sur la fenêtre de 1 min, couloir en cause entre crochets, couloir non résolu « non résolue ».
    /// </summary>
    public static string Chain(MultiSnapshot snapshot, string? sourceAddress)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var parts = new List<string>(snapshot.Lanes.Count + 1)
        {
            string.IsNullOrEmpty(sourceAddress) ? Lang.T("Ce poste", "This computer") : Lang.T($"Ce poste ({sourceAddress})", $"This computer ({sourceAddress})"),
        };
        foreach (var lane in snapshot.Lanes)
        {
            var value = lane.Address is null ? Lang.T("non résolue",
                "unresolved") : ReportFormat.ShortPercent(lane.WindowLossPercent);
            var text = $"{lane.Lane.Label} {value}";
            parts.Add(lane.Lane.Id == snapshot.Verdict.FirstLossyLaneId ? $"[{text}]" : text);
        }

        return string.Join(" → ", parts);
    }

    /// <summary>« 1 min », « 30 s ».</summary>
    public static string WindowLabel(TimeSpan window) =>
        window.TotalSeconds % 60 == 0 ? $"{(int)window.TotalMinutes} min" : $"{(int)window.TotalSeconds} s";
}

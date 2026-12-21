using PacketWatch.Core.Localization;
using System.Text;
using PacketWatch.Core.NetworkPath;

namespace PacketWatch.Core.Export;

/// <summary>
/// Textes du panneau « Chemin réseau » partagés avec le rapport Excel : explications de l'encart (§V2.2.1) et rôle des sauts.
/// Déplacés de <c>PathPanelViewModel</c> / <c>HopRowViewModel</c> (App) au lot 21 ; l'App y délègue.
/// </summary>
public static class PathText
{
    /// <summary>Texte affiché sans explication quand des sauts sont connus.</summary>
    public static string NoFinding => Lang.T("Aucune anomalie détectée sur le chemin (analyse sur la dernière minute).",
        "No anomaly detected on the path (analysis of the last minute).");

    /// <summary>
    /// Titre (une ligne par explication, séparées par <see cref="Environment.NewLine"/>) et détail de l'encart.
    /// Sans explication : titre vide, détail = <see cref="NoFinding"/> si des sauts sont connus, sinon vide.
    /// </summary>
    public static (string Title, string Detail) Findings(PathSnapshot s)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (s.Findings.Count == 0) return ("", s.Hops.Count > 0 ? NoFinding : "");

        var titles = new StringBuilder();
        var detail = "";
        foreach (var f in s.Findings)
        {
            if (titles.Length > 0) titles.AppendLine();
            titles.Append(FindingTitle(f));
            switch (f.Kind)
            {
                case PathFindingKind.NotPropagated:
                    if (detail.Length == 0)
                        detail = Lang.T("Le routeur limite ses réponses ICMP ; ce n'est pas une perte réelle sur le chemin.",
                            "The router limits its ICMP replies; this is not a real loss on the path.");
                    break;
                case PathFindingKind.LossFromHop:
                    detail = Lang.T("Une perte qui commence à un saut et se poursuit jusqu'à la destination désigne l'équipement en cause.",
                        "A loss that starts at one hop and continues to the destination points to the faulty device.");
                    break;
                default:
                    if (detail.Length == 0)
                        detail = Lang.T($"Chemin affiché jusqu'au dernier saut ayant répondu (saut {f.Hop}).",
                            $"Path shown up to the last hop that replied (hop {f.Hop}).");
                    break;
            }
        }

        return (titles.ToString(), detail);
    }

    /// <summary>Ligne d'une explication (« Pertes à partir du saut 5 (12 %, destination 11 %). »).</summary>
    public static string FindingTitle(PathFinding f)
    {
        ArgumentNullException.ThrowIfNull(f);
        return f.Kind switch
        {
            PathFindingKind.NotPropagated =>
                Lang.T($"Saut {f.Hop} : {ReportFormat.ShortPercent(f.HopLossPercent)} de pertes qui ne se retrouvent pas plus loin.",
                    $"Hop {f.Hop}: {ReportFormat.ShortPercent(f.HopLossPercent)} losses that do not appear further on."),
            PathFindingKind.LossFromHop =>
                Lang.T($"Pertes à partir du saut {f.Hop} ({ReportFormat.ShortPercent(f.HopLossPercent)}",
                    $"Losses starting from hop {f.Hop} ({ReportFormat.ShortPercent(f.HopLossPercent)}")
                + (f.DestinationLossPercent is { } dl ? $", destination {ReportFormat.ShortPercent(dl)})." : ")."),
            _ => Lang.T("La destination ne répond pas au ping.", "The destination does not reply to pings."),
        };
    }

    /// <summary>Badge de rôle : « Muet », « Passerelle », « Réseau privé », « Destination » ; <c>null</c> sinon.</summary>
    public static string? RoleName(PathHop hop)
    {
        ArgumentNullException.ThrowIfNull(hop);
        return hop.IsSilent ? Lang.T("Muet", "Silent") : hop.Role switch
        {
            HopRole.Gateway => Lang.T("Passerelle", "Gateway"),
            HopRole.PrivateNetwork => Lang.T("Réseau privé", "Private network"),
            HopRole.Destination => "Destination",
            _ => null,
        };
    }

    /// <summary>État du relevé, tel que l'en-tête du panneau l'écrit (« découverte du chemin… », « en pause »…) ; <c>null</c> en suivi.</summary>
    public static string? StateName(PathState state) => state switch
    {
        PathState.Idle or PathState.Discovering => Lang.T("découverte du chemin…", "discovering the path…"),
        PathState.Paused => Lang.T("en pause", "paused"),
        PathState.Stopped => Lang.T("relevé arrêté", "stopped"),
        PathState.NetworkUnavailable => Lang.T("réseau indisponible", "network unavailable"),
        _ => null,
    };
}

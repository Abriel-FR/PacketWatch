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
    public const string NoFinding = "Aucune anomalie détectée sur le chemin (analyse sur la dernière minute).";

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
                        detail = "Le routeur limite ses réponses ICMP ; ce n'est pas une perte réelle sur le chemin.";
                    break;
                case PathFindingKind.LossFromHop:
                    detail = "Une perte qui commence à un saut et se poursuit jusqu'à la destination désigne l'équipement en cause.";
                    break;
                default:
                    if (detail.Length == 0)
                        detail = $"Chemin affiché jusqu'au dernier saut ayant répondu (saut {f.Hop}).";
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
                $"Saut {f.Hop} : {ReportFormat.ShortPercent(f.HopLossPercent)} de pertes qui ne se retrouvent pas plus loin.",
            PathFindingKind.LossFromHop =>
                $"Pertes à partir du saut {f.Hop} ({ReportFormat.ShortPercent(f.HopLossPercent)}"
                + (f.DestinationLossPercent is { } dl ? $", destination {ReportFormat.ShortPercent(dl)})." : ")."),
            _ => "La destination ne répond pas au ping.",
        };
    }

    /// <summary>Badge de rôle : « Muet », « Passerelle », « Réseau privé », « Destination » ; <c>null</c> sinon.</summary>
    public static string? RoleName(PathHop hop)
    {
        ArgumentNullException.ThrowIfNull(hop);
        return hop.IsSilent ? "Muet" : hop.Role switch
        {
            HopRole.Gateway => "Passerelle",
            HopRole.PrivateNetwork => "Réseau privé",
            HopRole.Destination => "Destination",
            _ => null,
        };
    }

    /// <summary>État du relevé, tel que l'en-tête du panneau l'écrit (« découverte du chemin… », « en pause »…) ; <c>null</c> en suivi.</summary>
    public static string? StateName(PathState state) => state switch
    {
        PathState.Idle or PathState.Discovering => "découverte du chemin…",
        PathState.Paused => "en pause",
        PathState.Stopped => "relevé arrêté",
        PathState.NetworkUnavailable => "réseau indisponible",
        _ => null,
    };
}

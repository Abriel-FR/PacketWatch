using System.Net;
using PacketWatch.Core.Localization;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Service;

namespace PacketWatch.App.ViewModels;

/// <summary>Textes de la route du port testé : où la connexion s'arrête, et quoi vérifier.</summary>
/// <remarks>Un blocage est toujours situé « sur cet équipement ou juste après » : la mesure ne permet pas de choisir entre les deux.</remarks>
internal static class ServiceRouteText
{
    /// <summary>Conclusion au bout de la ligne « Service » ; <c>null</c> : celle des étapes suffit.</summary>
    public static string? Verdict(ServiceRoute route) => route.Verdict switch
    {
        ServiceRouteVerdict.Passes => null,
        ServiceRouteVerdict.RefusedAtServer => Lang.T("Refusé au niveau du serveur", "Refused at the server"),
        ServiceRouteVerdict.RefusedOnTheWay => Near(route) is { } ip ? Lang.T($"Refusé vers {ip}", $"Refused near {ip}") : Lang.T("Refusé avant le serveur", "Refused before the server"),
        ServiceRouteVerdict.LostOnTheWay => Near(route) is { } ip ? Lang.T($"Bloqué vers {ip}", $"Blocked near {ip}") : Lang.T("Bloqué en route", "Blocked on the way"),
        ServiceRouteVerdict.LostBeforeServer => Lang.T("Bloqué devant le serveur", "Blocked just before the server"),
        _ => Lang.T("Bloqué, endroit inconnu", "Blocked, location unknown"),
    };

    /// <summary>Sous le nom de la ligne « Port 1433 ».</summary>
    public static string Lane(ServiceRoute route) => route.Verdict switch
    {
        ServiceRouteVerdict.Passes => GoesThrough,
        ServiceRouteVerdict.RefusedAtServer => Lang.T("refusé au bout", "refused at the end"),
        ServiceRouteVerdict.RefusedOnTheWay => Lang.T("refusé en route", "refused on the way"),
        ServiceRouteVerdict.LostOnTheWay => StopsOnTheWay,
        ServiceRouteVerdict.LostBeforeServer => Lang.T("s'arrête au serveur", "stops at the server"),
        _ => Lang.T("bloqué, sans détail", "blocked, no details"),
    };

    public static string PingLane(ServiceRoute route) => route.IsPingReached ? GoesThrough : StopsOnTheWay;

    private static string GoesThrough => Lang.T("va au bout", "goes through");

    private static string StopsOnTheWay => Lang.T("s'arrête en route", "stops on the way");

    public static string Title(ServiceRoute route) => route.Verdict switch
    {
        ServiceRouteVerdict.Passes => Lang.T("Le flux passe", "The traffic goes through"),
        ServiceRouteVerdict.RefusedAtServer => Lang.T("Refusé au niveau du serveur", "Refused at the server"),
        ServiceRouteVerdict.RefusedOnTheWay => Lang.T("Refusé avant le serveur", "Refused before the server"),
        ServiceRouteVerdict.LostOnTheWay => Near(route) is { } ip
            ? Lang.T($"Le flux se perd à partir de {ip}", $"The traffic is lost from {ip} onwards")
            : Lang.T("Le flux se perd en route", "The traffic is lost on the way"),
        ServiceRouteVerdict.LostBeforeServer => Lang.T("Le flux se perd devant le serveur", "The traffic is lost just before the server"),
        _ => Lang.T("Bloqué, endroit inconnu", "Blocked, location unknown"),
    };

    /// <param name="route">Route du port.</param>
    /// <param name="canAllow">La règle du pare-feu Windows manque : elle peut être ajoutée.</param>
    public static string Detail(ServiceRoute route, bool canAllow)
    {
        var port = route.Port;
        switch (route.Verdict)
        {
            case ServiceRouteVerdict.Passes:
                return Lang.T($"Le port {port} accepte la connexion. Si l'application ne marche pas, cherchez du côté de l'application ou du compte utilisé.",
                    $"Port {port} accepts the connection. If the application does not work, look at the application itself or the account used.");
            case ServiceRouteVerdict.RefusedAtServer:
                return Lang.T("Le refus vient d'aussi loin que le serveur : service arrêté, mauvais port, ou pare-feu du serveur qui refuse.",
                    "The refusal comes from as far as the server: service stopped, wrong port, or the server's firewall refusing.");
            case ServiceRouteVerdict.RefusedOnTheWay when route.RefusedBy is { } author:
                return Lang.T($"{author} signale lui-même qu'il refuse le port {port} : c'est probablement un pare-feu ou une règle de filtrage sur cet équipement.",
                    $"{author} itself reports that it refuses port {port}: probably a firewall or a filtering rule on this device.");
            case ServiceRouteVerdict.RefusedOnTheWay:
                return Lang.T("Un refus revient alors que le flux n'a pas pu aller jusqu'au serveur. Un équipement de la route refuse ce port",
                    "A refusal comes back although the traffic could not reach the server. A device on the route refuses this port") + Where(route, Lang.T(", ", ", ")) + ".";
            case ServiceRouteVerdict.LostOnTheWay when route.IsPingReached:
                return Lang.T($"Le ping passe, le port {port} non : un pare-feu ou une règle de microsegmentation filtre probablement ce port.",
                    $"The ping goes through, port {port} does not: a firewall or a microsegmentation rule is probably filtering this port.")
                    + Where(route, Lang.T(" Cherchez ", " Look ")) + Before(route) + ".";
            case ServiceRouteVerdict.LostOnTheWay:
                return Lang.T($"Ni le ping ni le port {port} n'arrivent au serveur : il est peut-être éteint, ou un équipement bloque la route.",
                    $"Neither the ping nor port {port} reaches the server: it may be turned off, or a device blocks the route.")
                    + Where(route, Lang.T(" Cherchez ", " Look ")) + Before(route) + ".";
            case ServiceRouteVerdict.LostBeforeServer:
                return (route.Length > 1
                    ? Lang.T("Tous les relais répondent, mais pas le serveur", "Every relay replies, but not the server")
                    : Lang.T("Aucun routeur entre ce poste et le serveur, qui ne répond pas sur ce port", "There is no router between this computer and the server, which does not reply on this port"))
                    + Lang.T(" : pare-feu du serveur ou microsegmentation, le plus souvent.", ": usually the server's firewall or microsegmentation.");
            default:
                var start = Lang.T($"Le port {port} ne répond pas.", $"Port {port} does not reply.");
                if (canAllow)
                    return start + Lang.T(" Le pare-feu Windows de ce poste empêche de lire les réponses des routeurs : impossible de dire où.",
                        " The Windows firewall of this computer prevents reading the routers' replies: impossible to tell where.");
                return start + Lang.T(" Aucun équipement de la route n'a donné d'indication lisible par ce poste : impossible de dire où.",
                    " No device on the route gave an indication this computer can read: impossible to tell where.");
        }
    }

    private static IPAddress? Near(ServiceRoute route) => route.Last ?? route.Next;

    /// <summary>« sur 10.0.0.2 ou juste après » ; vide si aucune adresse n'est connue.</summary>
    private static string Where(ServiceRoute route, string prefix) =>
        route.Last is { } last ? prefix + Lang.T($"sur {last} ou juste après", $"at {last} or just after it")
        : route.Next is { } next ? prefix + Lang.T($"entre ce poste et {next}", $"between this computer and {next}")
        : "";

    private static string Before(ServiceRoute route) =>
        route is { Last: not null, Next: { } next } ? Lang.T($", avant {next}", $", before {next}") : "";

    // ── Points de la ligne et tableau ────────────────────────────────────

    /// <summary>État d'un point de la ligne du port.</summary>
    public static string Point(ServiceRoute route, bool isComputer, bool isDestination, bool isReached, bool isLast, bool isGroup = false)
    {
        if (isComputer) return isLast ? Lang.T("bloqué juste après", "blocked just after") : Lang.T("départ du flux", "traffic starts");
        if (isDestination)
        {
            return route.Verdict switch
            {
                ServiceRouteVerdict.Passes => Lang.T("connexion acceptée", "connection accepted"),
                ServiceRouteVerdict.RefusedAtServer => Lang.T("connexion refusée", "connection refused"),
                ServiceRouteVerdict.RefusedOnTheWay => Lang.T("pas atteinte", "not reached"),
                _ => Lang.T("aucune réponse", "no reply"),
            };
        }

        if (route.Verdict == ServiceRouteVerdict.Unlocated) return Lang.T("réponse non lue", "reply not read");
        var refused = route.Verdict == ServiceRouteVerdict.RefusedOnTheWay;
        if (!isReached) return refused ? Lang.T("pas atteint", "not reached") : Lang.T("rien reçu", "nothing received");
        if (!isLast) return Lang.T("laisse passer", "lets through");
        if (isGroup) return Lang.T("s'arrête ici", "stops here");   // le tableau dit sur quel équipement du groupe
        return !refused ? Lang.T("dernier à répondre", "last to reply")
            : route.RefusedBy is not null ? Lang.T("refuse le port", "refuses the port")
            : Lang.T("refus juste après", "refused just after");
    }

    /// <summary>Colonne « Port 1433 » du tableau.</summary>
    public static string Cell(ServiceRoute route, PathHop hop)
    {
        if (hop.Role == HopRole.Destination)
        {
            return route.Verdict switch
            {
                ServiceRouteVerdict.Passes => Lang.T("accepté", "accepted"),
                ServiceRouteVerdict.RefusedAtServer => Lang.T("refusé", "refused"),
                ServiceRouteVerdict.RefusedOnTheWay => Lang.T("pas atteint", "not reached"),
                _ => Lang.T("rien reçu", "nothing received"),
            };
        }

        if (hop.Number <= route.LastHop) return route.Answering.Contains(hop.Number) ? Lang.T("répond", "replies") : Lang.T("laisse passer", "lets through");
        return Point(route, false, false, false, false);
    }

    // ── Route de retour ──────────────────────────────────────────────────

    public static string ReturnTitle => Lang.T("Route de retour peut-être différente", "Return route possibly different");

    public static string ReturnDetail(ReturnRoute route) =>
        Lang.T($"Le retour semble traverser {Count(route.Return)}, contre {route.Forward} à l'aller. Cet écart laisse supposer que les réponses empruntent une autre route. C'est une piste, pas une preuve.",
            $"The return seems to cross {Count(route.Return)}, versus {route.Forward} on the way out. This gap suggests that the replies take another route. This is a lead, not proof.");

    private static string Count(int routers) => routers > 1 ? Lang.T($"{routers} routeurs", $"{routers} routers") : Lang.T($"{routers} routeur", $"{routers} router{(routers == 1 ? "" : "s")}");
}

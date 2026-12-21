using System.Net;
using PacketWatch.Core.Host;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Session;

namespace PacketWatch.Core.Export;

/// <summary>
/// Libellés des marquages (fr-FR), communs à la grille, au résumé et à la colonne <c>evenement</c> du CSV.
/// Déplacés de <c>SignalGridText</c> (App) au lot 15. Lot 27 : événements du poste (<see cref="HostText.Label"/>).
/// </summary>
public static class MarkerLabels
{
    /// <summary>Libellé d'un marquage seul (une ligne <c>evenement</c>) : « Pause », « Reprise », « Chemin modifié · saut 5 : A → B »…</summary>
    /// <remarks>La grille fusionne pause et reprise en une seule ligne (« Pause de 12 s · reprise à … ») : ce regroupement reste dans l'App.</remarks>
    public static string For(SessionMarker marker)
    {
        ArgumentNullException.ThrowIfNull(marker);
        return marker.Kind switch
        {
            MarkerKind.Paused => "Pause",
            MarkerKind.Resumed => Lang.T("Reprise", "Resumed"),
            MarkerKind.RouteChanged => Lang.T("Changement de route · ", "Route changed · ") + Route(marker.Route),
            MarkerKind.NetworkLost => Lang.T("Réseau perdu", "Network lost"),
            MarkerKind.NetworkRestored => Lang.T("Réseau rétabli · ", "Network restored · ") + Route(marker.Route),
            MarkerKind.PathChanged => PathChangeLabel(marker.PathChange),
            MarkerKind.HostEvent => marker.HostEvent is { } e ? HostText.Label(e) : Lang.T("Événement du poste", "Computer event"),
            _ => marker.Kind.ToString(),
        };
    }

    /// <summary>« Chemin modifié · saut 5 : 198.51.100.42 → 198.51.100.77 » (§V2.2.1), <c>∅</c> pour une adresse absente.</summary>
    public static string PathChangeLabel(PathChange? change)
    {
        if (change is null) return Lang.T("Chemin modifié", "Path changed");
        return Lang.T($"Chemin modifié · saut {change.Hop} : {Address(change.Previous)} → {Address(change.Current)}",
            $"Path changed · hop {change.Hop}: {Address(change.Previous)} → {Address(change.Current)}");
    }

    /// <summary>Explication d'un changement de chemin (infobulle).</summary>
    public static string PathChangeDetail(PathChange? change) => change switch
    {
        { Previous: null, Current: not null } => Lang.T("Nouveau saut ou premier équipement à répondre à ce rang du chemin.",
            "New hop, or first device to reply at this position on the path."),
        { Previous: not null, Current: null } => Lang.T("Ce saut a disparu du chemin ou ne répond plus.",
            "This hop disappeared from the path or no longer replies."),
        _ => Lang.T("Un autre équipement répond à ce rang du chemin depuis 3 tours consécutifs (changement de route chez un opérateur).",
            "Another device has replied at this position on the path for 3 rounds in a row (route change at a provider)."),
    };

    public static string KindName(InterfaceKind kind) => kind switch
    {
        InterfaceKind.Ethernet => "Ethernet",
        InterfaceKind.WiFi => "Wi-Fi",
        InterfaceKind.Vpn => "VPN",
        InterfaceKind.Loopback => Lang.T("boucle locale", "loopback"),
        InterfaceKind.Virtual => Lang.T("virtuelle", "virtual"),
        InterfaceKind.Other => Lang.T("autre", "other"),
        _ => Lang.T("inconnue", "unknown"),
    };

    /// <summary>« 10.99.0.12 · WireGuard (VPN) ».</summary>
    public static string Route(RouteInfo? route)
    {
        if (route is null) return Lang.T("réseau indisponible", "network unavailable");
        var kind = KindName(route.Kind);
        var name = route.InterfaceName;
        var itf = name is null ? kind
            : string.Equals(name, kind, StringComparison.OrdinalIgnoreCase) ? name
            : $"{name} ({kind})";
        return $"{route.SourceAddress} · {itf}";
    }

    private static string Address(IPAddress? address) => address?.ToString() ?? "∅";
}

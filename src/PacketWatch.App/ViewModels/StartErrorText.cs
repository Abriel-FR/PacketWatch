using PacketWatch.Core.Localization;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Session;

namespace PacketWatch.App.ViewModels;

/// <summary>
/// Lot 30 : messages des erreurs de démarrage, communs aux onglets de test et multi-cibles (textes des lots 8 à 26, inchangés).
/// </summary>
internal static class StartErrorText
{
    /// <summary>Message affiché sous la destination ; <c>null</c> pour un démarrage annulé.</summary>
    /// <param name="error">Issue du démarrage.</param>
    /// <param name="cardName">Nom de la carte imposée (« ? » si inconnue).</param>
    /// <param name="family">Famille demandée (<c>-4</c> / <c>-6</c>).</param>
    /// <param name="interval">Libellé de l'intervalle (« 200 ms »).</param>
    /// <param name="timeoutMs">Timeout des pings.</param>
    public static string? Message(StartError error, string? cardName, AddressFamilyPreference family, string interval, int timeoutMs)
    {
        var card = cardName ?? "?";
        return error switch
        {
            StartError.EmptyDestination => Lang.T("Saisissez une adresse IP ou un nom d'hôte.",
                "Enter an IP address or a host name."),
            StartError.InvalidDestination => Lang.T("Adresse IP ou nom d'hôte invalide.", "Invalid IP address or host name."),
            StartError.ResolutionFailed => Lang.T("Impossible de résoudre ce nom.", "This name could not be resolved."),
            StartError.NoAddressForFamily => family switch
            {
                AddressFamilyPreference.IPv4Only => Lang.T("Aucune adresse IPv4 pour ce nom (option -4).",
                    "No IPv4 address for this name (option -4)."),
                AddressFamilyPreference.IPv6Only => Lang.T("Aucune adresse IPv6 pour ce nom (option -6).",
                    "No IPv6 address for this name (option -6)."),
                _ => Lang.T("Aucune adresse de la famille demandée (IPv4 / IPv6) pour ce nom.",
                    "No address of the requested family (IPv4 / IPv6) for this name."),
            },
            StartError.InvalidOptions => Lang.T($"Paramètres invalides (intervalle {interval}, timeout {timeoutMs} ms).",
                $"Invalid settings (interval {interval}, timeout {timeoutMs} ms)."),
            StartError.InterfaceUnavailable => Lang.T($"Carte « {card} » indisponible (absente ou déconnectée).",
                $"Network card “{card}” unavailable (missing or disconnected)."),
            StartError.InterfaceNoAddressForFamily => Lang.T($"La carte « {card} » n'a pas d'adresse de la famille de cette destination (IPv4 / IPv6).",
                $"Network card “{card}” has no address of this destination's family (IPv4 / IPv6)."),
            StartError.InterfaceNoRoute => Lang.T($"La carte « {card} » n'a pas de route vers cette destination (ni passerelle, ni réseau local commun).",
                $"Network card “{card}” has no route to this destination (no gateway, no shared local network)."),
            StartError.InterfaceSelectionUnsupported => OperatingSystem.IsWindows()
                ? Lang.T($"Carte « {card} » : avec --ping-dotnet, la route automatique doit déjà passer par cette carte.",
                    $"Network card “{card}”: with --ping-dotnet, the automatic route must already use this card.")
                : Lang.T("Choix de la carte non disponible sous Linux.", "Choosing the network card is not available on Linux."),
            StartError.Cancelled => null,
            _ => Lang.T("Le test n'a pas pu démarrer.", "The test could not start."),
        };
    }
}

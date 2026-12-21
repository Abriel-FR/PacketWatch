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
            StartError.EmptyDestination => "Saisissez une adresse IP ou un nom d'hôte.",
            StartError.InvalidDestination => "Adresse IP ou nom d'hôte invalide.",
            StartError.ResolutionFailed => "Impossible de résoudre ce nom.",
            StartError.NoAddressForFamily => family switch
            {
                AddressFamilyPreference.IPv4Only => "Aucune adresse IPv4 pour ce nom (option -4).",
                AddressFamilyPreference.IPv6Only => "Aucune adresse IPv6 pour ce nom (option -6).",
                _ => "Aucune adresse de la famille demandée (IPv4 / IPv6) pour ce nom.",
            },
            StartError.InvalidOptions => $"Paramètres invalides (intervalle {interval}, timeout {timeoutMs} ms).",
            StartError.InterfaceUnavailable => $"Carte « {card} » indisponible (absente ou déconnectée).",
            StartError.InterfaceNoAddressForFamily => $"La carte « {card} » n'a pas d'adresse de la famille de cette destination (IPv4 / IPv6).",
            StartError.InterfaceNoRoute => $"La carte « {card} » n'a pas de route vers cette destination (ni passerelle, ni réseau local commun).",
            StartError.InterfaceSelectionUnsupported => OperatingSystem.IsWindows()
                ? $"Carte « {card} » : avec --ping-dotnet, la route automatique doit déjà passer par cette carte."
                : "Choix de la carte non disponible sous Linux.",
            StartError.Cancelled => null,
            _ => "Le test n'a pas pu démarrer.",
        };
    }
}

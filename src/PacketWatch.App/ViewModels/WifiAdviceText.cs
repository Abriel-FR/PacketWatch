using PacketWatch.Core.Localization;
using PacketWatch.Core.Wifi;

namespace PacketWatch.App.ViewModels;

/// <summary>Titre de l'onglet « Wi-Fi » : ce qui pose problème et quoi faire.</summary>
internal static class WifiAdviceText
{
    /// <summary>Sous ce signal, la distance gêne plus que les voisins (même repère que le guide).</summary>
    private const int WeakSignalDbm = -70;

    /// <param name="result">Analyse disponible.</param>
    /// <param name="advice">Conseil pour le réseau connecté ; <c>null</c> sans réseau connecté.</param>
    public static (string Title, string Detail, RouteTone Tone) Describe(WifiScanResult result, WifiAdvice? advice)
    {
        if (result.Networks.Count == 0)
            return (Lang.T("Aucun réseau Wi-Fi détecté", "No Wi-Fi network detected"),
                Lang.T("Vérifiez que le Wi-Fi est activé, puis cliquez sur « Actualiser ».", "Check that Wi-Fi is on, then click “Refresh”."), RouteTone.Silent);
        if (advice is null)
            return result.Connection is null
                ? (Lang.T("Ce poste n'est pas connecté en Wi-Fi", "This computer is not connected to Wi-Fi"), WifiChannelAnalyzer.Summarize(result.Networks, result.Channels), RouteTone.Silent)
                : (Lang.T("Votre réseau manque dans l'analyse", "Your network is missing from the analysis"),
                    Lang.T("Cliquez sur « Actualiser » pour relancer un balayage.", "Click “Refresh” to run a new scan."), RouteTone.Silent);

        var channel = advice.Own.Channel;
        if (advice.Own.RssiDbm < WeakSignalDbm)
            return (Lang.T("Signal faible à cet endroit", "Weak signal at this spot"),
                Lang.T("Rapprochez-vous de la box ou ajoutez une borne : changer de canal n'y suffira pas.", "Move closer to the router or add an access point: changing channel will not be enough."), RouteTone.Bad);

        if (advice.Others == 0 && advice.FaintOthers > 0)
            return (Lang.T($"Canal {channel} convient, rien à changer", $"Channel {channel} is fine, nothing to change"),
                advice.FaintOthers == 1
                    ? Lang.T("1 autre réseau occupe votre canal, mais son signal est trop faible pour vraiment vous gêner.", "1 other network uses your channel, but its signal is too weak to really disturb you.")
                    : Lang.T($"{advice.FaintOthers} autres réseaux occupent votre canal, mais leur signal est trop faible pour vraiment vous gêner.", $"{advice.FaintOthers} other networks use your channel, but their signal is too weak to really disturb you."), RouteTone.Good);

        if (advice.Others == 0)
            return (Lang.T($"Canal {channel} libre, rien à changer", $"Channel {channel} is free, nothing to change"),
                Lang.T("Aucun autre réseau n'occupe votre canal.", "No other network uses your channel."), RouteTone.Good);

        var others = advice.Others == 1 ? Lang.T("1 autre réseau gêne votre canal", "1 other network disturbs your channel")
            : Lang.T($"{advice.Others} autres réseaux gênent votre canal", $"{advice.Others} other networks disturb your channel");
        if (advice.BetterChannel is not { } better)
            return (Lang.T($"Canal {channel} partagé, sans mieux ailleurs", $"Channel {channel} is shared, none is better"),
                Lang.T($"{others}, et les autres canaux sont au moins aussi chargés.", $"{others}, and the other channels are at least as busy.")
                + (advice.Own.Band == WifiBand.Band2_4GHz ? Lang.T(" Si votre box le permet, essayez la bande 5 GHz.", " If your router allows it, try the 5 GHz band.") : ""), RouteTone.Medium);

        var against = advice.BetterOthers switch
        {
            0 => Lang.T($"contre aucun sur le {better}", $"against none on {better}"),
            1 => Lang.T($"contre 1 seul sur le {better}", $"against only 1 on {better}"),
            var n => Lang.T($"contre {n} sur le {better}", $"against {n} on {better}"),
        };
        var how = Lang.T("Le changement se fait dans les réglages de votre box.", "Change it in your router's settings.")
            + (WifiAdvisor.IsSharedWithRadars(advice.Own.Band, better) ? Lang.T(" Ce canal est partagé avec les radars.", " This channel is shared with radars.") : "");
        var isBusy = advice.Others > 1;
        return (isBusy ? Lang.T($"Canal {channel} chargé, le {better} est plus libre", $"Channel {channel} is busy, {better} is freer")
                : Lang.T($"Canal {channel} partagé, le {better} est plus libre", $"Channel {channel} is shared, {better} is freer"),
            $"{others}, {against}. {how}", isBusy ? RouteTone.Bad : RouteTone.Medium);
    }
}

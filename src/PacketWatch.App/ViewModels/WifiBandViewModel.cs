using PacketWatch.Core.Localization;
using PacketWatch.Core.Wifi;

namespace PacketWatch.App.ViewModels;

/// <summary>Une bande du graphique « Canaux autour de vous ».</summary>
/// <param name="Band">Bande.</param>
/// <param name="Channels">Canaux de 20 MHz de l'axe, dans l'ordre.</param>
/// <param name="Networks">Points d'accès de la bande dont le canal est connu.</param>
/// <param name="BetterChannel">Canal conseillé pour le réseau connecté ; <c>null</c> si aucun conseil dans cette bande.</param>
/// <param name="BetterWidthMhz">Largeur du canal conseillé.</param>
public sealed record WifiBandViewModel(WifiBand Band, IReadOnlyList<int> Channels, IReadOnlyList<WifiNetwork> Networks, int? BetterChannel, int BetterWidthMhz)
{
    /// <summary>Au-delà, la liste des canaux libres n'aide plus à choisir.</summary>
    private const int MaxFreeRanges = 3;

    public string Name => WifiChannelAnalyzer.BandName(Band);

    /// <summary>« · 4 réseaux, canaux 52 à 64 et 116 à 165 libres ».</summary>
    public string Caption { get; } = "· " + Describe(Band, Channels, Networks);

    /// <summary>2,4 et 5 GHz, puis 6 GHz seulement si un réseau y est capté.</summary>
    internal static IReadOnlyList<WifiBandViewModel> From(IReadOnlyList<WifiNetwork> networks, WifiAdvice? advice)
    {
        var bands = new List<WifiBandViewModel>(3);
        foreach (var band in new[] { WifiBand.Band2_4GHz, WifiBand.Band5GHz, WifiBand.Band6GHz })
        {
            var seen = networks.Where(n => n.Band == band && WifiChannelAnalyzer.Span(n) is not null).ToArray();
            if (band == WifiBand.Band6GHz && seen.Length == 0) continue;
            var isAdvised = advice?.Own.Band == band;
            bands.Add(new WifiBandViewModel(band, AxisChannels(band, seen), seen,
                isAdvised ? advice!.BetterChannel : null, isAdvised ? advice!.Own.Elements.ChannelWidthMhz : 20));
        }

        return bands;
    }

    /// <summary>Canaux habituels de la bande, prolongés jusqu'aux canaux occupés qui n'y sont pas.</summary>
    private static int[] AxisChannels(WifiBand band, IReadOnlyList<WifiNetwork> networks)
    {
        IReadOnlyList<int> usual = band switch
        {
            WifiBand.Band2_4GHz => WifiChannelAnalyzer.Channels2_4GHz,
            WifiBand.Band5GHz => WifiChannelAnalyzer.Channels5GHz,
            _ => WifiAdvisor.Channels6GHz,
        };
        var step = band == WifiBand.Band2_4GHz ? 1 : 4;
        var last = networks.Where(n => n.Band != WifiBand.Band6GHz || n.Channel != 2).Select(n => n.Channel).DefaultIfEmpty(0).Max();
        var channels = usual.ToList();
        while (channels[^1] < last) channels.Add(channels[^1] + step);
        return [.. channels];
    }

    private static string Describe(WifiBand band, IReadOnlyList<int> channels, IReadOnlyList<WifiNetwork> networks)
    {
        var count = networks.Count switch
        {
            0 => Lang.T("aucun réseau", "no network"),
            1 => Lang.T("1 réseau", "1 network"),
            var n => Lang.T($"{n} réseaux", $"{n} networks"),
        };
        // En 2,4 GHz, les canaux se chevauchent : « libre » n'y a de sens que pour 1, 6 et 11, et le conseil s'en charge.
        if (networks.Count == 0 || band == WifiBand.Band2_4GHz) return count;

        var spans = networks.Select(WifiChannelAnalyzer.Span).OfType<(double Low, double High)>().ToArray();
        var ranges = new List<(int First, int Last)>();
        var isOpen = false;
        foreach (var channel in channels)
        {
            var f = WifiChannelAnalyzer.Frequency(band, channel);
            var isFree = !spans.Any(s => s.Low < f + 10 && f - 10 < s.High);
            if (isFree && isOpen) ranges[^1] = (ranges[^1].First, channel);
            else if (isFree) ranges.Add((channel, channel));
            isOpen = isFree;
        }

        if (ranges.Count is 0 or > MaxFreeRanges) return count;
        var texts = ranges.Select(r => r.First == r.Last ? $"{r.First}" : Lang.T($"{r.First} à {r.Last}", $"{r.First} to {r.Last}")).ToArray();
        var list = texts.Length == 1 ? texts[0] : string.Join(", ", texts[..^1]) + Lang.T(" et ", " and ") + texts[^1];
        return ranges.Count == 1 && ranges[0].First == ranges[0].Last
            ? Lang.T($"{count}, canal {list} libre", $"{count}, channel {list} free")
            : Lang.T($"{count}, canaux {list} libres", $"{count}, channels {list} free");
    }
}

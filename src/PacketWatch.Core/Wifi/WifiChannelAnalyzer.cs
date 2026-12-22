using PacketWatch.Core.Localization;
using System.Globalization;

namespace PacketWatch.Core.Wifi;

/// <summary>
/// Plan de fréquences (2,4 / 5 / 6 GHz) et occupation des canaux (§V2.4.2). Sans état, thread-safe.
/// Un point d'accès occupe la bande de sa largeur : en 5 / 6 GHz, regroupements fixes de la norme (36-40, 36-48, 36-64…) ;
/// en 2,4 GHz, canal secondaire au-dessus ou au-dessous selon l'élément HT Operation.
/// </summary>
public sealed class WifiChannelAnalyzer : IWifiChannelAnalyzer
{
    public static WifiChannelAnalyzer Instance { get; } = new();

    /// <summary>Canaux de 20 MHz affichés en 2,4 GHz (Europe : 1 à 13 ; 14 ajouté s'il est utilisé).</summary>
    public static IReadOnlyList<int> Channels2_4GHz { get; } = Enumerable.Range(1, 13).ToArray();

    /// <summary>Canaux de 20 MHz affichés en 5 GHz (UNII-1 à UNII-3 ; 169-177 ajoutés s'ils sont utilisés).</summary>
    public static IReadOnlyList<int> Channels5GHz { get; } =
        [36, 40, 44, 48, 52, 56, 60, 64, 100, 104, 108, 112, 116, 120, 124, 128, 132, 136, 140, 144, 149, 153, 157, 161, 165];

    /// <summary>Canaux conseillés en 2,4 GHz (sans chevauchement).</summary>
    private static readonly int[] Recommended2_4GHz = [1, 6, 11];

    public (WifiBand Band, int Channel) FromFrequency(int centerFrequencyMhz) => centerFrequencyMhz switch
    {
        2484 => (WifiBand.Band2_4GHz, 14),
        >= 2412 and <= 2472 when (centerFrequencyMhz - 2407) % 5 == 0 => (WifiBand.Band2_4GHz, (centerFrequencyMhz - 2407) / 5),
        5935 => (WifiBand.Band6GHz, 2),
        >= 5160 and <= 5885 when centerFrequencyMhz % 5 == 0 => (WifiBand.Band5GHz, (centerFrequencyMhz - 5000) / 5),
        >= 5955 and <= 7115 when (centerFrequencyMhz - 5950) % 5 == 0 => (WifiBand.Band6GHz, (centerFrequencyMhz - 5950) / 5),
        _ => (WifiBand.Unknown, 0),
    };

    /// <summary>Fréquence centrale d'un canal de 20 MHz ; 0 si hors plan.</summary>
    public static int Frequency(WifiBand band, int channel) => band switch
    {
        WifiBand.Band2_4GHz when channel == 14 => 2484,
        WifiBand.Band2_4GHz when channel is >= 1 and <= 13 => 2407 + 5 * channel,
        WifiBand.Band5GHz when channel is >= 32 and <= 177 => 5000 + 5 * channel,
        WifiBand.Band6GHz when channel == 2 => 5935,
        WifiBand.Band6GHz when channel is >= 1 and <= 233 => 5950 + 5 * channel,
        _ => 0,
    };

    public IReadOnlyList<ChannelOccupancy> ComputeOccupancy(IReadOnlyList<WifiNetwork> networks)
    {
        var spans = new List<(WifiBand Band, double Low, double High, bool Connected)>();
        foreach (var n in networks ?? [])
        {
            if (n is not null && n.Band is WifiBand.Band2_4GHz or WifiBand.Band5GHz && Span(n) is { } s)
            {
                spans.Add((n.Band, s.Low, s.High, n.IsConnected));
            }
        }

        var result = new List<ChannelOccupancy>();
        foreach (var band in new[] { WifiBand.Band2_4GHz, WifiBand.Band5GHz })
        {
            var channels = new SortedSet<int>(band == WifiBand.Band2_4GHz ? Channels2_4GHz : Channels5GHz);
            foreach (var n in networks ?? [])
            {
                if (n is not null && n.Band == band && Frequency(band, n.Channel) != 0)
                {
                    channels.Add(n.Channel);
                }
            }

            foreach (var channel in channels)
            {
                var f = Frequency(band, channel);
                double low = f - 10, high = f + 10;
                var count = 0;
                var connected = false;
                foreach (var s in spans)
                {
                    if (s.Band != band)
                    {
                        continue;
                    }

                    if (s.Low < high && low < s.High)
                    {
                        count++;
                    }

                    if (s.Connected && s.Low <= low && high <= s.High)
                    {
                        connected = true;
                    }
                }

                result.Add(new ChannelOccupancy(band, channel, count, connected));
            }
        }

        return result;
    }

    /// <summary>Bande de fréquences occupée par un point d'accès (MHz) ; <c>null</c> si hors plan.</summary>
    public static (double Low, double High)? Span(WifiNetwork network)
    {
        var f = Frequency(network.Band, network.Channel);
        if (f == 0)
        {
            return null;
        }

        var width = network.Elements.ChannelWidthMhz;
        if (network.Band == WifiBand.Band2_4GHz)
        {
            if (width >= 40)
            {
                var offset = network.Elements.SecondaryChannelOffset;
                if (offset == 0)
                {
                    offset = network.Channel <= 7 ? 1 : -1; // Direction inconnue : celle qui reste dans la bande.
                }

                double center = f + offset * 10;
                return (center - 20, center + 20);
            }

            return (f - 10, f + 10);
        }

        if (width is not (40 or 80 or 160))
        {
            return (f - 10, f + 10);
        }

        // Regroupements fixes : rang du canal dans son bloc de base (36, 100, 149 en 5 GHz ; 1 en 6 GHz).
        int baseChannel = network.Band switch
        {
            WifiBand.Band5GHz when network.Channel is >= 36 and <= 64 => 36,
            WifiBand.Band5GHz when network.Channel is >= 100 and <= 144 => 100,
            WifiBand.Band5GHz when network.Channel >= 149 => 149,
            WifiBand.Band6GHz when network.Channel != 2 => 1,
            _ => 0,
        };

        if (baseChannel == 0 || (network.Channel - baseChannel) % 4 != 0)
        {
            return (f - 10, f + 10);
        }

        var perBlock = width / 20;
        var index = (network.Channel - baseChannel) / 4;
        var first = baseChannel + index / perBlock * perBlock * 4;
        double low = Frequency(network.Band, first) - 10;
        return (low, low + width);
    }

    /// <summary>Phrase de synthèse de l'occupation (réseau connecté, canal le plus libre).</summary>
    public static string Summarize(IReadOnlyList<WifiNetwork> networks, IReadOnlyList<ChannelOccupancy> channels)
    {
        networks ??= [];
        channels ??= [];
        if (!networks.Any(n => n.Band is WifiBand.Band2_4GHz or WifiBand.Band5GHz))
        {
            return networks.Count == 0
                ? Lang.T("Aucun point d'accès détecté.", "No access point detected.")
                : Lang.T("Aucun point d'accès en 2,4 ou 5 GHz.", "No access point on 2.4 or 5 GHz.");
        }

        var connected = networks.FirstOrDefault(n => n.IsConnected);
        if (connected is not null && connected.Band is WifiBand.Band2_4GHz or WifiBand.Band5GHz)
        {
            var own = channels.Where(c => c.Band == connected.Band && c.IsConnectedChannel).ToList();
            var others = own.Count == 0 ? 0 : Math.Max(0, own.Max(c => c.OverlappingCount) - 1);
            var where = Lang.T($"Votre réseau (canal {connected.Channel}, {BandName(connected.Band)})",
                $"Your network (channel {connected.Channel}, {BandName(connected.Band)})");
            var shared = others switch
            {
                0 => Lang.T($"{where} ne partage son canal avec aucun autre point d'accès.",
                    $"{where} does not share its channel with any other access point."),
                1 => Lang.T($"{where} partage son canal avec 1 autre point d'accès.",
                    $"{where} shares its channel with 1 other access point."),
                _ => Lang.T($"{where} partage son canal avec {others} autres points d'accès.",
                    $"{where} shares its channel with {others} other access points."),
            };

            var best = Freest(channels, connected.Band);
            if (best is { } b && b.OverlappingCount < others && !own.Any(c => c.Channel == b.Channel))
            {
                return Lang.T($"{shared} Le canal {b.Channel} est le moins encombré ({Count(b.OverlappingCount)}).",
                    $"{shared} Channel {b.Channel} is the least busy ({Count(b.OverlappingCount)}).");
            }

            return others == 0 ? shared : Lang.T($"{shared} C'est l'un des canaux les moins encombrés.",
                $"{shared} It is one of the least busy channels.");
        }

        // À égalité, le canal où sont réellement installés le plus de points d'accès (canal primaire).
        var busiest = channels.Where(c => c.OverlappingCount > 0)
            .OrderByDescending(c => c.OverlappingCount)
            .ThenByDescending(c => networks.Count(n => n.Band == c.Band && n.Channel == c.Channel))
            .FirstOrDefault();
        var parts = new List<string>();
        if (busiest is not null)
        {
            parts.Add(Lang.T($"Canal le plus encombré : {busiest.Channel} en {BandName(busiest.Band)} ({Count(busiest.OverlappingCount)}).",
                $"Busiest channel: {busiest.Channel} on {BandName(busiest.Band)} ({Count(busiest.OverlappingCount)})."));
        }

        var free = new List<string>();
        foreach (var band in new[] { WifiBand.Band2_4GHz, WifiBand.Band5GHz })
        {
            if (Freest(channels, band) is { } f)
            {
                free.Add(Lang.T($"{f.Channel} en {BandName(band)}", $"{f.Channel} on {BandName(band)}"));
            }
        }

        if (free.Count > 0)
        {
            parts.Add(Lang.T($"Canaux les plus libres : {string.Join(", ", free)}.",
                $"Least busy channels: {string.Join(", ", free)}."));
        }

        return string.Join(" ", parts);
    }

    private static ChannelOccupancy? Freest(IReadOnlyList<ChannelOccupancy> channels, WifiBand band)
    {
        var candidates = channels.Where(c => c.Band == band);
        if (band == WifiBand.Band2_4GHz)
        {
            candidates = candidates.Where(c => Recommended2_4GHz.Contains(c.Channel));
        }

        return candidates.OrderBy(c => c.OverlappingCount).ThenBy(c => c.Channel).FirstOrDefault();
    }

    private static string Count(int n) => n switch
    {
        0 => Lang.T("aucun point d'accès", "no access point"),
        1 => Lang.T("1 point d'accès", "1 access point"),
        _ => n.ToString(CultureInfo.InvariantCulture) + Lang.T(" points d'accès", " access points"),
    };

    public static string BandName(WifiBand band) => band switch
    {
        WifiBand.Band2_4GHz => Lang.T("2,4 GHz", "2.4 GHz"),
        WifiBand.Band5GHz => "5 GHz",
        WifiBand.Band6GHz => "6 GHz",
        _ => Lang.T("bande inconnue", "unknown band"),
    };
}

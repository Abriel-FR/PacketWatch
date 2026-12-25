namespace PacketWatch.Core.Wifi;

/// <summary>Conseil de canal pour le réseau connecté.</summary>
/// <param name="Own">Réseau connecté.</param>
/// <param name="Others">Autres points d'accès qui chevauchent son canal, largeur comprise, et dont le signal compte.</param>
/// <param name="BetterChannel">Canal moins chargé, à la même largeur ; <c>null</c> si aucun ne fait mieux.</param>
/// <param name="BetterOthers">Points d'accès dont le signal compte sur ce canal.</param>
/// <param name="FaintOthers">Points d'accès sur le canal actuel, trop faibles pour compter (<see cref="WifiAdvisor.IsFaint"/>).</param>
public sealed record WifiAdvice(WifiNetwork Own, int Others, int? BetterChannel, int BetterOthers, int FaintOthers = 0);

/// <summary>Canal le plus libre pour le réseau connecté, dans sa bande et à sa largeur. Règles fixes, sans état.</summary>
public static class WifiAdvisor
{
    /// <summary>Sous ce signal, un voisin est « très faible » (même repère que le guide) : une carte Wi-Fi ne l'attend presque plus pour émettre.</summary>
    private const int FaintDbm = -80;

    /// <summary>Écart qui laisse passer les débits élevés malgré le voisin.</summary>
    private const int FaintGapDb = 25;

    /// <summary>Canaux de 20 MHz proposés en 6 GHz (Europe : 5945 à 6425 MHz).</summary>
    public static IReadOnlyList<int> Channels6GHz { get; } = [.. Enumerable.Range(0, 24).Select(i => 1 + 4 * i)];

    /// <summary>Canaux 5 GHz partagés avec les radars : la box doit les quitter si elle en détecte un.</summary>
    public static bool IsSharedWithRadars(WifiBand band, int channel) => band == WifiBand.Band5GHz && channel is >= 52 and <= 144;

    /// <summary>Conseil pour le réseau connecté ; <c>null</c> s'il n'y en a pas ou si son canal est inconnu.</summary>
    public static WifiAdvice? Advise(IReadOnlyList<WifiNetwork> networks)
    {
        if (networks.FirstOrDefault(n => n.IsConnected) is not { } own || WifiChannelAnalyzer.Span(own) is not { } span) return null;

        var others = networks.Where(n => !ReferenceEquals(n, own) && n.Band == own.Band && !IsSameRadio(own, n))
            .Select(n => (Span: WifiChannelAnalyzer.Span(n), IsFaint: IsFaint(own, n))).Where(n => n.Span is not null).ToArray();
        int Overlapping((double Low, double High) s, bool isFaint) =>
            others.Count(o => o.IsFaint == isFaint && o.Span!.Value.Low < s.High && s.Low < o.Span.Value.High);

        var current = Overlapping(span, false);
        var faint = Overlapping(span, true);
        var best = Candidates(own, networks)
            .Select(c => (Channel: c, Span: WifiChannelAnalyzer.Span(own.Band, c, own.Elements.ChannelWidthMhz, 0)!.Value))
            .Select(c => (c.Channel, Others: Overlapping(c.Span, false), Faint: Overlapping(c.Span, true)))
            .OrderBy(c => c.Others).ThenBy(c => IsSharedWithRadars(own.Band, c.Channel)).ThenBy(c => c.Faint).ThenBy(c => c.Channel)
            .First();
        return best.Others < current ? new WifiAdvice(own, current, best.Channel, best.Others, faint) : new WifiAdvice(own, current, null, 0, faint);
    }

    /// <summary>Voisin très faible, et loin sous le signal du réseau connecté : il ne vaut pas un changement de canal.</summary>
    internal static bool IsFaint(WifiNetwork own, WifiNetwork other) =>
        other.RssiDbm < FaintDbm && own.RssiDbm - other.RssiDbm >= FaintGapDb;

    /// <summary>
    /// Second nom émis par le même appareil (réseau invité, par exemple) : même canal et même adresse MAC, premier et dernier octets mis à part.
    /// Il suivrait la box sur un autre canal, il ne compte donc pas parmi les autres.
    /// </summary>
    internal static bool IsSameRadio(WifiNetwork a, WifiNetwork b)
    {
        if (a.Band != b.Band || a.Channel != b.Channel) return false;
        byte[] x = a.Bssid.GetAddressBytes(), y = b.Bssid.GetAddressBytes();
        return x.Length == 6 && y.Length == 6 && x.AsSpan(1, 4).SequenceEqual(y.AsSpan(1, 4));
    }

    private static IEnumerable<int> Candidates(WifiNetwork own, IReadOnlyList<WifiNetwork> networks)
    {
        var width = own.Elements.ChannelWidthMhz;
        switch (own.Band)
        {
            case WifiBand.Band2_4GHz:
                return [1, 6, 11];
            case WifiBand.Band6GHz:
                return [5, 21, 37, 53, 69, 85];   // canaux où les appareils cherchent d'abord un réseau
            default:
                // 144 et au-delà ne sont pas proposés par toutes les box : seulement s'ils servent déjà ici.
                var hasUpper = networks.Any(n => n.Band == WifiBand.Band5GHz && n.Channel >= 144);
                return WifiChannelAnalyzer.Channels5GHz.Where(c =>
                {
                    var (low, high) = WifiChannelAnalyzer.Span(WifiBand.Band5GHz, c, width, 0)!.Value;
                    var isWholeBlock = WifiChannelAnalyzer.Channels5GHz.Count(x => InSpan(x, low, high)) == Math.Max(1, (int)(high - low) / 20);
                    return isWholeBlock && (hasUpper || !InSpan(144, low, high) && c < 144);
                });
        }
    }

    private static bool InSpan(int channel, double low, double high) => WifiChannelAnalyzer.Frequency(WifiBand.Band5GHz, channel) is var f && f > low && f < high;
}

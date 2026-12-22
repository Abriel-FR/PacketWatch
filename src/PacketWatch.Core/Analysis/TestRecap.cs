using PacketWatch.Core.Export;
using PacketWatch.Core.Host;
using PacketWatch.Core.Localization;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Analysis;

/// <summary>Ton de la synthèse (couleur de la conclusion).</summary>
public enum RecapTone
{
    Neutral,
    Good,
    Warning,
    Bad,
}

/// <summary>Un épisode de pertes ou de lenteur, situé sur la route.</summary>
public readonly record struct LocatedEpisode(SignalEpisode Episode, EpisodeLocation Location);

/// <summary>Un élément de « Ce qui s'est passé ».</summary>
/// <param name="OffsetMs">Instant, en ms depuis le démarrage du test.</param>
/// <param name="Title">« 4 pertes d'affilée », « Vitesse changée ».</param>
/// <param name="Detail">Précision ; <c>null</c> s'il n'y a rien à ajouter.</param>
/// <param name="IsHostEvent">Événement du poste, en bleu comme dans la grille.</param>
public sealed record RecapItem(int OffsetMs, string Title, string? Detail, bool IsHostEvent = false);

/// <summary>Synthèse : une conclusion, son explication et une remarque facultative.</summary>
public sealed record RecapSynthesis(RecapTone Tone, string Headline, string Text, string? Note = null);

/// <summary>Tout ce que le récapitulatif lit d'un test. Le test doit avoir démarré.</summary>
public sealed record RecapInput(SessionInfo Info, StatisticsSnapshot Statistics)
{
    /// <summary>Épisodes, dans l'ordre chronologique.</summary>
    public IReadOnlyList<LocatedEpisode> Episodes { get; init; } = [];

    public IReadOnlyList<SessionMarker> Markers { get; init; } = [];

    /// <summary>Événements du poste et cause probable ; <c>null</c> sans relevé du poste.</summary>
    public HostCorrelation? Correlation { get; init; }

    public HostOptions HostOptions { get; init; } = new();

    public PathSnapshot? Path { get; init; }

    /// <summary>Box, opérateur et Internet, interrogés en même temps que la destination.</summary>
    public IReadOnlyList<TestPoint> Points { get; init; } = [];
}

/// <summary>
/// « Ce qui s'est passé » et « Synthèse » d'un test : textes produits par des règles fixes, à partir des seules mesures du
/// test. Quand les mesures ne permettent pas de situer une perte, le texte le dit.
/// </summary>
public static class TestRecap
{
    /// <summary>Éléments affichés ; les plus anciens restent visibles dans la grille.</summary>
    public const int MaxItems = 50;

    private const int MinPingsForSilence = 5;

    /// <summary>
    /// Lit un test entier, en une fois : fichier ouvert pour une comparaison. Un onglet de test tient ces données à jour au fil des pings.
    /// </summary>
    public static RecapInput InputFor(IMonitoringSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        var info = session.Info ?? throw new InvalidOperationException("Aucun test démarré.");
        var count = session.Results.Count;
        var path = session.Path?.Snapshot();
        var episodes = new SignalEpisodes();
        episodes.Reset(session.Results);
        episodes.Update(count, info.Profile);
        return new RecapInput(info, session.Statistics)
        {
            Episodes = [.. episodes.Closed.Concat(episodes.Open).Select(e => new LocatedEpisode(e,
                EpisodeLocator.Locate(e, path, hop => session.Path?.GetSamples(hop), session.Results, session.Points)))],
            Markers = session.GetMarkers(),
            Correlation = session.Host is { } host
                ? HostCorrelator.Instance.Correlate(session.Results, count, host.GetEvents(DateTimeOffset.MinValue), info.StartedAt, session.Options.Host)
                : null,
            HostOptions = session.Options.Host,
            Path = path,
            Points = session.Points,
        };
    }

    // ── Ce qui s'est passé ───────────────────────────────────────────────

    /// <summary>Les <see cref="MaxItems"/> derniers événements du test, du plus récent au plus ancien.</summary>
    public static IReadOnlyList<RecapItem> Items(RecapInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var items = new List<RecapItem>();
        foreach (var e in input.Episodes.TakeLast(MaxItems)) items.Add(ForEpisode(e, input));
        foreach (var m in input.Markers.Where(IsShown).TakeLast(MaxItems)) items.Add(ForMarker(m));
        if (input.Correlation is { } correlation)
        {
            foreach (var impact in correlation.Impacts.TakeLast(MaxItems)) items.Add(ForHostEvent(impact, input));
        }

        return [.. items.OrderByDescending(i => i.OffsetMs).Take(MaxItems)];
    }

    /// <summary>Pause et reprise sont des gestes de l'utilisateur ; les événements du poste viennent de la corrélation.</summary>
    private static bool IsShown(SessionMarker m) =>
        m.Kind is MarkerKind.NetworkLost or MarkerKind.NetworkRestored or MarkerKind.RouteChanged or MarkerKind.PathChanged;

    private static RecapItem ForEpisode(LocatedEpisode located, RecapInput input)
    {
        var e = located.Episode;
        var duration = ReportFormat.Duration(Math.Max(1000, e.EndOffsetMs - e.StartOffsetMs));
        if (e.Kind == EpisodeKind.Slow)
        {
            return new RecapItem(e.StartOffsetMs,
                Lang.T($"{e.Count} réponses lentes en {duration}", $"{e.Count} slow replies in {duration}"),
                Lang.T($"{input.Info.Profile.BadFromMs} ms ou plus.", $"{input.Info.Profile.BadFromMs} ms or more."));
        }

        var title = e.Count == 1 ? Lang.T("1 perte", "1 loss")
            : e.IsContinuous ? Lang.T($"{e.Count} pertes d'affilée", $"{e.Count} losses in a row")
            : Lang.T($"{e.Count} pertes en {duration}", $"{e.Count} losses in {duration}");
        return new RecapItem(e.StartOffsetMs, title, Where(located, input.Path));
    }

    private static string? Where(LocatedEpisode located, PathSnapshot? path) => located.Location.Place switch
    {
        EpisodePlace.Computer => Lang.T("Ce poste n'avait plus de réseau.", "This computer had no network."),
        EpisodePlace.Gateway => Lang.T("Dès la box, premier équipement de la route.", "From the router, the first device on the route."),
        EpisodePlace.Path => Lang.T($"À partir de l'équipement {Hop(located.Location.Hop, path)}.", $"From device {Hop(located.Location.Hop, path)}."),
        EpisodePlace.Internet => Lang.T("Après la box : Internet ne répondait pas non plus.", "After the router: the Internet was not replying either."),
        EpisodePlace.Destination => Lang.T("Destination seule, le reste de la route répond.", "Destination only, the rest of the route replies."),
        _ when path is null || path.Hops.Count < 2 => null,
        _ when located.Episode.Count == 1 => Lang.T("Trop brève pour être située sur la route.", "Too short to be located on the route."),
        _ => Lang.T("Trop brèves ou irrégulières pour être situées sur la route.", "Too short or irregular to be located on the route."),
    };

    private static RecapItem ForMarker(SessionMarker m)
    {
        var (title, detail) = Split(MarkerLabels.For(m), " · ");
        return new RecapItem(m.OffsetMs, title, detail);
    }

    private static RecapItem ForHostEvent(HostEventImpact impact, RecapInput input)
    {
        var (title, change) = Split(HostText.Label(impact.Event), Lang.T(" : ", ": "));
        var losses = impact.LossesWithin > 0 ? HostText.Impact(impact, input.HostOptions) : null;
        var detail = change is null ? losses : losses is null ? change : $"{change}, {losses}";
        var offset = (impact.Event.Timestamp - input.Info.StartedAt).TotalMilliseconds;
        return new RecapItem((int)Math.Clamp(offset, 0, int.MaxValue), title, detail, IsHostEvent: true);
    }

    private static (string Title, string? Detail) Split(string label, string separator)
    {
        var at = label.IndexOf(separator, StringComparison.Ordinal);
        return at < 0 ? (label, null) : (label[..at], label[(at + separator.Length)..]);
    }

    // ── Synthèse ─────────────────────────────────────────────────────────

    /// <summary>Conclusion sur tout le test, de la plus sûre à la plus vague.</summary>
    public static RecapSynthesis Synthesis(RecapInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var st = input.Statistics;
        if (st.Completed == 0)
        {
            return new RecapSynthesis(RecapTone.Neutral, Lang.T("En attente des premières réponses.", "Waiting for the first replies."),
                Lang.T("La synthèse apparaît après quelques secondes de test.", "The summary appears after a few seconds of testing."));
        }

        var synthesis = st.Lost == 0 ? WithoutLoss(input)
            : st.Received == 0 && st.Completed >= MinPingsForSilence ? NeverAnswered(input)
            : FromComputer(input) ?? Isolated(input) ?? FromRoute(input) ?? FromLastMinute(input) ?? Unlocated(st);
        return synthesis.Note is null ? synthesis with { Note = RateLimited(input.Path) } : synthesis;
    }

    private static RecapSynthesis WithoutLoss(RecapInput input)
    {
        var sent = ReportFormat.Count(input.Statistics.Completed);
        var slow = input.Episodes.Where(e => e.Episode.Kind == EpisodeKind.Slow).Select(e => e.Episode).ToArray();
        if (slow.Length == 0)
        {
            return new RecapSynthesis(RecapTone.Good, Lang.T("Aucune anomalie.", "Nothing abnormal."),
                Lang.T($"{sent} pings envoyés, aucune perte.", $"{sent} pings sent, no loss."));
        }

        var count = slow.Sum(e => e.Count);
        var last = Clock(input.Info, slow[^1].StartOffsetMs);
        return new RecapSynthesis(RecapTone.Warning, Lang.T("Aucune perte, mais des ralentissements.", "No loss, but some slowdowns."),
            slow.Length == 1
                ? Lang.T($"{count} réponses lentes, à {last}. Un téléchargement ou une sauvegarde en cours peut suffire à l'expliquer.",
                    $"{count} slow replies, at {last}. A download or a backup in progress may be enough to explain it.")
                : Lang.T($"{count} réponses lentes en {slow.Length} fois, la dernière à {last}. Un téléchargement ou une sauvegarde en cours peut suffire à l'expliquer.",
                    $"{count} slow replies on {slow.Length} occasions, the last at {last}. A download or a backup in progress may be enough to explain it."));
    }

    private static RecapSynthesis NeverAnswered(RecapInput input)
    {
        if (input.Episodes.Any(e => e.Location.Place == EpisodePlace.Computer)) return NoNetwork(input);

        var routeAnswers = input.Points.Any(p => p.HasReplied)
            || input.Path?.Hops.Any(h => h.Role != HopRole.Destination && h.Statistics.Received > 0) == true;
        return routeAnswers
            ? new RecapSynthesis(RecapTone.Bad, Lang.T("La destination ne répond pas au ping.", "The destination does not reply to pings."),
                Lang.T("La route répond, pas la destination. Elle est peut-être éteinte, ou elle ignore le ping : testez un port sur la ligne « Service » pour le savoir.",
                    "The route replies, the destination does not. It may be off, or it ignores pings: test a port on the “Service” line to find out."))
            : new RecapSynthesis(RecapTone.Bad, Lang.T("Aucune réponse.", "No reply."),
                Lang.T("La destination n'a jamais répondu. Vérifiez l'adresse et la connexion de ce poste, ou testez un port sur la ligne « Service ».",
                    "The destination has never replied. Check the address and this computer's connection, or test a port on the “Service” line."));
    }

    private static RecapSynthesis? FromComputer(RecapInput input)
    {
        if (input.Correlation?.ProbableCause is not { } cause) return null;
        var summary = HostText.CorrelationSummary(input.Correlation, input.HostOptions);
        return new RecapSynthesis(RecapTone.Bad,
            Lang.T("Le problème vient probablement de ce poste.", "The problem probably comes from this computer."),
            $"{HostText.ProbableCause(input.Correlation)}. {summary}. {Advice(cause)}");
    }

    private static string Advice(HostEventCategory cause) => cause switch
    {
        HostEventCategory.Link => Lang.T("Vérifiez le câble et le port de la box.", "Check the cable and the router port."),
        HostEventCategory.Wifi => Lang.T("Rapprochez-vous du point d'accès ou essayez avec un câble.", "Move closer to the access point or try with a cable."),
        HostEventCategory.AddressDhcp => Lang.T("Vérifiez l'attribution des adresses sur la box.", "Check how the router assigns addresses."),
        HostEventCategory.Vpn => Lang.T("Refaites le test sans le VPN.", "Run the test again without the VPN."),
        HostEventCategory.Adapter => Lang.T("Vérifiez le câble, puis le pilote de la carte réseau.", "Check the cable, then the network card driver."),
        _ => Lang.T("Ce poste s'est mis en veille pendant le test.", "This computer went to sleep during the test."),
    };

    /// <summary>Rares pertes d'un ou deux pings : situées, mais ce n'est pas une coupure.</summary>
    private static RecapSynthesis? Isolated(RecapInput input)
    {
        var st = input.Statistics;
        var losses = input.Episodes.Where(e => e.Episode.Kind == EpisodeKind.Loss).ToArray();
        if (st.LossPercent >= 1 || st.WorstLossStreak >= 3 || losses.Any(e => e.Episode.Count >= 3)) return null;

        var places = losses.Select(e => e.Location.Place).Distinct().ToArray();
        var where = places switch
        {
            [] or [EpisodePlace.Unknown] => Lang.T("Trop brèves pour être situées sur la route ; sans gravité si elles restent rares.",
                "Too short to be located on the route; not serious if they stay rare."),
            [EpisodePlace.Gateway] => Lang.T("La box a perdu les siens au même instant : vérifiez le câble ou le Wi-Fi si cela se reproduit.",
                "The router lost its own at the same moment: check the cable or the Wi-Fi if it happens again."),
            [EpisodePlace.Destination] => Lang.T("Le reste de la route répondait au même instant ; sans gravité si cela reste rare.",
                "The rest of the route was replying at the same moment; not serious if it stays rare."),
            _ => Lang.T("La liste ci-dessus les situe ; sans gravité si elles restent rares.",
                "The list above locates them; not serious if they stay rare."),
        };
        return new RecapSynthesis(RecapTone.Warning,
            st.Lost == 1 ? Lang.T("Une perte isolée.", "One isolated loss.") : Lang.T("Quelques pertes isolées.", "A few isolated losses."),
            $"{Share(st)} {where}");
    }

    /// <summary>Lieu qui réunit au moins la moitié des pertes situées.</summary>
    private static RecapSynthesis? FromRoute(RecapInput input)
    {
        var losses = input.Episodes.Where(e => e.Episode.Kind == EpisodeKind.Loss).ToArray();
        var located = losses.Where(e => e.Location.Place != EpisodePlace.Unknown).ToArray();
        if (located.Length == 0) return null;

        var top = located.GroupBy(e => e.Location).OrderByDescending(g => g.Sum(e => e.Episode.Count)).First();
        if (top.Sum(e => e.Episode.Count) * 2 < located.Sum(e => e.Episode.Count))
        {
            return new RecapSynthesis(RecapTone.Bad, Lang.T("Des coupures à plusieurs endroits.", "Outages in several places."),
                Lang.T($"{located.Length} épisodes de pertes, sans point commun sur la route. La liste ci-dessus les situe un par un.",
                    $"{located.Length} loss episodes, with nothing in common on the route. The list above locates them one by one."));
        }

        var episodes = top.ToArray();
        var when = When(input.Info, episodes);
        var hop = Hop(top.Key.Hop, input.Path);
        var (headline, text) = top.Key.Place switch
        {
            EpisodePlace.Computer => (NoNetwork(input).Headline, Lang.T($"{when}, les pings n'ont pas pu partir. Vérifiez le câble ou le Wi-Fi.",
                $"{when}, the pings could not be sent. Check the cable or the Wi-Fi.")),
            EpisodePlace.Gateway => (Lang.T("La coupure commence chez vous.", "The outage starts on your side."),
                Lang.T($"{when}, la box ne répondait plus non plus. Vérifiez le câble ou le Wi-Fi, puis la box.",
                    $"{when}, the router was not replying either. Check the cable or the Wi-Fi, then the router.")),
            EpisodePlace.Path => (Lang.T("La coupure commence en cours de route.", "The outage starts along the route."),
                Lang.T($"{when}, plus rien ne répondait à partir de l'équipement {hop}. Le problème est là ou juste avant, souvent chez l'opérateur.",
                    $"{when}, nothing replied from device {hop} onwards. The problem is there or just before, often at the provider.")),
            EpisodePlace.Internet => (Lang.T("La coupure est après votre box.", "The outage is beyond your router."),
                Lang.T($"{when}, la box répondait mais Internet ne répondait plus non plus. Le problème vient de l'opérateur ou de plus loin.",
                    $"{when}, the router was replying but the Internet was not replying either. The problem is at the provider or further away.")),
            _ => (Lang.T("Le problème est du côté de la destination.", "The problem is on the destination side."),
                Lang.T($"{when}, elle ne répondait plus alors que le reste de la route répondait.",
                    $"{when}, it stopped replying while the rest of the route was replying.")),
        };

        var rest = losses.Where(e => e.Location != top.Key).Sum(e => e.Episode.Count);
        var note = rest switch
        {
            0 => null,
            1 => Lang.T("1 autre perte n'entre pas dans cette explication.", "1 other loss is not covered by this explanation."),
            _ => Lang.T($"{ReportFormat.Count(rest)} autres pertes n'entrent pas dans cette explication.",
                $"{ReportFormat.Count(rest)} other losses are not covered by this explanation."),
        };
        return new RecapSynthesis(RecapTone.Bad, headline, text, note);
    }

    private static RecapSynthesis NoNetwork(RecapInput input)
    {
        var card = input.Info.Route?.InterfaceName;
        return new RecapSynthesis(RecapTone.Bad, Lang.T("Ce poste a perdu le réseau.", "This computer lost its network."),
            card is null
                ? Lang.T("Les pings n'ont pas pu partir. Vérifiez le câble ou le Wi-Fi.", "The pings could not be sent. Check the cable or the Wi-Fi.")
                : Lang.T($"Les pings n'ont pas pu partir par la carte {card}. Vérifiez le câble ou le Wi-Fi.",
                    $"The pings could not be sent through the {card} card. Check the cable or the Wi-Fi."));
    }

    /// <summary>Pertes éparses mais continues : l'analyse du chemin sur la dernière minute les situe quand même.</summary>
    private static RecapSynthesis? FromLastMinute(RecapInput input)
    {
        if (input.Path?.Findings.FirstOrDefault(f => f.Kind == PathFindingKind.LossFromHop) is not { } finding) return null;
        var destination = finding.DestinationLossPercent ?? finding.HopLossPercent;
        var loss = ReportFormat.ShortPercent(destination);
        return finding.Hop == 1
            ? new RecapSynthesis(RecapTone.Bad, Lang.T("Les pertes commencent dès la box.", "The losses start at the router."),
                Lang.T($"Sur la dernière minute, la destination perd {loss} et la box perd déjà. Vérifiez le câble ou le Wi-Fi, puis la box.",
                    $"Over the last minute, the destination loses {loss} and the router is already losing. Check the cable or the Wi-Fi, then the router."))
            : new RecapSynthesis(RecapTone.Bad, Lang.T("Les pertes commencent en cours de route.", "The losses start along the route."),
                Lang.T($"Sur la dernière minute, la destination perd {loss}, et les pertes commencent à l'équipement {Hop(finding.Hop, input.Path)}.",
                    $"Over the last minute, the destination loses {loss}, and the losses start at device {Hop(finding.Hop, input.Path)}."));
    }

    private static RecapSynthesis Unlocated(StatisticsSnapshot st) =>
        new(RecapTone.Warning, Lang.T("Des pertes, sans origine visible.", "Losses, with no visible origin."),
            Share(st) + " " + Lang.T("Laissez le test tourner : une coupure de quelques secondes suffit pour la situer sur la route.",
                "Keep the test running: an outage of a few seconds is enough to locate it on the route."));

    /// <summary>« 2 sur 1 000 pings (0,2 %). »</summary>
    private static string Share(StatisticsSnapshot st) =>
        Lang.T($"{ReportFormat.Count(st.Lost)} sur {ReportFormat.Count(st.Completed)} pings ({ReportFormat.ShortPercent(st.LossPercent)}).",
            $"{ReportFormat.Count(st.Lost)} of {ReportFormat.Count(st.Completed)} pings ({ReportFormat.ShortPercent(st.LossPercent)}).");

    private static string? RateLimited(PathSnapshot? path) =>
        path?.Findings.FirstOrDefault(f => f.Kind == PathFindingKind.NotPropagated) is { } f
            ? Lang.T($"L'équipement {Hop(f.Hop, path)} limite ses réponses au ping : ses pertes ne touchent pas la destination.",
                $"Device {Hop(f.Hop, path)} limits its ping replies: its losses do not affect the destination.")
            : null;

    /// <summary>« À 14:05:26 », « À 3 reprises, la dernière à 14:05:26 ».</summary>
    private static string When(SessionInfo info, LocatedEpisode[] episodes)
    {
        var last = Clock(info, episodes[^1].Episode.StartOffsetMs);
        return episodes.Length == 1
            ? Lang.T($"À {last}", $"At {last}")
            : Lang.T($"À {episodes.Length} reprises, la dernière à {last}", $"{episodes.Length} times, the last at {last}");
    }

    /// <summary>« 3 (203.0.113.1) » ; numéro seul si l'adresse est inconnue.</summary>
    private static string Hop(int number, PathSnapshot? path)
    {
        var address = path?.Hops.FirstOrDefault(h => h.Number == number)?.Responders.MaxBy(r => r.LastRound)?.Address;
        return address is null ? number.ToString(ReportFormat.Culture) : $"{number} ({address})";
    }

    private static string Clock(SessionInfo info, int offsetMs) => ReportFormat.Clock(ReportFormat.At(info, offsetMs));
}

using PacketWatch.Core.Classification;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Analysis;

/// <summary>Nature d'un épisode du récapitulatif « Ce qui s'est passé ».</summary>
public enum EpisodeKind
{
    /// <summary>Pings perdus.</summary>
    Loss,

    /// <summary>Réponses lentes (catégorie « mauvais » du profil).</summary>
    Slow,
}

/// <summary>Premier point de la route touché pendant un épisode de pertes.</summary>
public enum EpisodePlace
{
    /// <summary>Trop bref, trop irrégulier, ou chemin inconnu : aucune conclusion.</summary>
    Unknown,

    /// <summary>Le poste n'avait plus de réseau.</summary>
    Computer,

    /// <summary>Dès le premier équipement (la box).</summary>
    Gateway,

    /// <summary>À partir d'un équipement plus loin sur la route.</summary>
    Path,

    /// <summary>Après la box : le repère Internet ne répond plus non plus.</summary>
    Internet,

    /// <summary>La destination seule : le reste de la route répond.</summary>
    Destination,
}

/// <summary>Lieu d'un épisode ; <paramref name="Hop"/> : numéro de l'équipement pour <see cref="EpisodePlace.Path"/>.</summary>
public readonly record struct EpisodeLocation(EpisodePlace Place, int Hop = 0);

/// <summary>Pertes (ou réponses lentes) rapprochées, regroupées en un seul épisode.</summary>
/// <param name="Kind">Pertes ou réponses lentes.</param>
/// <param name="StartOffsetMs">Envoi du premier ping touché, en ms depuis le démarrage du test.</param>
/// <param name="EndOffsetMs">Envoi du dernier ping touché.</param>
/// <param name="Count">Pings touchés.</param>
/// <param name="Span">Pings envoyés du premier au dernier ping touché, réussis compris.</param>
/// <param name="NoNetwork">Pings touchés faute de réseau sur le poste.</param>
public sealed record SignalEpisode(EpisodeKind Kind, int StartOffsetMs, int EndOffsetMs, int Count, int Span, int NoNetwork = 0)
{
    /// <summary>Numéro du premier ping touché ; <see cref="Span"/> pings plus loin, l'épisode est fini.</summary>
    public int FirstSequence { get; init; }

    /// <summary>Tous les pings de l'épisode sont touchés, sans réponse entre eux.</summary>
    public bool IsContinuous => Count == Span;
}

/// <summary>
/// Regroupe les pertes et les réponses lentes d'un test en épisodes. Seuls les résultats arrivés depuis l'appel précédent
/// sont lus (arrêt au premier ping en vol, repris au suivant) : le coût ne dépend pas de la durée du test.
/// </summary>
public sealed class SignalEpisodes
{
    /// <summary>Deux pertes séparées de moins de 5 s appartiennent au même épisode.</summary>
    public const int GapMs = 5000;

    /// <summary>Réponses lentes à partir desquelles un épisode est signalé (une seule réponse lente est banale).</summary>
    public const int MinSlow = 3;

    private const int ChunkSize = 512;

    private readonly ISignalClassifier _classifier;
    private readonly List<SignalEpisode> _closed = [];
    private readonly List<SignalEpisode> _open = new(2);
    private Run _loss, _slow;
    private IResultStore? _store;
    private int _next;

    public SignalEpisodes(ISignalClassifier? classifier = null)
    {
        _classifier = classifier ?? SignalClassifier.Instance;
    }

    /// <summary>Épisodes terminés, dans l'ordre où ils se sont terminés. La liste ne fait que grandir.</summary>
    public IReadOnlyList<SignalEpisode> Closed => _closed;

    /// <summary>Épisodes qui peuvent encore grandir (moins de 5 s depuis le dernier ping touché).</summary>
    public IReadOnlyList<SignalEpisode> Open => _open;

    /// <summary>Nouveau test, ou aucun : tout est oublié.</summary>
    public void Reset(IResultStore? store)
    {
        _store = store;
        _next = 0;
        _closed.Clear();
        _open.Clear();
        _loss = default;
        _slow = default;
    }

    /// <summary>Lit les nouveaux résultats, jusqu'à la séquence <paramref name="count"/> exclue.</summary>
    public void Update(int count, ThresholdProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (_store is not { } store) return;
        count = Math.Clamp(count, 0, store.Count);
        var buffer = new ProbeResult[Math.Min(ChunkSize, Math.Max(0, count - _next))];
        var pending = false;
        while (_next < count && !pending)
        {
            var n = store.CopyTo(_next, buffer.AsSpan(0, Math.Min(buffer.Length, count - _next)));
            if (n <= 0) break;
            for (var i = 0; i < n; i++)
            {
                var level = _classifier.Classify(buffer[i], profile);
                if (level == SignalLevel.Pending)
                {
                    pending = true;   // en vol : relu au prochain appel
                    break;
                }

                Add(buffer[i], level);
                _next++;
            }
        }

        _open.Clear();
        if (_loss.Count > 0) _open.Add(_loss.ToEpisode(EpisodeKind.Loss));
        if (_slow.Count >= MinSlow) _open.Add(_slow.ToEpisode(EpisodeKind.Slow));
    }

    private void Add(in ProbeResult r, SignalLevel level)
    {
        if (_loss.Count > 0 && r.OffsetMs - _loss.End > GapMs)
        {
            _closed.Add(_loss.ToEpisode(EpisodeKind.Loss));
            _loss = default;
        }

        if (_slow.Count > 0 && r.OffsetMs - _slow.End > GapMs)
        {
            if (_slow.Count >= MinSlow) _closed.Add(_slow.ToEpisode(EpisodeKind.Slow));
            _slow = default;
        }

        if (level == SignalLevel.Lost) _loss.Add(r);
        else if (level == SignalLevel.Bad) _slow.Add(r);
    }

    private struct Run
    {
        public int Count, End;
        private int _start, _firstSequence, _lastSequence, _noNetwork;

        public void Add(in ProbeResult r)
        {
            if (Count++ == 0)
            {
                _start = r.OffsetMs;
                _firstSequence = r.Sequence;
            }

            End = r.OffsetMs;
            _lastSequence = r.Sequence;
            if (r.Status == ProbeStatus.NetworkUnavailable) _noNetwork++;
        }

        public readonly SignalEpisode ToEpisode(EpisodeKind kind) =>
            new(kind, _start, End, Count, _lastSequence - _firstSequence + 1, _noNetwork) { FirstSequence = _firstSequence };
    }
}

/// <summary>
/// Situe un épisode de pertes sur la route : d'après les relevés du chemin faits au même moment, sinon d'après les pings
/// partis au même instant vers la box, l'opérateur et Internet. Ceux-ci situent même une perte isolée.
/// </summary>
public static class EpisodeLocator
{
    /// <summary>Relevés du chemin nécessaires pour conclure (un relevé par seconde).</summary>
    public const int MinRounds = 2;

    /// <summary>Marge autour de l'épisode : un relevé part au plus tard une demi-seconde avant ou après.</summary>
    private const int MarginMs = 500;

    /// <summary>Pings relus au plus : la fin d'une longue coupure suffit à la situer.</summary>
    private const int MaxSequences = 600;

    /// <param name="episode">Épisode à situer.</param>
    /// <param name="path">Dernier instantané du chemin ; <c>null</c> sans relevé.</param>
    /// <param name="samples">Relevés d'un équipement, par numéro (<see cref="IPathTracker.GetSamples"/>).</param>
    /// <param name="results">Pings de la destination ; <c>null</c> : les points ne sont pas comparés.</param>
    /// <param name="points">Points interrogés au même instant (<see cref="IMonitoringSession.Points"/>).</param>
    public static EpisodeLocation Locate(SignalEpisode episode, PathSnapshot? path, Func<int, IHopSampleStore?> samples,
                                         IResultStore? results = null, IReadOnlyList<TestPoint>? points = null)
    {
        ArgumentNullException.ThrowIfNull(episode);
        ArgumentNullException.ThrowIfNull(samples);
        if (episode.Kind != EpisodeKind.Loss) return default;
        if (episode.NoNetwork * 2 >= episode.Count) return new EpisodeLocation(EpisodePlace.Computer);

        var byPath = FromPath(episode, path, samples);
        if (results is null || points is null || byPath.Place is not (EpisodePlace.Unknown or EpisodePlace.Destination)) return byPath;

        // Le chemin ne voit pas Internet : « la destination seule » devient faux si le repère tombe en même temps.
        var byPoints = FromPoints(episode, results, points);
        return byPath.Place == EpisodePlace.Unknown || byPoints.Place == EpisodePlace.Internet ? byPoints : byPath;
    }

    private static EpisodeLocation FromPath(SignalEpisode episode, PathSnapshot? path, Func<int, IHopSampleStore?> samples)
    {
        // Pertes éparses : la route se relève une fois par seconde, elle ne peut pas les situer.
        if (path is null || episode.Count * 2 < episode.Span) return default;

        var first = 0;       // premier équipement qui a répondu ou perdu pendant l'épisode
        var culprit = 0;     // début de la suite d'équipements touchés, jusqu'au dernier
        foreach (var hop in path.Hops)
        {
            if (hop.Role == HopRole.Destination || samples(hop.Number) is not { } store) continue;
            var (ok, lost) = Count(store, episode.StartOffsetMs - MarginMs, episode.EndOffsetMs + MarginMs);
            if (ok + lost < MinRounds) continue;
            if (first == 0) first = hop.Number;
            if (lost <= ok) culprit = 0;   // il répond : ce qui précède n'est pas en cause
            else if (culprit == 0) culprit = hop.Number;
        }

        if (first == 0) return default;
        return culprit switch
        {
            0 => new EpisodeLocation(EpisodePlace.Destination),
            1 => new EpisodeLocation(EpisodePlace.Gateway, 1),
            _ => new EpisodeLocation(EpisodePlace.Path, culprit),
        };
    }

    /// <summary>Premier point touché dont tous les suivants le sont aussi. Un point qui ignore le ping ne compte pas.</summary>
    private static EpisodeLocation FromPoints(SignalEpisode episode, IResultStore results, IReadOnlyList<TestPoint> points)
    {
        TestPoint? previous = null, beforeCulprit = null, culprit = null;
        foreach (var point in points)
        {
            if (!point.HasReplied || Touched(episode, results, point) is not { } touched) continue;
            if (!touched) culprit = null;   // il répond : ce qui précède n'est pas en cause
            else if (culprit is null) (culprit, beforeCulprit) = (point, previous);
            previous = point;
        }

        return (culprit?.Role, previous?.Role) switch
        {
            (null, null or TestPointRole.Gateway) => default,   // la box répond, mais rien n'est mesuré après elle
            (null, _) => new EpisodeLocation(EpisodePlace.Destination),
            (TestPointRole.Gateway, _) => new EpisodeLocation(EpisodePlace.Gateway, 1),
            _ when beforeCulprit is null => default,            // la box est peut-être déjà touchée
            (TestPointRole.Operator, _) => new EpisodeLocation(EpisodePlace.Path, culprit!.Hop),
            _ => new EpisodeLocation(EpisodePlace.Internet),
        };
    }

    /// <summary>Le point a perdu au moins la moitié des pings perdus par la destination ; <c>null</c> sans mesure commune.</summary>
    private static bool? Touched(SignalEpisode episode, IResultStore results, TestPoint point)
    {
        var end = Math.Min(episode.FirstSequence + episode.Span, Math.Min(results.Count, point.Results.Count));
        var start = Math.Max(Math.Max(episode.FirstSequence, point.FirstSequence), end - MaxSequences);
        int ok = 0, lost = 0;
        for (var sequence = start; sequence < end; sequence++)
        {
            if (!results[sequence].IsFailure) continue;
            var r = point.Results[sequence];
            if (r.IsSuccess) ok++;
            else if (r.IsFailure) lost++;
        }

        return ok + lost == 0 ? null : lost >= ok;
    }

    private static (int Ok, int Lost) Count(IHopSampleStore store, int from, int to)
    {
        int ok = 0, lost = 0;
        for (var round = FirstRoundFrom(store, from); round < store.EndRound; round++)
        {
            var s = store[round];
            if (s.OffsetMs > to) break;
            if (s.IsSuccess) ok++;
            else if (s.IsLoss) lost++;
        }

        return (ok, lost);
    }

    /// <summary>Premier tour envoyé à partir de <paramref name="offsetMs"/> (les envois croissent avec les tours).</summary>
    private static int FirstRoundFrom(IHopSampleStore store, int offsetMs)
    {
        int lo = store.FirstRound, hi = store.EndRound;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (store[mid].OffsetMs < offsetMs) lo = mid + 1;
            else hi = mid;
        }

        return lo;
    }
}

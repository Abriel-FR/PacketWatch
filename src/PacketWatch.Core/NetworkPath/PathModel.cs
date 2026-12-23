using System.Net;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.NetworkPath;

/// <summary>Une adresse ayant répondu pour un saut (état mutable interne).</summary>
internal sealed class ResponderState(IPAddress address)
{
    public IPAddress Address { get; } = address;
    public long Replies;
    public int LastRound = -1;
}

/// <summary>État mutable d'un saut, manipulé uniquement sous le verrou du relevé.</summary>
internal sealed class HopState(int number, int firstRound)
{
    /// <summary>Réponses récentes examinées pour l'alternance (« 2 adresses »).</summary>
    internal const int AlternationWindow = 10;

    public int Number { get; } = number;
    public HopSampleStore Store { get; } = new(firstRound);
    public List<ResponderState> Responders { get; } = [];
    public Queue<int> Recent { get; } = new();

    /// <summary>Répondant stabilisé (dernier connu, même si le saut est devenu muet) ; -1 si jamais vu.</summary>
    public int CurrentIndex = -1;
    public int CandidateIndex = -1;
    public int CandidateStreak;

    public bool Silent;
    public int FailStreak;
    public bool LaterAnsweredDuringStreak;

    public long Sent;
    public long Received;
    public long Lost;
    public long RttSum;
    public int MinRtt = int.MaxValue;
    public int MaxRtt;
    public int LossStreak;
    public int LossStreakStart;
    public int WorstLossStreak;
    public int WorstLossStreakStart;

    public IPAddress? LastKnown => CurrentIndex >= 0 ? Responders[CurrentIndex].Address : null;

    public bool IsAlternating => Recent.Distinct().Skip(1).Any();
}

/// <summary>
/// Logique du relevé du chemin (§V2.2.1), sans entrée/sortie ni horloge : découverte, tours, sauts muets,
/// changements de chemin, statistiques et explications. Non thread-safe : appelé sous le verrou de <see cref="PathTracker"/>.
/// </summary>
/// <remarks>
/// <para>Saut muet (écart lot 11) : saut intermédiaire jamais entendu à la découverte, ou <see cref="PathOptions.SilentRounds"/>
/// échecs consécutifs alors qu'un saut plus lointain a répondu pendant la série. Les échecs de la série sont alors
/// requalifiés en <see cref="SignalLevel.Silent"/>. Le dernier saut n'est jamais muet (une coupure reste une perte).</para>
/// <para>Longueur du chemin : ne raccourcit que si la destination répond à un TTL plus petit ; une découverte où la
/// destination se tait ne retire aucun saut.</para>
/// </remarks>
internal sealed class PathModel
{
    /// <summary>Échantillons minimaux sur la fenêtre avant toute explication (évite le bruit du démarrage).</summary>
    internal const int MinAnalysisSamples = 10;

    /// <summary>Index maximal d'un répondant (255 = <see cref="HopSample.NoResponder"/>).</summary>
    private const int MaxResponders = 254;

    private readonly PathOptions _options;
    private readonly ISignalClassifier _classifier;
    private readonly List<HopState> _hops = [];
    private readonly List<IPAddress> _newResponders = [];
    private int _lastRoundOffset;

    public PathModel(IPAddress target, PathOptions options, ISignalClassifier classifier)
    {
        Target = target;
        _options = options;
        _classifier = classifier;
    }

    public IPAddress Target { get; }

    /// <summary>Sauts actifs (1 à <see cref="Length"/>).</summary>
    public int Length { get; private set; }

    /// <summary>Prochain numéro de tour.</summary>
    public int Rounds { get; private set; }

    public bool Discovered { get; private set; }

    public bool DestinationReached { get; private set; }

    /// <summary>Dernière découverte ou dernier tour où tout a échoué en « réseau indisponible ».</summary>
    public bool Unavailable { get; private set; }

    public int? StableSinceOffsetMs { get; private set; }

    public int? LastDiscoveryOffsetMs { get; private set; }

    /// <summary>Dernière tentative de découverte, même sans résultat ; <c>null</c> avant la première.</summary>
    public int? LastDiscoveryAttemptOffsetMs { get; private set; }

    /// <summary>Découvertes complètes appliquées (la première comprise), lot 21.</summary>
    public int DiscoveryCount { get; private set; }

    /// <summary>Réponses de la destination à suivre avec la même durée de vie avant de la retenir (routes multiples : aucune).</summary>
    internal const int StableReplyTtl = 5;

    private int? _replyTtl;
    private int _replyTtlStreak;

    /// <summary>Un tour a vu la destination plus tôt, ou un routeur à la place de la destination : redécouvrir.</summary>
    public bool RediscoveryHint { get; set; }

    public IHopSampleStore? GetSamples(int hop) => hop >= 1 && hop <= _hops.Count ? _hops[hop - 1].Store : null;

    /// <summary>Adresses apparues depuis le dernier appel (pour le DNS inverse).</summary>
    public IReadOnlyList<IPAddress> DrainNewResponders()
    {
        if (_newResponders.Count == 0)
        {
            return [];
        }

        var list = _newResponders.ToArray();
        _newResponders.Clear();
        return list;
    }

    // ------------------------------------------------------------------ Découverte

    /// <param name="outcomes">Réponses des TTL 1 à n (index = TTL - 1).</param>
    /// <param name="offsetMs">Instant d'envoi.</param>
    /// <returns>Changements de longueur à marquer.</returns>
    public List<PathChange> ApplyDiscovery(ReadOnlySpan<TtlPingOutcome> outcomes, int offsetMs)
    {
        var changes = new List<PathChange>();
        LastDiscoveryAttemptOffsetMs = offsetMs;

        var anySuccess = false;
        var allUnavailable = outcomes.Length > 0;
        int destination = 0, lastResponder = 0;
        for (var i = 0; i < outcomes.Length; i++)
        {
            var o = outcomes[i];
            if (o.IsSuccess)
            {
                anySuccess = true;
                lastResponder = i + 1;
                if (destination == 0 && IsFromDestination(o))
                {
                    destination = i + 1;
                }
            }

            if (o.Status != ProbeStatus.NetworkUnavailable)
            {
                allUnavailable = false;
            }
        }

        if (!anySuccess && allUnavailable)
        {
            Unavailable = true;
            return changes;
        }

        Unavailable = false;
        var reached = destination > 0;
        var length = reached ? destination : lastResponder;

        if (Discovered)
        {
            if (!reached)
            {
                // Destination muette pendant cette découverte : on ne retire rien.
                reached = DestinationReached;
                length = DestinationReached ? Length : Math.Max(length, Length);
            }
            else if (DestinationReached && length != Length)
            {
                changes.Add(length > Length
                    ? new PathChange(length, null, Target)
                    : new PathChange(Length, Target, null));
                StableSinceOffsetMs = offsetMs;
            }
        }

        for (var h = 1; h <= length; h++)
        {
            if (h > _hops.Count)
            {
                _hops.Add(new HopState(h, Rounds));
            }

            if (!Discovered || h > Length)
            {
                InitFromDiscovery(_hops[h - 1], h <= outcomes.Length ? outcomes[h - 1] : default, h < length);
            }
        }

        Length = length;
        DestinationReached = reached;
        LastDiscoveryOffsetMs = offsetMs;
        DiscoveryCount++;
        if (!Discovered)
        {
            Discovered = true;
            StableSinceOffsetMs = offsetMs;
        }

        return changes;
    }

    private void InitFromDiscovery(HopState hop, TtlPingOutcome outcome, bool intermediate)
    {
        if (outcome.IsSuccess)
        {
            var index = AddResponder(hop, outcome.Responder!);
            if (hop.CurrentIndex < 0)
            {
                hop.CurrentIndex = index;
            }

            hop.Silent = false;
            hop.FailStreak = 0;
            hop.LaterAnsweredDuringStreak = false;
        }
        else if (hop.CurrentIndex < 0 && intermediate)
        {
            hop.Silent = true;
        }
    }

    // ------------------------------------------------------------------ Tours

    /// <param name="outcomes">Réponses des sauts 1 à <see cref="Length"/> (index = n° - 1).</param>
    /// <param name="offsetMs">Instant d'envoi du tour.</param>
    /// <returns>Changements de répondant stabilisés pendant ce tour.</returns>
    public List<PathChange> ApplyRound(ReadOnlySpan<TtlPingOutcome> outcomes, int offsetMs)
    {
        var changes = new List<PathChange>();
        var round = Rounds++;
        _lastRoundOffset = offsetMs;

        var n = Math.Min(outcomes.Length, Length);
        Span<bool> laterAnswered = n <= 64 ? stackalloc bool[n] : new bool[n];
        var seen = false;
        for (var i = n - 1; i >= 0; i--)
        {
            laterAnswered[i] = seen;
            seen |= outcomes[i].IsSuccess;
        }

        var allUnavailable = n > 0;
        for (var i = 0; i < n; i++)
        {
            var hop = _hops[i];
            var o = outcomes[i];
            if (o.Status != ProbeStatus.NetworkUnavailable)
            {
                allUnavailable = false;
            }

            if (o.IsSuccess)
            {
                var fromDestination = IsFromDestination(o);
                if ((fromDestination && i + 1 < Length) || (!fromDestination && i + 1 == Length && DestinationReached))
                {
                    RediscoveryHint = true;
                }

                RecordSuccess(hop, o, round, offsetMs, changes);
                if (fromDestination && i + 1 == Length)
                {
                    _replyTtlStreak = o.ReplyTtl == _replyTtl ? _replyTtlStreak + 1 : 1;
                    _replyTtl = o.ReplyTtl;
                }
            }
            else
            {
                RecordFailure(hop, o.Status, round, offsetMs, laterAnswered[i]);
            }
        }

        Unavailable = allUnavailable;
        return changes;
    }

    private void RecordSuccess(HopState hop, TtlPingOutcome o, int round, int offsetMs, List<PathChange> changes)
    {
        var index = AddResponder(hop, o.Responder!);
        var responder = hop.Responders[index];
        responder.Replies++;
        responder.LastRound = round;

        hop.FailStreak = 0;
        hop.LaterAnsweredDuringStreak = false;
        hop.Silent = false;
        TrackResponder(hop, index, offsetMs, changes);

        var profile = _classifier.SelectProfile(responder.Address);
        var level = _classifier.Classify(new ProbeResult(round, offsetMs, o.RttMs, ProbeStatus.Success), profile);
        hop.Store.Append(new HopSample(round, offsetMs, o.RttMs, ProbeStatus.Success, level, (byte)index));

        hop.Sent++;
        hop.Received++;
        hop.RttSum += o.RttMs;
        hop.MinRtt = Math.Min(hop.MinRtt, o.RttMs);
        hop.MaxRtt = Math.Max(hop.MaxRtt, o.RttMs);
        hop.LossStreak = 0;
    }

    private void RecordFailure(HopState hop, ProbeStatus status, int round, int offsetMs, bool laterAnswered)
    {
        if (status is ProbeStatus.Pending or ProbeStatus.Success)
        {
            status = ProbeStatus.Error; // Success sans répondant : incohérent, compté comme échec
        }

        hop.FailStreak++;
        hop.LaterAnsweredDuringStreak |= laterAnswered;

        SignalLevel level;
        if (hop.Silent)
        {
            level = SignalLevel.Silent;
        }
        else if (hop.FailStreak >= _options.SilentRounds && hop.LaterAnsweredDuringStreak)
        {
            hop.Silent = true;
            level = SignalLevel.Silent;
            RequalifyStreakAsSilent(hop, hop.FailStreak - 1);
        }
        else
        {
            level = SignalLevel.Lost;
            hop.Sent++;
            hop.Lost++;
            CountLoss(hop, offsetMs);
        }

        hop.Store.Append(new HopSample(round, offsetMs, 0, status, level, HopSample.NoResponder));
    }

    private static void CountLoss(HopState hop, int offsetMs)
    {
        if (hop.LossStreak == 0)
        {
            hop.LossStreakStart = offsetMs;
        }

        hop.LossStreak++;
        if (hop.LossStreak > hop.WorstLossStreak)
        {
            hop.WorstLossStreak = hop.LossStreak;
            hop.WorstLossStreakStart = hop.LossStreakStart;
        }
    }

    /// <summary>Les échecs qui ont précédé le passage en muet ne sont pas des pertes : requalification et recalcul des séries.</summary>
    private static void RequalifyStreakAsSilent(HopState hop, int count)
    {
        var store = hop.Store;
        for (var r = store.EndRound - 1; count > 0 && r >= store.FirstRound; r--, count--)
        {
            var s = store[r];
            if (s.Level != SignalLevel.Lost)
            {
                break;
            }

            store.Update(s with { Level = SignalLevel.Silent });
            hop.Sent--;
            hop.Lost--;
        }

        hop.LossStreak = hop.WorstLossStreak = 0;
        hop.LossStreakStart = hop.WorstLossStreakStart = 0;
        var buffer = new HopSample[1024];
        for (var r = store.FirstRound; ;)
        {
            var copied = store.CopyTo(r, buffer);
            if (copied == 0)
            {
                break;
            }

            foreach (var s in buffer.AsSpan(0, copied))
            {
                if (s.IsSuccess)
                {
                    hop.LossStreak = 0;
                }
                else if (s.Level == SignalLevel.Lost)
                {
                    CountLoss(hop, s.OffsetMs);
                }
            }

            r += copied;
        }
    }

    private void TrackResponder(HopState hop, int index, int offsetMs, List<PathChange> changes)
    {
        hop.Recent.Enqueue(index);
        while (hop.Recent.Count > HopState.AlternationWindow)
        {
            hop.Recent.Dequeue();
        }

        if (hop.CurrentIndex < 0)
        {
            hop.CurrentIndex = index; // premier répondant d'un saut muet : pas un changement de chemin
            return;
        }

        if (index == hop.CurrentIndex)
        {
            hop.CandidateIndex = -1;
            hop.CandidateStreak = 0;
            return;
        }

        if (index == hop.CandidateIndex)
        {
            hop.CandidateStreak++;
        }
        else
        {
            hop.CandidateIndex = index;
            hop.CandidateStreak = 1;
        }

        if (hop.CandidateStreak >= _options.PathChangeRounds)
        {
            var previous = hop.Responders[hop.CurrentIndex].Address;
            hop.CurrentIndex = index;
            hop.CandidateIndex = -1;
            hop.CandidateStreak = 0;
            hop.Recent.Clear();
            hop.Recent.Enqueue(index);
            changes.Add(new PathChange(hop.Number, previous, hop.Responders[index].Address));
            StableSinceOffsetMs = offsetMs;
        }
    }

    private int AddResponder(HopState hop, IPAddress address)
    {
        for (var i = 0; i < hop.Responders.Count; i++)
        {
            if (hop.Responders[i].Address.Equals(address))
            {
                return i;
            }
        }

        if (hop.Responders.Count >= MaxResponders)
        {
            return MaxResponders - 1;
        }

        hop.Responders.Add(new ResponderState(address));
        _newResponders.Add(address);
        return hop.Responders.Count - 1;
    }

    private bool IsFromDestination(in TtlPingOutcome o) => o.IsDestination || Target.Equals(o.Responder);

    // ------------------------------------------------------------------ Instantané

    public PathSnapshot Snapshot(PathState state, IReverseNameResolver? names, Nearby.IHopVendorResolver? vendors = null)
    {
        if (!Discovered && !Unavailable)
        {
            return PathSnapshot.Empty with { State = state, Target = Target };
        }

        var cutoff = (long)_lastRoundOffset - (long)_options.LossAnalysisWindow.TotalMilliseconds;
        var hops = new PathHop[Length];
        var recent = new (long Ok, long Lost)[Length];
        for (var i = 0; i < Length; i++)
        {
            var hop = _hops[i];
            recent[i] = CountRecent(hop.Store, cutoff);
            hops[i] = BuildHop(hop, names, vendors, Percent(recent[i]));
        }

        return new PathSnapshot(state, Target, hops, Rounds, DestinationReached,
            StableSinceOffsetMs, LastDiscoveryOffsetMs, Unavailable ? [] : BuildFindings(hops, recent))
        {
            Rediscoveries = Math.Max(0, DiscoveryCount - 1),
            ReplyTtl = _replyTtlStreak >= StableReplyTtl ? _replyTtl : null,
        };
    }

    private PathHop BuildHop(HopState hop, IReverseNameResolver? names, Nearby.IHopVendorResolver? vendors, double recentLoss)
    {
        var responders = new HopResponder[hop.Responders.Count];
        for (var i = 0; i < responders.Length; i++)
        {
            var r = hop.Responders[i];
            string? name = null;
            names?.TryGetCached(r.Address, out name);
            // Fabricant : saut 1 seulement (seul équipement présent dans la table des voisins, §V2.2.1).
            var vendor = hop.Number == 1 ? vendors?.GetVendor(r.Address) : null;
            responders[i] = new HopResponder(r.Address, name, vendor, r.Replies, r.LastRound);
        }

        var known = hop.LastKnown;
        var profile = known is null ? ThresholdProfile.Internet : _classifier.SelectProfile(known);
        var role = hop.Number == Length && DestinationReached ? HopRole.Destination
            : hop.Number == 1 ? HopRole.Gateway
            : known is not null && profile.Kind == ThresholdProfileKind.Lan ? HopRole.PrivateNetwork
            : HopRole.None;

        var hasRtt = hop.Received > 0;
        var stats = new StatisticsSnapshot(
            hop.Sent,
            hop.Received,
            hop.Lost,
            hasRtt ? hop.MinRtt : null,
            hasRtt ? (double)hop.RttSum / hop.Received : null,
            hasRtt ? hop.MaxRtt : null,
            hop.WorstLossStreak,
            hop.WorstLossStreak > 0 ? hop.WorstLossStreakStart : null);

        return new PathHop(
            hop.Number,
            responders,
            hop.Silent || hop.CurrentIndex < 0 ? null : responders[hop.CurrentIndex],
            role,
            profile,
            hop.Silent,
            hop.IsAlternating,
            stats,
            recentLoss);
    }

    private List<PathFinding> BuildFindings(PathHop[] hops, (long Ok, long Lost)[] recent)
    {
        var findings = new List<PathFinding>();
        var n = hops.Length;
        if (!DestinationReached)
        {
            findings.Add(n == 0
                ? new PathFinding(PathFindingKind.DestinationSilent, 0, 0, null)
                : new PathFinding(PathFindingKind.DestinationSilent, n, hops[n - 1].RecentLossPercent, null));
            return findings;
        }

        if (n == 0)
        {
            return findings;
        }

        var threshold = _options.HopLossPercent;
        bool Analyzable(int i) => !hops[i].IsSilent && recent[i].Ok + recent[i].Lost >= MinAnalysisSamples;
        var destinationLoss = hops[n - 1].RecentLossPercent;

        // Pertes qui commencent à un saut et persistent jusqu'à la destination.
        var chainStart = n; // n° du premier saut de la chaîne ; n + 1 = pas de chaîne
        if (Analyzable(n - 1) && destinationLoss >= threshold)
        {
            for (var i = n - 2; i >= 0; i--)
            {
                if (!Analyzable(i))
                {
                    continue;
                }

                if (hops[i].RecentLossPercent >= threshold)
                {
                    chainStart = i + 1;
                }
                else
                {
                    break;
                }
            }

            findings.Add(new PathFinding(PathFindingKind.LossFromHop, chainStart, hops[chainStart - 1].RecentLossPercent, destinationLoss));
        }
        else
        {
            chainStart = n + 1;
        }

        // Pertes non propagées : le routeur limite ses réponses ICMP.
        var destinationAnalyzable = Analyzable(n - 1);
        for (var i = 0; i < Math.Min(chainStart - 1, n - 1); i++)
        {
            var loss = hops[i].RecentLossPercent;
            if (destinationAnalyzable && Analyzable(i) && loss >= threshold && destinationLoss < _options.NotPropagatedRatio * loss)
            {
                findings.Add(new PathFinding(PathFindingKind.NotPropagated, i + 1, loss, destinationLoss));
            }
        }

        return findings;
    }

    private static (long Ok, long Lost) CountRecent(HopSampleStore store, long cutoff)
    {
        long ok = 0, lost = 0;
        for (var r = store.EndRound - 1; r >= store.FirstRound; r--)
        {
            var s = store[r];
            if (s.OffsetMs < cutoff)
            {
                break;
            }

            if (s.IsSuccess)
            {
                ok++;
            }
            else if (s.Level == SignalLevel.Lost)
            {
                lost++;
            }
        }

        return (ok, lost);
    }

    private static double Percent((long Ok, long Lost) c) => c.Ok + c.Lost == 0 ? 0 : c.Lost * 100.0 / (c.Ok + c.Lost);
}

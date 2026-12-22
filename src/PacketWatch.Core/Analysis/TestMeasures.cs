using System.Net;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Analysis;

/// <summary>
/// Ce que la comparaison avant / après retient d'un test : les mesures de la destination seule. Le test peut être oublié
/// ensuite, même s'il dure des heures.
/// </summary>
public sealed record TestMeasures
{
    /// <summary>Pertes d'affilée à partir desquelles on parle de coupure (comme l'indicateur, <see cref="StabilityThresholds.MajorLossStreak"/>).</summary>
    public const int OutageStreak = 3;

    /// <summary>Un trou plus long entre deux pings (pause, veille, réseau perdu) n'est pas du temps mesuré.</summary>
    private const int MaxGapMs = 5000;

    private const int ChunkSize = 512;

    public required string Destination { get; init; }
    public required IPAddress Target { get; init; }
    public required ThresholdProfile Profile { get; init; }
    public required DateTimeOffset StartedAt { get; init; }
    public required int IntervalMs { get; init; }

    /// <summary>Carte réseau utilisée ; <c>null</c> si elle est inconnue.</summary>
    public string? Card { get; init; }

    public required StatisticsSnapshot Statistics { get; init; }

    /// <summary>Durée réellement mesurée, sans les pauses ni les trous.</summary>
    public required long MeasuredMs { get; init; }

    /// <summary>Séries de pertes, une perte isolée comprise.</summary>
    public int LossRuns { get; init; }

    /// <summary>Réponses lentes (catégorie « mauvais » du profil) et nombre de séries.</summary>
    public long Slow { get; init; }

    public int SlowRuns { get; init; }

    /// <summary>Séries d'au moins <see cref="OutageStreak"/> pertes, et pertes du réseau par le poste.</summary>
    public int Outages { get; init; }

    public long LongestOutageMs { get; init; }

    /// <summary>Synthèse du test, la même que dans son onglet.</summary>
    public required RecapSynthesis Synthesis { get; init; }

    public double SlowPercent => Statistics.Received == 0 ? 0 : Slow * 100.0 / Statistics.Received;

    public double OutagesPerHour => MeasuredMs <= 0 ? 0 : Outages * 3_600_000.0 / MeasuredMs;

    /// <param name="session">Test démarré ; les pings encore en vol sont ignorés.</param>
    public static TestMeasures From(IMonitoringSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        var info = session.Info ?? throw new InvalidOperationException("Aucun test démarré.");
        var scan = new Scan(info.Profile, session.Options.Probe.IntervalMs);
        var results = session.Results;
        var count = results.Count;
        var buffer = new ProbeResult[Math.Min(ChunkSize, Math.Max(1, count))];
        for (var start = 0; start < count;)
        {
            var n = results.CopyTo(start, buffer.AsSpan(0, Math.Min(buffer.Length, count - start)));
            if (n <= 0) break;
            for (var i = 0; i < n; i++) scan.Add(buffer[i]);
            start += n;
        }

        scan.CloseLosses();
        scan.AddNetworkLosses(session.GetMarkers());
        return new TestMeasures
        {
            Destination = info.Destination,
            Target = info.TargetAddress,
            Profile = info.Profile,
            StartedAt = info.StartedAt,
            IntervalMs = session.Options.Probe.IntervalMs,
            Card = info.Route?.InterfaceName is { Length: > 0 } card ? card : null,
            Statistics = session.Statistics,
            MeasuredMs = scan.MeasuredMs,
            LossRuns = scan.LossRuns,
            Slow = scan.Slow,
            SlowRuns = scan.SlowRuns,
            Outages = scan.Outages.Count,
            LongestOutageMs = scan.Outages.Count == 0 ? 0 : scan.Outages.Max(o => o.End - o.Start),
            Synthesis = TestRecap.Synthesis(TestRecap.InputFor(session)),
        };
    }

    /// <summary>Lecture des pings dans l'ordre, en une passe.</summary>
    private sealed class Scan(ThresholdProfile profile, int intervalMs)
    {
        private int _previous = -1;
        private int _lossStart, _lossEnd, _lossCount;
        private bool _inSlow;

        public long MeasuredMs { get; private set; }
        public int LossRuns { get; private set; }
        public long Slow { get; private set; }
        public int SlowRuns { get; private set; }
        public List<(long Start, long End)> Outages { get; } = [];

        public void Add(in ProbeResult r)
        {
            var level = SignalClassifier.Instance.Classify(r, profile);
            if (level == SignalLevel.Pending) return;

            // Chaque ping représente un intervalle ; un retard d'envoi court compte aussi.
            var step = _previous < 0 ? intervalMs : r.OffsetMs - _previous;
            var gap = step > Math.Max(MaxGapMs, 3 * intervalMs);
            MeasuredMs += gap ? intervalMs : Math.Max(0, step);
            if (gap) CloseLosses();   // deux pertes séparées par une pause ne forment pas une coupure
            _previous = r.OffsetMs;

            if (level == SignalLevel.Lost)
            {
                if (_lossCount++ == 0) _lossStart = r.OffsetMs;
                _lossEnd = r.OffsetMs + intervalMs;
            }
            else
            {
                CloseLosses();
            }

            var isSlow = level == SignalLevel.Bad;
            if (isSlow)
            {
                Slow++;
                if (!_inSlow) SlowRuns++;
            }

            _inSlow = isSlow;
        }

        public void CloseLosses()
        {
            if (_lossCount > 0) LossRuns++;
            if (_lossCount >= OutageStreak) Outages.Add((_lossStart, _lossEnd));
            _lossCount = 0;
        }

        /// <summary>
        /// Sans réseau, le poste n'envoie plus de pings : la coupure se lit dans les événements. Les pertes qui l'entourent en font partie.
        /// </summary>
        public void AddNetworkLosses(IReadOnlyList<SessionMarker> markers)
        {
            for (var i = 0; i < markers.Count; i++)
            {
                if (markers[i].Kind != MarkerKind.NetworkLost) continue;
                long start = markers[i].OffsetMs;
                long end = markers.Skip(i + 1).FirstOrDefault(m => m.Kind == MarkerKind.NetworkRestored)?.OffsetMs ?? start;
                bool Touches((long Start, long End) o) => o.Start <= end + MaxGapMs && o.End >= start - MaxGapMs;
                foreach (var o in Outages.Where(Touches).ToArray())
                {
                    start = Math.Min(start, o.Start);
                    end = Math.Max(end, o.End);
                    Outages.Remove(o);
                }

                Outages.Add((start, end));
            }
        }
    }
}

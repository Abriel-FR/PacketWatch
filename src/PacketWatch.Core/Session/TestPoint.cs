using System.Net;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Session;

/// <summary>Point de la route interrogé en même temps que la destination, du plus proche au plus lointain.</summary>
public enum TestPointRole
{
    /// <summary>Box : passerelle de la carte, ou premier équipement de la route.</summary>
    Gateway,

    /// <summary>Premier équipement public de la route après la box.</summary>
    Operator,

    /// <summary>Repère Internet (<see cref="PointProber.InternetFor"/>), hors de la route vers la destination.</summary>
    Internet,
}

/// <summary>
/// Un point de la vue « Tous les points » : son adresse et ses résultats, indexés par les mêmes séquences que la destination
/// (même colonne = même instant). Lecture sûre depuis le thread UI.
/// </summary>
/// <param name="role">Rôle du point.</param>
/// <param name="address">Première adresse interrogée.</param>
/// <param name="profile">Seuils de latence de cette adresse.</param>
/// <param name="hop">Numéro de l'équipement sur la route ; 0 s'il n'y est pas.</param>
/// <param name="firstSequence">Première séquence mesurée ; les précédentes sont vides (décalage -1).</param>
public sealed class TestPoint(TestPointRole role, IPAddress address, ThresholdProfile profile, int hop, int firstSequence)
{
    /// <summary>Séquences relues au plus pour <see cref="RecentLossPercent"/>.</summary>
    private const int MaxRecent = 600;

    private readonly ResultStore _results = Padded(firstSequence);
    private readonly StatisticsAccumulator _statistics = new();
    private volatile IPAddress _address = address;
    private volatile int _hop = hop;
    private volatile bool _hasReplied;

    public TestPointRole Role { get; } = role;

    public ThresholdProfile Profile { get; } = profile;

    public int FirstSequence { get; } = firstSequence;

    public IPAddress Address => _address;

    public int Hop => _hop;

    /// <summary>Résultats par séquence ; à lire à partir de <see cref="FirstSequence"/>.</summary>
    public IResultStore Results => _results;

    public StatisticsSnapshot Statistics => _statistics.Snapshot();

    /// <summary>Faux : ce point ignore le ping (ou n'a pas encore répondu), ses échecs ne sont pas des pertes.</summary>
    public bool HasReplied => _hasReplied;

    /// <summary>Catégorie affichée d'un résultat : un point qui n'a jamais répondu est muet, pas en panne.</summary>
    public SignalLevel Classify(in ProbeResult result, ISignalClassifier classifier)
    {
        ArgumentNullException.ThrowIfNull(classifier);
        var level = classifier.Classify(result, Profile);
        return level == SignalLevel.Lost && !HasReplied ? SignalLevel.Silent : level;
    }

    /// <summary>Perte sur la dernière minute (0 sans mesure).</summary>
    public double RecentLossPercent()
    {
        var count = _results.Count;
        var start = Math.Max(FirstSequence, count - MaxRecent);
        if (start >= count) return 0;
        var buffer = new ProbeResult[count - start];
        var n = _results.CopyTo(start, buffer);
        int completed = 0, lost = 0;
        for (var i = 0; i < n; i++)
        {
            if (buffer[i].Status == ProbeStatus.Pending || buffer[n - 1].OffsetMs - buffer[i].OffsetMs > 60_000) continue;
            completed++;
            if (buffer[i].IsFailure) lost++;
        }

        return completed == 0 ? 0 : lost * 100.0 / completed;
    }

    /// <summary>Adresse changée (nouvelle route) : les mesures suivent la nouvelle, dans le même point.</summary>
    internal void MoveTo(IPAddress next, int nextHop)
    {
        _address = next;
        _hop = nextHop;
    }

    /// <summary>Période extraite d'un test : ce point a répondu à un autre moment.</summary>
    internal void MarkReplied() => _hasReplied = true;

    /// <summary>Envoi : réserve la séquence, qui doit suivre la dernière.</summary>
    public void OnSent(in ProbeResult pending)
    {
        _results.Append(pending);
        _statistics.OnSent(pending);
    }

    public void OnCompleted(in ProbeResult result)
    {
        if (result.IsSuccess) _hasReplied = true;
        _results.Complete(result);

        // Les statistiques attendent des séquences qui partent de 0.
        _statistics.OnCompleted(result with { Sequence = result.Sequence - FirstSequence });
    }

    private static ResultStore Padded(int count)
    {
        var store = new ResultStore();
        for (var i = 0; i < count; i++) store.Append(new ProbeResult(i, -1, 0, ProbeStatus.Pending));
        return store;
    }
}

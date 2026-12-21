using PacketWatch.Core.Classification;
using PacketWatch.Core.Probing;

namespace PacketWatch.Core.NetworkPath;

/// <summary>
/// Échantillons d'un saut par blocs de taille fixe (même principe que <c>ResultStore</c>), indexés par tour commun.
/// Lecture sûre depuis le thread UI pendant l'écriture.
/// </summary>
public sealed class HopSampleStore : IHopSampleStore
{
    internal const int ChunkSize = 4096;

    private readonly object _gate = new();
    private readonly List<HopSample[]> _chunks = [];
    private int _count;

    public HopSampleStore(int firstRound)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(firstRound);
        FirstRound = firstRound;
    }

    public int FirstRound { get; }

    public int EndRound
    {
        get { lock (_gate) { return FirstRound + _count; } }
    }

    public HopSample this[int round]
    {
        get
        {
            lock (_gate)
            {
                var i = round - FirstRound;
                if (round < FirstRound || i >= _count)
                {
                    throw new ArgumentOutOfRangeException(nameof(round), round, "Tour hors de [FirstRound, EndRound[.");
                }

                return _chunks[i / ChunkSize][i % ChunkSize];
            }
        }
    }

    public int CopyTo(int startRound, Span<HopSample> destination)
    {
        lock (_gate)
        {
            var start = Math.Max(startRound, FirstRound) - FirstRound;
            var available = _count - start;
            if (available <= 0 || destination.IsEmpty)
            {
                return 0;
            }

            var total = Math.Min(available, destination.Length);
            var copied = 0;
            while (copied < total)
            {
                var i = start + copied;
                var offset = i % ChunkSize;
                var length = Math.Min(ChunkSize - offset, total - copied);
                _chunks[i / ChunkSize].AsSpan(offset, length).CopyTo(destination[copied..]);
                copied += length;
            }

            return total;
        }
    }

    /// <summary>
    /// Ajoute l'échantillon du tour <see cref="HopSample.Round"/> ; les tours manquants (saut retiré puis réapparu)
    /// sont comblés par des emplacements vides (<see cref="ProbeStatus.Pending"/>).
    /// </summary>
    /// <exception cref="ArgumentException">Tour déjà présent ou antérieur à <see cref="FirstRound"/>.</exception>
    internal void Append(in HopSample sample)
    {
        lock (_gate)
        {
            var end = FirstRound + _count;
            if (sample.Round < end)
            {
                throw new ArgumentException($"Tour {sample.Round} reçu, {end} attendu.", nameof(sample));
            }

            for (var r = end; r < sample.Round; r++)
            {
                AppendCore(new HopSample(r, sample.OffsetMs, 0, ProbeStatus.Pending, SignalLevel.Pending, HopSample.NoResponder));
            }

            AppendCore(sample);
        }
    }

    /// <summary>Remplace un échantillon existant (requalification en saut muet).</summary>
    internal void Update(in HopSample sample)
    {
        lock (_gate)
        {
            var i = sample.Round - FirstRound;
            if (sample.Round < FirstRound || i >= _count)
            {
                throw new ArgumentOutOfRangeException(nameof(sample), sample.Round, "Tour absent.");
            }

            _chunks[i / ChunkSize][i % ChunkSize] = sample;
        }
    }

    private void AppendCore(in HopSample sample)
    {
        var offset = _count % ChunkSize;
        if (offset == 0)
        {
            _chunks.Add(new HopSample[ChunkSize]);
        }

        _chunks[^1][offset] = sample;
        _count++;
    }
}

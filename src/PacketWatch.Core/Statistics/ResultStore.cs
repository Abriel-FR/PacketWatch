using PacketWatch.Core.Probing;

namespace PacketWatch.Core.Statistics;

/// <summary>
/// Magasin des résultats en mémoire, par blocs de taille fixe (dossier §5.5) :
/// la croissance ne recopie jamais les résultats déjà stockés.
/// </summary>
/// <remarks>
/// Écritures et lectures sous un verrou unique, tenu le temps d'une copie mémoire :
/// <see cref="ProbeResult"/> fait 12 octets, sa lecture n'est pas atomique sans verrou.
/// </remarks>
public sealed class ResultStore : IWritableResultStore
{
    /// <summary>4 096 résultats par bloc, soit 48 Ko (sous le seuil du tas des gros objets).</summary>
    internal const int ChunkSize = 4096;

    private readonly object _gate = new();
    private readonly List<ProbeResult[]> _chunks = [];
    private int _count;

    public int Count => Volatile.Read(ref _count);

    public ProbeResult this[int sequence]
    {
        get
        {
            lock (_gate)
            {
                if ((uint)sequence >= (uint)_count)
                {
                    throw new ArgumentOutOfRangeException(nameof(sequence), sequence, "Séquence hors de [0, Count[.");
                }

                return _chunks[sequence / ChunkSize][sequence % ChunkSize];
            }
        }
    }

    public int CopyTo(int startSequence, Span<ProbeResult> destination)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(startSequence);

        lock (_gate)
        {
            var available = _count - startSequence;
            if (available <= 0 || destination.IsEmpty)
            {
                return 0;
            }

            var total = Math.Min(available, destination.Length);
            var copied = 0;
            while (copied < total)
            {
                var seq = startSequence + copied;
                var offset = seq % ChunkSize;
                var length = Math.Min(ChunkSize - offset, total - copied);
                _chunks[seq / ChunkSize].AsSpan(offset, length).CopyTo(destination[copied..]);
                copied += length;
            }

            return total;
        }
    }

    /// <exception cref="ArgumentException">La séquence n'est pas la suivante attendue (<see cref="Count"/>).</exception>
    public void Append(in ProbeResult pending)
    {
        lock (_gate)
        {
            if (pending.Sequence != _count)
            {
                throw new ArgumentException($"Séquence {pending.Sequence} reçue, {_count} attendue.", nameof(pending));
            }

            var offset = _count % ChunkSize;
            if (offset == 0)
            {
                _chunks.Add(new ProbeResult[ChunkSize]);
            }

            _chunks[^1][offset] = pending;
            Volatile.Write(ref _count, _count + 1);
        }
    }

    /// <exception cref="ArgumentOutOfRangeException">Séquence jamais réservée par <see cref="Append"/>.</exception>
    public void Complete(in ProbeResult result)
    {
        lock (_gate)
        {
            var sequence = result.Sequence;
            if ((uint)sequence >= (uint)_count)
            {
                throw new ArgumentOutOfRangeException(nameof(result), sequence, "Séquence non réservée.");
            }

            _chunks[sequence / ChunkSize][sequence % ChunkSize] = result;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _chunks.Clear();
            Volatile.Write(ref _count, 0);
        }
    }
}

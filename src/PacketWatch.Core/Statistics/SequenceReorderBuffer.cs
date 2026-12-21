namespace PacketWatch.Core.Statistics;

/// <summary>
/// Remet dans l'ordre des séquences des éléments arrivés dans le désordre, et écarte les doublons.
/// Un élément n'est restitué que lorsque toutes les séquences précédentes l'ont été.
/// </summary>
/// <remarks>
/// Le désordre est borné par le nombre de pings en vol : le tampon reste de quelques éléments.
/// Non thread-safe : l'appelant protège l'accès.
/// </remarks>
internal sealed class SequenceReorderBuffer<T>
{
    private readonly Dictionary<int, T> _waiting = [];

    /// <summary>Prochaine séquence à restituer.</summary>
    public int Next { get; private set; }

    /// <summary>Nombre d'éléments en attente d'une séquence antérieure.</summary>
    public int WaitingCount => _waiting.Count;

    /// <summary>
    /// Ajoute l'élément de <paramref name="sequence"/> et appelle <paramref name="onInOrder"/>
    /// pour chaque élément devenu restituable, dans l'ordre. Retourne <c>false</c> pour un doublon.
    /// </summary>
    public bool Add(int sequence, T item, Action<T> onInOrder)
    {
        if (sequence < Next || !_waiting.TryAdd(sequence, item))
        {
            return false;
        }

        while (_waiting.Remove(Next, out var ready))
        {
            Next++;
            onInOrder(ready);
        }

        return true;
    }

    public void Reset()
    {
        _waiting.Clear();
        Next = 0;
    }
}

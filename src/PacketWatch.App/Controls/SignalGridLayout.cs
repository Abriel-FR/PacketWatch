using System.Runtime.InteropServices;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.App.Controls;

/// <summary>Nature d'une ligne de la grille.</summary>
internal enum GridRowKind : byte
{
    /// <summary>Jusqu'à <see cref="SignalGridLayout.RowSymbols"/> pings consécutifs.</summary>
    Data,
    /// <summary>Marquage simple (reprise isolée, route, réseau perdu / rétabli).</summary>
    Marker,
    /// <summary>Pause, fusionnée avec sa reprise quand rien ne les sépare.</summary>
    Pause,
}

/// <summary>Ligne de la grille. Pour <see cref="GridRowKind.Data"/> : séquences [Start, Start + Length[.</summary>
internal struct GridRow
{
    public GridRowKind Kind;
    public int Start;
    public int Length;
    /// <summary>Index du marquage (Marker, Pause).</summary>
    public int MarkerIndex;
    /// <summary>Pause : index du marquage de reprise, -1 tant que la pause dure.</summary>
    public int EndMarkerIndex;
    /// <summary>Pings terminés de la ligne, puis répartition par catégorie (vue d'ensemble).</summary>
    public byte Done;
    public byte Medium;
    public byte Bad;
    public byte Lost;
    /// <summary>Coupure : au moins 3 pertes d'affilée. Sinon, les pertes de la ligne sont isolées.</summary>
    public bool HasOutage;
    /// <summary>Ligne complète, fermée et sans ping en vol : son rendu ne changera plus.</summary>
    public bool Settled;
}

/// <summary>
/// Découpe incrémentale des résultats en lignes (§6.2) : 60 pings par ligne par défaut,
/// ligne coupée à chaque marquage (règle du prototype, lot 5). Sans dépendance graphique.
/// </summary>
/// <remarks>
/// <para>Appelé uniquement depuis le thread UI.</para>
/// <para>La grille affichée remplit sa largeur : lignes de 10 à <see cref="MaxSymbolsPerRow"/> pings
/// (<see cref="SetRowSymbols"/>, groupes de 10 entiers) ; la découpe est alors refaite depuis le début du test.</para>
/// </remarks>
internal sealed class SignalGridLayout
{
    /// <summary>Pings par ligne du résumé texte.</summary>
    public const int SymbolsPerRow = 60;
    public const int GroupSize = 10;

    /// <summary>Pertes d'affilée à partir desquelles la vue d'ensemble montre une coupure.</summary>
    private const int OutageStreak = 3;
    public const int GroupsPerRow = SymbolsPerRow / GroupSize;

    /// <summary>Pings par ligne au plus dans la grille affichée (écran très large) ; les comptes d'une ligne tiennent dans un octet.</summary>
    public const int MaxSymbolsPerRow = 240;

    private readonly List<GridRow> _rows = [];
    private IReadOnlyList<SessionMarker> _markers = [];
    private int _builtSequences;
    private int _builtMarkers;
    private int _firstUnsettled;
    private int _openPauseRow = -1;

    /// <summary>Incrémentée à chaque changement visible (nouvelle ligne, ligne prolongée, ping terminé).</summary>
    public int Version { get; private set; }

    public int RowCount => _rows.Count;

    /// <summary>Pings par ligne actuellement (multiple de <see cref="GroupSize"/>, de 10 à <see cref="MaxSymbolsPerRow"/>).</summary>
    public int RowSymbols { get; private set; } = SymbolsPerRow;

    /// <summary>Groupes de 10 par ligne actuellement.</summary>
    public int RowGroups => RowSymbols / GroupSize;

    /// <summary>
    /// Change le nombre de pings par ligne (ramené à un multiple de 10 entre 10 et <see cref="MaxSymbolsPerRow"/>). S'il change, la découpe est
    /// vidée : le prochain <see cref="Update"/> la refait depuis le premier ping. Rend vrai si la découpe a été vidée.
    /// </summary>
    public bool SetRowSymbols(int symbols)
    {
        var n = Math.Clamp(symbols / GroupSize * GroupSize, GroupSize, MaxSymbolsPerRow);
        if (n == RowSymbols) return false;
        RowSymbols = n;
        Reset();
        return true;
    }

    /// <summary>Ligne de données contenant le ping <paramref name="sequence"/> (sinon la suivante), -1 si aucune.</summary>
    public int RowOfSequence(int sequence)
    {
        var rows = CollectionsMarshal.AsSpan(_rows);
        for (var r = 0; r < rows.Length; r++)
            if (rows[r].Kind == GridRowKind.Data && rows[r].Start + rows[r].Length > sequence) return r;
        return -1;
    }

    public IReadOnlyList<SessionMarker> Markers => _markers;

    public ref readonly GridRow this[int index] => ref CollectionsMarshal.AsSpan(_rows)[index];

    public void Reset()
    {
        _rows.Clear();
        _markers = [];
        _builtSequences = 0;
        _builtMarkers = 0;
        _firstUnsettled = 0;
        _openPauseRow = -1;
        Version++;
    }

    /// <summary>
    /// Intègre les nouveaux envois, résultats et marquages. <paramref name="count"/> doit être lu
    /// <b>avant</b> <paramref name="markers"/> : tout marquage absent de la copie a alors une position ≥ count.
    /// </summary>
    /// <returns>Vrai si la grille a changé.</returns>
    public bool Update(IResultStore results, int count, IReadOnlyList<SessionMarker> markers,
                       ThresholdProfile? profile, ISignalClassifier classifier)
    {
        var changed = false;
        _markers = markers;

        while (true)
        {
            var nextMarkerAt = _builtMarkers < markers.Count ? markers[_builtMarkers].BeforeSequence : int.MaxValue;
            if (nextMarkerAt <= _builtSequences)
            {
                AddMarker(_builtMarkers++);
                changed = true;
                continue;
            }

            var limit = Math.Min(count, nextMarkerAt);
            if (_builtSequences >= limit)
                break;

            var available = limit - _builtSequences;
            var rows = CollectionsMarshal.AsSpan(_rows);
            int taken;
            if (rows.Length > 0 && rows[^1].Kind == GridRowKind.Data && rows[^1].Length < RowSymbols)
            {
                ref var last = ref rows[^1];
                taken = Math.Min(RowSymbols - last.Length, available);
                last.Length += taken;
                last.Settled = false;
            }
            else
            {
                taken = Math.Min(RowSymbols, available);
                _rows.Add(new GridRow { Kind = GridRowKind.Data, Start = _builtSequences, Length = taken, EndMarkerIndex = -1 });
            }

            _builtSequences += taken;
            changed = true;
        }

        if (profile is not null)
            changed |= Settle(results, profile, classifier);

        if (changed)
            Version++;
        return changed;
    }

    private void AddMarker(int index)
    {
        var marker = _markers[index];
        switch (marker.Kind)
        {
            case MarkerKind.Paused:
                _rows.Add(new GridRow { Kind = GridRowKind.Pause, MarkerIndex = index, EndMarkerIndex = -1 });
                _openPauseRow = _rows.Count - 1;
                return;

            case MarkerKind.Resumed when _openPauseRow >= 0:
                CollectionsMarshal.AsSpan(_rows)[_openPauseRow].EndMarkerIndex = index;
                var merged = _openPauseRow == _rows.Count - 1;
                _openPauseRow = -1;
                if (merged)
                    return;
                break;
        }

        _rows.Add(new GridRow { Kind = GridRowKind.Marker, MarkerIndex = index, EndMarkerIndex = -1 });
    }

    /// <summary>Recompte les catégories des lignes non figées ; avance le curseur des lignes figées.</summary>
    private bool Settle(IResultStore results, ThresholdProfile profile, ISignalClassifier classifier)
    {
        var changed = false;
        var prefixSettled = true;
        Span<ProbeResult> buffer = stackalloc ProbeResult[RowSymbols];
        var rows = CollectionsMarshal.AsSpan(_rows);

        for (var r = _firstUnsettled; r < rows.Length; r++)
        {
            ref var row = ref rows[r];
            if (row.Kind == GridRowKind.Data && !row.Settled)
            {
                var n = results.CopyTo(row.Start, buffer[..row.Length]);
                int done = 0, medium = 0, bad = 0, lost = 0, streak = 0, worst = 0;
                for (var i = 0; i < n; i++)
                {
                    var level = classifier.Classify(buffer[i], profile);
                    streak = level == SignalLevel.Lost ? streak + 1 : 0;
                    worst = Math.Max(worst, streak);
                    switch (level)
                    {
                        case SignalLevel.Pending: continue;
                        case SignalLevel.Medium: medium++; break;
                        case SignalLevel.Bad: bad++; break;
                        case SignalLevel.Lost: lost++; break;
                    }

                    done++;
                }

                row.HasOutage = worst >= OutageStreak;
                if (done != row.Done || lost != row.Lost || bad != row.Bad || medium != row.Medium)
                {
                    (row.Done, row.Medium, row.Bad, row.Lost) = ((byte)done, (byte)medium, (byte)bad, (byte)lost);
                    changed = true;
                }

                var pending = done < row.Length;

                var closed = row.Length == RowSymbols || r < rows.Length - 1;
                row.Settled = closed && !pending;
            }

            if (prefixSettled)
            {
                if (row.Kind != GridRowKind.Data || row.Settled)
                    _firstUnsettled = r + 1;
                else
                    prefixSettled = false;
            }
        }

        return changed;
    }
}

using System.Text;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Prototype;

/// <summary>
/// Découpe la grille en lignes de 60 symboles (dossier §6.2), coupées aux lignes de marquage.
/// Une ligne complète dont tous les pings sont terminés est « figée » (écrite une fois pour toutes) ;
/// le reste forme la zone en direct, redessinée à chaque rafraîchissement.
/// </summary>
internal sealed class GridComposer(ISignalClassifier classifier)
{
    public const int SymbolsPerLine = 60;

    private readonly ProbeResult[] _buffer = new ProbeResult[SymbolsPerLine];
    private int _lineStart;   // première séquence non figée
    private int _nextMarker;  // premier marquage non figé

    /// <summary>
    /// Ajoute à <paramref name="committed"/> les lignes nouvellement figées et à <paramref name="live"/> la partie en cours.
    /// Avec <paramref name="final"/>, tout est figé (fin de test). Retourne le nombre de lignes écrites dans <paramref name="live"/>.
    /// </summary>
    public int Compose(IResultStore store, IReadOnlyList<SessionMarker> markers, SessionInfo info, bool final, StringBuilder committed, StringBuilder live)
    {
        int count = store.Count;
        int pos = _lineStart;
        int marker = _nextMarker;
        bool committing = true;
        int liveLines = 0;

        while (true)
        {
            while (marker < markers.Count && markers[marker].BeforeSequence <= pos)
            {
                AppendMarker(committing ? committed : live, markers[marker], info);
                if (committing) _nextMarker = marker + 1;
                else liveLines++;
                marker++;
            }

            if (pos >= count) break;

            int end = Math.Min(pos + SymbolsPerLine, count);
            bool cutByMarker = marker < markers.Count && markers[marker].BeforeSequence <= end;
            if (cutByMarker) end = markers[marker].BeforeSequence;

            int n = store.CopyTo(pos, _buffer.AsSpan(0, end - pos));
            if (n <= 0) break;
            end = pos + n;

            var line = _buffer.AsSpan(0, n);
            bool complete = n == SymbolsPerLine || cutByMarker || final;
            bool settled = final || !line.ContainsAnyPending();

            if (committing && complete && settled)
            {
                AppendLine(committed, line, info);
                _lineStart = end;
            }
            else
            {
                committing = false;
                AppendLine(live, line, info);
                liveLines++;
            }

            pos = end;
        }

        if (final)
        {
            // Marquages postérieurs au dernier ping (ex. pause juste avant l'arrêt).
            for (; _nextMarker < markers.Count; _nextMarker++)
                AppendMarker(committed, markers[_nextMarker], info);
        }

        return liveLines;
    }

    private void AppendLine(StringBuilder sb, ReadOnlySpan<ProbeResult> results, SessionInfo info)
    {
        sb.Append(Terminal.Paint(Text.At(info, results[0].OffsetMs), Ansi.Dim)).Append("  ");

        SignalLevel? current = null;
        foreach (ref readonly var r in results)
        {
            var level = classifier.Classify(in r, info.Profile);
            if (Terminal.Color && level != current)
            {
                if (current is not null and not SignalLevel.Pending) sb.Append("\x1b[0m");
                if (level != SignalLevel.Pending) sb.Append("\x1b[").Append(Text.LevelCode(level)).Append('m');
                current = level;
            }
            sb.Append(SignalSymbols.ToChar(level));
        }

        if (Terminal.Color && current is not null and not SignalLevel.Pending) sb.Append("\x1b[0m");
        sb.Append('\n');
    }

    private static void AppendMarker(StringBuilder sb, SessionMarker marker, SessionInfo info)
    {
        sb.Append(Terminal.Paint($"{Text.At(info, marker.OffsetMs)}  ── {Text.Marker(marker)}", Ansi.Marker)).Append('\n');
    }
}

internal static class ProbeResultSpanExtensions
{
    public static bool ContainsAnyPending(this ReadOnlySpan<ProbeResult> results)
    {
        foreach (ref readonly var r in results)
            if (r.Status == ProbeStatus.Pending) return true;
        return false;
    }

    public static bool ContainsAnyPending(this Span<ProbeResult> results) => ((ReadOnlySpan<ProbeResult>)results).ContainsAnyPending();
}

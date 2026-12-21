using PacketWatch.Core.Host;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.App.ViewModels;

/// <summary>
/// Lot 28 : textes d'un événement du poste communs à l'infobulle du marquage bleu (grille) et à la liste du segment « Poste ».
/// Libellés de base dans <see cref="HostText"/> (Core, lot 27).
/// </summary>
internal static class HostEventFormat
{
    private const string Missing = "∅";

    /// <summary>
    /// Détail multiligne : catégorie, « Previous → Current », durée, nombre, impact (« 3 pertes dans les 5 s ») ;
    /// <paramref name="losses"/> <c>null</c> : pas de ligne d'impact.
    /// </summary>
    public static string Detail(HostEvent e, int? losses, HostOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(e);
        var lines = new List<string>(5) { Lang.T("Catégorie : ", "Category: ") + HostText.Category(e.Category) };
        if (e.Previous is not null || e.Current is not null)
        {
            lines.Add(Lang.T($"Détail : {e.Previous ?? Missing} → {e.Current ?? Missing}",
                $"Detail: {e.Previous ?? Missing} → {e.Current ?? Missing}"));
        }

        if (e.Duration is { } d) lines.Add(Lang.T("Durée : ", "Duration: ") + Duration(d));
        if (e.Count > 1) lines.Add(Lang.T("Nombre : ", "Count: ") + e.Count.ToString(DisplayFormat.Culture));
        if (losses is { } n) lines.Add(Lang.T("Impact : ", "Impact: ") + HostText.Impact(new HostEventImpact(e, n), options));
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Heure locale de l'événement (« 08:42:41 »).</summary>
    public static string Clock(HostEvent e) => e.Timestamp.ToLocalTime().ToString("HH:mm:ss", DisplayFormat.Culture);

    /// <summary>
    /// Version complétée d'un événement (durée d'une coupure, rafale de compteurs) relue dans le relevé ; l'événement
    /// lui-même si le relevé ne l'a plus (ou pas de relevé).
    /// </summary>
    public static HostEvent Completed(IHostMonitor? host, HostEvent e)
    {
        if (host is null) return e;
        try
        {
            foreach (var candidate in host.GetEvents(e.Timestamp))
            {
                if (candidate.Timestamp == e.Timestamp && candidate.Kind == e.Kind
                    && string.Equals(candidate.InterfaceId, e.InterfaceId, StringComparison.OrdinalIgnoreCase))
                {
                    return candidate;
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("PacketWatch UI : événements du poste : {0}", ex);
        }

        return e;
    }

    /// <summary>
    /// Pertes autour d'un marquage du poste, mêmes bornes que la corrélation : échecs envoyés dans
    /// [événement − tolérance de détection ; événement + fenêtre]. Lecture bornée autour de <see cref="SessionMarker.BeforeSequence"/>.
    /// </summary>
    public static int LossesAround(IResultStore results, SessionMarker marker, HostOptions options)
    {
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(marker);
        ArgumentNullException.ThrowIfNull(options);
        var from = marker.OffsetMs - (long)options.DetectionTolerance.TotalMilliseconds;
        var to = marker.OffsetMs + (long)options.CorrelationWindow.TotalMilliseconds;
        var count = results.Count;
        var pivot = Math.Clamp(marker.BeforeSequence, 0, count);
        var losses = 0;

        for (var seq = pivot - 1; seq >= 0; seq--)
        {
            var r = results[seq];
            if (r.OffsetMs < from) break;
            if (r.OffsetMs <= to && r.IsFailure) losses++;
        }

        for (var seq = pivot; seq < count; seq++)
        {
            var r = results[seq];
            if (r.OffsetMs > to) break;
            if (r.OffsetMs >= from && r.IsFailure) losses++;
        }

        return losses;
    }

    private static string Duration(TimeSpan t) => Core.Export.ReportFormat.Duration((int)Math.Clamp(t.TotalMilliseconds, 0, int.MaxValue));
}

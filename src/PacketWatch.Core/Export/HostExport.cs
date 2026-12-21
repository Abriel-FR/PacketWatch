using System.Diagnostics;
using System.Runtime.CompilerServices;
using PacketWatch.Core.Host;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Export;

/// <summary>
/// Relevé du poste joint à un instantané d'export (plan V3 §A4, lot 31) : état au début et à l'export, événements (versions
/// complétées), corrélation avec les pertes. Commun au test (<see cref="CsvExporter.Capture"/>) et au multi-cibles
/// (<see cref="XlsxMultiReportExporter.Capture"/>). Ne lève jamais d'exception.
/// </summary>
public static class HostExportCapture
{
    /// <summary>
    /// Relevé du poste à l'instantané : <see cref="HostExportSnapshot.Off"/> si le relevé est désactivé (<c>--no-host</c>),
    /// <c>null</c> si la session n'a pas de relevé (non fourni), sinon les événements depuis <paramref name="startedAt"/> et
    /// la corrélation des <paramref name="count"/> premiers résultats.
    /// </summary>
    /// <param name="host">Relevé de la session ; <c>null</c> : aucun.</param>
    /// <param name="options">Réglages du relevé de la session (<see cref="HostOptions.Enabled"/>, fenêtre, seuils).</param>
    /// <param name="results">Résultats corrélés (test, ou destination du multi-cibles).</param>
    /// <param name="count">Séquences figées.</param>
    /// <param name="startedAt">Démarrage de la session.</param>
    /// <param name="correlator">Corrélation ; par défaut <see cref="HostCorrelator.Instance"/>.</param>
    public static HostExportSnapshot? From(IHostMonitor? host, HostOptions? options, IResultStore? results, int count,
                                           DateTimeOffset startedAt, IHostCorrelator? correlator = null)
    {
        options ??= new HostOptions();
        if (!options.Enabled) return HostExportSnapshot.Off;
        if (host is null) return null;
        try
        {
            var initial = host is IHostInitialSnapshot first ? first.Initial : null;
            var current = host.Current;
            var events = host.GetEvents(startedAt);
            HostCorrelation? correlation = null;
            if (results is not null)
            {
                correlation = (correlator ?? HostCorrelator.Instance).Correlate(results, Math.Min(count, results.Count), events, startedAt, options);
            }

            return new HostExportSnapshot(initial, current, events, correlation);
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch export : relevé du poste : {0}", ex);
            return null;
        }
    }
}

/// <summary>Valeur de la colonne <c>origine</c> d'une ligne (plan V3 §A4).</summary>
internal static class ExportOrigins
{
    public static ExportOrigin Of(SessionMarker marker) => marker.Kind switch
    {
        MarkerKind.PathChanged => ExportOrigin.Path,
        MarkerKind.HostEvent => ExportOrigin.Host,
        _ => ExportOrigin.Test,
    };

    public static string Name(SessionMarker marker) => ExportNames.Origin(Of(marker));
}

/// <summary>
/// Événements du poste d'un export : version complétée d'un marquage (« Lien coupé (8 s) » plutôt que « Lien coupé ») et impact
/// (pertes dans la fenêtre de corrélation), retrouvés par horodatage, type et carte.
/// </summary>
internal sealed class HostEventIndex
{
    public static readonly HostEventIndex Empty = new(null);

    private readonly Dictionary<(DateTimeOffset, HostEventKind, string), HostEvent> _complete = [];
    private readonly Dictionary<(DateTimeOffset, HostEventKind, string), int> _impacts = [];

    public HostEventIndex(HostExportSnapshot? host)
    {
        if (host is null) return;
        foreach (var e in host.Events) _complete[Key(e)] = e;
        if (host.Correlation is { } c)
        {
            foreach (var i in c.Impacts) _impacts[Key(i.Event)] = i.LossesWithin;
        }
    }

    private static (DateTimeOffset, HostEventKind, string) Key(HostEvent e) => (e.Timestamp, e.Kind, e.InterfaceId ?? string.Empty);

    /// <summary>Version complétée de <paramref name="raised"/> si le relevé la connaît, sinon l'événement tel que levé.</summary>
    public HostEvent Complete(HostEvent raised) => _complete.GetValueOrDefault(Key(raised), raised);

    /// <summary>Pertes dans la fenêtre de corrélation ; <c>null</c> : pas de ligne d'impact (événement antérieur au test).</summary>
    public int? Impact(HostEvent e) => _impacts.TryGetValue(Key(e), out var n) ? n : null;

    /// <summary>Libellé d'un marquage, version complétée pour un événement du poste.</summary>
    public string Label(SessionMarker marker) =>
        marker.Kind == MarkerKind.HostEvent && marker.HostEvent is { } e ? HostText.Label(Complete(e)) : MarkerLabels.For(marker);
}

/// <summary>
/// <see cref="ExportOptions.IncludeHost"/> faux : instantané sans les marquages du poste ni le relevé (onglet « Poste » absent,
/// aucune ligne <c>poste</c>). Les variantes sont mises en cache par instantané (index du CSV calculé une fois).
/// </summary>
internal static class ExportSourceFilter
{
    private static readonly ConditionalWeakTable<ExportSource, ExportSource> WithoutHost = new();
    private static readonly ConditionalWeakTable<MultiExportSource, MultiExportSource> MultiWithoutHost = new();

    public static ExportSource For(ExportSource source, ExportOptions options) =>
        options.IncludeHost || IsClean(source.Host, source.Markers) ? source : WithoutHost.GetValue(source, s => s with
        {
            Markers = s.Markers.Where(m => m.Kind != MarkerKind.HostEvent).ToArray(),
            Host = null,
        });

    public static MultiExportSource For(MultiExportSource source, ExportOptions options) =>
        options.IncludeHost || IsClean(source.Host, source.Markers) ? source : MultiWithoutHost.GetValue(source, s => s with
        {
            Markers = s.Markers.Where(m => m.Kind != MarkerKind.HostEvent).ToArray(),
            Host = null,
        });

    /// <summary>Déjà sans relevé ni marquage du poste (instantané filtré, ou V2) : rendu tel quel.</summary>
    private static bool IsClean(HostExportSnapshot? host, IReadOnlyList<SessionMarker> markers)
    {
        if (host is not null) return false;
        foreach (var m in markers)
        {
            if (m.Kind == MarkerKind.HostEvent) return false;
        }

        return true;
    }
}

using System.Globalization;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Export;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.App.ViewModels;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Session;

namespace PacketWatch.App.Controls;

/// <summary>Textes de la grille : libellés de marquage et contenu des infobulles (fr-FR). Libellés de base dans <see cref="MarkerLabels"/> (Core).</summary>
internal static class SignalGridText
{
    private static CultureInfo Culture => Lang.Culture;

    /// <summary>Lot 28 : bleu des marquages du poste (maquette planche 1).</summary>
    public const string HostEventColor = "#58A6FF";

    public static DateTimeOffset At(SessionInfo info, int offsetMs) => info.StartedAt.AddMilliseconds(offsetMs);

    public static string Clock(DateTimeOffset t) => ReportFormat.Clock(t);

    public static string ClockMs(DateTimeOffset t) => t.ToString("HH:mm:ss", Culture) + Lang.T(",", ".") + t.ToString("fff", Culture);

    /// <summary>« 45 s », « 3 min 29 s », « 1 h 02 min » (format du Core, lot 21).</summary>
    public static string Duration(int ms) => ReportFormat.Duration(ms);

    /// <summary>Libellé court du pas de temps d'un groupe de 10 pings (« +2 s »).</summary>
    public static string RulerLabel(int group, int intervalMs)
    {
        var ms = group * SignalGridLayout.GroupSize * intervalMs;
        return ms % 1000 == 0
            ? $"+{ms / 1000} s"
            : "+" + (ms / 1000.0).ToString("0.#", Culture) + " s";
    }

    public static string LevelName(SignalLevel level) => level switch
    {
        SignalLevel.Good => Lang.T("bon", "good"),
        SignalLevel.Medium => Lang.T("moyen", "fair"),
        SignalLevel.Bad => Lang.T("mauvais", "poor"),
        SignalLevel.Lost => Lang.T("perdu", "lost"),
        SignalLevel.Silent => Lang.T("saut muet", "silent hop"),
        _ => Lang.T("en attente", "pending"),
    };

    /// <summary>Box ou opérateur qui n'a jamais répondu : ses échecs ne sont pas des pertes.</summary>
    public static string SilentPoint => Lang.T("Ne répond pas au ping", "Does not reply to pings");

    /// <summary>Détail d'un ping pour l'infobulle.</summary>
    public static string ProbeDetail(in ProbeResult r, SignalLevel level, int timeoutMs) => level == SignalLevel.Silent ? SilentPoint : r.Status switch
    {
        ProbeStatus.Pending => Lang.T("En attente de réponse…", "Waiting for a reply…"),
        ProbeStatus.Success => (r.RttMs == 0 ? "< 1 ms" : $"{r.RttMs} ms") + " · " + LevelName(level),
        ProbeStatus.Timeout => Lang.T($"Perdu · aucune réponse sous {timeoutMs} ms", $"Lost · no reply within {timeoutMs} ms"),
        ProbeStatus.Unreachable => Lang.T("Perdu · destination injoignable", "Lost · destination unreachable"),
        ProbeStatus.NetworkUnavailable => Lang.T("Perdu · réseau indisponible", "Lost · network unavailable"),
        _ => Lang.T("Perdu · erreur d'envoi", "Lost · sending error"),
    };

    public static string KindName(InterfaceKind kind) => MarkerLabels.KindName(kind);

    /// <summary>« 10.99.0.12 · WireGuard (VPN) ».</summary>
    public static string Route(RouteInfo? route) => MarkerLabels.Route(route);

    /// <summary>Libellé affiché dans la ligne de marquage.</summary>
    public static string MarkerLabel(SignalGridLayout layout, in GridRow row, SessionInfo info, SessionState state)
    {
        var marker = layout.Markers[row.MarkerIndex];
        if (row.Kind == GridRowKind.Pause)
        {
            if (row.EndMarkerIndex >= 0)
            {
                var end = layout.Markers[row.EndMarkerIndex];
                return Lang.T($"Pause de {Duration(end.OffsetMs - marker.OffsetMs)} · reprise à {Clock(At(info, end.OffsetMs))}",
                    $"Paused for {Duration(end.OffsetMs - marker.OffsetMs)} · resumed at {Clock(At(info, end.OffsetMs))}");
            }

            return state == SessionState.Paused ? Lang.T("En pause", "Paused") : Lang.T("Pause (test arrêté pendant la pause)", "Pause (test stopped while paused)");
        }

        return MarkerLabels.For(marker);   // libellés communs au CSV (lot 15)
    }

    /// <summary>Infobulle d'une ligne de marquage : (titre, détail).</summary>
    public static (string Title, string? Detail) MarkerTooltip(SignalGridLayout layout, in GridRow row, SessionInfo info, SessionState state)
    {
        var marker = layout.Markers[row.MarkerIndex];
        var title = Clock(At(info, marker.OffsetMs)) + " · " + MarkerLabel(layout, row, info, state);
        string? detail = marker.Kind switch
        {
            MarkerKind.RouteChanged or MarkerKind.NetworkRestored => marker.Route?.InterfaceDescription,
            MarkerKind.NetworkLost => Lang.T("Aucune route vers la destination : les pings échouent jusqu'au retour du réseau.",
                "No route to the destination: pings fail until the network is back."),
            MarkerKind.PathChanged => PathChangeDetail(marker.PathChange),
            _ => null,
        };
        return (title, detail);
    }

    /// <summary>
    /// Lot 28 : infobulle avec le test affiché. Marquage du poste : version complétée de l'événement (durée d'une coupure),
    /// détail (catégorie, avant → après, durée, nombre) et impact « n pertes dans les 5 s » (lecture bornée autour du marquage).
    /// Autres marquages : comme <see cref="MarkerTooltip(SignalGridLayout, in GridRow, SessionInfo, SessionState)"/>.
    /// </summary>
    public static (string Title, string? Detail) MarkerTooltip(SignalGridLayout layout, in GridRow row, SessionInfo info, SessionState state,
                                                               IMonitoringSession? session)
    {
        var marker = layout.Markers[row.MarkerIndex];
        if (row.Kind == GridRowKind.Pause || marker.Kind != MarkerKind.HostEvent || marker.HostEvent is not { } raised || session is null)
        {
            return MarkerTooltip(layout, row, info, state);
        }

        var e = HostEventFormat.Completed(session.Host, raised);
        int? losses = null;
        try
        {
            losses = HostEventFormat.LossesAround(session.Results, marker, session.Options.Host);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("PacketWatch UI : impact d'un événement du poste : {0}", ex);
        }

        var title = Clock(At(info, marker.OffsetMs)) + " · " + MarkerLabels.For(marker with { HostEvent = e });
        return (title, HostEventFormat.Detail(e, losses, session.Options.Host));
    }

    /// <summary>« Chemin modifié · saut 5 : 198.51.100.42 → 198.51.100.77 » (§V2.2.1).</summary>
    public static string PathChangeLabel(PathChange? change) => MarkerLabels.PathChangeLabel(change);

    private static string PathChangeDetail(PathChange? change) => MarkerLabels.PathChangeDetail(change);
}

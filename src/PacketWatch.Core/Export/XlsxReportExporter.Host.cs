using System.Globalization;
using System.Net;
using PacketWatch.Core.Export.Xlsx;
using PacketWatch.Core.Host;
using PacketWatch.Core.Routing;

namespace PacketWatch.Core.Export;

/// <summary>Relevé du poste à écrire dans l'onglet « Poste » (test et multi-cibles), avec le fuseau et le démarrage de la session.</summary>
internal sealed record HostSheetContext(HostExportSnapshot Host, TimeZoneInfo Zone, DateTimeOffset StartedAt, HostOptions? Options);

public sealed partial class XlsxReportExporter
{
    /// <summary>Texte de l'onglet « Poste » quand le relevé était désactivé.</summary>
    public const string HostDisabledText = "Relevé du poste désactivé (--no-host)";

    /// <summary>Colonnes du tableau des compteurs de la carte.</summary>
    internal static readonly string[] CounterColumns = ["Compteur", "Début", "Fin", "Écart"];

    /// <summary>Colonnes de la liste des événements de l'onglet « Poste ».</summary>
    internal static readonly string[] HostEventColumns = ["Heure", "Catégorie", "Événement", "Pertes"];

    private static XlsxSheetOptions HostSheetOptions() => new()
    {
        Columns = [new(1, 26), new(2, 34), new(3, 70), new(4, 26)],
        ShowGridLines = false,
        TabColor = XlsxColors.Host,
    };

    /// <summary>Lignes de l'onglet « Poste » (estimation).</summary>
    internal static long HostSheetRows(HostExportSnapshot? host) => host switch
    {
        null => 0,
        { Disabled: true } => 4,
        _ => 34 + Math.Min(host.Events.Count, MaxListedEvents) + Math.Min(host.Correlation?.Series.Count ?? 0, MaxListedEvents),
    };

    /// <summary>Onglet « Poste » (plan V3 §A4) : état au début et à l'export, compteurs, événements avec impact, corrélation.</summary>
    internal static void WriteHost(XlsxWriter w, HostSheetContext ctx, RowCounter counter)
    {
        var sheet = w.AddSheet(ExportNames.HostSheet, HostSheetOptions());
        var host = ctx.Host;
        var options = ctx.Options ?? new HostOptions();
        sheet.BeginRow(22).String("PacketWatch — Relevé du poste", XlsxStyle.Title);
        counter.Add();
        if (host.Disabled)
        {
            sheet.SkipRows(1);
            sheet.BeginRow().String(HostDisabledText, XlsxStyle.Bold);
            sheet.BeginRow().String("Aucun état, compteur ni événement du poste n'a été relevé pendant ce test.", XlsxStyle.Muted);
            counter.Add(3);
            return;
        }

        sheet.BeginRow().String($"Carte relevée toutes les {Seconds(options.PollInterval)} · corrélation avec les pertes sur "
                                + $"{Seconds(options.CorrelationWindow)}", XlsxStyle.Muted);
        sheet.SkipRows(1);
        counter.Add(2);

        // ── État ──
        HostSection(sheet, "État de la carte", counter);
        sheet.BeginRow().String("", XlsxStyle.Header).String("Au début", XlsxStyle.Header).String("À l'export", XlsxStyle.Header);
        counter.Add();
        var a = host.AtStart;
        var b = host.AtExport;
        StateRow(sheet, "Relevé à", a, b, s => Clock(ctx, s.CapturedAt), counter);
        StateRow(sheet, "Carte", a, b, s => (s.InterfaceName ?? "carte absente") + " · " + MarkerLabels.KindName(s.Kind), counter);
        StateRow(sheet, "Lien", a, b, s => s.IsUp ? "établi" + (HostText.Speed(s.SpeedBitsPerSecond) is { } sp ? " · " + sp : "") : "coupé",
                 counter, s => s.IsUp ? XlsxStyle.Default : XlsxStyle.BadText);
        StateRow(sheet, "Adresses", a, b, s => Join(s.Addresses), counter);
        StateRow(sheet, "Passerelle", a, b, Gateway, counter);
        StateRow(sheet, "DNS", a, b, s => Join(s.DnsServers), counter);
        StateRow(sheet, "DHCP", a, b, s => s.DhcpServer is { } d ? $"serveur {d}" : ReportFormat.None, counter);
        StateRow(sheet, "VPN", a, b, s => s.VpnActive ? "actif" : "non", counter);
        StateRow(sheet, "Wi-Fi", a, b, Wifi, counter);
        if (a is null)
        {
            sheet.BeginRow().SkipCells(1).String("État au début inconnu (premier relevé non disponible).", XlsxStyle.Muted);
            counter.Add();
        }

        sheet.SkipRows(1);
        counter.Add();

        // ── Compteurs ──
        HostSection(sheet, "Compteurs de la carte", counter, "erreurs et rejets depuis le démarrage du système ; écart = pendant le test");
        WriteCounters(sheet, a?.Counters, b?.Counters, counter);
        sheet.SkipRows(1);
        counter.Add();

        // ── Événements ──
        var events = host.Events;
        var index = new HostEventIndex(host);
        HostSection(sheet, "Événements du poste", counter, $"{events.Count} · pertes du test dans les {Seconds(options.CorrelationWindow)} qui suivent");
        sheet.BeginRow();
        foreach (var h in HostEventColumns) sheet.String(h, XlsxStyle.Header);
        counter.Add();
        if (events.Count == 0)
        {
            sheet.BeginRow().SkipCells(1).String("Aucun événement du poste pendant le test.", XlsxStyle.Muted);
            counter.Add();
        }

        for (var i = 0; i < events.Count && i < MaxListedEvents; i++)
        {
            var e = events[i];
            sheet.BeginRow().Date(Local(ctx, e.Timestamp), XlsxStyle.Time).String(HostText.Category(e.Category)).String(HostText.Label(e));
            if (index.Impact(e) is { } n)
            {
                sheet.String(HostText.Impact(new HostEventImpact(e, n), options), n > 0 ? XlsxStyle.BadText : XlsxStyle.Default);
            }
            else
            {
                sheet.String(e.Timestamp < ctx.StartedAt ? "— (avant le test)" : ReportFormat.None, XlsxStyle.Muted);
            }

            counter.Add();
        }

        if (events.Count > MaxListedEvents)
        {
            sheet.BeginRow().SkipCells(1).String($"… et {events.Count - MaxListedEvents} autres événements.", XlsxStyle.Muted);
            counter.Add();
        }

        sheet.SkipRows(1);
        counter.Add();

        // ── Corrélation ──
        WriteCorrelation(sheet, ctx, options, counter);
    }

    private static void WriteCounters(XlsxSheet sheet, AdapterCounters? start, AdapterCounters? end, RowCounter counter)
    {
        (string Label, long? Start, long? End)[] rows =
        [
            ("Reçus en erreur", start?.ReceivedErrors, end?.ReceivedErrors),
            ("Reçus rejetés", start?.ReceivedDiscarded, end?.ReceivedDiscarded),
            ("Envoyés en erreur", start?.SentErrors, end?.SentErrors),
            ("Envoyés rejetés", start?.SentDiscarded, end?.SentDiscarded),
        ];
        if (rows.All(r => r.Start is null && r.End is null))
        {
            sheet.BeginRow().SkipCells(1).String("Compteurs non disponibles sur cette carte.", XlsxStyle.Muted);
            counter.Add();
            return;
        }

        sheet.BeginRow();
        foreach (var h in CounterColumns) sheet.String(h, XlsxStyle.Header);
        counter.Add();
        foreach (var (label, s, e) in rows)
        {
            if (s is null && e is null) continue;   // compteur absent : masqué (comme le segment « Poste »)
            sheet.BeginRow().String(label);
            CounterCell(sheet, s);
            CounterCell(sheet, e);
            if (s is { } x && e is { } y)
            {
                var gap = Math.Max(0, y - x);
                sheet.Number(gap, gap > 0 ? XlsxStyle.BadText : XlsxStyle.Integer);
            }
            else
            {
                sheet.String(ReportFormat.None, XlsxStyle.Muted);
            }

            counter.Add();
        }
    }

    private static void CounterCell(XlsxSheet sheet, long? value)
    {
        if (value is { } v) sheet.Number(v, XlsxStyle.Integer);
        else sheet.String(ReportFormat.None, XlsxStyle.Muted);
    }

    private static void WriteCorrelation(XlsxSheet sheet, HostSheetContext ctx, HostOptions options, RowCounter counter)
    {
        HostSection(sheet, "Corrélation avec les pertes", counter);
        if (ctx.Host.Correlation is not { } c)
        {
            sheet.BeginRow().SkipCells(1).String("Corrélation non calculée.", XlsxStyle.Muted);
            counter.Add();
            return;
        }

        var window = Seconds(options.CorrelationWindow);
        sheet.BeginRow().String("Règle").String(
            $"série de {options.MinLossSeries} pertes consécutives ou plus, liée si un événement du poste la précède de {window} au plus "
            + $"(tolérance de détection {Seconds(options.DetectionTolerance)})", XlsxStyle.Muted);
        sheet.BeginRow().String("Séries de pertes").Number(c.Series.Count, XlsxStyle.Integer);
        sheet.BeginRow().String("Liées au poste").Number(c.LinkedCount, XlsxStyle.Integer)
             .String(c.Series.Count == 0 ? "" : ReportFormat.Percent(c.LinkedPercent), XlsxStyle.Muted);
        sheet.BeginRow().String("Bilan").String(HostText.CorrelationSummary(c, options) ?? "Aucune série de pertes.");
        var cause = HostText.ProbableCause(c);
        sheet.BeginRow().String("Cause probable").String(
            cause ?? $"aucune (au moins {options.MinSeriesForCause} séries, dont {options.LinkedSeriesPercent.ToString("0.##", ReportFormat.Culture)} % liées)",
            cause is null ? XlsxStyle.Muted : XlsxStyle.BadText);
        counter.Add(5);
        if (c.Series.Count == 0) return;

        sheet.SkipRows(1);
        sheet.BeginRow().String("Début de la série", XlsxStyle.Header).String("Pertes consécutives", XlsxStyle.Header)
             .String("Événement lié", XlsxStyle.Header);
        counter.Add(2);
        for (var i = 0; i < c.Series.Count && i < MaxListedEvents; i++)
        {
            var s = c.Series[i];
            sheet.BeginRow().Date(Local(ctx, ctx.StartedAt.AddMilliseconds(s.StartOffsetMs)), XlsxStyle.Time).Number(s.Length, XlsxStyle.Integer);
            if (s.Cause is { } e)
            {
                sheet.String($"{HostText.Label(e)} ({HostText.Category(e.Category)}, {Clock(ctx, e.Timestamp)})");
            }
            else
            {
                sheet.String("aucun", XlsxStyle.Muted);
            }

            counter.Add();
        }

        if (c.Series.Count > MaxListedEvents)
        {
            sheet.BeginRow().SkipCells(1).String($"… et {c.Series.Count - MaxListedEvents} autres séries.", XlsxStyle.Muted);
            counter.Add();
        }
    }

    private static void StateRow(XlsxSheet sheet, string label, HostSnapshot? start, HostSnapshot? end, Func<HostSnapshot, string> text,
                                 RowCounter counter, Func<HostSnapshot, XlsxStyle>? style = null)
    {
        sheet.BeginRow().String(label);
        Cell(start);
        Cell(end);
        counter.Add();

        void Cell(HostSnapshot? s)
        {
            if (s is null)
            {
                sheet.String("inconnu", XlsxStyle.Muted);
                return;
            }

            var value = text(s);
            sheet.String(string.IsNullOrEmpty(value) ? ReportFormat.None : value, style?.Invoke(s) ?? XlsxStyle.Default);
        }
    }

    private static string Gateway(HostSnapshot s)
    {
        var text = Join(s.Gateways);
        if (s.GatewayMac is { } mac)
        {
            text += $" · MAC {mac}" + (string.IsNullOrEmpty(s.GatewayVendor) ? "" : $" ({s.GatewayVendor})");
        }

        return text;
    }

    private static string Wifi(HostSnapshot s)
    {
        if (s.Kind != InterfaceKind.WiFi) return "— (carte non Wi-Fi)";
        if (s.Wifi is not { } w) return "illisible";
        var parts = new List<string>(3) { HostText.Wifi(w) };
        if (w.RssiDbm is { } rssi) parts.Add(HostText.Dbm(rssi));
        if (w.Channel is { } ch) parts.Add("canal " + ch.ToString(CultureInfo.InvariantCulture));
        return string.Join(" · ", parts);
    }

    private static string Join(IReadOnlyList<IPAddress> addresses) =>
        addresses.Count == 0 ? ReportFormat.None : string.Join(", ", addresses.Select(x => x.ToString()));

    private static void HostSection(XlsxSheet sheet, string title, RowCounter counter, string? note = null)
    {
        sheet.BeginRow(18).String(title, XlsxStyle.Bold);
        if (note is not null) sheet.String(note, XlsxStyle.Muted);
        counter.Add();
    }

    private static DateTime Local(HostSheetContext ctx, DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, ctx.Zone).DateTime;

    private static string Clock(HostSheetContext ctx, DateTimeOffset t) => ReportFormat.Clock(TimeZoneInfo.ConvertTime(t, ctx.Zone));

    private static string Seconds(TimeSpan t) => ReportFormat.Duration((int)Math.Clamp(t.TotalMilliseconds, 0, int.MaxValue));
}

using PacketWatch.Core.Export.Xlsx;
using PacketWatch.Core.Wifi;

namespace PacketWatch.Core.Export;

public sealed partial class XlsxReportExporter
{
    internal static readonly string[] TargetColumns = ["Rôle", "IP", "Nom", "Fabricant", "MAC", "Vu il y a", "Profil"];

    internal static readonly string[] WifiColumns =
    [
        "SSID", "BSSID", "Fabricant", "Modèle", "Sécurité", "Norme", "Bande", "Canal", "Largeur (MHz)", "Signal (dBm)",
        "Débit max (Mbit/s)", "Connecté",
    ];

    private static XlsxSheetOptions NearbyOptions() => new()
    {
        Columns =
        [
            new(1, 26), new(2, 30), new(3, 30), new(4, 24), new(5, 20), new(6, 14), new(7, 12), new(8, 9),
            new(9, 12), new(10, 12), new(11, 16), new(12, 10),
        ],
        TabColor = XlsxColors.Silent,
    };

    private void WriteNearby(XlsxWriter w, ReportContext ctx, RowCounter counter)
    {
        var sheet = w.AddSheet(NearbySheet, NearbyOptions());
        var nearby = ctx.Source.Nearby;
        sheet.BeginRow(22).String("Réseaux à proximité", XlsxStyle.Title);
        sheet.BeginRow().String("Point de vue de PacketWatch sur cette machine pendant le test (information seulement).", XlsxStyle.Muted);
        sheet.SkipRows(1);
        counter.Add(3);

        // ── Cibles ──
        var targets = nearby?.Targets;
        sheet.BeginRow(18).String("Cibles à tester", XlsxStyle.Bold);
        if (targets is not null) sheet.String(CaptureText(ctx, targets.CapturedAt, "relevé"), XlsxStyle.Muted);
        counter.Add();
        if (targets is null)
        {
            sheet.BeginRow().String(nearby is null
                ? "Relevé des cibles non fourni avec cet export."
                : "Relevé des cibles indisponible" + (string.IsNullOrWhiteSpace(nearby.TargetsNote) ? "." : $" : {nearby.TargetsNote}"),
                XlsxStyle.Muted);
            counter.Add();
        }
        else
        {
            if (targets.Route is { } route)
            {
                sheet.BeginRow().String($"Interface examinée : {ReportFormat.InterfaceLabel(route)} · IP source {route.SourceAddress}", XlsxStyle.Muted);
                counter.Add();
            }

            sheet.BeginRow(30);
            foreach (var h in TargetColumns) sheet.String(h, XlsxStyle.Header);
            counter.Add();
            foreach (var t in targets.Targets)
            {
                sheet.BeginRow()
                     .String(NearbyText.Role(t.Roles, t.Address))
                     .String(t.Address.ToString())
                     .String(string.IsNullOrWhiteSpace(t.HostName) ? "Nom inconnu" : t.HostName,
                             string.IsNullOrWhiteSpace(t.HostName) ? XlsxStyle.Muted : XlsxStyle.Default)
                     .String(NearbyText.Vendor(t.Vendor) ?? (t.Mac is not null ? "fabricant inconnu" : null))
                     .String(t.Mac is null ? null : NearbyText.Mac(t.Mac))
                     .String(t.LastSeenAgo is { } ago ? NearbyText.Ago(ago) : null)
                     .String(t.Profile.DisplayName);
                counter.Add();
            }

            if (targets.Targets.Count == 0)
            {
                sheet.BeginRow().String("Aucune cible relevée.", XlsxStyle.Muted);
                counter.Add();
            }
        }

        sheet.SkipRows(1);
        counter.Add();

        // ── Wi-Fi ──
        var wifi = nearby?.Wifi;
        sheet.BeginRow(18).String("Wi-Fi", XlsxStyle.Bold);
        if (wifi is not null) sheet.String(CaptureText(ctx, wifi.CapturedAt, "analyse"), XlsxStyle.Muted);
        counter.Add();
        if (wifi is null)
        {
            sheet.BeginRow().String(nearby is null
                ? "Analyse Wi-Fi non fournie avec cet export."
                : "Analyse Wi-Fi indisponible" + (string.IsNullOrWhiteSpace(nearby.WifiNote) ? "." : $" : {nearby.WifiNote}"),
                XlsxStyle.Muted);
            counter.Add();
            return;
        }

        if (NearbyText.Availability(wifi.Availability) is { } message)
        {
            sheet.BeginRow().String(message.Title, XlsxStyle.Bold);
            sheet.BeginRow().String(message.Detail, XlsxStyle.Muted);
            counter.Add(2);
        }

        sheet.BeginRow().String("Réseau connecté")
             .String(wifi.Connection is { } c ? NearbyText.Connection(c) : "Aucun réseau Wi-Fi connecté.");
        counter.Add();
        if (wifi.Availability != WifiAvailability.Available) return;

        sheet.SkipRows(1);
        sheet.BeginRow(30);
        foreach (var h in WifiColumns) sheet.String(h, XlsxStyle.Header);
        counter.Add(2);
        foreach (var n in wifi.Networks)
        {
            var e = n.Elements;
            sheet.BeginRow()
                 .String(n.IsHidden ? "(réseau masqué)" : n.Ssid, n.IsHidden ? XlsxStyle.Muted : n.IsConnected ? XlsxStyle.Bold : XlsxStyle.Default)
                 .String(NearbyText.Mac(n.Bssid))
                 .String(NearbyText.Vendor(n.Vendor))
                 .String(NearbyText.Model(e.Wps))
                 .String(NearbyText.Security(e.Security), n.IsOpen ? XlsxStyle.BadText : XlsxStyle.Default)
                 .String(NearbyText.Standard(e.Standard, n.Band))
                 .String(WifiChannelAnalyzer.BandName(n.Band))
                 .Number(n.Channel)
                 .Number(e.ChannelWidthMhz > 0 ? e.ChannelWidthMhz : null)
                 .Number(n.RssiDbm, SignalStyle(n.Quality))
                 .Number(e.MaxRateMbps is { } r && r > 0 ? r : null, XlsxStyle.Decimal1)
                 .String(n.IsConnected ? "oui" : null, XlsxStyle.Bold);
            counter.Add();
        }

        if (wifi.Networks.Count == 0)
        {
            sheet.BeginRow().String("Aucun point d'accès vu.", XlsxStyle.Muted);
            counter.Add();
        }

        // ── Occupation des canaux ──
        sheet.SkipRows(1);
        sheet.BeginRow(18).String("Occupation des canaux", XlsxStyle.Bold)
             .String("points d'accès dont la bande chevauche chaque canal de 20 MHz (6 GHz exclu)", XlsxStyle.Muted);
        sheet.BeginRow().String("Synthèse").String(WifiChannelAnalyzer.Summarize(wifi.Networks, wifi.Channels));
        sheet.BeginRow(30).String("Bande", XlsxStyle.Header).String("Canal", XlsxStyle.Header)
             .String("Points d'accès qui se chevauchent", XlsxStyle.Header).String("Canal du réseau connecté", XlsxStyle.Header);
        counter.Add(4);
        foreach (var ch in wifi.Channels.OrderBy(c => c.Band).ThenBy(c => c.Channel))
        {
            sheet.BeginRow()
                 .String(WifiChannelAnalyzer.BandName(ch.Band))
                 .Number(ch.Channel)
                 .Number(ch.OverlappingCount, ch.OverlappingCount >= 3 ? XlsxStyle.BadText : ch.OverlappingCount == 2 ? XlsxStyle.MediumText : XlsxStyle.Default)
                 .String(ch.IsConnectedChannel ? "oui" : null, XlsxStyle.Bold);
            counter.Add();
        }
    }

    /// <summary>« relevé à 08:15:40 (pendant le test) », « analyse à 09:16:02 (au moment de l'export) ».</summary>
    private static string CaptureText(ReportContext ctx, DateTimeOffset at, string what)
    {
        var local = TimeZoneInfo.ConvertTime(at, ctx.Zone);
        var start = ctx.Source.Info.StartedAt;
        var end = start.AddMilliseconds(ctx.Source.CapturedOffsetMs);
        var during = at >= start && at <= end - TimeSpan.FromSeconds(2);
        var day = local.Date == ctx.At(0).Date ? "" : local.ToString("dd/MM/yyyy ", ReportFormat.Culture);
        return $"{what} à {day}{ReportFormat.Clock(local)} ({(during ? "pendant le test" : "au moment de l'export")})";
    }

    private static XlsxStyle SignalStyle(WifiSignalQuality q) => q switch
    {
        WifiSignalQuality.Good => XlsxStyle.GoodText,
        WifiSignalQuality.Medium => XlsxStyle.MediumText,
        WifiSignalQuality.Bad => XlsxStyle.BadText,
        _ => XlsxStyle.LostText,
    };
}

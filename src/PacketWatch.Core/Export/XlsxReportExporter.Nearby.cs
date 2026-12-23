using PacketWatch.Core.Export.Xlsx;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Wifi;

namespace PacketWatch.Core.Export;

public sealed partial class XlsxReportExporter
{
    internal static string[] TargetColumns => [Lang.T("Rôle", "Role"), "IP", Lang.T("Nom", "Name"), Lang.T("Fabricant", "Vendor"), "MAC", Lang.T("Vu il y a", "Seen ago"), Lang.T("Profil", "Profile"), Lang.T("Appareil", "Device")];

    internal static string[] WifiColumns =>
    [
        "SSID", "BSSID", Lang.T("Fabricant", "Vendor"), Lang.T("Modèle", "Model"), Lang.T("Sécurité", "Security"), Lang.T("Norme", "Standard"), Lang.T("Bande", "Band"), Lang.T("Canal", "Channel"), Lang.T("Largeur (MHz)", "Width (MHz)"), "Signal (dBm)",
        Lang.T("Débit max (Mbit/s)", "Max rate (Mbit/s)"), Lang.T("Connecté", "Connected"),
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
        sheet.BeginRow(22).String(Lang.T("Réseaux à proximité", "Nearby networks"), XlsxStyle.Title);
        sheet.BeginRow().String(Lang.T("Point de vue de PacketWatch sur cette machine pendant le test (information seulement).",
            "What PacketWatch saw from this computer during the test (information only)."), XlsxStyle.Muted);
        sheet.SkipRows(1);
        counter.Add(3);

        // ── Cibles ──
        var targets = nearby?.Targets;
        sheet.BeginRow(18).String(Lang.T("Cibles à tester", "Targets to test"), XlsxStyle.Bold);
        if (targets is not null) sheet.String(CaptureText(ctx, targets.CapturedAt, Lang.T("relevé", "read")), XlsxStyle.Muted);
        counter.Add();
        if (targets is null)
        {
            sheet.BeginRow().String(nearby is null
                ? Lang.T("Relevé des cibles non fourni avec cet export.", "Target readings not provided with this export.")
                : Lang.T("Relevé des cibles indisponible",
                    "Target readings unavailable") + (string.IsNullOrWhiteSpace(nearby.TargetsNote) ? "." : Lang.T(" : ", ": ") + nearby.TargetsNote),
                XlsxStyle.Muted);
            counter.Add();
        }
        else
        {
            if (targets.Route is { } route)
            {
                sheet.BeginRow().String(Lang.T($"Interface examinée : {ReportFormat.InterfaceLabel(route)} · IP source {route.SourceAddress}",
                    $"Interface examined: {ReportFormat.InterfaceLabel(route)} · source IP {route.SourceAddress}"), XlsxStyle.Muted);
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
                     .String(NearbyText.Name(t) ?? Lang.T("Nom inconnu", "Unknown name"),
                             NearbyText.Name(t) is null ? XlsxStyle.Muted : XlsxStyle.Default)
                     .String(NearbyText.Vendor(t.Vendor) ?? (t.Mac is not null ? Lang.T("fabricant inconnu",
                         "unknown vendor") : null))
                     .String(t.Mac is null ? null : NearbyText.Mac(t.Mac))
                     .String(t.LastSeenAgo is { } ago ? NearbyText.Ago(ago) : null)
                     .String(t.Profile.DisplayName)
                     .String(NearbyText.Device(t.Identity));
                counter.Add();
            }

            if (targets.Targets.Count == 0)
            {
                sheet.BeginRow().String(Lang.T("Aucune cible relevée.", "No target found."), XlsxStyle.Muted);
                counter.Add();
            }
        }

        sheet.SkipRows(1);
        counter.Add();

        // ── Wi-Fi ──
        var wifi = nearby?.Wifi;
        sheet.BeginRow(18).String("Wi-Fi", XlsxStyle.Bold);
        if (wifi is not null) sheet.String(CaptureText(ctx, wifi.CapturedAt, Lang.T("analyse", "analyzed")), XlsxStyle.Muted);
        counter.Add();
        if (wifi is null)
        {
            sheet.BeginRow().String(nearby is null
                ? Lang.T("Analyse Wi-Fi non fournie avec cet export.", "Wi-Fi analysis not provided with this export.")
                : Lang.T("Analyse Wi-Fi indisponible",
                    "Wi-Fi analysis unavailable") + (string.IsNullOrWhiteSpace(nearby.WifiNote) ? "." : Lang.T(" : ", ": ") + nearby.WifiNote),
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

        sheet.BeginRow().String(Lang.T("Réseau connecté", "Connected network"))
             .String(wifi.Connection is { } c ? NearbyText.Connection(c) : Lang.T("Aucun réseau Wi-Fi connecté.",
                 "No Wi-Fi network connected."));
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
                 .String(n.IsHidden ? Lang.T("(réseau masqué)",
                     "(hidden network)") : n.Ssid, n.IsHidden ? XlsxStyle.Muted : n.IsConnected ? XlsxStyle.Bold : XlsxStyle.Default)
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
                 .String(n.IsConnected ? Lang.T("oui", "yes") : null, XlsxStyle.Bold);
            counter.Add();
        }

        if (wifi.Networks.Count == 0)
        {
            sheet.BeginRow().String(Lang.T("Aucun point d'accès vu.", "No access point seen."), XlsxStyle.Muted);
            counter.Add();
        }

        // ── Occupation des canaux ──
        sheet.SkipRows(1);
        sheet.BeginRow(18).String(Lang.T("Occupation des canaux", "Channel usage"), XlsxStyle.Bold)
             .String(Lang.T("points d'accès dont la bande chevauche chaque canal de 20 MHz (6 GHz exclu)",
                 "access points whose band overlaps each 20 MHz channel (6 GHz excluded)"), XlsxStyle.Muted);
        sheet.BeginRow().String(Lang.T("Synthèse", "Summary")).String(WifiChannelAnalyzer.Summarize(wifi.Networks, wifi.Channels));
        sheet.BeginRow(30).String(Lang.T("Bande", "Band"), XlsxStyle.Header).String(Lang.T("Canal", "Channel"), XlsxStyle.Header)
             .String(Lang.T("Points d'accès qui se chevauchent", "Overlapping access points"), XlsxStyle.Header).String(Lang.T("Canal du réseau connecté", "Channel of the connected network"), XlsxStyle.Header);
        counter.Add(4);
        foreach (var ch in wifi.Channels.OrderBy(c => c.Band).ThenBy(c => c.Channel))
        {
            sheet.BeginRow()
                 .String(WifiChannelAnalyzer.BandName(ch.Band))
                 .Number(ch.Channel)
                 .Number(ch.OverlappingCount, ch.OverlappingCount >= 3 ? XlsxStyle.BadText : ch.OverlappingCount == 2 ? XlsxStyle.MediumText : XlsxStyle.Default)
                 .String(ch.IsConnectedChannel ? Lang.T("oui", "yes") : null, XlsxStyle.Bold);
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
        var day = local.Date == ctx.At(0).Date ? "" : local.ToString(ReportFormat.DatePattern + " ", ReportFormat.Culture);
        return Lang.T($"{what} à {day}{ReportFormat.Clock(local)} ({(during ? "pendant le test" : "au moment de l'export")})",
            $"{what} at {day}{ReportFormat.Clock(local)} ({(during ? "during the test" : "at export time")})");
    }

    private static XlsxStyle SignalStyle(WifiSignalQuality q) => q switch
    {
        WifiSignalQuality.Good => XlsxStyle.GoodText,
        WifiSignalQuality.Medium => XlsxStyle.MediumText,
        WifiSignalQuality.Bad => XlsxStyle.BadText,
        _ => XlsxStyle.LostText,
    };
}

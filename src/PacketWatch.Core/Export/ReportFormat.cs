using PacketWatch.Core.Localization;
using System.Globalization;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Export;

/// <summary>
/// Formats d'affichage (dans la langue courante) communs à la fenêtre, au résumé <c>.txt</c> et au rapport Excel.
/// Déplacés de <c>DisplayFormat</c>, <c>SignalGridText</c> et <c>PathPanelViewModel</c> (App) au lot 21 ;
/// l'App y délègue (comportement inchangé).
/// </summary>
public static class ReportFormat
{
    public const string None = "—";
    /// <summary>Culture des nombres et des dates affichés (langue courante).</summary>
    public static CultureInfo Culture => Lang.Culture;

    /// <summary>Date affichée : « 22/12/2026 » en français, « 2026-12-22 » en anglais (sans ambiguïté jour / mois).</summary>
    public static string DatePattern => Lang.T("dd/MM/yyyy", "yyyy-MM-dd");

    /// <summary>Signe pour cent : « 5 % » en français, « 5% » en anglais.</summary>
    public static string PercentSign => Lang.T(" %", "%");

    /// <summary>Latence entière : « &lt; 1 ms » pour 0 (réponse sous la milliseconde).</summary>
    public static string Rtt(int? ms) => ms is { } v ? (v <= 0 ? "< 1 ms" : $"{v} ms") : None;

    /// <summary>Moyenne : 1 décimale sous 10 ms, entière au-delà ; « &lt; 1 ms » si toutes les réponses sont sous la milliseconde.</summary>
    public static string AvgRtt(double? avg) => avg switch
    {
        null => None,
        < 0.05 => "< 1 ms",
        < 10 => avg.Value.ToString("0.0", Culture) + " ms",
        _ => avg.Value.ToString("0", Culture) + " ms",
    };

    /// <summary>« 0,64 % ».</summary>
    public static string Percent(double value) => value.ToString("0.00", Culture) + PercentSign;

    /// <summary>Perte courte du panneau chemin : « 12 % », « 0,4 % », « 0 % ».</summary>
    public static string ShortPercent(double value) =>
        value <= 0 ? "0" + PercentSign
        : value < 10 ? value.ToString("0.#", Culture) + PercentSign
        : value.ToString("0", Culture) + PercentSign;

    public static string Count(long value) => value.ToString(Culture);

    /// <summary>« 3 (à 08:17:02) », « 0 » sans perte.</summary>
    public static string WorstStreak(StatisticsSnapshot st, SessionInfo? info)
    {
        if (st.WorstLossStreak == 0 || info is null) return "0";
        return st.WorstLossStreakStartOffsetMs is { } off
            ? $"{st.WorstLossStreak} ({Lang.T("à", "at")} {info.StartedAt.ToLocalTime().AddMilliseconds(off):HH:mm:ss})"
            : st.WorstLossStreak.ToString(Culture);
    }

    public static string StartedAt(SessionInfo info) =>
        info.StartedAt.ToLocalTime().ToString(DatePattern + " HH:mm:ss", Culture);

    /// <summary>« Nom (catégorie) », catégorie omise si identique au nom.</summary>
    public static string InterfaceLabel(RouteInfo route)
    {
        var kind = route.Kind switch
        {
            InterfaceKind.Ethernet => "Ethernet",
            InterfaceKind.WiFi => "Wi-Fi",
            InterfaceKind.Vpn => "VPN",
            InterfaceKind.Loopback => Lang.T("Boucle locale", "Loopback"),
            InterfaceKind.Virtual => Lang.T("Virtuelle", "Virtual"),
            InterfaceKind.Other => Lang.T("Autre", "Other"),
            _ => null,
        };
        var name = route.InterfaceName;
        if (string.IsNullOrWhiteSpace(name)) return kind ?? Lang.T("Inconnue", "Unknown");
        if (kind is null || string.Equals(name, kind, StringComparison.OrdinalIgnoreCase)) return name;
        return $"{name} ({kind})";
    }

    public static string StabilityLabel(StabilityState state) => state switch
    {
        StabilityState.Stable => Lang.T("Connexion stable", "Connection stable"),
        StabilityState.MinorInstability => Lang.T("Instabilité légère", "Slight instability"),
        StabilityState.MajorInstability => Lang.T("Instabilité forte", "Severe instability"),
        StabilityState.Outage => Lang.T("Coupure en cours", "Outage in progress"),
        _ => Lang.T("En attente de données…", "Waiting for data…"),
    };

    /// <summary>« 45 s », « 3 min 29 s », « 1 h 02 min ».</summary>
    public static string Duration(int ms)
    {
        var s = Math.Max(0, ms) / 1000;
        if (s < 60) return $"{s} s";
        if (s < 3600) return s % 60 == 0 ? $"{s / 60} min" : $"{s / 60} min {s % 60:00} s";
        return $"{s / 3600} h {s / 60 % 60:00} min";
    }

    public static DateTimeOffset At(SessionInfo info, int offsetMs) => info.StartedAt.AddMilliseconds(offsetMs);

    public static string Clock(DateTimeOffset t) => t.ToString("HH:mm:ss", Culture);
}

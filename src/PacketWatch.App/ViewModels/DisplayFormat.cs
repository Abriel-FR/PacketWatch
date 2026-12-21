using System.Globalization;
using PacketWatch.Core.Export;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.App.ViewModels;

/// <summary>
/// Formats d'affichage communs à la fenêtre et au texte copié (lot 8), pour que les deux
/// présentent toujours les mêmes valeurs de la même façon. Culture de la langue courante.
/// Depuis le lot 21, les formats sont dans le Core (<see cref="ReportFormat"/>, partagés avec le rapport Excel).
/// </summary>
internal static class DisplayFormat
{
    public const string None = ReportFormat.None;
    public static CultureInfo Culture => ReportFormat.Culture;

    /// <summary>Latence entière : « &lt; 1 ms » pour 0 (réponse sous la milliseconde), comme l'infobulle de la grille.</summary>
    public static string Rtt(int? ms) => ReportFormat.Rtt(ms);

    /// <summary>Moyenne : 1 décimale sous 10 ms, entière au-delà ; « &lt; 1 ms » si toutes les réponses sont sous la milliseconde.</summary>
    public static string AvgRtt(double? avg) => ReportFormat.AvgRtt(avg);

    public static string Percent(double value) => ReportFormat.Percent(value);

    /// <summary>Lot 28 : gigue « 2,4 ms » (1 décimale, entière à partir de 100 ms) ; « — » avant deux réponses.</summary>
    public static string Jitter(double? ms) => ms switch
    {
        null or double.NaN => None,
        < 100 => Math.Max(0, ms.Value).ToString("0.0", Culture) + " ms",
        _ => ms.Value.ToString("0", Culture) + " ms",
    };

    public static string Count(long value) => ReportFormat.Count(value);

    /// <summary>« 3 (à 08:17:02) », « 0 » sans perte.</summary>
    public static string WorstStreak(StatisticsSnapshot st, SessionInfo? info) => ReportFormat.WorstStreak(st, info);

    public static string StartedAt(SessionInfo info) => ReportFormat.StartedAt(info);

    /// <summary>« Nom (catégorie) », catégorie omise si identique au nom.</summary>
    public static string InterfaceLabel(RouteInfo route) => ReportFormat.InterfaceLabel(route);

    public static string StabilityLabel(StabilityState state) => ReportFormat.StabilityLabel(state);
}

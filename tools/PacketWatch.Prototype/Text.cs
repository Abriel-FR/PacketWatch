using System.Globalization;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Prototype;

/// <summary>Libellés et formats français (indépendants de la culture système).</summary>
internal static class Text
{
    private static readonly NumberFormatInfo Fr = new()
    {
        NumberDecimalSeparator = ",",
        NumberGroupSeparator = " ",
        NumberGroupSizes = [3],
    };

    public static string Count(long value) => value.ToString("#,0", Fr);

    public static string Percent(double value) => value.ToString("0.00", Fr);

    public static string Ms(double value) => value.ToString("0.0", Fr);

    public static string Time(DateTimeOffset value) => value.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    public static string DateAndTime(DateTimeOffset value) => value.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture);

    public static string At(SessionInfo info, int offsetMs) => Time(info.StartedAt.AddMilliseconds(offsetMs));

    public static string Duration(TimeSpan d) =>
        d.TotalHours >= 1
            ? $"{(int)d.TotalHours} h {d.Minutes:00} min {d.Seconds:00} s"
            : d.TotalMinutes >= 1 ? $"{d.Minutes} min {d.Seconds:00} s" : $"{d.Seconds} s";

    public static string StartErrorMessage(StartError error, AddressFamilyPreference family) => error switch
    {
        StartError.EmptyDestination => "Saisissez une destination (adresse IP ou nom d'hôte).",
        StartError.InvalidDestination => "Destination invalide : saisissez une adresse IPv4, IPv6 ou un nom d'hôte.",
        StartError.ResolutionFailed => "Impossible de résoudre ce nom.",
        StartError.NoAddressForFamily => family == AddressFamilyPreference.IPv6Only
            ? "Ce nom n'a pas d'adresse IPv6."
            : "Ce nom n'a pas d'adresse IPv4.",
        StartError.Cancelled => "Démarrage annulé.",
        StartError.InvalidOptions => "Paramètres invalides (intervalle ou timeout).",
        _ => "Le test n'a pas pu démarrer.",
    };

    public static string Kind(InterfaceKind kind) => kind switch
    {
        InterfaceKind.Ethernet => "Ethernet",
        InterfaceKind.WiFi => "Wi-Fi",
        InterfaceKind.Vpn => "VPN",
        InterfaceKind.Loopback => "Boucle locale",
        InterfaceKind.Virtual => "Virtuelle",
        InterfaceKind.Other => "Autre",
        _ => "Inconnue",
    };

    /// <summary>« Ethernet (Ethernet) » ou « VPN Corp (VPN) » ; catégorie seule si le nom est inconnu.</summary>
    public static string Interface(RouteInfo route)
    {
        string kind = Kind(route.Kind);
        if (string.IsNullOrWhiteSpace(route.InterfaceName)) return kind;
        return string.Equals(route.InterfaceName, kind, StringComparison.OrdinalIgnoreCase)
            ? route.InterfaceName
            : $"{route.InterfaceName} ({kind})";
    }

    public static string Route(RouteInfo? route) =>
        route is null ? "réseau indisponible" : $"{route.SourceAddress} · {Interface(route)}";

    public static string Marker(SessionMarker marker) => marker.Kind switch
    {
        MarkerKind.Paused => "Pause",
        MarkerKind.Resumed => "Reprise",
        MarkerKind.RouteChanged => $"Changement de route : {Route(marker.Route)}",
        MarkerKind.NetworkLost => "Réseau indisponible",
        MarkerKind.NetworkRestored => $"Réseau rétabli : {Route(marker.Route)}",
        _ => marker.Kind.ToString(),
    };

    public static (string Label, string Code) Stability(StabilityState state) => state switch
    {
        StabilityState.Stable => ("Connexion stable", Ansi.BadgeStable),
        StabilityState.MinorInstability => ("Instabilité légère", Ansi.BadgeMinor),
        StabilityState.MajorInstability => ("Instabilité forte", Ansi.BadgeMajor),
        StabilityState.Outage => ("Coupure en cours", Ansi.BadgeOutage),
        _ => ("En attente de données", Ansi.BadgeUnknown),
    };

    public static string LevelCode(SignalLevel level) => level switch
    {
        SignalLevel.Good => Ansi.Good,
        SignalLevel.Medium => Ansi.Medium,
        SignalLevel.Bad => Ansi.Bad,
        SignalLevel.Lost => Ansi.Lost,
        _ => "",
    };

    /// <summary>Légende avec les seuils du profil actif (dossier §6.1, bloc 4).</summary>
    public static string Legend(ThresholdProfile p) =>
        $"{Sym(SignalLevel.Good)} < {p.MediumFromMs} ms   " +
        $"{Sym(SignalLevel.Medium)} {p.MediumFromMs}–{p.BadFromMs - 1} ms   " +
        $"{Sym(SignalLevel.Bad)} ≥ {p.BadFromMs} ms   " +
        $"{Sym(SignalLevel.Lost)} perdu";

    /// <summary>« | » coloré ; un symbole par catégorie si la console n'affiche pas les couleurs.</summary>
    public static char Symbol(SignalLevel level) => Terminal.Color ? SignalSymbols.ToChar(level) : SignalSymbols.ToTextChar(level);

    private static string Sym(SignalLevel level) => Terminal.Paint(Symbol(level).ToString(), LevelCode(level));
}

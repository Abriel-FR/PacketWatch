using System.Globalization;
using PacketWatch.Core.Export;
using PacketWatch.Core.Localization;

namespace PacketWatch.Core.Host;

/// <summary>
/// Libellés fr-FR des événements du poste, des catégories et de la cause probable (plan V3 §A3, lot 27) : grille
/// (<see cref="MarkerLabels.For"/>), indicateur (<see cref="StabilityExplanation"/>), panneau « Poste » (lot 28) et rapport (lot 31).
/// </summary>
public static class HostText
{
    private const string None = "∅";

    /// <summary>Libellé d'un événement : « Lien coupé (8 s) », « Vitesse changée : 1 Gb/s → 100 Mb/s », « Retour de veille (31 s) »…</summary>
    public static string Label(HostEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        return e.Kind switch
        {
            HostEventKind.LinkDown => Lang.T("Lien coupé", "Link down") + Times(e) + DurationSuffix(e.Duration),
            HostEventKind.LinkUp => Lang.T("Lien rétabli", "Link restored") + (e.Duration is { } d ? Lang.T($" après {Duration(d)}", $" after {Duration(d)}") : "") + Times(e) + Value(e.Current, " · "),
            HostEventKind.SpeedChanged => Lang.T("Vitesse changée", "Speed changed") + Change(e),
            HostEventKind.AddressChanged => Lang.T("Adresse changée", "Address changed") + Change(e),
            HostEventKind.GatewayChanged => Lang.T("Passerelle changée", "Gateway changed") + Change(e),
            HostEventKind.DnsChanged => Lang.T("DNS changés", "DNS changed") + Change(e),
            HostEventKind.DhcpRenewed => Lang.T("Bail DHCP renouvelé", "DHCP lease renewed") + (e.Current is { } lease ? Lang.T($" ({lease} restantes)", $" ({lease} left)") : ""),
            HostEventKind.OutputInterfaceChanged => Lang.T("Interface de sortie changée", "Output interface changed") + Change(e),
            HostEventKind.VpnUp => Lang.T("VPN monté", "VPN up") + Value(e.Current, Colon),
            HostEventKind.VpnDown => Lang.T("VPN tombé", "VPN down") + Value(e.Previous, Colon),
            HostEventKind.AdapterErrors => Lang.T("Erreurs de carte",
                "Network card errors") + Value(e.CounterDelta is { } c ? Counters(c) : e.Current, Colon)
                                           + (e.Count > 1 ? Lang.T($" (rafale de {e.Count} relevés)",
                                               $" (burst of {e.Count} readings)") : ""),
            HostEventKind.GatewayMacChanged => Lang.T("MAC de la passerelle changée", "Gateway MAC changed") + Change(e),
            HostEventKind.WifiAccessPointChanged => WifiLabel(e),
            HostEventKind.WifiSignalWeak => Lang.T("Signal Wi-Fi faible", "Weak Wi-Fi signal") + Value(e.Current, Colon)
                                            + (e.Duration is { } w ? Lang.T($" depuis {Duration(w)}", $" for {Duration(w)}") : ""),
            HostEventKind.ResumedFromSleep => Lang.T("Retour de veille", "Resumed from sleep") + DurationSuffix(e.Duration),
            _ => e.Kind.ToString(),
        };
    }

    /// <summary>Nom de la catégorie (encart « Cause probable », colonne « catégorie » du rapport).</summary>
    public static string Category(HostEventCategory category) => category switch
    {
        HostEventCategory.Link => Lang.T("lien réseau", "network link"),
        HostEventCategory.Wifi => "Wi-Fi",
        HostEventCategory.AddressDhcp => Lang.T("adresse / DHCP", "address / DHCP"),
        HostEventCategory.Vpn => Lang.T("VPN / interface de sortie", "VPN / output interface"),
        HostEventCategory.Adapter => Lang.T("erreurs de la carte", "network card errors"),
        HostEventCategory.Sleep => Lang.T("mise en veille", "sleep"),
        _ => category.ToString(),
    };

    /// <summary>« Cause probable : lien réseau » ; <c>null</c> sans cause probable (pas d'encart).</summary>
    public static string? ProbableCause(HostCorrelation? correlation) =>
        correlation?.ProbableCause is { } cause ? Lang.T($"Cause probable : {Category(cause)}",
            $"Probable cause: {Category(cause)}") : null;

    /// <summary>« 3 séries de pertes sur 4 précédées d'un événement du poste (5 s) » ; <c>null</c> sans série.</summary>
    public static string? CorrelationSummary(HostCorrelation? correlation, HostOptions? options = null)
    {
        if (correlation is null || correlation.Series.Count == 0) return null;
        var window = Duration((options ?? new HostOptions()).CorrelationWindow);
        var n = correlation.Series.Count;
        var linked = correlation.LinkedCount;
        var series = n == 1 ? Lang.T("1 série de pertes", "1 loss series") : Lang.T($"{n} séries de pertes", $"{n} loss series");
        return linked switch
        {
            0 => Lang.T($"{series}, aucune précédée d'un événement du poste ({window})",
                $"{series}, none preceded by a computer event ({window})"),
            _ when linked == n && n == 1 => Lang.T($"{series}, précédée d'un événement du poste ({window})",
                $"{series}, preceded by a computer event ({window})"),
            _ when linked == n => Lang.T($"{series}, toutes précédées d'un événement du poste ({window})",
                $"{series}, all preceded by a computer event ({window})"),
            _ => Lang.T($"{linked} {(linked == 1 ? "sérieColonséries")} de pertes sur {n} précédée{(linked == 1 ? "Colons")} d'un événement du poste ({window})",
                $"{linked} of {n} loss series preceded by a computer event ({window})"),
        };
    }

    /// <summary>« 3 pertes dans les 5 s » (colonne de la liste des événements).</summary>
    public static string Impact(HostEventImpact impact, HostOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(impact);
        var window = Duration((options ?? new HostOptions()).CorrelationWindow);
        return impact.LossesWithin switch
        {
            0 => Lang.T($"aucune perte dans les {window}", $"no loss within {window}"),
            1 => Lang.T($"1 perte dans les {window}", $"1 loss within {window}"),
            var n => Lang.T($"{n} pertes dans les {window}", $"{n} losses within {window}"),
        };
    }

    /// <summary>« 2 reçus en erreur · 1 envoyé rejeté » (compteurs non nuls seulement, absents masqués).</summary>
    public static string Counters(AdapterCounters c)
    {
        ArgumentNullException.ThrowIfNull(c);
        var parts = new List<string>(4);
        Add(c.ReceivedErrors, Lang.T("reçu en erreur", "received with errors"), Lang.T("reçus en erreur", "received with errors"));
        Add(c.ReceivedDiscarded, Lang.T("reçu rejeté", "received and discarded"), Lang.T("reçus rejetés", "received and discarded"));
        Add(c.SentErrors, Lang.T("envoyé en erreur", "sent with errors"), Lang.T("envoyés en erreur", "sent with errors"));
        Add(c.SentDiscarded, Lang.T("envoyé rejeté", "sent and discarded"), Lang.T("envoyés rejetés", "sent and discarded"));
        return parts.Count == 0 ? Lang.T("aucune erreur", "no error") : string.Join(" · ", parts);

        void Add(long? value, string one, string many)
        {
            if (value is > 0) parts.Add(value == 1 ? $"1 {one}" : $"{value.Value.ToString(CultureInfo.InvariantCulture)} {many}");
        }
    }

    /// <summary>« 1 Gb/s », « 100 Mb/s » ; <c>null</c> si inconnue.</summary>
    public static string? Speed(long? bitsPerSecond) => bitsPerSecond switch
    {
        null or <= 0 => null,
        >= 1_000_000_000 => (bitsPerSecond.Value / 1_000_000_000.0).ToString("0.#", ReportFormat.Culture) + " Gb/s",
        >= 1_000_000 => (bitsPerSecond.Value / 1_000_000.0).ToString("0.#", ReportFormat.Culture) + " Mb/s",
        >= 1_000 => (bitsPerSecond.Value / 1_000.0).ToString("0.#", ReportFormat.Culture) + " kb/s",
        _ => bitsPerSecond.Value.ToString(CultureInfo.InvariantCulture) + " b/s",
    };

    /// <summary>Durée de bail : « 20 h 00 min ».</summary>
    public static string Lease(long seconds) => ReportFormat.Duration((int)Math.Clamp(seconds * 1000, 0, int.MaxValue));

    /// <summary>« −80 dBm » (signe moins typographique).</summary>
    public static string Dbm(int rssi) => rssi.ToString(CultureInfo.InvariantCulture).Replace('-', '−') + " dBm";

    /// <summary>« Box-5G (F4:CA:E5:11:22:33) », « déconnecté ».</summary>
    public static string Wifi(HostWifiState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!state.IsConnected) return Disconnected;
        var ssid = string.IsNullOrEmpty(state.Ssid) ? Lang.T("réseau masqué", "hidden network") : state.Ssid;
        return $"{ssid} ({state.Bssid})";
    }

    /// <summary>MAC au format « 68:A3:78:11:22:33 » ; <c>null</c> si vide ou nulle.</summary>
    public static string? Mac(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0 || bytes.All(b => b == 0)) return null;
        return string.Join(':', bytes.Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));
    }

    internal static string List(IReadOnlyCollection<string> values) => values.Count == 0 ? None : string.Join(", ", values);

    private static string Duration(TimeSpan t) => ReportFormat.Duration((int)Math.Clamp(t.TotalMilliseconds, 0, int.MaxValue));

    private static string DurationSuffix(TimeSpan? t) => t is { } d ? $" ({Duration(d)})Colon";

    private static string Times(HostEvent e) => e.Count > 1 ? Lang.T($" · {e.Count} coupures", $" · {e.Count} link drops") : "";

    private static string Change(HostEvent e) => e.Previous is null && e.Current is null ? "" : $"{Colon}{e.Previous ?? None} → {e.Current ?? None}";

    private static string Value(string? value, string separator) => string.IsNullOrEmpty(value) ? "" : separator + value;

    private static string Disconnected => Lang.T("déconnecté", "disconnected");

    private static string Colon => Lang.T(" : ", ": ");

    private static string WifiLabel(HostEvent e) => (e.Previous, e.Current) switch
    {
        (_, var now) when now == Disconnected => Lang.T("Wi-Fi déconnecté", "Wi-Fi disconnected") + Value(e.Previous, Colon),
        (var before, _) when before == Disconnected => Lang.T("Wi-Fi connecté", "Wi-Fi connected") + Value(e.Current, Colon),
        _ => Lang.T("Point d'accès Wi-Fi changé", "Wi-Fi access point changed") + Change(e),
    };
}

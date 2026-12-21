using System.Globalization;
using PacketWatch.Core.Export;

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
            HostEventKind.LinkDown => "Lien coupé" + Times(e) + DurationSuffix(e.Duration),
            HostEventKind.LinkUp => "Lien rétabli" + (e.Duration is { } d ? $" après {Duration(d)}" : "") + Times(e) + Value(e.Current, " · "),
            HostEventKind.SpeedChanged => "Vitesse changée" + Change(e),
            HostEventKind.AddressChanged => "Adresse changée" + Change(e),
            HostEventKind.GatewayChanged => "Passerelle changée" + Change(e),
            HostEventKind.DnsChanged => "DNS changés" + Change(e),
            HostEventKind.DhcpRenewed => "Bail DHCP renouvelé" + (e.Current is { } lease ? $" ({lease} restantes)" : ""),
            HostEventKind.OutputInterfaceChanged => "Interface de sortie changée" + Change(e),
            HostEventKind.VpnUp => "VPN monté" + Value(e.Current, " : "),
            HostEventKind.VpnDown => "VPN tombé" + Value(e.Previous, " : "),
            HostEventKind.AdapterErrors => "Erreurs de carte" + Value(e.CounterDelta is { } c ? Counters(c) : e.Current, " : ")
                                           + (e.Count > 1 ? $" (rafale de {e.Count} relevés)" : ""),
            HostEventKind.GatewayMacChanged => "MAC de la passerelle changée" + Change(e),
            HostEventKind.WifiAccessPointChanged => WifiLabel(e),
            HostEventKind.WifiSignalWeak => "Signal Wi-Fi faible" + Value(e.Current, " : ")
                                            + (e.Duration is { } w ? $" depuis {Duration(w)}" : ""),
            HostEventKind.ResumedFromSleep => "Retour de veille" + DurationSuffix(e.Duration),
            _ => e.Kind.ToString(),
        };
    }

    /// <summary>Nom de la catégorie (encart « Cause probable », colonne « catégorie » du rapport).</summary>
    public static string Category(HostEventCategory category) => category switch
    {
        HostEventCategory.Link => "lien réseau",
        HostEventCategory.Wifi => "Wi-Fi",
        HostEventCategory.AddressDhcp => "adresse / DHCP",
        HostEventCategory.Vpn => "VPN / interface de sortie",
        HostEventCategory.Adapter => "erreurs de la carte",
        HostEventCategory.Sleep => "mise en veille",
        _ => category.ToString(),
    };

    /// <summary>« Cause probable : lien réseau » ; <c>null</c> sans cause probable (pas d'encart).</summary>
    public static string? ProbableCause(HostCorrelation? correlation) =>
        correlation?.ProbableCause is { } cause ? $"Cause probable : {Category(cause)}" : null;

    /// <summary>« 3 séries de pertes sur 4 précédées d'un événement du poste (5 s) » ; <c>null</c> sans série.</summary>
    public static string? CorrelationSummary(HostCorrelation? correlation, HostOptions? options = null)
    {
        if (correlation is null || correlation.Series.Count == 0) return null;
        var window = Duration((options ?? new HostOptions()).CorrelationWindow);
        var n = correlation.Series.Count;
        var linked = correlation.LinkedCount;
        var series = n == 1 ? "1 série de pertes" : $"{n} séries de pertes";
        return linked switch
        {
            0 => $"{series}, aucune précédée d'un événement du poste ({window})",
            _ when linked == n && n == 1 => $"{series}, précédée d'un événement du poste ({window})",
            _ when linked == n => $"{series}, toutes précédées d'un événement du poste ({window})",
            _ => $"{linked} {(linked == 1 ? "série" : "séries")} de pertes sur {n} précédée{(linked == 1 ? "" : "s")} d'un événement du poste ({window})",
        };
    }

    /// <summary>« 3 pertes dans les 5 s » (colonne de la liste des événements).</summary>
    public static string Impact(HostEventImpact impact, HostOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(impact);
        var window = Duration((options ?? new HostOptions()).CorrelationWindow);
        return impact.LossesWithin switch
        {
            0 => $"aucune perte dans les {window}",
            1 => $"1 perte dans les {window}",
            var n => $"{n} pertes dans les {window}",
        };
    }

    /// <summary>« 2 reçus en erreur · 1 envoyé rejeté » (compteurs non nuls seulement, absents masqués).</summary>
    public static string Counters(AdapterCounters c)
    {
        ArgumentNullException.ThrowIfNull(c);
        var parts = new List<string>(4);
        Add(c.ReceivedErrors, "reçu en erreur", "reçus en erreur");
        Add(c.ReceivedDiscarded, "reçu rejeté", "reçus rejetés");
        Add(c.SentErrors, "envoyé en erreur", "envoyés en erreur");
        Add(c.SentDiscarded, "envoyé rejeté", "envoyés rejetés");
        return parts.Count == 0 ? "aucune erreur" : string.Join(" · ", parts);

        void Add(long? value, string one, string many)
        {
            if (value is > 0) parts.Add(value == 1 ? $"1 {one}" : $"{value.Value.ToString(CultureInfo.InvariantCulture)} {many}");
        }
    }

    /// <summary>« 1 Gb/s », « 100 Mb/s » ; <c>null</c> si inconnue.</summary>
    public static string? Speed(long? bitsPerSecond) => bitsPerSecond switch
    {
        null or <= 0 => null,
        >= 1_000_000_000 => (bitsPerSecond.Value / 1_000_000_000.0).ToString("0.#", ReportFormat.Fr) + " Gb/s",
        >= 1_000_000 => (bitsPerSecond.Value / 1_000_000.0).ToString("0.#", ReportFormat.Fr) + " Mb/s",
        >= 1_000 => (bitsPerSecond.Value / 1_000.0).ToString("0.#", ReportFormat.Fr) + " kb/s",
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
        if (!state.IsConnected) return "déconnecté";
        var ssid = string.IsNullOrEmpty(state.Ssid) ? "réseau masqué" : state.Ssid;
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

    private static string DurationSuffix(TimeSpan? t) => t is { } d ? $" ({Duration(d)})" : "";

    private static string Times(HostEvent e) => e.Count > 1 ? $" · {e.Count} coupures" : "";

    private static string Change(HostEvent e) => e.Previous is null && e.Current is null ? "" : $" : {e.Previous ?? None} → {e.Current ?? None}";

    private static string Value(string? value, string separator) => string.IsNullOrEmpty(value) ? "" : separator + value;

    private static string WifiLabel(HostEvent e) => (e.Previous, e.Current) switch
    {
        (_, "déconnecté") => "Wi-Fi déconnecté" + Value(e.Previous, " : "),
        ("déconnecté", _) => "Wi-Fi connecté" + Value(e.Current, " : "),
        _ => "Point d'accès Wi-Fi changé" + Change(e),
    };
}

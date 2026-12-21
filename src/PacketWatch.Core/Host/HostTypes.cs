using System.Net;
using PacketWatch.Core.Routing;

namespace PacketWatch.Core.Host;

/// <summary>
/// Événement du poste relevé sur la carte utilisée (plan V3 §A3). Ajouts en fin de liste uniquement. Ajouté au lot 24.
/// </summary>
public enum HostEventKind
{
    /// <summary>Lien coupé (<c>OperationalStatus</c> ≠ Up).</summary>
    LinkDown,
    /// <summary>Lien rétabli.</summary>
    LinkUp,
    /// <summary>Vitesse négociée changée (ex. 1 Gb/s → 100 Mb/s).</summary>
    SpeedChanged,
    /// <summary>Adresse unicast ajoutée, retirée ou remplacée.</summary>
    AddressChanged,
    GatewayChanged,
    DnsChanged,
    /// <summary>Bail DHCP renouvelé (durée restante qui remonte ; Windows seulement).</summary>
    DhcpRenewed,
    /// <summary>Interface de sortie vers la destination changée (route automatique).</summary>
    OutputInterfaceChanged,
    /// <summary>Interface <c>Ppp</c> / <c>Tunnel</c> apparue sur la route.</summary>
    VpnUp,
    VpnDown,
    /// <summary>Compteurs de la carte : paquets reçus / envoyés en erreur ou rejetés (rafale regroupée sur 10 s).</summary>
    AdapterErrors,
    /// <summary>MAC de la passerelle changée (table des voisins, IPv4).</summary>
    GatewayMacChanged,
    /// <summary>Wi-Fi : point d'accès (BSSID) ou réseau (SSID) changé, connexion perdue ou rétablie.</summary>
    WifiAccessPointChanged,
    /// <summary>Wi-Fi : signal sous <see cref="HostOptions.WeakSignalDbm"/> pendant <see cref="HostOptions.WeakSignalDuration"/>.</summary>
    WifiSignalWeak,
    /// <summary>Trou d'horloge &gt; <see cref="HostOptions.SleepGapThreshold"/> : retour de veille.</summary>
    ResumedFromSleep,
}

/// <summary>Catégorie de la cause probable (encart « Cause probable », plan V3 §A3). Ajouté au lot 24.</summary>
public enum HostEventCategory
{
    Link,
    Wifi,
    AddressDhcp,
    Vpn,
    Adapter,
    Sleep,
}

/// <summary>Correspondance fixe événement → catégorie (contrat, sans état).</summary>
public static class HostEventCategories
{
    public static HostEventCategory Of(HostEventKind kind) => kind switch
    {
        HostEventKind.LinkDown or HostEventKind.LinkUp or HostEventKind.SpeedChanged => HostEventCategory.Link,
        HostEventKind.AddressChanged or HostEventKind.GatewayChanged or HostEventKind.DnsChanged
            or HostEventKind.DhcpRenewed or HostEventKind.GatewayMacChanged => HostEventCategory.AddressDhcp,
        HostEventKind.OutputInterfaceChanged or HostEventKind.VpnUp or HostEventKind.VpnDown => HostEventCategory.Vpn,
        HostEventKind.AdapterErrors => HostEventCategory.Adapter,
        HostEventKind.WifiAccessPointChanged or HostEventKind.WifiSignalWeak => HostEventCategory.Wifi,
        HostEventKind.ResumedFromSleep => HostEventCategory.Sleep,
        _ => HostEventCategory.Adapter,
    };
}

/// <summary>
/// Événement du poste (plan V3 §A3). Horodatage absolu : le relevé est partagé entre onglets, chaque session
/// le convertit en décalage (<see cref="Session.SessionMarker.OffsetMs"/>). Immuable. Ajouté au lot 24.
/// </summary>
/// <param name="Timestamp">Instant de détection (horloge du relevé).</param>
/// <param name="Kind">Nature de l'événement.</param>
/// <param name="InterfaceId">Carte concernée (<c>NetworkInterface.Id</c>) ; vide pour <see cref="HostEventKind.ResumedFromSleep"/>.</param>
/// <param name="Previous">Valeur précédente, en clair (« 1 Gb/s », « 192.168.1.25 », BSSID…) ; <c>null</c> si sans objet.</param>
/// <param name="Current">Nouvelle valeur, en clair ; <c>null</c> si sans objet.</param>
public sealed record HostEvent(DateTimeOffset Timestamp, HostEventKind Kind, string InterfaceId, string? Previous = null, string? Current = null)
{
    /// <summary>
    /// Durée couverte après anti-rebond (oscillation &lt; 2 s regroupée : « Lien coupé (8 s) ») ou durée du trou d'horloge ;
    /// <c>null</c> pour un événement ponctuel.
    /// </summary>
    public TimeSpan? Duration { get; init; }

    /// <summary>Nombre d'occurrences regroupées (rafale de compteurs, oscillations) ; 1 par défaut.</summary>
    public int Count { get; init; } = 1;

    /// <summary>Écart des compteurs pour <see cref="HostEventKind.AdapterErrors"/> ; <c>null</c> sinon.</summary>
    public AdapterCounters? CounterDelta { get; init; }

    public HostEventCategory Category => HostEventCategories.Of(Kind);
}

/// <summary>
/// Compteurs d'erreurs de la carte (<c>GetIPStatistics()</c>, cumul depuis le démarrage de la carte). Chaque compteur absent
/// sur la plateforme vaut <c>null</c> et est masqué à l'affichage (Linux : partiel). Ajouté au lot 24.
/// </summary>
public sealed record AdapterCounters(long? ReceivedErrors, long? ReceivedDiscarded, long? SentErrors, long? SentDiscarded)
{
    public static AdapterCounters Unavailable { get; } = new(null, null, null, null);

    /// <summary>Vrai si au moins un compteur est lisible.</summary>
    public bool IsAvailable => ReceivedErrors is not null || ReceivedDiscarded is not null || SentErrors is not null || SentDiscarded is not null;

    /// <summary>Somme des compteurs lisibles.</summary>
    public long Total => (ReceivedErrors ?? 0) + (ReceivedDiscarded ?? 0) + (SentErrors ?? 0) + (SentDiscarded ?? 0);

    /// <summary>Écart <c>this − earlier</c> compteur par compteur ; <c>null</c> si l'un des deux manque ; un compteur qui recule (carte réinitialisée) vaut 0.</summary>
    public AdapterCounters Minus(AdapterCounters earlier)
    {
        ArgumentNullException.ThrowIfNull(earlier);
        return new AdapterCounters(
            Diff(ReceivedErrors, earlier.ReceivedErrors),
            Diff(ReceivedDiscarded, earlier.ReceivedDiscarded),
            Diff(SentErrors, earlier.SentErrors),
            Diff(SentDiscarded, earlier.SentDiscarded));

        static long? Diff(long? now, long? before) => now is { } a && before is { } b ? Math.Max(0, a - b) : null;
    }
}

/// <summary>État Wi-Fi de la carte (<c>current_connection</c> du lot 16b, sans balayage). Ajouté au lot 24.</summary>
/// <param name="Ssid">Réseau connecté ; <c>null</c> si déconnecté ou masqué.</param>
/// <param name="Bssid">Point d'accès (« F4:CA:E5:11:22:33 ») ; <c>null</c> si déconnecté.</param>
/// <param name="RssiDbm">Signal en dBm ; <c>null</c> si illisible.</param>
/// <param name="Channel">Canal ; <c>null</c> si illisible.</param>
public sealed record HostWifiState(string? Ssid, string? Bssid, int? RssiDbm, int? Channel)
{
    public bool IsConnected => Bssid is not null;
}

/// <summary>
/// Instantané de la carte utilisée (onglet « Poste » et rapport : « état au début / à l'export »). Immuable. Ajouté au lot 24.
/// </summary>
/// <param name="CapturedAt">Instant du relevé.</param>
/// <param name="InterfaceId">Carte relevée (<c>NetworkInterface.Id</c>).</param>
/// <param name="InterfaceName">Nom affiché ; <c>null</c> si la carte a disparu.</param>
/// <param name="Kind">Catégorie.</param>
/// <param name="IsUp">Lien établi.</param>
/// <param name="SpeedBitsPerSecond">Vitesse négociée ; <c>null</c> si inconnue.</param>
/// <param name="Addresses">Adresses unicast.</param>
/// <param name="Gateways">Passerelles.</param>
/// <param name="DnsServers">Serveurs DNS.</param>
/// <param name="DhcpServer">Serveur DHCP ; <c>null</c> si adresse fixe ou inconnu (Linux).</param>
/// <param name="GatewayMac">MAC de la passerelle IPv4 ; <c>null</c> si inconnue.</param>
/// <param name="GatewayVendor">Fabricant d'après la MAC (base du lot 16a) ; <c>null</c> si inconnu.</param>
/// <param name="VpnActive">Interface <c>Ppp</c> / <c>Tunnel</c> sur la route vers la destination.</param>
/// <param name="Wifi">État Wi-Fi ; <c>null</c> pour une carte filaire ou hors Windows.</param>
/// <param name="Counters">Compteurs d'erreurs cumulés.</param>
public sealed record HostSnapshot(
    DateTimeOffset CapturedAt,
    string InterfaceId,
    string? InterfaceName,
    InterfaceKind Kind,
    bool IsUp,
    long? SpeedBitsPerSecond,
    IReadOnlyList<IPAddress> Addresses,
    IReadOnlyList<IPAddress> Gateways,
    IReadOnlyList<IPAddress> DnsServers,
    IPAddress? DhcpServer,
    string? GatewayMac,
    string? GatewayVendor,
    bool VpnActive,
    HostWifiState? Wifi,
    AdapterCounters Counters);

/// <summary>Série de pertes de la destination, rapprochée des événements du poste (plan V3 §A3). Ajouté au lot 24.</summary>
/// <param name="StartSequence">Première séquence perdue.</param>
/// <param name="Length">Nombre de pertes consécutives (≥ <see cref="HostOptions.MinLossSeries"/>, ou coupure).</param>
/// <param name="StartOffsetMs">Début de la série, en ms depuis le démarrage du test.</param>
/// <param name="Cause">Dernier événement survenu au plus <see cref="HostOptions.CorrelationWindow"/> avant la série ; <c>null</c> = série non liée.</param>
public sealed record LossSeries(int StartSequence, int Length, int StartOffsetMs, HostEvent? Cause)
{
    public bool IsLinked => Cause is not null;
}

/// <summary>Événement et pertes qui l'ont suivi (colonne « n pertes dans les 5 s »). Ajouté au lot 24.</summary>
public sealed record HostEventImpact(HostEvent Event, int LossesWithin);

/// <summary>
/// Corrélation poste ↔ pertes d'un test (encart « Cause probable », texte repris par <c>StabilityExplanation</c>). Immuable. Ajouté au lot 24.
/// </summary>
/// <param name="Series">Séries de pertes retenues, dans l'ordre chronologique.</param>
/// <param name="Impacts">Événements du test avec les pertes qui ont suivi.</param>
/// <param name="ProbableCause">
/// Catégorie la plus fréquente parmi les séries liées si ≥ <see cref="HostOptions.MinSeriesForCause"/> séries et
/// ≥ <see cref="HostOptions.LinkedSeriesPercent"/> % liées ; sinon <c>null</c> (pas d'encart).
/// </param>
public sealed record HostCorrelation(IReadOnlyList<LossSeries> Series, IReadOnlyList<HostEventImpact> Impacts, HostEventCategory? ProbableCause)
{
    public static HostCorrelation Empty { get; } = new([], [], null);

    public int LinkedCount => Series.Count(s => s.IsLinked);

    /// <summary>Part des séries liées, en % ; 0 sans série.</summary>
    public double LinkedPercent => Series.Count == 0 ? 0 : LinkedCount * 100.0 / Series.Count;
}

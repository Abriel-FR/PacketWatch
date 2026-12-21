using PacketWatch.Core.Host;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Multi;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;
using PacketWatch.Core.Wifi;

namespace PacketWatch.Core.Export;

/// <summary>Format du CSV (§V2.3.1).</summary>
public enum CsvFormat
{
    /// <summary><c>;</c>, virgule décimale, <c>24/10/2026 14:02:00,012</c>, UTF-8 avec BOM. Par défaut.</summary>
    FrenchExcel,
    /// <summary><c>,</c>, point décimal, ISO 8601 avec fuseau, UTF-8 sans BOM.</summary>
    International,
}

/// <summary>Format du fichier exporté (V2.1, lot 21) : rapport Excel par défaut, CSV en option.</summary>
public enum ExportFileFormat
{
    /// <summary>Rapport <c>.xlsx</c> : Récap + grille, Chemin réseau, Réseaux à proximité, Données (facultatif). Par défaut.</summary>
    Excel,
    /// <summary>CSV (§V2.3), résumé <c>.txt</c> facultatif.</summary>
    Csv,
}

/// <summary>Contenu exporté (cases de la fenêtre, toutes cochées par défaut). Le résumé <c>.txt</c> est à part.</summary>
[Flags]
public enum ExportContent
{
    None = 0,
    /// <summary>Lignes <c>type = ping</c>.</summary>
    Pings = 1,
    /// <summary>Lignes <c>type = saut</c>.</summary>
    Path = 2,
    /// <summary>Lignes <c>type = evenement</c> (marquages).</summary>
    Events = 4,
    All = Pings | Path | Events,
}

/// <summary>Valeurs de la colonne <c>type</c>.</summary>
public enum ExportRowType
{
    Ping,
    Hop,
    Event,
}

/// <summary>Valeurs de la colonne <c>statut</c> : <c>ok</c> · <c>timeout</c> · <c>injoignable</c> · <c>reseau_indisponible</c> · <c>erreur</c> · <c>muet</c>.</summary>
public enum ExportStatus
{
    Ok,
    Timeout,
    Unreachable,
    NetworkUnavailable,
    Error,
    Silent,
}

/// <summary>Options choisies dans la fenêtre d'export (§V2.3.2).</summary>
public sealed record ExportOptions
{
    /// <summary>Limite de lignes d'une feuille Excel, en-tête compris.</summary>
    public const int ExcelMaxRows = 1_048_576;

    public CsvFormat Format { get; init; } = CsvFormat.FrenchExcel;

    public ExportContent Content { get; init; } = ExportContent.All;

    /// <summary>Écrit aussi le résumé <c>.txt</c> du même nom.</summary>
    public bool IncludeSummary { get; init; } = true;

    /// <summary>Début de période en ms depuis le démarrage ; <c>null</c> = début du test.</summary>
    public int? FromOffsetMs { get; init; }

    /// <summary>Fin de période (exclue) en ms depuis le démarrage ; <c>null</c> = instant de l'instantané.</summary>
    public int? ToOffsetMs { get; init; }

    /// <summary>Au-delà de <see cref="ExcelMaxRows"/> : découpe en fichiers numérotés (<c>_1.csv</c>, <c>_2.csv</c>…).</summary>
    public bool SplitFiles { get; init; }

    /// <summary>Format du fichier (lot 21) : Excel par défaut. Le <see cref="CsvExporter"/> l'ignore.</summary>
    public ExportFileFormat FileFormat { get; init; } = ExportFileFormat.Excel;

    /// <summary>
    /// Rapport Excel : ajoute l'onglet « Données » (mêmes lignes et colonnes que le CSV, selon <see cref="Content"/>).
    /// Case « Données brutes », décochée par défaut (lot 21).
    /// </summary>
    public bool IncludeRawData { get; init; }

    /// <summary>
    /// Événements et onglet « Poste » (plan V3 §A4) : lignes d'événements du poste dans le récap, la grille, les données et le CSV.
    /// Vrai par défaut ; sans effet si le relevé était désactivé (<see cref="HostExportSnapshot.Disabled"/>). Ajouté au lot 24.
    /// </summary>
    public bool IncludeHost { get; init; } = true;
}

/// <summary>
/// Origine d'une ligne d'événement : colonne finale <c>origine</c> du CSV et des « Données », colonne « Origine » du récap
/// (plan V3 §A4 : test, chemin, poste, coupure). Ajouté au lot 24.
/// </summary>
public enum ExportOrigin
{
    /// <summary>Marquage du test (pause, reprise, route, réseau perdu / rétabli) et lignes <c>ping</c>.</summary>
    Test,
    /// <summary>Chemin réseau (changement de chemin, lignes <c>saut</c>).</summary>
    Path,
    /// <summary>Événement du poste (<see cref="Session.MarkerKind.HostEvent"/>).</summary>
    Host,
    /// <summary>Coupure détectée dans les pings (≥ 5 pertes consécutives, lot 21).</summary>
    Outage,
}

/// <summary>Constantes d'export V3 (noms de colonnes et d'onglets). Ajouté au lot 24.</summary>
public static class ExportNames
{
    /// <summary>Nouvelle colonne finale du CSV et des « Données » (colonnes V2 inchangées, ordre et noms).</summary>
    public const string OriginColumn = "origine";

    /// <summary>Colonne des « Données » et du CSV multi-cibles.</summary>
    public const string TargetColumn = "cible";

    /// <summary>Valeurs de la colonne <see cref="OriginColumn"/>, dans l'ordre de <see cref="ExportOrigin"/>.</summary>
    public static string Origin(ExportOrigin origin) => origin switch
    {
        ExportOrigin.Test => "test",
        ExportOrigin.Path => "chemin",
        ExportOrigin.Host => "poste",
        ExportOrigin.Outage => "coupure",
        _ => origin.ToString().ToLowerInvariant(),
    };

    public static string HostSheet => Lang.T("Poste", "Computer");

    public static string LanesSheet => Lang.T("Couloirs", "Lanes");
}

/// <summary>
/// Relevé du poste joint à l'export (onglet « Poste ») : état au début et à l'export, événements, corrélation. Immuable. Ajouté au lot 24.
/// </summary>
/// <param name="AtStart">État au démarrage du test ; <c>null</c> si inconnu.</param>
/// <param name="AtExport">État à l'instant de l'export.</param>
/// <param name="Events">Événements depuis le démarrage, chronologiques.</param>
/// <param name="Correlation">Rapprochement avec les pertes ; <c>null</c> si non calculé.</param>
/// <param name="Disabled">Relevé désactivé (<c>--no-host</c>) : écrit en clair dans le rapport.</param>
public sealed record HostExportSnapshot(
    HostSnapshot? AtStart,
    HostSnapshot? AtExport,
    IReadOnlyList<HostEvent> Events,
    HostCorrelation? Correlation,
    bool Disabled = false)
{
    public static HostExportSnapshot Off { get; } = new(null, null, [], null, true);
}

/// <summary>
/// Instantané exportable d'un test, pris à l'instant de l'export (le test peut continuer).
/// Les magasins sont lus par blocs (<c>CopyTo</c>) jusqu'aux bornes figées ici.
/// </summary>
/// <param name="Info">Informations de connexion.</param>
/// <param name="Results">Résultats du test principal.</param>
/// <param name="PingCount">Nombre de séquences figées (<see cref="IResultStore.Count"/> à l'instantané).</param>
/// <param name="Markers">Marquages à l'instantané.</param>
/// <param name="Path">Chemin à l'instantané ; <c>null</c> si relevé désactivé.</param>
/// <param name="HopSamples">Échantillons par numéro de saut ; vide si pas de chemin.</param>
/// <param name="PathRounds">Nombre de tours figés.</param>
/// <param name="CapturedOffsetMs">Instant de l'instantané, en ms depuis le démarrage.</param>
/// <param name="Statistics">Statistiques à l'instantané (compteurs de la fenêtre, résumé).</param>
public sealed record ExportSource(
    SessionInfo Info,
    IResultStore Results,
    int PingCount,
    IReadOnlyList<SessionMarker> Markers,
    PathSnapshot? Path,
    IReadOnlyDictionary<int, IHopSampleStore> HopSamples,
    int PathRounds,
    int CapturedOffsetMs,
    StatisticsSnapshot Statistics)
{
    /// <summary>État du test à l'instantané (lot 21, rapport) ; <see cref="SessionState.Stopped"/> par défaut.</summary>
    public SessionState State { get; init; } = SessionState.Stopped;

    /// <summary>Indicateur de stabilité à l'instantané (lot 21).</summary>
    public StabilityState Stability { get; init; } = StabilityState.Unknown;

    /// <summary>Options du test (intervalle, timeout, famille, chemin) ; <c>null</c> si inconnues (lot 21).</summary>
    public SessionOptions? Options { get; init; }

    /// <summary>
    /// Instantané « Réseaux à proximité » joint par l'App au moment de l'export (lot 21, <c>source with { Nearby = … }</c>) ;
    /// <c>null</c> : relevé non fourni (écrit en clair dans le rapport).
    /// </summary>
    public NearbySnapshot? Nearby { get; init; }

    /// <summary>Relevé du poste à l'instantané (plan V3 §A4) ; <c>null</c> : non fourni (V2, ou session sans relevé). Ajouté au lot 24.</summary>
    public HostExportSnapshot? Host { get; init; }

    /// <summary>Nom du poste écrit dans l'en-tête du rapport ; <c>null</c> = <see cref="Environment.MachineName"/>. Ajouté au lot 24.</summary>
    public string? MachineName { get; init; }
}

/// <summary>
/// Instantané exportable d'un multi-cibles (plan V3 §A4, <c>XlsxMultiReportExporter</c> et CSV multi-cibles), pris à l'instant
/// de l'export. Les magasins des couloirs sont lus jusqu'à <paramref name="Rounds"/>. Ajouté au lot 24.
/// </summary>
/// <param name="Info">Informations de connexion de la destination.</param>
/// <param name="Snapshot">Tableau et verdict à l'instantané.</param>
/// <param name="LaneResults">Résultats par identifiant de couloir (séquence = tour).</param>
/// <param name="Rounds">Tours figés.</param>
/// <param name="Markers">Marquages communs à l'instantané.</param>
/// <param name="CapturedOffsetMs">Instant de l'instantané, en ms depuis le démarrage.</param>
public sealed record MultiExportSource(
    SessionInfo Info,
    MultiSnapshot Snapshot,
    IReadOnlyDictionary<string, IResultStore> LaneResults,
    int Rounds,
    IReadOnlyList<SessionMarker> Markers,
    int CapturedOffsetMs)
{
    public SessionState State { get; init; } = SessionState.Stopped;

    /// <summary>Options (cibles, carte, seuils) ; <c>null</c> si inconnues.</summary>
    public MultiTargetOptions? Options { get; init; }

    /// <summary>Relevé du poste ; <c>null</c> : non fourni.</summary>
    public HostExportSnapshot? Host { get; init; }

    /// <inheritdoc cref="ExportSource.MachineName"/>
    public string? MachineName { get; init; }
}

/// <summary>
/// Point de vue « Réseaux à proximité » joint au rapport (lot 21) : cibles et Wi-Fi tels que relevés,
/// chacun avec son heure (<see cref="NearbyTargetsSnapshot.CapturedAt"/>, <see cref="WifiScanResult.CapturedAt"/>).
/// </summary>
/// <param name="Targets">Relevé des cibles ; <c>null</c> s'il n'a pas pu être fait.</param>
/// <param name="Wifi">Analyse Wi-Fi ; <c>null</c> si elle n'a pas pu être faite. Une indisponibilité (« Aucune carte Wi-Fi »…)
/// passe par <see cref="WifiScanResult.Availability"/>.</param>
/// <param name="TargetsNote">Raison en clair d'un relevé des cibles absent (« délai dépassé »…), facultative.</param>
/// <param name="WifiNote">Raison en clair d'une analyse Wi-Fi absente, facultative.</param>
public sealed record NearbySnapshot(
    NearbyTargetsSnapshot? Targets,
    WifiScanResult? Wifi,
    string? TargetsNote = null,
    string? WifiNote = null);

/// <summary>Estimation affichée en direct (§V2.3.2).</summary>
/// <param name="PingRows">Lignes <c>ping</c> de la période.</param>
/// <param name="HopRows">Lignes <c>saut</c> de la période.</param>
/// <param name="EventRows">Lignes <c>evenement</c> de la période.</param>
/// <param name="TotalRows">Lignes de données retenues (selon <see cref="ExportOptions.Content"/>).</param>
/// <param name="EstimatedBytes">Taille estimée du (des) CSV.</param>
/// <param name="FileCount">Nombre de fichiers CSV produits (1 sans découpage).</param>
public sealed record ExportEstimate(long PingRows, long HopRows, long EventRows, long TotalRows, long EstimatedBytes, int FileCount)
{
    /// <summary>Vrai si un fichier unique dépasserait <see cref="ExportOptions.ExcelMaxRows"/> (en-tête compris).</summary>
    public bool ExceedsExcelLimit => TotalRows + 1 > ExportOptions.ExcelMaxRows;
}

public enum ExportError
{
    None,
    Cancelled,
    /// <summary>Instantané vide ou période sans aucune ligne.</summary>
    NothingToExport,
    AccessDenied,
    DiskFull,
    /// <summary>Autre erreur d'entrée/sortie (détail au journal).</summary>
    IoError,
    Unexpected,
    /// <summary>
    /// Rapport Excel : l'onglet « Données » dépasserait la limite d'une feuille (<see cref="ExportOptions.ExcelMaxRows"/> lignes,
    /// en-tête compris). Aucun fichier écrit ; proposer de réduire la période (comme le CSV). Ajouté au lot 21.
    /// </summary>
    TooManyRows,
}

/// <summary>Issue d'un export : message dans la barre d'état ; <c>MarkSaved()</c> si succès.</summary>
/// <param name="Error"><see cref="ExportError.None"/> en cas de succès.</param>
/// <param name="Files">Fichiers écrits (CSV puis résumé), chemins complets ; vide en cas d'échec (temporaires supprimés).</param>
/// <param name="RowsWritten">Lignes de données écrites.</param>
/// <param name="Detail">Détail technique pour le journal ; jamais affiché tel quel.</param>
public sealed record ExportResult(ExportError Error, IReadOnlyList<string> Files, long RowsWritten, string? Detail = null)
{
    public bool Success => Error == ExportError.None;
}

/// <summary>Avancement d'un export (lignes écrites sur le total estimé).</summary>
public readonly record struct ExportProgress(long RowsWritten, long TotalRows);

/// <summary>Estimation du rapport Excel pour la fenêtre d'export (lot 22).</summary>
/// <param name="GridRows">Lignes de la grille de l'onglet « Récap » (pings et marquages de la période).</param>
/// <param name="EventRows">Événements listés dans le récap (pauses, coupures, réseau, changements de chemin).</param>
/// <param name="HopRows">Sauts de l'onglet « Chemin réseau ».</param>
/// <param name="DataRows">Lignes de l'onglet « Données » (0 si <see cref="ExportOptions.IncludeRawData"/> est faux).</param>
/// <param name="TotalRows">Lignes écrites, tous onglets (avancement de l'export).</param>
/// <param name="EstimatedBytes">Taille approximative du fichier compressé.</param>
public sealed record ReportEstimate(long GridRows, long EventRows, long HopRows, long DataRows, long TotalRows, long EstimatedBytes)
{
    /// <summary>Vrai si l'onglet « Données » dépasserait la limite d'Excel : l'export serait refusé (<see cref="ExportError.TooManyRows"/>).</summary>
    public bool ExceedsExcelLimit => DataRows + 1 > ExportOptions.ExcelMaxRows;
}

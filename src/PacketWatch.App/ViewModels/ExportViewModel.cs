using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PacketWatch.App.Controls;
using PacketWatch.Core.Export;
using PacketWatch.Core.Session;

namespace PacketWatch.App.ViewModels;

/// <summary>Ligne de l'aperçu, colorée selon son type (maquette <c>Export.dc.html</c>).</summary>
public sealed record PreviewLine(string Text, bool IsHeader = false, bool IsEvent = false, bool IsLoss = false, bool IsMuted = false);

/// <summary>Colonne décrite sous l'aperçu.</summary>
public sealed record ColumnHelp(string Name, string Description);

/// <summary>Onglet du rapport Excel décrit à la place de l'aperçu CSV (lot 22).</summary>
public sealed record ReportSheetLine(string Name, string Detail, bool IsIncluded = true);

/// <summary>
/// Fenêtre d'export de l'onglet affiché (§V2.3.2, V2.1 lot 22, V3 lot 32) : format Excel (par défaut) ou CSV, contenu avec compteurs,
/// période, estimation en direct, limite d'Excel. Travaille sur un instantané figé à l'ouverture, repris au clic sur « Exporter… ».
/// Test : rapport Excel avec relevé « Réseaux à proximité » joint (<see cref="NearbyExportCapture"/>) et onglet « Poste ».
/// Lot 32 : multi-cibles (<see cref="XlsxMultiReportExporter"/>) — onglets Récap, Couloirs, Poste, Données ; CSV sans aperçu.
/// </summary>
public sealed partial class ExportViewModel : ObservableObject
{
    private const int PreviewRows = 8;

    private readonly CsvExporter _exporter;
    private readonly XlsxReportExporter _report;
    private readonly NearbyExportCapture? _nearby;
    private readonly Func<ExportSource, string> _buildSummary;
    private readonly Func<ExportSource?>? _recapture;
    private readonly XlsxMultiReportExporter? _multiReport;
    private readonly Func<MultiExportSource?>? _multiRecapture;
    private readonly TimeSpan _startClock;
    private ExportSource _source = null!;          // test (null pour un multi-cibles)
    private MultiExportSource? _multiSource;       // multi-cibles (lot 32)
    private CancellationTokenSource? _cts;
    private ExportEstimate _estimate = new(0, 0, 0, 0, 0, 1);
    private ReportEstimate _reportEstimate = new(0, 0, 0, 0, 0, 0);
    private ExportOptions _options = new();
    private bool _ready;
    private bool _syncingFormat;

    /// <param name="exporter">Écrivain CSV du Core (instantané, estimation, aperçu).</param>
    /// <param name="source">Instantané du test (<see cref="CsvExporter.Capture"/>).</param>
    /// <param name="buildSummary">Texte du résumé <c>.txt</c> pour l'instantané exporté (thread UI, CSV seulement).</param>
    /// <param name="recapture">Nouvel instantané au clic sur « Exporter… » (le test a pu continuer) ; <c>null</c> : celui de l'ouverture.</param>
    /// <param name="report">Rapport Excel ; <c>null</c> → <c>new XlsxReportExporter(exporter)</c>.</param>
    /// <param name="nearby">Relevé « Réseaux à proximité » joint au rapport ; <c>null</c> : « non fourni avec cet export ».</param>
    /// <param name="format">Format proposé (mémorisé par la fenêtre principale pendant la session) ; Excel par défaut.</param>
    /// <param name="tabTitle">Lot 32 : titre de l'onglet (« destination · carte ») ; <c>null</c> : déduit de l'instantané.</param>
    public ExportViewModel(CsvExporter exporter, ExportSource source, Func<ExportSource, string> buildSummary,
                           Func<ExportSource?>? recapture = null, XlsxReportExporter? report = null,
                           NearbyExportCapture? nearby = null, ExportFileFormat format = ExportFileFormat.Excel,
                           string? tabTitle = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        _exporter = exporter;
        _report = report ?? new XlsxReportExporter(exporter);
        _nearby = nearby;
        _source = source;
        _buildSummary = buildSummary;
        _recapture = recapture;

        var info = source.Info;
        var start = info.StartedAt.ToLocalTime();
        _startClock = start.TimeOfDay;
        Title = tabTitle is null ? TitleFor(info) : $"Exporter : {tabTitle}";
        Subtitle = $"{info.Destination} · {RouteText(info)} · démarré le {start.ToString("dd/MM/yyyy", DisplayFormat.Culture)} à "
                   + $"{start.ToString("HH:mm:ss", DisplayFormat.Culture)} · {SignalGridText.Duration(source.CapturedOffsetMs)}";
        Columns = TestColumns;

        IsPathAvailable = source.Path is not null;
        IncludePath = IsPathAvailable;
        IsExcel = format == ExportFileFormat.Excel;
        IsCsv = !IsExcel;
        FromText = Clock(0);
        ToText = Clock(Math.Max(0, source.CapturedOffsetMs - 1));
        _ready = true;
        Update();
    }

    /// <summary>
    /// Lot 32 : export d'un onglet multi-cibles — même fenêtre, onglets « Récap, Couloirs, Poste, Données », CSV « une ligne par
    /// (tour, cible) » (formats français / international, découpage), pas de « Réseaux à proximité ».
    /// </summary>
    /// <param name="report">Rapport multi-cibles du Core (instantané, estimation, écriture).</param>
    /// <param name="source">Instantané du diagnostic (<see cref="XlsxMultiReportExporter.Capture"/>).</param>
    /// <param name="recapture">Nouvel instantané au clic sur « Exporter… » ; <c>null</c> : celui de l'ouverture.</param>
    /// <param name="format">Format proposé (commun à tous les onglets).</param>
    /// <param name="tabTitle">Titre de l'onglet (« destination · carte ») ; <c>null</c> : déduit de l'instantané.</param>
    public ExportViewModel(XlsxMultiReportExporter report, MultiExportSource source, Func<MultiExportSource?>? recapture = null,
                           ExportFileFormat format = ExportFileFormat.Excel, string? tabTitle = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(source);
        _exporter = new CsvExporter();
        _report = new XlsxReportExporter(_exporter);
        _buildSummary = _ => "";
        _multiReport = report;
        _multiSource = source;
        _multiRecapture = recapture;
        IsMulti = true;

        var info = source.Info;
        var start = info.StartedAt.ToLocalTime();
        _startClock = start.TimeOfDay;
        Title = tabTitle is null ? TitleFor(info) : $"Exporter : {tabTitle}";
        var lanes = source.Snapshot.Lanes.Count;
        Subtitle = $"{info.Destination} · multi-cibles · {RouteText(info)} · {(lanes == 1 ? "1 cible" : $"{lanes} cibles")} · démarré le "
                   + $"{start.ToString("dd/MM/yyyy", DisplayFormat.Culture)} à {start.ToString("HH:mm:ss", DisplayFormat.Culture)} · "
                   + SignalGridText.Duration(source.CapturedOffsetMs);
        Columns = MultiColumns;
        IncludeSummary = false;

        IsExcel = format == ExportFileFormat.Excel;
        IsCsv = !IsExcel;
        FromText = Clock(0);
        ToText = Clock(Math.Max(0, source.CapturedOffsetMs - 1));
        _ready = true;
        Update();
    }

    /// <summary>« Exporter : destination · carte » (même libellé que l'onglet ; « Automatique » sans carte imposée).</summary>
    internal static string TitleFor(SessionInfo info)
    {
        var destination = string.IsNullOrWhiteSpace(info.Destination) ? info.TargetAddress.ToString() : info.Destination.Trim();
        return $"Exporter : {destination} · {info.SourceInterface?.Name ?? TestTabViewModel.AutomaticName}";
    }

    private static string RouteText(SessionInfo info) =>
        info.Route is { } r ? $"{r.SourceAddress} via {DisplayFormat.InterfaceLabel(r)}" : "réseau indisponible";

    private SessionInfo Info => _multiSource?.Info ?? _source.Info;

    private int CapturedOffsetMs => _multiSource?.CapturedOffsetMs ?? _source.CapturedOffsetMs;

    /// <summary>
    /// Demandé à la fenêtre : boîte native d'enregistrement (nom proposé, format pour l'extension et le filtre)
    /// → chemin local, <c>null</c> si annulé.
    /// </summary>
    public Func<string, ExportFileFormat, Task<string?>>? PickPathAsync { get; set; }

    /// <summary>Fermeture demandée, avec l'issue de l'export (<c>null</c> : annulé sans rien écrire).</summary>
    public event EventHandler<ExportResult?>? CloseRequested;

    /// <summary>Titre de la fenêtre et de l'en-tête : « Exporter : destination · carte » (lot 32).</summary>
    public string Title { get; }

    public string Subtitle { get; }

    public bool IsPathAvailable { get; }

    /// <summary>Lot 32 : export d'un multi-cibles (contenu et aperçu propres au test masqués).</summary>
    public bool IsMulti { get; }

    /// <summary>Cases « Pings / Chemin / Événements » : test seulement (le multi-cibles exporte toujours tours et événements).</summary>
    public bool ShowContent => !IsMulti;

    /// <summary>Case « Joindre un résumé lisible (.txt) » : CSV d'un test.</summary>
    public bool ShowSummaryOption => IsCsv && !IsMulti;

    /// <summary>Aperçu des premières lignes : CSV d'un test.</summary>
    public bool ShowPreview => IsCsv && !IsMulti;

    /// <summary>Liste des onglets (Excel) ou du contenu du fichier (CSV d'un multi-cibles).</summary>
    public bool ShowSheets => !ShowPreview;

    /// <summary>En-tête de la liste : « Onglets du rapport » ou « Contenu du fichier ».</summary>
    public string SheetsHeader => IsExcel ? "Onglets du rapport" : "Contenu du fichier";

    /// <summary>Description de la carte « Rapport Excel ».</summary>
    public string ExcelCardText => IsMulti
        ? "Récap et verdict, couloirs colorés en blocs de 60 tours, poste · données brutes en option"
        : "Récap et grille colorée, chemin réseau et analyse, réseaux à proximité, poste · données brutes en option";

    /// <summary>Description de la carte « CSV ».</summary>
    public string CsvCardText => IsMulti
        ? "une ligne par tour et par cible, puis les événements · pour Excel, Python, Power BI, Grafana"
        : "une ligne par mesure ou événement · pour Excel, Python, Power BI, Grafana · résumé .txt en option";

    /// <summary>Multi-cibles : contenu fixe rappelé à la place des cases du test.</summary>
    public string MultiContentText => "tous les couloirs (une ligne par tour et par cible) et tous les événements : pauses, "
                                      + "réseau, route, ajouts et retraits de cibles, poste";

    /// <summary>Format choisi (relu par la fenêtre principale à la fermeture : mémorisé pendant la session).</summary>
    public ExportFileFormat FileFormat => IsExcel ? ExportFileFormat.Excel : ExportFileFormat.Csv;

    // ── Format du fichier ────────────────────────────────────────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FileFormat), nameof(IsContentEnabled), nameof(ShowColumns), nameof(ShowSummaryOption),
                              nameof(ShowPreview), nameof(ShowSheets), nameof(SheetsHeader))]
    public partial bool IsExcel { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FileFormat), nameof(IsContentEnabled), nameof(ShowColumns), nameof(ShowSummaryOption),
                              nameof(ShowPreview), nameof(ShowSheets), nameof(SheetsHeader))]
    public partial bool IsCsv { get; set; }

    // ── Contenu ──────────────────────────────────────────────────────────

    [ObservableProperty] public partial bool IncludePings { get; set; } = true;
    [ObservableProperty] public partial bool IncludePath { get; set; }
    [ObservableProperty] public partial bool IncludeEvents { get; set; } = true;
    [ObservableProperty] public partial bool IncludeSummary { get; set; } = true;

    /// <summary>Rapport Excel : onglet « Données » (décoché par défaut).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsContentEnabled), nameof(ShowColumns))]
    public partial bool IncludeRawData { get; set; }

    /// <summary>Cases du contenu actives : toujours en CSV ; en Excel, seulement avec « Données brutes » (seul onglet concerné).</summary>
    public bool IsContentEnabled => IsCsv || IncludeRawData;

    /// <summary>Description des colonnes : CSV, ou Excel avec l'onglet « Données ».</summary>
    public bool ShowColumns => IsCsv || IncludeRawData;

    [ObservableProperty] public partial string PingsCountText { get; private set; } = "";
    [ObservableProperty] public partial string PathCountText { get; private set; } = "";
    [ObservableProperty] public partial string EventsCountText { get; private set; } = "";
    [ObservableProperty] public partial string RawDataText { get; private set; } = "";

    // ── Période ──────────────────────────────────────────────────────────

    [ObservableProperty] public partial bool IsWholeTest { get; set; } = true;
    [ObservableProperty] public partial bool IsRange { get; set; }
    [ObservableProperty] public partial string FromText { get; set; } = "";
    [ObservableProperty] public partial string ToText { get; set; } = "";
    [ObservableProperty] public partial string? PeriodError { get; private set; }

    // ── Options du CSV ───────────────────────────────────────────────────

    [ObservableProperty] public partial bool IsFrench { get; set; } = true;
    [ObservableProperty] public partial bool IsInternational { get; set; }

    // ── Aperçu, estimation, limite d'Excel ───────────────────────────────

    [ObservableProperty] public partial IReadOnlyList<PreviewLine> Preview { get; private set; } = [];

    /// <summary>Excel : onglets du rapport et leur contenu (à la place de l'aperçu CSV).</summary>
    [ObservableProperty] public partial IReadOnlyList<ReportSheetLine> ReportSheets { get; private set; } = [];

    [ObservableProperty] public partial string FileNameText { get; private set; } = "";
    [ObservableProperty] public partial string EstimateText { get; private set; } = "";

    /// <summary>Bandeau de la limite d'Excel (1 048 576 lignes) : CSV en un fichier, ou onglet « Données » du rapport.</summary>
    [ObservableProperty] public partial bool ExceedsLimit { get; private set; }
    [ObservableProperty] public partial string LimitText { get; private set; } = "";

    /// <summary>Case « Découper en N fichiers » du bandeau : CSV seulement.</summary>
    [ObservableProperty] public partial bool ShowSplitOption { get; private set; }
    [ObservableProperty] public partial bool SplitFiles { get; set; }
    [ObservableProperty] public partial string SplitText { get; private set; } = "";

    /// <summary>Message de la fenêtre après un export refusé (le test a continué et dépasse la limite) ; <c>null</c> sinon.</summary>
    [ObservableProperty] public partial string? ExportMessage { get; private set; }

    [ObservableProperty] public partial bool IsExporting { get; private set; }
    [ObservableProperty] public partial string ProgressText { get; private set; } = "";
    [ObservableProperty] public partial double ProgressValue { get; private set; }
    [ObservableProperty] public partial bool IsProgressIndeterminate { get; private set; }

    /// <summary>Dernière estimation du rapport Excel (tests).</summary>
    internal ReportEstimate CurrentReportEstimate => _reportEstimate;

    /// <summary>Dernière estimation du CSV (tests).</summary>
    internal ExportEstimate CurrentCsvEstimate => _estimate;

    /// <summary>Colonnes décrites sous la liste (CSV, ou Excel avec « Données ») : celles du test ou du multi-cibles.</summary>
    public IReadOnlyList<ColumnHelp> Columns { get; }

    private static readonly IReadOnlyList<ColumnHelp> MultiColumns =
    [
        new("horodatage", "heure locale, à la ms"),
        new("decalage_ms", "depuis le démarrage"),
        new("type", "ping · evenement"),
        new("tour", "n° du tour commun"),
        new(ExportNames.TargetColumn, "couloir (Passerelle, Internet…)"),
        new("ip", "adresse sondée"),
        new("rtt_ms", "latence, vide si échec"),
        new("categorie", "bon · moyen · mauvais · perdu"),
        new("statut", "ok · timeout · injoignable…"),
        new("evenement", "libellé, pour type = evenement"),
        new(ExportNames.OriginColumn, "test · poste · coupure"),
    ];

    private static readonly IReadOnlyList<ColumnHelp> TestColumns =
    [
        new("horodatage", "heure locale, à la ms"),
        new("decalage_ms", "depuis le démarrage"),
        new("type", "ping · saut · evenement"),
        new("saut", "n° du saut (vide pour ping)"),
        new("ip", "cible ou équipement"),
        new("nom", "nom DNS inverse"),
        new("sequence", "n° d'envoi (tour pour un saut)"),
        new("statut", "ok · timeout · injoignable · muet…"),
        new("rtt_ms", "latence, vide si échec"),
        new("categorie", "bon · moyen · mauvais · perdu"),
        new("profil", "LAN ou Internet"),
        new("evenement", "libellé, pour type = evenement"),
        new(ExportNames.OriginColumn, "test · chemin · poste · coupure"),
    ];

    partial void OnIsExcelChanged(bool value)
    {
        if (_syncingFormat) return;
        _syncingFormat = true;
        IsCsv = !value;
        _syncingFormat = false;
        Update();
    }

    partial void OnIsCsvChanged(bool value)
    {
        if (_syncingFormat) return;
        _syncingFormat = true;
        IsExcel = !value;
        _syncingFormat = false;
        Update();
    }

    partial void OnIncludePingsChanged(bool value) => Update();
    partial void OnIncludePathChanged(bool value) => Update();
    partial void OnIncludeEventsChanged(bool value) => Update();
    partial void OnIncludeSummaryChanged(bool value) => Update();
    partial void OnIncludeRawDataChanged(bool value) => Update();
    partial void OnIsWholeTestChanged(bool value) => Update();
    partial void OnIsRangeChanged(bool value) => Update();
    partial void OnFromTextChanged(string value) => Update();
    partial void OnToTextChanged(string value) => Update();
    partial void OnIsFrenchChanged(bool value) => Update();
    partial void OnIsInternationalChanged(bool value) => Update();
    partial void OnSplitFilesChanged(bool value) => Update();
    partial void OnIsExportingChanged(bool value) => ExportCommand.NotifyCanExecuteChanged();

    // ── Recalcul en direct ────────────────────────────────────────────────

    private void Update()
    {
        if (!_ready) return;

        PeriodError = null;
        int? from = null, to = null;
        if (IsRange && !TryParsePeriod(out from, out to, out var error))
        {
            PeriodError = error;
        }

        var content = (IncludePings ? ExportContent.Pings : ExportContent.None)
                    | (IncludePath && IsPathAvailable ? ExportContent.Path : ExportContent.None)
                    | (IncludeEvents ? ExportContent.Events : ExportContent.None);
        _options = new ExportOptions
        {
            Format = IsInternational ? CsvFormat.International : CsvFormat.FrenchExcel,
            Content = content,
            IncludeSummary = IsCsv && IncludeSummary,
            FromOffsetMs = from,
            ToOffsetMs = to,
            SplitFiles = IsCsv && SplitFiles,
            FileFormat = FileFormat,
            IncludeRawData = IsExcel && IncludeRawData,
        };

        if (_multiSource is not null)
        {
            UpdateMulti();
            ExportCommand.NotifyCanExecuteChanged();
            return;
        }

        try
        {
            _estimate = _exporter.Estimate(_source, _options);
            if (IsCsv)
            {
                var lines = _exporter.Preview(_source, _options, PreviewRows);
                Preview = BuildPreview(lines, _estimate.TotalRows > PreviewRows, _options.Format);
            }
            else
            {
                _reportEstimate = _report.Estimate(_source, _options);
            }
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : estimation de l'export : {0}", ex);
            _estimate = new ExportEstimate(0, 0, 0, 0, 0, 1);
            _reportEstimate = new ReportEstimate(0, 0, 0, 0, 0, 0);
            Preview = [];
        }

        var hops = _source.Path?.Hops.Count ?? 0;
        PingsCountText = Measures(_estimate.PingRows);
        PathCountText = IsPathAvailable
            ? $"{(hops == 1 ? "1 saut" : $"{hops} sauts")} · {Measures(_estimate.HopRows)} · une ligne par saut et par seconde"
            : "relevé désactivé pour ce lancement (--no-path)";
        EventsCountText = $"pause et reprise, changement d'interface ou de chemin, perte du réseau · {DisplayFormat.Count(_estimate.EventRows)}";

        if (IsCsv) UpdateCsv();
        else UpdateExcel();

        ExportCommand.NotifyCanExecuteChanged();
    }

    private void UpdateCsv()
    {
        ReportSheets = [];
        var single = _options.SplitFiles ? _exporter.Estimate(_source, _options with { SplitFiles = false }) : _estimate;
        ExceedsLimit = single.ExceedsExcelLimit;
        ShowSplitOption = true;
        var splitCount = ExceedsLimit ? _exporter.Estimate(_source, _options with { SplitFiles = true }).FileCount : 1;
        SplitText = $"Découper en {splitCount} fichiers numérotés (_1.csv, _2.csv…)";
        LimitText = "Plus de 1 048 576 lignes : Excel n'affichera pas tout le fichier. Réduisez la période ou découpez en plusieurs fichiers.";

        var name = _exporter.SuggestFileName(_source.Info);
        FileNameText = _estimate.FileCount > 1
            ? $"{System.IO.Path.GetFileNameWithoutExtension(name)}_1.csv … _{_estimate.FileCount}.csv"
            : name;
        EstimateText = _estimate.TotalRows == 0
            ? "Aucune ligne à exporter avec ce contenu et cette période"
            : $"{DisplayFormat.Count(_estimate.TotalRows)} lignes · environ {Size(_estimate.EstimatedBytes)}"
              + (_estimate.FileCount > 1 ? $" · {_estimate.FileCount} fichiers" : "")
              + (IncludeSummary ? " · + résumé .txt du même nom" : "");
    }

    private void UpdateExcel()
    {
        Preview = [];
        var e = _reportEstimate;
        ShowSplitOption = false;
        ExceedsLimit = _options.IncludeRawData && e.DataRows > _report.DataRowLimit;
        LimitText = $"L'onglet « Données » dépasserait la limite d'Excel ({DisplayFormat.Count(_report.DataRowLimit + 1L)} lignes) : "
                    + $"{DisplayFormat.Count(e.DataRows)} lignes. Réduisez la période ou décochez « Données brutes ».";
        RawDataText = _options.IncludeRawData
            ? $"onglet « Données » : {Lines(e.DataRows)}, mêmes colonnes que le CSV · filtre sur « type » et « saut »"
            : "onglet « Données » : une ligne par ping, saut et événement (mêmes colonnes que le CSV)";

        FileNameText = _report.SuggestFileName(_source.Info);
        EstimateText = e.GridRows == 0
            ? "Aucun ping ni événement dans cette période"
            : $"{Lines(e.GridRows)} de grille · {Count(e.EventRows, "événement", "événements")} · {Count(e.HopRows, "saut", "sauts")}"
              + (_options.IncludeRawData ? $" · Données : {Lines(e.DataRows)}" : "")
              + $" · environ {Size(e.EstimatedBytes)}";

        ReportSheets =
        [
            new(XlsxReportExporter.RecapSheet,
                $"en-tête, mesures, indicateur · {Count(e.EventRows, "événement", "événements")} · grille de {Lines(e.GridRows)} (60 pings par ligne)"),
            new(XlsxReportExporter.PathSheet,
                !IsPathAvailable ? "relevé désactivé pour ce lancement (--no-path)"
                : e.HopRows == 0 ? "aucun saut relevé"
                : $"{Count(e.HopRows, "saut", "sauts")} · statistiques, analyse, changements de chemin"),
            new(XlsxReportExporter.NearbySheet, NearbyPlanText()),
            HostLine(_source.Host, _options),
            new(XlsxReportExporter.DataSheet,
                _options.IncludeRawData ? $"{Lines(e.DataRows)} · mêmes colonnes que le CSV" : "non inclus · cocher « Données brutes »",
                _options.IncludeRawData),
        ];
    }

    /// <summary>Lot 32 : multi-cibles — estimation du Core, onglets Récap / Couloirs / Poste / Données, CSV et découpage.</summary>
    private void UpdateMulti()
    {
        var source = _multiSource!;
        try
        {
            _reportEstimate = _multiReport!.Estimate(source, _options);
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : estimation de l'export multi-cibles : {0}", ex);
            _reportEstimate = new ReportEstimate(0, 0, 0, 0, 0, 0);
        }

        Preview = [];
        var e = _reportEstimate;
        var limit = _multiReport!.DataRowLimit;
        FileNameText = _multiReport.SuggestFileName(source.Info, FileFormat);
        var lanes = source.Snapshot.Lanes.Count;
        var lanesText = lanes == 1 ? "1 cible" : $"{lanes} cibles";
        if (IsCsv)
        {
            ShowSplitOption = true;
            var single = _options.SplitFiles ? SafeMultiEstimate(_options with { SplitFiles = false }) : e;
            ExceedsLimit = single.DataRows > limit;
            var files = ExceedsLimit ? Math.Max(2, SafeMultiEstimate(_options with { SplitFiles = true }).TotalRows - single.DataRows) : 1;
            SplitText = $"Découper en {files} fichiers numérotés (_1.csv, _2.csv…)";
            LimitText = "Plus de 1 048 576 lignes : Excel n'affichera pas tout le fichier. Réduisez la période ou découpez en plusieurs fichiers.";
            var fileCount = _options.SplitFiles && ExceedsLimit ? files : 1;
            if (fileCount > 1) FileNameText = $"{System.IO.Path.GetFileNameWithoutExtension(FileNameText)}_1.csv … _{fileCount}.csv";
            EstimateText = e.DataRows == 0
                ? "Aucun tour ni événement dans cette période"
                : $"{Lines(e.DataRows)} · {lanesText} · environ {Size(e.EstimatedBytes)}" + (fileCount > 1 ? $" · {fileCount} fichiers" : "");
            ReportSheets =
            [
                new("Fichier CSV", e.DataRows == 0 ? "aucune ligne"
                    : $"{Lines(e.DataRows)} · une ligne par tour et par cible ({lanesText}), puis les événements · "
                      + (IsInternational ? "séparateur « , », dates ISO 8601" : "séparateur « ; », dates jj/mm/aaaa")),
            ];
            return;
        }

        ShowSplitOption = false;
        ExceedsLimit = _options.IncludeRawData && e.DataRows > limit;
        LimitText = $"L'onglet « Données » dépasserait la limite d'Excel ({DisplayFormat.Count(limit + 1L)} lignes) : "
                    + $"{DisplayFormat.Count(e.DataRows)} lignes. Réduisez la période ou décochez « Données brutes ».";
        RawDataText = _options.IncludeRawData
            ? $"onglet « Données » : {Lines(e.DataRows)}, une ligne par tour et par cible · mêmes colonnes que le CSV"
            : "onglet « Données » : une ligne par tour et par cible, puis les événements (mêmes colonnes que le CSV)";
        EstimateText = e.GridRows == 0 && e.EventRows == 0
            ? "Aucun tour ni événement dans cette période"
            : $"{Lines(e.GridRows)} de couloirs · {lanesText} · {Count(e.EventRows, "événement", "événements")}"
              + (_options.IncludeRawData ? $" · Données : {Lines(e.DataRows)}" : "")
              + $" · environ {Size(e.EstimatedBytes)}";
        var blocks = source.Rounds <= 0 ? 0 : (source.Rounds + XlsxMultiReportExporter.BlockRounds - 1) / XlsxMultiReportExporter.BlockRounds;
        ReportSheets =
        [
            new(XlsxMultiReportExporter.RecapSheet,
                $"diagnostic, verdict et chaîne · tableau des {lanesText} · {Count(e.EventRows, "événement", "événements")}"),
            new(XlsxMultiReportExporter.LanesSheet,
                e.GridRows == 0 ? "aucun tour"
                : $"{Lines(e.GridRows)} · blocs de {XlsxMultiReportExporter.BlockRounds} tours ({(blocks == 1 ? "1 bloc" : $"{DisplayFormat.Count(blocks)} blocs")} sur tout le diagnostic), une ligne par cible"),
            HostLine(source.Host, _options),
            new(XlsxMultiReportExporter.DataSheet,
                _options.IncludeRawData ? $"{Lines(e.DataRows)} · mêmes colonnes que le CSV" : "non inclus · cocher « Données brutes »",
                _options.IncludeRawData),
        ];
    }

    private ReportEstimate SafeMultiEstimate(ExportOptions options)
    {
        try { return _multiReport!.Estimate(_multiSource!, options); }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : estimation de l'export multi-cibles : {0}", ex);
            return new ReportEstimate(0, 0, 0, 0, 0, 0);
        }
    }

    /// <summary>Ligne « Poste » de la liste des onglets (lot 32) : relevé, « --no-host » ou « non fourni ».</summary>
    internal static ReportSheetLine HostLine(HostExportSnapshot? host, ExportOptions options)
    {
        if (host is null) return new(ExportNames.HostSheet, "non fourni : relevé du poste indisponible pour cet onglet", false);
        if (host.Disabled) return new(ExportNames.HostSheet, "relevé du poste désactivé (--no-host) : écrit en clair dans l'onglet");
        if (!options.IncludeHost) return new(ExportNames.HostSheet, "non inclus", false);
        var events = host.Events.Count;
        var cause = host.Correlation?.ProbableCause is not null ? " · cause probable" : "";
        return new(ExportNames.HostSheet,
            $"état au début et à l'export, compteurs de la carte · {Count(events, "événement", "événements")}{cause} · corrélation avec les pertes");
    }

    /// <summary>« cibles relevées à 08:20:11 (pendant le test) · Wi-Fi analysé au moment de l'export ».</summary>
    private string NearbyPlanText()
    {
        if (_nearby is null) return "relevé non fourni avec cet export";
        var targets = _nearby.ReusableTargets(_source);
        var wifi = _nearby.ReusableWifi(_source);
        var t = targets is null ? "cibles relevées au moment de l'export" : $"cibles relevées à {LocalClock(targets.CapturedAt)} (pendant le test)";
        var w = wifi is null ? "Wi-Fi analysé au moment de l'export" : $"Wi-Fi analysé à {LocalClock(wifi.CapturedAt)} (pendant le test)";
        var wait = targets is null || wifi is null ? " · quelques secondes au plus" : "";
        return $"{t} · {w}{wait}";
    }

    private static string LocalClock(DateTimeOffset at) => at.ToLocalTime().ToString("HH:mm:ss", DisplayFormat.Culture);

    private static IReadOnlyList<PreviewLine> BuildPreview(IReadOnlyList<string> lines, bool more, CsvFormat format)
    {
        var sep = format == CsvFormat.FrenchExcel ? ';' : ',';
        var result = new List<PreviewLine>(lines.Count + 1);
        for (var i = 0; i < lines.Count; i++)
        {
            if (i == 0)
            {
                result.Add(new PreviewLine(lines[i], IsHeader: true));
                continue;
            }

            var cols = lines[i].Split(sep);   // aperçu seulement : un champ entre guillemets peut décaler, sans gravité
            var type = cols.Length > 2 ? cols[2] : "";
            var status = cols.Length > 7 ? cols[7] : "";
            result.Add(new PreviewLine(lines[i],
                IsEvent: type == "evenement",
                IsLoss: type != "evenement" && status is not ("ok" or "muet" or ""),
                IsMuted: status == "muet"));
        }

        if (more) result.Add(new PreviewLine("…", IsMuted: true));
        return result;
    }

    /// <summary>Plage horaire « HH:mm:ss » (fin incluse à la seconde), bornée au test.</summary>
    private bool TryParsePeriod(out int? from, out int? to, out string? error)
    {
        from = to = null;
        error = null;
        if (!TryParseClock(FromText, out var a) || !TryParseClock(ToText, out var b))
        {
            error = "Heures au format HH:mm:ss";
            return false;
        }

        // Heures saisies à la seconde : comparées à la seconde du démarrage (sinon « 08:15:32 » tombe avant 08:15:32,480
        // et désignerait le lendemain), puis ramenées au décalage réel en retirant la fraction de seconde du démarrage.
        var day = (long)TimeSpan.FromDays(1).TotalMilliseconds;
        var startSecond = TimeSpan.FromSeconds(Math.Floor(_startClock.TotalSeconds));
        var fraction = (long)(_startClock - startSecond).TotalMilliseconds;
        var f = Mod((long)(a - startSecond).TotalMilliseconds, day);
        var t = Mod((long)(b - startSecond).TotalMilliseconds, day);
        if (t < f) t += day;
        f -= fraction;
        t -= fraction;
        t += 1000;   // « à 14:16:02 » inclut cette seconde

        var end = (long)Math.Max(CapturedOffsetMs, 0);
        f = Math.Clamp(f, 0, end);
        t = Math.Clamp(t, 0, end + 1000);
        if (t <= f)
        {
            error = "Période vide";
            return false;
        }

        from = (int)f;
        to = (int)Math.Min(t, int.MaxValue);
        return true;
    }

    private static long Mod(long value, long m) => ((value % m) + m) % m;

    private static bool TryParseClock(string? text, out TimeSpan value) =>
        TimeSpan.TryParseExact(text?.Trim(), [@"hh\:mm\:ss", @"h\:mm\:ss", @"hh\:mm", @"h\:mm"], CultureInfo.InvariantCulture, out value)
        && value < TimeSpan.FromDays(1);

    private string Clock(int offsetMs) =>
        Info.StartedAt.ToLocalTime().AddMilliseconds(offsetMs).ToString("HH:mm:ss", DisplayFormat.Culture);

    private static string Measures(long n) => n == 1 ? "1 mesure" : $"{DisplayFormat.Count(n)} mesures";

    private static string Lines(long n) => n == 1 ? "1 ligne" : $"{DisplayFormat.Count(n)} lignes";

    private static string Count(long n, string one, string many) => n == 1 ? $"1 {one}" : $"{DisplayFormat.Count(n)} {many}";

    internal static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} o",
        < 1024 * 1024 => $"{Math.Max(1, bytes / 1024)} ko",
        < 1024L * 1024 * 1024 => (bytes / (1024.0 * 1024)).ToString("0.0", DisplayFormat.Culture) + " Mo",
        _ => (bytes / (1024.0 * 1024 * 1024)).ToString("0.00", DisplayFormat.Culture) + " Go",
    };

    // ── Commandes ────────────────────────────────────────────────────────

    private bool CanExport()
    {
        if (IsExporting || PeriodError is not null) return false;
        if (IsMulti)
        {
            return IsExcel
                ? (_reportEstimate.GridRows > 0 || _reportEstimate.EventRows > 0) && !ExceedsLimit
                : _reportEstimate.DataRows > 0;
        }

        return IsExcel ? _reportEstimate.GridRows > 0 && !ExceedsLimit : _estimate.TotalRows > 0;
    }

    [RelayCommand(CanExecute = nameof(CanExport))]
    private async Task ExportAsync()
    {
        if (PickPathAsync is null) return;
        if (IsMulti)
        {
            await ExportMultiAsync();
            return;
        }

        var format = FileFormat;
        var options = _options;
        ExportMessage = null;

        // Rapport Excel : le relevé « Réseaux à proximité » part dès le clic, pendant que la boîte d'enregistrement est ouverte.
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        Task<NearbyCaptureResult>? nearbyTask = null;
        if (format == ExportFileFormat.Excel && _nearby is not null)
        {
            try { nearbyTask = _nearby.CaptureAsync(_source, token); }
            catch (Exception ex) { Trace.TraceError("PacketWatch UI : relevé « Réseaux à proximité » : {0}", ex); }
        }

        string? path;
        try
        {
            path = await PickPathAsync(SuggestedName(format), format);
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : boîte d'enregistrement : {0}", ex);
            EndAttempt(nearbyTask);
            CloseRequested?.Invoke(this, new ExportResult(ExportError.Unexpected, [], 0, ex.ToString()));
            return;
        }

        if (string.IsNullOrWhiteSpace(path) || token.IsCancellationRequested)   // boîte annulée : la fenêtre reste ouverte
        {
            EndAttempt(nearbyTask);
            return;
        }

        // Instantané à l'instant de l'export (§V2.3.3) : fichier et résumé décrivent le même état.
        var source = _source;
        try { source = _recapture?.Invoke() ?? _source; }
        catch (Exception ex) { Trace.TraceError("PacketWatch UI : instantané de l'export : {0}", ex); }

        string? summary = null;
        if (format == ExportFileFormat.Csv && options.IncludeSummary)
        {
            try { summary = _buildSummary(source); }
            catch (Exception ex) { Trace.TraceError("PacketWatch UI : résumé de l'export : {0}", ex); }
        }

        IsExporting = true;
        var watch = Stopwatch.StartNew();
        var progress = new Progress<ExportProgress>(p =>
        {
            if (p.TotalRows <= 0 || !IsExporting) return;
            var percent = Math.Min(100, p.RowsWritten * 100 / p.TotalRows);
            IsProgressIndeterminate = false;
            ProgressValue = percent;
            ProgressText = $"Export en cours… {percent} %";
        });

        ExportResult result;
        NearbyCaptureResult? nearby = null;
        try
        {
            if (nearbyTask is not null)
            {
                IsProgressIndeterminate = true;
                ProgressText = "Relevé des réseaux à proximité…";
                nearby = await nearbyTask;
                source = source with { Nearby = nearby.Snapshot };
            }

            IsProgressIndeterminate = false;
            ProgressValue = 0;
            ProgressText = "Export en cours…";
            result = format == ExportFileFormat.Excel
                ? await _report.ExportAsync(source, options, path, progress, token)
                : await _exporter.ExportAsync(source, options, path, summary, progress, token);
        }
        catch (OperationCanceledException)
        {
            result = new ExportResult(ExportError.Cancelled, [], 0);
        }
        catch (Exception ex)   // ExportAsync ne lève pas : filet de sécurité
        {
            result = new ExportResult(ExportError.Unexpected, [], 0, ex.ToString());
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            IsExporting = false;
        }

        Log(format, options, source, nearby, result, watch.ElapsedMilliseconds);

        if (result.Error == ExportError.TooManyRows)
        {
            // Le test a continué depuis l'ouverture : l'onglet « Données » dépasse maintenant la limite. La fenêtre reste ouverte,
            // avec le bandeau et la même proposition (réduire la période ou décocher « Données brutes »).
            _source = source with { Nearby = null };
            Update();
            ExportMessage = "Export non effectué : le test a continué et l'onglet « Données » dépasse maintenant la limite d'Excel.";
            return;
        }

        CloseRequested?.Invoke(this, result.Error == ExportError.Cancelled ? null : result);
    }

    private string SuggestedName(ExportFileFormat format) =>
        format == ExportFileFormat.Excel ? _report.SuggestFileName(_source.Info) : _exporter.SuggestFileName(_source.Info);

    /// <summary>Lot 32 : export d'un multi-cibles (même déroulé que le test, sans « Réseaux à proximité » ni résumé).</summary>
    private async Task ExportMultiAsync()
    {
        var format = FileFormat;
        var options = _options;
        ExportMessage = null;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        string? path;
        try
        {
            path = await PickPathAsync!(_multiReport!.SuggestFileName(_multiSource!.Info, format), format);
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : boîte d'enregistrement : {0}", ex);
            EndAttempt(null);
            CloseRequested?.Invoke(this, new ExportResult(ExportError.Unexpected, [], 0, ex.ToString()));
            return;
        }

        if (string.IsNullOrWhiteSpace(path) || token.IsCancellationRequested)
        {
            EndAttempt(null);
            return;
        }

        var source = _multiSource!;
        try { source = _multiRecapture?.Invoke() ?? source; }
        catch (Exception ex) { Trace.TraceError("PacketWatch UI : instantané de l'export multi-cibles : {0}", ex); }

        IsExporting = true;
        var watch = Stopwatch.StartNew();
        var progress = new Progress<ExportProgress>(p =>
        {
            if (p.TotalRows <= 0 || !IsExporting) return;
            var percent = Math.Min(100, p.RowsWritten * 100 / p.TotalRows);
            IsProgressIndeterminate = false;
            ProgressValue = percent;
            ProgressText = $"Export en cours… {percent} %";
        });

        ExportResult result;
        try
        {
            IsProgressIndeterminate = false;
            ProgressValue = 0;
            ProgressText = "Export en cours…";
            result = await _multiReport.ExportAsync(source, options, path, progress, token);
        }
        catch (OperationCanceledException)
        {
            result = new ExportResult(ExportError.Cancelled, [], 0);
        }
        catch (Exception ex)
        {
            result = new ExportResult(ExportError.Unexpected, [], 0, ex.ToString());
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            IsExporting = false;
        }

        LogMulti(format, options, source, result, watch.ElapsedMilliseconds);

        if (result.Error == ExportError.TooManyRows)
        {
            // Le diagnostic a continué depuis l'ouverture : la fenêtre reste ouverte avec le bandeau recalculé.
            _multiSource = source;
            Update();
            ExportMessage = "Export non effectué : le diagnostic a continué et l'onglet « Données » dépasse maintenant la limite d'Excel.";
            return;
        }

        CloseRequested?.Invoke(this, result.Error == ExportError.Cancelled ? null : result);
    }

    /// <summary>Journal d'un export multi-cibles : format, onglets, cibles, lignes, taille, durée, résultat.</summary>
    private static void LogMulti(ExportFileFormat format, ExportOptions options, MultiExportSource source, ExportResult result, long elapsedMs)
    {
        try
        {
            var what = format == ExportFileFormat.Excel
                ? $"multi-cibles Excel · onglets {XlsxMultiReportExporter.RecapSheet}, {XlsxMultiReportExporter.LanesSheet}"
                  + (source.Host is not null ? $", {XlsxMultiReportExporter.HostSheet}" : "")
                  + (options.IncludeRawData ? $", {XlsxMultiReportExporter.DataSheet}" : "")
                : $"multi-cibles CSV {(options.Format == CsvFormat.International ? "international" : "français")}"
                  + (options.SplitFiles ? " (découpage)" : "");
            Trace.TraceInformation("PacketWatch : export {0} · {1} cibles · {2} tours · {3} · {4} lignes · {5} · {6} ms · {7}",
                what, source.Snapshot.Lanes.Count, source.Rounds,
                options.FromOffsetMs is null && options.ToOffsetMs is null ? "tout le diagnostic" : "période partielle",
                result.RowsWritten, result.Success ? Size(FilesSize(result.Files)) : "aucun fichier", elapsedMs, Outcome(result));
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : journal de l'export : {0}", ex);
        }
    }

    internal static long FilesSize(IEnumerable<string> files)
    {
        long bytes = 0;
        foreach (var f in files)
        {
            try { bytes += new FileInfo(f).Length; } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        return bytes;
    }

    internal static string Outcome(ExportResult result) => result.Error switch
    {
        ExportError.None => $"réussi ({result.Files.Count} fichier{(result.Files.Count > 1 ? "s" : "")})",
        ExportError.Cancelled => "annulé",
        _ => $"échec : {result.Error}",
    };

    /// <summary>Tentative abandonnée avant l'écriture (boîte annulée) : relevé en cours annulé.</summary>
    private void EndAttempt(Task<NearbyCaptureResult>? nearbyTask)
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        nearbyTask?.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
    }

    /// <summary>Journal : une ligne par export (format, onglets ou contenu, lignes, taille, durée, résultat).</summary>
    private static void Log(ExportFileFormat format, ExportOptions options, ExportSource source, NearbyCaptureResult? nearby,
                            ExportResult result, long elapsedMs)
    {
        try
        {
            string what;
            if (format == ExportFileFormat.Excel)
            {
                var sheets = new List<string> { XlsxReportExporter.RecapSheet, XlsxReportExporter.PathSheet, XlsxReportExporter.NearbySheet };
                if (options.IncludeRawData) sheets.Add(XlsxReportExporter.DataSheet);
                what = $"Excel · onglets {string.Join(", ", sheets)} · proximité ({nearby?.Describe() ?? "non fourni"})";
            }
            else
            {
                var parts = new List<string>(3);
                if (options.Content.HasFlag(ExportContent.Pings)) parts.Add("pings");
                if (options.Content.HasFlag(ExportContent.Path) && source.Path is not null) parts.Add("chemin");
                if (options.Content.HasFlag(ExportContent.Events)) parts.Add("événements");
                what = $"CSV {(options.Format == CsvFormat.International ? "international" : "français")} · {string.Join(", ", parts)}"
                       + (options.IncludeSummary ? " + résumé .txt" : "");
            }

            long bytes = 0;
            foreach (var f in result.Files)
            {
                try { bytes += new FileInfo(f).Length; } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }

            var period = options.FromOffsetMs is null && options.ToOffsetMs is null ? "tout le test" : "période partielle";
            var outcome = result.Error switch
            {
                ExportError.None => $"réussi ({result.Files.Count} fichier{(result.Files.Count > 1 ? "s" : "")})",
                ExportError.Cancelled => "annulé",
                _ => $"échec : {result.Error}",
            };
            Trace.TraceInformation("PacketWatch : export {0} · {1} · {2} lignes · {3} · {4} ms · {5}",
                what, period, result.RowsWritten, result.Success ? Size(bytes) : "aucun fichier", elapsedMs, outcome);
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : journal de l'export : {0}", ex);
        }
    }

    /// <summary>« Annuler » : interrompt l'export en cours (temporaires supprimés), sinon ferme la fenêtre.</summary>
    [RelayCommand]
    private void Cancel()
    {
        if (IsExporting)
        {
            _cts?.Cancel();
            ProgressText = "Annulation…";
            return;
        }

        CloseRequested?.Invoke(this, null);
    }

    /// <summary>Fermeture par la croix : vrai si un export est en cours (il est annulé, la fenêtre se fermera ensuite).</summary>
    public bool CancelIfExporting()
    {
        if (!IsExporting) return false;
        _cts?.Cancel();
        ProgressText = "Annulation…";
        return true;
    }

    /// <summary>Fenêtre fermée : tout relevé ou export encore en cours est annulé.</summary>
    public void Abandon()
    {
        try { _cts?.Cancel(); }
        catch (ObjectDisposedException) { }
    }
}

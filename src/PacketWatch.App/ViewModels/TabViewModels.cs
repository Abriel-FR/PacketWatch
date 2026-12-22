using CommunityToolkit.Mvvm.ComponentModel;
using PacketWatch.App.Controls;
using PacketWatch.App.Settings;
using PacketWatch.Core.Export;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Service;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.App.ViewModels;

/// <summary>
/// Lot 26 (plan V3 §A1) : un onglet de la fenêtre principale. Ordre fixe : « Réseaux à proximité » (toujours premier,
/// non fermable), puis un onglet par test ; le bouton « + » suit la liste.
/// </summary>
public abstract partial class TabViewModel : ObservableObject
{
    /// <summary>Titre de l'onglet (« 8.8.8.8 · Ethernet »).</summary>
    [ObservableProperty] public partial string Title { get; protected set; } = "";

    /// <summary>Survol de l'onglet : titre complet et état.</summary>
    [ObservableProperty] public partial string? TabTooltip { get; protected set; }

    /// <summary>Onglet affiché (soulignement bleu).</summary>
    [ObservableProperty] public partial bool IsSelected { get; internal set; }

    /// <summary>Pastille d'état visible (test démarré) ; couleur = <see cref="Stability"/>.</summary>
    [ObservableProperty] public partial bool HasState { get; protected set; }

    /// <summary>Indicateur de stabilité (§6.5) : couleur de la pastille et du voyant de la barre d'état.</summary>
    [ObservableProperty] public partial StabilityState Stability { get; protected set; }

    /// <summary>
    /// Lot 30 : valeur de la pastille (<see cref="StabilityState"/> d'un test, <c>LocalizationZone</c> d'un multi-cibles),
    /// convertie en couleur par <c>StabilityBrushConverter</c>. Suit <see cref="Stability"/> par défaut.
    /// </summary>
    [ObservableProperty] public partial object? Dot { get; protected set; } = StabilityState.Unknown;

    partial void OnStabilityChanged(StabilityState value) => OnStabilityDot(value);

    /// <summary>Pastille d'un test = indicateur ; un multi-cibles garde la couleur de son verdict.</summary>
    protected virtual void OnStabilityDot(StabilityState value) => Dot = value;

    /// <summary>Croix de fermeture.</summary>
    public abstract bool IsClosable { get; }

    /// <summary>Icône Wi-Fi de l'onglet « Réseaux à proximité ».</summary>
    public virtual bool IsNearby => false;

    /// <summary>Lot 30 : icône « couloirs » de l'onglet multi-cibles.</summary>
    public virtual bool IsMulti => false;
}

/// <summary>Onglet « Réseaux à proximité » (§V2.4) : premier onglet, ouvert au lancement, jamais fermé.</summary>
public sealed class NearbyTabViewModel : TabViewModel
{
    public static string NearbyTitle => Lang.T("Réseaux à proximité", "Nearby networks");

    public NearbyTabViewModel(NearbyViewModel nearby)
    {
        Nearby = nearby;
        Title = NearbyTitle;
        TabTooltip = Lang.T("Cibles du réseau local et réseaux Wi-Fi à proximité",
            "Local network targets and nearby Wi-Fi networks");
    }

    public NearbyViewModel Nearby { get; }

    public override bool IsClosable => false;

    public override bool IsNearby => true;
}

/// <summary>
/// Réglages communs à tous les onglets de test (lot 26) : options de la ligne de commande (§6.4) appliquées à chaque onglet,
/// format de la fenêtre d'export, état « masqué » et largeur du panneau « Chemin réseau ». Sprint 2 : les choix de
/// l'utilisateur sont repris au lancement suivant (<see cref="Restore"/>, <see cref="Snapshot"/>) ; les options de la ligne de
/// commande ne valent que pour le lancement.
/// </summary>
public sealed partial class TestTabShared : ObservableObject
{
    private int _chosenIntervalMs = ProbeOptions.DefaultIntervalMs;   // sans --interval : seule valeur enregistrée

    /// <summary>Intervalle proposé à l'ouverture d'un onglet (<c>--interval</c>, sinon dernier choix, 200 ms au départ).</summary>
    public int IntervalMs { get; internal set; } = ProbeOptions.DefaultIntervalMs;

    /// <summary>Intervalle d'un test démarré : un autre choix que la valeur proposée devient la nouvelle proposition.</summary>
    internal void NoteInterval(int intervalMs)
    {
        if (intervalMs == IntervalMs) return;
        IntervalMs = _chosenIntervalMs = intervalMs;
    }

    /// <summary>Langue enregistrée ; diffère de <see cref="Lang.Current"/> tant qu'un changement attend le prochain lancement.</summary>
    public UiLanguage Language { get; internal set; } = Lang.Current;

    /// <summary>Applique les réglages enregistrés (avant la ligne de commande).</summary>
    internal void Restore(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        IntervalMs = _chosenIntervalMs = settings.IntervalMs;
        Language = settings.Language;
        ExportFormat = settings.ExportFormat;
        PathPanelWidth = settings.PanelWidth;
        PathVisibility.IsHidden = settings.PanelHidden;
        PanelSegment = settings.PanelSegment;
    }

    /// <summary>Réglages à enregistrer ; ce qui ne dépend pas des onglets (fenêtre) est repris de <paramref name="settings"/>.</summary>
    internal AppSettings Snapshot(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings with
        {
            IntervalMs = _chosenIntervalMs,
            Language = Language,
            ExportFormat = ExportFormat,
            PanelWidth = PathPanelWidth,
            PanelHidden = PathVisibility.IsHidden,
            PanelSegment = PanelSegment,
        };
    }

    /// <summary><c>--timeout</c>.</summary>
    public int TimeoutMs { get; internal set; } = ProbeOptions.DefaultTimeoutMs;

    /// <summary><c>-4</c> / <c>-6</c>.</summary>
    public AddressFamilyPreference Family { get; internal set; } = AddressFamilyPreference.Any;

    /// <summary>Faux avec <c>--no-path</c> (§V2.6).</summary>
    public bool PathEnabled { get; internal set; } = true;

    /// <summary><c>--ping-dotnet</c> (option cachée, lot 25) : appliquée par la fabrique, rappelée dans l'infobulle.</summary>
    public bool PingDotNet { get; internal set; }

    /// <summary>Relevé du poste (lot 27) ; <c>false</c> pour <c>--no-host</c>, appliqué à tous les onglets.</summary>
    public bool HostEnabled { get; internal set; } = true;

    /// <summary>Format proposé à la prochaine ouverture de la fenêtre d'export (dernier choix, tous onglets confondus).</summary>
    public ExportFileFormat ExportFormat { get; set; } = ExportFileFormat.Excel;

    /// <summary>« Masquer / Afficher » du panneau « Chemin réseau », commun à tous les onglets.</summary>
    public PathVisibility PathVisibility { get; } = new();

    /// <summary>Largeur choisie au séparateur grille / chemin (lot 19), commune à tous les onglets ; 600 px au lancement.</summary>
    [ObservableProperty] public partial double PathPanelWidth { get; set; } = PathPanelLayout.DefaultPanelWidth;

    /// <summary>Lot 28 : segment affiché dans le panneau de droite (« Chemin réseau » ou « Poste »), commun à tous les onglets.</summary>
    [ObservableProperty] public partial SidePanelSegment PanelSegment { get; set; } = SidePanelSegment.Path;

    /// <summary>
    /// Lot 28 : période de rafraîchissement du segment « Poste » (état, compteurs, corrélation) ; 1 s.
    /// <see cref="Timeout.InfiniteTimeSpan"/> : pas de minuterie (tests : rafraîchissement explicite).
    /// </summary>
    internal TimeSpan HostRefreshInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Lot 28 : plateforme du segment « Poste » (Linux : DHCP et Wi-Fi absents) ; modifiable par les tests.</summary>
    internal bool IsWindows { get; set; } = OperatingSystem.IsWindows();
}

/// <summary>Services partagés par les onglets de test (fournis par <see cref="MainWindowViewModel"/>).</summary>
internal sealed record TestTabServices(
    IMonitoringSessionFactory Factory,
    Action<Action> PostToUi,
    Func<ExportViewModel, Task<ExportResult?>>? ShowExport,
    CsvExporter Exporter,
    XlsxReportExporter Report,
    NearbyExportCapture NearbyCapture,
    IInterfaceCatalog Interfaces,
    TestTabShared Shared,
    IReadOnlyList<IntervalOption> Intervals,
    IServiceTester ServiceTester);

/// <summary>Lot 30 : services partagés par les onglets multi-cibles (fournis par <see cref="MainWindowViewModel"/>).</summary>
/// <param name="Factory">Fabrique des multi-cibles du Core.</param>
/// <param name="PostToUi">Planifie une action sur le thread UI.</param>
/// <param name="Interfaces">Cartes de la liste « Interface ».</param>
/// <param name="Shared">Réglages communs (ligne de commande).</param>
/// <param name="Intervals">Valeurs de la liste « Intervalle ».</param>
/// <param name="OpenTest">« Ouvrir la destination dans un onglet de test » : destination, carte (bascule si déjà ouvert).</param>
/// <param name="ShowExport">Lot 32 : fenêtre d'export en modal (même fenêtre que le test) ; <c>null</c> : export indisponible.</param>
/// <param name="Report">Lot 32 : rapport multi-cibles du Core ; <c>null</c> → <c>new XlsxMultiReportExporter()</c>.</param>
internal sealed record MultiTabServices(
    PacketWatch.Core.Multi.IMultiTargetSessionFactory Factory,
    Action<Action> PostToUi,
    IInterfaceCatalog Interfaces,
    TestTabShared Shared,
    IReadOnlyList<IntervalOption> Intervals,
    Func<string, SourceInterface?, Task> OpenTest,
    Func<ExportViewModel, Task<ExportResult?>>? ShowExport = null,
    XlsxMultiReportExporter? Report = null)
{
    /// <summary>Rapport multi-cibles utilisé (fourni, sinon un rapport par défaut partagé).</summary>
    public XlsxMultiReportExporter MultiReport { get; } = Report ?? new XlsxMultiReportExporter();
}

/// <summary>Entrée de la liste « Interface » : automatique (route) ou carte imposée.</summary>
/// <param name="Card">Carte ; <c>null</c> = automatique.</param>
/// <param name="Label">« Automatique (route) », « Ethernet (index 13, 192.168.1.50) · Ethernet ».</param>
/// <param name="Tooltip">Description matérielle de la carte.</param>
public sealed record InterfaceChoice(SourceInterface? Card, string Label, string? Tooltip)
{
    public static string AutomaticLabel => Lang.T("Automatique (route)", "Automatic (route)");

    public static InterfaceChoice Automatic =>
        new(null, AutomaticLabel, Lang.T("La carte est choisie par la table de routage (comme le ping de Windows).",
            "The card is chosen by the routing table (like the Windows ping)."));

    public bool IsAutomatic => Card is null;

    /// <summary>Libellé de la liste : <see cref="InterfaceCatalog.Describe"/> + type de carte.</summary>
    public static InterfaceChoice For(SourceInterface card, bool missing = false) =>
        new(card,
            $"{InterfaceCatalog.Describe(card)} · {KindLabel(card.Kind)}" + (missing ? Lang.T(" — absente", " — missing") : ""),
            string.IsNullOrWhiteSpace(card.Description) ? null : card.Description);

    public static string KindLabel(InterfaceKind kind) => kind switch
    {
        InterfaceKind.Ethernet => "Ethernet",
        InterfaceKind.WiFi => "Wi-Fi",
        InterfaceKind.Vpn => "VPN",
        InterfaceKind.Virtual => Lang.T("virtuelle", "virtual"),
        InterfaceKind.Loopback => Lang.T("boucle locale", "loopback"),
        InterfaceKind.Other => Lang.T("autre", "other"),
        _ => Lang.T("type inconnu", "unknown type"),
    };

    public override string ToString() => Label;
}

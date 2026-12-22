using System.Text.Json;
using System.Text.Json.Serialization;
using PacketWatch.App.Controls;
using PacketWatch.App.ViewModels;
using PacketWatch.Core.Export;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Probing;

namespace PacketWatch.App.Settings;

/// <summary>
/// Réglages d'affichage conservés d'un lancement à l'autre (<see cref="SettingsStore"/>). Aucune donnée de test :
/// ni destination, ni adresse, ni nom de réseau. Une propriété absente du fichier garde sa valeur par défaut.
/// <c>set</c> et non <c>init</c> : le générateur JSON remettrait à zéro les propriétés <c>init</c> absentes du fichier.
/// </summary>
public sealed record AppSettings
{
    public const double DefaultWindowWidth = 1380;
    public const double DefaultWindowHeight = 700;
    public const double MinWindowWidth = 720;
    public const double MinWindowHeight = 480;

    /// <summary>Taille (fenêtre ou panneau) la plus grande admise à la lecture.</summary>
    private const double MaxSize = 10000;

    /// <summary>Langue de l'interface (bouton « ENG / FR ») : anglais au premier lancement.</summary>
    public UiLanguage Language { get; set; } = UiLanguage.English;

    /// <summary>Dernier intervalle choisi dans un onglet.</summary>
    public int IntervalMs { get; set; } = ProbeOptions.DefaultIntervalMs;

    /// <summary>Dernier format choisi dans la fenêtre d'export.</summary>
    public ExportFileFormat ExportFormat { get; set; } = ExportFileFormat.Excel;

    /// <summary>Largeur du panneau de droite.</summary>
    public double PanelWidth { get; set; } = PathPanelLayout.DefaultPanelWidth;

    /// <summary>Panneau de droite masqué.</summary>
    public bool PanelHidden { get; set; }

    /// <summary>Segment affiché dans le panneau de droite.</summary>
    public SidePanelSegment PanelSegment { get; set; } = SidePanelSegment.Path;

    /// <summary>Taille de la fenêtre hors agrandissement.</summary>
    public double WindowWidth { get; set; } = DefaultWindowWidth;

    public double WindowHeight { get; set; } = DefaultWindowHeight;

    public bool WindowMaximized { get; set; }

    /// <summary>Copie dont les valeurs hors limites (fichier modifié à la main) sont remplacées par les valeurs par défaut.</summary>
    public AppSettings Sanitized()
    {
        var d = new AppSettings();
        return this with
        {
            Language = Enum.IsDefined(Language) ? Language : d.Language,
            IntervalMs = ProbeOptions.AllowedIntervalsMs.Contains(IntervalMs) ? IntervalMs : d.IntervalMs,
            ExportFormat = Enum.IsDefined(ExportFormat) ? ExportFormat : d.ExportFormat,
            PanelWidth = PanelWidth is > 0 and <= MaxSize ? PanelWidth : d.PanelWidth,
            PanelSegment = Enum.IsDefined(PanelSegment) ? PanelSegment : d.PanelSegment,
            WindowWidth = WindowWidth is >= MinWindowWidth and <= MaxSize ? WindowWidth : d.WindowWidth,
            WindowHeight = WindowHeight is >= MinWindowHeight and <= MaxSize ? WindowHeight : d.WindowHeight,
        };
    }
}

/// <summary>Lecture et écriture JSON sans réflexion.</summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    UseStringEnumConverter = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class AppSettingsJsonContext : JsonSerializerContext;

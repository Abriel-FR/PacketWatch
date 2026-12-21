using Avalonia.Controls;
using Avalonia.Platform.Storage;
using PacketWatch.App.ViewModels;
using PacketWatch.Core.Export;

namespace PacketWatch.App.Views;

/// <summary>Fenêtre modale d'export (§V2.3.2). Résultat de <c>ShowDialog</c> : l'issue de l'export, <c>null</c> si annulé.</summary>
public sealed partial class ExportWindow : Window
{
    private ExportViewModel? _vm;

    public ExportWindow()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null) _vm.CloseRequested -= OnCloseRequested;
        _vm = DataContext as ExportViewModel;
        if (_vm is null) return;
        _vm.CloseRequested += OnCloseRequested;
        _vm.PickPathAsync = PickPathAsync;
    }

    private void OnCloseRequested(object? sender, ExportResult? result) => Close(result);

    /// <summary>Boîte native d'enregistrement (§V2.3.3) : extension et filtre selon le format choisi (lot 22).</summary>
    private async Task<string?> PickPathAsync(string suggestedName, ExportFileFormat format)
    {
        var excel = format == ExportFileFormat.Excel;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = _vm?.IsMulti == true
                ? (excel ? "Exporter le rapport Excel du multi-cibles" : "Exporter les données du multi-cibles (CSV)")
                : (excel ? "Exporter le rapport Excel" : "Exporter les données du test (CSV)"),
            SuggestedFileName = suggestedName,
            DefaultExtension = excel ? "xlsx" : "csv",
            ShowOverwritePrompt = true,
            FileTypeChoices =
            [
                excel
                    ? new FilePickerFileType("Classeur Excel") { Patterns = ["*.xlsx"], MimeTypes = ["application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"] }
                    : new FilePickerFileType("Fichier CSV") { Patterns = ["*.csv"], MimeTypes = ["text/csv"] },
            ],
        });
        var path = file?.TryGetLocalPath();
        return path is null ? null : EnsureExtension(path, excel ? ".xlsx" : ".csv");
    }

    /// <summary>Extension ajoutée si le nom saisi n'en a aucune (selon les plateformes, <c>DefaultExtension</c> n'est pas appliquée).</summary>
    internal static string EnsureExtension(string path, string extension) =>
        Path.HasExtension(path) ? path : path + extension;

    /// <summary>La croix pendant un export l'annule ; la fenêtre se ferme quand les temporaires sont supprimés.</summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_vm?.CancelIfExporting() == true) e.Cancel = true;
    }

    /// <summary>Fenêtre fermée : relevé « Réseaux à proximité » ou export encore en cours annulés.</summary>
    protected override void OnClosed(EventArgs e)
    {
        _vm?.Abandon();
        base.OnClosed(e);
    }
}

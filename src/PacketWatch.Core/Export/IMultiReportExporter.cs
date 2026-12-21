using PacketWatch.Core.Session;

namespace PacketWatch.Core.Export;

/// <summary>
/// Export d'un multi-cibles (plan V3 §A4, lot 31) : rapport Excel (« Récap », « Couloirs », « Poste », « Données » facultatif)
/// ou CSV (une ligne par (tour, cible) : horodatage ms, tour, cible, ip, rtt, catégorie, statut + événements ; découpage à la
/// limite d'Excel comme au lot 15), selon <see cref="ExportOptions.FileFormat"/>. Mêmes garanties que <see cref="IReportExporter"/> :
/// temporaire puis renommage, annulation propre, aucune exception. Ajouté au lot 24.
/// </summary>
public interface IMultiReportExporter
{
    ReportEstimate Estimate(MultiExportSource source, ExportOptions options);

    /// <summary><c>PacketWatch_multi_&lt;destination&gt;_&lt;aaaammjj-HHmm&gt;.xlsx</c> (ou <c>.csv</c>).</summary>
    string SuggestFileName(SessionInfo info, ExportFileFormat format);

    Task<ExportResult> ExportAsync(
        MultiExportSource source,
        ExportOptions options,
        string path,
        IProgress<ExportProgress>? progress,
        CancellationToken cancellationToken);
}

using PacketWatch.Core.Session;

namespace PacketWatch.Core.Export;

/// <summary>
/// Rapport Excel d'un test (V2.1, lot 21) : onglets « Récap » (en-tête, métriques, indicateur, événements, grille),
/// « Tous les points » (box, opérateur, Internet et destination aux mêmes instants),
/// « Chemin réseau » (sauts, analyse, changements), « Réseaux à proximité » (cibles, Wi-Fi) et « Données » (facultatif,
/// mêmes lignes et colonnes que le CSV). Même instantané que le CSV (<see cref="ICsvExporter.Capture"/>), mêmes garanties :
/// fichier temporaire puis renommage, annulation propre, aucune exception (erreurs dans <see cref="ExportResult.Error"/>).
/// </summary>
public interface IReportExporter
{
    /// <summary>Calcul rapide (sans écriture) pour la fenêtre d'export : lignes par onglet, taille approximative.</summary>
    ReportEstimate Estimate(ExportSource source, ExportOptions options);

    /// <summary><c>PacketWatch_&lt;destination&gt;_&lt;aaaammjj-HHmm&gt;.xlsx</c>.</summary>
    string SuggestFileName(SessionInfo info);

    /// <summary>
    /// Écrit le rapport dans un temporaire du dossier cible puis le renomme en <paramref name="path"/> (remplace l'existant).
    /// Période : <see cref="ExportOptions.FromOffsetMs"/> / <see cref="ExportOptions.ToOffsetMs"/> (grille, métriques, événements,
    /// données). Onglet « Données » si <see cref="ExportOptions.IncludeRawData"/> ; au-delà de la limite d'Excel :
    /// <see cref="ExportError.TooManyRows"/>, aucun fichier écrit.
    /// </summary>
    /// <param name="source">Instantané (éventuellement complété par <c>source with { Nearby = … }</c>).</param>
    /// <param name="options">Options de la fenêtre ; <see cref="ExportOptions.FileFormat"/>, <see cref="ExportOptions.Format"/>,
    /// <see cref="ExportOptions.SplitFiles"/> et <see cref="ExportOptions.IncludeSummary"/> sont ignorés.</param>
    /// <param name="path">Chemin choisi dans la boîte native.</param>
    /// <param name="progress">Avancement en lignes écrites (tous onglets), facultatif.</param>
    /// <param name="cancellationToken">Annulation : temporaire supprimé, cible intacte, <see cref="ExportError.Cancelled"/>.</param>
    Task<ExportResult> ExportAsync(
        ExportSource source,
        ExportOptions options,
        string path,
        IProgress<ExportProgress>? progress,
        CancellationToken cancellationToken);
}

using PacketWatch.Core.Session;

namespace PacketWatch.Core.Export;

/// <summary>
/// Export CSV au fil de l'eau (§V2.3) : une ligne par mesure ou événement, triées par <c>decalage_ms</c>
/// (test et chemin entrelacés), échappement RFC 4180. Sans Avalonia, testable.
/// </summary>
/// <remarks>
/// Colonnes : <c>horodatage</c>, <c>decalage_ms</c>, <c>type</c>, <c>saut</c>, <c>ip</c>, <c>nom</c>, <c>sequence</c>,
/// <c>statut</c>, <c>rtt_ms</c>, <c>categorie</c>, <c>profil</c>, <c>evenement</c>.
/// </remarks>
public interface ICsvExporter
{
    /// <summary>Fige l'état exportable de la session ; <c>null</c> si elle n'a jamais démarré.</summary>
    ExportSource? Capture(IMonitoringSession session);

    /// <summary>Calcul rapide (sans écriture) pour l'affichage en direct.</summary>
    ExportEstimate Estimate(ExportSource source, ExportOptions options);

    /// <summary><c>PacketWatch_&lt;destination&gt;_&lt;aaaammjj-HHmm&gt;.csv</c>, caractères interdits remplacés par <c>_</c>.</summary>
    string SuggestFileName(SessionInfo info);

    /// <summary>
    /// Écrit dans un fichier temporaire puis renomme (découpage éventuel en <c>_1.csv</c>, <c>_2.csv</c>…),
    /// et le résumé <c>.txt</c> du même nom si <see cref="ExportOptions.IncludeSummary"/> et <paramref name="summaryText"/> non nul.
    /// Ne lève jamais d'exception : toute erreur passe par <see cref="ExportResult.Error"/>.
    /// </summary>
    /// <param name="source">Instantané issu de <see cref="Capture"/>.</param>
    /// <param name="options">Options de la fenêtre d'export.</param>
    /// <param name="csvPath">Chemin choisi dans la boîte native.</param>
    /// <param name="summaryText">Texte du résumé (rapport de l'App + section « Chemin réseau »).</param>
    /// <param name="progress">Avancement, facultatif.</param>
    /// <param name="cancellationToken">Annulation : fichiers temporaires supprimés, <see cref="ExportError.Cancelled"/>.</param>
    Task<ExportResult> ExportAsync(
        ExportSource source,
        ExportOptions options,
        string csvPath,
        string? summaryText,
        IProgress<ExportProgress>? progress,
        CancellationToken cancellationToken);
}

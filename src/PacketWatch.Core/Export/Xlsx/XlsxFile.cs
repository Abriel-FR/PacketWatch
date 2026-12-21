using System.Diagnostics;

namespace PacketWatch.Core.Export.Xlsx;

/// <summary>
/// Écriture d'un classeur avec les garanties de l'export CSV (lot 15) : fichier temporaire
/// <c>~&lt;nom&gt;.&lt;guid&gt;.tmp</c> dans le dossier cible, renommé seulement après écriture complète
/// (remplace un fichier existant) ; temporaire supprimé sur erreur ou annulation, cible intacte.
/// </summary>
public static class XlsxFile
{
    /// <summary>Écrit <paramref name="path"/> ; <paramref name="content"/> remplit le classeur (onglets, lignes).</summary>
    /// <exception cref="OperationCanceledException">Annulation : aucun fichier laissé, cible inchangée.</exception>
    /// <remarks>Les autres exceptions (accès refusé, disque plein…) sont propagées après suppression du temporaire.</remarks>
    public static void Write(string path, Action<XlsxWriter> content, XlsxWriterOptions? options = null,
                             CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(content);
        cancellationToken.ThrowIfCancellationRequested();

        var final = Path.GetFullPath(path);
        var temp = TempPath(final);
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            using (var writer = new XlsxWriter(stream, options, cancellationToken, leaveOpen: true))
            {
                content(writer);
                writer.Complete();
                stream.Flush();
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temp, final, overwrite: true);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    /// <summary>Même forme que les temporaires du CSV.</summary>
    internal static string TempPath(string final)
    {
        var dir = Path.GetDirectoryName(final) ?? "";
        return Path.Combine(dir, $"~{Path.GetFileName(final)}.{Guid.NewGuid():N}.tmp");
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("PacketWatch export : temporaire non supprimé {0} : {1}", path, ex.Message);
        }
    }
}

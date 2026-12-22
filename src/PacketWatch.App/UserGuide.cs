using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace PacketWatch.App;

/// <summary>
/// Guide utilisateur inclus dans l'exécutable (<c>docs/guide-utilisateur.html</c>). Il est écrit sur le disque à chaque
/// ouverture, pour toujours correspondre à la version lancée, puis affiché par le navigateur.
/// </summary>
public static partial class UserGuide
{
    internal const string ResourceName = "PacketWatch.guide-utilisateur.html";
    internal const string FileName = "guide-utilisateur.html";

    /// <summary><c>%LOCALAPPDATA%\PacketWatch</c> (Linux : <c>~/.local/share/PacketWatch</c>) ; <c>null</c> si le système n'en fournit pas.</summary>
    public static string? DefaultFolder
    {
        get
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
            return string.IsNullOrEmpty(root) ? null : Path.Combine(root, "PacketWatch");
        }
    }

    /// <summary>Écrit le guide dans <paramref name="folder"/> et rend son chemin ; <c>null</c> en cas d'échec, sans exception.</summary>
    public static string? Write(string? folder)
    {
        if (folder is null) return null;
        try
        {
            using var stream = typeof(UserGuide).Assembly.GetManifestResourceStream(ResourceName)
                ?? throw new InvalidOperationException("Guide absent de l'exécutable.");
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var html = ExternalLink().Replace(reader.ReadToEnd(), "");
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, FileName);
            File.WriteAllText(path, html, Encoding.UTF8);
            return path;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("PacketWatch : guide utilisateur non écrit : {0}", ex.Message);
            return null;
        }
    }

    /// <summary>Polices en ligne, retirées : l'aide n'envoie aucune requête, les polices du système les remplacent.</summary>
    [GeneratedRegex("""<link\b[^>]*\bhref="https?://[^>]*>\s*""")]
    private static partial Regex ExternalLink();
}

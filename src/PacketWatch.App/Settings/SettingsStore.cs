using System.Diagnostics;
using System.Text.Json;

namespace PacketWatch.App.Settings;

/// <summary>
/// Fichier des réglages : <c>%APPDATA%\PacketWatch\settings.json</c> (Linux : <c>~/.config/PacketWatch</c>).
/// Ne lève jamais d'exception : fichier absent, illisible ou dossier protégé → valeurs par défaut, l'outil continue.
/// </summary>
public sealed class SettingsStore
{
    private readonly string? _path;

    /// <param name="folder">Dossier du fichier ; <c>null</c> = <see cref="DefaultFolder"/>.</param>
    public SettingsStore(string? folder = null)
    {
        folder ??= DefaultFolder;
        _path = folder is null ? null : Path.Combine(folder, "settings.json");
    }

    /// <summary>Dossier par défaut ; <c>null</c> si le système n'en fournit pas.</summary>
    public static string? DefaultFolder
    {
        get
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify);
            return string.IsNullOrEmpty(root) ? null : Path.Combine(root, "PacketWatch");
        }
    }

    /// <summary>Chemin du fichier ; <c>null</c> si aucun dossier n'est disponible.</summary>
    public string? FilePath => _path;

    /// <summary>Réglages enregistrés, valeurs par défaut sinon.</summary>
    public AppSettings Load()
    {
        try
        {
            if (_path is null || !File.Exists(_path)) return new AppSettings();
            var read = JsonSerializer.Deserialize(File.ReadAllText(_path), AppSettingsJsonContext.Default.AppSettings);
            return (read ?? new AppSettings()).Sanitized();
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("PacketWatch : réglages illisibles, valeurs par défaut utilisées : {0}", ex.Message);
            return new AppSettings();
        }
    }

    /// <summary>Enregistre les réglages (fichier temporaire puis remplacement) ; <c>false</c> en cas d'échec.</summary>
    public bool Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (_path is null) return false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = $"{_path}.{Environment.ProcessId}.tmp";   // deux fenêtres peuvent se fermer ensemble
            File.WriteAllText(temp, JsonSerializer.Serialize(settings.Sanitized(), AppSettingsJsonContext.Default.AppSettings));
            File.Move(temp, _path, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("PacketWatch : réglages non enregistrés : {0}", ex.Message);
            return false;
        }
    }
}

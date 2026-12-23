using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PacketWatch.App.Settings;

/// <summary>Un test de la liste « Derniers tests » : de quoi le reconnaître, le relancer et retrouver son fichier. Aucune mesure.</summary>
public sealed record RecentTest
{
    /// <summary>Saisie d'origine, port compris (« serveur:1433 »).</summary>
    public string Destination { get; init; } = "";

    /// <summary>Carte imposée au test ; <c>null</c> = automatique.</summary>
    public string? Card { get; init; }

    /// <summary>Carte réellement utilisée ; <c>null</c> si inconnue.</summary>
    public string? UsedCard { get; init; }

    public DateTimeOffset StartedAt { get; init; }

    public int DurationMs { get; init; }

    /// <summary>Perte sur tout le test ; <c>null</c> avant le premier ping terminé.</summary>
    public double? LossPercent { get; init; }

    public bool IsPortBlocked { get; init; }

    /// <summary>Fichier enregistré ; <c>null</c> si le test ne l'a pas été.</summary>
    public string? SavedPath { get; init; }

    internal bool IsSameTest(RecentTest other) =>
        StartedAt == other.StartedAt && string.Equals(Destination, other.Destination, StringComparison.OrdinalIgnoreCase);

    /// <summary>Même destination et même carte imposée : une seule ligne suffit pour relancer.</summary>
    internal bool HasSameTarget(RecentTest other) =>
        string.Equals(Destination, other.Destination, StringComparison.OrdinalIgnoreCase)
        && string.Equals(Card, other.Card, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Derniers tests : <c>recent-tests.json</c>, à côté des réglages mais à part, parce qu'il contient des adresses. Il ne quitte pas
/// ce poste, et « Effacer la liste » supprime le fichier. Ne lève jamais d'exception : sans fichier lisible, la liste est vide.
/// </summary>
public sealed class RecentTestsStore
{
    public const int MaxTests = 10;

    private readonly string? _path;
    private IReadOnlyList<RecentTest> _memory = [];   // seule copie sans dossier

    /// <param name="folder">Dossier du fichier ; <c>null</c> = liste gardée en mémoire seulement.</param>
    public RecentTestsStore(string? folder) => _path = folder is null ? null : Path.Combine(folder, "recent-tests.json");

    public string? FilePath => _path;

    /// <summary>Du plus récent au plus ancien.</summary>
    public IReadOnlyList<RecentTest> Load()
    {
        if (_path is null) return _memory;
        try
        {
            if (!File.Exists(_path)) return [];
            var read = JsonSerializer.Deserialize(File.ReadAllText(_path), RecentTestsJsonContext.Default.ListRecentTest);
            return [.. (read ?? []).Where(t => !string.IsNullOrWhiteSpace(t?.Destination)).Take(MaxTests)];
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("PacketWatch : derniers tests illisibles : {0}", ex.Message);
            return [];
        }
    }

    /// <summary>
    /// Ajoute les tests, ou les met à jour, et rend la nouvelle liste. Le fichier est relu d'abord : une autre fenêtre a pu y écrire.
    /// Un test plus ancien vers la même destination disparaît, sauf s'il a été enregistré.
    /// </summary>
    public IReadOnlyList<RecentTest> Add(params IReadOnlyList<RecentTest> tests)
    {
        var list = Load().ToList();
        foreach (var test in tests)
        {
            list.RemoveAll(t => t.IsSameTest(test) || (t.SavedPath is null && t.HasSameTarget(test) && t.StartedAt <= test.StartedAt));
            if (test.SavedPath is null && list.Any(t => t.HasSameTarget(test) && t.StartedAt > test.StartedAt)) continue;
            list.Add(test);
        }

        IReadOnlyList<RecentTest> kept = [.. list.OrderByDescending(t => t.StartedAt).Take(MaxTests)];
        Write(kept);
        return kept;
    }

    public void Clear()
    {
        _memory = [];
        if (_path is null) return;
        try { File.Delete(_path); }
        catch (DirectoryNotFoundException) { }
        catch (Exception ex) { Trace.TraceWarning("PacketWatch : derniers tests non effacés : {0}", ex.Message); }
    }

    private void Write(IReadOnlyList<RecentTest> tests)
    {
        _memory = tests;
        if (_path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = $"{_path}.{Environment.ProcessId}.tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize([.. tests], RecentTestsJsonContext.Default.ListRecentTest));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("PacketWatch : derniers tests non enregistrés : {0}", ex.Message);
        }
    }
}

/// <summary>Lecture et écriture JSON sans réflexion.</summary>
[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(List<RecentTest>))]
internal sealed partial class RecentTestsJsonContext : JsonSerializerContext;

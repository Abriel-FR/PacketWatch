#:project ../../src/PacketWatch.Core/PacketWatch.Core.csproj

// Génération de la base des fabricants embarquée (§V2.4.1, lot 16a).
//
// À lancer sur le poste, depuis le dossier de la solution :
//     dotnet run tools/MacVendors/GenerateMacVendors.cs
//         → télécharge le registre IEEE MA-L (https://standards-oui.ieee.org/oui/oui.csv)
//     dotnet run tools/MacVendors/GenerateMacVendors.cs -- C:\chemin\oui.csv
//         → utilise un fichier déjà téléchargé (navigateur), sans accès réseau
//
// Écrit src/PacketWatch.Core/Nearby/Resources/mac-vendors.bin.gz, embarqué à la compilation suivante
// (PacketWatch.Core.csproj). Le registre n'est jamais versé dans la conversation.

using System.Text;
using PacketWatch.Core.Nearby;

const string RegistryUrl = "https://standards-oui.ieee.org/oui/oui.csv";

try
{
    var root = FindSolutionRoot(Environment.CurrentDirectory)
               ?? throw new InvalidOperationException("Dossier de la solution introuvable : lancer la commande depuis le dossier de PacketWatch.sln.");
    var output = Path.Combine(root, "src", "PacketWatch.Core", "Nearby", "Resources", "mac-vendors.bin.gz");

    string csv;
    if (args.Length > 0)
    {
        Console.WriteLine($"Lecture de {args[0]}…");
        csv = await File.ReadAllTextAsync(args[0], Encoding.UTF8);
    }
    else
    {
        Console.WriteLine($"Téléchargement de {RegistryUrl}…");
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        // Le serveur de l'IEEE refuse les clients sans agent utilisateur de navigateur.
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) PacketWatch-MacVendors/1.0");
        csv = await http.GetStringAsync(RegistryUrl);
    }

    var entries = new List<KeyValuePair<int, string>>();
    var rows = 0;
    foreach (var row in ParseCsv(csv).Skip(1)) // en-tête : Registry,Assignment,Organization Name,Organization Address
    {
        rows++;
        if (row.Count < 3 || !row[0].Trim().Equals("MA-L", StringComparison.OrdinalIgnoreCase))
        {
            continue;
        }

        var assignment = row[1].Trim();
        if (assignment.Length == 6
            && int.TryParse(assignment, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var prefix))
        {
            entries.Add(new(prefix, CleanName(row[2])));
        }
    }

    if (entries.Count < 1000)
    {
        throw new InvalidDataException($"Registre inattendu : {entries.Count} préfixes MA-L sur {rows} lignes (fichier tronqué ou page d'erreur ?).");
    }

    Directory.CreateDirectory(Path.GetDirectoryName(output)!);
    var temp = output + ".tmp";
    int written;
    await using (var file = File.Create(temp))
    {
        written = MacVendorDatabaseFormat.Write(file, entries);
    }

    File.Move(temp, output, overwrite: true);

    // Contrôle : relecture par le code de l'application.
    var check = new MacVendorLookup(() => File.OpenRead(output));
    Console.WriteLine($"{written} préfixes écrits ({new FileInfo(output).Length / 1024} Ko) → {output}");
    Console.WriteLine($"Contrôle : {check.Count} préfixes relus. Recompiler la solution pour embarquer la base.");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Échec : {ex.Message}");
    return 1;
}

static string? FindSolutionRoot(string start)
{
    for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
    {
        if (File.Exists(Path.Combine(dir.FullName, "PacketWatch.sln")))
        {
            return dir.FullName;
        }
    }

    return null;
}

static string CleanName(string name)
{
    var s = string.Join(' ', name.Split((char[])[' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
    return s.Length > 120 ? s[..120] : s;
}

// CSV RFC 4180 : champs entre guillemets (virgules, guillemets doublés, retours à la ligne).
static IEnumerable<List<string>> ParseCsv(string text)
{
    var row = new List<string>();
    var field = new StringBuilder();
    var quoted = false;
    for (var i = 0; i < text.Length; i++)
    {
        var c = text[i];
        if (quoted)
        {
            if (c == '"')
            {
                if (i + 1 < text.Length && text[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else
                {
                    quoted = false;
                }
            }
            else
            {
                field.Append(c);
            }
        }
        else if (c == '"')
        {
            quoted = true;
        }
        else if (c == ',')
        {
            row.Add(field.ToString());
            field.Clear();
        }
        else if (c == '\n')
        {
            row.Add(field.ToString().TrimEnd('\r'));
            field.Clear();
            yield return row;
            row = [];
        }
        else
        {
            field.Append(c);
        }
    }

    if (field.Length > 0 || row.Count > 0)
    {
        row.Add(field.ToString());
        yield return row;
    }
}

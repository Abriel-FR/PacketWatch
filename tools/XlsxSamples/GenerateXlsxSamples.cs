#:project ../../src/PacketWatch.Core/PacketWatch.Core.csproj

// Fichiers d'exemple de l'écrivain .xlsx (lot 20), à ouvrir dans Excel pour la vérification visuelle.
//
// Depuis le dossier de la solution :
//     dotnet run tools/XlsxSamples/GenerateXlsxSamples.cs
//     dotnet run tools/XlsxSamples/GenerateXlsxSamples.cs -- C:\dossier\de\sortie
//
// Écrit (par défaut dans tools/XlsxSamples/out/) :
//     exemple-vide.xlsx   onglets sans données (Récap, Chemin réseau, Réseaux à proximité) + « Données » réduit à l'en-tête
//     exemple-1M.xlsx     1 000 000 de cellules : « Styles » (catalogue), « Grille » (couleurs de la légende, heure de ligne),
//                         « Données » (horodatage à la ms, filtre, volets figés, caractères spéciaux)

using System.Diagnostics;
using PacketWatch.Core.Export.Xlsx;

var outDir = args.Length > 0 ? args[0] : Path.Combine("tools", "XlsxSamples", "out");
Directory.CreateDirectory(outDir);

var start = new DateTime(2026, 10, 22, 8, 15, 32, 123);
string[] dataHeaders = ["horodatage", "decalage_ms", "type", "sequence", "saut", "ip", "nom", "latence_ms", "categorie", "profil", "evenement", "commentaire"];

// ------------------------------------------------------------------ Fichier vide

var empty = Path.Combine(outDir, "exemple-vide.xlsx");
XlsxFile.Write(empty, w =>
{
    w.AddSheet("Récap");
    w.AddSheet("Chemin réseau");
    w.AddSheet("Réseaux à proximité");
    var data = w.AddSheet("Données", DataOptions());
    data.BeginRow(30);
    foreach (var h in dataHeaders) data.String(h, XlsxStyle.Header);
});
Console.WriteLine($"{empty} : {new FileInfo(empty).Length:N0} octets");

// ------------------------------------------------------------------ 1 million de cellules

const int GridColumns = 60;
const int GridRows = 16_100;           // × 61 colonnes ≈ 982 000 cellules (en-tête : numéros des groupes seulement)
const int DataRows = 1_999;            // + en-tête, × 12 colonnes ≈ 24 000 cellules (vides non écrites) → ≥ 1 000 000 au total

var big = Path.Combine(outDir, "exemple-1M.xlsx");
var sw = Stopwatch.StartNew();
long cells = 0;
XlsxFile.Write(big, w =>
{
    WriteStyles(w.AddSheet("Styles", new XlsxSheetOptions { Columns = [new XlsxColumn(1, 18), new XlsxColumn(2, 34), new XlsxColumn(3, 60)] }));
    var styleCells = w.CellCount;

    // Grille : heure de début de ligne + 60 pings (200 ms → 12 s par ligne), séparateur visuel par 10 via la largeur.
    var grid = w.AddSheet("Grille", new XlsxSheetOptions
    {
        Columns = [new XlsxColumn(1, 10), new XlsxColumn(2, GridColumns + 1, 2.3)],
        FreezeRows = 1,
        FreezeColumns = 1,
        ShowGridLines = false,
        TabColor = XlsxColors.Good,
    });
    grid.BeginRow().String("Début", XlsxStyle.Header);
    for (var c = 1; c <= GridColumns; c++) grid.String(c % 10 == 1 ? c.ToString() : null, c % 10 == 1 ? XlsxStyle.Muted : XlsxStyle.Default);
    var rng = new Random(20261025);
    var lostBurst = 0;
    for (var r = 1; r < GridRows; r++)
    {
        grid.BeginRow().Date(start.AddSeconds((r - 1) * 12.0), XlsxStyle.Time);
        var pause = r % 997 == 0; // une ligne de pause de temps en temps
        for (var c = 0; c < GridColumns; c++)
        {
            if (pause && c >= 20 && c < 40)
            {
                grid.String(" ", XlsxStyle.Gap);
                continue;
            }

            var roll = rng.NextDouble();
            if (lostBurst == 0 && roll < 0.004) lostBurst = rng.Next(1, 6);
            if (lostBurst > 0)
            {
                lostBurst--;
                grid.String("X", XlsxStyle.Lost);
            }
            else if (roll < 0.01) grid.String("·", XlsxStyle.Silent);
            else if (roll < 0.03) grid.String("-", XlsxStyle.Bad);
            else if (roll < 0.10) grid.String(":", XlsxStyle.Medium);
            else grid.String("|", XlsxStyle.Good);
        }
    }

    // Données : mêmes colonnes que le CSV, horodatage au format date ms.
    var data = w.AddSheet("Données", DataOptions());
    data.BeginRow(30);
    foreach (var h in dataHeaders) data.String(h, XlsxStyle.Header);
    string[] specials = ["A & B <c>", "Réseaux à proximité", "📡 signal", "_x0041_ littéral", "=SOMME(A1:A2)", "ligne 1\nligne 2", "  espaces  ", "Chemin modifié · saut 5 : 10.0.0.1 → 10.0.0.2"];
    for (var i = 0; i < DataRows; i++)
    {
        var offset = i * 200;
        var lost = i % 97 == 0;
        var latency = 4 + (i * 37 % 180);
        data.BeginRow()
            .Date(start.AddMilliseconds(offset))
            .Number(offset, XlsxStyle.Integer)
            .String(i % 10 == 9 ? "saut" : "ping")
            .Number(i, XlsxStyle.Integer)
            .Number(i % 10 == 9 ? 3 : (double?)null)
            .String("8.8.8.8")
            .String("dns.google")
            .Number(lost ? null : latency + (i % 7) / 10.0, XlsxStyle.Decimal1)
            .String(lost ? "perdu" : latency < 30 ? "bon" : latency < 100 ? "moyen" : "mauvais",
                    lost ? XlsxStyle.LostText : latency < 30 ? XlsxStyle.GoodText : latency < 100 ? XlsxStyle.MediumText : XlsxStyle.BadText)
            .String("Internet")
            .String(i % 250 == 0 ? "Pause" : null)
            .String(specials[i % specials.Length]);
    }

    cells = w.CellCount;
    Console.WriteLine($"  Styles {styleCells:N0} + Grille {(long)GridRows * (GridColumns + 1):N0} + Données {(long)(DataRows + 1) * dataHeaders.Length:N0} cellules");
});
sw.Stop();
Console.WriteLine($"{big} : {cells:N0} cellules, {new FileInfo(big).Length:N0} octets, {sw.ElapsedMilliseconds} ms");
return 0;

XlsxSheetOptions DataOptions() => new()
{
    Columns =
    [
        new XlsxColumn(1, 24), new XlsxColumn(2, 12), new XlsxColumn(3, 9), new XlsxColumn(4, 10), new XlsxColumn(5, 6),
        new XlsxColumn(6, 16), new XlsxColumn(7, 18), new XlsxColumn(8, 11), new XlsxColumn(9, 11), new XlsxColumn(10, 11),
        new XlsxColumn(11, 14), new XlsxColumn(12, 44),
    ],
    FreezeRows = 1,
    FreezeColumns = 1,
    AutoFilter = new XlsxAutoFilter(),
};

void WriteStyles(XlsxSheet s)
{
    s.BeginRow(24).String("Écrivain .xlsx — catalogue des styles (lot 20)", XlsxStyle.Title);
    s.Merge(1, 1, 1, 3);
    s.BeginRow().String("Style", XlsxStyle.Header).String("Exemple", XlsxStyle.Header).String("Attendu dans Excel FR", XlsxStyle.Header);
    Row(s, "Default", x => x.String("Texte normal"), "Calibri 11");
    Row(s, "Bold", x => x.String("Texte gras", XlsxStyle.Bold), "gras");
    Row(s, "Title", x => x.String("Titre", XlsxStyle.Title), "gras 14 pt");
    Row(s, "Header", x => x.String("En-tête de tableau sur deux lignes", XlsxStyle.Header), "gras, fond gris clair, filet bas, retour à la ligne");
    Row(s, "Muted", x => x.String("Texte secondaire", XlsxStyle.Muted), "gris");
    Row(s, "Wrap", x => x.String("Texte long qui revient à la ligne dans la cellule au lieu de déborder sur les voisines.", XlsxStyle.Wrap), "retour à la ligne, aligné en haut");
    Row(s, "Integer", x => x.Number(1_234_567, XlsxStyle.Integer), "1 234 567");
    Row(s, "Decimal1", x => x.Number(12.345, XlsxStyle.Decimal1), "12,3");
    Row(s, "Decimal2", x => x.Number(12.345, XlsxStyle.Decimal2), "12,35 (ou 12,34)");
    Row(s, "Percent2", x => x.Number(0.0064, XlsxStyle.Percent2), "0,64 %");
    Row(s, "DateTimeMs", x => x.Date(start), "22/10/2026 08:15:32,123 — format jj/mm/aaaa hh:mm:ss,000");
    Row(s, "DateTime", x => x.Date(start, XlsxStyle.DateTime), "22/10/2026 08:15:32");
    Row(s, "Time", x => x.Date(start, XlsxStyle.Time), "08:15:32");
    Row(s, "Duration", x => x.Duration(new TimeSpan(1, 2, 3, 4)), "26:03:04");
    Row(s, "Good", x => x.String("|", XlsxStyle.Good), "fond vert #3FB950, centré");
    Row(s, "Medium", x => x.String(":", XlsxStyle.Medium), "fond jaune #D29922");
    Row(s, "Bad", x => x.String("-", XlsxStyle.Bad), "fond orange #F0883E");
    Row(s, "Lost", x => x.String("X", XlsxStyle.Lost), "fond rouge #F85149");
    Row(s, "Silent", x => x.String("·", XlsxStyle.Silent), "fond gris #6E7681, texte blanc");
    Row(s, "Gap", x => x.String(" ", XlsxStyle.Gap), "fond gris clair #8B949E");
    Row(s, "GoodText", x => x.String("Connexion stable", XlsxStyle.GoodText), "texte vert gras");
    Row(s, "MediumText", x => x.String("Instabilité légère", XlsxStyle.MediumText), "texte jaune gras");
    Row(s, "BadText", x => x.String("Instabilité", XlsxStyle.BadText), "texte orange gras");
    Row(s, "LostText", x => x.String("Connexion perdue", XlsxStyle.LostText), "texte rouge gras");
    s.SkipRows(1);
    s.BeginRow().String("Caractères spéciaux", XlsxStyle.Header).String("Valeur", XlsxStyle.Header).String("Attendu", XlsxStyle.Header);
    Row(s, "XML", x => x.String("A & B <c> \"d\" 'e'"), "A & B <c> \"d\" 'e'");
    Row(s, "Accents", x => x.String("Réseaux à proximité — œ ß ü 漢字"), "identique");
    Row(s, "Émoji", x => x.String("📡 👍"), "antenne et pouce");
    Row(s, "Échappement", x => x.String("_x0041_"), "_x0041_ (et non « A »)");
    Row(s, "Contrôle", x => x.String("a\u0001b"), "a, caractère invisible, b");
    Row(s, "Formule", x => x.String("=SOMME(A1:A2)"), "texte, pas de calcul");
    Row(s, "Retour à la ligne", x => x.String("ligne 1\nligne 2", XlsxStyle.Wrap), "deux lignes");
    Row(s, "Espaces", x => x.String("  autour  "), "espaces conservés");
}

static void Row(XlsxSheet s, string name, Action<XlsxSheet> sample, string expected)
{
    s.BeginRow().String(name, XlsxStyle.Bold);
    sample(s);
    s.String(expected, XlsxStyle.Muted);
}

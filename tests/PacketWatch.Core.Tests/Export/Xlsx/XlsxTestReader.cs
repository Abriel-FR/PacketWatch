using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace PacketWatch.Core.Tests.Export.Xlsx;

/// <summary>Relecture d'un .xlsx produit par l'écrivain (tests du lot 20) : parties XML et cellules.</summary>
internal sealed partial class XlsxTestReader : IDisposable
{
    internal static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    internal static readonly XNamespace Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    internal static readonly XNamespace PackageRel = "http://schemas.openxmlformats.org/package/2006/relationships";
    internal static readonly XNamespace ContentTypes = "http://schemas.openxmlformats.org/package/2006/content-types";

    private readonly ZipArchive _zip;

    internal XlsxTestReader(byte[] bytes) => _zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);

    internal XlsxTestReader(string path) => _zip = ZipFile.OpenRead(path);

    internal IReadOnlyList<string> EntryNames => _zip.Entries.Select(e => e.FullName).ToList();

    internal ZipArchiveEntry Entry(string name) =>
        _zip.GetEntry(name) ?? throw new Xunit.Sdk.XunitException($"Partie absente : {name}");

    internal XDocument Part(string name)
    {
        using var s = Entry(name).Open();
        return XDocument.Load(s, LoadOptions.PreserveWhitespace);
    }

    internal string RawPart(string name)
    {
        using var s = Entry(name).Open();
        using var r = new StreamReader(s, Encoding.UTF8);
        return r.ReadToEnd();
    }

    internal IReadOnlyList<(string Name, string Path)> Sheets()
    {
        var wb = Part("xl/workbook.xml");
        var rels = Part("xl/_rels/workbook.xml.rels").Root!.Elements(PackageRel + "Relationship")
            .ToDictionary(e => (string)e.Attribute("Id")!, e => (string)e.Attribute("Target")!);
        return wb.Root!.Element(Main + "sheets")!.Elements(Main + "sheet")
            .Select(s => ((string)s.Attribute("name")!, "xl/" + rels[(string)s.Attribute(Rel + "id")!]))
            .ToList();
    }

    internal XDocument Sheet(int index) => Part(Sheets()[index - 1].Path);

    /// <summary>Cellules d'un onglet par référence (« B3 »).</summary>
    internal Dictionary<string, Cell> Cells(int index)
    {
        var result = new Dictionary<string, Cell>();
        foreach (var c in Sheet(index).Descendants(Main + "c"))
        {
            var r = (string)c.Attribute("r")!;
            var s = (int?)c.Attribute("s") ?? 0;
            var t = (string?)c.Attribute("t");
            string? value = t == "inlineStr"
                ? Decode(c.Element(Main + "is")!.Element(Main + "t")!.Value)
                : c.Element(Main + "v")?.Value;
            result[r] = new Cell(r, s, t, value);
        }

        return result;
    }

    /// <summary>Décodage d'Excel : <c>_xHHHH_</c> → caractère (donc <c>_x005F_</c> → « _ »).</summary>
    internal static string Decode(string s) =>
        EscapeRegex().Replace(s, m => ((char)int.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString());

    [GeneratedRegex("_x([0-9A-Fa-f]{4})_")]
    private static partial Regex EscapeRegex();

    public void Dispose() => _zip.Dispose();

    internal sealed record Cell(string Ref, int Style, string? Type, string? Value)
    {
        internal double Number => double.Parse(Value!, CultureInfo.InvariantCulture);
    }
}

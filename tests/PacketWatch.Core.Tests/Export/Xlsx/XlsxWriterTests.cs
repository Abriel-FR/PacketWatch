using System.Globalization;
using System.Xml.Linq;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Export.Xlsx;
using static PacketWatch.Core.Tests.Export.Xlsx.XlsxTestReader;

namespace PacketWatch.Core.Tests.Export.Xlsx;

public class XlsxWriterTests
{
    private static readonly DateTimeOffset Created = new(2026, 10, 25, 8, 0, 0, TimeSpan.Zero);

    private static byte[] Build(Action<XlsxWriter> body, XlsxWriterOptions? options = null, CancellationToken ct = default)
    {
        using var ms = new MemoryStream();
        using (var w = new XlsxWriter(ms, options ?? new XlsxWriterOptions { Created = Created }, ct, leaveOpen: true))
        {
            body(w);
            w.Complete();
        }

        return ms.ToArray();
    }

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pw-xlsx-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    // ------------------------------------------------------------------ Structure

    [Fact]
    public void Package_contains_expected_parts()
    {
        var bytes = Build(w =>
        {
            w.AddSheet("Récap").BeginRow().String("a");
            w.AddSheet("Chemin réseau").BeginRow().Number(1);
            w.AddSheet("Réseaux à proximité");
        });
        using var r = new XlsxTestReader(bytes);
        Assert.Equal(
            new[]
            {
                "[Content_Types].xml", "_rels/.rels", "docProps/app.xml", "docProps/core.xml", "xl/_rels/workbook.xml.rels",
                "xl/styles.xml", "xl/workbook.xml", "xl/worksheets/sheet1.xml", "xl/worksheets/sheet2.xml", "xl/worksheets/sheet3.xml",
            },
            r.EntryNames.Order(StringComparer.Ordinal));
        // Tous les XML se relisent.
        foreach (var name in r.EntryNames) Assert.NotNull(r.Part(name).Root);
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>", r.RawPart("xl/workbook.xml"));
    }

    [Fact]
    public void Content_types_declare_every_part()
    {
        var bytes = Build(w =>
        {
            w.AddSheet("A");
            w.AddSheet("B");
        });
        using var r = new XlsxTestReader(bytes);
        var root = r.Part("[Content_Types].xml").Root!;
        Assert.Equal(ContentTypes + "Types", root.Name);
        var defaults = root.Elements(ContentTypes + "Default").ToDictionary(e => (string)e.Attribute("Extension")!, e => (string)e.Attribute("ContentType")!);
        Assert.Equal("application/vnd.openxmlformats-package.relationships+xml", defaults["rels"]);
        Assert.Equal("application/xml", defaults["xml"]);
        var overrides = root.Elements(ContentTypes + "Override").ToDictionary(e => (string)e.Attribute("PartName")!, e => (string)e.Attribute("ContentType")!);
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml", overrides["/xl/workbook.xml"]);
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml", overrides["/xl/worksheets/sheet1.xml"]);
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml", overrides["/xl/worksheets/sheet2.xml"]);
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml", overrides["/xl/styles.xml"]);
        Assert.Equal("application/vnd.openxmlformats-package.core-properties+xml", overrides["/docProps/core.xml"]);
        Assert.Equal("application/vnd.openxmlformats-officedocument.extended-properties+xml", overrides["/docProps/app.xml"]);
        // Chaque partie du zip (hors relations) a son type, et chaque type désigne une partie existante.
        var parts = r.EntryNames.Where(n => !n.EndsWith(".rels", StringComparison.Ordinal) && n != "[Content_Types].xml").Select(n => "/" + n).ToHashSet();
        Assert.Equal(parts.Order(), overrides.Keys.Order());
    }

    [Fact]
    public void Relationships_point_to_existing_parts()
    {
        var bytes = Build(w => w.AddSheet("A"));
        using var r = new XlsxTestReader(bytes);
        var root = r.Part("_rels/.rels").Root!.Elements(PackageRel + "Relationship").ToList();
        Assert.Contains(root, e => (string)e.Attribute("Type")! == "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"
                                   && (string)e.Attribute("Target")! == "xl/workbook.xml");
        foreach (var e in root) r.Entry((string)e.Attribute("Target")!);
        var wbRels = r.Part("xl/_rels/workbook.xml.rels").Root!.Elements(PackageRel + "Relationship").ToList();
        Assert.Equal(wbRels.Count, wbRels.Select(e => (string)e.Attribute("Id")!).Distinct().Count());
        foreach (var e in wbRels) r.Entry("xl/" + (string)e.Attribute("Target")!);
        Assert.Contains(wbRels, e => ((string)e.Attribute("Type")!).EndsWith("/styles", StringComparison.Ordinal));
    }

    [Fact]
    public void Workbook_lists_sheets_in_order_with_first_selected()
    {
        var bytes = Build(w =>
        {
            Assert.Equal("Récap", w.AddSheet("Récap").Name);
            w.AddSheet("Chemin réseau");
            w.AddSheet("Données");
        });
        using var r = new XlsxTestReader(bytes);
        Assert.Equal(new[] { "Récap", "Chemin réseau", "Données" }, r.Sheets().Select(s => s.Name));
        var sheets = r.Part("xl/workbook.xml").Root!.Descendants(Main + "sheet").ToList();
        Assert.Equal(new[] { "1", "2", "3" }, sheets.Select(s => (string)s.Attribute("sheetId")!));
        Assert.Equal("0", (string)r.Part("xl/workbook.xml").Root!.Descendants(Main + "workbookView").Single().Attribute("activeTab")!);
        Assert.Equal("1", (string?)r.Sheet(1).Descendants(Main + "sheetView").Single().Attribute("tabSelected"));
        Assert.Null(r.Sheet(2).Descendants(Main + "sheetView").Single().Attribute("tabSelected"));
    }

    [Fact]
    public void Core_properties_carry_creator_and_date()
    {
        var bytes = Build(w => w.AddSheet("A"));
        using var r = new XlsxTestReader(bytes);
        var core = r.Part("docProps/core.xml").Root!;
        Assert.Equal("PacketWatch", core.Element((XNamespace)"http://purl.org/dc/elements/1.1/" + "creator")!.Value);
        Assert.Equal("2026-10-25T08:00:00Z", core.Element((XNamespace)"http://purl.org/dc/terms/" + "created")!.Value);
    }

    // ------------------------------------------------------------------ Styles

    [Fact]
    public void Style_sheet_has_one_cell_format_per_style_in_enum_order()
    {
        var bytes = Build(w => w.AddSheet("A"));
        using var r = new XlsxTestReader(bytes);
        var root = r.Part("xl/styles.xml").Root!;
        var xfs = root.Element(Main + "cellXfs")!.Elements(Main + "xf").ToList();
        Assert.Equal(Enum.GetValues<XlsxStyle>().Length, xfs.Count);
        Assert.Equal(xfs.Count.ToString(CultureInfo.InvariantCulture), (string)root.Element(Main + "cellXfs")!.Attribute("count")!);
        Assert.Equal("0", (string)xfs[0].Attribute("numFmtId")!);
        Assert.Equal("0", (string)xfs[0].Attribute("fontId")!);
        Assert.Equal("0", (string)xfs[0].Attribute("fillId")!);

        // Les deux premiers fonds sont imposés par Excel.
        var fills = root.Element(Main + "fills")!.Elements(Main + "fill").ToList();
        Assert.Equal("none", (string)fills[0].Element(Main + "patternFill")!.Attribute("patternType")!);
        Assert.Equal("gray125", (string)fills[1].Element(Main + "patternFill")!.Attribute("patternType")!);

        // Chaque index référencé existe.
        var fonts = root.Element(Main + "fonts")!.Elements(Main + "font").Count();
        var borders = root.Element(Main + "borders")!.Elements(Main + "border").Count();
        var numFmts = root.Element(Main + "numFmts")!.Elements(Main + "numFmt").Select(e => (int)e.Attribute("numFmtId")!).ToHashSet();
        foreach (var xf in xfs)
        {
            Assert.InRange((int)xf.Attribute("fontId")!, 0, fonts - 1);
            Assert.InRange((int)xf.Attribute("fillId")!, 0, fills.Count - 1);
            Assert.InRange((int)xf.Attribute("borderId")!, 0, borders - 1);
            var nf = (int)xf.Attribute("numFmtId")!;
            Assert.True(nf < 164 || numFmts.Contains(nf), $"numFmtId {nf} non déclaré");
        }
    }

    [Theory]
    [InlineData(XlsxStyle.Good, "FF3FB950")]
    [InlineData(XlsxStyle.Medium, "FFD29922")]
    [InlineData(XlsxStyle.Bad, "FFF0883E")]
    [InlineData(XlsxStyle.Lost, "FFF85149")]
    [InlineData(XlsxStyle.Silent, "FF6E7681")]
    [InlineData(XlsxStyle.Gap, "FF8B949E")]
    public void Level_styles_use_legend_fill_and_are_centered(XlsxStyle style, string argb)
    {
        var (xf, root) = Xf(style);
        var fill = root.Element(Main + "fills")!.Elements(Main + "fill").ElementAt((int)xf.Attribute("fillId")!);
        var pattern = fill.Element(Main + "patternFill")!;
        Assert.Equal("solid", (string)pattern.Attribute("patternType")!);
        Assert.Equal(argb, (string)pattern.Element(Main + "fgColor")!.Attribute("rgb")!);
        Assert.Equal("1", (string)xf.Attribute("applyFill")!);
        Assert.Equal("center", (string)xf.Element(Main + "alignment")!.Attribute("horizontal")!);
        Assert.NotNull(Font(xf, root).Element(Main + "b"));
    }

    [Theory]
    [InlineData(XlsxStyle.GoodText, "FF3FB950")]
    [InlineData(XlsxStyle.MediumText, "FFD29922")]
    [InlineData(XlsxStyle.BadText, "FFF0883E")]
    [InlineData(XlsxStyle.LostText, "FFF85149")]
    public void Text_styles_use_legend_color(XlsxStyle style, string argb)
    {
        var (xf, root) = Xf(style);
        var font = Font(xf, root);
        Assert.Equal(argb, (string)font.Element(Main + "color")!.Attribute("rgb")!);
        Assert.NotNull(font.Element(Main + "b"));
        Assert.Equal("0", (string)xf.Attribute("fillId")!);
    }

    [Fact]
    public void Bold_title_and_header_fonts()
    {
        var (bold, root) = Xf(XlsxStyle.Bold);
        Assert.NotNull(Font(bold, root).Element(Main + "b"));
        Assert.Null(Font(Xf(XlsxStyle.Default).Xf, root).Element(Main + "b"));
        var (title, _) = Xf(XlsxStyle.Title);
        Assert.Equal("14", (string)Font(title, root).Element(Main + "sz")!.Attribute("val")!);
        var (header, _) = Xf(XlsxStyle.Header);
        Assert.NotNull(Font(header, root).Element(Main + "b"));
        Assert.Equal("1", (string)header.Element(Main + "alignment")!.Attribute("wrapText")!);
        Assert.NotEqual("0", (string)header.Attribute("borderId")!);
        Assert.NotEqual("0", (string)header.Attribute("fillId")!);
    }

    [Theory]
    [InlineData(XlsxStyle.DateTimeMs, "dd/mm/yyyy hh:mm:ss.000")]
    [InlineData(XlsxStyle.DateTime, "dd/mm/yyyy hh:mm:ss")]
    [InlineData(XlsxStyle.Time, "hh:mm:ss")]
    [InlineData(XlsxStyle.Duration, "[h]:mm:ss")]
    [InlineData(XlsxStyle.Decimal1, "0.0")]
    public void Custom_number_formats(XlsxStyle style, string code)
    {
        var (xf, root) = Xf(style);
        var id = (string)xf.Attribute("numFmtId")!;
        var fmt = root.Element(Main + "numFmts")!.Elements(Main + "numFmt").Single(e => (string)e.Attribute("numFmtId")! == id);
        Assert.Equal(code, (string)fmt.Attribute("formatCode")!);
        Assert.Equal("1", (string)xf.Attribute("applyNumberFormat")!);
    }

    [Theory]
    [InlineData(XlsxStyle.Integer, 3)]
    [InlineData(XlsxStyle.Decimal2, 2)]
    [InlineData(XlsxStyle.Percent2, 10)]
    public void Builtin_number_formats(XlsxStyle style, int id)
    {
        var (xf, _) = Xf(style);
        Assert.Equal(id, (int)xf.Attribute("numFmtId")!);
    }

    [Fact]
    public void Level_mapping_covers_every_category()
    {
        Assert.Equal(XlsxStyle.Good, XlsxStyles.ForLevel(SignalLevel.Good));
        Assert.Equal(XlsxStyle.Medium, XlsxStyles.ForLevel(SignalLevel.Medium));
        Assert.Equal(XlsxStyle.Bad, XlsxStyles.ForLevel(SignalLevel.Bad));
        Assert.Equal(XlsxStyle.Lost, XlsxStyles.ForLevel(SignalLevel.Lost));
        Assert.Equal(XlsxStyle.Silent, XlsxStyles.ForLevel(SignalLevel.Silent));
        Assert.Equal(XlsxStyle.Default, XlsxStyles.ForLevel(SignalLevel.Pending));
        Assert.Equal(XlsxStyle.LostText, XlsxStyles.TextForLevel(SignalLevel.Lost));
        Assert.Equal(XlsxStyle.Muted, XlsxStyles.TextForLevel(SignalLevel.Silent));
    }

    private static (XElement Xf, XElement Root) Xf(XlsxStyle style)
    {
        var bytes = Build(w => w.AddSheet("A"));
        using var r = new XlsxTestReader(bytes);
        var root = r.Part("xl/styles.xml").Root!;
        return (root.Element(Main + "cellXfs")!.Elements(Main + "xf").ElementAt((int)style), root);
    }

    private static XElement Font(XElement xf, XElement root) =>
        root.Element(Main + "fonts")!.Elements(Main + "font").ElementAt((int)xf.Attribute("fontId")!);

    // ------------------------------------------------------------------ Valeurs

    [Fact]
    public void Values_types_styles_and_references()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("fr-FR"); // les nombres doivent rester invariants
        try
        {
            var date = new DateTime(2026, 10, 22, 8, 15, 32, 123);
            var bytes = Build(w =>
            {
                var s = w.AddSheet("A");
                s.BeginRow().String("Destination", XlsxStyle.Bold).String("8.8.8.8");
                s.BeginRow().Number(1250, XlsxStyle.Integer).Number(0.0064, XlsxStyle.Percent2).Number(12.5).Number(-3.25e-7)
                 .Number((double?)null, XlsxStyle.Decimal1).Number(double.NaN).Boolean(true);
                s.BeginRow().Date(date).Duration(TimeSpan.FromHours(25.5)).Date(date.Date.AddHours(8), XlsxStyle.Time);
                s.SkipRows(2);
                s.BeginRow().SkipCells(2).String("C6").Blank(XlsxStyle.Lost).Blank().String("F6", XlsxStyle.Good);
                Assert.Equal(6, s.Row);
                Assert.Equal(6, s.Column);
                Assert.Equal(7, s.MaxColumn);
            });
            using var r = new XlsxTestReader(bytes);
            var cells = r.Cells(1);

            Assert.Equal(new Cell("A1", (int)XlsxStyle.Bold, "inlineStr", "Destination"), cells["A1"]);
            Assert.Equal("8.8.8.8", cells["B1"].Value);
            Assert.Equal(new Cell("A2", (int)XlsxStyle.Integer, null, "1250"), cells["A2"]);
            Assert.Equal("0.0064", cells["B2"].Value);
            Assert.Equal("12.5", cells["C2"].Value);
            Assert.Equal(-3.25e-7, cells["D2"].Number);
            Assert.Equal(new Cell("E2", (int)XlsxStyle.Decimal1, null, null), cells["E2"]); // null stylé : cellule vide
            Assert.False(cells.ContainsKey("F2")); // NaN sans style : sautée
            Assert.Equal(new Cell("G2", 0, "b", "1"), cells["G2"]);

            var expected = (date - new DateTime(1899, 12, 30)).TotalDays;
            Assert.Equal((int)XlsxStyle.DateTimeMs, cells["A3"].Style);
            Assert.Equal(expected, cells["A3"].Number, 9);
            Assert.Equal(46317, Math.Floor(cells["A3"].Number)); // 22/10/2026
            Assert.Equal(123, Math.Round((cells["A3"].Number - Math.Floor(cells["A3"].Number)) * 86_400_000 % 1000));
            Assert.Equal(25.5 / 24, cells["B3"].Number, 12);
            Assert.Equal((int)XlsxStyle.Duration, cells["B3"].Style);
            Assert.Equal((int)XlsxStyle.Time, cells["C3"].Style);

            Assert.DoesNotContain(cells.Keys, k => k.EndsWith('4') || k.EndsWith('5'));
            Assert.Equal("C6", cells["C6"].Value);
            Assert.Equal(new Cell("D6", (int)XlsxStyle.Lost, null, null), cells["D6"]);
            Assert.False(cells.ContainsKey("E6"));
            Assert.Equal((int)XlsxStyle.Good, cells["F6"].Style);

            var rows = r.Sheet(1).Descendants(Main + "row").Select(e => (string)e.Attribute("r")!).ToList();
            Assert.Equal(new[] { "1", "2", "3", "6" }, rows);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Column_letters_beyond_z()
    {
        var bytes = Build(w =>
        {
            var s = w.AddSheet("A").BeginRow();
            s.SkipCells(25).Number(26).Number(27);
            s.SkipCells(702 - 27 - 1).Number(702).Number(703);
            s.SkipCells(XlsxLimits.MaxColumns - 703 - 1).Number(16384);
        });
        using var r = new XlsxTestReader(bytes);
        var cells = r.Cells(1);
        Assert.Equal("26", cells["Z1"].Value);
        Assert.Equal("27", cells["AA1"].Value);
        Assert.Equal("702", cells["ZZ1"].Value);
        Assert.Equal("703", cells["AAA1"].Value);
        Assert.Equal("16384", cells["XFD1"].Value);
    }

    [Fact]
    public void Row_height_is_written()
    {
        var bytes = Build(w => w.AddSheet("A").BeginRow(24.5).String("x").BeginRow().String("y"));
        using var r = new XlsxTestReader(bytes);
        var rows = r.Sheet(1).Descendants(Main + "row").ToList();
        Assert.Equal("24.5", (string)rows[0].Attribute("ht")!);
        Assert.Equal("1", (string)rows[0].Attribute("customHeight")!);
        Assert.Null(rows[1].Attribute("ht"));
    }

    // ------------------------------------------------------------------ Caractères spéciaux

    [Theory]
    [InlineData("A & B <c> \"d\" 'e'")]
    [InlineData("Réseaux à proximité — œ ß ü ç 漢字")]
    [InlineData("📡 Signal 👍")]
    [InlineData("  espaces autour  ")]
    [InlineData("ligne 1\nligne 2\r\nligne 3\ttab")]
    [InlineData("_x0041_ littéral et _x005F_")]
    [InlineData("=SOMME(A1:A2)")]
    [InlineData("]]> <![CDATA[")]
    public void Special_characters_round_trip(string text)
    {
        var bytes = Build(w => w.AddSheet("A").BeginRow().String(text));
        using var r = new XlsxTestReader(bytes);
        var cell = r.Cells(1)["A1"];
        Assert.Equal("inlineStr", cell.Type); // une formule reste du texte
        Assert.Equal(text, cell.Value);
        var t = r.Sheet(1).Descendants(Main + "t").Single();
        if (text != text.Trim() || text.Contains('\n'))
            Assert.Equal("preserve", (string)t.Attribute(XNamespace.Xml + "space")!);
    }

    [Fact]
    public void Control_characters_are_escaped_and_lone_surrogates_replaced()
    {
        var bytes = Build(w => w.AddSheet("A").BeginRow()
            .String("a\u0001b\u001Fc\u000Bd")
            .String("x\uD83Dy")      // demi-paire isolée
            .String("z\uDC00")
            .String("￿"));
        using var r = new XlsxTestReader(bytes);
        var raw = r.RawPart("xl/worksheets/sheet1.xml");
        Assert.Contains("a_x0001_b_x001F_c_x000B_d", raw);
        var cells = r.Cells(1);
        Assert.Equal("a\u0001b\u001Fc\u000Bd", cells["A1"].Value); // décodé comme Excel
        Assert.Equal("x�y", cells["B1"].Value);
        Assert.Equal("z�", cells["C1"].Value);
        Assert.Equal("�", cells["D1"].Value);
    }

    [Fact]
    public void Long_text_is_truncated_to_excel_limit_without_splitting_a_pair()
    {
        var text = new string('a', XlsxLimits.MaxCellChars - 1) + "📡" + "bbb";
        var bytes = Build(w => w.AddSheet("A").BeginRow().String(text).String(new string('c', 40_000)));
        using var r = new XlsxTestReader(bytes);
        var cells = r.Cells(1);
        Assert.Equal(XlsxLimits.MaxCellChars - 1, cells["A1"].Value!.Length);
        Assert.Equal(XlsxLimits.MaxCellChars, cells["B1"].Value!.Length);
    }

    [Theory]
    [InlineData("Récap", "Récap")]
    [InlineData("Chemin [réseau]: a/b\\c*?", "Chemin _réseau__ a_b_c__")]
    [InlineData("'Données'", "Données")]
    [InlineData("   ", "Feuille1")]
    [InlineData("Un nom d'onglet beaucoup trop long pour Excel", "Un nom d'onglet beaucoup trop l")]
    public void Sheet_names_are_sanitized(string name, string expected)
    {
        var bytes = Build(w => Assert.Equal(expected, w.AddSheet(name).Name));
        using var r = new XlsxTestReader(bytes);
        Assert.Equal(expected, r.Sheets()[0].Name);
        Assert.True(expected.Length <= XlsxLimits.MaxSheetNameChars);
    }

    [Fact]
    public void Duplicate_sheet_names_are_made_unique()
    {
        var bytes = Build(w =>
        {
            w.AddSheet("Données");
            Assert.Equal("données (2)", w.AddSheet("données").Name);
            Assert.Equal("Données (3)", w.AddSheet("Données").Name);
            var longName = new string('x', 31);
            w.AddSheet(longName);
            Assert.Equal(new string('x', 27) + " (2)", w.AddSheet(longName).Name);
        });
        using var r = new XlsxTestReader(bytes);
        Assert.Equal(5, r.Sheets().Select(s => s.Name.ToUpperInvariant()).Distinct().Count());
    }

    // ------------------------------------------------------------------ Mise en page

    [Fact]
    public void Column_widths_frozen_panes_filter_and_merges()
    {
        var bytes = Build(w =>
        {
            var s = w.AddSheet("Données", new XlsxSheetOptions
            {
                Columns = [new XlsxColumn(3, 61, 2.71), new XlsxColumn(1, 22), new XlsxColumn(2, 10.5)],
                FreezeRows = 1,
                FreezeColumns = 1,
                AutoFilter = new XlsxAutoFilter(),
                ShowGridLines = false,
                TabColor = "3fb950",
            });
            s.BeginRow().String("horodatage", XlsxStyle.Header).String("type", XlsxStyle.Header).String("ip", XlsxStyle.Header);
            for (var i = 0; i < 9; i++) s.BeginRow().Number(i).String("ping");
            s.Merge(1, 5, 2, 8);
            s.SkipRows(3); // lignes vides finales : hors filtre
        });
        using var r = new XlsxTestReader(bytes);
        var sheet = r.Sheet(1).Root!;
        // Ordre imposé par le schéma.
        var order = sheet.Elements().Select(e => e.Name.LocalName).ToList();
        Assert.Equal(new[] { "sheetPr", "sheetViews", "sheetFormatPr", "cols", "sheetData", "autoFilter", "mergeCells", "pageMargins" }, order);

        var cols = sheet.Element(Main + "cols")!.Elements(Main + "col")
            .Select(c => ((string)c.Attribute("min")!, (string)c.Attribute("max")!, (string)c.Attribute("width")!, (string)c.Attribute("customWidth")!)).ToList();
        Assert.Equal(new[] { ("1", "1", "22", "1"), ("2", "2", "10.5", "1"), ("3", "61", "2.71", "1") }, cols);

        var view = sheet.Element(Main + "sheetViews")!.Element(Main + "sheetView")!;
        Assert.Equal("0", (string)view.Attribute("showGridLines")!);
        var pane = view.Element(Main + "pane")!;
        Assert.Equal("1", (string)pane.Attribute("xSplit")!);
        Assert.Equal("1", (string)pane.Attribute("ySplit")!);
        Assert.Equal("B2", (string)pane.Attribute("topLeftCell")!);
        Assert.Equal("bottomRight", (string)pane.Attribute("activePane")!);
        Assert.Equal("frozen", (string)pane.Attribute("state")!);
        Assert.Equal("bottomRight", (string)view.Element(Main + "selection")!.Attribute("pane")!);

        Assert.Equal("A1:C10", (string)sheet.Element(Main + "autoFilter")!.Attribute("ref")!);
        Assert.Equal("E1:H2", (string)sheet.Element(Main + "mergeCells")!.Element(Main + "mergeCell")!.Attribute("ref")!);
        Assert.Equal("FF3FB950", (string)sheet.Element(Main + "sheetPr")!.Element(Main + "tabColor")!.Attribute("rgb")!);

        var name = r.Part("xl/workbook.xml").Root!.Descendants(Main + "definedName").Single();
        Assert.Equal("_xlnm._FilterDatabase", (string)name.Attribute("name")!);
        Assert.Equal("0", (string)name.Attribute("localSheetId")!);
        Assert.Equal("1", (string)name.Attribute("hidden")!);
        Assert.Equal("'Données'!$A$1:$C$10", name.Value);
    }

    [Theory]
    [InlineData(1, 0, "ySplit", "A2", "bottomLeft")]
    [InlineData(0, 2, "xSplit", "C1", "topRight")]
    public void Frozen_rows_or_columns_only(int rows, int cols, string split, string topLeft, string pane)
    {
        var bytes = Build(w => w.AddSheet("A", new XlsxSheetOptions { FreezeRows = rows, FreezeColumns = cols }));
        using var r = new XlsxTestReader(bytes);
        var p = r.Sheet(1).Descendants(Main + "pane").Single();
        Assert.NotNull(p.Attribute(split));
        Assert.Single(p.Attributes(), a => a.Name.LocalName.EndsWith("Split", StringComparison.Ordinal));
        Assert.Equal(topLeft, (string)p.Attribute("topLeftCell")!);
        Assert.Equal(pane, (string)p.Attribute("activePane")!);
    }

    [Fact]
    public void Filter_on_second_sheet_with_quote_in_name_and_explicit_columns()
    {
        var bytes = Build(w =>
        {
            w.AddSheet("Récap");
            var s = w.AddSheet("L'onglet", new XlsxSheetOptions { AutoFilter = new XlsxAutoFilter(HeaderRow: 3, FirstColumn: 2, LastColumn: 4) });
            s.SkipRows(2).BeginRow().String("a").String("b");
        });
        using var r = new XlsxTestReader(bytes);
        Assert.Equal("B3:D3", (string)r.Sheet(2).Descendants(Main + "autoFilter").Single().Attribute("ref")!);
        var name = r.Part("xl/workbook.xml").Root!.Descendants(Main + "definedName").Single();
        Assert.Equal("1", (string)name.Attribute("localSheetId")!);
        Assert.Equal("'L''onglet'!$B$3:$D$3", name.Value);
    }

    [Fact]
    public void Invalid_layout_is_rejected()
    {
        Build(w =>
        {
            Assert.Throws<ArgumentException>(() => w.AddSheet("A", new XlsxSheetOptions { Columns = [new XlsxColumn(1, 3, 5), new XlsxColumn(3, 4)] }));
            Assert.Throws<ArgumentException>(() => w.AddSheet("A", new XlsxSheetOptions { Columns = [new XlsxColumn(0, 5)] }));
            Assert.Throws<ArgumentException>(() => w.AddSheet("A", new XlsxSheetOptions { Columns = [new XlsxColumn(1, 300)] }));
            Assert.Throws<ArgumentException>(() => w.AddSheet("A", new XlsxSheetOptions { TabColor = "#3FB950" }));
            Assert.Throws<ArgumentOutOfRangeException>(() => w.AddSheet("A", new XlsxSheetOptions { FreezeRows = -1 }));
            Assert.Throws<ArgumentException>(() => w.AddSheet("A", new XlsxSheetOptions { AutoFilter = new XlsxAutoFilter(0) }));
            var s = w.AddSheet("A");
            s.Merge(1, 1, 1, 3);
            Assert.Throws<ArgumentException>(() => s.Merge(1, 2, 2, 2));
            Assert.Throws<ArgumentException>(() => s.Merge(2, 2, 2, 2));
        });
    }

    // ------------------------------------------------------------------ Limites et cycle de vie

    [Fact]
    public void Excel_limits_are_enforced()
    {
        Build(w =>
        {
            var s = w.AddSheet("A");
            Assert.Throws<InvalidOperationException>(() => s.String("x")); // pas de ligne ouverte
            s.BeginRow().SkipCells(XlsxLimits.MaxColumns - 1).String("dernière");
            Assert.Throws<InvalidOperationException>(() => s.String("de trop"));
            Assert.Throws<InvalidOperationException>(() => s.SkipCells(1));
            s.SkipRows(XlsxLimits.MaxRows - 2).BeginRow().String("ligne 1 048 576");
            Assert.Equal(XlsxLimits.MaxRows, s.Row);
            Assert.Throws<InvalidOperationException>(() => s.BeginRow());
            Assert.Throws<InvalidOperationException>(() => s.SkipRows(1));
            Assert.Throws<ArgumentOutOfRangeException>(() => s.Date(new DateTime(1900, 2, 28)));
        });
    }

    [Fact]
    public void Closed_sheet_and_completed_writer_reject_writes()
    {
        using var ms = new MemoryStream();
        var w = new XlsxWriter(ms, leaveOpen: true);
        var first = w.AddSheet("A");
        first.BeginRow().String("x");
        w.AddSheet("B");
        Assert.Throws<InvalidOperationException>(() => first.BeginRow());
        w.Complete();
        Assert.ThrowsAny<Exception>(() => w.AddSheet("C"));
        w.Dispose();
        Assert.True(ms.Length > 0);
    }

    // ------------------------------------------------------------------ Fichier vide

    [Fact]
    public void Workbook_without_sheet_gets_one_empty_sheet()
    {
        var bytes = Build(_ => { });
        using var r = new XlsxTestReader(bytes);
        Assert.Equal("Feuille1", Assert.Single(r.Sheets()).Name);
        var data = r.Sheet(1).Root!.Element(Main + "sheetData")!;
        Assert.Empty(data.Elements());
        Assert.Empty(r.Part("xl/workbook.xml").Root!.Descendants(Main + "definedNames"));
    }

    [Fact]
    public void Empty_sheets_with_layout_are_valid()
    {
        var bytes = Build(w =>
        {
            w.AddSheet("Récap");
            w.AddSheet("Données", new XlsxSheetOptions { FreezeRows = 1, AutoFilter = new XlsxAutoFilter(), Columns = [new XlsxColumn(1, 20)] });
        });
        using var r = new XlsxTestReader(bytes);
        Assert.Equal(2, r.Sheets().Count);
        Assert.Equal("A1:A1", (string)r.Sheet(2).Descendants(Main + "autoFilter").Single().Attribute("ref")!);
        Assert.Empty(r.Cells(2));
    }

    // ------------------------------------------------------------------ Fichier temporaire, annulation

    [Fact]
    public void File_write_replaces_target_and_leaves_no_temp()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "rapport.xlsx");
            File.WriteAllText(path, "ancien");
            XlsxFile.Write(path, w => w.AddSheet("Récap").BeginRow().String("nouveau"));
            Assert.Equal(new[] { path }, Directory.GetFiles(dir));
            using var r = new XlsxTestReader(path);
            Assert.Equal("nouveau", r.Cells(1)["A1"].Value);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Cancellation_during_write_keeps_target_and_removes_temp()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "rapport.xlsx");
            File.WriteAllText(path, "ancien");
            using var cts = new CancellationTokenSource();
            string? tempSeen = null;
            Assert.ThrowsAny<OperationCanceledException>(() => XlsxFile.Write(path, w =>
            {
                var s = w.AddSheet("Données");
                for (var i = 0; i < 100_000; i++)
                {
                    if (i == 10) tempSeen = Directory.GetFiles(dir, "~rapport.xlsx.*.tmp").SingleOrDefault();
                    if (i == 50) cts.Cancel();
                    s.BeginRow().Number(i).String("ping").Number(i * 0.5);
                }
            }, cancellationToken: cts.Token));
            Assert.NotNull(tempSeen); // l'écriture passe bien par un temporaire du dossier cible
            Assert.Equal(new[] { path }, Directory.GetFiles(dir));
            Assert.Equal("ancien", File.ReadAllText(path));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Already_cancelled_token_writes_nothing()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "rapport.xlsx");
            var called = false;
            Assert.ThrowsAny<OperationCanceledException>(() =>
                XlsxFile.Write(path, _ => called = true, cancellationToken: new CancellationToken(true)));
            Assert.False(called);
            Assert.Empty(Directory.GetFiles(dir));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Error_in_content_keeps_target_and_removes_temp()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "rapport.xlsx");
            File.WriteAllText(path, "ancien");
            Assert.Throws<InvalidDataException>(() => XlsxFile.Write(path, w =>
            {
                w.AddSheet("A").BeginRow().String("x");
                throw new InvalidDataException("panne");
            }));
            Assert.Equal(new[] { path }, Directory.GetFiles(dir));
            Assert.Equal("ancien", File.ReadAllText(path));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Missing_directory_is_reported_as_io_error()
    {
        var path = Path.Combine(Path.GetTempPath(), "pw-absent-" + Guid.NewGuid().ToString("N"), "rapport.xlsx");
        Assert.Throws<DirectoryNotFoundException>(() => XlsxFile.Write(path, w => w.AddSheet("A")));
    }
}

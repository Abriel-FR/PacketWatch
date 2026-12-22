using PacketWatch.Core.Localization;
using System.Xml;

namespace PacketWatch.Core.Export.Xlsx;

/// <summary>
/// Feuille de styles fixe (<c>xl/styles.xml</c>) : une entrée <c>cellXfs</c> par valeur de <see cref="XlsxStyle"/>,
/// dans l'ordre de l'énumération. Les codes de format sont écrits sous leur forme invariante (Excel les affiche
/// dans la langue du poste : <c>dd/mm/yyyy hh:mm:ss.000</c> → <c>jj/mm/aaaa hh:mm:ss,000</c>).
/// </summary>
internal static class XlsxStyleSheet
{
    internal const int DateTimeMsFormatId = 164;
    internal static string DateTimeMsFormat => DateTimeFormat + ".000";

    private static string DateTimeFormat => Lang.T("dd/mm/yyyy hh:mm:ss", "yyyy-mm-dd hh:mm:ss");

    internal static (int Id, string Code)[] NumberFormats =>
    [
        (DateTimeMsFormatId, DateTimeMsFormat),
        (165, "0.0"),
        (166, DateTimeFormat),
        (167, "hh:mm:ss"),
        (168, "[h]:mm:ss"),
    ];

    private sealed record FontDef(bool Bold, double Size, string? Rgb);

    private static readonly FontDef[] Fonts =
    [
        new(false, 11, null),               // 0 normal
        new(true, 11, null),                // 1 gras
        new(true, 14, null),                // 2 titre
        new(false, 11, XlsxColors.Silent),  // 3 gris
        new(true, 11, XlsxColors.Ink),      // 4 symbole sur fond clair
        new(true, 11, XlsxColors.White),    // 5 symbole sur fond sombre
        new(true, 11, XlsxColors.Good),     // 6
        new(true, 11, XlsxColors.MediumOnWhite), // 7
        new(true, 11, XlsxColors.Bad),      // 8
        new(true, 11, XlsxColors.Lost),     // 9
    ];

    /// <summary>Fonds unis après les deux fonds obligatoires (none, gray125).</summary>
    private static readonly string[] SolidFills =
    [
        XlsxColors.HeaderFill, // 2
        XlsxColors.Good,       // 3
        XlsxColors.Medium,     // 4
        XlsxColors.Bad,        // 5
        XlsxColors.Lost,       // 6
        XlsxColors.Silent,     // 7
        XlsxColors.Gap,        // 8
        XlsxColors.Host,       // 9 (lot 31)
    ];

    internal sealed record XfDef(int NumFmt, int Font, int Fill, int Border, string? Horizontal = null, string? Vertical = null, bool Wrap = false);

    /// <summary>Indexé par <see cref="XlsxStyle"/>.</summary>
    internal static readonly XfDef[] CellFormats = Build();

    private static XfDef[] Build()
    {
        var map = new Dictionary<XlsxStyle, XfDef>
        {
            [XlsxStyle.Default] = new(0, 0, 0, 0),
            [XlsxStyle.Bold] = new(0, 1, 0, 0),
            [XlsxStyle.Title] = new(0, 2, 0, 0),
            [XlsxStyle.Header] = new(0, 1, 2, 1, Vertical: "center", Wrap: true),
            [XlsxStyle.Muted] = new(0, 3, 0, 0),
            [XlsxStyle.Wrap] = new(0, 0, 0, 0, Vertical: "top", Wrap: true),
            [XlsxStyle.Integer] = new(3, 0, 0, 0),
            [XlsxStyle.Decimal1] = new(165, 0, 0, 0),
            [XlsxStyle.Decimal2] = new(2, 0, 0, 0),
            [XlsxStyle.Percent2] = new(10, 0, 0, 0),
            [XlsxStyle.DateTimeMs] = new(DateTimeMsFormatId, 0, 0, 0),
            [XlsxStyle.DateTime] = new(166, 0, 0, 0),
            [XlsxStyle.Time] = new(167, 0, 0, 0),
            [XlsxStyle.Duration] = new(168, 0, 0, 0),
            [XlsxStyle.Good] = new(0, 4, 3, 0, "center", "center"),
            [XlsxStyle.Medium] = new(0, 4, 4, 0, "center", "center"),
            [XlsxStyle.Bad] = new(0, 4, 5, 0, "center", "center"),
            [XlsxStyle.Lost] = new(0, 4, 6, 0, "center", "center"),
            [XlsxStyle.Silent] = new(0, 5, 7, 0, "center", "center"),
            [XlsxStyle.Gap] = new(0, 4, 8, 0, "center", "center"),
            [XlsxStyle.GoodText] = new(0, 6, 0, 0),
            [XlsxStyle.MediumText] = new(0, 7, 0, 0),
            [XlsxStyle.BadText] = new(0, 8, 0, 0),
            [XlsxStyle.LostText] = new(0, 9, 0, 0),
            [XlsxStyle.GapLabel] = new(0, 4, 8, 0, "left", "center"),
            [XlsxStyle.HostLabel] = new(0, 4, 9, 0, "left", "center"),
        };
        var values = Enum.GetValues<XlsxStyle>();
        var result = new XfDef[values.Length];
        foreach (var v in values) result[(int)v] = map[v];
        return result;
    }

    internal static void Write(XmlWriter w)
    {
        var ns = XlsxNames.Main;
        w.WriteStartDocument(true);
        w.WriteStartElement("styleSheet", ns);

        w.WriteStartElement("numFmts");
        w.WriteAttributeString("count", Count(NumberFormats.Length));
        foreach (var (id, code) in NumberFormats)
        {
            w.WriteStartElement("numFmt");
            w.WriteAttributeString("numFmtId", Count(id));
            w.WriteAttributeString("formatCode", code);
            w.WriteEndElement();
        }

        w.WriteEndElement();

        w.WriteStartElement("fonts");
        w.WriteAttributeString("count", Count(Fonts.Length));
        foreach (var f in Fonts)
        {
            w.WriteStartElement("font");
            if (f.Bold) w.WriteElementString("b", null);
            Val(w, "sz", f.Size.ToString(System.Globalization.CultureInfo.InvariantCulture));
            w.WriteStartElement("color");
            if (f.Rgb is null) w.WriteAttributeString("theme", "1");
            else w.WriteAttributeString("rgb", "FF" + f.Rgb);
            w.WriteEndElement();
            Val(w, "name", "Calibri");
            Val(w, "family", "2");
            Val(w, "scheme", "minor");
            w.WriteEndElement();
        }

        w.WriteEndElement();

        w.WriteStartElement("fills");
        w.WriteAttributeString("count", Count(SolidFills.Length + 2));
        PatternFill(w, "none", null);
        PatternFill(w, "gray125", null);
        foreach (var rgb in SolidFills) PatternFill(w, "solid", rgb);
        w.WriteEndElement();

        w.WriteStartElement("borders");
        w.WriteAttributeString("count", "2");
        Border(w, bottom: false);
        Border(w, bottom: true);
        w.WriteEndElement();

        w.WriteStartElement("cellStyleXfs");
        w.WriteAttributeString("count", "1");
        w.WriteStartElement("xf");
        w.WriteAttributeString("numFmtId", "0");
        w.WriteAttributeString("fontId", "0");
        w.WriteAttributeString("fillId", "0");
        w.WriteAttributeString("borderId", "0");
        w.WriteEndElement();
        w.WriteEndElement();

        w.WriteStartElement("cellXfs");
        w.WriteAttributeString("count", Count(CellFormats.Length));
        foreach (var x in CellFormats)
        {
            w.WriteStartElement("xf");
            w.WriteAttributeString("numFmtId", Count(x.NumFmt));
            w.WriteAttributeString("fontId", Count(x.Font));
            w.WriteAttributeString("fillId", Count(x.Fill));
            w.WriteAttributeString("borderId", Count(x.Border));
            w.WriteAttributeString("xfId", "0");
            if (x.NumFmt != 0) w.WriteAttributeString("applyNumberFormat", "1");
            if (x.Font != 0) w.WriteAttributeString("applyFont", "1");
            if (x.Fill != 0) w.WriteAttributeString("applyFill", "1");
            if (x.Border != 0) w.WriteAttributeString("applyBorder", "1");
            if (x.Horizontal is not null || x.Vertical is not null || x.Wrap)
            {
                w.WriteAttributeString("applyAlignment", "1");
                w.WriteStartElement("alignment");
                if (x.Horizontal is not null) w.WriteAttributeString("horizontal", x.Horizontal);
                if (x.Vertical is not null) w.WriteAttributeString("vertical", x.Vertical);
                if (x.Wrap) w.WriteAttributeString("wrapText", "1");
                w.WriteEndElement();
            }

            w.WriteEndElement();
        }

        w.WriteEndElement();

        w.WriteStartElement("cellStyles");
        w.WriteAttributeString("count", "1");
        w.WriteStartElement("cellStyle");
        w.WriteAttributeString("name", "Normal");
        w.WriteAttributeString("xfId", "0");
        w.WriteAttributeString("builtinId", "0");
        w.WriteEndElement();
        w.WriteEndElement();

        w.WriteStartElement("dxfs");
        w.WriteAttributeString("count", "0");
        w.WriteEndElement();

        w.WriteEndElement();
        w.WriteEndDocument();
    }

    private static string Count(int n) => n.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static void Val(XmlWriter w, string name, string value)
    {
        w.WriteStartElement(name);
        w.WriteAttributeString("val", value);
        w.WriteEndElement();
    }

    private static void PatternFill(XmlWriter w, string pattern, string? rgb)
    {
        w.WriteStartElement("fill");
        w.WriteStartElement("patternFill");
        w.WriteAttributeString("patternType", pattern);
        if (rgb is not null)
        {
            w.WriteStartElement("fgColor");
            w.WriteAttributeString("rgb", "FF" + rgb);
            w.WriteEndElement();
            w.WriteStartElement("bgColor");
            w.WriteAttributeString("indexed", "64");
            w.WriteEndElement();
        }

        w.WriteEndElement();
        w.WriteEndElement();
    }

    private static void Border(XmlWriter w, bool bottom)
    {
        w.WriteStartElement("border");
        w.WriteElementString("left", null);
        w.WriteElementString("right", null);
        w.WriteElementString("top", null);
        w.WriteStartElement("bottom");
        if (bottom)
        {
            w.WriteAttributeString("style", "thin");
            w.WriteStartElement("color");
            w.WriteAttributeString("rgb", "FF" + XlsxColors.Border);
            w.WriteEndElement();
        }

        w.WriteEndElement();
        w.WriteElementString("diagonal", null);
        w.WriteEndElement();
    }
}

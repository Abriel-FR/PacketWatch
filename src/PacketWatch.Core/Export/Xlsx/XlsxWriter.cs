using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace PacketWatch.Core.Export.Xlsx;

/// <summary>
/// Écrivain .xlsx maison (plan V2.1 §F1, lot 20) : zip (<see cref="ZipArchive"/>) de parties SpreadsheetML écrites
/// au fil de l'eau par <see cref="XmlWriter"/>. Un onglet à la fois, chaînes en ligne (pas de table partagée),
/// feuille de styles fixe (<see cref="XlsxStyle"/>). Mémoire constante quel que soit le nombre de cellules.
/// </summary>
/// <remarks>
/// Usage : <see cref="AddSheet"/> → <see cref="XlsxSheet.BeginRow"/> / cellules… → onglet suivant → <see cref="Complete"/>.
/// Sans <see cref="Complete"/>, le flux est inutilisable (fichier incomplet) : passer par <see cref="XlsxFile.Write"/>
/// pour le fichier temporaire, le renommage et l'annulation. Pas de sécurité multi-thread.
/// </remarks>
public sealed class XlsxWriter : IDisposable
{
    internal const int CancellationCheckCells = 4096;

    private static readonly XmlWriterSettings XmlSettings = new()
    {
        Encoding = new UTF8Encoding(false),
        Indent = false,
        NewLineHandling = NewLineHandling.Entitize,
        CheckCharacters = true,
        CloseOutput = true,
    };

    private readonly ZipArchive _zip;
    private readonly XlsxWriterOptions _options;
    private readonly CancellationToken _ct;
    private readonly List<XlsxSheet> _sheets = [];
    private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);
    private XlsxSheet? _current;
    private bool _completed;
    private bool _disposed;

    /// <param name="output">Flux de destination (fichier temporaire en pratique).</param>
    /// <param name="options">Compression, propriétés du document.</param>
    /// <param name="cancellationToken">Vérifié toutes les <see cref="CancellationCheckCells"/> cellules et à chaque partie.</param>
    /// <param name="leaveOpen">Ne pas fermer <paramref name="output"/> à la fin.</param>
    public XlsxWriter(Stream output, XlsxWriterOptions? options = null, CancellationToken cancellationToken = default, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(output);
        _options = options ?? XlsxWriterOptions.Default;
        _ct = cancellationToken;
        _zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen, Encoding.UTF8);
    }

    /// <summary>Onglets créés, dans l'ordre.</summary>
    public IReadOnlyList<XlsxSheet> Sheets => _sheets;

    /// <summary>Cellules écrites dans tout le classeur.</summary>
    public long CellCount { get; internal set; }

    internal CancellationToken CancellationToken => _ct;

    /// <summary>
    /// Termine l'onglet en cours et en ouvre un nouveau. Nom corrigé s'il est invalide (voir <see cref="XlsxText.SheetName"/>)
    /// et rendu unique (« Nom (2) ») ; le nom retenu est <see cref="XlsxSheet.Name"/>.
    /// </summary>
    public XlsxSheet AddSheet(string name, XlsxSheetOptions? options = null)
    {
        EnsureWritable();
        _ct.ThrowIfCancellationRequested();
        options ??= XlsxSheetOptions.Default;
        Validate(options);
        _current?.Close();
        _current = null;

        var index = _sheets.Count + 1;
        var unique = UniqueName(XlsxText.SheetName(name, "Feuille" + index.ToString(CultureInfo.InvariantCulture)));
        var entry = _zip.CreateEntry($"xl/worksheets/sheet{index.ToString(CultureInfo.InvariantCulture)}.xml", _options.Compression);
        var xml = XmlWriter.Create(entry.Open(), XmlSettings);
        var sheet = new XlsxSheet(this, xml, unique, index, options);
        _sheets.Add(sheet);
        _current = sheet;
        return sheet;
    }

    /// <summary>
    /// Termine l'onglet en cours et écrit le classeur, les styles, les relations et les types de contenu.
    /// Sans aucun onglet, un onglet vide « Feuille1 » est ajouté (Excel exige au moins un onglet).
    /// </summary>
    public void Complete()
    {
        EnsureWritable();
        if (_sheets.Count == 0) AddSheet("Feuille1");
        _current?.Close();
        _current = null;
        _ct.ThrowIfCancellationRequested();

        WritePart("xl/workbook.xml", WriteWorkbook);
        WritePart("xl/_rels/workbook.xml.rels", WriteWorkbookRels);
        WritePart("xl/styles.xml", XlsxStyleSheet.Write);
        WritePart("docProps/core.xml", WriteCore);
        WritePart("docProps/app.xml", WriteApp);
        WritePart("_rels/.rels", WriteRootRels);
        WritePart("[Content_Types].xml", WriteContentTypes);
        _completed = true;
        _zip.Dispose();
        _disposed = true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // Fermeture sans Complete() (erreur, annulation) : le fichier est incomplet et sera supprimé par l'appelant.
        try
        {
            _current?.Abort();
        }
        catch (Exception)
        {
            // Rien à sauver.
        }

        try
        {
            _zip.Dispose();
        }
        catch (Exception) when (!_completed)
        {
            // Idem : flux déjà en échec.
        }
    }

    private void EnsureWritable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_completed) throw new InvalidOperationException("Classeur déjà terminé.");
    }

    internal void EnsureCurrent(XlsxSheet sheet)
    {
        EnsureWritable();
        if (!ReferenceEquals(_current, sheet)) throw new InvalidOperationException($"L'onglet « {sheet.Name} » est terminé.");
    }

    private string UniqueName(string name)
    {
        var candidate = name;
        for (var n = 2; !_names.Add(candidate); n++)
        {
            var suffix = $" ({n.ToString(CultureInfo.InvariantCulture)})";
            candidate = XlsxText.Truncate(name, XlsxLimits.MaxSheetNameChars - suffix.Length) + suffix;
        }

        return candidate;
    }

    private static void Validate(XlsxSheetOptions o)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(o.FreezeRows);
        ArgumentOutOfRangeException.ThrowIfNegative(o.FreezeColumns);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(o.FreezeRows, XlsxLimits.MaxRows);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(o.FreezeColumns, XlsxLimits.MaxColumns);
        var previous = 0;
        foreach (var c in o.Columns.OrderBy(c => c.First))
        {
            if (c.First < 1 || c.Last < c.First || c.Last > XlsxLimits.MaxColumns)
                throw new ArgumentException($"Plage de colonnes invalide : {c.First}–{c.Last}.", nameof(o));
            if (c.First <= previous) throw new ArgumentException($"Plages de colonnes qui se chevauchent à la colonne {c.First}.", nameof(o));
            if (c.Width is < 0 or > XlsxLimits.MaxColumnWidth || double.IsNaN(c.Width))
                throw new ArgumentException($"Largeur invalide : {c.Width}.", nameof(o));
            previous = c.Last;
        }

        if (o.AutoFilter is { } f)
        {
            if (f.HeaderRow < 1 || f.HeaderRow > XlsxLimits.MaxRows || f.FirstColumn < 1 || f.FirstColumn > XlsxLimits.MaxColumns
                || f.LastColumn is { } l && (l < f.FirstColumn || l > XlsxLimits.MaxColumns))
                throw new ArgumentException("Filtre automatique invalide.", nameof(o));
        }

        if (o.TabColor is { } t && (t.Length != 6 || !t.All(char.IsAsciiHexDigit)))
            throw new ArgumentException("Couleur d'onglet attendue en RVB hexadécimal (6 caractères).", nameof(o));
    }

    // ------------------------------------------------------------------ Parties fixes

    private void WritePart(string path, Action<XmlWriter> body)
    {
        _ct.ThrowIfCancellationRequested();
        var entry = _zip.CreateEntry(path, _options.Compression);
        using var xml = XmlWriter.Create(entry.Open(), XmlSettings);
        body(xml);
    }

    private void WriteWorkbook(XmlWriter w)
    {
        w.WriteStartDocument(true);
        w.WriteStartElement("workbook", XlsxNames.Main);
        w.WriteAttributeString("xmlns", "r", null, XlsxNames.Rel);
        w.WriteStartElement("bookViews");
        w.WriteStartElement("workbookView");
        w.WriteAttributeString("activeTab", "0");
        w.WriteEndElement();
        w.WriteEndElement();

        w.WriteStartElement("sheets");
        foreach (var s in _sheets)
        {
            w.WriteStartElement("sheet");
            w.WriteAttributeString("name", s.Name);
            w.WriteAttributeString("sheetId", Inv(s.Index));
            w.WriteAttributeString("r", "id", XlsxNames.Rel, "rId" + Inv(s.Index));
            w.WriteEndElement();
        }

        w.WriteEndElement();

        var filters = _sheets.Where(s => s.FilterRange is not null).ToList();
        if (filters.Count > 0)
        {
            w.WriteStartElement("definedNames");
            foreach (var s in filters)
            {
                var (r1, c1, r2, c2) = s.FilterRange!.Value;
                w.WriteStartElement("definedName");
                w.WriteAttributeString("name", "_xlnm._FilterDatabase");
                w.WriteAttributeString("localSheetId", Inv(s.Index - 1));
                w.WriteAttributeString("hidden", "1");
                w.WriteString(XlsxText.AbsoluteRange(s.Name, r1, c1, r2, c2));
                w.WriteEndElement();
            }

            w.WriteEndElement();
        }

        w.WriteEndElement();
        w.WriteEndDocument();
    }

    private void WriteWorkbookRels(XmlWriter w)
    {
        w.WriteStartDocument(true);
        w.WriteStartElement("Relationships", XlsxNames.PackageRel);
        foreach (var s in _sheets)
        {
            Relationship(w, "rId" + Inv(s.Index), XlsxNames.RelWorksheet, $"worksheets/sheet{Inv(s.Index)}.xml");
        }

        Relationship(w, "rId" + Inv(_sheets.Count + 1), XlsxNames.RelStyles, "styles.xml");
        w.WriteEndElement();
        w.WriteEndDocument();
    }

    private static void WriteRootRels(XmlWriter w)
    {
        w.WriteStartDocument(true);
        w.WriteStartElement("Relationships", XlsxNames.PackageRel);
        Relationship(w, "rId1", XlsxNames.RelOfficeDocument, "xl/workbook.xml");
        Relationship(w, "rId2", XlsxNames.RelCore, "docProps/core.xml");
        Relationship(w, "rId3", XlsxNames.RelExtended, "docProps/app.xml");
        w.WriteEndElement();
        w.WriteEndDocument();
    }

    private static void Relationship(XmlWriter w, string id, string type, string target)
    {
        w.WriteStartElement("Relationship");
        w.WriteAttributeString("Id", id);
        w.WriteAttributeString("Type", type);
        w.WriteAttributeString("Target", target);
        w.WriteEndElement();
    }

    private void WriteContentTypes(XmlWriter w)
    {
        w.WriteStartDocument(true);
        w.WriteStartElement("Types", XlsxNames.ContentTypes);
        Default(w, "rels", XlsxNames.CtRels);
        Default(w, "xml", XlsxNames.CtXml);
        Override(w, "/xl/workbook.xml", XlsxNames.CtWorkbook);
        foreach (var s in _sheets) Override(w, $"/xl/worksheets/sheet{Inv(s.Index)}.xml", XlsxNames.CtWorksheet);
        Override(w, "/xl/styles.xml", XlsxNames.CtStyles);
        Override(w, "/docProps/core.xml", XlsxNames.CtCore);
        Override(w, "/docProps/app.xml", XlsxNames.CtExtended);
        w.WriteEndElement();
        w.WriteEndDocument();

        static void Default(XmlWriter w, string ext, string type)
        {
            w.WriteStartElement("Default");
            w.WriteAttributeString("Extension", ext);
            w.WriteAttributeString("ContentType", type);
            w.WriteEndElement();
        }

        static void Override(XmlWriter w, string part, string type)
        {
            w.WriteStartElement("Override");
            w.WriteAttributeString("PartName", part);
            w.WriteAttributeString("ContentType", type);
            w.WriteEndElement();
        }
    }

    private void WriteCore(XmlWriter w)
    {
        const string cp = "http://schemas.openxmlformats.org/package/2006/metadata/core-properties";
        const string dc = "http://purl.org/dc/elements/1.1/";
        const string dcterms = "http://purl.org/dc/terms/";
        const string xsi = "http://www.w3.org/2001/XMLSchema-instance";
        var created = (_options.Created ?? DateTimeOffset.UtcNow).ToUniversalTime()
            .ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

        w.WriteStartDocument(true);
        w.WriteStartElement("cp", "coreProperties", cp);
        w.WriteAttributeString("xmlns", "dc", null, dc);
        w.WriteAttributeString("xmlns", "dcterms", null, dcterms);
        w.WriteAttributeString("xmlns", "xsi", null, xsi);
        w.WriteElementString("dc", "creator", dc, _options.Creator);
        foreach (var name in new[] { "created", "modified" })
        {
            w.WriteStartElement("dcterms", name, dcterms);
            w.WriteAttributeString("xsi", "type", xsi, "dcterms:W3CDTF");
            w.WriteString(created);
            w.WriteEndElement();
        }

        w.WriteEndElement();
        w.WriteEndDocument();
    }

    private void WriteApp(XmlWriter w)
    {
        w.WriteStartDocument(true);
        w.WriteStartElement("Properties", "http://schemas.openxmlformats.org/officeDocument/2006/extended-properties");
        w.WriteElementString("Application", _options.Creator);
        w.WriteEndElement();
        w.WriteEndDocument();
    }

    internal static string Inv(int n) => n.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// Onglet en cours d'écriture : lignes de haut en bas, cellules de gauche à droite (sauts autorisés par
/// <see cref="SkipRows"/> / <see cref="SkipCells"/>). Toutes les méthodes renvoient l'onglet (chaînage).
/// </summary>
public sealed class XlsxSheet
{
    private static readonly string[] StyleIds = Enum.GetValues<XlsxStyle>().Select(s => XlsxWriter.Inv((int)s)).ToArray();

    private readonly XlsxWriter _owner;
    private readonly XmlWriter _xml;
    private readonly XlsxSheetOptions _options;
    private readonly List<(int R1, int C1, int R2, int C2)> _merges = [];
    private readonly char[] _ref = new char[32];
    private bool _rowOpen;
    private bool _closed;
    private int _sinceCheck;

    internal XlsxSheet(XlsxWriter owner, XmlWriter xml, string name, int index, XlsxSheetOptions options)
    {
        _owner = owner;
        _xml = xml;
        Name = name;
        Index = index;
        _options = options;
        WriteHead();
    }

    /// <summary>Nom retenu (corrigé, unique).</summary>
    public string Name { get; }

    /// <summary>Rang de l'onglet (1-based).</summary>
    public int Index { get; }

    /// <summary>Ligne en cours (1-based) ; 0 avant la première.</summary>
    public int Row { get; private set; }

    /// <summary>Dernière colonne écrite dans la ligne en cours ; 0 en début de ligne.</summary>
    public int Column { get; private set; }

    /// <summary>Colonne la plus à droite écrite dans l'onglet.</summary>
    public int MaxColumn { get; private set; }

    /// <summary>Dernière ligne contenant au moins une cellule.</summary>
    public int LastRowWithCells { get; private set; }

    internal (int R1, int C1, int R2, int C2)? FilterRange { get; private set; }

    // ------------------------------------------------------------------ Lignes

    /// <summary>Ouvre la ligne suivante (la précédente est fermée).</summary>
    /// <param name="height">Hauteur en points ; hauteur par défaut si <c>null</c>.</param>
    public XlsxSheet BeginRow(double? height = null)
    {
        _owner.EnsureCurrent(this);
        EndRowCore();
        if (Row >= XlsxLimits.MaxRows) throw new InvalidOperationException($"Limite d'Excel atteinte : {XlsxLimits.MaxRows} lignes.");
        if (height is { } h && (h is <= 0 or > 409 || double.IsNaN(h))) throw new ArgumentOutOfRangeException(nameof(height));
        Row++;
        Column = 0;
        _xml.WriteStartElement("row");
        WriteIntAttribute("r", Row);
        if (height is { } ht)
        {
            _xml.WriteStartAttribute("ht");
            WriteDouble(ht);
            _xml.WriteEndAttribute();
            _xml.WriteAttributeString("customHeight", "1");
        }

        _rowOpen = true;
        return this;
    }

    /// <summary>Laisse <paramref name="count"/> lignes vides (la ligne en cours est fermée).</summary>
    public XlsxSheet SkipRows(int count)
    {
        _owner.EnsureCurrent(this);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        EndRowCore();
        if ((long)Row + count > XlsxLimits.MaxRows) throw new InvalidOperationException($"Limite d'Excel atteinte : {XlsxLimits.MaxRows} lignes.");
        Row += count;
        Column = 0;
        return this;
    }

    /// <summary>Laisse <paramref name="count"/> cellules vides dans la ligne en cours.</summary>
    public XlsxSheet SkipCells(int count)
    {
        RequireRow();
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if ((long)Column + count > XlsxLimits.MaxColumns) throw new InvalidOperationException($"Limite d'Excel atteinte : {XlsxLimits.MaxColumns} colonnes.");
        Column += count;
        return this;
    }

    // ------------------------------------------------------------------ Cellules

    /// <summary>Texte (chaîne en ligne). <c>null</c> ou vide → cellule vide (stylée si un style est donné).</summary>
    public XlsxSheet String(string? value, XlsxStyle style = XlsxStyle.Default)
    {
        if (string.IsNullOrEmpty(value)) return Blank(style);
        StartCell(style, "inlineStr");
        _xml.WriteStartElement("is");
        _xml.WriteStartElement("t");
        var text = XlsxText.CellText(value);
        if (XlsxText.NeedsPreserve(text)) _xml.WriteAttributeString("xml", "space", null, "preserve");
        _xml.WriteString(text);
        _xml.WriteEndElement();
        _xml.WriteEndElement();
        _xml.WriteEndElement();
        return this;
    }

    /// <summary>Nombre (écrit en invariant : « 1234.5 »). NaN / infini → cellule vide.</summary>
    public XlsxSheet Number(double value, XlsxStyle style = XlsxStyle.Default)
    {
        if (!double.IsFinite(value)) return Blank(style);
        StartCell(style, null);
        _xml.WriteStartElement("v");
        WriteDouble(value);
        _xml.WriteEndElement();
        _xml.WriteEndElement();
        return this;
    }

    /// <summary>Nombre facultatif : <c>null</c> → cellule vide.</summary>
    public XlsxSheet Number(double? value, XlsxStyle style = XlsxStyle.Default) =>
        value is { } v ? Number(v, style) : Blank(style);

    /// <summary>
    /// Date / heure (heure locale attendue, <see cref="DateTime.Kind"/> ignoré) : numéro de série Excel
    /// (jours depuis le 30/12/1899, fraction = heure), à la milliseconde. Dates à partir du 01/03/1900.
    /// </summary>
    public XlsxSheet Date(DateTime value, XlsxStyle style = XlsxStyle.DateTimeMs) => Number(ToSerial(value), style);

    /// <summary>Durée en jours Excel (style <see cref="XlsxStyle.Duration"/> par défaut).</summary>
    public XlsxSheet Duration(TimeSpan value, XlsxStyle style = XlsxStyle.Duration) =>
        Number(value.Ticks / (double)TimeSpan.TicksPerDay, style);

    public XlsxSheet Boolean(bool value, XlsxStyle style = XlsxStyle.Default)
    {
        StartCell(style, "b");
        _xml.WriteElementString("v", value ? "1" : "0");
        _xml.WriteEndElement();
        return this;
    }

    /// <summary>Cellule sans valeur ; écrite seulement si elle porte un style (fond, bordure), sinon simplement sautée.</summary>
    public XlsxSheet Blank(XlsxStyle style = XlsxStyle.Default)
    {
        if (style == XlsxStyle.Default) return SkipCells(1);
        StartCell(style, null);
        _xml.WriteEndElement();
        return this;
    }

    /// <summary>Fusionne une plage (1-based, bornes incluses), écrite à la fermeture de l'onglet.</summary>
    public XlsxSheet Merge(int firstRow, int firstColumn, int lastRow, int lastColumn)
    {
        _owner.EnsureCurrent(this);
        if (firstRow < 1 || firstColumn < 1 || lastRow < firstRow || lastColumn < firstColumn
            || lastRow > XlsxLimits.MaxRows || lastColumn > XlsxLimits.MaxColumns || (firstRow == lastRow && firstColumn == lastColumn))
            throw new ArgumentException("Plage de fusion invalide.");
        foreach (var (r1, c1, r2, c2) in _merges)
        {
            if (firstRow <= r2 && lastRow >= r1 && firstColumn <= c2 && lastColumn >= c1)
                throw new ArgumentException("Plage de fusion qui en chevauche une autre.");
        }

        _merges.Add((firstRow, firstColumn, lastRow, lastColumn));
        return this;
    }

    // ------------------------------------------------------------------ Interne

    internal static double ToSerial(DateTime value)
    {
        var minimum = new DateTime(1900, 3, 1);
        if (value < minimum) throw new ArgumentOutOfRangeException(nameof(value), "Date antérieure au 01/03/1900.");
        return (value.Ticks - new DateTime(1899, 12, 30).Ticks) / (double)TimeSpan.TicksPerDay;
    }

    private void RequireRow()
    {
        _owner.EnsureCurrent(this);
        if (!_rowOpen) throw new InvalidOperationException("Aucune ligne ouverte : appeler BeginRow().");
    }

    private void StartCell(XlsxStyle style, string? type)
    {
        RequireRow();
        if (Column >= XlsxLimits.MaxColumns) throw new InvalidOperationException($"Limite d'Excel atteinte : {XlsxLimits.MaxColumns} colonnes.");
        if ((uint)style >= (uint)StyleIds.Length) throw new ArgumentOutOfRangeException(nameof(style));
        Column++;
        if (Column > MaxColumn) MaxColumn = Column;
        LastRowWithCells = Row;

        _xml.WriteStartElement("c");
        var n = XlsxText.ColumnLetters(Column, _ref);
        Row.TryFormat(_ref.AsSpan(n), out var digits, default, CultureInfo.InvariantCulture);
        _xml.WriteStartAttribute("r");
        _xml.WriteChars(_ref, 0, n + digits);
        _xml.WriteEndAttribute();
        if (style != XlsxStyle.Default) _xml.WriteAttributeString("s", StyleIds[(int)style]);
        if (type is not null) _xml.WriteAttributeString("t", type);

        _owner.CellCount++;
        if (++_sinceCheck >= XlsxWriter.CancellationCheckCells)
        {
            _sinceCheck = 0;
            _owner.CancellationToken.ThrowIfCancellationRequested();
        }
    }

    private void WriteDouble(double value)
    {
        value.TryFormat(_ref, out var n, default, CultureInfo.InvariantCulture);
        _xml.WriteChars(_ref, 0, n);
    }

    private void WriteIntAttribute(string name, int value)
    {
        value.TryFormat(_ref, out var n, default, CultureInfo.InvariantCulture);
        _xml.WriteStartAttribute(name);
        _xml.WriteChars(_ref, 0, n);
        _xml.WriteEndAttribute();
    }

    private void EndRowCore()
    {
        if (!_rowOpen) return;
        _xml.WriteEndElement();
        _rowOpen = false;
    }

    private void WriteHead()
    {
        var x = _xml;
        x.WriteStartDocument(true);
        x.WriteStartElement("worksheet", XlsxNames.Main);
        x.WriteAttributeString("xmlns", "r", null, XlsxNames.Rel);

        if (_options.TabColor is { } tab)
        {
            x.WriteStartElement("sheetPr");
            x.WriteStartElement("tabColor");
            x.WriteAttributeString("rgb", "FF" + tab.ToUpperInvariant());
            x.WriteEndElement();
            x.WriteEndElement();
        }

        x.WriteStartElement("sheetViews");
        x.WriteStartElement("sheetView");
        if (Index == 1) x.WriteAttributeString("tabSelected", "1");
        if (!_options.ShowGridLines) x.WriteAttributeString("showGridLines", "0");
        x.WriteAttributeString("workbookViewId", "0");
        int rows = _options.FreezeRows, cols = _options.FreezeColumns;
        if (rows > 0 || cols > 0)
        {
            var pane = rows > 0 && cols > 0 ? "bottomRight" : rows > 0 ? "bottomLeft" : "topRight";
            var topLeft = XlsxText.CellRef(rows + 1, cols + 1);
            x.WriteStartElement("pane");
            if (cols > 0) x.WriteAttributeString("xSplit", XlsxWriter.Inv(cols));
            if (rows > 0) x.WriteAttributeString("ySplit", XlsxWriter.Inv(rows));
            x.WriteAttributeString("topLeftCell", topLeft);
            x.WriteAttributeString("activePane", pane);
            x.WriteAttributeString("state", "frozen");
            x.WriteEndElement();
            x.WriteStartElement("selection");
            x.WriteAttributeString("pane", pane);
            x.WriteAttributeString("activeCell", topLeft);
            x.WriteAttributeString("sqref", topLeft);
            x.WriteEndElement();
        }

        x.WriteEndElement();
        x.WriteEndElement();

        x.WriteStartElement("sheetFormatPr");
        x.WriteAttributeString("defaultRowHeight", "15");
        x.WriteEndElement();

        if (_options.Columns.Count > 0)
        {
            x.WriteStartElement("cols");
            foreach (var c in _options.Columns.OrderBy(c => c.First))
            {
                x.WriteStartElement("col");
                x.WriteAttributeString("min", XlsxWriter.Inv(c.First));
                x.WriteAttributeString("max", XlsxWriter.Inv(c.Last));
                x.WriteAttributeString("width", c.Width.ToString(CultureInfo.InvariantCulture));
                x.WriteAttributeString("customWidth", "1");
                x.WriteEndElement();
            }

            x.WriteEndElement();
        }

        x.WriteStartElement("sheetData");
    }

    /// <summary>Ferme <c>sheetData</c>, écrit filtre, fusions et marges, puis la partie.</summary>
    internal void Close()
    {
        if (_closed) return;
        EndRowCore();
        var x = _xml;
        x.WriteEndElement(); // sheetData

        if (_options.AutoFilter is { } f)
        {
            var last = f.LastColumn ?? Math.Max(MaxColumn, f.FirstColumn);
            var lastRow = Math.Max(f.HeaderRow, LastRowWithCells);
            FilterRange = (f.HeaderRow, f.FirstColumn, lastRow, last);
            x.WriteStartElement("autoFilter");
            x.WriteAttributeString("ref", XlsxText.CellRef(f.HeaderRow, f.FirstColumn) + ":" + XlsxText.CellRef(lastRow, last));
            x.WriteEndElement();
        }

        if (_merges.Count > 0)
        {
            x.WriteStartElement("mergeCells");
            x.WriteAttributeString("count", XlsxWriter.Inv(_merges.Count));
            foreach (var (r1, c1, r2, c2) in _merges)
            {
                x.WriteStartElement("mergeCell");
                x.WriteAttributeString("ref", XlsxText.CellRef(r1, c1) + ":" + XlsxText.CellRef(r2, c2));
                x.WriteEndElement();
            }

            x.WriteEndElement();
        }

        x.WriteStartElement("pageMargins");
        x.WriteAttributeString("left", "0.7");
        x.WriteAttributeString("right", "0.7");
        x.WriteAttributeString("top", "0.75");
        x.WriteAttributeString("bottom", "0.75");
        x.WriteAttributeString("header", "0.3");
        x.WriteAttributeString("footer", "0.3");
        x.WriteEndElement();

        x.WriteEndElement(); // worksheet
        x.WriteEndDocument();
        x.Dispose();
        _closed = true;
    }

    /// <summary>Fermeture sur erreur : la partie est abandonnée en l'état.</summary>
    internal void Abort()
    {
        if (_closed) return;
        _closed = true;
        _xml.Dispose();
    }
}

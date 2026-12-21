using System.Text;

namespace PacketWatch.Core.Export.Xlsx;

/// <summary>Espaces de noms, types de contenu et limites de SpreadsheetML.</summary>
internal static class XlsxNames
{
    internal const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    internal const string Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    internal const string PackageRel = "http://schemas.openxmlformats.org/package/2006/relationships";
    internal const string ContentTypes = "http://schemas.openxmlformats.org/package/2006/content-types";

    internal const string RelOfficeDocument = Rel + "/officeDocument";
    internal const string RelWorksheet = Rel + "/worksheet";
    internal const string RelStyles = Rel + "/styles";
    internal const string RelExtended = Rel + "/extended-properties";
    internal const string RelCore = "http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties";

    internal const string CtRels = "application/vnd.openxmlformats-package.relationships+xml";
    internal const string CtXml = "application/xml";
    internal const string CtWorkbook = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml";
    internal const string CtWorksheet = "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml";
    internal const string CtStyles = "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml";
    internal const string CtCore = "application/vnd.openxmlformats-package.core-properties+xml";
    internal const string CtExtended = "application/vnd.openxmlformats-officedocument.extended-properties+xml";
}

/// <summary>Limites d'Excel respectées par l'écrivain.</summary>
public static class XlsxLimits
{
    public const int MaxRows = 1_048_576;
    public const int MaxColumns = 16_384;
    /// <summary>Caractères au plus dans une cellule (au-delà : texte tronqué).</summary>
    public const int MaxCellChars = 32_767;
    public const int MaxSheetNameChars = 31;
    public const double MaxColumnWidth = 255;
}

/// <summary>Échappements et noms (lot 20).</summary>
internal static class XlsxText
{
    /// <summary>
    /// Texte de cellule sûr pour XML et pour Excel : caractères de contrôle interdits en XML → <c>_xHHHH_</c>
    /// (décodé par Excel), « _xHHHH_ » littéral protégé par <c>_x005F_</c>, demi-paire de substitution isolée → U+FFFD,
    /// tronqué à <see cref="XlsxLimits.MaxCellChars"/>. Renvoie l'instance d'origine si rien ne change.
    /// </summary>
    internal static string CellText(string value)
    {
        if (value.Length > XlsxLimits.MaxCellChars)
        {
            var cut = XlsxLimits.MaxCellChars;
            if (char.IsHighSurrogate(value[cut - 1])) cut--;
            value = value[..cut];
        }

        var i = 0;
        for (; i < value.Length; i++)
        {
            if (NeedsWork(value, i)) break;
        }

        if (i == value.Length) return value;

        var sb = new StringBuilder(value.Length + 16);
        sb.Append(value, 0, i);
        for (; i < value.Length; i++)
        {
            var c = value[i];
            if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                sb.Append(c).Append(value[i + 1]);
                i++;
            }
            else if (char.IsSurrogate(c) || c is '￾' or '￿')
            {
                sb.Append('�');
            }
            else if (IsXmlControl(c))
            {
                sb.Append("_x").Append(((int)c).ToString("X4", System.Globalization.CultureInfo.InvariantCulture)).Append('_');
            }
            else if (c == '_' && IsEscapeSequence(value, i))
            {
                sb.Append("_x005F_");
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    private static bool NeedsWork(string s, int i)
    {
        var c = s[i];
        if (c < ' ') return IsXmlControl(c);
        if (c == '_') return IsEscapeSequence(s, i);
        if (char.IsHighSurrogate(c)) return i + 1 >= s.Length || !char.IsLowSurrogate(s[i + 1]);
        if (char.IsLowSurrogate(c)) return i == 0 || !char.IsHighSurrogate(s[i - 1]);
        return c is '￾' or '￿';
    }

    private static bool IsXmlControl(char c) => c < ' ' && c is not ('\t' or '\n' or '\r');

    /// <summary>« _x » suivi de 4 chiffres hexadécimaux et « _ » : Excel le décoderait.</summary>
    private static bool IsEscapeSequence(string s, int i)
    {
        if (i + 6 >= s.Length || s[i + 1] is not ('x' or 'X') || s[i + 6] != '_') return false;
        for (var k = i + 2; k < i + 6; k++)
        {
            if (!char.IsAsciiHexDigit(s[k])) return false;
        }

        return true;
    }

    /// <summary>Espaces en tête / fin ou retour à la ligne : <c>xml:space="preserve"</c> nécessaire.</summary>
    internal static bool NeedsPreserve(string s) =>
        s.Length > 0 && (char.IsWhiteSpace(s[0]) || char.IsWhiteSpace(s[^1]) || s.AsSpan().IndexOfAny('\n', '\r', '\t') >= 0);

    /// <summary>
    /// Nom d'onglet valide : caractères <c>[]:*?/\</c> et de contrôle → « _ », apostrophes de bord retirées,
    /// 31 caractères au plus, vide → <paramref name="fallback"/>.
    /// </summary>
    internal static string SheetName(string? name, string fallback)
    {
        var sb = new StringBuilder(name?.Length ?? 0);
        foreach (var c in name ?? "")
        {
            sb.Append(c is '[' or ']' or ':' or '*' or '?' or '/' or '\\' || char.IsControl(c) ? '_' : c);
        }

        var s = sb.ToString().Trim().Trim('\'').Trim();
        if (s.Length == 0) s = fallback;
        return Truncate(s, XlsxLimits.MaxSheetNameChars);
    }

    internal static string Truncate(string s, int max)
    {
        if (s.Length <= max) return s;
        var cut = max;
        if (char.IsHighSurrogate(s[cut - 1])) cut--;
        return s[..cut].TrimEnd();
    }

    /// <summary>Lettres de colonne (1 → A, 27 → AA, 16384 → XFD) écrites dans <paramref name="dest"/>.</summary>
    internal static int ColumnLetters(int column, Span<char> dest)
    {
        Span<char> tmp = stackalloc char[3];
        var n = 0;
        while (column > 0)
        {
            var rem = (column - 1) % 26;
            tmp[n++] = (char)('A' + rem);
            column = (column - 1) / 26;
        }

        for (var k = 0; k < n; k++) dest[k] = tmp[n - 1 - k];
        return n;
    }

    internal static string ColumnName(int column)
    {
        Span<char> buf = stackalloc char[3];
        return new string(buf[..ColumnLetters(column, buf)]);
    }

    internal static string CellRef(int row, int column) =>
        ColumnName(column) + row.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Référence absolue d'une plage, onglet compris : <c>'Données'!$A$1:$Q$10</c>.</summary>
    internal static string AbsoluteRange(string sheet, int firstRow, int firstColumn, int lastRow, int lastColumn)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        return $"'{sheet.Replace("'", "''", StringComparison.Ordinal)}'!${ColumnName(firstColumn)}${firstRow.ToString(inv)}:${ColumnName(lastColumn)}${lastRow.ToString(inv)}";
    }
}

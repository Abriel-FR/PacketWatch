using System.IO.Compression;

namespace PacketWatch.Core.Export.Xlsx;

/// <summary>Largeur d'une plage de colonnes (1-based, bornes incluses), en caractères comme dans Excel.</summary>
public sealed record XlsxColumn(int First, int Last, double Width)
{
    public XlsxColumn(int column, double width) : this(column, column, width)
    {
    }
}

/// <summary>Filtre automatique : ligne d'en-tête et colonnes ; la plage s'étend jusqu'à la dernière ligne écrite.</summary>
/// <param name="HeaderRow">Ligne des titres (1-based).</param>
/// <param name="FirstColumn">Première colonne filtrée.</param>
/// <param name="LastColumn">Dernière colonne ; <c>null</c> = dernière colonne écrite de l'onglet.</param>
public sealed record XlsxAutoFilter(int HeaderRow = 1, int FirstColumn = 1, int? LastColumn = null);

/// <summary>Mise en page d'un onglet, fixée à sa création (elle précède les données dans le XML).</summary>
public sealed record XlsxSheetOptions
{
    public IReadOnlyList<XlsxColumn> Columns { get; init; } = [];
    /// <summary>Lignes figées en haut (volets).</summary>
    public int FreezeRows { get; init; }
    /// <summary>Colonnes figées à gauche (volets).</summary>
    public int FreezeColumns { get; init; }
    public XlsxAutoFilter? AutoFilter { get; init; }
    /// <summary>Quadrillage d'Excel affiché (masqué pour une grille colorée, par exemple).</summary>
    public bool ShowGridLines { get; init; } = true;
    /// <summary>Couleur de l'onglet (RVB sans « # »), facultative.</summary>
    public string? TabColor { get; init; }

    public static XlsxSheetOptions Default { get; } = new();
}

/// <summary>Réglages du classeur.</summary>
public sealed record XlsxWriterOptions
{
    /// <summary>
    /// Optimal par défaut. Mesuré au lot 20 sur 1 M de cellules (conteneur Linux) : Fastest 0,6 s / 3,9 Mo,
    /// Optimal 0,9 s / 2,7 Mo, SmallestSize 3,6 s / 2,8 Mo.
    /// </summary>
    public CompressionLevel Compression { get; init; } = CompressionLevel.Optimal;
    /// <summary>Auteur et application des propriétés du document.</summary>
    public string Creator { get; init; } = "PacketWatch";
    /// <summary>Date de création ; maintenant si <c>null</c>.</summary>
    public DateTimeOffset? Created { get; init; }

    public static XlsxWriterOptions Default { get; } = new();
}

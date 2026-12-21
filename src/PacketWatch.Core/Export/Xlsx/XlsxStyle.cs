using PacketWatch.Core.Classification;

namespace PacketWatch.Core.Export.Xlsx;

/// <summary>
/// Styles de cellule de la feuille de styles fixe (lot 20). La valeur est l'index <c>s</c> de la cellule
/// (<c>cellXfs</c>) : ne jamais réordonner, ajouter en fin d'énumération.
/// </summary>
public enum XlsxStyle
{
    Default = 0,
    Bold,
    /// <summary>Titre : gras, 14 pt.</summary>
    Title,
    /// <summary>En-tête de tableau : gras, fond gris clair, filet bas, retour à la ligne, centré verticalement.</summary>
    Header,
    /// <summary>Texte secondaire gris.</summary>
    Muted,
    /// <summary>Texte long : retour à la ligne, aligné en haut.</summary>
    Wrap,
    /// <summary>Entier avec séparateur de milliers (<c># ##0</c> en français).</summary>
    Integer,
    /// <summary>Une décimale (<c>0,0</c>).</summary>
    Decimal1,
    /// <summary>Deux décimales (<c>0,00</c>).</summary>
    Decimal2,
    /// <summary>Pourcentage à deux décimales (<c>0,00 %</c>) : la valeur est une fraction (0,0064 → 0,64 %).</summary>
    Percent2,
    /// <summary>Date et heure à la milliseconde : <c>jj/mm/aaaa hh:mm:ss,000</c> dans Excel FR.</summary>
    DateTimeMs,
    /// <summary>Date et heure à la seconde : <c>jj/mm/aaaa hh:mm:ss</c>.</summary>
    DateTime,
    /// <summary>Heure seule : <c>hh:mm:ss</c>.</summary>
    Time,
    /// <summary>Durée au-delà de 24 h : <c>[h]:mm:ss</c> (valeur en jours).</summary>
    Duration,
    /// <summary>Case de la grille « bon » (fond vert de la légende, centré).</summary>
    Good,
    Medium,
    Bad,
    Lost,
    /// <summary>Saut muet (fond gris de la légende, texte blanc).</summary>
    Silent,
    /// <summary>Coupure / pause (fond gris clair des marquages).</summary>
    Gap,
    /// <summary>Texte gras de la couleur « bon » (indicateur de stabilité).</summary>
    GoodText,
    MediumText,
    BadText,
    LostText,
    /// <summary>Ligne de marquage de la grille du rapport (pause, coupure) : fond « Gap », texte gras aligné à gauche. Lot 21.</summary>
    GapLabel,
    /// <summary>
    /// Ligne de marquage d'un événement du poste (grille du récap, couloirs du multi-cibles) : fond bleu #58A6FF des marquages
    /// de l'appli, texte gras sombre aligné à gauche. Lot 31.
    /// </summary>
    HostLabel,
}

/// <summary>Couleurs de la légende (RVB sans « # »), identiques à <c>App.axaml</c> (sauf <see cref="MediumOnWhite"/>).</summary>
public static class XlsxColors
{
    public const string Good = "3FB950";
    public const string Medium = "F2E03D";
    /// <summary>Jaune foncé pour le texte « moyen » sur fond blanc : le jaune vif y serait illisible.</summary>
    public const string MediumOnWhite = "D29922";
    public const string Bad = "F0883E";
    public const string Lost = "F85149";
    public const string Silent = "6E7681";
    public const string Gap = "8B949E";
    /// <summary>Événement du poste (marquage bleu de la grille, lot 28). Ajouté au lot 31.</summary>
    public const string Host = "58A6FF";
    /// <summary>Texte sur les fonds colorés.</summary>
    public const string Ink = "0D1117";
    public const string White = "FFFFFF";
    public const string HeaderFill = "E8EAED";
    public const string Border = "8B949E";
}

/// <summary>Correspondances avec les catégories du Core.</summary>
public static class XlsxStyles
{
    /// <summary>Style de case de grille d'une catégorie (<see cref="SignalLevel.Pending"/> → <see cref="XlsxStyle.Default"/>).</summary>
    public static XlsxStyle ForLevel(SignalLevel level) => level switch
    {
        SignalLevel.Good => XlsxStyle.Good,
        SignalLevel.Medium => XlsxStyle.Medium,
        SignalLevel.Bad => XlsxStyle.Bad,
        SignalLevel.Lost => XlsxStyle.Lost,
        SignalLevel.Silent => XlsxStyle.Silent,
        _ => XlsxStyle.Default,
    };

    /// <summary>Style de texte coloré d'une catégorie (<see cref="SignalLevel.Silent"/> → <see cref="XlsxStyle.Muted"/>).</summary>
    public static XlsxStyle TextForLevel(SignalLevel level) => level switch
    {
        SignalLevel.Good => XlsxStyle.GoodText,
        SignalLevel.Medium => XlsxStyle.MediumText,
        SignalLevel.Bad => XlsxStyle.BadText,
        SignalLevel.Lost => XlsxStyle.LostText,
        SignalLevel.Silent => XlsxStyle.Muted,
        _ => XlsxStyle.Default,
    };
}

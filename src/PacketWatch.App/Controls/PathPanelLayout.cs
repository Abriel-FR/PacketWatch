namespace PacketWatch.App.Controls;

/// <summary>
/// Lot 19 (§F2 du plan V2.1) : dimensions du séparateur grille / chemin et nombre de tours affichés par les
/// mini-grilles selon la largeur du panneau. Calculs purs (testés) ; les constantes reprennent
/// <c>MainWindow.axaml</c> et <c>PathPanel.axaml</c> — à modifier ensemble.
/// </summary>
internal static class PathPanelLayout
{
    /// <summary>Largeur du panneau au lancement et au double-clic sur le séparateur.</summary>
    public const double DefaultPanelWidth = 600;

    /// <summary>Largeur minimale de la colonne de la grille de signal.</summary>
    public const double MinGridWidth = 360;

    /// <summary>Colonne du séparateur (zone de prise ; l'écart visuel entre les deux cadres reste de 12 px).</summary>
    public const double SplitterWidth = 12;

    /// <summary>Marges de la fenêtre autour des onglets (<c>Panel Margin="12,6,12,12"</c>).</summary>
    public const double WindowHorizontalMargins = 24;

    /// <summary>Largeur minimale historique de la fenêtre (panneau masqué).</summary>
    public const double BaseWindowMinWidth = 720;

    /// <summary>Cadre du panneau → zone des sauts : bordure 1 + 1, marge intérieure 14 + 14.</summary>
    public const double PanelChrome = 2 + 28;

    /// <summary>Zone des sauts → contenu d'une ligne : réserve de la barre de défilement 14, marge de la ligne 6 + 6.</summary>
    public const double RowChrome = 14 + 12;

    /// <summary>Colonnes fixes d'une ligne : n° 22, Moy. 52, Perte 48, plus 4 espacements de 10.</summary>
    public const double FixedColumns = 22 + 52 + 48 + 4 * 10;

    /// <summary>Largeur visée de la colonne « Équipement » : 30 % de la ligne, entre ces bornes.</summary>
    public const double EquipmentShare = 0.30;
    public const double EquipmentMinWidth = 150;
    public const double EquipmentMaxWidth = 320;

    /// <summary>Colonne « Équipement » la plus étroite admise (adresse IPv4 complète en police de 13).</summary>
    public const double EquipmentHardMinWidth = 110;

    /// <summary>Taille de police des mini-grilles (<c>PathPanel.axaml</c>).</summary>
    public const double MiniGridFontSize = 13;

    /// <summary>Plafond de tours affichés (panneau très large).</summary>
    public const int MaxRounds = 600;

    /// <summary>
    /// Tours affichés par les mini-grilles pour une zone des sauts de largeur <paramref name="hopsWidth"/>,
    /// au moins <paramref name="minRounds"/> (30 par défaut, <c>PathOptions.DisplayedRounds</c>).
    /// </summary>
    public static int Rounds(double hopsWidth, double cellWidth, int minRounds)
    {
        minRounds = Math.Clamp(minRounds, 1, MaxRounds);
        if (!(cellWidth > 0) || !(hopsWidth > 0) || double.IsInfinity(hopsWidth)) return minRounds;

        var row = hopsWidth - RowChrome;
        var equipment = Math.Clamp(row * EquipmentShare, EquipmentMinWidth, EquipmentMaxWidth);
        var free = row - FixedColumns - equipment;
        var n = free > 0 ? (int)Math.Floor(free / cellWidth + 1e-6) : 0;
        return Math.Clamp(n, minRounds, MaxRounds);
    }

    /// <summary>Largeur minimale du panneau : <paramref name="minRounds"/> tours et une colonne « Équipement » lisible.</summary>
    public static double MinPanelWidth(double cellWidth, int minRounds)
    {
        if (!(cellWidth > 0)) cellWidth = 8;
        return Math.Ceiling(PanelChrome + RowChrome + FixedColumns + EquipmentHardMinWidth
                            + Math.Clamp(minRounds, 1, MaxRounds) * cellWidth);
    }

    /// <summary>
    /// Largeur effective du panneau : la largeur choisie à la souris, ramenée entre le minimum du panneau et ce que
    /// laisse la grille (<see cref="MinGridWidth"/>) dans une zone de <paramref name="areaWidth"/>.
    /// Zone trop étroite pour les deux minimums : le panneau garde son minimum (la fenêtre est elle-même bornée,
    /// voir <see cref="MinWindowWidth"/>).
    /// </summary>
    public static double ClampPanelWidth(double preferred, double areaWidth, double minPanel)
    {
        if (double.IsNaN(preferred) || preferred <= 0) preferred = DefaultPanelWidth;
        var max = areaWidth > 0 && !double.IsInfinity(areaWidth)
            ? areaWidth - SplitterWidth - MinGridWidth
            : double.PositiveInfinity;
        return Math.Round(Math.Max(minPanel, Math.Min(preferred, max)));
    }

    /// <summary>Largeur minimale de la fenêtre : panneau affiché → grille et panneau à leur minimum.</summary>
    public static double MinWindowWidth(bool panelShown, double minPanel) =>
        panelShown
            ? Math.Max(BaseWindowMinWidth, Math.Ceiling(WindowHorizontalMargins + MinGridWidth + SplitterWidth + minPanel))
            : BaseWindowMinWidth;
}

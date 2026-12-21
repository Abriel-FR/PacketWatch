using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using PacketWatch.App.ViewModels;
using PacketWatch.Core.Classification;

namespace PacketWatch.App.Controls;

/// <summary>
/// Mini-grille d'un saut du chemin (§V2.2.2) : derniers tours (30 au moins, davantage si le panneau est élargi,
/// lot 19), mêmes symboles, couleurs et police que <see cref="SignalGrid"/>. Survol d'un symbole : heure, latence ou cause.
/// </summary>
/// <remarks>Largeur = nombre de cases de <see cref="Cells"/>, sinon <see cref="Columns"/> (titres de colonnes).</remarks>
public sealed class PathMiniGrid : Control
{
    public static readonly StyledProperty<PathCells?> CellsProperty =
        AvaloniaProperty.Register<PathMiniGrid, PathCells?>(nameof(Cells));

    public static readonly StyledProperty<FontFamily> FontFamilyProperty =
        TextElement.FontFamilyProperty.AddOwner<PathMiniGrid>();

    public static readonly StyledProperty<double> FontSizeProperty =
        TextElement.FontSizeProperty.AddOwner<PathMiniGrid>();

    /// <summary>Nombre de colonnes réservées sans <see cref="Cells"/> (titres de colonnes, alignement des sauts).</summary>
    public static readonly StyledProperty<int> ColumnsProperty =
        AvaloniaProperty.Register<PathMiniGrid, int>(nameof(Columns), 30);

    private GridBrushes _brushes = GridBrushes.Fallback;
    private Typeface? _typeface;
    private double _cellWidth;
    private double _lineHeight;
    private int _hover = -1;

    static PathMiniGrid()
    {
        AffectsRender<PathMiniGrid>(CellsProperty);
        AffectsMeasure<PathMiniGrid>(FontFamilyProperty, FontSizeProperty, ColumnsProperty);
    }

    public PathMiniGrid()
    {
        ToolTip.SetShowDelay(this, 0);
    }

    public PathCells? Cells
    {
        get => GetValue(CellsProperty);
        set => SetValue(CellsProperty, value);
    }

    public FontFamily FontFamily
    {
        get => GetValue(FontFamilyProperty);
        set => SetValue(FontFamilyProperty, value);
    }

    public double FontSize
    {
        get => GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    public int Columns
    {
        get => GetValue(ColumnsProperty);
        set => SetValue(ColumnsProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _brushes = GridBrushes.From(this);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == FontFamilyProperty || change.Property == FontSizeProperty)
            _typeface = null;
        else if (change.Property == CellsProperty)
        {
            // Lot 19 : largeur modifiée seulement si le nombre de cases change (glisser du séparateur), pas à chaque tour.
            if (CellCount(change.GetOldValue<PathCells?>()) != CellCount(change.GetNewValue<PathCells?>())) InvalidateMeasure();
            UpdateTip();
        }
    }

    private int CellCount(PathCells? cells) => cells is { Length: > 0 } c ? c.Length : Columns;

    /// <summary>Largeur d'une case (police à chasse fixe), pour le calcul du nombre de tours (lot 19).</summary>
    public static double CellWidth(FontFamily fontFamily, double fontSize)
    {
        var probe = new FormattedText("0000000000", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(fontFamily), fontSize, Brushes.White);
        return probe.WidthIncludingTrailingWhitespace / 10;
    }

    private void EnsureMetrics()
    {
        if (_typeface is not null) return;
        _typeface = new Typeface(FontFamily);
        var probe = new FormattedText("0000000000", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            _typeface.Value, FontSize, Brushes.White);
        _cellWidth = probe.WidthIncludingTrailingWhitespace / 10;
        _lineHeight = probe.Height;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        EnsureMetrics();
        return new Size(Math.Ceiling(_cellWidth * CellCount(Cells)), Math.Ceiling(_lineHeight + 4));
    }

    public override void Render(DrawingContext context)
    {
        EnsureMetrics();
        var size = Bounds.Size;
        context.FillRectangle(Brushes.Transparent, new Rect(size));   // toute la surface réagit au survol
        if (Cells is not { Length: > 0 } cells) return;

        var y = Math.Round((size.Height - _lineHeight) / 2);
        var chars = new char[cells.Length];
        var levels = new SignalLevel[cells.Length];
        for (var i = 0; i < cells.Length; i++)
        {
            var level = cells.Samples[i] is { } s ? s.Level : SignalLevel.Pending;
            levels[i] = level;
            chars[i] = SignalSymbols.ToChar(level);
            if (level == SignalLevel.Lost)
                context.FillRectangle(_brushes.LostCell, new Rect(i * _cellWidth, y, _cellWidth, _lineHeight));
        }

        if (_hover >= 0 && _hover < cells.Length)
            context.FillRectangle(_brushes.HoverCell, new Rect(_hover * _cellWidth - 1, 0, _cellWidth + 2, size.Height));

        var text = new FormattedText(new string(chars), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            _typeface!.Value, FontSize, _brushes.Good);
        for (var i = 0; i < levels.Length;)
        {
            var j = i + 1;
            while (j < levels.Length && levels[j] == levels[i]) j++;
            if (levels[i] is not (SignalLevel.Good or SignalLevel.Pending))
                text.SetForegroundBrush(_brushes.ForLevel(levels[i]), i, j - i);
            i = j;
        }

        context.DrawText(text, new Point(0, y));
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        EnsureMetrics();
        var x = e.GetPosition(this).X;
        var column = _cellWidth > 0 ? (int)Math.Floor(x / _cellWidth) : -1;
        if (column != _hover)
        {
            _hover = column;
            UpdateTip();
            InvalidateVisual();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hover = -1;
        ToolTip.SetIsOpen(this, false);
        InvalidateVisual();
    }

    /// <summary>Infobulle du symbole survolé (mise à jour aussi à chaque tour, la grille défilant d'une case).</summary>
    private void UpdateTip()
    {
        if (_hover < 0 || Cells?.Describe(_hover) is not { } d)
        {
            ToolTip.SetTip(this, null);
            ToolTip.SetIsOpen(this, false);
            return;
        }

        ToolTip.SetTip(this, d.Title + Environment.NewLine + d.Detail);
        if (IsPointerOver) ToolTip.SetIsOpen(this, true);
    }
}

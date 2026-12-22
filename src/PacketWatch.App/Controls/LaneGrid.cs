using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Multi;
using PacketWatch.Core.Session;

namespace PacketWatch.App.Controls;

/// <summary>
/// Lot 30 (maquette planche 2) : couloirs du multi-cibles. Un bloc par ligne de <see cref="SignalGridLayout"/> (60 tours,
/// moins si la zone est étroite), une ligne par couloir aux mêmes colonnes, mêmes symboles et couleurs que la grille,
/// marquages communs (pause, réseau, poste) entre les blocs. Suit la fin tant que l'utilisateur n'a pas remonté
/// (molette) ; infobulle par case (heure, latence ou cause).
/// </summary>
public sealed class LaneGrid : Control
{
    public static readonly StyledProperty<IMultiTargetSession?> SessionProperty =
        AvaloniaProperty.Register<LaneGrid, IMultiTargetSession?>(nameof(Session));

    /// <summary>Dernier instantané affiché par l'onglet : chaque nouvelle valeur relit les tours.</summary>
    public static readonly StyledProperty<MultiSnapshot?> SnapshotProperty =
        AvaloniaProperty.Register<LaneGrid, MultiSnapshot?>(nameof(Snapshot));

    public static readonly StyledProperty<FontFamily> FontFamilyProperty =
        TextElement.FontFamilyProperty.AddOwner<LaneGrid>();

    public static readonly StyledProperty<double> FontSizeProperty =
        TextElement.FontSizeProperty.AddOwner<LaneGrid>();

    private const double ScrollBarWidth = 6;
    private const double BlockGap = 8;

    private readonly LaneGridModel _model = new();
    private GridBrushes _brushes = GridBrushes.Fallback;
    private double[] _tops = [];
    private double _contentHeight;
    private double _offset;
    private bool _follow = true;
    private int _builtVersion = -1;
    private int _builtLanes = -1;
    private (int Row, int Lane, int Column) _hover = (-1, -1, -1);

    // Mesures (police monospace).
    private Typeface _typeface;
    private double _size = 14;
    private double _cell = 8;
    private double _line = 16;
    private double _rowH = 19;
    private double _gap = 6;
    private double _clockW;
    private double _nameW;

    static LaneGrid()
    {
        AffectsRender<LaneGrid>(SessionProperty, SnapshotProperty);
        FocusableProperty.OverrideDefaultValue<LaneGrid>(true);
        ClipToBoundsProperty.OverrideDefaultValue<LaneGrid>(true);
    }

    public LaneGrid()
    {
        ToolTip.SetShowDelay(this, 250);
    }

    public IMultiTargetSession? Session
    {
        get => GetValue(SessionProperty);
        set => SetValue(SessionProperty, value);
    }

    public MultiSnapshot? Snapshot
    {
        get => GetValue(SnapshotProperty);
        set => SetValue(SnapshotProperty, value);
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

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SessionProperty)
        {
            _model.Attach(Session);
            _follow = true;
            _offset = 0;
            _builtVersion = -1;
            Refresh();
        }
        else if (change.Property == SnapshotProperty)
        {
            Refresh();
        }
        else if (change.Property == FontFamilyProperty || change.Property == FontSizeProperty)
        {
            Measure();
            Reflow(force: true);
        }
        else if (change.Property == BoundsProperty)
        {
            Reflow(force: false);
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _brushes = GridBrushes.From(this);
        Measure();
        Refresh();
    }

    private void Measure()
    {
        _typeface = new Typeface(FontFamily);
        _size = FontSize > 0 ? FontSize : 14;
        var probe = Text("0000000000", Brushes.White);
        _cell = probe.WidthIncludingTrailingWhitespace / 10;
        _line = probe.Height;
        _rowH = Math.Ceiling(_line + 3);
        _gap = Math.Round(_cell * 0.7);
        _clockW = _cell * 10;
    }

    private FormattedText Text(string text, IBrush brush, double? size = null) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _typeface, size ?? _size, brush);

    private double SmallSize => Math.Max(9, Math.Round(_size * 0.8));

    private double GridLeft => _clockW + _nameW;

    private double ColumnX(int column) => GridLeft + column * _cell + column / SignalGridLayout.GroupSize * _gap;

    private double HeaderHeight => Math.Ceiling(_rowH + 6);

    /// <summary>Groupes de 10 tours qui tiennent dans la largeur (1 à 6), comme la grille du lot 19.</summary>
    private int GroupsThatFit(double width)
    {
        var groupWidth = _cell * SignalGridLayout.GroupSize + _gap;
        return Math.Clamp((int)Math.Floor((width - GridLeft - ScrollBarWidth - _cell + _gap) / groupWidth), 1, SignalGridLayout.GroupsPerRow);
    }

    private void Reflow(bool force)
    {
        if (Bounds.Width <= 0) return;
        var groups = GroupsThatFit(Bounds.Width);
        if (_model.Layout.SetRowSymbols(groups * SignalGridLayout.GroupSize) || force)
        {
            _builtVersion = -1;
            Refresh();
        }
    }

    private void Refresh()
    {
        try
        {
            if (_model.Session is null)
            {
                _tops = [];
                _contentHeight = 0;
                InvalidateVisual();
                return;
            }

            var changed = _model.Update(Snapshot);
            UpdateNameWidth();
            if (changed || _builtVersion != _model.Layout.Version || _builtLanes != _model.Lanes.Count) Relayout();
            InvalidateVisual();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("PacketWatch UI : couloirs : {0}", ex);
        }
    }

    private void UpdateNameWidth()
    {
        var max = 0.0;
        foreach (var l in _model.Lanes)
        {
            var w = Text(Short(l.Lane.Label), Brushes.White, SmallSize).Width;
            if (w > max) max = w;
        }
        var width = Math.Ceiling(Math.Min(max, _cell * 16) + _cell);
        if (Math.Abs(width - _nameW) > 0.5)
        {
            _nameW = width;
            Reflow(force: false);
        }
    }

    private static string Short(string label) => label.Length <= 18 ? label : label[..17] + "…";

    private void Relayout()
    {
        var layout = _model.Layout;
        var lanes = Math.Max(1, _model.Lanes.Count);
        if (_tops.Length < layout.RowCount + 1) _tops = new double[Math.Max(16, (layout.RowCount + 1) * 2)];
        var y = HeaderHeight;
        for (var r = 0; r < layout.RowCount; r++)
        {
            _tops[r] = y;
            y += layout[r].Kind == GridRowKind.Data ? lanes * _rowH + BlockGap : _rowH + 2;
        }
        _tops[layout.RowCount] = y;
        _contentHeight = y;
        _builtVersion = layout.Version;
        _builtLanes = _model.Lanes.Count;
        var max = MaxOffset;
        _offset = _follow ? max : Math.Min(_offset, max);
    }

    private double MaxOffset => Math.Max(0, _contentHeight - Bounds.Height);

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var max = MaxOffset;
        _offset = Math.Clamp(_offset - e.Delta.Y * _rowH * 3, 0, max);
        _follow = _offset >= max - 1;
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var hit = HitTest(e.GetPosition(this));
        if (hit == _hover) return;
        _hover = hit;
        string? tip = null;
        try
        {
            if (hit.Row >= 0)
            {
                ref readonly var row = ref _model.Layout[hit.Row];
                if (row.Kind == GridRowKind.Data && hit.Lane >= 0 && hit.Column >= 0 && hit.Column < row.Length)
                    tip = _model.CellTooltip(_model.Lanes[hit.Lane], row.Start + hit.Column);
                else if (row.Kind != GridRowKind.Data && _model.Info is { } info && _model.Session is { } s)
                    tip = SignalGridText.MarkerTooltip(_model.Layout, row, info, s.State) is var (title, detail)
                        ? detail is null ? title : title + "\n" + detail
                        : null;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("PacketWatch UI : infobulle des couloirs : {0}", ex);
        }

        ToolTip.SetTip(this, tip);
        ToolTip.SetIsOpen(this, tip is not null);
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hover = (-1, -1, -1);
        ToolTip.SetIsOpen(this, false);
        InvalidateVisual();
    }

    private (int Row, int Lane, int Column) HitTest(Point p)
    {
        var layout = _model.Layout;
        if (_model.Session is null || layout.RowCount == 0) return (-1, -1, -1);
        var y = p.Y + _offset;
        var r = FindRow(y);
        if (r < 0) return (-1, -1, -1);
        if (layout[r].Kind != GridRowKind.Data) return (r, -1, -1);
        var lane = (int)Math.Floor((y - _tops[r]) / _rowH);
        if (lane < 0 || lane >= _model.Lanes.Count) return (-1, -1, -1);
        for (var c = 0; c < layout.RowSymbols; c++)
        {
            var x = ColumnX(c);
            if (p.X >= x && p.X < x + _cell) return (r, lane, c);
        }
        return (r, lane, -1);
    }

    private int FindRow(double y)
    {
        var count = _model.Layout.RowCount;
        int lo = 0, hi = count - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            if (y < _tops[mid]) hi = mid - 1;
            else if (y >= _tops[mid + 1]) lo = mid + 1;
            else return mid;
        }
        return -1;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        try
        {
            RenderCore(context);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("PacketWatch UI : rendu des couloirs : {0}", ex);
        }
    }

    private void RenderCore(DrawingContext context)
    {
        var b = _brushes;
        var width = Bounds.Width;
        if (_model.Session is not { } session || _model.Info is not { } info || _model.Lanes.Count == 0)
        {
            var hint = Text(_model.Session is null ? Lang.T("Les couloirs s'affichent au démarrage du diagnostic.", "The lanes appear when the diagnostic starts.") : Lang.T("En attente du premier tour…", "Waiting for the first round…"),
                            b.Muted, SmallSize);
            context.DrawText(hint, new Point(4, 6));
            return;
        }

        var layout = _model.Layout;
        DrawRuler(context, b, session.Options.Probe.IntervalMs, width);

        using (context.PushClip(new Rect(0, HeaderHeight, width, Math.Max(0, Bounds.Height - HeaderHeight))))
        {
            var top = _offset + HeaderHeight;
            var bottom = _offset + Bounds.Height;
            var first = Math.Max(0, FindRow(top));
            Span<char> chars = stackalloc char[SignalGridLayout.SymbolsPerRow];
            Span<SignalLevel> levels = stackalloc SignalLevel[SignalGridLayout.SymbolsPerRow];
            for (var r = first; r < layout.RowCount && _tops[r] < bottom; r++)
            {
                ref readonly var row = ref layout[r];
                var y = _tops[r] - _offset;
                if (row.Kind == GridRowKind.Data) DrawBlock(context, b, r, row, y, chars, levels);
                else DrawMarker(context, b, layout, row, info, session.State, y);
            }
        }

        // Indicateur de défilement.
        if (_contentHeight > Bounds.Height && Bounds.Height > HeaderHeight)
        {
            var track = Bounds.Height - HeaderHeight;
            var h = Math.Max(20, track * Bounds.Height / _contentHeight);
            var y = HeaderHeight + (track - h) * (_offset / Math.Max(1, MaxOffset));
            context.FillRectangle(b.Thumb, new Rect(width - ScrollBarWidth, y, ScrollBarWidth - 1, h), 2);
        }
    }

    private void DrawRuler(DrawingContext context, GridBrushes b, int intervalMs, double width)
    {
        var y = Math.Round((HeaderHeight - _line * SmallSize / _size) / 2);
        context.DrawText(Text(Lang.T("Début", "Start"), b.Muted, SmallSize), new Point(0, y));
        context.DrawText(Text(Lang.T("Cible", "Target"), b.Muted, SmallSize), new Point(_clockW, y));
        var groups = _model.Layout.RowGroups;
        for (var g = 0; g < groups; g++)
            context.DrawText(Text(SignalGridText.RulerLabel(g, intervalMs), b.Muted, SmallSize),
                             new Point(ColumnX(g * SignalGridLayout.GroupSize), y));
        var lineY = HeaderHeight - 0.5;
        context.DrawLine(b.RulerPen, new Point(0, lineY), new Point(width - ScrollBarWidth, lineY));
    }

    private void DrawBlock(DrawingContext context, GridBrushes b, int index, in GridRow row, double top,
                           Span<char> chars, Span<SignalLevel> levels)
    {
        var dy = Math.Round((_rowH - _line) / 2);
        context.DrawText(Text(_model.BlockClock(row.Start), b.Muted), new Point(0, top + dy));
        for (var l = 0; l < _model.Lanes.Count; l++)
        {
            var lane = _model.Lanes[l];
            var y = top + l * _rowH;
            var name = Text(Short(lane.Lane.Label), lane.Address is null ? b.Muted : b.Text, SmallSize);
            context.DrawText(name, new Point(_clockW, y + Math.Round((_rowH - name.Height) / 2)));

            var c = chars[..row.Length];
            var lv = levels[..row.Length];
            _model.Fill(lane, row.Start, c, lv);

            // Fond rouge léger sous les pertes, puis survol.
            for (var i = 0; i < row.Length; i++)
            {
                if (lv[i] != SignalLevel.Lost) continue;
                var j = i;
                while (j + 1 < row.Length && lv[j + 1] == SignalLevel.Lost) j++;
                var x0 = ColumnX(i);
                var x1 = ColumnX(j) + _cell;
                context.FillRectangle(b.LostCell, new Rect(x0, y + 1, x1 - x0, _rowH - 2));
                i = j;
            }

            if (_hover.Row == index && _hover.Lane == l && _hover.Column >= 0)
                context.FillRectangle(b.HoverCell, new Rect(ColumnX(_hover.Column) - 1, y, _cell + 2, _rowH));

            for (var g = 0; g * SignalGridLayout.GroupSize < row.Length; g++)
            {
                var start = g * SignalGridLayout.GroupSize;
                var len = Math.Min(SignalGridLayout.GroupSize, row.Length - start);
                var text = Text(new string(c.Slice(start, len)), b.Good);
                for (var i = 0; i < len;)
                {
                    var j = i + 1;
                    while (j < len && lv[start + j] == lv[start + i]) j++;
                    if (lv[start + i] is not (SignalLevel.Good or SignalLevel.Pending))
                        text.SetForegroundBrush(b.ForLevel(lv[start + i]), i, j - i);
                    i = j;
                }
                context.DrawText(text, new Point(ColumnX(start), y + dy));
            }
        }

        var sep = top + _model.Lanes.Count * _rowH + BlockGap / 2;
        context.DrawLine(new ImmutablePen(new ImmutableSolidColorBrush(Colors.White, 0.05), 1),
                         new Point(0, Math.Round(sep) + 0.5), new Point(Bounds.Width - ScrollBarWidth, Math.Round(sep) + 0.5));
    }

    private void DrawMarker(DrawingContext context, GridBrushes b, SignalGridLayout layout, in GridRow row,
                            SessionInfo info, SessionState state, double top)
    {
        var marker = layout.Markers[row.MarkerIndex];
        var brush = row.Kind == GridRowKind.Pause ? b.Muted : b.ForMarker(marker.Kind);
        var dy = Math.Round((_rowH - _line) / 2);
        context.DrawText(Text(SignalGridText.Clock(SignalGridText.At(info, marker.OffsetMs)), b.Muted), new Point(0, top + dy));
        var label = Text(SignalGridText.MarkerLabel(layout, row, info, state), brush, SmallSize);
        var x = _clockW;
        var dot = Math.Round(_cell * 0.6);
        context.FillRectangle(brush, new Rect(x, top + Math.Round((_rowH - dot) / 2), dot, dot), (float)(dot / 2));
        x += dot + _cell * 0.6;
        context.DrawText(label, new Point(x, top + Math.Round((_rowH - label.Height) / 2)));
        var lineX = x + label.Width + _cell;
        var right = ColumnX(layout.RowSymbols - 1) + _cell;
        if (lineX < right)
        {
            var y = Math.Round(top + _rowH / 2) + 0.5;
            var pen = new ImmutablePen(new ImmutableSolidColorBrush(brush is ISolidColorBrush s ? s.Color : Colors.Gray, 0.35), 1);
            context.DrawLine(pen, new Point(lineX, y), new Point(right, y));
        }
    }
}

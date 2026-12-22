using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using PacketWatch.App.Localization;
using PacketWatch.Core.Analysis;
using PacketWatch.Core.Export;
using PacketWatch.Core.Localization;

namespace PacketWatch.App.Controls;

/// <summary>
/// Latence de deux tests sur les mêmes axes, chacun depuis son propre début, avec une bande de pertes par test en dessous.
/// Survol : les valeurs des deux tests au même moment.
/// </summary>
public sealed class ComparisonChart : Control
{
    public static readonly StyledProperty<TestCurve?> ReferenceProperty =
        AvaloniaProperty.Register<ComparisonChart, TestCurve?>(nameof(Reference));

    public static readonly StyledProperty<TestCurve?> ComparedProperty =
        AvaloniaProperty.Register<ComparisonChart, TestCurve?>(nameof(Compared));

    public static readonly StyledProperty<FontFamily> FontFamilyProperty = TextElement.FontFamilyProperty.AddOwner<ComparisonChart>();

    public static readonly StyledProperty<double> FontSizeProperty = TextElement.FontSizeProperty.AddOwner<ComparisonChart>();

    private const double Left = 56, Right = 8, Top = 8, BandHeight = 10, BandGap = 6, AxisHeight = 20;
    private const int Intervals = 4;

    private IBrush _reference = Brushes.SteelBlue, _compared = Brushes.LightGray, _lost = Brushes.Red, _muted = Brushes.Gray,
        _grid = Brushes.DimGray, _band = Brushes.Black, _surface = Brushes.Black;

    private double? _hover;

    static ComparisonChart()
    {
        AffectsRender<ComparisonChart>(ReferenceProperty, ComparedProperty, FontFamilyProperty, FontSizeProperty);
    }

    public ComparisonChart()
    {
        ToolTip.SetShowDelay(this, 0);
    }

    public TestCurve? Reference
    {
        get => GetValue(ReferenceProperty);
        set => SetValue(ReferenceProperty, value);
    }

    public TestCurve? Compared
    {
        get => GetValue(ComparedProperty);
        set => SetValue(ComparedProperty, value);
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

    private int DurationMs => Math.Max(1, Math.Max(Reference?.DurationMs ?? 0, Compared?.DurationMs ?? 0));

    private double PlotWidth => Math.Max(1, Bounds.Width - Left - Right);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _reference = Find("ReferenceBrush", _reference);
        _compared = Find("ComparedBrush", _compared);
        _lost = Find("SignalLostBrush", _lost);
        _muted = Find("MutedTextBrush", _muted);
        _grid = Find("PanelBorderBrush", _grid);
        _band = Find("WindowBackgroundBrush", _band);
        _surface = Find("PanelBrush", _surface);
    }

    private IBrush Find(string key, IBrush fallback) => this.TryFindResource(key, ActualThemeVariant, out var v) && v is IBrush brush ? brush : fallback;

    /// <summary>
    /// Haut de l'axe, en ms : un multiple rond de quatre graduations. Quelques pics isolés dépassent plutôt que d'écraser les courbes ;
    /// l'infobulle donne leur valeur.
    /// </summary>
    internal static (int Max, bool IsCut) Scale(TestCurve? reference, TestCurve? compared)
    {
        var values = new[] { reference, compared }.SelectMany(c => c?.Points ?? []).Where(p => p.AvgMs is not null).Select(p => p.AvgMs!.Value).Order().ToArray();
        if (values.Length == 0) return (Nice(0), false);
        var usual = values[(int)((values.Length - 1) * 0.98)] * 2;
        var top = Nice(Math.Min(values[^1], Math.Max(usual, 20)));
        return (top, values[^1] > top);
    }

    private static int Nice(double max)
    {
        int[] steps = [5, 10, 15, 25, 50, 75, 100, 150, 250, 500, 1000, 2500, 5000];
        return Intervals * steps.FirstOrDefault(s => s * Intervals >= max, 20_000);
    }

    /// <summary>Écart entre deux heures de l'axe : le plus petit qui laisse la place aux textes.</summary>
    internal static int TimeStep(int durationMs, double width)
    {
        int[] seconds = [5, 10, 30, 60, 120, 300, 600, 1800, 3600, 7200, 14_400, 28_800, 86_400, 172_800];
        var most = Math.Max(1, width / 90);
        return seconds.FirstOrDefault(s => durationMs / (s * 1000.0) <= most, 604_800) * 1000;
    }

    public override void Render(DrawingContext context)
    {
        var size = Bounds.Size;
        context.FillRectangle(Brushes.Transparent, new Rect(size));   // toute la surface réagit au survol
        var bandsTop = size.Height - AxisHeight - 2 * BandHeight - BandGap;
        var plot = new Rect(Left, Top, PlotWidth, Math.Max(1, bandsTop - BandGap - Top));
        var (max, isCut) = Scale(Reference, Compared);

        var gridPen = new Pen(_grid);
        for (var i = 0; i <= Intervals; i++)
        {
            var y = Math.Round(plot.Bottom - plot.Height * i / Intervals) + 0.5;
            context.DrawLine(gridPen, new Point(plot.Left, y), new Point(plot.Right, y));
            var label = Text((max * i / Intervals).ToString(ReportFormat.Culture) + (isCut && i == Intervals ? "+" : ""));
            context.DrawText(label, new Point(plot.Left - 12 - label.Width, y - label.Height / 2));
        }

        DrawTimes(context, plot, size.Height - AxisHeight + 4);
        using (context.PushClip(plot.Inflate(new Thickness(1, 2))))
        {
            DrawCurve(context, Reference, _reference, plot, max);
            DrawCurve(context, Compared, _compared, plot, max);
        }

        DrawBand(context, Reference, _reference, bandsTop);
        DrawBand(context, Compared, _compared, bandsTop + BandHeight + BandGap);
        if (_hover is not { } at) return;

        var x = X(at);
        context.DrawLine(new Pen(_muted, 1, DashStyle.Dash), new Point(x, plot.Top), new Point(x, size.Height - AxisHeight));
        DrawMarker(context, Reference, _reference, at, plot, max);
        DrawMarker(context, Compared, _compared, at, plot, max);
    }

    private double X(double offsetMs) => Left + PlotWidth * offsetMs / DurationMs;

    private static double Y(double ms, Rect plot, int max) => plot.Bottom - plot.Height * Math.Min(ms, max) / max;

    private FormattedText Text(string text) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(FontFamily), FontSize, _muted);

    private void DrawTimes(DrawingContext context, Rect plot, double y)
    {
        var step = TimeStep(DurationMs, plot.Width);
        for (long t = 0; t <= DurationMs; t += step)
        {
            var label = Text(ReportFormat.Duration((int)t));
            var x = Math.Clamp(X(t) - label.Width / 2, plot.Left, Math.Max(plot.Left, plot.Right - label.Width));
            context.DrawText(label, new Point(x, y));
        }
    }

    private void DrawCurve(DrawingContext context, TestCurve? curve, IBrush brush, Rect plot, int max)
    {
        if (curve is null) return;
        var pen = new Pen(brush, 2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            var isOpen = false;
            for (var i = 0; i < curve.Points.Count; i++)
            {
                if (curve.Points[i].AvgMs is not { } ms) continue;
                var point = new Point(X(curve.Points[i].OffsetMs + curve.StepMs / 2.0), Y(ms, plot, max));
                if (curve.Connects(i))
                {
                    g.LineTo(point);
                    continue;
                }

                if (isOpen) g.EndFigure(false);
                g.BeginFigure(point, false);
                isOpen = true;
                if (i + 1 >= curve.Points.Count || !curve.Connects(i + 1)) context.DrawEllipse(brush, null, point, 1.5, 1.5);   // tranche isolée
            }

            if (isOpen) g.EndFigure(false);
        }

        context.DrawGeometry(null, pen, geometry);
    }

    private void DrawBand(DrawingContext context, TestCurve? curve, IBrush brush, double top)
    {
        context.FillRectangle(brush, new Rect(Left - 8, top, 4, BandHeight));
        context.FillRectangle(_band, new Rect(Left, top, PlotWidth, BandHeight));
        if (curve is null) return;
        foreach (var point in curve.Points)
        {
            if (point.Lost > 0) DrawLoss(point.OffsetMs, point.OffsetMs + curve.StepMs);
        }

        foreach (var (start, end) in curve.Outages) DrawLoss(start, end);

        void DrawLoss(double start, double end)
        {
            var x = X(start);
            var width = Math.Max(2, X(Math.Min(end, DurationMs)) - x);
            context.FillRectangle(_lost, new Rect(Math.Min(x, Left + PlotWidth - 2), top, width, BandHeight));
        }
    }

    private void DrawMarker(DrawingContext context, TestCurve? curve, IBrush brush, double at, Rect plot, int max)
    {
        if (curve?.At(at)?.AvgMs is { } ms) context.DrawEllipse(brush, new Pen(_surface, 2), new Point(X(at), Y(ms, plot, max)), 5, 5);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var x = e.GetPosition(this).X;
        SetHover(x >= Left && x <= Left + PlotWidth ? (x - Left) / PlotWidth * DurationMs : null);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        SetHover(null);
    }

    private void SetHover(double? at)
    {
        _hover = at;
        ToolTip.SetTip(this, at is { } t ? Describe(t) : null);
        ToolTip.SetIsOpen(this, at is not null && IsPointerOver);
        InvalidateVisual();
    }

    /// <summary>« À 5 min 02 s », puis une ligne par test.</summary>
    internal string Describe(double at) => string.Join(Environment.NewLine,
        Lang.T("À ", "At ") + ReportFormat.Duration((int)at),
        Ui.Reference + Lang.T(" : ", ": ") + Describe(Reference, at),
        Ui.Compared + Lang.T(" : ", ": ") + Describe(Compared, at));

    private static string Describe(TestCurve? curve, double at)
    {
        if (curve is null || at >= curve.DurationMs) return Lang.T("test terminé", "test finished");
        if (curve.At(at) is not { } point) return curve.IsOutage(at) ? Lang.T("coupure", "outage") : Lang.T("pas de mesure", "no measurement");
        var losses = point.Lost switch
        {
            0 => Lang.T("aucune perte", "no loss"),
            1 => Lang.T("1 perte", "1 loss"),
            _ => Lang.T($"{point.Lost} pertes", $"{point.Lost} losses"),
        };
        return point.AvgMs is { } ms ? $"{ReportFormat.AvgRtt(ms)} · {losses}" : losses;
    }
}

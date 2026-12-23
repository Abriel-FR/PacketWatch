using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using PacketWatch.App.ViewModels;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Wifi;

namespace PacketWatch.App.Controls;

/// <summary>
/// Réseaux Wi-Fi d'une bande : une bosse par point d'accès, large comme les canaux qu'il occupe et haute comme son signal.
/// Votre réseau est en bleu. Survol : la liste des réseaux présents à cet endroit.
/// </summary>
public sealed class WifiChannelChart : Control
{
    public static readonly StyledProperty<WifiBandViewModel?> BandProperty = AvaloniaProperty.Register<WifiChannelChart, WifiBandViewModel?>(nameof(Band));

    public static readonly StyledProperty<FontFamily> FontFamilyProperty = TextElement.FontFamilyProperty.AddOwner<WifiChannelChart>();

    private const double Left = 34, Right = 6, Top = 26, AxisHeight = 34;
    private const double AxisFont = 11, OwnFont = 12.5;

    /// <summary>Signal en bas et en haut de l'axe, en dBm.</summary>
    private const double Floor = -90, Ceiling = -40;

    /// <summary>Nom posé sur une bosse étroite : il peut déborder jusqu'à cette largeur.</summary>
    private const double MaxNameWidth = 120;

    private const int MaxTipLines = 8;

    private IBrush _own = Brushes.DodgerBlue, _other = Brushes.Gray, _muted = Brushes.Gray, _text = Brushes.White, _grid = Brushes.DimGray, _axis = Brushes.Gray;

    static WifiChannelChart() => AffectsRender<WifiChannelChart>(BandProperty, FontFamilyProperty);

    public WifiChannelChart() => ToolTip.SetShowDelay(this, 0);

    public WifiBandViewModel? Band
    {
        get => GetValue(BandProperty);
        set => SetValue(BandProperty, value);
    }

    public FontFamily FontFamily
    {
        get => GetValue(FontFamilyProperty);
        set => SetValue(FontFamilyProperty, value);
    }

    private double Baseline => Bounds.Height - AxisHeight;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _own = Find("HostEventBrush", _own);
        _other = Find("MutedTextBrush", _other);
        _muted = Find("MutedTextBrush", _muted);
        _text = Find("TextBrush", _text);
        _grid = Find("ButtonBrush", _grid);
        _axis = Find("PanelBorderBrush", _axis);
    }

    private IBrush Find(string key, IBrush fallback) => this.TryFindResource(key, ActualThemeVariant, out var v) && v is IBrush brush ? brush : fallback;

    // ── Position ─────────────────────────────────────────────────────────

    /// <summary>
    /// Bords d'une bande de fréquences sur l'axe, de 0 à 1 ; <c>null</c> hors de l'axe. En 2,4 GHz, l'axe suit la fréquence : les canaux se
    /// chevauchent. En 5 et 6 GHz, les canaux se suivent bord à bord et l'axe saute les fréquences sans Wi-Fi.
    /// </summary>
    internal static (double From, double To)? Extent(WifiBandViewModel band, (double Low, double High) span)
    {
        var channels = band.Channels;
        if (band.Band == WifiBand.Band2_4GHz)
        {
            const double first = 2400;
            var width = WifiChannelAnalyzer.Frequency(band.Band, channels[^1]) + 12 - first;
            return ((span.Low - first) / width, (span.High - first) / width);
        }

        int from = -1, to = -1;
        for (var i = 0; i < channels.Count; i++)
        {
            var f = WifiChannelAnalyzer.Frequency(band.Band, channels[i]);
            if (f <= span.Low || f >= span.High) continue;
            if (from < 0) from = i;
            to = i;
        }

        return from < 0 ? null : ((double)from / channels.Count, (to + 1.0) / channels.Count);
    }

    private double X(double ratio) => Left + ratio * Math.Max(0, Bounds.Width - Left - Right);

    private double Y(double dbm) => Baseline - (Math.Clamp(dbm, Floor + 3, Ceiling) - Floor) / (Ceiling - Floor) * (Baseline - Top);

    private (double From, double To)? Edges((double Low, double High)? span) =>
        Band is { } band && span is { } s && Extent(band, s) is { } e ? (X(e.From), X(e.To)) : null;

    // ── Dessin ───────────────────────────────────────────────────────────

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (Band is not { } band || Bounds.Width < 120 || Baseline <= Top) return;

        var grid = new Pen(_grid);
        for (var dbm = -80; dbm <= -50; dbm += 10)
        {
            var y = Math.Round(Y(dbm)) + 0.5;
            context.DrawLine(grid, new Point(Left, y), new Point(Bounds.Width - Right, y));
            var label = Text(dbm.ToString(CultureInfo.InvariantCulture), AxisFont, _muted);
            context.DrawText(label, new Point(Left - 6 - label.Width, y - label.Height / 2));
        }

        var unit = Text("dBm", AxisFont, _muted);
        context.DrawText(unit, new Point(Left - 6 - unit.Width, Top - unit.Height / 2));

        var taken = new List<Rect>();
        DrawBetterChannel(context, band, taken);
        context.DrawLine(new Pen(_axis), new Point(Left, Baseline + 0.5), new Point(Bounds.Width - Right, Baseline + 0.5));

        // Du plus faible au plus fort, votre réseau par-dessus.
        var humps = band.Networks.Select(n => (Network: n, Edges: Edges(WifiChannelAnalyzer.Span(n)))).Where(h => h.Edges is not null)
            .Select(h => (h.Network, h.Edges!.Value.From, h.Edges!.Value.To)).OrderBy(h => h.Network.IsConnected).ThenBy(h => h.Network.RssiDbm).ToArray();
        foreach (var (network, from, to) in humps) DrawHump(context, network, from, to);
        foreach (var (network, from, to) in humps.Reverse()) DrawName(context, network, from, to, taken);

        DrawChannels(context, band);
    }

    private void DrawBetterChannel(DrawingContext context, WifiBandViewModel band, List<Rect> taken)
    {
        if (band.BetterChannel is not { } channel || Edges(WifiChannelAnalyzer.Span(band.Band, channel, band.BetterWidthMhz, 0)) is not { } edges) return;
        using (context.PushOpacity(0.05))
            context.FillRectangle(Brushes.White, new Rect(edges.From, 0, edges.To - edges.From, Baseline));
        var label = Text(Lang.T($"{channel}, le plus libre", $"{channel}, least busy"), 12, _text, FontWeight.SemiBold);
        var x = Math.Clamp((edges.From + edges.To - label.Width) / 2, Left, Math.Max(Left, Bounds.Width - Right - label.Width));
        context.DrawText(label, new Point(x, 3));
        taken.Add(new Rect(x, 3, label.Width, label.Height));
    }

    private void DrawHump(DrawingContext context, WifiNetwork network, double from, double to)
    {
        double y = Y(network.RssiDbm), k = (to - from) * 0.16;
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(new Point(from, Baseline), true);
            g.CubicBezierTo(new Point(from + k * 0.6, Baseline), new Point(from + k * 0.5, y), new Point(from + k * 1.6, y));
            g.LineTo(new Point(to - k * 1.6, y));
            g.CubicBezierTo(new Point(to - k * 0.5, y), new Point(to - k * 0.6, Baseline), new Point(to, Baseline));
            g.EndFigure(false);
        }

        var brush = network.IsConnected ? _own : _other;
        using (context.PushOpacity(network.IsConnected ? 0.28 : 0.07)) context.DrawGeometry(brush, null, geometry);
        using (context.PushOpacity(network.IsConnected ? 1 : 0.75)) context.DrawGeometry(null, new Pen(brush, network.IsConnected ? 2.5 : 1.3), geometry);
    }

    /// <summary>Nom dans la bosse, ou juste au-dessus. Sans place libre, il est omis : l'infobulle et la liste le donnent.</summary>
    private void DrawName(DrawingContext context, WifiNetwork network, double from, double to, List<Rect> taken)
    {
        var isOwn = network.IsConnected;
        var name = Text(WifiRowViewModel.NameOf(network), isOwn ? OwnFont : AxisFont, isOwn ? Brushes.White : _text, isOwn ? FontWeight.SemiBold : FontWeight.Normal);
        name.MaxTextWidth = Math.Max(MaxNameWidth, to - from);
        name.MaxLineCount = 1;
        name.Trimming = TextTrimming.CharacterEllipsis;
        var y = Y(network.RssiDbm);
        double inside = y + 3, above = y - name.Height - 3;
        var fits = name.Width <= (to - from) * 0.62 && inside + name.Height < Baseline;
        foreach (var top in isOwn ? [above, inside] : fits ? new[] { inside, above } : [above])
        {
            var x = Math.Clamp((from + to - name.Width) / 2, Left, Math.Max(Left, Bounds.Width - Right - name.Width));
            var place = new Rect(x, top, name.Width, name.Height);
            if (top < 0 || taken.Any(t => t.Intersects(place))) continue;
            context.DrawText(name, place.TopLeft);
            taken.Add(place);
            return;
        }
    }

    private void DrawChannels(DrawingContext context, WifiBandViewModel band)
    {
        var own = band.Networks.FirstOrDefault(n => n.IsConnected)?.Channel;
        var labels = band.Channels.Select(c => (Channel: c, Edges: Edges((WifiChannelAnalyzer.Frequency(band.Band, c) - 10.0, WifiChannelAnalyzer.Frequency(band.Band, c) + 10.0))!.Value,
            Text: Text(c.ToString(CultureInfo.InvariantCulture), AxisFont, c == own ? _own : _muted, c == own ? FontWeight.Bold : FontWeight.Normal))).ToArray();
        // Étroit : un numéro sur deux, sur trois… Votre canal garde toujours le sien.
        var spacing = band.Channels.Count < 2 ? double.MaxValue : (labels[^1].Edges.From - labels[0].Edges.From) / (labels.Length - 1);
        var step = Math.Max(1, (int)Math.Ceiling((labels.Max(l => l.Text.Width) + 2) / Math.Max(1, spacing)));
        var ownIndex = Array.FindIndex(labels, l => l.Channel == own);
        var offset = ownIndex < 0 ? 0 : ownIndex % step;
        for (var i = offset; i < labels.Length; i += step)
        {
            var (_, edges, text) = labels[i];
            context.DrawText(text, new Point((edges.From + edges.To - text.Width) / 2, Baseline + 5));
        }

        if (band.Band != WifiBand.Band5GHz) return;
        var shared = labels.Where(l => WifiAdvisor.IsSharedWithRadars(band.Band, l.Channel)).ToArray();
        double from = shared[0].Edges.From + 3, to = shared[^1].Edges.To - 3;
        context.DrawLine(new Pen(_axis), new Point(from, Baseline + 21.5), new Point(to, Baseline + 21.5));
        var note = Text(Lang.T("partagés avec les radars : la box peut devoir changer de canal", "shared with radars: the router may have to change channel"), 10.5, _muted);
        if (note.Width > to - from) note = Text(Lang.T("partagés avec les radars", "shared with radars"), 10.5, _muted);
        context.DrawText(note, new Point((from + to - note.Width) / 2, Baseline + 22));
    }

    private FormattedText Text(string text, double size, IBrush brush, FontWeight weight = FontWeight.Normal) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(FontFamily, FontStyle.Normal, weight), size, brush);

    // ── Survol ───────────────────────────────────────────────────────────

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        var tip = p.Y <= Baseline ? Describe(p.X) : null;
        if (Equals(ToolTip.GetTip(this), tip)) return;
        ToolTip.SetIsOpen(this, false);
        ToolTip.SetTip(this, tip);
        ToolTip.SetIsOpen(this, tip is not null);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        ToolTip.SetIsOpen(this, false);
        ToolTip.SetTip(this, null);
    }

    /// <summary>Réseaux présents à cette abscisse, du plus fort au plus faible ; <c>null</c> s'il n'y en a pas.</summary>
    internal string? Describe(double x)
    {
        var here = (Band?.Networks ?? []).Where(n => Edges(WifiChannelAnalyzer.Span(n)) is { } e && e.From <= x && x <= e.To).OrderByDescending(n => n.RssiDbm).ToArray();
        if (here.Length == 0) return null;
        var lines = here.Take(MaxTipLines).Select(n => Lang.T($"{WifiRowViewModel.NameOf(n)} : {n.RssiDbm} dBm, canal {n.Channel}", $"{WifiRowViewModel.NameOf(n)}: {n.RssiDbm} dBm, channel {n.Channel}")
            + (n.Elements.ChannelWidthMhz > 0 ? $", {n.Elements.ChannelWidthMhz} MHz" : "")
            + (n.IsConnected ? Lang.T(" (votre réseau)", " (your network)") : ""));
        var more = here.Length - MaxTipLines;
        return string.Join(Environment.NewLine, more > 0 ? lines.Append(Lang.T($"et {more} de plus", $"and {more} more")) : lines);
    }
}

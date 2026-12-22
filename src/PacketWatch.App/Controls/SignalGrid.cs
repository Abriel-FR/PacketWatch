using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Export;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.App.Controls;

/// <summary>
/// Grille de signal (§6.2) : un symbole par ping, lignes horodatées qui remplissent la largeur, lignes de marquage intercalées.
/// Ne dessine que les lignes visibles ; suit le direct tant que l'utilisateur ne remonte pas.
/// Vue « Tous les points » (<see cref="ShowPoints"/>) : chaque ligne devient un bloc, avec la box, l'opérateur et Internet
/// au-dessus de la destination, aux mêmes colonnes puisque tous sont interrogés au même instant.
/// </summary>
/// <remarks>
/// Lit la session par interrogation toutes les 100 ms sur le thread UI (lectures thread-safe du Core,
/// comme le prototype du lot 5) : aucun abonnement aux événements de session, aucun couplage au ViewModel.
/// </remarks>
public sealed class SignalGrid : UserControl
{
    public static readonly StyledProperty<IMonitoringSession?> SessionProperty =
        AvaloniaProperty.Register<SignalGrid, IMonitoringSession?>(nameof(Session));

    public static readonly StyledProperty<ISignalClassifier> ClassifierProperty =
        AvaloniaProperty.Register<SignalGrid, ISignalClassifier>(nameof(Classifier), new SignalClassifier());

    public static readonly StyledProperty<bool> ShowPointsProperty =
        AvaloniaProperty.Register<SignalGrid, bool>(nameof(ShowPoints));

    public static readonly DirectProperty<SignalGrid, bool> IsLiveProperty =
        AvaloniaProperty.RegisterDirect<SignalGrid, bool>(nameof(IsLive), g => g.IsLive);

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);
    private const int MaxCachedRows = 1024;

    private readonly SignalGridLayout _layout = new();
    private readonly Dictionary<int, RowVisual> _rowCache = [];
    private readonly SignalGridCanvas _canvas;
    private readonly SignalOverviewBar _overview;
    private readonly Border _popup;
    private readonly TextBlock _popupTitle;
    private readonly TextBlock _popupDetail;
    private readonly Button _liveButton;
    private readonly TextBlock _liveText;
    private readonly DispatcherTimer _timer;

    private GridMetrics? _metrics;
    private GridBrushes _brushes = GridBrushes.Fallback;
    private readonly List<double> _tops = [];   // haut de chaque ligne, puis bas de la dernière
    private IReadOnlyList<TestPoint> _points = [];
    private double _offset;
    private bool _isLive = true;
    private bool _attached;
    private int _rowsAtLeave;

    // Signature du dernier état lu : évite tout recalcul quand rien n'a bougé.
    private int _sigCount = -1;
    private long _sigCompleted = -1;
    private int _sigMarkers = -1;
    private long _sigPoints = -1;
    private int _sigReplied = -1;
    private SessionInfo? _sigInfo;
    private int _reflowAnchor = -1;   // lot 19 : premier ping visible gardé en haut lors d'une réorganisation hors direct
    private SessionState _sigState;

    public SignalGrid()
    {
        _canvas = new SignalGridCanvas(this);
        _overview = new SignalOverviewBar(this)
        {
            Width = 14,
            Margin = new Thickness(8, 4, 8, 4),
        };
        Grid.SetColumn(_overview, 1);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        grid.Children.Add(_canvas);
        grid.Children.Add(_overview);

        _popupTitle = new TextBlock { FontWeight = FontWeight.SemiBold };
        _popupDetail = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 340 };
        _popup = new Border
        {
            Child = new StackPanel { Spacing = 2, Children = { _popupTitle, _popupDetail } },
            Padding = new Thickness(9, 6),
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(1),
            IsVisible = false,
            IsHitTestVisible = false,
        };
        var overlay = new Canvas { IsHitTestVisible = false };
        overlay.Children.Add(_popup);

        _liveText = new TextBlock { Text = Lang.T("Revenir au direct",
            "Back to live"), VerticalAlignment = VerticalAlignment.Center };
        _liveButton = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new PathIcon
                    {
                        Width = 12,
                        Height = 12,
                        Data = StreamGeometry.Parse("M11 3h2v13.17l4.59-4.58L19 13l-7 7-7-7 1.41-1.41L11 16.17z"),
                    },
                    _liveText,
                },
            },
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 28, 12),
            Padding = new Thickness(10, 5),
            IsVisible = false,
        };
        ToolTip.SetTip(_liveButton, Lang.T("Reprendre le défilement automatique (Fin)", "Resume automatic scrolling (End)"));
        _liveButton.Click += (_, _) => ScrollToLive();

        var root = new Panel();
        root.Children.Add(grid);
        root.Children.Add(overlay);
        root.Children.Add(_liveButton);
        Content = root;
        ClipToBounds = true;

        _timer = new DispatcherTimer { Interval = PollInterval };
        _timer.Tick += (_, _) => Poll();
    }

    /// <summary>Test affiché ; <c>null</c> avant le premier test.</summary>
    public IMonitoringSession? Session
    {
        get => GetValue(SessionProperty);
        set => SetValue(SessionProperty, value);
    }

    /// <summary>Classification latence → catégorie (par défaut <see cref="SignalClassifier"/>).</summary>
    public ISignalClassifier Classifier
    {
        get => GetValue(ClassifierProperty);
        set => SetValue(ClassifierProperty, value);
    }

    /// <summary>Affiche aussi la box, l'opérateur et Internet (<see cref="IMonitoringSession.Points"/>).</summary>
    public bool ShowPoints
    {
        get => GetValue(ShowPointsProperty);
        set => SetValue(ShowPointsProperty, value);
    }

    /// <summary>Vrai tant que la grille suit le dernier ping.</summary>
    public bool IsLive
    {
        get => _isLive;
        private set => SetAndRaise(IsLiveProperty, ref _isLive, value);
    }

    /// <summary>Revient en bas de la grille et reprend le défilement automatique.</summary>
    public void ScrollToLive()
    {
        IsLive = true;
        _offset = MaxOffset;
        AfterViewChanged();
    }

    // ---------------------------------------------------------------- accès internes (canvas, vue d'ensemble)

    internal SignalGridLayout Layout => _layout;
    internal GridBrushes Brushes => _brushes;
    internal double Offset => _offset;
    internal GridMetrics Metrics => _metrics ??= GridMetrics.Create(this, _layout.RowGroups, _points.Count);
    internal double ContentHeight => TopOf(_layout.RowCount) + Metrics.PadBottom;

    /// <summary>Points affichés au-dessus de la destination ; vide dans la vue « Destination ».</summary>
    internal IReadOnlyList<TestPoint> Points => _points;

    /// <summary>Haut d'une ligne dans le contenu ; <c>RowCount</c> donne le bas de la dernière.</summary>
    internal double TopOf(int row)
    {
        // Les lignes ne font que s'ajouter à la suite : seules les nouvelles sont mesurées.
        var m = Metrics;
        if (_tops.Count == 0) _tops.Add(m.PadTop);
        while (_tops.Count <= row) _tops.Add(_tops[^1] + (_layout[_tops.Count - 1].Kind == GridRowKind.Data ? m.BlockHeight : m.RowHeight));
        return _tops[row];
    }

    /// <summary>Ligne à la hauteur <paramref name="y"/> du contenu : -1 au-dessus de la première, <c>RowCount</c> sous la dernière.</summary>
    internal int RowAt(double y)
    {
        var count = _layout.RowCount;
        if (y >= TopOf(count)) return count;
        var i = _tops.BinarySearch(0, count + 1, y, null);
        return i >= 0 ? i : ~i - 1;
    }

    internal double ViewHeight => Math.Max(0, _canvas.Bounds.Height - Metrics.HeaderHeight);
    internal double MaxOffset => Math.Max(0, ContentHeight - ViewHeight);

    internal void ScrollTo(double offset)
    {
        _reflowAnchor = -1;   // l'utilisateur a choisi une autre position
        var max = MaxOffset;
        _offset = Math.Clamp(offset, 0, max);
        var atBottom = _offset >= max - 0.5;
        if (IsLive && !atBottom)
            _rowsAtLeave = _layout.RowCount;
        IsLive = atBottom;
        AfterViewChanged();
    }

    internal void ScrollBy(double delta) => ScrollTo(_offset + delta);

    internal bool HandleKey(Key key)
    {
        var m = Metrics;
        var page = Math.Max(m.RowHeight, ViewHeight - m.RowHeight);
        switch (key)
        {
            case Key.Up: ScrollBy(-m.RowHeight); return true;
            case Key.Down: ScrollBy(m.RowHeight); return true;
            case Key.PageUp: ScrollBy(-page); return true;
            case Key.PageDown: ScrollBy(page); return true;
            case Key.Home: ScrollTo(0); return true;
            case Key.End: ScrollToLive(); return true;
            default: return false;
        }
    }

    internal void OnCanvasResized()
    {
        Reflow();
        if (IsLive) _offset = MaxOffset;
        else _offset = Math.Clamp(_offset, 0, MaxOffset);
        AfterViewChanged();
    }

    /// <summary>
    /// Lot 19 : adapte le nombre de pings par ligne à la largeur (groupes de 10 entiers). Au changement,
    /// la découpe est refaite ; en direct la grille reste en bas, sinon le premier ping visible reste en haut.
    /// </summary>
    private void Reflow()
    {
        var m = Metrics;
        var width = _canvas.Bounds.Width;
        if (width <= 0) return;
        var groups = m.GroupsThatFit(width);
        if (groups == m.Groups && groups == _layout.RowGroups) return;

        var oldRows = _layout.RowCount;
        var oldSymbols = _layout.RowSymbols;
        // Même ping d'ancrage d'un palier à l'autre pendant un glisser (sinon il remonterait au début de sa ligne à chaque palier).
        var anchor = IsLive ? -1 : _reflowAnchor >= 0 ? _reflowAnchor : FirstVisibleSequence();
        _reflowAnchor = anchor;
        m.Groups = groups;
        if (!_layout.SetRowSymbols(groups * SignalGridLayout.GroupSize)) return;

        _tops.Clear();
        _rowCache.Clear();
        _canvas.ClearHover();
        _sigCount = -1;   // force la relecture complète
        Poll();

        if (!IsLive)
        {
            ScrollToSequence(anchor);
            // « n nouvelles lignes » : converti dans la nouvelle largeur de ligne.
            var newSince = Math.Max(0, oldRows - _rowsAtLeave) * oldSymbols / Math.Max(1, _layout.RowSymbols);
            _rowsAtLeave = Math.Max(0, _layout.RowCount - newSince);
        }
    }

    private void ScrollToSequence(int sequence)
    {
        var row = sequence >= 0 ? _layout.RowOfSequence(sequence) : -1;
        if (row >= 0) _offset = Math.Clamp(TopOf(row), 0, MaxOffset);
    }

    /// <summary>
    /// Passe d'une vue à l'autre, ou ajoute un point dont l'adresse vient d'être découverte : les hauteurs et la marge de gauche
    /// changent, le premier ping visible reste en haut.
    /// </summary>
    private void UpdatePoints()
    {
        var points = ShowPoints && Session is { } session ? session.Points : [];
        if (points.SequenceEqual(_points)) return;
        var anchor = IsLive ? -1 : FirstVisibleSequence();
        _points = points;
        _metrics = null;
        _tops.Clear();
        _rowCache.Clear();
        _canvas.ClearHover();
        _reflowAnchor = anchor;
        Reflow();
        if (IsLive) _offset = MaxOffset;
        else ScrollToSequence(anchor);
        AfterViewChanged();
    }

    /// <summary>Premier ping de la première ligne de données visible, -1 si aucun.</summary>
    private int FirstVisibleSequence()
    {
        var first = Math.Max(0, RowAt(_offset));
        for (var r = first; r < _layout.RowCount; r++)
        {
            ref readonly var row = ref _layout[r];
            if (row.Kind == GridRowKind.Data) return row.Start;
        }

        return -1;
    }

    /// <summary>Visuel mis en cache d'une ligne figée (ou construit à la volée pour une ligne vivante).</summary>
    internal RowVisual GetRowVisual(int rowIndex, in GridRow row, SessionInfo info)
    {
        if (row.Settled && _rowCache.TryGetValue(rowIndex, out var cached))
            return cached;

        var visual = RowVisual.Build(this, row, info);
        if (row.Settled && visual.IsSettled)
        {
            if (_rowCache.Count >= MaxCachedRows) _rowCache.Clear();
            _rowCache[rowIndex] = visual;
        }

        return visual;
    }

    // ---------------------------------------------------------------- infobulle

    internal void ShowPopup(string title, string? detail, IBrush? detailBrush, Rect anchor)
    {
        _popupTitle.Text = title;
        _popupDetail.Text = detail;
        _popupDetail.IsVisible = !string.IsNullOrEmpty(detail);
        _popupDetail.Foreground = detailBrush ?? _brushes.Text;
        _popup.IsVisible = true;
        _popup.Measure(Size.Infinity);
        var size = _popup.DesiredSize;
        var bounds = Bounds.Size;

        var x = anchor.Right + 10;
        if (x + size.Width > bounds.Width - 4) x = anchor.Left - size.Width - 10;
        var y = anchor.Bottom + 6;
        if (y + size.Height > bounds.Height - 4) y = anchor.Top - size.Height - 6;
        Canvas.SetLeft(_popup, Math.Max(4, x));
        Canvas.SetTop(_popup, Math.Max(4, y));
    }

    internal void HidePopup() => _popup.IsVisible = false;

    // ---------------------------------------------------------------- cycle de vie

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SessionProperty || change.Property == ClassifierProperty)
        {
            ResetView();
        }
        else if (change.Property == ShowPointsProperty)
        {
            UpdatePoints();
        }
        else if (change.Property == FontFamilyProperty || change.Property == FontSizeProperty)
        {
            _metrics = null;
            _tops.Clear();
            _rowCache.Clear();
            OnCanvasResized();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        LoadBrushes();
        ActualThemeVariantChanged += OnThemeChanged;
        UpdateTimer();
        Poll();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnThemeChanged;
        _attached = false;
        _timer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        LoadBrushes();
        AfterViewChanged();
    }

    private void LoadBrushes()
    {
        _brushes = GridBrushes.From(this);
        _rowCache.Clear();
        _popup.Background = _brushes.Panel;
        _popup.BorderBrush = _brushes.PanelBorder;
        _popupTitle.Foreground = _brushes.Text;
    }

    private void UpdateTimer()
    {
        if (Session is not null && _attached) _timer.Start();
        else _timer.Stop();
    }

    private void ResetView()
    {
        _reflowAnchor = -1;
        _layout.Reset();
        _points = [];
        _metrics = null;
        _tops.Clear();
        _rowCache.Clear();
        _sigPoints = -1;
        _sigCount = -1;
        _sigCompleted = -1;
        _sigMarkers = -1;
        _sigInfo = null;
        _offset = 0;
        IsLive = true;
        _canvas.ClearHover();
        UpdateTimer();
        Reflow();
        Poll();
        AfterViewChanged();
    }

    /// <summary>Lit l'état de la session ; ne recalcule et ne redessine que si quelque chose a changé.</summary>
    private void Poll()
    {
        var session = Session;
        if (session is null) return;

        try
        {
            if (ShowPoints) UpdatePoints();
            var state = session.State;
            var info = session.Info;
            var count = session.Results.Count;          // lu AVANT les marquages (voir SignalGridLayout.Update)
            var markers = session.GetMarkers();
            var completed = session.Statistics.Completed;
            var pointsDone = _points.Sum(p => p.Statistics.Completed);
            var replied = _points.Count(p => p.HasReplied);

            if (count == _sigCount && completed == _sigCompleted && markers.Count == _sigMarkers
                && pointsDone == _sigPoints && ReferenceEquals(info, _sigInfo) && state == _sigState)
                return;

            _sigCount = count;
            _sigCompleted = completed;
            _sigMarkers = markers.Count;
            _sigPoints = pointsDone;
            if (replied != _sigReplied) _rowCache.Clear();   // un point muet a répondu : ses échecs deviennent des pertes
            _sigReplied = replied;
            _sigInfo = info;
            _sigState = state;

            _layout.Update(session.Results, count, markers, info?.Profile, Classifier);
            if (IsLive) _offset = MaxOffset;
            AfterViewChanged();
        }
        catch (Exception ex)
        {
            Trace.TraceError("SignalGrid : lecture de la session impossible : {0}", ex);
        }
    }

    private void AfterViewChanged()
    {
        var newRows = _layout.RowCount - _rowsAtLeave;
        _liveButton.IsVisible = !IsLive && Session is not null && MaxOffset > 0;
        _liveText.Text = newRows switch
        {
            <= 0 => Lang.T("Revenir au direct", "Back to live"),
            1 => Lang.T("Revenir au direct · 1 nouvelle ligne", "Back to live · 1 new line"),
            _ => Lang.T($"Revenir au direct · {newRows} nouvelles lignes", $"Back to live · {newRows} new lines"),
        };
        _canvas.RefreshHover();
        _canvas.InvalidateVisual();
        _overview.InvalidateVisual();
    }
}

/// <summary>Dimensions dérivées de la police (monospace).</summary>
internal sealed class GridMetrics
{
    public required Typeface Typeface { get; init; }
    public required double FontSize { get; init; }
    public required double SmallFontSize { get; init; }
    public required double CellWidth { get; init; }
    public required double LineHeight { get; init; }
    public required double RowHeight { get; init; }
    public required double PrefixWidth { get; init; }
    public required double GapWidth { get; init; }
    public required double GroupWidth { get; init; }
    public required double HeaderHeight { get; init; }

    /// <summary>Lignes d'un bloc : les points puis la destination ; 1 dans la vue « Destination ».</summary>
    public required int BlockLines { get; init; }

    /// <summary>Hauteur d'un bloc, avec l'espace qui le sépare du suivant quand il a plusieurs lignes.</summary>
    public double BlockHeight => BlockLines * RowHeight + (BlockLines > 1 ? 8 : 0);

    /// <summary>Colonne des noms (« Destination »), vue « Tous les points ».</summary>
    public double NameLeft => Left + ClockWidth;
    public required double ClockWidth { get; init; }

    public double Left => 10;
    public double PadTop => 4;
    public double PadBottom => 8;
    public double GridLeft => Left + PrefixWidth;
    /// <summary>Lot 19 : groupes de 10 affichés par ligne (suit <see cref="SignalGridLayout.RowGroups"/>).</summary>
    public int Groups { get; set; } = SignalGridLayout.GroupsPerRow;

    public double GridRight => GridLeft + Groups * GroupWidth - GapWidth;

    /// <summary>Groupes de 10 entiers qui tiennent dans une largeur de zone de dessin (au moins 1).</summary>
    public int GroupsThatFit(double width) =>
        Math.Clamp((int)Math.Floor((width - GridLeft - CellWidth + GapWidth) / GroupWidth), 1, SignalGridLayout.MaxSymbolsPerRow / SignalGridLayout.GroupSize);

    /// <summary>Abscisse gauche d'une colonne.</summary>
    public double ColumnX(int column) =>
        GridLeft + column * CellWidth + column / SignalGridLayout.GroupSize * GapWidth;

    public FormattedText Text(string text, IBrush brush, double? size = null) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface, size ?? FontSize, brush);

    public static GridMetrics Create(SignalGrid owner, int groups, int points)
    {
        var typeface = new Typeface(owner.FontFamily);
        var size = owner.FontSize > 0 ? owner.FontSize : 14;
        var probe = new FormattedText("0000000000", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, size, Avalonia.Media.Brushes.White);
        var cell = probe.WidthIncludingTrailingWhitespace / 10;
        var line = probe.Height;
        var row = Math.Ceiling(line + 4);
        var gap = Math.Round(cell * 0.7);
        return new GridMetrics
        {
            Typeface = typeface,
            FontSize = size,
            SmallFontSize = Math.Max(9, Math.Round(size * 0.78)),
            CellWidth = cell,
            LineHeight = line,
            RowHeight = row,
            ClockWidth = cell * 10,
            PrefixWidth = cell * (points > 0 ? 20 : 10),
            BlockLines = points + 1,
            GapWidth = gap,
            GroupWidth = cell * SignalGridLayout.GroupSize + gap,
            HeaderHeight = Math.Ceiling(row + 4),
            Groups = groups,
        };
    }
}

/// <summary>Pinceaux issus des ressources d'application (lot 6), avec repli si absents.</summary>
internal sealed class GridBrushes
{
    public required IBrush Good { get; init; }
    public required IBrush Medium { get; init; }
    public required IBrush Bad { get; init; }
    public required IBrush Lost { get; init; }
    public required IBrush Silent { get; init; }
    public required IBrush Outage { get; init; }
    /// <summary>Lot 28 : marquages des événements du poste (#58A6FF).</summary>
    public required IBrush Host { get; init; }
    public required IBrush Muted { get; init; }
    public required IBrush Text { get; init; }
    public required IBrush Panel { get; init; }
    public required IBrush PanelBorder { get; init; }
    public required IBrush LostCell { get; init; }
    public required IBrush GoodFaint { get; init; }
    public required IBrush HoverBand { get; init; }
    public required IBrush HoverCell { get; init; }
    public required IBrush Thumb { get; init; }
    public required IPen ThumbPen { get; init; }
    public required IPen RulerPen { get; init; }

    public static GridBrushes Fallback { get; } = Build(_ => null);

    public static GridBrushes From(Control owner) =>
        Build(key => owner.TryFindResource(key, owner.ActualThemeVariant, out var v) ? v as IBrush : null);

    public IBrush ForLevel(SignalLevel level) => level switch
    {
        SignalLevel.Medium => Medium,
        SignalLevel.Bad => Bad,
        SignalLevel.Lost => Lost,
        SignalLevel.Silent => Silent,
        _ => Good,
    };

    public IBrush ForMarker(MarkerKind kind) => kind switch
    {
        MarkerKind.RouteChanged => Medium,
        MarkerKind.NetworkLost => Lost,
        MarkerKind.NetworkRestored => Good,
        MarkerKind.PathChanged => Bad,
        MarkerKind.HostEvent => Host,
        _ => Muted,
    };

    private static GridBrushes Build(Func<string, IBrush?> find)
    {
        IBrush Get(string key, string fallback) => find(key) ?? new ImmutableSolidColorBrush(Color.Parse(fallback));
        static ImmutableSolidColorBrush Faint(IBrush brush, double opacity) =>
            new ImmutableSolidColorBrush(brush is ISolidColorBrush s ? s.Color : Colors.Gray, opacity);

        var good = Get("SignalGoodBrush", "#3FB950");
        var lost = Get("SignalLostBrush", "#F85149");
        var border = Get("PanelBorderBrush", "#39424D");
        return new GridBrushes
        {
            Good = good,
            Medium = Get("SignalMediumBrush", "#F2E03D"),
            Bad = Get("SignalBadBrush", "#F0883E"),
            Lost = lost,
            Silent = Get("SignalSilentBrush", "#6E7681"),
            Outage = Get("OutageBrush", "#94A0AB"),
            Host = Get("HostEventBrush", SignalGridText.HostEventColor),
            Muted = Get("MutedTextBrush", "#94A0AB"),
            Text = find("TextFillColorPrimaryBrush") ?? new ImmutableSolidColorBrush(Color.Parse("#E4E9EE")),
            Panel = Get("PanelBrush", "#1B2129"),
            PanelBorder = border,
            LostCell = Faint(lost, 0.18),
            GoodFaint = Faint(good, 0.55),
            HoverBand = new ImmutableSolidColorBrush(Colors.White, 0.045),
            HoverCell = new ImmutableSolidColorBrush(Colors.White, 0.18),
            Thumb = new ImmutableSolidColorBrush(Colors.White, 0.10),
            ThumbPen = new ImmutablePen(new ImmutableSolidColorBrush(Colors.White, 0.9), 1.5),
            RulerPen = new ImmutablePen(Faint(border, 1), 1),
        };
    }
}

/// <summary>Rendu prêt à dessiner d'une ligne de données, ou d'un bloc dans la vue « Tous les points ».</summary>
internal sealed class RowVisual
{
    public required FormattedText Prefix { get; init; }

    /// <summary>Une ligne par point, puis la destination.</summary>
    public required LineVisual[] Lines { get; init; }

    /// <summary>Plus aucun ping en vol : le rendu ne changera plus.</summary>
    public bool IsSettled => Array.TrueForAll(Lines, l => !l.HasPending);

    public static RowVisual Build(SignalGrid owner, in GridRow row, SessionInfo info)
    {
        var m = owner.Metrics;
        var b = owner.Brushes;
        var results = owner.Session!.Results;
        var classifier = owner.Classifier;
        var points = owner.Points;
        var lines = new LineVisual[points.Count + 1];
        for (var i = 0; i < points.Count; i++)
        {
            var point = points[i];
            lines[i] = LineVisual.Build(m, b, m.Text(PointText.Name(point.Role), b.Muted, m.SmallFontSize), point.Results, point.FirstSequence, row,
                r => point.Classify(r, classifier));
        }

        lines[^1] = LineVisual.Build(m, b, points.Count == 0 ? null : m.Text(PointText.Destination, b.Text, m.SmallFontSize), results, 0, row,
            r => classifier.Classify(r, info.Profile));
        var clock = row.Start < results.Count ? SignalGridText.Clock(SignalGridText.At(info, results[row.Start].OffsetMs)) : "";
        return new RowVisual { Prefix = m.Text(clock, b.Muted), Lines = lines };
    }
}

/// <summary>Symboles d'un point (ou de la destination) sur une ligne.</summary>
internal sealed class LineVisual
{
    /// <summary>Nom du point ; <c>null</c> dans la vue « Destination ».</summary>
    public required FormattedText? Name { get; init; }
    public required FormattedText?[] Groups { get; init; }
    /// <summary>Plages de colonnes perdues, bornes comprises (fond rouge léger).</summary>
    public required IReadOnlyList<(int First, int Last)> LostRuns { get; init; }
    public required bool HasPending { get; init; }

    /// <summary>Les cases d'avant <paramref name="firstSequence"/> (première séquence mesurée) restent vides.</summary>
    public static LineVisual Build(GridMetrics m, GridBrushes b, FormattedText? name, IResultStore results, int firstSequence, in GridRow row,
                                   Func<ProbeResult, SignalLevel> classify)
    {
        Span<ProbeResult> buffer = stackalloc ProbeResult[SignalGridLayout.MaxSymbolsPerRow];
        var n = results.CopyTo(row.Start, buffer[..row.Length]);
        var groups = new FormattedText?[(n + SignalGridLayout.GroupSize - 1) / SignalGridLayout.GroupSize];
        Span<char> chars = stackalloc char[SignalGridLayout.GroupSize];
        Span<SignalLevel> levels = stackalloc SignalLevel[SignalGridLayout.GroupSize];
        var lostRuns = new List<(int First, int Last)>();
        var hasPending = n < row.Length;

        for (var g = 0; g * SignalGridLayout.GroupSize < n; g++)
        {
            var start = g * SignalGridLayout.GroupSize;
            var len = Math.Min(SignalGridLayout.GroupSize, n - start);
            for (var i = 0; i < len; i++)
            {
                var level = classify(buffer[start + i]);
                levels[i] = level;
                chars[i] = SignalSymbols.ToChar(level);
                hasPending |= level == SignalLevel.Pending && row.Start + start + i >= firstSequence;
                if (level != SignalLevel.Lost) continue;
                var column = start + i;
                if (lostRuns.Count > 0 && lostRuns[^1].Last == column - 1) lostRuns[^1] = (lostRuns[^1].First, column);
                else lostRuns.Add((column, column));
            }

            var text = m.Text(new string(chars[..len]), b.Good);
            // Couleur par plages de même catégorie.
            for (var i = 0; i < len;)
            {
                var j = i + 1;
                while (j < len && levels[j] == levels[i]) j++;
                if (levels[i] is not (SignalLevel.Good or SignalLevel.Pending))
                    text.SetForegroundBrush(b.ForLevel(levels[i]), i, j - i);
                i = j;
            }

            groups[g] = text;
        }

        return new LineVisual { Name = name, Groups = groups, LostRuns = lostRuns, HasPending = hasPending };
    }
}

/// <summary>Surface de dessin de la grille : règle, lignes visibles, survol.</summary>
internal sealed class SignalGridCanvas : Control
{
    private readonly SignalGrid _owner;
    private Point? _pointer;
    private (int Row, int Line, int Column) _hover = (-1, -1, -1);

    public SignalGridCanvas(SignalGrid owner)
    {
        _owner = owner;
        Focusable = true;
        ClipToBounds = true;
        SizeChanged += (_, _) => _owner.OnCanvasResized();
    }

    public void ClearHover()
    {
        _pointer = null;
        _hover = (-1, -1, -1);
        _owner.HidePopup();
    }

    /// <summary>Recalcule la cible du survol (défilement, nouvelles données).</summary>
    public void RefreshHover()
    {
        if (_pointer is { } p) UpdateHover(p);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        _pointer = e.GetPosition(this);
        UpdateHover(_pointer.Value);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        ClearHover();
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        _owner.ScrollBy(-e.Delta.Y * 3 * _owner.Metrics.RowHeight);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && _owner.HandleKey(e.Key)) e.Handled = true;
    }

    /// <summary>Ligne, rang dans son bloc (points puis destination) et colonne ; -1 : hors de la grille, ou sur l'heure et le nom.</summary>
    private (int Row, int Line, int Column) HitTest(Point p)
    {
        var none = (-1, -1, -1);
        var m = _owner.Metrics;
        var layout = _owner.Layout;
        if (p.Y < m.HeaderHeight || p.X > m.GridRight + m.CellWidth) return none;
        var y = p.Y - m.HeaderHeight + _owner.Offset;
        var r = _owner.RowAt(y);
        if (r < 0 || r >= layout.RowCount) return none;

        ref readonly var row = ref layout[r];
        if (row.Kind != GridRowKind.Data) return (r, -1, -1);
        var line = (int)((y - _owner.TopOf(r)) / m.RowHeight);
        if (line >= m.BlockLines) return none;              // espace entre deux blocs

        var x = p.X - m.GridLeft;
        if (x < 0) return (r, line, -1);                    // préfixe : résumé de la ligne
        var g = (int)(x / m.GroupWidth);
        var inGroup = x - g * m.GroupWidth;
        if (g >= m.Groups || inGroup >= m.CellWidth * SignalGridLayout.GroupSize) return none;
        var c = g * SignalGridLayout.GroupSize + (int)(inGroup / m.CellWidth);
        return c < row.Length ? (r, line, c) : none;
    }

    private void UpdateHover(Point p)
    {
        var session = _owner.Session;
        var info = session?.Info;
        var hit = info is null ? (-1, -1, -1) : HitTest(p);
        if (hit != _hover) InvalidateVisual();
        _hover = hit;

        if (hit.Item1 < 0 || session is null || info is null)
        {
            _owner.HidePopup();
            return;
        }

        var m = _owner.Metrics;
        var b = _owner.Brushes;
        var layout = _owner.Layout;
        ref readonly var row = ref layout[hit.Item1];
        var rowTop = RowTop(hit.Item1) + Math.Max(0, hit.Item2) * m.RowHeight;

        if (row.Kind != GridRowKind.Data)
        {
            var (title, detail) = SignalGridText.MarkerTooltip(layout, row, info, session.State, session);
            var anchorX = Math.Min(p.X, m.GridRight);
            _owner.ShowPopup(title, detail, b.Muted, new Rect(anchorX, rowTop, 1, m.RowHeight));
            return;
        }

        var point = hit.Item2 < _owner.Points.Count ? _owner.Points[hit.Item2] : null;   // null : la destination
        if (hit.Item3 < 0)
        {
            ShowRowSummary(session, info, point, row, rowTop);
            return;
        }

        var seq = row.Start + hit.Item3;
        if (seq >= session.Results.Count) { _owner.HidePopup(); return; }
        var sent = session.Results[seq];
        var when = SignalGridText.ClockMs(SignalGridText.At(info, sent.OffsetMs));
        var anchor = new Rect(m.ColumnX(hit.Item3), rowTop, m.CellWidth, m.RowHeight);
        var timeoutMs = session.Options.Probe.TimeoutMs;
        var number = Lang.T($"ping n° {seq + 1}", $"ping #{seq + 1}");
        if (point is null)
        {
            var name = _owner.Points.Count == 0 ? "" : $"{PointText.Destination} · ";
            ShowPing($"{when} · {name}{number}", sent, _owner.Classifier.Classify(sent, info.Profile));
            return;
        }

        var pointTitle = $"{when} · {PointText.Name(point.Role)} ({point.Address}) · {number}";
        if (seq < point.FirstSequence || seq >= point.Results.Count)
        {
            _owner.ShowPopup(pointTitle, Lang.T("Pas de mesure : son adresse n'était pas encore connue.",
                "No measurement: its address was not known yet."), b.Muted, anchor);
            return;
        }

        var result = point.Results[seq];
        ShowPing(pointTitle, result, point.Classify(result, _owner.Classifier));

        void ShowPing(string title, in ProbeResult r, SignalLevel level) =>
            _owner.ShowPopup(title, SignalGridText.ProbeDetail(r, level, timeoutMs),
                level is SignalLevel.Pending or SignalLevel.Silent ? b.Muted : b.ForLevel(level), anchor);
    }

    private void ShowRowSummary(IMonitoringSession session, SessionInfo info, TestPoint? point, in GridRow row, double rowTop)
    {
        var m = _owner.Metrics;
        Span<ProbeResult> buffer = stackalloc ProbeResult[SignalGridLayout.MaxSymbolsPerRow];
        var n = session.Results.CopyTo(row.Start, buffer[..row.Length]);
        if (n == 0) { _owner.HidePopup(); return; }
        var from = SignalGridText.Clock(SignalGridText.At(info, buffer[0].OffsetMs));
        var to = SignalGridText.Clock(SignalGridText.At(info, buffer[n - 1].OffsetMs));
        var title = $"{from} → {to}";
        var anchor = new Rect(m.Left, rowTop, m.PrefixWidth - m.CellWidth, m.RowHeight);
        if (point is not null)
        {
            title = $"{PointText.Name(point.Role)} ({point.Address}) · {title}";
            n = point.Results.CopyTo(row.Start, buffer[..row.Length]);
            if (!point.HasReplied)
            {
                _owner.ShowPopup(title, SignalGridText.SilentPoint, _owner.Brushes.Muted, anchor);
                return;
            }
        }
        else if (_owner.Points.Count > 0)
        {
            title = $"{PointText.Destination} · {title}";
        }

        int sent = 0, ok = 0, lost = 0, max = -1, sum = 0;
        for (var i = 0; i < n; i++)
        {
            ref readonly var r = ref buffer[i];
            if (r.OffsetMs < 0) continue;   // avant la première mesure du point
            sent++;
            if (r.IsSuccess) { ok++; sum += r.RttMs; max = Math.Max(max, r.RttMs); }
            else if (r.IsFailure) lost++;
        }

        var detail = Lang.T($"{sent} pings · {lost} perdu{(lost > 1 ? "s" : "")}", $"{sent} pings · {lost} lost")
                     + (ok > 0 ? Lang.T($" · moy. {sum / ok} ms · max {max} ms", $" · avg. {sum / ok} ms · max {max} ms") : "");
        _owner.ShowPopup(title, detail, lost > 0 ? _owner.Brushes.Lost : _owner.Brushes.Muted, anchor);
    }

    private double RowTop(int row)
    {
        var m = _owner.Metrics;
        return Math.Round(m.HeaderHeight + _owner.TopOf(row) - _owner.Offset);
    }

    public override void Render(DrawingContext context)
    {
        var size = Bounds.Size;
        // Fond transparent : toute la surface réagit à la souris (règle du lot 6).
        context.FillRectangle(Avalonia.Media.Brushes.Transparent, new Rect(size));

        var m = _owner.Metrics;
        var b = _owner.Brushes;
        var layout = _owner.Layout;
        var session = _owner.Session;
        var info = session?.Info;

        if (session is null || info is null || layout.RowCount == 0)
        {
            var message = session is null
                ? Lang.T("Aucun test. Saisissez une destination puis Démarrer.", "No test. Enter a destination, then click Start.")
                : session.State == SessionState.Starting ? Lang.T("Résolution de la destination…", "Resolving the destination…") : Lang.T("Premier ping en cours…", "First ping in progress…");
            var text = m.Text(message, b.Muted, m.SmallFontSize + 1);
            context.DrawText(text, new Point(
                Math.Max(m.Left, Math.Round((size.Width - text.Width) / 2)),
                Math.Round((size.Height - text.Height) / 2)));
            return;
        }

        DrawRuler(context, m, b, session.Options.Probe.IntervalMs, size.Width);

        var viewTop = m.HeaderHeight;
        var viewHeight = Math.Max(0, size.Height - viewTop);
        using (context.PushClip(new Rect(0, viewTop, size.Width, viewHeight)))
        {
            var first = Math.Max(0, _owner.RowAt(_owner.Offset));
            var last = Math.Min(layout.RowCount - 1, _owner.RowAt(_owner.Offset + viewHeight));
            var textDy = Math.Round((m.RowHeight - m.LineHeight) / 2);

            for (var r = first; r <= last; r++)
            {
                ref readonly var row = ref layout[r];
                var top = RowTop(r);

                if (_hover.Row == r)
                    context.FillRectangle(b.HoverBand, new Rect(m.Left - 6, top + Math.Max(0, _hover.Line) * m.RowHeight, m.GridRight - m.Left + 12, m.RowHeight));

                if (row.Kind == GridRowKind.Data)
                    DrawDataRow(context, m, b, r, row, info, top, textDy);
                else
                    DrawMarkerRow(context, m, b, layout, row, info, session.State, top, textDy);
            }
        }
    }

    private static void DrawRuler(DrawingContext context, GridMetrics m, GridBrushes b, int intervalMs, double width)
    {
        var y = Math.Round((m.HeaderHeight - m.LineHeight * m.SmallFontSize / m.FontSize) / 2);
        context.DrawText(m.Text(Lang.T("Début", "Start"), b.Muted, m.SmallFontSize), new Point(m.Left, y));
        for (var g = 0; g < m.Groups; g++)
        {
            var label = m.Text(SignalGridText.RulerLabel(g, intervalMs), b.Muted, m.SmallFontSize);
            context.DrawText(label, new Point(m.ColumnX(g * SignalGridLayout.GroupSize), y));
        }

        var lineY = m.HeaderHeight - 0.5;
        context.DrawLine(b.RulerPen, new Point(m.Left - 6, lineY), new Point(Math.Min(width, m.GridRight + 6), lineY));
    }

    private void DrawDataRow(DrawingContext context, GridMetrics m, GridBrushes b, int index, in GridRow row,
                             SessionInfo info, double top, double textDy)
    {
        var visual = _owner.GetRowVisual(index, row, info);

        context.DrawText(visual.Prefix, new Point(m.Left, top + textDy));
        for (var l = 0; l < visual.Lines.Length; l++)
        {
            var line = visual.Lines[l];
            var y = top + l * m.RowHeight;
            if (line.Name is { } name) context.DrawText(name, new Point(m.NameLeft, y + Math.Round((m.RowHeight - name.Height) / 2)));

            // Fond rouge léger sous les pertes, par plages contiguës (les intervalles entre groupes inclus).
            foreach (var (first, last) in line.LostRuns)
            {
                var x0 = m.ColumnX(first);
                var x1 = m.ColumnX(last) + m.CellWidth;
                context.FillRectangle(b.LostCell, new Rect(x0, y + 1, x1 - x0, m.RowHeight - 2));
            }

            if (_hover.Row == index && _hover.Line == l && _hover.Column >= 0)
                context.FillRectangle(b.HoverCell, new Rect(m.ColumnX(_hover.Column) - 1, y, m.CellWidth + 2, m.RowHeight));

            for (var g = 0; g < line.Groups.Length; g++)
            {
                if (line.Groups[g] is { } text)
                    context.DrawText(text, new Point(m.ColumnX(g * SignalGridLayout.GroupSize), y + textDy));
            }
        }
    }

    private static void DrawMarkerRow(DrawingContext context, GridMetrics m, GridBrushes b, SignalGridLayout layout,
                                      in GridRow row, SessionInfo info, SessionState state, double top, double textDy)
    {
        var marker = layout.Markers[row.MarkerIndex];
        var brush = row.Kind == GridRowKind.Pause ? b.Muted : b.ForMarker(marker.Kind);
        context.DrawText(m.Text(SignalGridText.Clock(SignalGridText.At(info, marker.OffsetMs)), b.Muted), new Point(m.Left, top + textDy));

        var label = m.Text(SignalGridText.MarkerLabel(layout, row, info, state), brush, m.SmallFontSize);
        var labelY = top + Math.Round((m.RowHeight - label.Height) / 2);
        var x = m.NameLeft;
        // Pastille de couleur, puis libellé et filet jusqu'au bord droit de la grille.
        var dot = Math.Round(m.CellWidth * 0.6);
        context.FillRectangle(brush, new Rect(x, top + Math.Round((m.RowHeight - dot) / 2), dot, dot), (float)(dot / 2));
        x += dot + m.CellWidth * 0.6;
        context.DrawText(label, new Point(x, labelY));

        var lineX = x + label.Width + m.CellWidth;
        if (lineX < m.GridRight)
        {
            var y = Math.Round(top + m.RowHeight / 2) + 0.5;
            var pen = new ImmutablePen(new ImmutableSolidColorBrush(brush is ISolidColorBrush s ? s.Color : Colors.Gray, 0.35), 1);
            context.DrawLine(pen, new Point(lineX, y), new Point(m.GridRight, y));
        }
    }
}

/// <summary>
/// Vue d'ensemble du test entier (bande verticale à droite) : repère où se trouvent pertes et
/// latences élevées, sert de barre de défilement (clic / glisser).
/// </summary>
internal sealed class SignalOverviewBar : Control
{
    // Rangs d'affichage d'un pixel de la bande.
    private const byte None = 0, Good = 1, Medium = 2, Event = 3, Bad = 4, Host = 5, Lost = 6;

    private readonly SignalGrid _owner;
    private byte[] _pixels = [];
    private bool[] _ticks = [];   // pertes isolées : une ligne d'un pixel, pour ne pas faire croire à une coupure
    private PixelSums[] _sums = [];
    private int _builtVersion = -1;
    private double _builtHeight = -1;
    private double _builtScale = -1;
    private bool _dragging;

    public SignalOverviewBar(SignalGrid owner)
    {
        _owner = owner;
        Cursor = new Cursor(StandardCursorType.Hand);
        ToolTip.SetTip(this, Lang.T("Vue d'ensemble du test : cliquer ou glisser pour naviguer",
            "Test overview: click or drag to navigate"));
    }

    private double Scale => Bounds.Height / Math.Max(_owner.ContentHeight, Math.Max(1, _owner.ViewHeight));

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        _dragging = true;
        e.Pointer.Capture(this);
        Navigate(e.GetPosition(this).Y);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragging) Navigate(e.GetPosition(this).Y);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _dragging = false;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _dragging = false;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        _owner.ScrollBy(-e.Delta.Y * 3 * _owner.Metrics.RowHeight);
        e.Handled = true;
    }

    private void Navigate(double y)
    {
        var scale = Scale;
        if (scale <= 0) return;
        _owner.ScrollTo(y / scale - _owner.ViewHeight / 2);
    }

    /// <summary>
    /// Agrège les lignes couvertes par chaque pixel (comptes cumulés) puis choisit un rang :
    /// une coupure prend toute sa durée, une perte isolée une ligne fine, une période dégradée ressort, une latence isolée non.
    /// </summary>
    private void Rebuild(double height, double scale)
    {
        var layout = _owner.Layout;
        var size = Math.Max(0, (int)Math.Ceiling(height));
        if (_pixels.Length != size)
        {
            _pixels = new byte[size];
            _ticks = new bool[size];
            _sums = new PixelSums[size];
        }
        else
        {
            Array.Clear(_pixels);
            Array.Clear(_ticks);
            Array.Clear(_sums);
        }

        for (var r = 0; r < layout.RowCount; r++)
        {
            ref readonly var row = ref layout[r];
            var top = _owner.TopOf(r) * scale;
            var y0 = Math.Clamp((int)Math.Floor(top), 0, size - 1);
            var y1 = Math.Clamp((int)Math.Ceiling(_owner.TopOf(r + 1) * scale), y0 + 1, size);
            _ticks[y0] |= row.Lost > 0;
            for (var y = y0; y < y1; y++)
            {
                ref var sum = ref _sums[y];
                if (row.Kind == GridRowKind.Data)
                {
                    sum.Done += row.Done;
                    sum.Medium += row.Medium;
                    sum.Bad += row.Bad;
                    sum.Lost += row.Lost;
                    sum.Outage |= row.HasOutage;
                }
                else if (layout.Markers[row.MarkerIndex].Kind == MarkerKind.NetworkLost)
                {
                    sum.Outage = true;
                }
                else if (layout.Markers[row.MarkerIndex].Kind == MarkerKind.HostEvent)
                {
                    sum.Host = true;
                }
                else
                {
                    sum.Event = true;
                }
            }
        }

        for (var y = 0; y < size; y++)
        {
            ref readonly var s = ref _sums[y];
            _pixels[y] =
                s.Outage || (s.Lost >= 3 && s.Lost * 20 >= s.Done) ? Lost                       // ≥ 5 % de pertes
                : s.Host ? Host
                : s.Done > 0 && s.Bad * 20 >= s.Done && s.Bad >= 2 ? Bad                        // ≥ 5 % de « mauvais »
                : s.Event ? Event
                : s.Done > 0 && (s.Medium + s.Bad) * 100 >= s.Done * 15 ? Medium               // ≥ 15 % au-dessus de « bon »
                : s.Done > 0 ? Good
                : None;
        }

        // Un test long tasse plusieurs lignes par pixel : coupures et événements du poste gardent au moins 2 px.
        for (var y = size - 1; y > 0; y--)
        {
            if (_pixels[y - 1] >= Host && _pixels[y] < _pixels[y - 1]) _pixels[y] = _pixels[y - 1];
        }

        _builtVersion = layout.Version;
        _builtHeight = height;
        _builtScale = scale;
    }

    private struct PixelSums
    {
        public int Done, Medium, Bad, Lost;
        public bool Outage, Event, Host;
    }

    public override void Render(DrawingContext context)
    {
        var size = Bounds.Size;
        var b = _owner.Brushes;
        context.FillRectangle(b.Panel, new Rect(size), 3);
        if (_owner.Session?.Info is null || _owner.Layout.RowCount == 0 || size.Height < 1) return;

        var scale = Scale;
        if (_builtVersion != _owner.Layout.Version || _builtHeight != size.Height || Math.Abs(_builtScale - scale) > 1e-9)
            Rebuild(size.Height, scale);

        // Plages contiguës de même rang.
        for (var y = 0; y < _pixels.Length;)
        {
            var rank = _pixels[y];
            var end = y + 1;
            while (end < _pixels.Length && _pixels[end] == rank) end++;
            var brush = rank switch
            {
                Good => b.GoodFaint,
                Medium => b.Medium,
                Event => b.Outage,
                Bad => b.Bad,
                Host => b.Host,
                Lost => b.Lost,
                _ => null,
            };
            if (brush is not null)
                context.FillRectangle(brush, new Rect(1, y, size.Width - 2, end - y));
            y = end;
        }

        // Calées sur les pixels de l'écran : à 125 ou 150 %, une ligne aussi fine serait floue et presque invisible.
        var dpi = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var line = Math.Max(1, Math.Round(dpi)) / dpi;
        for (var y = 0; y < _ticks.Length; y++)
        {
            if (_ticks[y] && _pixels[y] != Lost) context.FillRectangle(b.Lost, new Rect(1, Math.Floor(y * dpi) / dpi, size.Width - 2, line));
        }

        // Fenêtre visible.
        var thumbTop = _owner.Offset * scale;
        var thumbHeight = Math.Max(12, _owner.ViewHeight * scale);
        if (thumbHeight < size.Height - 0.5)
        {
            var rect = new Rect(0.5, Math.Min(thumbTop, size.Height - thumbHeight) + 0.5, size.Width - 1, thumbHeight - 1);
            context.DrawRectangle(b.Thumb, b.ThumbPen, rect, 2, 2);
        }
    }
}

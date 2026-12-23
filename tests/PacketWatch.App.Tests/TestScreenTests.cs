using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PacketWatch.App.Controls;
using PacketWatch.App.ViewModels;
using PacketWatch.App.Views;
using PacketWatch.Core.Analysis;
using PacketWatch.Core.Localization;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Saving;
using PacketWatch.Core.Service;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.UiTests;

/// <summary>Application réelle (App.axaml, thème, polices), rendue par Skia dans une fenêtre sans écran.</summary>
public static class HeadlessApp
{
    /// <summary>Une seule fenêtre à la fois : les classes de test qui en ouvrent une partagent cette collection.</summary>
    public const string Collection = "Fenêtre";

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<PacketWatch.App.App>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>Écran du test simple dans la vraie fenêtre : il s'ouvre, tient dans la place disponible et réagit aux clics.</summary>
[Collection(HeadlessApp.Collection)]
public sealed class TestScreenTests
{
    private static async Task Show(double width, double height, UiLanguage language, Action<Window, TestTabViewModel> check, string destination = "exemple.fr",
        IServiceTester? service = null, IServiceRouteTracer? route = null, IRouterReplyPermission? permission = null)
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        await session.Dispatch(() =>
        {
            Lang.Use(language);
            var vm = new MainWindowViewModel(service is null ? new ShownTest.Factory() : new ShownTest.Factory(StabilityState.Stable), a => Dispatcher.UIThread.Post(a), null,
                new ShownTest.NoTargets(), new ShownTest.NoWifi(), null, new ShownTest.NoCards(),
                serviceTester: service, routeTracer: route, routerReplies: permission);
            var window = new MainWindow { DataContext = vm, Width = width, Height = height };
            window.Show();
            var tab = vm.OpenTestTab(destination, null)!;
            tab.StartCommand.Execute(null);
            Render(window);
            check(window, tab);
        }, CancellationToken.None);
    }

    /// <summary>Mise en page puis dessin complet : une erreur dans le rendu d'un contrôle fait échouer le test.</summary>
    private static void Render(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(window.CaptureRenderedFrame());
    }

    private static Button[] RoutePoints(Window window) =>
        [.. window.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("point"))];

    private static Button[] Zones(Window window) =>
        [.. window.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("zone"))];

    /// <summary>« Récapitulatif », « Ce poste », « Chemin réseau ».</summary>
    private static Button[] SideViews(Window window) =>
        [.. window.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "SideViews").Children.OfType<Button>()];

    private static string[] VisibleTexts(Window window) =>
        [.. window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Bounds.Width > 0).Select(t => t.Text ?? "")];

    private static Rect InWindow(Visual visual, Window window) =>
        new(visual.TranslatePoint(default, window)!.Value, visual.Bounds.Size);

    /// <summary>Anneaux, ronds et lignes de tous les points sur la même horizontale, chaque rond au centre de son anneau.</summary>
    private static void AssertAligned(Button[] points, Window window)
    {
        var axis = double.NaN;
        foreach (var point in points)
        {
            var circles = point.GetVisualDescendants().OfType<Ellipse>().Where(e => e.IsEffectivelyVisible).Select(e => InWindow(e, window).Center).ToArray();
            var lines = point.GetVisualDescendants().OfType<Border>().Where(b => b.IsEffectivelyVisible && b.Height == 3).Select(b => InWindow(b, window).Center.Y);
            if (double.IsNaN(axis)) axis = circles[0].Y;
            Assert.All(circles, c => Assert.Equal(circles[0].X, c.X, 0.01));
            Assert.All(circles.Select(c => c.Y).Concat(lines), y => Assert.Equal(axis, y, 0.01));
        }
    }

    /// <summary>Branche Internet : elle part du centre d'un point de la route, son rond est au-dessus et son texte dans la fenêtre.</summary>
    private static void AssertBranch(Button[] points, TestTabViewModel tab, Window window)
    {
        Assert.True(tab.Route.HasBranch);
        var start = window.GetVisualDescendants().OfType<Line>().Single(l => l.Name == "BranchStart");
        var from = start.TranslatePoint(start.StartPoint, window)!.Value;
        var centers = points.Select(p => InWindow(p.GetVisualDescendants().OfType<Ellipse>().First(e => e.IsEffectivelyVisible), window).Center);
        Assert.Contains(centers, c => Math.Abs(c.X - from.X) < 1 && Math.Abs(c.Y - from.Y) < 0.5);

        var ring = window.GetVisualDescendants().OfType<Panel>().Single(p => p.Name == "InternetPoint");
        var circles = ring.GetVisualDescendants().OfType<Ellipse>().Select(e => InWindow(e, window).Center).ToArray();
        Assert.Equal(circles[0].X, circles[1].X, 0.01);
        Assert.Equal(circles[0].Y, circles[1].Y, 0.01);
        Assert.Equal(from.Y - 24, circles[0].Y, 0.5);
        var detail = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == tab.Route.BranchDetail && t.IsEffectivelyVisible);
        Assert.True(InWindow(detail, window).Right <= window.Width, "texte de la branche hors de la fenêtre");
    }

    /// <summary>Les lignes de la grille vont jusqu'à la barre de défilement : il reste moins d'un groupe de 10 symboles.</summary>
    private static void AssertFilled(SignalGrid grid)
    {
        var m = grid.Metrics;
        var width = grid.GetVisualDescendants().OfType<SignalGridCanvas>().Single().Bounds.Width;
        Assert.Equal(m.Groups, grid.Layout.RowGroups);
        Assert.InRange(width - m.GridRight, 0, m.GroupWidth + m.CellWidth);
    }

    [Theory]
    [InlineData(1380, 700, UiLanguage.French)]
    [InlineData(1920, 1040, UiLanguage.English)]
    [InlineData(1024, 700, UiLanguage.French)]
    [InlineData(720, 560, UiLanguage.English)]
    public Task Screen_fits_the_window(double width, double height, UiLanguage language) => Show(width, height, language, (window, tab) =>
    {
        var points = RoutePoints(window);
        Assert.Equal(tab.Route.Points.Count, points.Length);
        Assert.InRange(points.Length, 3, 13);
        Assert.All(points, p => Assert.True(p.Bounds.Width >= 110, $"point de {p.Bounds.Width} px"));
        Assert.True(InWindow(points[^1], window).Right <= width + 0.5, "route hors de la fenêtre");

        AssertAligned(points, window);
        AssertBranch(points, tab, window);

        var grid = window.GetVisualDescendants().OfType<SignalGrid>().Single();
        Assert.True(grid.Bounds.Height >= 80, $"grille de {grid.Bounds.Height} px");
        Assert.True(grid.Bounds.Width >= 340, $"grille de {grid.Bounds.Width} px");
        AssertFilled(grid);

        var test = InWindow(window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ServiceButton"), window);
        var port = InWindow(window.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "ServicePortBox"), window);
        Assert.InRange(port.Left - test.Right, 0, 20);   // « Tester » juste avant le port

        var export = InWindow(window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ExportButton"), window);
        Assert.True(export.Right <= width, "barre de contrôle hors de la fenêtre");

        var texts = VisibleTexts(window);
        Assert.Contains(tab.Recap.Headline, texts);
        Assert.Contains(tab.DiagnosisText, texts);
        Assert.Contains(language == UiLanguage.French ? "Carte et compteurs" : "Card and counters", texts);
        Assert.Contains(language == UiLanguage.French ? "Détail du chemin réseau, équipement par équipement" : "Network path details, device by device", texts);
        var zones = Zones(window);
        Assert.Equal(InWindow(points[0], window).Left, InWindow(zones[0], window).Left, 1.5);
        Assert.Equal(InWindow(points[1], window).Left, InWindow(zones[1], window).Left, 1.5);   // la seconde zone commence sous la box
        var views = SideViews(window);
        Assert.Equal(3, views.Length);
        Assert.All(views, v => Assert.True(InWindow(v, window).Right <= width - 10, $"« {v.Content} » hors du panneau"));
        var losses = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == tab.LostOfSentText);
        Assert.True(InWindow(losses, window).Bottom <= height + 0.5, "statistiques hors de la fenêtre");
    });

    // ── Port testé, sous la route du ping ────────────────────────────────

    /// <summary>Port 1433 sans réponse : DNS et ping corrects.</summary>
    private sealed class BlockedPort : IServiceTester
    {
        public int Runs { get; private set; }

        public Task<ServiceReport> RunAsync(ServiceTarget target, ServiceTestOptions options, IProgress<ServiceStepResult>? progress, CancellationToken cancellationToken)
        {
            Runs++;
            return Task.FromResult(new ServiceReport(target,
            [
                new(ServiceStep.Dns, ServiceStepStatus.Ok) { Address = options.Address, ElapsedMs = 8 },
                new(ServiceStep.Ping, ServiceStepStatus.Ok) { ElapsedMs = 12 },
                new(ServiceStep.Port, ServiceStepStatus.Failed, ServiceIssue.PortTimeout),
                new(ServiceStep.Https, ServiceStepStatus.NotRun),
            ]));
        }
    }

    private sealed class KnownRoute(Func<int, ServiceRoute> route) : IServiceRouteTracer
    {
        public Task<ServiceRoute?> TraceAsync(System.Net.IPEndPoint target, System.Net.IPAddress? source, ServiceStepResult port, PathSnapshot path,
                                              CancellationToken cancellationToken) => Task.FromResult<ServiceRoute?>(route(target.Port));
    }

    private sealed class Permission(PermissionResult result) : IRouterReplyPermission
    {
        public Task<bool> IsGrantedAsync(CancellationToken cancellationToken) => Task.FromResult(false);
        public Task<PermissionResult> RequestAsync() => Task.FromResult(result);
    }

    [Theory]
    [InlineData(1380, 700, UiLanguage.French)]
    [InlineData(1920, 1040, UiLanguage.English)]
    [InlineData(1024, 700, UiLanguage.French)]
    [InlineData(900, 560, UiLanguage.English)]
    public Task Blocked_port_is_drawn_under_the_ping_route(double width, double height, UiLanguage language) => Show(width, height, language, (window, tab) =>
    {
        WaitFor(() => tab.Service.Route is not null);
        Render(window);
        Save(window, $"port-bloque-{width}-{language}");

        var points = RoutePoints(window);
        AssertAligned(points, window);
        AssertBranch(points, tab, window);
        var lane = window.GetVisualDescendants().OfType<ItemsControl>().Single(c => c.Name == "PortLane");
        Assert.Equal(points.Length, tab.Route.Lane.Points.Count);
        var circles = lane.GetVisualDescendants().OfType<Ellipse>().Where(e => e.IsEffectivelyVisible).ToArray();
        var cross = lane.GetVisualDescendants().OfType<Panel>().Single(p => p.Classes.Contains("cross") && p.IsEffectivelyVisible);
        var y = InWindow(circles[0], window).Center.Y;
        Assert.All(circles, c => Assert.Equal(y, InWindow(c, window).Center.Y, 0.01));
        Assert.Equal(y, InWindow(cross, window).Center.Y, 0.01);
        // Chaque point du port est sous un point du ping ; la croix est à mi-chemin de deux points.
        var pingX = points.Select(p => InWindow(p.GetVisualDescendants().OfType<Ellipse>().First(e => e.IsEffectivelyVisible), window).Center.X).ToArray();
        Assert.All(circles.Where(c => c.Parent != cross), c => Assert.Contains(pingX, x => Math.Abs(x - InWindow(c, window).Center.X) < 1));
        var cut = tab.Route.Lane.Points.ToList().FindIndex(p => p.IsCutAfter);
        Assert.Equal((pingX[cut] + pingX[cut + 1]) / 2, InWindow(cross, window).Center.X, 1.0);

        var grid = window.GetVisualDescendants().OfType<SignalGrid>().Single();
        Assert.True(grid.Bounds.Height >= 40, $"grille de {grid.Bounds.Height} px");
        var losses = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == tab.LostOfSentText);
        Assert.True(InWindow(losses, window).Bottom <= height + 0.5, "statistiques hors de la fenêtre");

        // Le détail s'ouvre seul ; un bouton rend les mesures du ping.
        Assert.True(tab.Side.IsPath);
        var texts = VisibleTexts(window);
        Assert.Contains("1433", string.Join('|', texts), StringComparison.Ordinal);
        Assert.Contains(tab.Path.ConclusionTitle, texts);
        Assert.Contains(Lang.T("Service bloqué", "Service blocked"), texts);
        Assert.Equal(StabilityState.Outage, tab.Stability);   // pastille rouge de l'onglet
        Assert.Contains(tab.Path.ReturnDetail, texts);
        Assert.Contains("20", tab.Path.ReturnDetail, StringComparison.Ordinal);
        Assert.Equal(12, tab.Path.PortHops.Count);
        Assert.Equal(4, tab.Path.PortHops.ToList().FindIndex(h => h.IsCut));
        tab.Path.ToggleCompareCommand.Execute(null);
        Render(window);
        Assert.Contains(tab.Path.Hops[0].Average, VisibleTexts(window));
        Assert.Contains(tab.Path.ConclusionTitle, VisibleTexts(window));
    }, "exemple.fr:1433", new BlockedPort(), new KnownRoute(port => new ServiceRoute(port, ServiceRouteVerdict.LostOnTheWay, 4, 12)
    {
        Last = System.Net.IPAddress.Parse("198.51.100.4"), Next = System.Net.IPAddress.Parse("198.51.100.8"), Answering = [1, 2, 3, 4],
    }));

    [Theory]
    [InlineData(PermissionResult.Granted)]
    [InlineData(PermissionResult.Declined)]
    [InlineData(PermissionResult.Failed)]
    public Task Hidden_replies_offer_a_permission(PermissionResult result)
    {
        var service = new BlockedPort();
        return Show(1380, 700, UiLanguage.French, (window, tab) =>
        {
            WaitFor(() => tab.Service.Route is not null);
            Render(window);
            Save(window, "reponses-cachees");
            Assert.Contains("Bloqué, endroit inconnu", VisibleTexts(window));
            var allow = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "AllowRepliesButton" && b.IsEffectivelyVisible);
            Assert.Equal(1, service.Runs);
            var footer = InWindow(window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == tab.LostOfSentText), window).Top;
            Assert.True(InWindow(allow, window).Bottom < footer, "bouton caché par une longue route");

            allow.Command!.Execute(null);
            WaitFor(() => result == PermissionResult.Granted ? service.Runs == 2 : tab.Service.PermissionText is not null);
            Render(window);
            Assert.Equal(result == PermissionResult.Granted ? 2 : 1, service.Runs);
            if (result != PermissionResult.Granted) Assert.Contains(tab.Service.PermissionText!, VisibleTexts(window));
        }, "exemple.fr:1433", service, new KnownRoute(port => new ServiceRoute(port, ServiceRouteVerdict.Unlocated, 0, 12) { AreRepliesHidden = true }),
            new Permission(result));
    }

    /// <summary>Image de la fenêtre, seulement si <c>PACKETWATCH_CAPTURES</c> donne un dossier.</summary>
    private static void Save(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("PACKETWATCH_CAPTURES") is not { Length: > 0 } folder) return;
        System.IO.Directory.CreateDirectory(folder);
#pragma warning disable CS0618
        window.CaptureRenderedFrame()!.Save(System.IO.Path.Combine(folder, name + ".png"));
#pragma warning restore CS0618
    }

    [Fact]
    public Task Grid_follows_the_splitter() => Show(1920, 1040, UiLanguage.French, (window, tab) =>
    {
        var grid = window.GetVisualDescendants().OfType<SignalGrid>().Single();
        var symbols = grid.Layout.RowSymbols;
        Assert.True(symbols > 60, $"{symbols} symboles par ligne");

        tab.Shared.SidePanelWidth = 1200;
        Render(window);
        AssertFilled(grid);
        Assert.True(grid.Layout.RowSymbols < symbols);

        tab.Shared.SidePanelWidth = 320;
        Render(window);
        AssertFilled(grid);
        Assert.True(grid.Layout.RowSymbols > symbols);
    });

    [Fact]
    public Task All_points_share_the_columns_of_the_destination() => Show(1380, 700, UiLanguage.French, (window, tab) =>
    {
        var grid = window.GetVisualDescendants().OfType<SignalGrid>().Single();
        Button View(string text) => window.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("view") && b.Content as string == text);
        Assert.Contains("on", View("Destination").Classes);
        var height = grid.ContentHeight;
        var symbols = grid.Layout.RowSymbols;

        View("Tous les points").Command!.Execute(null);
        Render(window);
        Assert.Contains("on", View("Tous les points").Classes);
        Assert.Equal(3, grid.Points.Count);
        Assert.Equal(4, grid.Metrics.BlockLines);
        Assert.True(grid.ContentHeight > 3 * height);
        Assert.True(grid.IsLive);
        AssertFilled(grid);
        for (var row = 0; row < grid.Layout.RowCount; row++)
        {
            Assert.Equal(row, grid.RowAt(grid.TopOf(row)));
            Assert.Equal(row, grid.RowAt(grid.TopOf(row + 1) - 0.1));
        }

        View("Destination").Command!.Execute(null);
        Render(window);
        Assert.Empty(grid.Points);
        Assert.Equal(symbols, grid.Layout.RowSymbols);
        Assert.Equal(height, grid.ContentHeight);
    });

    [Fact]
    public Task Saved_test_opens_with_the_same_screen() => Show(1380, 700, UiLanguage.French, (window, tab) =>
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"pw-{Guid.NewGuid():N}.pwtest");
        try
        {
            Assert.True(TestFile.Write(tab.DisplayedSession!, path).Success);
            var vm = (MainWindowViewModel)window.DataContext!;
            var opened = vm.OpenTestTab("", null)!;
            opened.Reopen(TestFile.Read(path).Session!);
            Render(window);

            var points = RoutePoints(window);
            Assert.Equal(tab.Route.Points.Count, points.Length);
            AssertAligned(points, window);
            AssertBranch(points, opened, window);
            var grid = window.GetVisualDescendants().OfType<SignalGrid>().Single();
            AssertFilled(grid);
            Assert.Equal(300, opened.DisplayedSession!.Results.Count);
            var texts = VisibleTexts(window);
            Assert.Contains(opened.Recap.Headline, texts);
            Assert.Contains(opened.ProgressText, texts);
            Assert.Contains("Instantané en lecture seule", texts);
            Assert.DoesNotContain("Démarrer", texts);
            Assert.DoesNotContain("Pause", texts);
            Assert.DoesNotContain("Enregistrer", texts);
            Assert.DoesNotContain("Service", texts);
            Assert.True(window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ExportButton").IsEffectivelyVisible);

            opened.ViewPointsCommand.Execute(null);
            Render(window);
            Assert.Equal(3, grid.Points.Count);
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    });

    [Theory]
    [InlineData(1380, 700, UiLanguage.French)]
    [InlineData(720, 560, UiLanguage.English)]
    public Task Comparison_fits_the_window(double width, double height, UiLanguage language) => Show(width, height, language, (window, tab) =>
    {
        var folder = System.IO.Directory.CreateTempSubdirectory("pw-ui-").FullName;
        try
        {
            var path = System.IO.Path.Combine(folder, "test.pwtest");
            Assert.True(TestFile.Write(tab.DisplayedSession!, path).Success);
            var measures = TestMeasures.From(TestFile.Read(path).Session!);
            var vm = (MainWindowViewModel)window.DataContext!;
            var comparison = new ComparisonTabViewModel(() => Task.FromResult<string?>(null));
            vm.Tabs.Add(comparison);
            vm.SelectedTab = comparison;
            Render(window);
            Assert.Contains(comparison.Reference.PickText, VisibleTexts(window));

            // Référence : 10 min avec des coupures ; comparé : 10 min sans perte.
            comparison.Reference.Show(measures with { MeasuredMs = 600_000, Outages = 8, LossRuns = 8, LongestOutageMs = 2000 }, path);
            comparison.Compared.Show(measures with
            {
                MeasuredMs = 600_000, Outages = 0, LossRuns = 0, LongestOutageMs = 0, StartedAt = measures.StartedAt.AddHours(1),
                Statistics = new StatisticsSnapshot(3000, 3000, 0, 9, 11, 30, 0, null, 1.2),
                Synthesis = new RecapSynthesis(RecapTone.Good, Lang.T("Aucune anomalie.", "Nothing abnormal."), ""),
            }, path);
            comparison.Refresh();
            Render(window);

            var texts = VisibleTexts(window);
            Assert.Contains(comparison.Result!.Headline, texts);
            Assert.All(comparison.Result.Rows, r => Assert.Contains(r.Label, texts));
            Assert.Equal(4, comparison.Result.Points.Count);
            Assert.All(comparison.Result.Points, p => Assert.Contains(p.Status, texts));
            Assert.Equal(12, comparison.Result.Route!.Rows.Count);
            Assert.Contains(comparison.Result.Route.Hint, texts);
            var chart = window.GetVisualDescendants().OfType<ComparisonChart>().Single();
            Assert.True(chart.IsEffectivelyVisible && chart.Bounds.Width >= 500, $"courbes de {chart.Bounds.Width} px");
            Assert.Contains(language == UiLanguage.French ? "Référence : 3 pertes" : "Reference: 3 losses", chart.Describe(20_500), StringComparison.Ordinal);
            var slots = window.GetVisualDescendants().OfType<ContentControl>().Where(c => c.Name is "ReferenceSlot" or "ComparedSlot").Select(c => InWindow(c, window)).ToArray();
            Assert.Equal(2, slots.Length);
            Assert.Equal(slots[0].Width, slots[1].Width, 1.5);   // arrondi au pixel
            Assert.True(slots[0].Width >= 260, $"emplacement de {slots[0].Width} px");
            Assert.All(window.GetVisualDescendants().OfType<ComparisonView>().Single().GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Bounds.Width > 0),
                t => Assert.True(InWindow(t, window).Right <= width + 0.5, $"« {t.Text} » hors de la fenêtre"));
        }
        finally
        {
            System.IO.Directory.Delete(folder, recursive: true);
        }
    });

    [Theory]
    [InlineData(1380, 700, UiLanguage.French)]
    [InlineData(720, 560, UiLanguage.English)]
    public Task Dragging_on_the_curves_zooms_and_a_double_click_comes_back(double width, double height, UiLanguage language) => Show(width, height, language, (window, tab) =>
    {
        var folder = System.IO.Directory.CreateTempSubdirectory("pw-ui-").FullName;
        try
        {
            var path = System.IO.Path.Combine(folder, "test.pwtest");
            Assert.True(TestFile.Write(tab.DisplayedSession!, path).Success);
            var session = TestFile.Read(path).Session!;
            var measures = TestMeasures.From(session);
            var comparison = new ComparisonTabViewModel(() => Task.FromResult<string?>(null));
            var vm = (MainWindowViewModel)window.DataContext!;
            vm.Tabs.Add(comparison);
            vm.SelectedTab = comparison;
            comparison.Reference.Show(measures, path, session);
            comparison.Compared.Show(measures, path, session);
            comparison.Refresh();
            Render(window);
            var chart = window.GetVisualDescendants().OfType<ComparisonChart>().Single();
            var start = window.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "PeriodStartBox");
            var end = window.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "PeriodEndBox");
            Assert.Equal(("0:00", "1:00"), (start.Text, end.Text));

            // De 24 à 48 s : après la coupure.
            chart.BringIntoView();
            Render(window);
            Point At(double share) => new(InWindow(chart, window).X + 56 + (chart.Bounds.Width - 64) * share, InWindow(chart, window).Y + 60);
            window.MouseDown(At(0.405), MouseButton.Left);
            window.MouseMove(At(0.795), RawInputModifiers.LeftMouseButton);
            Render(window);
            window.MouseUp(At(0.795), MouseButton.Left);
            WaitFor(() => comparison.Period is not null);
            Render(window);

            Assert.Equal(new TimeWindow(24_000, 48_000), comparison.Period);
            Assert.Equal(("0:24", "0:48"), (start.Text, end.Text));
            Assert.Equal(0, comparison.Reference.Measures!.Statistics.Lost);
            Assert.Contains(comparison.Result!.Period!, VisibleTexts(window));
            Assert.All(window.GetVisualDescendants().OfType<ComparisonView>().Single().GetVisualDescendants().OfType<Control>().Where(c => c is TextBlock or TextBox or Button && c.IsEffectivelyVisible && c.Bounds.Width > 0),
                c => Assert.True(InWindow(c, window).Right <= width + 0.5, $"{c.GetType().Name} {c.Name} hors de la fenêtre"));

            // Entrée dans un champ : la période écrite.
            start.Focus();
            start.Text = "0:10";
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            WaitFor(() => comparison.Period == new TimeWindow(10_000, 48_000));
            Assert.Equal(10, comparison.Reference.Measures!.Statistics.Lost);

            chart.BringIntoView();
            Render(window);
            for (var i = 0; i < 2; i++)
            {
                window.MouseDown(At(0.5), MouseButton.Left);
                window.MouseUp(At(0.5), MouseButton.Left);
            }

            WaitFor(() => comparison.Period is null);
            Render(window);
            Assert.Equal(("0:00", "1:00"), (start.Text, end.Text));
        }
        finally
        {
            System.IO.Directory.Delete(folder, recursive: true);
        }
    });

    /// <summary>Attend un calcul fait hors de l'écran.</summary>
    private static void WaitFor(Func<bool> isDone)
    {
        for (var i = 0; i < 500 && !isDone(); i++)
        {
            Thread.Sleep(10);
            Dispatcher.UIThread.RunJobs();
        }

        Assert.True(isDone(), "calcul non terminé");
    }

    [Fact]
    public Task Clicking_the_route_opens_the_details_and_comes_back() => Show(1380, 700, UiLanguage.French, (window, tab) =>
    {
        void AssertOpen(int view, bool computer, bool path)
        {
            Assert.Equal([view == 0, view == 1, view == 2], SideViews(window).Select(b => b.Classes.Contains("on")));
            Assert.Equal([computer, path], Zones(window).Select(b => b.Classes.Contains("on")));
            Assert.Equal(computer, tab.Route.Points[0].IsOpen);
        }

        Assert.Contains("Ce qui s'est passé", VisibleTexts(window));
        AssertOpen(0, false, false);

        RoutePoints(window)[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Render(window);
        Assert.True(tab.Side.IsPath);
        Assert.True(window.GetVisualDescendants().OfType<PathPanel>().Single().IsEffectivelyVisible);
        Assert.DoesNotContain("Ce qui s'est passé", VisibleTexts(window));
        AssertOpen(2, false, true);

        RoutePoints(window)[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Render(window);
        Assert.True(tab.Side.IsHost);
        Assert.True(window.GetVisualDescendants().OfType<HostPanel>().Single().IsEffectivelyVisible);

        AssertOpen(1, true, false);

        SideViews(window)[0].Command!.Execute(null);
        Render(window);
        Assert.Contains("Ce qui s'est passé", VisibleTexts(window));
        AssertOpen(0, false, false);

        Zones(window)[0].Command!.Execute(null);
        Render(window);
        Assert.True(tab.Side.IsHost);
    });
}

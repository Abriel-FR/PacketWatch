using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PacketWatch.App.Controls;
using PacketWatch.App.ViewModels;
using PacketWatch.App.Views;
using PacketWatch.Core.Localization;

namespace PacketWatch.UiTests;

/// <summary>Application réelle (App.axaml, thème, polices), rendue par Skia dans une fenêtre sans écran.</summary>
public static class HeadlessApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<PacketWatch.App.App>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>Écran du test simple dans la vraie fenêtre : il s'ouvre, tient dans la place disponible et réagit aux clics.</summary>
public sealed class TestScreenTests
{
    private static async Task Show(double width, double height, UiLanguage language, Action<Window, TestTabViewModel> check)
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        await session.Dispatch(() =>
        {
            Lang.Use(language);
            var vm = new MainWindowViewModel(new ShownTest.Factory(), a => Dispatcher.UIThread.Post(a), null,
                new ShownTest.NoTargets(), new ShownTest.NoWifi(), null, new ShownTest.NoCards());
            var window = new MainWindow { DataContext = vm, Width = width, Height = height };
            window.Show();
            var tab = vm.OpenTestTab("exemple.fr", null)!;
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
    [InlineData(720, 480, UiLanguage.English)]
    public Task Screen_fits_the_window(double width, double height, UiLanguage language) => Show(width, height, language, (window, tab) =>
    {
        var points = RoutePoints(window);
        Assert.Equal(tab.Route.Points.Count, points.Length);
        Assert.InRange(points.Length, 3, 13);
        Assert.All(points, p => Assert.True(p.Bounds.Width >= 110, $"point de {p.Bounds.Width} px"));
        Assert.True(InWindow(points[^1], window).Right <= width + 0.5, "route hors de la fenêtre");

        AssertAligned(points, window);

        var grid = window.GetVisualDescendants().OfType<SignalGrid>().Single();
        Assert.True(grid.Bounds.Height >= 80, $"grille de {grid.Bounds.Height} px");
        Assert.True(grid.Bounds.Width >= 340, $"grille de {grid.Bounds.Width} px");
        AssertFilled(grid);

        var texts = VisibleTexts(window);
        Assert.Contains(tab.Recap.Headline, texts);
        Assert.Contains(tab.DiagnosisText, texts);
        Assert.Contains(language == UiLanguage.French ? "Cliquez sur un point pour voir le détail du chemin réseau complet." : "Click a point to see the details of the full network path.", texts);
        var losses = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == tab.LostOfSentText);
        Assert.True(InWindow(losses, window).Bottom <= height + 0.5, "statistiques hors de la fenêtre");
    });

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
    public Task Clicking_the_route_opens_the_details_and_comes_back() => Show(1380, 700, UiLanguage.French, (window, tab) =>
    {
        Assert.Contains("Ce qui s'est passé", VisibleTexts(window));

        RoutePoints(window)[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Render(window);
        Assert.True(tab.Side.IsPath);
        Assert.True(window.GetVisualDescendants().OfType<PathPanel>().Single().IsEffectivelyVisible);
        Assert.DoesNotContain("Ce qui s'est passé", VisibleTexts(window));

        RoutePoints(window)[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Render(window);
        Assert.True(tab.Side.IsHost);
        Assert.True(window.GetVisualDescendants().OfType<HostPanel>().Single().IsEffectivelyVisible);

        tab.Side.ShowRecapCommand.Execute(null);
        Render(window);
        Assert.Contains("Ce qui s'est passé", VisibleTexts(window));
    });
}

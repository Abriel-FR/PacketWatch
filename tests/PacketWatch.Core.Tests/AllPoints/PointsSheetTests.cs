using PacketWatch.App.ViewModels;
using PacketWatch.Core.Export;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Tests.Export.Xlsx;
using PacketWatch.Core.Tests.Lot31;
using static PacketWatch.Core.Tests.Analysis.RecapFixtures;
using static PacketWatch.Core.Tests.Lot31.Lot31Fixtures;

namespace PacketWatch.Core.Tests.AllPoints;

/// <summary>Onglet « Tous les points » du rapport Excel.</summary>
public sealed class PointsSheetTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pw-points-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    /// <summary>112 pings, lien coupé au 50e puis rétabli au 56e : la box répond, Internet tombe avec la destination, l'opérateur est muet.</summary>
    private static ExportSource Source()
    {
        var f = TestFixture.Sample();
        var outage = new string('.', 50) + "xxxxxx" + new string('.', 56);
        f.Points.AddRange(Points(new string('.', 112), new string('x', 112), outage));
        return f.Build();
    }

    private async Task<string> Export(ExportSource source)
    {
        var path = Path.Combine(_dir, "r.xlsx");
        var result = await TestExporter().ExportAsync(source, new ExportOptions(), path, null, CancellationToken.None);
        Assert.True(result.Success, result.Detail);
        return path;
    }

    [Fact]
    public async Task Each_block_shows_every_point_in_the_same_columns()
    {
        using var reader = new XlsxTestReader(await Export(Source()));
        Assert.Equal("Tous les points", reader.Sheets().ElementAt(1).Name);
        var s = new SheetView(reader, "Tous les points");
        Assert.Equal("1.1.1.1", s.Text("B", s.Row("Internet")));

        var ruler = s.Row("Début du bloc");
        var box = s.Row("Box", after: ruler);
        Assert.Equal(["Box", "Opérateur", "Internet", "Destination"], Enumerable.Range(box, 4).Select(r => s.Text("A", r)));
        Assert.Equal(50, s.RowCells(box).Count(c => c.Value == "|"));       // bloc coupé au marquage du lien, comme la grille
        Assert.Equal(50, s.RowCells(box + 1).Count(c => c.Value == "·"));
        Assert.Contains("Lien coupé", s.Text("B", box + 4));

        var during = s.Row("Box", after: box);
        Assert.Equal(s["B", box]!.Style, s["B", during]!.Style);            // la box répond pendant la coupure
        Assert.NotEqual(s["B", box]!.Style, s["B", during + 2]!.Style);
        Assert.Equal(s["B", during + 3]!.Style, s["B", during + 2]!.Style);   // Internet tombe avec la destination
    }

    [Fact]
    public async Task Sheet_is_absent_when_only_the_destination_was_pinged()
    {
        using var reader = new XlsxTestReader(await Export(TestFixture.Sample().Build()));
        Assert.DoesNotContain(reader.Sheets(), s => s.Name == "Tous les points");
    }

    [Fact]
    public void Export_window_lists_the_sheet()
    {
        var vm = new ExportViewModel(new CsvExporter(), Source(), _ => "");
        Assert.Equal(["Récap", "Tous les points", "Chemin réseau"], vm.ReportSheets.Take(3).Select(l => l.Name));
        Assert.StartsWith("destination, Box, Opérateur, Internet aux mêmes instants", vm.ReportSheets[1].Detail);
    }
}

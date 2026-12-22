using System.Diagnostics;
using System.IO.Compression;
using System.Xml;
using PacketWatch.Core.Export.Xlsx;
using Xunit.Abstractions;

namespace PacketWatch.Core.Tests.Export.Xlsx;

/// <summary>Hors parallélisme : la mémoire mesurée est celle du processus, les autres tests la fausseraient.</summary>
[CollectionDefinition(nameof(XlsxVolumeTests), DisableParallelization = true)]
public class XlsxVolumeCollection;

/// <summary>Lot 20 : 1 million de cellules (≈ 55 h de test à 200 ms) en temps et mémoire bornés.</summary>
[Collection(nameof(XlsxVolumeTests))]
public class XlsxVolumeTests(ITestOutputHelper output)
{
    private const int Rows = 20_000;
    private const int Columns = 50;

    private static readonly XlsxStyle[] Levels =
        [XlsxStyle.Good, XlsxStyle.Good, XlsxStyle.Good, XlsxStyle.Medium, XlsxStyle.Bad, XlsxStyle.Lost, XlsxStyle.Silent, XlsxStyle.Gap];

    private static readonly string[] Symbols = ["|", "|", "|", ":", "-", "X", "·", " "];

    [Fact]
    public void One_million_cells_stream_in_bounded_time_and_memory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pw-xlsx-volume-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "volume.xlsx");
        try
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            var baseline = GC.GetTotalMemory(true);
            var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
            long midMemory = 0;
            var start = new DateTime(2026, 10, 22, 8, 15, 32, 0);

            var sw = Stopwatch.StartNew();
            XlsxFile.Write(path, w =>
            {
                var s = w.AddSheet("Données", new XlsxSheetOptions
                {
                    Columns = [new XlsxColumn(1, 24), new XlsxColumn(2, Columns, 3)],
                    FreezeRows = 1,
                    FreezeColumns = 1,
                    AutoFilter = new XlsxAutoFilter(),
                });
                for (var row = 0; row < Rows; row++)
                {
                    s.BeginRow().Date(start.AddMilliseconds(row * 200L * (Columns - 1)));
                    for (var col = 1; col < Columns; col++)
                    {
                        var k = (row * 7 + col) % Levels.Length;
                        s.String(Symbols[k], Levels[k]);
                    }

                    if (row == Rows / 2) midMemory = GC.GetTotalMemory(true) - baseline;
                }

                Assert.Equal((long)Rows * Columns, w.CellCount);
            });
            sw.Stop();

            var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
            var size = new FileInfo(path).Length;
            output.WriteLine($"1 000 000 cellules : {sw.ElapsedMilliseconds} ms, fichier {size / 1024.0 / 1024.0:F1} Mo, " +
                             $"mémoire retenue à mi-parcours {midMemory / 1024.0 / 1024.0:F1} Mo, allocations {allocated / 1024.0 / 1024.0:F0} Mo");

            // Écriture au fil de l'eau : rien n'est retenu par cellule (1 M cellules en mémoire ≈ 100 Mo et plus).
            Assert.True(midMemory < 16 * 1024 * 1024, $"Mémoire retenue : {midMemory} octets");
            // Large marge pour une machine chargée ou une compilation Debug (≈ 1 à 3 s mesurées).
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(30), $"Durée : {sw.Elapsed}");
            Assert.True(size < 20 * 1024 * 1024, $"Taille : {size}");

            // Relecture en flux : nombre de cellules, dernière référence, filtre.
            using var zip = ZipFile.OpenRead(path);
            using var stream = zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
            using var reader = XmlReader.Create(stream);
            long cells = 0;
            string? last = null, filter = null;
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element) continue;
                if (reader.LocalName == "c")
                {
                    cells++;
                    last = reader.GetAttribute("r");
                }
                else if (reader.LocalName == "autoFilter")
                {
                    filter = reader.GetAttribute("ref");
                }
            }

            Assert.Equal((long)Rows * Columns, cells);
            Assert.Equal("AX20000", last);
            Assert.Equal("A1:AX20000", filter);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Cancellation_stops_a_large_write_quickly()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pw-xlsx-cancel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var cts = new CancellationTokenSource();
            long cellsAtCancel = 0, cellsAtStop = 0;
            Assert.ThrowsAny<OperationCanceledException>(() => XlsxFile.Write(Path.Combine(dir, "v.xlsx"), w =>
            {
                var s = w.AddSheet("Données");
                try
                {
                    for (var row = 0; row < Rows; row++)
                    {
                        s.BeginRow();
                        for (var col = 0; col < Columns; col++) s.String("|", XlsxStyle.Good);
                        if (row == 1000)
                        {
                            cellsAtCancel = w.CellCount;
                            cts.Cancel();
                        }
                    }
                }
                finally
                {
                    cellsAtStop = w.CellCount;
                }
            }, cancellationToken: cts.Token));
            Assert.InRange(cellsAtStop - cellsAtCancel, 1, XlsxWriter.CancellationCheckCells);
            Assert.Empty(Directory.GetFiles(dir));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}

using System.Net;
using System.Text;
using Microsoft.Extensions.Time.Testing;
using PacketWatch.Core.Export;
using PacketWatch.Core.Export.Xlsx;
using PacketWatch.Core.Host;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Multi;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Tests.Export.Xlsx;
using PacketWatch.Core.Tests.Lot30;
using Xunit;
using static PacketWatch.Core.Tests.Lot31.Lot31Fixtures;

namespace PacketWatch.Core.Tests.Lot31;

/// <summary>Lot 31 : rapport Excel et CSV d'un multi-cibles (<see cref="XlsxMultiReportExporter"/>), instantané d'une session.</summary>
public sealed class MultiReportTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pw-lot31m-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static int Col(int index) => XlsxReportExporter.GridColumn(index);

    private async Task<string> ExportAsync(MultiExportSource source, ExportOptions? options = null, XlsxMultiReportExporter? exporter = null)
    {
        var path = Path.Combine(_dir, $"m-{Guid.NewGuid():N}.xlsx");
        var result = await (exporter ?? MultiExporter()).ExportAsync(source, options ?? new ExportOptions(), path, null, CancellationToken.None);
        Assert.True(result.Success, result.Detail);
        Assert.Equal([path], result.Files);
        return path;
    }

    private async Task<ExportResult> CsvAsync(MultiExportSource source, string name, ExportOptions? options = null, XlsxMultiReportExporter? exporter = null) =>
        await (exporter ?? MultiExporter()).ExportAsync(source, (options ?? new ExportOptions()) with { FileFormat = ExportFileFormat.Csv },
            Path.Combine(_dir, name), null, CancellationToken.None);

    private static string[] Lines(string file) =>
        File.ReadAllText(file, Encoding.UTF8).TrimStart('﻿').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

    // ------------------------------------------------------------------ Classeur

    [Fact]
    public async Task Workbook_has_recap_lanes_host_and_optional_data()
    {
        using (var reader = new XlsxTestReader(await ExportAsync(MultiFixture.Sample().Build())))
        {
            Assert.Equal(["Récap", "Couloirs", "Poste"], reader.Sheets().Select(s => s.Name));
            Assert.Contains("xl/styles.xml", reader.EntryNames);
            Assert.Contains("[Content_Types].xml", reader.EntryNames);
        }

        using (var reader = new XlsxTestReader(await ExportAsync(MultiFixture.Sample().Build(), new ExportOptions { IncludeRawData = true })))
        {
            Assert.Equal(["Récap", "Couloirs", "Poste", "Données"], reader.Sheets().Select(s => s.Name));
        }

        using (var reader = new XlsxTestReader(await ExportAsync(MultiFixture.Sample().Build(), new ExportOptions { IncludeHost = false })))
        {
            Assert.Equal(["Récap", "Couloirs"], reader.Sheets().Select(s => s.Name));
            Assert.False(new SheetView(reader, "Couloirs").Contains("Lien coupé"));
        }
    }

    [Fact]
    public async Task English_workbook_has_no_french_text_left()
    {
        using var _ = Lang.Scope(UiLanguage.English);
        using var reader = new XlsxTestReader(await ExportAsync(MultiFixture.Sample().Build()));

        Assert.Equal(["Summary", "Lanes", "Computer"], reader.Sheets().Select(s => s.Name));
        for (var i = 1; i <= 3; i++)
        {
            Assert.All(reader.Cells(i).Values.Where(c => c.Value is not null),
                c => Assert.DoesNotMatch("[éèêëàâçùûôîÉÀÊ]| : | %",
                    c.Value!.Replace("Opérateur", "", StringComparison.Ordinal)));   // libellé fourni par le jeu d'essai
        }
    }

    [Fact]
    public async Task No_host_multi_writes_the_disabled_text()
    {
        var f = MultiFixture.Sample();
        f.Host = HostExportSnapshot.Off;
        using var reader = new XlsxTestReader(await ExportAsync(f.Build()));
        Assert.True(new SheetView(reader, "Poste").Contains(XlsxReportExporter.HostDisabledText));
    }

    [Fact]
    public void Suggested_file_name_has_the_multi_prefix_and_format_extension()
    {
        var info = MultiFixture.Sample().Build().Info;
        var exporter = MultiExporter();
        Assert.Equal("PacketWatch_multi_8.8.8.8_20261025-0815.xlsx", exporter.SuggestFileName(info, ExportFileFormat.Excel));
        Assert.Equal("PacketWatch_multi_8.8.8.8_20261025-0815.csv", exporter.SuggestFileName(info, ExportFileFormat.Csv));
    }

    // ------------------------------------------------------------------ Récap

    [Fact]
    public async Task Recap_has_destination_card_period_and_targets()
    {
        var f = MultiFixture.Sample();
        f.CardUsed = Card;
        using var reader = new XlsxTestReader(await ExportAsync(f.Build()));
        var s = new SheetView(reader, "Récap");
        Assert.Equal("PacketWatch — Rapport de diagnostic multi-cibles", s.Text("A", 1));
        Assert.EndsWith("· poste TEST-PC", s.Text("A", 2));
        Assert.Equal("8.8.8.8", s.Text("B", s.Row("Destination")));
        Assert.Equal("192.168.1.50", s.Text("B", s.Row("IP source")));
        Assert.Equal("imposée (Ethernet, 192.168.1.50)", s.Text("B", s.Row("Carte")));
        Assert.Equal(Local(0), SheetView.Serial(s.Text("B", s.Row("Début"))!), TimeSpan.FromSeconds(1));
        Assert.Equal(Local(MultiFixture.OffsetOf(MultiFixture.Rounds)), SheetView.Serial(s.Text("B", s.Row("Fin"))!), TimeSpan.FromSeconds(1));
        Assert.Equal(130, s["B", s.Row("Tours")]!.Number);
        Assert.Equal("5 : Passerelle · DNS, 10.0.0.50, Opérateur, Internet, 8.8.8.8", s.Text("B", s.Row("Cibles")));
        Assert.Equal("200 ms, timeout 1000 ms", s.Text("B", s.Row("Intervalle")));
    }

    [Fact]
    public async Task Recap_writes_the_verdict_detail_and_chain_as_text()
    {
        using var reader = new XlsxTestReader(await ExportAsync(MultiFixture.Sample().Build()));
        var s = new SheetView(reader, "Récap");
        var verdict = s.Row("Verdict", after: s.Row("Verdict"));
        Assert.Equal("Pertes à partir de : accès opérateur", s.Text("B", verdict));
        Assert.Equal((int)XlsxStyle.BadText, s["B", verdict]!.Style);
        Assert.Equal("Pertes de la destination sur 1 min : 7,50 %. 100,00 % de ces pertes tombent au même tour qu'une perte de « Opérateur ».",
            s.Text("B", s.Row("Détail")));
        Assert.Equal("Ce poste (192.168.1.50) → Passerelle · DNS 0 % → 10.0.0.50 0 % → [Opérateur 7,5 %] → Internet 7,5 % → 8.8.8.8 7,5 %",
            s.Text("B", s.Row("Chaîne")));
        Assert.False(s.Contains("Voir Poste"));
    }

    [Theory]
    [InlineData(LocalizationZone.None, "Aucune perte à localiser", XlsxStyle.GoodText)]
    [InlineData(LocalizationZone.Pending, "Analyse en cours…", XlsxStyle.Muted)]
    [InlineData(LocalizationZone.LocalNetwork, "Pertes à partir de : réseau local", XlsxStyle.BadText)]
    [InlineData(LocalizationZone.BeyondOperator, "Pertes à partir de : au-delà de l'opérateur", XlsxStyle.BadText)]
    [InlineData(LocalizationZone.DestinationSide, "Pertes côté destination", XlsxStyle.BadText)]
    public async Task Recap_verdict_title_and_tone_follow_the_zone(LocalizationZone zone, string title, XlsxStyle style)
    {
        var f = MultiFixture.Sample();
        f.Verdict = new LocalizationVerdict(zone, zone is LocalizationZone.LocalNetwork or LocalizationZone.BeyondOperator ? "net" : null, 0.5, false);
        using var reader = new XlsxTestReader(await ExportAsync(f.Build()));
        var s = new SheetView(reader, "Récap");
        var verdict = s.Row("Verdict", after: s.Row("Verdict"));
        Assert.Equal(title, s.Text("B", verdict));
        Assert.Equal((int)style, s["B", verdict]!.Style);
        Assert.Equal(title, MultiReportText.VerdictTitle(zone));
    }

    [Fact]
    public async Task Recap_suggests_the_host_sheet_and_writes_the_probable_cause()
    {
        var f = MultiFixture.Sample();
        f.Verdict = new LocalizationVerdict(LocalizationZone.LocalNetwork, "gw", 5, SuggestHostCheck: true);
        f.Host = f.Host! with { Correlation = new HostCorrelation([], [], HostEventCategory.Link) };
        using var reader = new XlsxTestReader(await ExportAsync(f.Build()));
        var s = new SheetView(reader, "Récap");
        Assert.StartsWith("Événements du poste dans la même minute", s.Text("B", s.Row("Voir Poste")));
        Assert.Equal("Cause probable : lien réseau", s.Text("B", s.Row("Cause (poste)")));
    }

    [Fact]
    public async Task Recap_lane_table_has_loss_latency_jitter_and_simultaneous_losses()
    {
        using var reader = new XlsxTestReader(await ExportAsync(MultiFixture.Sample().Build()));
        var s = new SheetView(reader, "Récap");
        var header = s.Row("Cible");
        Assert.Equal(XlsxMultiReportExporter.LaneTableColumns, s.RowCells(header).Select(c => c.Value));

        var gw = header + 1;
        Assert.Equal("Passerelle · DNS", s.Text("A", gw));
        Assert.Equal("192.168.1.254", s.Text("B", gw));
        Assert.Equal(130, s["D", gw]!.Number);
        Assert.Equal(0, s["E", gw]!.Number);
        Assert.Equal((int)XlsxStyle.Percent2, s["E", gw]!.Style);
        Assert.Equal("passerelle et DNS", s.Text("L", gw));

        var c1 = header + 2;
        Assert.Equal(70, s["C", c1]!.Number);
        Assert.Equal(60, s["D", c1]!.Number);
        Assert.Equal("ajoutée au tour 70", s.Text("L", c1));

        var op = header + 3;
        Assert.Equal("7,69 %", s.Text("E", op));             // perte cumul ≥ 1 % : orange
        Assert.Equal((int)XlsxStyle.BadText, s["E", op]!.Style);
        Assert.Equal("7,50 %", s.Text("F", op));
        Assert.Equal(8.5, s["G", op]!.Number);
        Assert.Equal(152, s["H", op]!.Number);
        Assert.Equal(1.2, s["I", op]!.Number);
        Assert.Equal("100,00 %", s.Text("J", op));
        Assert.Equal(1, s["K", op]!.Number);

        var dst = header + 5;
        Assert.Equal("8.8.8.8", s.Text("A", dst));
        Assert.Equal(ReportFormat.None, s.Text("J", dst));
        Assert.Equal(ReportFormat.None, s.Text("K", dst));
        Assert.Equal("destination", s.Text("L", dst));
    }

    [Fact]
    public async Task Recap_lists_merged_pause_host_event_and_destination_outage_with_origin()
    {
        using var reader = new XlsxTestReader(await ExportAsync(MultiFixture.Sample().Build()));
        var s = new SheetView(reader, "Récap");
        var header = s.Row("Heure");
        Assert.Equal("Origine", s.Text("B", header));
        Assert.Equal("Événement", s.Text("C", header));
        Assert.StartsWith("Pause de 7 s · reprise à ", s.Text("C", header + 1));
        Assert.Equal("test", s.Text("B", header + 1));
        Assert.StartsWith("Coupure de la destination · 10 pings perdus consécutifs", s.Text("C", header + 2));
        Assert.Equal("coupure", s.Text("B", header + 2));
        Assert.Equal("Lien coupé (3 s)", s.Text("C", header + 3));
        Assert.Equal("poste", s.Text("B", header + 3));
        Assert.Null(s.Text("C", header + 4));
    }

    // ------------------------------------------------------------------ Couloirs

    [Fact]
    public async Task Lanes_are_written_in_blocks_of_60_rounds_aligned_on_the_common_round()
    {
        using var reader = new XlsxTestReader(await ExportAsync(MultiFixture.Sample().Build()));
        var s = new SheetView(reader, "Couloirs");
        var first = s.Row("tours 0 à 59", "B");
        Assert.Equal(Local(0), SheetView.Serial(s.Text("A", first)!));
        Assert.Equal(["Passerelle · DNS", "10.0.0.50", "Opérateur", "Internet", "8.8.8.8"],
            Enumerable.Range(first + 1, 5).Select(r => s.Text("A", r)));
        var gw = first + 1;
        Assert.Equal(1 + 60, s.RowCells(gw).Count());                       // libellé + 60 cases
        Assert.Equal((int)XlsxStyle.Good, s[SheetView.ColumnName(Col(0)), gw]!.Style);
        Assert.Equal((int)XlsxStyle.Good, s[SheetView.ColumnName(Col(59)), gw]!.Style);
        Assert.Null(s[SheetView.ColumnName(Col(10) - 1), gw]);             // séparateur de groupe
        Assert.Single(s.RowCells(first + 2));                               // 10.0.0.50 : pas encore ajoutée

        // Pause : une ligne, puis bloc 60 à 99 coupé par l'événement du poste (tour 100), puis 100 à 129.
        var pause = first + 6;
        Assert.StartsWith("Pause de 7 s", s.Text("B", pause));
        Assert.Equal((int)XlsxStyle.GapLabel, s["B", pause]!.Style);
        Assert.Contains($"B{pause}:BN{pause}", s.Merges());
        Assert.Equal("tours 60 à 99", s.Text("B", pause + 1));
        Assert.Equal(Local(MultiFixture.OffsetOf(60)), SheetView.Serial(s.Text("A", pause + 1)!));
        var host = pause + 7;
        Assert.Equal("Lien coupé (3 s)", s.Text("B", host));
        Assert.Equal((int)XlsxStyle.HostLabel, s["B", host]!.Style);
        Assert.Equal("tours 100 à 129", s.Text("B", host + 1));
        Assert.Equal(host + 6, s.MaxRow);
    }

    [Fact]
    public async Task Lanes_leave_absent_rounds_empty_and_color_losses()
    {
        using var reader = new XlsxTestReader(await ExportAsync(MultiFixture.Sample().Build()));
        var s = new SheetView(reader, "Couloirs");
        var block = s.Row("tours 60 à 99", "B");
        var c1 = block + 2;
        Assert.Null(s[SheetView.ColumnName(Col(9)), c1]);                  // tour 69 : avant l'ajout
        Assert.Equal((int)XlsxStyle.Good, s[SheetView.ColumnName(Col(10)), c1]!.Style);   // tour 70
        Assert.Equal(1 + 30, s.RowCells(c1).Count());

        var op = block + 3;
        var lost = SheetView.ColumnName(Col(30));                           // tour 90
        Assert.Equal("|", s.Text(lost, op));
        Assert.Equal((int)XlsxStyle.Lost, s[lost, op]!.Style);
        Assert.Equal((int)XlsxStyle.Good, s[lost, block + 1]!.Style);       // passerelle : pas de perte au même tour
    }

    [Fact]
    public async Task Lanes_use_the_profile_of_each_target()
    {
        var f = MultiFixture.Sample();
        var gw = f.Stores["gw"];
        gw.Complete(new ProbeResult(5, MultiFixture.OffsetOf(5), 30, ProbeStatus.Success));   // 30 ms : moyen en LAN
        using var reader = new XlsxTestReader(await ExportAsync(f.Build()));
        var s = new SheetView(reader, "Couloirs");
        var first = s.Row("tours 0 à 59", "B");
        Assert.Equal((int)XlsxStyle.Medium, s[SheetView.ColumnName(Col(5)), first + 1]!.Style);
    }

    [Fact]
    public async Task Unresolved_lane_has_an_empty_row()
    {
        var f = MultiFixture.Sample();
        f.Lanes[3] = f.Lanes[3] with { Address = null };
        using var reader = new XlsxTestReader(await ExportAsync(f.Build()));
        var s = new SheetView(reader, "Couloirs");
        var row = s.Row("Internet (non résolue)");
        Assert.Single(s.RowCells(row));
        var recap = new SheetView(reader, "Récap");
        Assert.Equal("non résolue", recap.Text("B", recap.Row("Internet")));
        Assert.Equal("non sondée", recap.Text("L", recap.Row("Internet")));
    }

    [Fact]
    public void Estimate_counts_lane_rows_and_data_rows()
    {
        var exporter = MultiExporter();
        var excel = exporter.Estimate(MultiFixture.Sample().Build(), new ExportOptions { IncludeRawData = true });
        Assert.Equal(3 * 6 + 2, excel.GridRows);
        Assert.Equal(130 * 4 + 60 + 3, excel.DataRows);
        Assert.Equal(3, excel.EventRows);
        var csv = exporter.Estimate(MultiFixture.Sample().Build(), new ExportOptions { FileFormat = ExportFileFormat.Csv });
        Assert.Equal(583, csv.DataRows);
        Assert.Equal(584, csv.TotalRows);
        var noRaw = exporter.Estimate(MultiFixture.Sample().Build(), new ExportOptions());
        Assert.Equal(0, noRaw.DataRows);
    }

    // ------------------------------------------------------------------ Poste et Données

    [Fact]
    public async Task Host_sheet_of_a_multi_target_lists_the_events()
    {
        using var reader = new XlsxTestReader(await ExportAsync(MultiFixture.Sample().Build()));
        var s = new SheetView(reader, "Poste");
        var header = s.Row("Heure");
        Assert.Equal("Lien coupé (3 s)", s.Text("C", header + 1));
        Assert.Equal("aucune perte dans les 5 s", s.Text("D", header + 1));
        Assert.Equal(0, s["D", s.Row("Reçus en erreur")]!.Number);
    }

    [Fact]
    public async Task Data_sheet_has_one_row_per_round_and_target_then_events()
    {
        using var reader = new XlsxTestReader(await ExportAsync(MultiFixture.Sample().Build(), new ExportOptions { IncludeRawData = true }));
        var s = new SheetView(reader, "Données");
        Assert.Equal(XlsxMultiReportExporter.DataColumns, s.RowCells(1).Select(c => c.Value));
        Assert.Equal(1 + 583, s.MaxRow);
        Assert.Equal((int)XlsxStyle.DateTimeMs, s["A", 2]!.Style);
        Assert.Equal(["ping", "0", "Passerelle · DNS", "192.168.1.254", "2", "bon", "ok", "test"],
            new[] { "C", "D", "E", "F", "G", "H", "I", "K" }.Select(c => s.Text(c, 2)));
        Assert.Equal("Opérateur", s.Text("E", 3));                          // tour 0 : pas de 10.0.0.50
        var pause = s.Row("Pause", "J");
        Assert.Equal("60", s.Text("D", pause));
        Assert.Equal("test", s.Text("K", pause));
        Assert.Equal("Reprise", s.Text("J", pause + 1));
        Assert.Equal("60", s.Text("D", pause + 2));
        Assert.Equal("ping", s.Text("C", pause + 2));
        var host = s.Row("Lien coupé (3 s)", "J");
        Assert.Equal("poste", s.Text("K", host));
        var lost = s.Row("90", "D", after: s.Row("89", "D", after: pause));
        Assert.Null(s.Text("G", lost + 2));                                 // opérateur au tour 90 : pas de rtt
        Assert.Equal("timeout", s.Text("I", lost + 2));
        Assert.Equal("perdu", s.Text("H", lost + 2));
    }

    [Fact]
    public async Task Data_sheet_above_the_limit_is_refused()
    {
        var exporter = MultiExporter(maxDataRows: 100);
        var path = Path.Combine(_dir, "big.xlsx");
        var result = await exporter.ExportAsync(MultiFixture.Sample().Build(), new ExportOptions { IncludeRawData = true }, path, null,
            CancellationToken.None);
        Assert.Equal(ExportError.TooManyRows, result.Error);
        Assert.False(File.Exists(path));
        Assert.True((await exporter.ExportAsync(MultiFixture.Sample().Build(), new ExportOptions(), path, null, CancellationToken.None)).Success);
    }

    [Fact]
    public async Task Partial_period_restricts_rounds_and_markers()
    {
        var options = new ExportOptions { FromOffsetMs = MultiFixture.OffsetOf(100), IncludeRawData = true };
        Assert.Equal(150, MultiExporter().Estimate(MultiFixture.Sample().Build(), options).DataRows);
        using var reader = new XlsxTestReader(await ExportAsync(MultiFixture.Sample().Build(), options));
        var s = new SheetView(reader, "Couloirs");
        Assert.Equal("tours 100 à 129", s.Text("B", s.Row("tours", "B", prefix: true)));
        Assert.False(s.Contains("Lien coupé"));
        Assert.True(new SheetView(reader, "Récap").Contains("Période exportée"));
    }

    [Fact]
    public async Task Empty_period_is_nothing_to_export()
    {
        var result = await MultiExporter().ExportAsync(MultiFixture.Sample().Build(), new ExportOptions { FromOffsetMs = 10_000_000 },
            Path.Combine(_dir, "none.xlsx"), null, CancellationToken.None);
        Assert.Equal(ExportError.NothingToExport, result.Error);
    }

    [Fact]
    public async Task Cancelled_export_leaves_no_file()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var path = Path.Combine(_dir, "cancel.xlsx");
        var result = await MultiExporter().ExportAsync(MultiFixture.Sample().Build(), new ExportOptions(), path, null, cts.Token);
        Assert.Equal(ExportError.Cancelled, result.Error);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    // ------------------------------------------------------------------ CSV multi-cibles

    [Fact]
    public async Task Csv_has_the_data_columns_french_format_and_accents()
    {
        var result = await CsvAsync(MultiFixture.Sample().Build(), "multi.csv");
        Assert.True(result.Success, result.Detail);
        var file = Assert.Single(result.Files);
        Assert.Equal([0xEF, 0xBB, 0xBF], File.ReadAllBytes(file)[..3]);
        var lines = Lines(file);
        Assert.Equal("horodatage;decalage_ms;type;tour;cible;ip;rtt_ms;categorie;statut;evenement;origine", lines[0]);
        Assert.Equal(584, lines.Length);
        Assert.Equal(583, result.RowsWritten);
        Assert.Equal($"{Local(0):dd/MM/yyyy HH:mm:ss,fff};0;ping;0;Passerelle · DNS;192.168.1.254;2;bon;ok;;test", lines[1]);
        Assert.Contains(lines, l => l.Contains(";Opérateur;80.10.20.1;;perdu;timeout;;test", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.EndsWith(";evenement;100;;;;;;Lien coupé (3 s);poste", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Csv_international_format_uses_commas_and_iso_dates()
    {
        var result = await CsvAsync(MultiFixture.Sample().Build(), "multi-int.csv", new ExportOptions { Format = CsvFormat.International });
        var file = Assert.Single(result.Files);
        Assert.NotEqual(0xEF, File.ReadAllBytes(file)[0]);
        var lines = Lines(file);
        Assert.Equal(string.Join(',', XlsxMultiReportExporter.DataColumns), lines[0]);
        Assert.StartsWith("2026-10-25T08:15:32.000+01:00,0,ping,0,", lines[1]);
    }

    [Fact]
    public async Task Csv_is_split_at_the_excel_limit_like_lot_15()
    {
        var exporter = MultiExporter(maxRowsPerFile: 200);
        var result = await CsvAsync(MultiFixture.Sample().Build(), "split.csv", new ExportOptions { SplitFiles = true }, exporter);
        Assert.True(result.Success, result.Detail);
        Assert.Equal(["split_1.csv", "split_2.csv", "split_3.csv"], result.Files.Select(Path.GetFileName));
        Assert.All(result.Files, f => Assert.StartsWith("horodatage;", Lines(f)[0]));
        Assert.Equal([200, 200, 183], result.Files.Select(f => Lines(f).Length - 1));
        Assert.Equal(3, exporter.Estimate(MultiFixture.Sample().Build(), new ExportOptions { FileFormat = ExportFileFormat.Csv, SplitFiles = true })
            .TotalRows - 583);

        var single = await CsvAsync(MultiFixture.Sample().Build(), "whole.csv", new ExportOptions(), exporter);
        Assert.Equal(584, Lines(Assert.Single(single.Files)).Length);
    }

    [Fact]
    public async Task Csv_without_host_has_no_poste_rows()
    {
        var result = await CsvAsync(MultiFixture.Sample().Build(), "nohost.csv", new ExportOptions { IncludeHost = false });
        var lines = Lines(Assert.Single(result.Files));
        Assert.DoesNotContain(lines, l => l.EndsWith(";poste", StringComparison.Ordinal));
        Assert.Equal(583, lines.Length);
    }

    // ------------------------------------------------------------------ Instantané

    [Fact]
    public async Task Capture_is_a_coherent_snapshot_of_lanes_markers_and_host()
    {
        var session = new FakeMultiSession(new MultiTargetOptions("8.8.8.8"), StartError.None);
        Assert.Null(MultiExporter().Capture(session));
        await session.StartAsync();
        var host = new FakeHost();
        session.HostMonitor = host;
        session.Rounds(5);
        session.AddFake("c1", LaneRole.Custom, "10.0.0.50", "10.0.0.50", firstRound: 5);
        session.Mark(MarkerKind.Paused);
        session.Round(new Dictionary<string, (ProbeStatus, ushort)> { ["dst"] = (ProbeStatus.Timeout, 0) });
        host.Events.Add(new HostEvent(session.Info!.StartedAt.AddSeconds(1), HostEventKind.LinkDown, "{ETH}"));

        var source = MultiExporter(time: new FakeTimeProvider(DateTimeOffset.Now)).Capture(session)!;
        Assert.Equal(6, source.Rounds);
        Assert.Equal(5, source.LaneResults.Count);
        Assert.Equal(["gw", "op", "net", "c1", "dst"], source.Snapshot.Lanes.Select(l => l.Lane.Id));
        Assert.Single(source.Markers);
        Assert.Equal(SessionState.Running, source.State);
        Assert.Same(session.Options, source.Options);
        Assert.NotNull(source.Host);
        Assert.Single(source.Host!.Events);
        Assert.NotNull(source.Host.Correlation);
        Assert.True(source.CapturedOffsetMs >= 6 * 200 - 200);

        // Le diagnostic continue : l'instantané reste borné à ses 6 tours.
        session.Rounds(10);
        var csv = MultiExporter().Estimate(source, new ExportOptions { FileFormat = ExportFileFormat.Csv });
        Assert.Equal(4 * 6 + 1 + 1, csv.DataRows);   // 4 couloirs × 6 tours, c1 au tour 5, pause
    }

    [Fact]
    public async Task Capture_with_host_disabled_gives_the_off_snapshot()
    {
        var session = new FakeMultiSession(new MultiTargetOptions("8.8.8.8") { Host = new HostOptions { Enabled = false } }, StartError.None);
        await session.StartAsync();
        session.Rounds(2);
        Assert.Same(HostExportSnapshot.Off, MultiExporter().Capture(session)!.Host);
    }

    [Fact]
    public async Task Capture_never_throws()
    {
        var session = new FakeMultiSession(new MultiTargetOptions("8.8.8.8"), StartError.None) { ThrowOnSnapshot = true };
        await session.StartAsync();
        Assert.Null(MultiExporter().Capture(session));
    }

    [Fact]
    public async Task Captured_session_exports_to_excel_and_csv()
    {
        var session = new FakeMultiSession(new MultiTargetOptions("8.8.8.8"), StartError.None);
        await session.StartAsync();
        session.Rounds(70);
        session.Verdict = new LocalizationVerdict(LocalizationZone.None, null, 0, false);
        var source = MultiExporter().Capture(session)!;
        using (var reader = new XlsxTestReader(await ExportAsync(source, new ExportOptions { IncludeRawData = true })))
        {
            Assert.Equal(["Récap", "Couloirs", "Données"], reader.Sheets().Select(s => s.Name));   // pas de relevé : pas d'onglet « Poste »
            var lanes = new SheetView(reader, "Couloirs");
            Assert.Equal("tours 60 à 69", lanes.Text("B", lanes.Row("tours 60 à 69", "B")));
        }

        var csv = await CsvAsync(source, "captured.csv");
        Assert.Equal(1 + 70 * 4, Lines(Assert.Single(csv.Files)).Length);
    }

    [Fact]
    public void Chain_marks_unresolved_lanes_and_works_without_source()
    {
        var f = MultiFixture.Sample();
        f.Lanes[1] = f.Lanes[1] with { Address = null };
        var chain = MultiReportText.Chain(new MultiSnapshot(10, f.Lanes, LocalizationVerdict.Pending), null);
        Assert.StartsWith("Ce poste → Passerelle · DNS 0 % → 10.0.0.50 non résolue → Opérateur 7,5 %", chain);
        Assert.DoesNotContain("[", chain);
    }
}

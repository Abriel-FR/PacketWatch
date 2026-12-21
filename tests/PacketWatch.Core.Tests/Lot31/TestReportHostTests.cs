using System.Net;
using System.Text;
using PacketWatch.Core.Export;
using PacketWatch.Core.Export.Xlsx;
using PacketWatch.Core.Host;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;
using PacketWatch.Core.Tests.Export.Xlsx;
using Xunit;
using static PacketWatch.Core.Tests.Lot31.Lot31Fixtures;

namespace PacketWatch.Core.Tests.Lot31;

/// <summary>Lot 31 : rapport Excel d'un test (récap étendu, onglet « Poste »), colonne <c>origine</c> du CSV et des « Données ».</summary>
public sealed class TestReportHostTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pw-lot31-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private async Task<string> ExportAsync(ExportSource source, ExportOptions? options = null)
    {
        var path = Path.Combine(_dir, $"r-{Guid.NewGuid():N}.xlsx");
        var result = await TestExporter().ExportAsync(source, options ?? new ExportOptions(), path, null, CancellationToken.None);
        Assert.True(result.Success, result.Detail);
        return path;
    }

    private async Task<string[]> CsvAsync(ExportSource source, ExportOptions? options = null)
    {
        var path = Path.Combine(_dir, $"c-{Guid.NewGuid():N}.csv");
        var result = await Csv().ExportAsync(source, (options ?? new ExportOptions()) with { FileFormat = ExportFileFormat.Csv, IncludeSummary = false },
            path, null, null, CancellationToken.None);
        Assert.True(result.Success, result.Detail);
        return File.ReadAllText(path, Encoding.UTF8).TrimStart('﻿').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
    }

    // ------------------------------------------------------------------ Récap

    [Fact]
    public async Task Recap_shows_imposed_card_with_name_and_address()
    {
        using var reader = new XlsxTestReader(await ExportAsync(TestFixture.Sample().Build()));
        var s = new SheetView(reader, "Récap");
        Assert.Equal("imposée (Ethernet, 192.168.1.50)", s.Text("B", s.Row("Carte")));
        Assert.True(s.Row("Carte") > s.Row("Interface"));
    }

    [Fact]
    public async Task Recap_shows_automatic_card()
    {
        var f = TestFixture.Sample();
        f.CardUsed = null;
        using var reader = new XlsxTestReader(await ExportAsync(f.Build()));
        var s = new SheetView(reader, "Récap");
        Assert.Equal("automatique (route)", s.Text("B", s.Row("Carte")));
    }

    [Fact]
    public void Card_text_without_route_uses_the_card_address()
    {
        var info = new SessionInfo("x", Target, PacketWatch.Core.Classification.ThresholdProfile.Internet, Start, null) { SourceInterface = Card };
        Assert.Equal("imposée (Ethernet, 192.168.1.50)", XlsxReportExporter.CardText(info));
        var none = info with { SourceInterface = Card with { Addresses = [] } };
        Assert.Equal("imposée (Ethernet)", XlsxReportExporter.CardText(none));
    }

    [Fact]
    public async Task Recap_measures_include_jitter_of_the_period()
    {
        var f = TestFixture.Sample();
        var rtts = Enumerable.Range(0, f.Results.Count).Select(i => f.Results[i]).Where(r => r.IsSuccess).Select(r => (int)r.RttMs).ToList();
        var expected = rtts.Zip(rtts.Skip(1), (a, b) => Math.Abs(b - a)).Average();
        using var reader = new XlsxTestReader(await ExportAsync(f.Build()));
        var s = new SheetView(reader, "Récap");
        var row = s.Row("Gigue (ms)");
        Assert.Equal(row, s.Row("Latence max (ms)") + 1);
        Assert.Equal(expected, s["B", row]!.Number, 6);
        Assert.Equal((int)XlsxStyle.Decimal1, s["B", row]!.Style);
    }

    [Fact]
    public async Task Recap_jitter_is_a_dash_before_two_replies()
    {
        var f = new TestFixture();
        f.Ping(10).Ping(0, ProbeStatus.Timeout);
        using var reader = new XlsxTestReader(await ExportAsync(f.Build()));
        var s = new SheetView(reader, "Récap");
        var row = s.Row("Gigue (ms)");
        Assert.Null(s["B", row]?.Value);
        Assert.Equal(ReportFormat.None, s.Text("M", row));
    }

    [Fact]
    public async Task Recap_events_list_host_events_with_their_origin()
    {
        var f = TestFixture.Sample();
        using var reader = new XlsxTestReader(await ExportAsync(f.Build()));
        var s = new SheetView(reader, "Récap");
        var header = s.Row("Heure");
        var origin = SheetView.ColumnName(XlsxReportExporter.OriginColumn);
        Assert.Equal("Origine", s.Text(origin, header));
        Assert.Equal("Lien coupé (2 s)", s.Text("B", header + 1));   // version complétée
        Assert.Equal("poste", s.Text(origin, header + 1));
        Assert.StartsWith("Coupure · 6 pings perdus consécutifs", s.Text("B", header + 2));
        Assert.Equal("coupure", s.Text(origin, header + 2));
        Assert.Equal("Lien rétabli après 2 s · 1 Gb/s", s.Text("B", header + 3));
        Assert.Equal("poste", s.Text(origin, header + 3));
        Assert.Contains($"B{header}:BN{header}", s.Merges());   // en-tête « Événement » inchangé
    }

    [Fact]
    public async Task Recap_events_origin_is_test_for_markers_and_path_for_path_changes()
    {
        var f = new TestFixture { Host = null };
        for (var i = 0; i < 5; i++) f.Ping(10);
        f.Markers.Add(new SessionMarker(5, f.Next, MarkerKind.NetworkLost));
        f.Markers.Add(new SessionMarker(5, f.Next + 10, MarkerKind.PathChanged,
            PathChange: new PathChange(2, IPAddress.Parse("198.51.100.42"), IPAddress.Parse("198.51.100.77"))));
        f.Ping(10);
        using var reader = new XlsxTestReader(await ExportAsync(f.Build()));
        var s = new SheetView(reader, "Récap");
        var header = s.Row("Heure");
        var origin = SheetView.ColumnName(XlsxReportExporter.OriginColumn);
        Assert.Equal("Réseau perdu", s.Text("B", header + 1));
        Assert.Equal("test", s.Text(origin, header + 1));
        Assert.Equal("chemin", s.Text(origin, header + 2));
    }

    [Fact]
    public async Task Grid_host_markers_are_blue_lines_with_completed_label()
    {
        using var reader = new XlsxTestReader(await ExportAsync(TestFixture.Sample().Build()));
        var s = new SheetView(reader, "Récap");
        var start = s.Row("Début de ligne");
        var row = s.Row("Lien coupé (2 s)", "B", after: start);
        Assert.Equal((int)XlsxStyle.HostLabel, s["B", row]!.Style);
        Assert.Equal((int)XlsxStyle.HostLabel, s["BN", row]!.Style);
        Assert.Contains($"B{row}:BN{row}", s.Merges());
        var up = s.Row("Lien rétabli après 2 s · 1 Gb/s", "B", after: start);
        Assert.Equal((int)XlsxStyle.HostLabel, s["B", up]!.Style);

        var legend = s.Row("Légende");
        Assert.Equal("événement du poste", s.Text("C", legend + 1));
        Assert.Equal((int)XlsxStyle.HostLabel, s["B", legend + 1]!.Style);
        Assert.Equal(start, legend + 2);
    }

    [Fact]
    public async Task Grid_without_host_events_has_no_host_legend()
    {
        var f = new TestFixture { Host = null };
        for (var i = 0; i < 10; i++) f.Ping(10);
        using var reader = new XlsxTestReader(await ExportAsync(f.Build()));
        var s = new SheetView(reader, "Récap");
        Assert.False(s.Contains("événement du poste"));
        Assert.Equal(s.Row("Légende") + 1, s.Row("Début de ligne"));
    }

    [Fact]
    public async Task Indicator_explains_with_the_probable_cause()
    {
        using var reader = new XlsxTestReader(await ExportAsync(TestFixture.Sample().Build()));
        var s = new SheetView(reader, "Récap");
        Assert.EndsWith("cause probable : lien réseau", s.Text("B", s.Row("Explication")));
        var cause = s.Row("Cause (poste)");
        Assert.Equal("Cause probable : lien réseau", s.Text("B", cause));
        Assert.Equal((int)XlsxStyle.BadText, s["B", cause]!.Style);
        Assert.Equal("• 1 série de pertes, précédée d'un événement du poste (5 s)", s.Text("B", cause + 1));
        Assert.True(cause < s.Row("Règles"));
    }

    [Fact]
    public async Task Indicator_without_cause_is_unchanged()
    {
        var f = TestFixture.Sample();
        f.Host = f.Host! with { Correlation = HostCorrelation.Empty };
        using var reader = new XlsxTestReader(await ExportAsync(f.Build()));
        var s = new SheetView(reader, "Récap");
        Assert.DoesNotContain("cause probable", s.Text("B", s.Row("Explication")));
        Assert.False(s.Contains("Cause probable : "));
    }

    [Fact]
    public async Task Machine_name_of_the_source_overrides_the_exporter()
    {
        var f = TestFixture.Sample();
        f.MachineName = "PC-ATELIER";
        using var reader = new XlsxTestReader(await ExportAsync(f.Build()));
        var s = new SheetView(reader, "Récap");
        Assert.EndsWith("· poste PC-ATELIER", s.Text("A", 2));
        Assert.Equal("PC-ATELIER", s.Text("B", s.Row("Poste")));
    }

    [Fact]
    public void Host_label_style_is_the_last_style_with_the_blue_fill()
    {
        Assert.Equal(XlsxStyle.HostLabel, Enum.GetValues<XlsxStyle>()[^1]);
        Assert.Equal("58A6FF", XlsxColors.Host);
        using var ms = new MemoryStream();
        using (var w = new XlsxWriter(ms, leaveOpen: true))
        {
            w.AddSheet("A").BeginRow().Blank(XlsxStyle.HostLabel);
            w.Complete();
        }

        using var reader = new XlsxTestReader(ms.ToArray());
        Assert.Contains("FF58A6FF", reader.RawPart("xl/styles.xml"));
    }

    // ------------------------------------------------------------------ Onglet « Poste »

    [Fact]
    public async Task Host_sheet_comes_after_nearby_and_before_data()
    {
        using (var reader = new XlsxTestReader(await ExportAsync(TestFixture.Sample().Build())))
        {
            Assert.Equal(["Récap", "Chemin réseau", "Réseaux à proximité", "Poste"], reader.Sheets().Select(s => s.Name));
        }

        using (var reader = new XlsxTestReader(await ExportAsync(TestFixture.Sample().Build(), new ExportOptions { IncludeRawData = true })))
        {
            Assert.Equal(["Récap", "Chemin réseau", "Réseaux à proximité", "Poste", "Données"], reader.Sheets().Select(s => s.Name));
        }
    }

    [Fact]
    public async Task Host_sheet_shows_state_at_start_and_at_export()
    {
        using var reader = new XlsxTestReader(await ExportAsync(TestFixture.Sample().Build()));
        var s = new SheetView(reader, ExportNames.HostSheet);
        var header = s.Row("État de la carte") + 1;
        Assert.Equal("Au début", s.Text("B", header));
        Assert.Equal("À l'export", s.Text("C", header));
        Assert.Equal("Ethernet · Ethernet", s.Text("B", s.Row("Carte")));
        Assert.Equal("établi · 1 Gb/s", s.Text("B", s.Row("Lien")));
        Assert.Equal("établi · 1 Gb/s", s.Text("C", s.Row("Lien")));
        Assert.Equal("192.168.1.50", s.Text("B", s.Row("Adresses")));
        Assert.Equal("192.168.1.254 · MAC 68:A3:78:11:22:33 (Freebox SAS)", s.Text("B", s.Row("Passerelle")));
        Assert.Equal("192.168.1.254", s.Text("C", s.Row("DNS")));
        Assert.Equal("serveur 192.168.1.254", s.Text("B", s.Row("DHCP")));
        Assert.Equal("non", s.Text("B", s.Row("VPN")));
        Assert.Equal("— (carte non Wi-Fi)", s.Text("C", s.Row("Wi-Fi")));
        Assert.Equal(Clock(0), s.Text("B", s.Row("Relevé à")));
    }

    [Fact]
    public async Task Host_sheet_marks_a_link_down_and_an_unknown_start()
    {
        var f = TestFixture.Sample();
        f.Host = f.Host! with { AtStart = null, AtExport = Snapshot(f.Next, AdapterCounters.Unavailable, up: false) };
        using var reader = new XlsxTestReader(await ExportAsync(f.Build()));
        var s = new SheetView(reader, ExportNames.HostSheet);
        var link = s.Row("Lien");
        Assert.Equal("inconnu", s.Text("B", link));
        Assert.Equal("coupé", s.Text("C", link));
        Assert.Equal((int)XlsxStyle.BadText, s["C", link]!.Style);
        Assert.Equal(ReportFormat.None, s.Text("C", s.Row("Adresses")));
        Assert.True(s.Contains("État au début inconnu"));
    }

    [Fact]
    public async Task Host_sheet_describes_the_wifi_connection()
    {
        var f = TestFixture.Sample();
        var wifi = new HostWifiState("Maison", "F4:CA:E5:11:22:33", -62, 36);
        f.Host = f.Host! with { AtExport = Snapshot(f.Next, AdapterCounters.Unavailable, kind: InterfaceKind.WiFi, wifi: wifi) };
        using var reader = new XlsxTestReader(await ExportAsync(f.Build()));
        var s = new SheetView(reader, ExportNames.HostSheet);
        Assert.Equal("Maison (F4:CA:E5:11:22:33) · −62 dBm · canal 36", s.Text("C", s.Row("Wi-Fi")));
    }

    [Fact]
    public async Task Host_sheet_counters_show_start_end_and_gap_with_absent_counter_hidden()
    {
        using var reader = new XlsxTestReader(await ExportAsync(TestFixture.Sample().Build()));
        var s = new SheetView(reader, ExportNames.HostSheet);
        var header = s.Row("Compteur");
        Assert.Equal(XlsxReportExporter.CounterColumns, s.RowCells(header).Select(c => c.Value));
        var rx = s.Row("Reçus en erreur");
        Assert.Equal([10.0, 15.0, 5.0], new[] { "B", "C", "D" }.Select(c => s[c, rx]!.Number));
        Assert.Equal((int)XlsxStyle.BadText, s["D", rx]!.Style);
        var discarded = s.Row("Reçus rejetés");
        Assert.Equal(0, s["D", discarded]!.Number);
        Assert.Equal((int)XlsxStyle.Integer, s["D", discarded]!.Style);
        Assert.Equal(2, s["D", s.Row("Envoyés en erreur")]!.Number);
        Assert.False(s.Contains("Envoyés rejetés"));
    }

    [Fact]
    public async Task Host_sheet_without_readable_counters_says_so()
    {
        var f = TestFixture.Sample();
        f.Host = f.Host! with
        {
            AtStart = Snapshot(0, AdapterCounters.Unavailable),
            AtExport = Snapshot(f.Next, AdapterCounters.Unavailable),
        };
        using var reader = new XlsxTestReader(await ExportAsync(f.Build()));
        var s = new SheetView(reader, ExportNames.HostSheet);
        Assert.True(s.Contains("Compteurs non disponibles sur cette carte."));
        Assert.False(s.Contains("Reçus en erreur"));
    }

    [Fact]
    public async Task Host_sheet_counter_missing_at_start_has_no_gap()
    {
        var f = TestFixture.Sample();
        f.Host = f.Host! with { AtStart = Snapshot(0, new AdapterCounters(null, 0, 3, null)) };
        using var reader = new XlsxTestReader(await ExportAsync(f.Build()));
        var s = new SheetView(reader, ExportNames.HostSheet);
        var rx = s.Row("Reçus en erreur");
        Assert.Equal(ReportFormat.None, s.Text("B", rx));
        Assert.Equal(15, s["C", rx]!.Number);
        Assert.Equal(ReportFormat.None, s.Text("D", rx));
    }

    [Fact]
    public async Task Host_sheet_lists_events_with_category_completed_label_and_impact()
    {
        var f = TestFixture.Sample();
        using var reader = new XlsxTestReader(await ExportAsync(f.Build()));
        var s = new SheetView(reader, ExportNames.HostSheet);
        var header = s.Row("Heure");
        Assert.Equal(XlsxReportExporter.HostEventColumns, s.RowCells(header).Select(c => c.Value));

        Assert.Equal("adresse / DHCP", s.Text("B", header + 1));
        Assert.StartsWith("DNS changés", s.Text("C", header + 1));
        Assert.Equal("— (avant le test)", s.Text("D", header + 1));

        Assert.Equal("lien réseau", s.Text("B", header + 2));
        Assert.Equal("Lien coupé (2 s)", s.Text("C", header + 2));
        Assert.Equal("6 pertes dans les 5 s", s.Text("D", header + 2));
        Assert.Equal((int)XlsxStyle.BadText, s["D", header + 2]!.Style);
        Assert.Equal(Local(50 * Interval), SheetView.Serial(s.Text("A", header + 2)!), TimeSpan.FromMilliseconds(1));
        Assert.Equal((int)XlsxStyle.Time, s["A", header + 2]!.Style);

        Assert.Equal("aucune perte dans les 5 s", s.Text("D", header + 3));
        Assert.Equal("3 · pertes du test dans les 5 s qui suivent", s.Text("B", s.Row("Événements du poste")));
    }

    [Fact]
    public async Task Host_sheet_without_events_says_so()
    {
        var f = TestFixture.Sample();
        f.Host = f.Host! with { Events = [], Correlation = HostCorrelation.Empty };
        using var reader = new XlsxTestReader(await ExportAsync(f.Build()));
        var s = new SheetView(reader, ExportNames.HostSheet);
        Assert.True(s.Contains("Aucun événement du poste pendant le test."));
        Assert.Equal("Aucune série de pertes.", s.Text("B", s.Row("Bilan")));
    }

    [Fact]
    public async Task Host_sheet_writes_the_correlation_and_probable_cause()
    {
        var f = TestFixture.Sample();
        using var reader = new XlsxTestReader(await ExportAsync(f.Build()));
        var s = new SheetView(reader, ExportNames.HostSheet);
        Assert.Equal(1, s["B", s.Row("Séries de pertes")]!.Number);
        var linked = s.Row("Liées au poste");
        Assert.Equal(1, s["B", linked]!.Number);
        Assert.Equal("100,00 %", s.Text("C", linked));
        Assert.Equal("1 série de pertes, précédée d'un événement du poste (5 s)", s.Text("B", s.Row("Bilan")));
        Assert.Equal("Cause probable : lien réseau", s.Text("B", s.Row("Cause probable")));
        var series = s.Row("Début de la série");
        Assert.Equal(Local(50 * Interval), SheetView.Serial(s.Text("A", series + 1)!));
        Assert.Equal(6, s["B", series + 1]!.Number);
        Assert.StartsWith("Lien coupé (2 s) (lien réseau, ", s.Text("C", series + 1));
    }

    [Fact]
    public async Task Host_sheet_without_cause_explains_the_rule()
    {
        var f = TestFixture.Sample();
        f.Host = f.Host! with { Correlation = f.Host.Correlation! with { ProbableCause = null } };
        using var reader = new XlsxTestReader(await ExportAsync(f.Build()));
        var s = new SheetView(reader, ExportNames.HostSheet);
        var row = s.Row("Cause probable");
        Assert.Equal("aucune (au moins 2 séries, dont 50 % liées)", s.Text("B", row));
        Assert.Equal((int)XlsxStyle.Muted, s["B", row]!.Style);
    }

    [Fact]
    public async Task Host_sheet_without_correlation_says_not_computed()
    {
        var f = TestFixture.Sample();
        f.Host = f.Host! with { Correlation = null };
        using var reader = new XlsxTestReader(await ExportAsync(f.Build()));
        var s = new SheetView(reader, ExportNames.HostSheet);
        Assert.True(s.Contains("Corrélation non calculée."));
        Assert.Equal(ReportFormat.None, s.Text("D", s.Row("Heure") + 2));   // pas d'impact sans corrélation
    }

    [Fact]
    public async Task No_host_writes_the_disabled_text_in_clear()
    {
        var f = TestFixture.Sample();
        f.Host = HostExportSnapshot.Off;
        f.Markers.Clear();
        using var reader = new XlsxTestReader(await ExportAsync(f.Build()));
        var s = new SheetView(reader, ExportNames.HostSheet);
        Assert.Equal(XlsxReportExporter.HostDisabledText, s.Text("A", s.Row("Relevé du poste désactivé (--no-host)")));
        Assert.Equal("Relevé du poste désactivé (--no-host)", XlsxReportExporter.HostDisabledText);
        Assert.False(s.Contains("État de la carte"));
        Assert.False(s.Contains("Compteur"));
    }

    [Fact]
    public async Task Include_host_false_removes_the_sheet_and_every_host_line()
    {
        var options = new ExportOptions { IncludeHost = false, IncludeRawData = true };
        using (var reader = new XlsxTestReader(await ExportAsync(TestFixture.Sample().Build(), options)))
        {
            Assert.DoesNotContain(reader.Sheets(), s => s.Name == ExportNames.HostSheet);
            var recap = new SheetView(reader, "Récap");
            Assert.False(recap.Contains("Lien coupé"));
            Assert.False(recap.Contains("Cause probable"));
            Assert.False(recap.Contains("événement du poste"));
            var data = new SheetView(reader, "Données");
            Assert.False(data.Contains("poste"));
        }

        var lines = await CsvAsync(TestFixture.Sample().Build(), options);
        Assert.DoesNotContain(lines, l => l.EndsWith(";poste", StringComparison.Ordinal));
        Assert.Equal(112 + 1, lines.Length);
    }

    [Fact]
    public async Task Source_without_host_snapshot_has_no_host_sheet()
    {
        var f = TestFixture.Sample();
        f.Host = null;
        using var reader = new XlsxTestReader(await ExportAsync(f.Build()));
        Assert.DoesNotContain(reader.Sheets(), s => s.Name == ExportNames.HostSheet);
        var recap = new SheetView(reader, "Récap");
        Assert.Equal("Lien coupé", recap.Text("B", recap.Row("Heure") + 1));   // version levée, faute de relevé
    }

    [Fact]
    public void Estimate_counts_the_host_sheet()
    {
        var exporter = TestExporter();
        var with = exporter.Estimate(TestFixture.Sample().Build(), new ExportOptions());
        var without = exporter.Estimate(TestFixture.Sample().Build(), new ExportOptions { IncludeHost = false });
        Assert.True(with.TotalRows > without.TotalRows);
        Assert.True(with.EstimatedBytes > without.EstimatedBytes);
        Assert.Equal(4, XlsxReportExporter.HostSheetRows(HostExportSnapshot.Off));
        Assert.Equal(0, XlsxReportExporter.HostSheetRows(null));
    }

    // ------------------------------------------------------------------ CSV et « Données »

    [Fact]
    public async Task Csv_keeps_v2_columns_and_adds_origin_last()
    {
        var lines = await CsvAsync(TestFixture.Sample().Build());
        var header = lines[0].Split(';');
        Assert.Equal(["horodatage", "decalage_ms", "type", "saut", "ip", "nom", "sequence", "statut", "rtt_ms", "categorie", "profil", "evenement"],
            header[..12]);
        Assert.Equal(ExportNames.OriginColumn, header[^1]);
        Assert.Equal(13, header.Length);
        Assert.All(lines.Skip(1), l => Assert.Equal(13, l.Split(';').Length));
    }

    [Fact]
    public async Task Csv_writes_host_event_rows_with_completed_label_and_poste_origin()
    {
        var f = TestFixture.Sample();
        var lines = await CsvAsync(f.Build());
        var down = lines.Single(l => l.Contains(";evenement;", StringComparison.Ordinal) && l.Contains("Lien coupé", StringComparison.Ordinal));
        Assert.EndsWith(";Lien coupé (2 s);poste", down);
        Assert.StartsWith($"{Local(50 * Interval):dd/MM/yyyy HH:mm:ss,fff};{50 * Interval};evenement;", down);
        Assert.Equal(2, lines.Count(l => l.EndsWith(";poste", StringComparison.Ordinal)));
        Assert.Equal(112, lines.Count(l => l.EndsWith(";test", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Csv_marks_test_markers_with_test_origin()
    {
        var f = new TestFixture { Host = null };
        f.Ping(10);
        f.Markers.Add(new SessionMarker(1, f.Next, MarkerKind.Paused));
        f.Markers.Add(new SessionMarker(1, f.Next + 1000, MarkerKind.Resumed));
        f.Ping(10);
        var lines = await CsvAsync(f.Build());
        Assert.EndsWith(";Pause;test", lines[2]);
        Assert.Contains(lines, l => l.EndsWith(";evenement;;;;;;;;;Reprise;test", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Csv_split_at_the_excel_limit_is_kept_with_the_new_column()
    {
        var path = Path.Combine(_dir, "split.csv");
        var options = new ExportOptions { FileFormat = ExportFileFormat.Csv, IncludeSummary = false, SplitFiles = true };
        var csv = Csv(maxRowsPerFile: 50);
        var estimate = csv.Estimate(TestFixture.Sample().Build(), options);
        Assert.Equal(114, estimate.TotalRows);
        Assert.Equal(3, estimate.FileCount);
        var result = await csv.ExportAsync(TestFixture.Sample().Build(), options, path, null, null, CancellationToken.None);
        Assert.True(result.Success, result.Detail);
        Assert.Equal(3, result.Files.Count);
        Assert.All(result.Files, file => Assert.EndsWith(";evenement;origine", File.ReadLines(file).First()));
        Assert.Equal(114, result.Files.Sum(file => File.ReadLines(file).Count() - 1));
    }

    [Fact]
    public async Task Data_sheet_has_the_origin_column_and_host_rows()
    {
        using var reader = new XlsxTestReader(await ExportAsync(TestFixture.Sample().Build(), new ExportOptions { IncludeRawData = true }));
        var s = new SheetView(reader, "Données");
        Assert.Equal(ExportNames.OriginColumn, s.Text("M", 1));
        Assert.Equal("evenement", s.Text("L", 1));
        var down = s.Row("Lien coupé (2 s)", "L");
        Assert.Equal("poste", s.Text("M", down));
        Assert.Equal("test", s.Text("M", 2));
    }

    // ------------------------------------------------------------------ Instantané d'un test

    [Fact]
    public void Capture_joins_the_host_snapshot_with_initial_state_and_correlation()
    {
        var f = TestFixture.Sample();
        var host = new InitialHost
        {
            Initial = Snapshot(0, new AdapterCounters(1, 0, 0, 0)),
            Current = Snapshot(f.Next, new AdapterCounters(4, 0, 0, 0)),
            Events = [f.DnsBefore, f.LinkDown, f.LinkUp],
        };
        var session = new HostSession(f, host, new SessionOptions("dns.google"));
        var source = Csv().Capture(session)!;
        Assert.NotNull(source.Host);
        Assert.Same(host.Initial, source.Host!.AtStart);
        Assert.Same(host.Current, source.Host.AtExport);
        Assert.Equal([f.LinkDown, f.LinkUp], source.Host.Events);   // depuis le démarrage
        var c = source.Host.Correlation!;
        Assert.Single(c.Series);
        Assert.True(c.Series[0].IsLinked);
        Assert.Equal(HostEventCategory.Link, c.Series[0].Cause!.Category);
        Assert.Null(c.ProbableCause);   // une seule série : pas de cause probable (≥ 2 séries)
    }

    [Fact]
    public void Capture_with_no_host_option_gives_the_disabled_snapshot()
    {
        var f = TestFixture.Sample();
        var session = new HostSession(f, null, new SessionOptions("dns.google") { Host = new HostOptions { Enabled = false } });
        Assert.Same(HostExportSnapshot.Off, Csv().Capture(session)!.Host);
        var none = new HostSession(f, null, new SessionOptions("dns.google"));
        Assert.Null(Csv().Capture(none)!.Host);
    }

    [Fact]
    public void Host_monitor_keeps_the_first_snapshot_of_the_followed_card()
    {
        var registry = new SingleRegistry();
        var monitor = new HostMonitor(registry, new HostOptions(), _ => "{ETH-1}", TimeProvider.System, Card);
        Assert.Null(monitor.Initial);
        registry.Lease.Current = Snapshot(0, new AdapterCounters(1, 1, 1, 1));
        monitor.Start(Route);
        var first = monitor.Initial;
        Assert.NotNull(first);
        registry.Lease.Current = Snapshot(5000, new AdapterCounters(9, 9, 9, 9));
        Assert.Same(first, monitor.Initial);
        Assert.Equal(9, monitor.Current!.Counters.ReceivedErrors);
        monitor.Dispose();
    }

    private sealed class InitialHost : IHostMonitor, IHostInitialSnapshot
    {
        public string InterfaceId => "{ETH-1}";
        public HostSnapshot? Initial { get; init; }
        public HostSnapshot? Current { get; init; }
        public IReadOnlyList<HostEvent> Events { get; init; } = [];
        public IReadOnlyList<HostEvent> GetEvents(DateTimeOffset since) => [.. Events.Where(e => e.Timestamp >= since)];
        public event EventHandler<HostEventArgs>? EventRaised { add { } remove { } }
        public void Dispose() { }
    }

    private sealed class SingleRegistry : IHostMonitorRegistry
    {
        public LeaseMonitor Lease { get; } = new();
        public IHostMonitor Acquire(string interfaceId, HostOptions options) => Lease;
    }

    private sealed class LeaseMonitor : IHostMonitor
    {
        public string InterfaceId => "{ETH-1}";
        public HostSnapshot? Current { get; set; }
        public IReadOnlyList<HostEvent> GetEvents(DateTimeOffset since) => [];
        public event EventHandler<HostEventArgs>? EventRaised { add { } remove { } }
        public void Dispose() { }
    }

    private sealed class HostSession(TestFixture f, IHostMonitor? host, SessionOptions options) : IMonitoringSession
    {
        private readonly SessionInfo _info = new("dns.google", Target, PacketWatch.Core.Classification.ThresholdProfile.Internet, Start, Route);
        public SessionOptions Options => options;
        public SessionState State => SessionState.Stopped;
        public SessionInfo? Info => _info;
        public IResultStore Results => f.Results;
        public IReadOnlyList<SessionMarker> GetMarkers() => f.Markers.ToArray();
        public StatisticsSnapshot Statistics => StatisticsSnapshot.Empty;
        public StabilityState Stability => StabilityState.MajorInstability;
        public IPathTracker? Path => null;
        public IHostMonitor? Host => host;
        public bool IsSaved => false;
        public void MarkSaved() { }
        public event EventHandler<ProbeResultEventArgs>? ResultAvailable { add { } remove { } }
        public event EventHandler<SessionStateChangedEventArgs>? StateChanged { add { } remove { } }
        public event EventHandler<SessionMarkerEventArgs>? MarkerAdded { add { } remove { } }
        public event EventHandler<SessionErrorEventArgs>? ErrorOccurred { add { } remove { } }
        public Task<StartError> StartAsync(CancellationToken cancellationToken = default) => Task.FromResult(StartError.None);
        public void Pause() { }
        public void Resume() { }
        public Task StopAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

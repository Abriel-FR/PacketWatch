using System.Net;
using System.Text;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Export;
using PacketWatch.Core.Localization;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Tests.Export;

public sealed class CsvExporterTests : IDisposable
{
    private static readonly TimeZoneInfo Paris = TimeZoneInfo.CreateCustomTimeZone("T+2", TimeSpan.FromHours(2), "T+2", "T+2");
    private static readonly DateTimeOffset Start = new(2026, 10, 24, 14, 2, 0, TimeSpan.FromHours(2));
    private static readonly IPAddress Target = IPAddress.Parse("8.8.8.8");
    private const string Header = "horodatage;decalage_ms;type;saut;ip;nom;sequence;statut;rtt_ms;categorie;profil;evenement;origine";

    private readonly string _dir = Directory.CreateTempSubdirectory("pw-export-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    // ------------------------------------------------------------------ Fabrique d'instantanés

    private sealed class Builder
    {
        public string Destination = "8.8.8.8";
        public readonly ResultStore Results = new();
        public readonly List<SessionMarker> Markers = [];
        public readonly Dictionary<int, HopSampleStore> Stores = [];
        public readonly List<PathHop> Hops = [];
        public int Rounds;

        public Builder Ping(int offset, ushort rtt, ProbeStatus status = ProbeStatus.Success)
        {
            var seq = Results.Count;
            Results.Append(new ProbeResult(seq, offset, 0, ProbeStatus.Pending));
            if (status != ProbeStatus.Pending) Results.Complete(new ProbeResult(seq, offset, rtt, status));
            return this;
        }

        public Builder Hop(int number, string? address, string? name = null)
        {
            var responders = address is null
                ? Array.Empty<HopResponder>()
                : [new HopResponder(IPAddress.Parse(address), name, null, 1, 0)];
            var profile = address is null ? ThresholdProfile.Internet : SignalClassifier.Instance.SelectProfile(IPAddress.Parse(address));
            Hops.Add(new PathHop(number, responders, responders.FirstOrDefault(), HopRole.None, profile,
                address is null, false, StatisticsSnapshot.Empty, 0));
            Stores[number] = new HopSampleStore(0);
            return this;
        }

        public Builder Sample(int hop, int round, int offset, ushort rtt, ProbeStatus status, SignalLevel level)
        {
            Stores[hop].Append(new HopSample(round, offset, rtt, status, level,
                status == ProbeStatus.Success ? (byte)0 : HopSample.NoResponder));
            Rounds = Math.Max(Rounds, round + 1);
            return this;
        }

        public ExportSource Build(bool withPath = true)
        {
            var info = new SessionInfo(Destination, Target, ThresholdProfile.Internet, Start,
                new RouteInfo(IPAddress.Parse("192.168.1.25"), "Wi-Fi", null, InterfaceKind.WiFi));
            var path = withPath
                ? new PathSnapshot(PathState.Tracking, Target, Hops.ToArray(), Rounds, true, 0, 0, [])
                : null;
            var stores = withPath ? Stores.ToDictionary(p => p.Key, p => (IHopSampleStore)p.Value) : [];
            var end = Results.Count > 0 ? Results[Results.Count - 1].OffsetMs + 200 : 0;
            return new ExportSource(info, Results, Results.Count, Markers.ToArray(), path, stores,
                withPath ? Rounds : 0, end, StatisticsSnapshot.Empty);
        }
    }

    private static CsvExporter Exporter(int maxRowsPerFile = CsvExporter.MaxDataRowsPerFile) =>
        new(Paris, SignalClassifier.Instance, TimeProvider.System, maxRowsPerFile);

    private static Builder Sample()
    {
        var b = new Builder();
        b.Ping(0, 13).Ping(200, 14).Ping(400, 0, ProbeStatus.Timeout);
        b.Hop(1, "192.168.1.254", "box.lan").Hop(2, null).Hop(3, "8.8.8.8", "dns.google");
        b.Sample(1, 0, 4, 3, ProbeStatus.Success, SignalLevel.Good)
         .Sample(2, 0, 4, 0, ProbeStatus.Timeout, SignalLevel.Silent)
         .Sample(3, 0, 4, 12, ProbeStatus.Success, SignalLevel.Good);
        b.Markers.Add(new SessionMarker(1, 200, MarkerKind.PathChanged,
            PathChange: new PathChange(5, IPAddress.Parse("198.51.100.42"), IPAddress.Parse("198.51.100.77"))));
        return b;
    }

    private async Task<(ExportResult Result, string Path)> ExportAsync(ExportSource source, ExportOptions options,
        CsvExporter? exporter = null, string? summary = null, string name = "out.csv")
    {
        var path = Path.Combine(_dir, name);
        var result = await (exporter ?? Exporter()).ExportAsync(source, options, path, summary, null, CancellationToken.None);
        return (result, path);
    }

    private static string[] Lines(string path) =>
        File.ReadAllText(path, Encoding.UTF8).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

    // ------------------------------------------------------------------ Formats

    [Fact]
    public async Task French_format_writes_bom_semicolons_and_comma_milliseconds()
    {
        var (result, path) = await ExportAsync(Sample().Build(), new ExportOptions { IncludeSummary = false });

        Assert.True(result.Success);
        var bytes = File.ReadAllBytes(path);
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        Assert.EndsWith("\r\n", Encoding.UTF8.GetString(bytes));

        var lines = Lines(path);
        Assert.Equal(Header, lines[0].TrimStart('﻿'));
        Assert.Equal("24/10/2026 14:02:00,000;0;ping;;8.8.8.8;dns.google;0;ok;13;bon;Internet;;test", lines[1]);
        Assert.Equal("24/10/2026 14:02:00,004;4;saut;1;192.168.1.254;box.lan;0;ok;3;bon;LAN;;chemin", lines[2]);
        Assert.Equal("24/10/2026 14:02:00,004;4;saut;2;;;0;muet;;;;;chemin", lines[3]);
        Assert.Equal("24/10/2026 14:02:00,004;4;saut;3;8.8.8.8;dns.google;0;ok;12;bon;Internet;;chemin", lines[4]);
        Assert.Equal("24/10/2026 14:02:00,200;200;evenement;5;198.51.100.77;;;;;;;Chemin modifié · saut 5 : 198.51.100.42 → 198.51.100.77;chemin", lines[5]);
        Assert.Equal("24/10/2026 14:02:00,200;200;ping;;8.8.8.8;dns.google;1;ok;14;bon;Internet;;test", lines[6]);
        Assert.Equal("24/10/2026 14:02:00,400;400;ping;;8.8.8.8;dns.google;2;timeout;;perdu;Internet;;test", lines[7]);
        Assert.Equal(8, lines.Length);
        Assert.Equal(7, result.RowsWritten);
    }

    [Fact]
    public async Task English_csv_keeps_columns_and_codes_and_translates_the_events()
    {
        using var _ = Lang.Scope(UiLanguage.English);
        var (_, path) = await ExportAsync(Sample().Build(), new ExportOptions { IncludeSummary = false });

        var lines = Lines(path);
        Assert.Equal(Header, lines[0].TrimStart('﻿'));
        Assert.Equal("24/10/2026 14:02:00,000;0;ping;;8.8.8.8;dns.google;0;ok;13;bon;Internet;;test", lines[1]);
        Assert.Contains("198.51.100.42 → 198.51.100.77;chemin", lines[5], StringComparison.Ordinal);
        Assert.DoesNotContain("Chemin", lines[5], StringComparison.Ordinal);
    }

    [Fact]
    public async Task International_format_uses_commas_iso_dates_and_no_bom()
    {
        var (result, path) = await ExportAsync(Sample().Build(),
            new ExportOptions { Format = CsvFormat.International, IncludeSummary = false });

        Assert.True(result.Success);
        Assert.NotEqual(0xEF, File.ReadAllBytes(path)[0]);
        var lines = Lines(path);
        Assert.Equal(Header.Replace(';', ','), lines[0]);
        Assert.Equal("2026-10-24T14:02:00.000+02:00,0,ping,,8.8.8.8,dns.google,0,ok,13,bon,Internet,,test", lines[1]);
        Assert.Equal("2026-10-24T14:02:00.400+02:00,400,ping,,8.8.8.8,dns.google,2,timeout,,perdu,Internet,,test", lines[^1]);
    }

    [Fact]
    public async Task Hostname_destination_is_written_in_nom_column()
    {
        var b = Sample();
        b.Destination = "dns.google";
        var (_, path) = await ExportAsync(b.Build(), new ExportOptions { IncludeSummary = false, Content = ExportContent.Pings });
        Assert.Equal("24/10/2026 14:02:00,000;0;ping;;8.8.8.8;dns.google;0;ok;13;bon;Internet;;test", Lines(path)[1]);
    }

    [Fact]
    public async Task Ip_destination_takes_reverse_name_of_target_hop()
    {
        var b = Sample();
        b.Markers.Clear();
        var source = b.Build();
        var lines = Exporter().Preview(source, new ExportOptions { Content = ExportContent.Pings }, 1);
        // Le saut 3 (= destination) porte le nom dns.google.
        Assert.Equal("24/10/2026 14:02:00,000;0;ping;;8.8.8.8;dns.google;0;ok;13;bon;Internet;;test", lines[1]);
    }

    [Theory]
    [InlineData(ProbeStatus.Unreachable, "injoignable")]
    [InlineData(ProbeStatus.NetworkUnavailable, "reseau_indisponible")]
    [InlineData(ProbeStatus.Error, "erreur")]
    public void Failure_statuses_are_mapped(ProbeStatus status, string expected)
    {
        var b = new Builder();
        b.Ping(0, 0, status);
        var lines = Exporter().Preview(b.Build(false), new ExportOptions(), 5);
        Assert.Equal($"24/10/2026 14:02:00,000;0;ping;;8.8.8.8;;0;{expected};;perdu;Internet;;test", lines[1]);
    }

    [Fact]
    public void Latency_categories_follow_profile()
    {
        var b = new Builder();
        b.Ping(0, 49).Ping(200, 50).Ping(400, 150);
        var lines = Exporter().Preview(b.Build(false), new ExportOptions(), 5);
        Assert.EndsWith(";bon;Internet;;test", lines[1]);
        Assert.EndsWith(";moyen;Internet;;test", lines[2]);
        Assert.EndsWith(";mauvais;Internet;;test", lines[3]);
    }

    // ------------------------------------------------------------------ Échappement

    [Theory]
    [InlineData("simple", ';', "simple")]
    [InlineData("a;b", ';', "\"a;b\"")]
    [InlineData("a,b", ';', "a,b")]
    [InlineData("a,b", ',', "\"a,b\"")]
    [InlineData("dit \"oui\"", ';', "\"dit \"\"oui\"\"\"")]
    [InlineData("ligne1\nligne2", ';', "\"ligne1\nligne2\"")]
    [InlineData("ligne1\r\nligne2", ',', "\"ligne1\r\nligne2\"")]
    [InlineData("", ';', "")]
    public void Fields_are_escaped_per_rfc4180(string value, char sep, string expected)
    {
        var sb = new StringBuilder();
        CsvRowFormatter.Escape(sb, value, sep);
        Assert.Equal(expected, sb.ToString());
    }

    [Fact]
    public async Task Names_with_separators_and_quotes_are_quoted_in_file()
    {
        var b = new Builder { Destination = "srv;\"prod\"" };
        b.Ping(0, 5);
        var (_, fr) = await ExportAsync(b.Build(false), new ExportOptions { IncludeSummary = false }, name: "fr.csv");
        Assert.Contains(";\"srv;\"\"prod\"\"\";", Lines(fr)[1]);

        var c = new Builder { Destination = "a,b" };
        c.Ping(0, 5);
        var (_, intl) = await ExportAsync(c.Build(false),
            new ExportOptions { IncludeSummary = false, Format = CsvFormat.International }, name: "intl.csv");
        Assert.Contains(",\"a,b\",", Lines(intl)[1]);
    }

    // ------------------------------------------------------------------ Tri, contenu, période

    [Fact]
    public async Task Rows_are_sorted_by_offset_across_streams()
    {
        var b = new Builder();
        for (var i = 0; i < 50; i++) b.Ping(i * 200, 10);
        b.Hop(1, "10.0.0.1").Hop(2, "10.0.0.2");
        for (var r = 0; r < 10; r++)
        {
            b.Sample(1, r, r * 1000 + 3, 1, ProbeStatus.Success, SignalLevel.Good);
            b.Sample(2, r, r * 1000 + 3, 2, ProbeStatus.Success, SignalLevel.Good);
        }

        b.Markers.Add(new SessionMarker(10, 2000, MarkerKind.Paused));
        b.Markers.Add(new SessionMarker(10, 4100, MarkerKind.Resumed));

        var (result, path) = await ExportAsync(b.Build(), new ExportOptions { IncludeSummary = false });
        var offsets = Lines(path).Skip(1).Select(l => int.Parse(l.Split(';')[1])).ToArray();
        Assert.Equal(72, result.RowsWritten);
        Assert.Equal(offsets.Order(), offsets);

        // À égalité : marquage avant le ping, ping avant les sauts, sauts par numéro.
        var at2000 = Lines(path).Where(l => l.Split(';')[1] == "2000").Select(l => l.Split(';')[2]).ToArray();
        Assert.Equal(["evenement", "ping"], at2000);
    }

    [Fact]
    public async Task Pending_pings_and_hop_gaps_are_skipped()
    {
        var b = new Builder();
        b.Ping(0, 5).Ping(200, 0, ProbeStatus.Pending);
        b.Hop(1, "10.0.0.1");
        b.Sample(1, 2, 2000, 1, ProbeStatus.Success, SignalLevel.Good);   // tours 0 et 1 comblés (Pending)
        var source = b.Build();

        var estimate = Exporter().Estimate(source, new ExportOptions());
        Assert.Equal((1, 1), (estimate.PingRows, estimate.HopRows));

        var (result, path) = await ExportAsync(source, new ExportOptions { IncludeSummary = false });
        Assert.Equal(2, result.RowsWritten);
        Assert.Contains(Lines(path), l => l.Contains(";saut;1;10.0.0.1;;2;ok;1;"));
    }

    [Fact]
    public void Hop_rounds_beyond_snapshot_are_not_exported()
    {
        var b = new Builder();
        b.Hop(1, "10.0.0.1");
        b.Sample(1, 0, 0, 1, ProbeStatus.Success, SignalLevel.Good).Sample(1, 1, 1000, 1, ProbeStatus.Success, SignalLevel.Good);
        var source = b.Build() with { PathRounds = 1 };
        Assert.Equal(1, Exporter().Estimate(source, new ExportOptions()).HopRows);
        Assert.Equal(2, Exporter().Preview(source, new ExportOptions(), 10).Count);
    }

    [Fact]
    public void Content_flags_select_row_types()
    {
        var source = Sample().Build();
        var exporter = Exporter();

        var events = exporter.Preview(source, new ExportOptions { Content = ExportContent.Events }, 10);
        Assert.Equal(2, events.Count);
        Assert.Contains(";evenement;", events[1]);

        var path = exporter.Preview(source, new ExportOptions { Content = ExportContent.Path }, 10);
        Assert.Equal(4, path.Count);
        Assert.All(path.Skip(1), l => Assert.Contains(";saut;", l));

        var e = exporter.Estimate(source, new ExportOptions { Content = ExportContent.Pings | ExportContent.Events });
        Assert.Equal((3, 3, 1, 4), (e.PingRows, e.HopRows, e.EventRows, e.TotalRows));
    }

    [Fact]
    public async Task Period_keeps_rows_in_from_inclusive_to_exclusive()
    {
        var b = new Builder();
        for (var i = 0; i < 20; i++) b.Ping(i * 200, 10);
        b.Markers.Add(new SessionMarker(5, 1000, MarkerKind.NetworkLost));
        b.Markers.Add(new SessionMarker(10, 2000, MarkerKind.NetworkRestored));
        var options = new ExportOptions { IncludeSummary = false, FromOffsetMs = 1000, ToOffsetMs = 2000 };

        var estimate = Exporter().Estimate(b.Build(false), options);
        Assert.Equal((5, 1, 6), (estimate.PingRows, estimate.EventRows, estimate.TotalRows));

        var (result, path) = await ExportAsync(b.Build(false), options);
        var offsets = Lines(path).Skip(1).Select(l => int.Parse(l.Split(';')[1])).ToArray();
        Assert.Equal(6, result.RowsWritten);
        Assert.Equal([1000, 1000, 1200, 1400, 1600, 1800], offsets);
    }

    [Fact]
    public void Period_applies_to_hops()
    {
        var b = new Builder();
        b.Hop(1, "10.0.0.1");
        for (var r = 0; r < 10; r++) b.Sample(1, r, r * 1000, 1, ProbeStatus.Success, SignalLevel.Good);
        var lines = Exporter().Preview(b.Build(), new ExportOptions { FromOffsetMs = 2500, ToOffsetMs = 5000 }, 10);
        Assert.Equal(["3000", "4000"], lines.Skip(1).Select(l => l.Split(';')[1]));
    }

    [Fact]
    public async Task Empty_period_is_nothing_to_export_and_writes_no_file()
    {
        var (result, path) = await ExportAsync(Sample().Build(),
            new ExportOptions { FromOffsetMs = 50_000, ToOffsetMs = 60_000 }, summary: "résumé");
        Assert.Equal(ExportError.NothingToExport, result.Error);
        Assert.False(File.Exists(path));
        Assert.Empty(Directory.GetFiles(_dir));
    }

    // ------------------------------------------------------------------ Découpage

    [Fact]
    public async Task Split_writes_numbered_files_each_with_header()
    {
        var b = new Builder();
        for (var i = 0; i < 7; i++) b.Ping(i * 200, 10);
        var exporter = Exporter(maxRowsPerFile: 3);
        var options = new ExportOptions { SplitFiles = true };

        Assert.Equal(3, exporter.Estimate(b.Build(false), options).FileCount);
        var (result, path) = await ExportAsync(b.Build(false), options, exporter, summary: "Résumé\nligne 2");

        Assert.True(result.Success);
        Assert.Equal(7, result.RowsWritten);
        Assert.Equal(["out_1.csv", "out_2.csv", "out_3.csv", "out.txt"], result.Files.Select(Path.GetFileName));
        Assert.False(File.Exists(path));
        Assert.Equal([4, 4, 2], result.Files.Take(3).Select(f => Lines(f).Length));
        Assert.All(result.Files.Take(3), f => Assert.Equal(Header, Lines(f)[0].TrimStart('﻿')));
        Assert.Equal("Résumé\r\nligne 2", File.ReadAllText(result.Files[3]).TrimStart('﻿'));
        Assert.Equal(4, Directory.GetFiles(_dir).Length);   // aucun temporaire
    }

    [Fact]
    public async Task Without_split_a_single_file_is_written_beyond_the_limit()
    {
        var b = new Builder();
        for (var i = 0; i < 7; i++) b.Ping(i * 200, 10);
        var exporter = Exporter(maxRowsPerFile: 3);
        Assert.Equal(1, exporter.Estimate(b.Build(false), new ExportOptions()).FileCount);
        var (result, _) = await ExportAsync(b.Build(false), new ExportOptions { IncludeSummary = false }, exporter);
        Assert.Single(result.Files);
        Assert.Equal(8, Lines(result.Files[0]).Length);
    }

    [Fact]
    public void Excel_limit_is_detected_and_split_count_computed()
    {
        var b = new Builder();
        for (var i = 0; i < ExportOptions.ExcelMaxRows; i++)
        {
            b.Results.Append(new ProbeResult(i, i * 100, 5, ProbeStatus.Success));
        }

        var exporter = new CsvExporter(Paris);
        var single = exporter.Estimate(b.Build(false), new ExportOptions());
        Assert.True(single.ExceedsExcelLimit);
        Assert.Equal(1, single.FileCount);
        Assert.Equal(2, exporter.Estimate(b.Build(false), new ExportOptions { SplitFiles = true }).FileCount);

        var period = exporter.Estimate(b.Build(false), new ExportOptions { ToOffsetMs = (ExportOptions.ExcelMaxRows - 1) * 100 });
        Assert.False(period.ExceedsExcelLimit);
    }

    // ------------------------------------------------------------------ Estimation

    [Theory]
    [InlineData(CsvFormat.FrenchExcel)]
    [InlineData(CsvFormat.International)]
    public async Task Estimate_is_exact_for_small_exports(CsvFormat format)
    {
        var options = new ExportOptions { Format = format, IncludeSummary = false };
        var source = Sample().Build();
        var estimate = Exporter().Estimate(source, options);
        var (result, path) = await ExportAsync(source, options);

        Assert.Equal(result.RowsWritten, estimate.TotalRows);
        Assert.Equal(new FileInfo(path).Length, estimate.EstimatedBytes);
    }

    [Fact]
    public async Task Estimate_is_close_for_large_exports()
    {
        var b = new Builder();
        var rnd = new Random(7);
        for (var i = 0; i < 20_000; i++) b.Ping(i * 200, (ushort)rnd.Next(1, 400), i % 97 == 0 ? ProbeStatus.Timeout : ProbeStatus.Success);
        b.Hop(1, "192.168.1.254", "box.lan").Hop(2, "203.0.113.9", "core-router.example.net");
        for (var r = 0; r < 4000; r++)
        {
            b.Sample(1, r, r * 1000 + 1, (ushort)rnd.Next(1, 9), ProbeStatus.Success, SignalLevel.Good);
            b.Sample(2, r, r * 1000 + 1, (ushort)rnd.Next(5, 1200), ProbeStatus.Success, SignalLevel.Medium);
        }

        var source = b.Build();
        var estimate = Exporter().Estimate(source, new ExportOptions { IncludeSummary = false });
        var (result, path) = await ExportAsync(source, new ExportOptions { IncludeSummary = false });

        Assert.Equal(28_000, result.RowsWritten);
        Assert.Equal(result.RowsWritten, estimate.TotalRows);
        var actual = new FileInfo(path).Length;
        Assert.InRange(estimate.EstimatedBytes, actual * 0.95, actual * 1.05);
    }

    // ------------------------------------------------------------------ Fichiers

    [Fact]
    public async Task Existing_file_is_replaced_and_summary_written()
    {
        var path = Path.Combine(_dir, "out.csv");
        File.WriteAllText(path, "ancien");
        var (result, _) = await ExportAsync(Sample().Build(), new ExportOptions(), summary: "Résumé");

        Assert.True(result.Success);
        Assert.Equal([path, Path.Combine(_dir, "out.txt")], result.Files);
        Assert.StartsWith("﻿" + Header, File.ReadAllText(path, new UTF8Encoding(false)));
        Assert.Equal(2, Directory.GetFiles(_dir).Length);
    }

    [Fact]
    public async Task Summary_is_skipped_when_not_requested_or_missing()
    {
        var (a, _) = await ExportAsync(Sample().Build(), new ExportOptions { IncludeSummary = false }, summary: "x", name: "a.csv");
        var (b, _) = await ExportAsync(Sample().Build(), new ExportOptions(), summary: null, name: "b.csv");
        Assert.Single(a.Files);
        Assert.Single(b.Files);
    }

    [Fact]
    public async Task Cancellation_removes_temporary_files()
    {
        var b = new Builder();
        for (var i = 0; i < 50_000; i++) b.Results.Append(new ProbeResult(i, i * 10, 5, ProbeStatus.Success));
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress(_ => cts.Cancel());

        var result = await Exporter().ExportAsync(b.Build(false), new ExportOptions(), Path.Combine(_dir, "c.csv"), "x", progress, cts.Token);

        Assert.Equal(ExportError.Cancelled, result.Error);
        Assert.Empty(result.Files);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task Missing_directory_is_reported_without_exception()
    {
        var result = await Exporter().ExportAsync(Sample().Build(), new ExportOptions(),
            Path.Combine(_dir, "absent", "x.csv"), null, null, CancellationToken.None);
        Assert.Equal(ExportError.IoError, result.Error);
        Assert.NotNull(result.Detail);
    }

    [Fact]
    public async Task Progress_reports_completion()
    {
        var reports = new List<ExportProgress>();
        var result = await Exporter().ExportAsync(Sample().Build(), new ExportOptions(), Path.Combine(_dir, "p.csv"), null,
            new SyncProgress(reports.Add), CancellationToken.None);
        Assert.True(result.Success);
        Assert.Equal(new ExportProgress(7, 7), reports[^1]);
    }

    private sealed class SyncProgress(Action<ExportProgress> action) : IProgress<ExportProgress>
    {
        public void Report(ExportProgress value) => action(value);
    }

    // ------------------------------------------------------------------ Nom proposé, libellés, instantané

    [Theory]
    [InlineData("8.8.8.8", "PacketWatch_8.8.8.8_20261024-1402.csv")]
    [InlineData("srv-prod-01.domain.local", "PacketWatch_srv-prod-01.domain.local_20261024-1402.csv")]
    [InlineData("fe80::1%12", "PacketWatch_fe80__1_12_20261024-1402.csv")]
    [InlineData("a/b\\c*?\"<>|", "PacketWatch_a_b_c_______20261024-1402.csv")]
    public void Suggested_file_name_replaces_forbidden_characters(string destination, string expected)
    {
        var info = new SessionInfo(destination, Target, ThresholdProfile.Internet, Start, null);
        Assert.Equal(expected, Exporter().SuggestFileName(info));
    }

    [Fact]
    public void Marker_labels_match_grid_texts()
    {
        var route = new RouteInfo(IPAddress.Parse("10.99.0.12"), "WireGuard", null, InterfaceKind.Vpn);
        Assert.Equal("Pause", MarkerLabels.For(new SessionMarker(0, 0, MarkerKind.Paused)));
        Assert.Equal("Reprise", MarkerLabels.For(new SessionMarker(0, 0, MarkerKind.Resumed)));
        Assert.Equal("Réseau perdu", MarkerLabels.For(new SessionMarker(0, 0, MarkerKind.NetworkLost)));
        Assert.Equal("Changement de route · 10.99.0.12 · WireGuard (VPN)",
            MarkerLabels.For(new SessionMarker(0, 0, MarkerKind.RouteChanged, route)));
        Assert.Equal("Réseau rétabli · réseau indisponible", MarkerLabels.For(new SessionMarker(0, 0, MarkerKind.NetworkRestored)));
        Assert.Equal("Chemin modifié · saut 3 : ∅ → 10.0.0.1",
            MarkerLabels.For(new SessionMarker(0, 0, MarkerKind.PathChanged, PathChange: new PathChange(3, null, IPAddress.Parse("10.0.0.1")))));
    }

    [Fact]
    public void Capture_returns_null_before_start_and_freezes_counts()
    {
        var exporter = Exporter();
        Assert.Null(exporter.Capture(new StubSession(null, new ResultStore(), [])));

        var store = new ResultStore();
        store.Append(new ProbeResult(0, 0, 5, ProbeStatus.Success));
        store.Append(new ProbeResult(1, 200, 5, ProbeStatus.Success));
        var info = new SessionInfo("8.8.8.8", Target, ThresholdProfile.Internet, Start, null);
        var source = exporter.Capture(new StubSession(info, store, [new SessionMarker(1, 150, MarkerKind.NetworkLost)]))!;
        store.Append(new ProbeResult(2, 400, 5, ProbeStatus.Success));

        Assert.Equal(2, source.PingCount);
        Assert.Single(source.Markers);
        Assert.Null(source.Path);
        Assert.Empty(source.HopSamples);
        Assert.Equal(400, source.CapturedOffsetMs);   // test arrêté : fin des données
        Assert.Equal(2, exporter.Estimate(source, new ExportOptions()).PingRows);
    }

    private sealed class StubSession(SessionInfo? info, ResultStore store, SessionMarker[] markers) : IMonitoringSession
    {
        public SessionOptions Options { get; } = new("8.8.8.8");
        public SessionState State => info is null ? SessionState.Idle : SessionState.Stopped;
        public SessionInfo? Info => info;
        public IResultStore Results => store;
        public IReadOnlyList<SessionMarker> GetMarkers() => markers;
        public StatisticsSnapshot Statistics => StatisticsSnapshot.Empty;
        public StabilityState Stability => StabilityState.Unknown;
        public IPathTracker? Path => null;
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

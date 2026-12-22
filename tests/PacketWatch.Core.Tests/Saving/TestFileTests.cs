using System.IO.Compression;
using System.Net;
using System.Text;
using PacketWatch.App.ViewModels;
using PacketWatch.Core.Export;
using PacketWatch.Core.Host;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Saving;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;
using PacketWatch.Core.Tests.Lot26;
using PacketWatch.Core.Tests.Lot28;

namespace PacketWatch.Core.Tests.Saving;

/// <summary>Sprint 5 : test enregistré dans un fichier, puis rouvert.</summary>
public sealed class TestFileTests : IDisposable
{
    /// <summary>
    /// Fichier de la version 1, écrit à la main : 6 pings dont 3 perdus, un point, un chemin de 2 sauts dont un muet, un événement
    /// du poste. S'il ne s'ouvre plus, les fichiers des utilisateurs non plus : ne pas l'adapter à un changement du code.
    /// </summary>
    private const string Version1 = """
        {
          "format": "PacketWatch test", "version": 1, "savedAt": "2026-12-22T14:03:00+01:00",
          "options": {
            "destination": "exemple.fr", "probe": { "intervalMs": 500, "timeoutMs": 1000, "packetSize": 32 }, "family": "IPv4Only",
            "sourceInterface": { "id": "{ETH}", "index": 13, "name": "Ethernet", "description": null, "kind": "Ethernet", "addresses": ["192.168.1.50"] }
          },
          "info": {
            "destination": "exemple.fr", "targetAddress": "192.0.2.10",
            "profile": { "kind": "Internet", "displayName": "Internet", "mediumFromMs": 50, "badFromMs": 150 },
            "startedAt": "2026-12-22T14:02:00+01:00",
            "route": { "sourceAddress": "192.168.1.50", "interfaceName": "Ethernet", "interfaceDescription": "Realtek", "kind": "Ethernet" }
          },
          "pings": { "first": 0, "steps": [0, 500, 501, 499, 500, 500], "rtts": [12, 14, 0, 0, 0, 60], "statuses": "112221" },
          "markers": [
            { "beforeSequence": 2, "offsetMs": 900, "kind": "HostEvent", "route": null, "pathChange": null,
              "hostEvent": { "timestamp": "2026-12-22T14:02:00.9+01:00", "kind": "LinkDown", "interfaceId": "{ETH}", "previous": null, "current": null, "duration": "00:00:01.5000000", "count": 1, "counterDelta": null } },
            { "beforeSequence": 5, "offsetMs": 2400, "kind": "PathChanged", "pathChange": { "hop": 1, "previous": "192.168.1.254", "current": "fe80::1%12" } }
          ],
          "points": [
            { "role": "Gateway", "address": "192.168.1.254", "profile": { "kind": "Lan", "displayName": "LAN", "mediumFromMs": 10, "badFromMs": 50 },
              "hop": 1, "samples": { "first": 1, "steps": [500, 501, 499, 500, 500], "rtts": [1, 0, 0, 0, 2], "statuses": "12221" } }
          ],
          "path": {
            "snapshot": {
              "state": "Tracking", "target": "192.0.2.10", "rounds": 3, "destinationReached": true, "stableSinceOffsetMs": 0, "lastDiscoveryOffsetMs": 0,
              "hops": [
                { "number": 1, "responders": [], "current": null, "role": "None", "profile": { "kind": "Internet", "displayName": "Internet", "mediumFromMs": 50, "badFromMs": 150 },
                  "isSilent": true, "isAlternating": false, "recentLossPercent": 0,
                  "statistics": { "sent": 0, "received": 0, "lost": 0, "minRttMs": null, "avgRttMs": null, "maxRttMs": null, "worstLossStreak": 0, "worstLossStreakStartOffsetMs": null } },
                { "number": 2, "responders": [{ "address": "192.0.2.10", "hostName": "exemple.fr", "vendor": null, "replies": 2, "lastRound": 2 }],
                  "current": { "address": "192.0.2.10", "hostName": "exemple.fr", "vendor": null, "replies": 2, "lastRound": 2 }, "role": "Destination",
                  "profile": { "kind": "Internet", "displayName": "Internet", "mediumFromMs": 50, "badFromMs": 150 },
                  "isSilent": false, "isAlternating": false, "recentLossPercent": 33.3,
                  "statistics": { "sent": 3, "received": 2, "lost": 1, "minRttMs": 12, "avgRttMs": 13.5, "maxRttMs": 15, "worstLossStreak": 1, "worstLossStreakStartOffsetMs": 1000, "jitterMs": 3 } }
              ],
              "findings": [{ "kind": "LossFromHop", "hop": 2, "hopLossPercent": 33.3, "destinationLossPercent": 33.3 }], "rediscoveries": 1
            },
            "hops": [
              { "number": 1, "samples": { "first": 0, "steps": [0, 1000, 1000], "rtts": [0, 0, 0], "statuses": "222" }, "levels": "555", "responders": [-1, -1, -1] },
              { "number": 2, "samples": { "first": 0, "steps": [0, 1000, 1000], "rtts": [12, 0, 15], "statuses": "121" }, "levels": "141", "responders": [0, -1, 0] }
            ]
          },
          "host": {
            "interfaceId": "{ETH}",
            "initial": { "capturedAt": "2026-12-22T14:02:00+01:00", "interfaceId": "{ETH}", "interfaceName": "Ethernet", "kind": "Ethernet", "isUp": true, "speedBitsPerSecond": 1000000000,
              "addresses": ["192.168.1.50"], "gateways": ["192.168.1.254"], "dnsServers": [], "dhcpServer": null, "gatewayMac": null, "gatewayVendor": null, "vpnActive": false, "wifi": null,
              "counters": { "receivedErrors": 10, "receivedDiscarded": 0, "sentErrors": null, "sentDiscarded": 0 } },
            "current": { "capturedAt": "2026-12-22T14:02:03+01:00", "interfaceId": "{ETH}", "interfaceName": "Ethernet", "kind": "Ethernet", "isUp": true, "speedBitsPerSecond": 100000000,
              "addresses": ["192.168.1.50"], "gateways": ["192.168.1.254"], "dnsServers": [], "dhcpServer": null, "gatewayMac": null, "gatewayVendor": null, "vpnActive": false, "wifi": null,
              "counters": { "receivedErrors": 17, "receivedDiscarded": 0, "sentErrors": null, "sentDiscarded": 0 } },
            "events": [{ "timestamp": "2026-12-22T14:02:00.9+01:00", "kind": "LinkDown", "interfaceId": "{ETH}", "previous": null, "current": null, "duration": "00:00:01.5000000", "count": 1, "counterDelta": null }]
          }
        }
        """;

    private readonly string _dir = Directory.CreateTempSubdirectory("pw-saving-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string FileWith(string json, string name = "test.pwtest")
    {
        var path = Path.Combine(_dir, name);
        using var gzip = new GZipStream(File.Create(path), CompressionLevel.Fastest);
        gzip.Write(Encoding.UTF8.GetBytes(json));
        return path;
    }

    private static SavedSession Open(string path)
    {
        var reading = TestFile.Read(path);
        Assert.Equal(TestFileError.None, reading.Error);
        return reading.Session!;
    }

    [Fact]
    public void Version_1_file_opens_with_grid_points_path_and_events()
    {
        var s = Open(FileWith(Version1));

        Assert.Equal(SessionState.Stopped, s.State);
        Assert.Equal(new DateTimeOffset(2026, 12, 22, 13, 2, 0, TimeSpan.Zero), s.Info.StartedAt);
        Assert.Equal("Ethernet", s.Options.SourceInterface!.Name);
        Assert.Equal(500, s.Options.Probe.IntervalMs);
        Assert.Equal(6, s.Results.Count);
        Assert.Equal(new ProbeResult(2, 1001, 0, ProbeStatus.Timeout), s.Results[2]);
        Assert.Equal(new ProbeResult(5, 2500, 60, ProbeStatus.Success), s.Results[5]);
        Assert.Equal((6, 3, 3, 3), (s.Statistics.Sent, s.Statistics.Received, s.Statistics.Lost, s.Statistics.WorstLossStreak));
        Assert.Equal(StabilityState.MajorInstability, s.Stability);

        var markers = s.GetMarkers();
        Assert.Equal([MarkerKind.HostEvent, MarkerKind.PathChanged], markers.Select(m => m.Kind));
        Assert.Equal(TimeSpan.FromSeconds(1.5), markers[0].HostEvent!.Duration);
        Assert.Equal(IPAddress.Parse("fe80::1%12"), markers[1].PathChange!.Current);

        var point = Assert.Single(s.Points);
        Assert.Equal((TestPointRole.Gateway, 1, 6, true), (point.Role, point.FirstSequence, point.Results.Count, point.HasReplied));
        Assert.Equal(3, point.Statistics.Lost);

        var path = s.Path!.Snapshot();
        Assert.Equal((PathState.Stopped, 2, 3), (path.State, path.Hops.Count, path.Rounds));
        Assert.Equal("exemple.fr", path.Hops[1].Current!.HostName);
        Assert.Equal((ushort)15, s.Path.GetSamples(2)![2].RttMs);
        Assert.Null(s.Path.GetSamples(3));

        Assert.Equal(HostEventKind.LinkDown, Assert.Single(s.Host!.GetEvents(s.Info.StartedAt)).Kind);
        Assert.Equal(17, s.Host.Current!.Counters.ReceivedErrors);
    }

    /// <summary>Un test rouvert puis réenregistré donne les mêmes exports : rien ne se perd à l'écriture.</summary>
    [Fact]
    public void Writing_keeps_everything_the_exports_show()
    {
        var first = Open(FileWith(Version1));
        var copy = Path.Combine(_dir, "copie.pwtest");
        Assert.True(TestFile.Write(first, copy).Success);
        var second = Open(copy);

        Assert.Equal(Csv(first), Csv(second));
        Assert.Equal(first.Statistics, second.Statistics);
        Assert.Equal(first.Path!.GetSamples(1)![1], second.Path!.GetSamples(1)![1]);
        Assert.Equal(first.Path.Snapshot().Findings, second.Path.Snapshot().Findings);
        Assert.Equal(1, second.Path.Snapshot().Rediscoveries);
        Assert.Equal(first.Points[0].Statistics, second.Points[0].Statistics);
        Assert.Equal(first.Host!.Current!.Counters, second.Host!.Current!.Counters);
        Assert.Equal(10, ((IHostInitialSnapshot)second.Host).Initial!.Counters.ReceivedErrors);
        Assert.Equal(["copie.pwtest", "test.pwtest"], Directory.GetFiles(_dir).Select(Path.GetFileName).Order());   // aucun temporaire

        static IReadOnlyList<string> Csv(SavedSession s)
        {
            var exporter = new CsvExporter(TimeZoneInfo.Utc);
            var lines = exporter.Preview(exporter.Capture(s)!, new ExportOptions { Format = CsvFormat.International }, 100);
            Assert.True(lines.Count > 12, $"{lines.Count} lignes");
            return lines;
        }
    }

    [Fact]
    public async Task Running_test_is_saved_up_to_the_first_ping_in_flight()
    {
        await using var live = new HostPanelTests.HostSession(new SessionOptions("8.8.8.8"), new HostPanelTests.FakeHost(), withPath: false);
        await live.StartAsync();
        live.Add(true, true, false, true);
        live.AddPending();
        live.Add(true);
        live.Mark(new HostEvent(live.Info!.StartedAt.AddSeconds(1), HostEventKind.LinkUp, "{ETH-0013}"));

        var path = Path.Combine(_dir, "direct.pwtest");
        var result = TestFile.Write(live, path);

        Assert.True(result.Success, result.Detail);
        Assert.Equal(4, result.RowsWritten);
        var saved = Open(path);
        Assert.Equal(4, saved.Results.Count);
        Assert.Equal(4, Assert.Single(saved.GetMarkers()).BeforeSequence);
        Assert.Equal(6, live.Results.Count);
        Assert.Equal(SessionState.Running, live.State);
    }

    [Fact]
    public async Task Test_without_any_finished_ping_is_not_saved()
    {
        await using var live = new HostPanelTests.HostSession(new SessionOptions("8.8.8.8"), null, withPath: false);
        await live.StartAsync();
        live.AddPending();
        Assert.Equal(ExportError.NothingToExport, TestFile.Write(live, Path.Combine(_dir, "vide.pwtest")).Error);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public void Unusable_files_are_refused_with_the_reason()
    {
        var text = Path.Combine(_dir, "texte.pwtest");
        File.WriteAllText(text, "pas un test");
        var cut = Path.Combine(_dir, "coupe.pwtest");
        File.WriteAllBytes(cut, File.ReadAllBytes(FileWith(Version1))[..200]);

        Assert.Equal(TestFileError.CannotRead, TestFile.Read(Path.Combine(_dir, "absent.pwtest")).Error);
        Assert.Equal(TestFileError.NotATest, TestFile.Read(text).Error);
        Assert.Equal(TestFileError.NotATest, TestFile.Read(cut).Error);
        Assert.Equal(TestFileError.NotATest, TestFile.Read(FileWith("{}")).Error);
        Assert.Equal(TestFileError.NewerVersion, TestFile.Read(FileWith("""{ "format": "PacketWatch test", "version": 2, "autre": [] }""")).Error);
    }

    [Theory]
    [InlineData("\"statuses\": \"112221\"", "\"statuses\": \"11222\"")]
    [InlineData("\"statuses\": \"112221\"", "\"statuses\": \"119221\"")]
    [InlineData("\"rtts\": [12, 14, 0", "\"rtts\": [12, 70000, 0")]
    [InlineData("\"steps\": [0, 500, 501, 499", "\"steps\": [0, 500, 2147483647, 499")]
    [InlineData("\"intervalMs\": 500", "\"intervalMs\": 0")]
    [InlineData("\"beforeSequence\": 5", "\"beforeSequence\": 7")]
    [InlineData("\"first\": 1", "\"first\": 2000000000")]
    [InlineData("\"targetAddress\": \"192.0.2.10\"", "\"targetAddress\": null")]
    [InlineData("\"rounds\": 3", "\"rounds\": 2")]
    public void Damaged_content_is_refused(string before, string after)
    {
        Assert.Contains(before, Version1, StringComparison.Ordinal);
        Assert.Equal(TestFileError.NotATest, TestFile.Read(FileWith(Version1.Replace(before, after, StringComparison.Ordinal))).Error);
    }

    // ── Fenêtre ──────────────────────────────────────────────────────────

    private static MainWindowViewModel Window(string? savePath = null, string? openPath = null) =>
        new(new TestTabsTests.FakeFactory(), a => a(), interfaces: new TestTabsTests.StubCatalog(true),
            pickSavePath: _ => Task.FromResult(savePath), pickTestFile: () => Task.FromResult(openPath));

    [Fact]
    public async Task Saved_test_closes_without_confirmation_and_opens_again()
    {
        var path = Path.Combine(_dir, "fenetre.pwtest");
        await using var vm = Window(path, path);
        var tab = vm.OpenTestTab("8.8.8.8", null)!;
        Assert.False(tab.SaveCommand.CanExecute(null));
        await tab.StartCommand.ExecuteAsync(null);
        await tab.StopCommand.ExecuteAsync(null);
        Assert.True(tab.NeedsCloseConfirmation);

        await tab.SaveCommand.ExecuteAsync(null);
        Assert.Null(tab.LastError);
        Assert.Contains("Test enregistré : fenetre.pwtest", tab.Info, StringComparison.Ordinal);
        Assert.False(tab.NeedsCloseConfirmation);

        await vm.OpenTestCommand.ExecuteAsync(null);
        var opened = Assert.IsType<TestTabViewModel>(vm.SelectedTab);
        Assert.NotSame(tab, opened);
        Assert.True(opened.IsReopened);
        Assert.Equal("20", opened.SentText);
        Assert.StartsWith("8.8.8.8 · ", opened.Title, StringComparison.Ordinal);
        Assert.StartsWith("Test enregistré, démarré le ", opened.ProgressText, StringComparison.Ordinal);
        Assert.False(opened.NeedsCloseConfirmation);
        Assert.False(opened.SaveCommand.CanExecute(null));
        Assert.False(opened.Service.CanRetest);
        Assert.False(opened.Matches("8.8.8.8", null));

        // Lecture seule : rien ne peut le relancer ni le modifier
        Assert.False(opened.StartCommand.CanExecute(null));
        Assert.False(opened.CanEditSettings);
        Assert.False(opened.CanChooseInterface);
        Assert.False(opened.Path.RediscoverCommand.CanExecute(null));
        await opened.StartNowAsync();
        Assert.True(opened.IsReopened);
        Assert.False(opened.IsActive);
    }

    [Fact]
    public async Task Opened_test_shows_its_own_computer_and_card()
    {
        await using var vm = Window(openPath: FileWith(Version1));
        await vm.OpenTestCommand.ExecuteAsync(null);

        var tab = vm.CurrentTest!;
        Assert.Equal("exemple.fr", tab.Destination);
        Assert.Equal(500, tab.SelectedInterval.Milliseconds);
        Assert.Equal("Ethernet", tab.SourceInterface!.Name);   // carte du test, absente de ce poste
        Assert.True(tab.HasPoints);
        Assert.Equal(2, tab.Path.Hops.Count);
        Assert.StartsWith("État à l'enregistrement", tab.Host.StateTitle, StringComparison.Ordinal);
        Assert.Equal("7", tab.Host.Counters[0].Value);   // 17 à l'enregistrement, 10 au début du test
        Assert.NotEmpty(tab.Recap.Items);
    }

    [Fact]
    public async Task Close_banner_can_save()
    {
        var path = Path.Combine(_dir, "bandeau.pwtest");
        await using var vm = Window(path);
        var tab = vm.OpenTestTab("8.8.8.8", null)!;
        await tab.StartCommand.ExecuteAsync(null);
        await vm.CloseTabCommand.ExecuteAsync(tab);
        Assert.Same(tab, vm.PendingClose);

        await vm.ConfirmCloseSaveCommand.ExecuteAsync(null);
        Assert.Null(vm.PendingClose);
        Assert.Empty(vm.TestTabs);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task Canceled_or_failed_save_keeps_the_tab()
    {
        await using var canceled = Window();
        var tab = canceled.OpenTestTab("8.8.8.8", null)!;
        await tab.StartCommand.ExecuteAsync(null);
        await tab.SaveCommand.ExecuteAsync(null);
        Assert.True(tab.NeedsCloseConfirmation);
        Assert.Null(tab.LastError);

        await using var failed = Window(Path.Combine(_dir, "absent", "x.pwtest"));
        tab = failed.OpenTestTab("8.8.8.8", null)!;
        await tab.StartCommand.ExecuteAsync(null);
        await tab.SaveCommand.ExecuteAsync(null);
        Assert.True(tab.NeedsCloseConfirmation);
        Assert.Contains("Enregistrement impossible", tab.LastError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unreadable_file_warns_without_opening_a_tab()
    {
        await using var vm = Window(openPath: FileWith("{}", "autre.pwtest"));
        await vm.OpenTestCommand.ExecuteAsync(null);
        Assert.Empty(vm.TestTabs);
        Assert.Contains("« autre.pwtest » n'est pas un test PacketWatch", vm.Notice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task File_given_on_the_command_line_is_opened()
    {
        await using var vm = Window();
        vm.ApplyCommandLine(App.CommandLineOptions.Parse([FileWith(Version1)]));
        await vm.StartFromCommandLineAsync();
        Assert.True(vm.CurrentTest!.IsReopened);
    }
}

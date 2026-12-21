using System.Net;
using PacketWatch.App;
using PacketWatch.App.ViewModels;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;
using PacketWatch.Core.Wifi;

namespace PacketWatch.Core.Tests.Lot25;

public class JitterTests
{
    private static ProbeResult Ok(int seq, ushort rtt) => new(seq, seq * 200, rtt, ProbeStatus.Success);

    private static ProbeResult Lost(int seq) => new(seq, seq * 200, 0, ProbeStatus.Timeout);

    [Fact]
    public void Jitter_is_the_mean_absolute_difference_between_successive_replies()
    {
        var stats = new StatisticsAccumulator();
        foreach (var r in new[] { Ok(0, 10), Ok(1, 14), Ok(2, 12), Ok(3, 20) })
        {
            stats.OnSent(r with { Status = ProbeStatus.Pending });
            stats.OnCompleted(r);
        }

        Assert.Equal((4 + 2 + 8) / 3.0, stats.Snapshot().JitterMs!.Value, 6);
    }

    [Fact]
    public void Jitter_needs_two_replies()
    {
        var stats = new StatisticsAccumulator();
        Assert.Null(stats.Snapshot().JitterMs);
        stats.OnCompleted(Ok(0, 10));
        stats.OnCompleted(Lost(1));
        Assert.Null(stats.Snapshot().JitterMs);
    }

    [Fact]
    public void Losses_are_skipped_and_order_is_by_sequence()
    {
        var stats = new StatisticsAccumulator();
        stats.OnCompleted(Ok(2, 30));   // arrivée avant la séquence 1 : intégrée dans l'ordre
        stats.OnCompleted(Ok(0, 10));
        stats.OnCompleted(Lost(1));

        Assert.Equal(20, stats.Snapshot().JitterMs); // |30 − 10|, la perte est sautée
    }

    [Fact]
    public void Reset_clears_jitter()
    {
        var stats = new StatisticsAccumulator();
        stats.OnCompleted(Ok(0, 10));
        stats.OnCompleted(Ok(1, 20));
        stats.Reset();
        Assert.Null(stats.Snapshot().JitterMs);
        stats.OnCompleted(Ok(0, 5));
        stats.OnCompleted(Ok(1, 6));
        Assert.Equal(1, stats.Snapshot().JitterMs);
    }
}

public class InterfaceCommandLineTests
{
    [Fact]
    public void Interface_by_name_index_or_inline()
    {
        Assert.Equal("Ethernet", CommandLineOptions.Parse(["8.8.8.8", "--interface", "Ethernet"]).Interface);
        Assert.Equal("13", CommandLineOptions.Parse(["--interface=13", "8.8.8.8"]).Interface);
        var spaced = CommandLineOptions.Parse(["--interface", "Wi-Fi 2", "dns.google"]);
        Assert.Equal("Wi-Fi 2", spaced.Interface);
        Assert.Equal("dns.google", spaced.Destination);
        Assert.Empty(spaced.Warnings);
    }

    [Fact]
    public void Missing_interface_value_is_a_warning()
    {
        var o = CommandLineOptions.Parse(["--interface", "-4"]);
        Assert.Null(o.Interface);
        Assert.Contains(o.Warnings, w => w.Contains("--interface", StringComparison.Ordinal));
        Assert.Equal(AddressFamilyPreference.IPv4Only, o.Family);
    }

    [Fact]
    public void Repeated_interface_keeps_the_last_one()
    {
        var o = CommandLineOptions.Parse(["--interface", "Ethernet", "--interface", "Wi-Fi"]);
        Assert.Equal("Wi-Fi", o.Interface);
        Assert.Single(o.Warnings);
    }

    [Fact]
    public void Ping_dotnet_is_hidden_but_accepted()
    {
        var o = CommandLineOptions.Parse(["--ping-dotnet", "8.8.8.8"]);
        Assert.True(o.PingDotNet);
        Assert.Empty(o.Warnings);
        Assert.False(CommandLineOptions.Default.PingDotNet);
        Assert.Null(CommandLineOptions.Default.Interface);
        Assert.DoesNotContain("--ping-dotnet", CommandLineOptions.Usage, StringComparison.Ordinal);
        Assert.Contains("--interface", CommandLineOptions.Usage, StringComparison.Ordinal);
    }
}

/// <summary><c>--interface</c> dans la fenêtre principale (lot 25) : carte trouvée, inconnue, Linux, message d'erreur de démarrage.</summary>
public class InterfaceViewModelTests
{
    private static readonly SourceInterface Ethernet = new(
        Cards.EthernetId, 13, "Ethernet", "Realtek", InterfaceKind.Ethernet, [IPAddress.Parse("192.168.1.50")]);

    private readonly CaptureFactory _factory = new();

    private MainWindowViewModel Vm(bool windows = true) =>
        new(_factory, a => a(), null, new SilentTargets(), new SilentWifi(), null, new StubCatalog(windows, Ethernet));

    [Fact]
    public async Task Known_card_is_passed_to_the_session()
    {
        await using var vm = Vm();
        vm.ApplyCommandLine(CommandLineOptions.Parse(["8.8.8.8", "--interface", "ethernet"]));

        Assert.Equal(Cards.EthernetId, vm.SourceInterface!.Id);
        Assert.Null(vm.Notice);
        Assert.Contains("carte imposée : Ethernet", vm.IntervalTooltip, StringComparison.Ordinal);

        await vm.StartFromCommandLineAsync();
        Assert.Equal(Cards.EthernetId, _factory.Last!.SourceInterface!.Id);
    }

    [Fact]
    public async Task Unknown_card_falls_back_to_automatic_with_a_warning()
    {
        await using var vm = Vm();
        vm.ApplyCommandLine(CommandLineOptions.Parse(["8.8.8.8", "--interface", "Wi-Fi 9"]));

        Assert.Null(vm.SourceInterface);
        Assert.Contains("Carte « Wi-Fi 9 » inconnue", vm.Notice, StringComparison.Ordinal);
        Assert.Contains("Ethernet (index 13, 192.168.1.50)", vm.NoticeTooltip, StringComparison.Ordinal);

        await vm.StartFromCommandLineAsync();
        Assert.Null(_factory.Last!.SourceInterface);
    }

    [Fact]
    public async Task Linux_ignores_the_option_with_a_warning()
    {
        await using var vm = Vm(windows: false);
        vm.ApplyCommandLine(CommandLineOptions.Parse(["--interface", "Ethernet"]));
        Assert.Null(vm.SourceInterface);
        Assert.Contains("non disponible sous Linux", vm.Notice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Card_start_error_is_shown_cleanly()
    {
        _factory.Error = StartError.InterfaceNoRoute;
        await using var vm = Vm();
        vm.ApplyCommandLine(CommandLineOptions.Parse(["8.8.8.8", "--interface", "13", "--ping-dotnet"]));
        Assert.Contains("envoi .NET forcé", vm.IntervalTooltip, StringComparison.Ordinal);

        await vm.StartFromCommandLineAsync();

        Assert.Equal("La carte « Ethernet » n'a pas de route vers cette destination (ni passerelle, ni réseau local commun).", vm.DestinationError);
    }

    private sealed class StubCatalog(bool windows, params SourceInterface[] cards) : IInterfaceCatalog
    {
        public IReadOnlyList<SourceInterface> GetActive() => windows ? cards : [];
        public bool SupportsSelection => windows;
    }

    private sealed class SilentTargets : INearbyTargetsProvider
    {
        public Task<NearbyTargetsSnapshot> GetTargetsAsync(IPAddress? reference, CancellationToken cancellationToken) =>
            new TaskCompletionSource<NearbyTargetsSnapshot>().Task.WaitAsync(cancellationToken);
    }

    private sealed class SilentWifi : IWifiScanner
    {
        public Task<WifiScanResult> ScanAsync(bool refresh, CancellationToken cancellationToken) =>
            new TaskCompletionSource<WifiScanResult>().Task.WaitAsync(cancellationToken);
    }

    private sealed class CaptureFactory : IMonitoringSessionFactory
    {
        public SessionOptions? Last { get; private set; }
        public StartError Error { get; set; }

        public IMonitoringSession Create(SessionOptions options)
        {
            Last = options;
            return new RefusingSession(options, Error);
        }
    }

    /// <summary>Session qui démarre (Error = None) ou refuse le démarrage.</summary>
    private sealed class RefusingSession(SessionOptions options, StartError error) : IMonitoringSession
    {
        private SessionState _state = SessionState.Idle;
        public SessionOptions Options { get; } = options;
        public SessionState State => _state;
        public SessionInfo? Info { get; private set; }
        public IResultStore Results { get; } = new ResultStore();
        public IReadOnlyList<SessionMarker> GetMarkers() => [];
        public StatisticsSnapshot Statistics => StatisticsSnapshot.Empty;
        public StabilityState Stability => StabilityState.Stable;
        public IPathTracker? Path => null;
        public bool IsSaved => true;
        public void MarkSaved() { }
        public event EventHandler<ProbeResultEventArgs>? ResultAvailable { add { } remove { } }
        public event EventHandler<SessionStateChangedEventArgs>? StateChanged { add { } remove { } }
        public event EventHandler<SessionMarkerEventArgs>? MarkerAdded { add { } remove { } }
        public event EventHandler<SessionErrorEventArgs>? ErrorOccurred { add { } remove { } }

        public Task<StartError> StartAsync(CancellationToken cancellationToken = default)
        {
            if (error == StartError.None)
            {
                Info = new SessionInfo(Options.Destination, IPAddress.Parse("8.8.8.8"), ThresholdProfile.Internet, DateTimeOffset.Now, null);
                _state = SessionState.Running;
            }

            return Task.FromResult(error);
        }

        public void Pause() { }
        public void Resume() { }
        public Task StopAsync() { _state = SessionState.Stopped; return Task.CompletedTask; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

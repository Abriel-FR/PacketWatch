using System.Net;
using System.Net.Sockets;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Export;
using PacketWatch.Core.Host;
using PacketWatch.Core.Multi;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Tests;

/// <summary>Garde-fous sur les contrats du plan V3 (lot 24) : ajouts seulement, valeurs V1/V2 inchangées, seuils du plan.</summary>
public class V3ContractTests
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 25, 18, 0, 0, TimeSpan.FromHours(1));

    private static SourceInterface Card(params string[] addresses) =>
        new("{guid}", 12, "Wi-Fi 2", "USB 5 GHz", InterfaceKind.WiFi, addresses.Select(IPAddress.Parse).ToArray());

    [Fact]
    public void Earlier_enum_values_are_unchanged_and_new_ones_are_appended()
    {
        Assert.Equal(5, (int)MarkerKind.PathChanged);
        Assert.Equal(6, (int)MarkerKind.HostEvent);
        Assert.Equal(7, (int)StartError.InvalidOptions);
        Assert.Equal(8, (int)StartError.InterfaceUnavailable);
        Assert.Equal(11, (int)StartError.InterfaceSelectionUnsupported);
        Assert.Equal(5, (int)SignalLevel.Silent);
    }

    [Fact]
    public void Session_options_default_to_automatic_card_and_host_enabled()
    {
        var o = new SessionOptions("8.8.8.8");
        Assert.Null(o.SourceInterface);
        Assert.True(o.Host.Enabled);
        Assert.True(o.Path.Enabled);
        Assert.False((o with { Host = new HostOptions { Enabled = false } }).Host.Enabled);
    }

    [Fact]
    public void Source_interface_picks_address_of_target_family()
    {
        var card = Card("fe80::1", "192.168.1.25", "2a01:cb00::25");
        Assert.Equal(IPAddress.Parse("192.168.1.25"), card.AddressFor(AddressFamily.InterNetwork));
        Assert.Equal(IPAddress.Parse("2a01:cb00::25"), card.AddressFor(AddressFamily.InterNetworkV6));
        Assert.Equal("Wi-Fi 2 (192.168.1.25)", card.Label(AddressFamily.InterNetwork));
    }

    [Fact]
    public void Source_interface_falls_back_to_link_local_then_null()
    {
        Assert.Equal(IPAddress.Parse("fe80::1"), Card("fe80::1", "10.0.0.2").AddressFor(AddressFamily.InterNetworkV6));
        var v6Only = Card("2a01:cb00::25");
        Assert.Null(v6Only.AddressFor(AddressFamily.InterNetwork));
        Assert.Equal("Wi-Fi 2", v6Only.Label(AddressFamily.InterNetwork));
    }

    [Fact]
    public void Ping_implementations_are_dotnet_then_native() =>
        Assert.Equal([PingImplementation.DotNet, PingImplementation.Native], Enum.GetValues<PingImplementation>());

    [Fact]
    public void Host_defaults_match_plan()
    {
        var o = new HostOptions();
        Assert.True(o.Enabled);
        Assert.Equal((1, 5, 5), ((int)o.PollInterval.TotalSeconds, (int)o.GatewayMacInterval.TotalSeconds, (int)o.WifiInterval.TotalSeconds));
        Assert.Equal((-75, 10), (o.WeakSignalDbm, (int)o.WeakSignalDuration.TotalSeconds));
        Assert.Equal((2, 10, 5, 5), ((int)o.DebounceWindow.TotalSeconds, (int)o.CounterBurstWindow.TotalSeconds,
            (int)o.SleepGapThreshold.TotalSeconds, (int)o.CorrelationWindow.TotalSeconds));
        Assert.Equal((3, 2, 50.0), (o.MinLossSeries, o.MinSeriesForCause, o.LinkedSeriesPercent));
    }

    [Theory]
    [InlineData(HostEventKind.LinkDown, HostEventCategory.Link)]
    [InlineData(HostEventKind.SpeedChanged, HostEventCategory.Link)]
    [InlineData(HostEventKind.DhcpRenewed, HostEventCategory.AddressDhcp)]
    [InlineData(HostEventKind.GatewayMacChanged, HostEventCategory.AddressDhcp)]
    [InlineData(HostEventKind.VpnDown, HostEventCategory.Vpn)]
    [InlineData(HostEventKind.AdapterErrors, HostEventCategory.Adapter)]
    [InlineData(HostEventKind.WifiSignalWeak, HostEventCategory.Wifi)]
    [InlineData(HostEventKind.ResumedFromSleep, HostEventCategory.Sleep)]
    public void Host_event_kinds_map_to_categories(HostEventKind kind, HostEventCategory expected) =>
        Assert.Equal(expected, new HostEvent(T0, kind, "eth0").Category);

    [Fact]
    public void Every_host_event_kind_has_a_category()
    {
        foreach (var kind in Enum.GetValues<HostEventKind>())
        {
            Assert.True(Enum.IsDefined(HostEventCategories.Of(kind)));
        }

        Assert.Equal(14, (int)HostEventKind.ResumedFromSleep);
    }

    [Fact]
    public void Host_event_defaults_and_marker()
    {
        var e = new HostEvent(T0, HostEventKind.LinkDown, "eth0");
        Assert.Equal(1, e.Count);
        Assert.Null(e.Duration);
        Assert.Null(e.CounterDelta);

        var marker = new SessionMarker(120, 24_000, MarkerKind.HostEvent, HostEvent: e with { Duration = TimeSpan.FromSeconds(8) });
        Assert.Null(marker.Route);
        Assert.Null(marker.PathChange);
        Assert.Equal(TimeSpan.FromSeconds(8), marker.HostEvent!.Duration);
    }

    [Fact]
    public void Adapter_counters_delta_and_availability()
    {
        var before = new AdapterCounters(10, 0, null, 5);
        var after = new AdapterCounters(14, 2, null, 3);
        var delta = after.Minus(before);
        Assert.Equal(new AdapterCounters(4, 2, null, 0), delta);
        Assert.Equal(6, delta.Total);
        Assert.True(delta.IsAvailable);
        Assert.False(AdapterCounters.Unavailable.IsAvailable);
        Assert.Equal(0, AdapterCounters.Unavailable.Total);
    }

    [Fact]
    public void Host_correlation_counts_linked_series()
    {
        Assert.Equal(0, HostCorrelation.Empty.LinkedPercent);
        Assert.Null(HostCorrelation.Empty.ProbableCause);

        var cause = new HostEvent(T0, HostEventKind.WifiAccessPointChanged, "wlan0");
        var c = new HostCorrelation(
            [new LossSeries(10, 4, 2000, cause), new LossSeries(50, 3, 10_000, null), new LossSeries(90, 6, 18_000, cause)],
            [new HostEventImpact(cause, 10)],
            HostEventCategory.Wifi);
        Assert.Equal(2, c.LinkedCount);
        Assert.Equal(200.0 / 3, c.LinkedPercent, 6);
        Assert.False(c.Series[1].IsLinked);
    }

    [Fact]
    public void Host_wifi_state_connection()
    {
        Assert.True(new HostWifiState("Maison", "F4:CA:E5:11:22:33", -62, 36).IsConnected);
        Assert.False(new HostWifiState(null, null, null, null).IsConnected);
    }

    [Fact]
    public void Statistics_jitter_is_optional_and_empty_is_unchanged()
    {
        Assert.Null(StatisticsSnapshot.Empty.JitterMs);
        Assert.Equal(0, StatisticsSnapshot.Empty.Sent);
        var s = new StatisticsSnapshot(10, 9, 1, 4, 12.5, 30, 1, 800, JitterMs: 2.25);
        Assert.Equal(2.25, s.JitterMs);
        Assert.Equal(10.0, s.LossPercent, 6);
        Assert.Null((s with { JitterMs = null }).JitterMs);
    }

    [Fact]
    public void Multi_target_defaults_match_plan()
    {
        var o = new MultiTargetOptions("srv.example");
        Assert.Equal(6, MultiTargetOptions.MaxLanes);
        Assert.Equal("1.1.1.1", MultiTargetOptions.InternetReference);
        Assert.Equal(TimeSpan.FromSeconds(60), o.VerdictWindow);
        Assert.Equal((1.0, 1.0, 50.0), (o.MinDestinationLossPercent, o.LaneLossPercent, o.SimultaneousPercent));
        Assert.Null(o.Lanes);
        Assert.Null(o.SourceInterface);
        Assert.True(o.Host.Enabled);
        Assert.Equal(new ProbeOptions(), o.Probe);
    }

    [Fact]
    public void Lane_roles_are_ordered_from_nearest_to_destination()
    {
        var roles = Enum.GetValues<LaneRole>();
        Assert.Equal([LaneRole.Gateway, LaneRole.Operator, LaneRole.Internet, LaneRole.Custom, LaneRole.Destination], roles);
        Assert.False(new LaneDefinition("gw", LaneRole.Gateway, "Passerelle", "192.168.1.1").MergedWithDns);
    }

    [Fact]
    public void Verdict_and_snapshot_start_pending()
    {
        Assert.Equal(LocalizationZone.Pending, LocalizationVerdict.Pending.Zone);
        Assert.Null(LocalizationVerdict.Pending.FirstLossyLaneId);
        Assert.Equal(0, MultiSnapshot.Empty.Rounds);
        Assert.Empty(MultiSnapshot.Empty.Lanes);
        Assert.Same(LocalizationVerdict.Pending, MultiSnapshot.Empty.Verdict);
        Assert.Equal(0, (int)LocalizationZone.None);
        Assert.Equal(0, (int)LaneError.None);
    }

    [Fact]
    public void Export_options_include_host_by_default_and_v2_defaults_hold()
    {
        var o = new ExportOptions();
        Assert.True(o.IncludeHost);
        Assert.Equal(ExportFileFormat.Excel, o.FileFormat);
        Assert.Equal(ExportContent.All, o.Content);
        Assert.False(o.IncludeRawData);
    }

    [Fact]
    public void Export_origin_values_and_column_names()
    {
        Assert.Equal(["test", "chemin", "poste", "coupure"], Enum.GetValues<ExportOrigin>().Select(ExportNames.Origin));
        Assert.Equal("origine", ExportNames.OriginColumn);
        Assert.Equal("cible", ExportNames.TargetColumn);
        Assert.Equal(("Poste", "Couloirs"), (ExportNames.HostSheet, ExportNames.LanesSheet));
    }

    [Fact]
    public void Export_sources_default_without_host()
    {
        var info = new SessionInfo("8.8.8.8", IPAddress.Parse("8.8.8.8"), ThresholdProfile.Internet, T0, null);
        var multi = new MultiExportSource(info, MultiSnapshot.Empty, new Dictionary<string, IResultStore>(), 0, [], 0);
        Assert.Null(multi.Host);
        Assert.Null(multi.Options);
        Assert.Null(multi.MachineName);
        Assert.Equal(SessionState.Stopped, multi.State);

        Assert.True(HostExportSnapshot.Off.Disabled);
        Assert.Empty(HostExportSnapshot.Off.Events);
    }

    [Fact]
    public void Monitoring_session_host_defaults_to_null()
    {
        IMonitoringSession session = new NoHostSession();
        Assert.Null(session.Host);
    }

    /// <summary>Faux minimal : n'implémente pas <see cref="IMonitoringSession.Host"/> (implémentation par défaut).</summary>
    private sealed class NoHostSession : IMonitoringSession
    {
        public SessionOptions Options { get; } = new("8.8.8.8");
        public SessionState State => SessionState.Idle;
        public SessionInfo? Info => null;
        public IResultStore Results { get; } = new ResultStore();
        public StatisticsSnapshot Statistics => StatisticsSnapshot.Empty;
        public StabilityState Stability => StabilityState.Unknown;
        public PacketWatch.Core.NetworkPath.IPathTracker? Path => null;
        public bool IsSaved => false;

        public event EventHandler<ProbeResultEventArgs>? ResultAvailable { add { } remove { } }
        public event EventHandler<SessionStateChangedEventArgs>? StateChanged { add { } remove { } }
        public event EventHandler<SessionMarkerEventArgs>? MarkerAdded { add { } remove { } }
        public event EventHandler<SessionErrorEventArgs>? ErrorOccurred { add { } remove { } }

        public IReadOnlyList<SessionMarker> GetMarkers() => [];
        public void MarkSaved() { }
        public Task<StartError> StartAsync(CancellationToken cancellationToken = default) => Task.FromResult(StartError.None);
        public void Pause() { }
        public void Resume() { }
        public Task StopAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

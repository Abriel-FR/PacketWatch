using System.Net;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Export;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Session;
using PacketWatch.Core.Wifi;

namespace PacketWatch.Core.Tests;

/// <summary>Garde-fous sur les constantes contractuelles du dossier V2 (lot 12).</summary>
public class V2ContractTests
{
    [Fact]
    public void Silent_hop_symbol_is_middle_dot() =>
        Assert.Equal('·', SignalSymbols.ToChar(SignalLevel.Silent));

    [Fact]
    public void V1_enum_values_are_unchanged()
    {
        Assert.Equal(4, (int)SignalLevel.Lost);
        Assert.Equal(4, (int)MarkerKind.NetworkRestored);
        Assert.Equal(5, (int)MarkerKind.PathChanged);
    }

    [Fact]
    public void Path_defaults_match_dossier()
    {
        var o = new PathOptions();
        Assert.True(o.Enabled);
        Assert.Equal((1000, 1000, 32, 30), (o.RoundIntervalMs, o.TimeoutMs, o.PacketSize, o.MaxHops));
        Assert.Equal(30_000, o.RediscoveryIntervalMs);
        Assert.Equal((3, 3), (o.PathChangeRounds, o.SilentRounds));
        Assert.Equal(TimeSpan.FromSeconds(60), o.LossAnalysisWindow);
        Assert.Equal(5.0, o.HopLossPercent);
        Assert.Equal(2000, o.ReverseDnsTimeoutMs);
        Assert.True(new SessionOptions("8.8.8.8").Path.Enabled);
    }

    [Fact]
    public void Marker_carries_path_change()
    {
        var change = new PathChange(5, IPAddress.Parse("10.0.0.1"), IPAddress.Parse("10.0.0.2"));
        var marker = new SessionMarker(10, 2000, MarkerKind.PathChanged, PathChange: change);
        Assert.Null(marker.Route);
        Assert.Equal(5, marker.PathChange!.Hop);
    }

    [Theory]
    [InlineData(-45, WifiSignalQuality.Good)]
    [InlineData(-60, WifiSignalQuality.Good)]
    [InlineData(-61, WifiSignalQuality.Medium)]
    [InlineData(-70, WifiSignalQuality.Medium)]
    [InlineData(-75, WifiSignalQuality.Bad)]
    [InlineData(-80, WifiSignalQuality.Bad)]
    [InlineData(-81, WifiSignalQuality.VeryWeak)]
    public void Wifi_signal_thresholds(int rssi, WifiSignalQuality expected) =>
        Assert.Equal(expected, WifiSignal.FromRssi(rssi));

    [Fact]
    public void Export_defaults_and_excel_limit()
    {
        var o = new ExportOptions();
        Assert.Equal(CsvFormat.FrenchExcel, o.Format);
        Assert.Equal(ExportContent.All, o.Content);
        Assert.True(o.IncludeSummary);
        Assert.False(new ExportEstimate(0, 0, 0, ExportOptions.ExcelMaxRows - 1, 0, 1).ExceedsExcelLimit);
        Assert.True(new ExportEstimate(0, 0, 0, ExportOptions.ExcelMaxRows, 0, 1).ExceedsExcelLimit);
    }

    [Fact]
    public void Hop_sample_silent_is_not_loss()
    {
        var silent = new HopSample(0, 0, 0, PacketWatch.Core.Probing.ProbeStatus.Timeout, SignalLevel.Silent, HopSample.NoResponder);
        Assert.False(silent.IsLoss);
        Assert.True(silent with { Level = SignalLevel.Lost } is { IsLoss: true });
    }
}

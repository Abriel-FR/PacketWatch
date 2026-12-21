using PacketWatch.Core.Classification;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Tests;

/// <summary>Garde-fous sur les constantes contractuelles du dossier technique.</summary>
public class ContractTests
{
    [Theory]
    [InlineData(SignalLevel.Good, '|')]
    [InlineData(SignalLevel.Medium, ':')]
    [InlineData(SignalLevel.Bad, '-')]
    [InlineData(SignalLevel.Lost, 'X')]
    [InlineData(SignalLevel.Pending, ' ')]
    public void Symbols_match_legend(SignalLevel level, char expected) =>
        Assert.Equal(expected, SignalSymbols.ToChar(level));

    [Fact]
    public void Profiles_match_dossier()
    {
        Assert.Equal((10, 50), (ThresholdProfile.Lan.MediumFromMs, ThresholdProfile.Lan.BadFromMs));
        Assert.Equal((50, 150), (ThresholdProfile.Internet.MediumFromMs, ThresholdProfile.Internet.BadFromMs));
    }

    [Fact]
    public void Probe_defaults_match_dossier()
    {
        var o = new ProbeOptions();
        Assert.Equal(200, o.IntervalMs);
        Assert.Equal(1000, o.TimeoutMs);
        Assert.Equal(32, o.PacketSize);
        Assert.Equal(new[] { 100, 200, 500, 1000 }, ProbeOptions.AllowedIntervalsMs);
        Assert.True(o.MaxInFlight >= 5);
    }

    [Fact]
    public void ProbeResult_status_helpers()
    {
        Assert.False(new ProbeResult(0, 0, 0, ProbeStatus.Pending).IsFailure);
        Assert.True(new ProbeResult(0, 0, 12, ProbeStatus.Success).IsSuccess);
        Assert.True(new ProbeResult(0, 0, 0, ProbeStatus.Timeout).IsFailure);
    }

    [Fact]
    public void Empty_statistics_have_zero_loss() =>
        Assert.Equal(0, StatisticsSnapshot.Empty.LossPercent);
}

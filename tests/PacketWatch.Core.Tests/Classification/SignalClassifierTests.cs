using System.Net;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Probing;
using Xunit;

namespace PacketWatch.Core.Tests.Classification;

public class SignalClassifierTests
{
    private readonly SignalClassifier _sut = SignalClassifier.Instance;

    [Theory]
    [InlineData("10.0.0.1")]
    [InlineData("10.255.255.255")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.254")]
    [InlineData("192.168.1.1")]
    [InlineData("169.254.10.20")]
    [InlineData("127.0.0.1")]
    [InlineData("127.5.5.5")]
    [InlineData("::1")]
    [InlineData("fe80::1")]
    [InlineData("febf::1")]
    [InlineData("fc00::1")]
    [InlineData("fd12:3456::1")]
    [InlineData("::ffff:192.168.1.1")]
    [InlineData("::ffff:10.1.2.3")]
    [InlineData("::ffff:127.0.0.1")]
    public void SelectProfile_LocalAddress_ReturnsLan(string ip) =>
        Assert.Same(ThresholdProfile.Lan, _sut.SelectProfile(IPAddress.Parse(ip)));

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("1.1.1.1")]
    [InlineData("11.0.0.1")]
    [InlineData("172.15.255.255")]
    [InlineData("172.32.0.1")]
    [InlineData("192.167.255.255")]
    [InlineData("192.169.0.1")]
    [InlineData("169.253.0.1")]
    [InlineData("2001:4860:4860::8888")]
    [InlineData("fec0::1")]
    [InlineData("::ffff:8.8.8.8")]
    public void SelectProfile_PublicAddress_ReturnsInternet(string ip) =>
        Assert.Same(ThresholdProfile.Internet, _sut.SelectProfile(IPAddress.Parse(ip)));

    [Fact]
    public void SelectProfile_Null_Throws() =>
        Assert.Throws<ArgumentNullException>(() => _sut.SelectProfile(null!));

    [Theory]
    [InlineData(ThresholdProfileKind.Lan, 0, SignalLevel.Good)]
    [InlineData(ThresholdProfileKind.Lan, 9, SignalLevel.Good)]
    [InlineData(ThresholdProfileKind.Lan, 10, SignalLevel.Medium)]
    [InlineData(ThresholdProfileKind.Lan, 49, SignalLevel.Medium)]
    [InlineData(ThresholdProfileKind.Lan, 50, SignalLevel.Bad)]
    [InlineData(ThresholdProfileKind.Lan, 1000, SignalLevel.Bad)]
    [InlineData(ThresholdProfileKind.Internet, 0, SignalLevel.Good)]
    [InlineData(ThresholdProfileKind.Internet, 49, SignalLevel.Good)]
    [InlineData(ThresholdProfileKind.Internet, 50, SignalLevel.Medium)]
    [InlineData(ThresholdProfileKind.Internet, 149, SignalLevel.Medium)]
    [InlineData(ThresholdProfileKind.Internet, 150, SignalLevel.Bad)]
    [InlineData(ThresholdProfileKind.Internet, ushort.MaxValue, SignalLevel.Bad)]
    public void Classify_Success_UsesProfileThresholds(ThresholdProfileKind kind, int rtt, SignalLevel expected)
    {
        var result = new ProbeResult(0, 0, (ushort)rtt, ProbeStatus.Success);
        Assert.Equal(expected, _sut.Classify(result, Profile(kind)));
    }

    [Theory]
    [InlineData(ProbeStatus.Timeout)]
    [InlineData(ProbeStatus.Unreachable)]
    [InlineData(ProbeStatus.NetworkUnavailable)]
    [InlineData(ProbeStatus.Error)]
    public void Classify_Failure_ReturnsLost(ProbeStatus status)
    {
        var result = new ProbeResult(0, 0, 5, status);
        Assert.Equal(SignalLevel.Lost, _sut.Classify(result, ThresholdProfile.Lan));
        Assert.Equal(SignalLevel.Lost, _sut.Classify(result, ThresholdProfile.Internet));
    }

    [Fact]
    public void Classify_Pending_ReturnsPending()
    {
        var result = new ProbeResult(3, 600, 0, ProbeStatus.Pending);
        Assert.Equal(SignalLevel.Pending, _sut.Classify(result, ThresholdProfile.Internet));
    }

    [Fact]
    public void Classify_NullProfile_Throws() =>
        Assert.Throws<ArgumentNullException>(() =>
            _sut.Classify(new ProbeResult(0, 0, 1, ProbeStatus.Success), null!));

    [Theory]
    [InlineData(SignalLevel.Good, '|')]
    [InlineData(SignalLevel.Medium, ':')]
    [InlineData(SignalLevel.Bad, '-')]
    [InlineData(SignalLevel.Lost, 'X')]
    [InlineData(SignalLevel.Pending, ' ')]
    public void TextSymbols_StayDistinctWithoutColor(SignalLevel level, char expected) =>
        Assert.Equal(expected, SignalSymbols.ToTextChar(level));

    private static ThresholdProfile Profile(ThresholdProfileKind kind) =>
        kind == ThresholdProfileKind.Lan ? ThresholdProfile.Lan : ThresholdProfile.Internet;
}

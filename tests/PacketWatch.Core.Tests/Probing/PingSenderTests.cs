using System.ComponentModel;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Xunit;
using PacketWatch.Core.Probing;

namespace PacketWatch.Core.Tests.Probing;

public class PingSenderTests
{
    [Theory]
    [InlineData(0L, 0)]
    [InlineData(12L, 12)]
    [InlineData(1000L, 1000)]
    public void Success_within_timeout(long rtt, int expected)
    {
        Assert.Equal(new PingOutcome(ProbeStatus.Success, (ushort)expected), PingSender.MapReply(IPStatus.Success, rtt, 1000));
    }

    [Fact]
    public void Late_success_counts_as_timeout()
    {
        Assert.Equal(new PingOutcome(ProbeStatus.Timeout, 0), PingSender.MapReply(IPStatus.Success, 1001, 1000));
    }

    [Theory]
    [InlineData(IPStatus.TimedOut, ProbeStatus.Timeout)]
    [InlineData(IPStatus.DestinationHostUnreachable, ProbeStatus.Unreachable)]
    [InlineData(IPStatus.DestinationNetworkUnreachable, ProbeStatus.Unreachable)]
    [InlineData(IPStatus.DestinationUnreachable, ProbeStatus.Unreachable)]
    [InlineData(IPStatus.TtlExpired, ProbeStatus.Unreachable)]
    [InlineData(IPStatus.DestinationProhibited, ProbeStatus.Unreachable)]
    [InlineData(IPStatus.HardwareError, ProbeStatus.NetworkUnavailable)]
    [InlineData((IPStatus)11050, ProbeStatus.NetworkUnavailable)]
    [InlineData(IPStatus.Unknown, ProbeStatus.Error)]
    [InlineData(IPStatus.PacketTooBig, ProbeStatus.Error)]
    public void Failure_statuses(IPStatus status, ProbeStatus expected)
    {
        Assert.Equal(new PingOutcome(expected, 0), PingSender.MapReply(status, 42, 1000));
    }

    [Fact]
    public void Exceptions_signalling_no_network()
    {
        Assert.Equal(ProbeStatus.NetworkUnavailable,
            PingSender.MapException(new PingException("x", new SocketException((int)SocketError.NetworkUnreachable))));
        Assert.Equal(ProbeStatus.NetworkUnavailable,
            PingSender.MapException(new PingException("x", new Win32Exception(1231))));
        Assert.Equal(ProbeStatus.Error, PingSender.MapException(new PingException("x", new InvalidOperationException())));
    }

    [Fact]
    public async Task Cancelled_or_disposed_sender_returns_error_without_throwing()
    {
        using var sender = new PingSender();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Equal(ProbeStatus.Error, (await sender.SendAsync(IPAddress.Loopback, 1000, 32, cts.Token)).Status);

        sender.Dispose();
        Assert.Equal(ProbeStatus.Error, (await sender.SendAsync(IPAddress.Loopback, 1000, 32, default)).Status);
    }

    /// <summary>Ping réel de la boucle locale, en parallèle : vérifie le pool d'instances.</summary>
    [Fact]
    public async Task Concurrent_loopback_pings_succeed_and_pool_is_reused()
    {
        using var sender = new PingSender();

        var first = await Task.WhenAll(Enumerable.Range(0, 10)
            .Select(_ => sender.SendAsync(IPAddress.Loopback, 1000, 32, default).AsTask()));
        Assert.All(first, o => Assert.Equal(ProbeStatus.Success, o.Status));
        Assert.InRange(sender.PooledCount, 1, PingSender.MaxPooledInstances);

        var pooled = sender.PooledCount;
        var second = await Task.WhenAll(Enumerable.Range(0, pooled)
            .Select(_ => sender.SendAsync(IPAddress.Loopback, 1000, 32, default).AsTask()));
        Assert.All(second, o => Assert.Equal(ProbeStatus.Success, o.Status));
        Assert.Equal(pooled, sender.PooledCount);
    }
}

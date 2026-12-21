using System.Net;
using System.Net.NetworkInformation;
using PacketWatch.Core.Classification;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;

namespace PacketWatch.Core.Tests.NetworkPath;

public class TtlPingSenderTests
{
    private static readonly IPAddress Target = IPAddress.Parse("8.8.8.8");
    private static readonly IPAddress Router = IPAddress.Parse("10.0.0.1");

    [Theory]
    [InlineData(IPStatus.TtlExpired)]
    [InlineData(IPStatus.TimeExceeded)]
    public void Router_reply_is_success_with_stopwatch_rtt(IPStatus status)
    {
        var o = TtlPingSender.Map(status, Router, Target, 12.4, 1000);
        Assert.Equal(new TtlPingOutcome(ProbeStatus.Success, Router, false, 12), o);
        Assert.True(o.IsSuccess);
    }

    [Fact]
    public void Destination_reply_is_flagged()
    {
        var o = TtlPingSender.Map(IPStatus.Success, Target, Target, 20.6, 1000);
        Assert.Equal(new TtlPingOutcome(ProbeStatus.Success, Target, true, 21), o);
    }

    [Fact]
    public void Ttl_expired_from_target_counts_as_destination() =>
        Assert.True(TtlPingSender.Map(IPStatus.TtlExpired, Target, Target, 1, 1000).IsDestination);

    [Fact]
    public void Silence_is_timeout_without_responder()
    {
        Assert.Equal(new TtlPingOutcome(ProbeStatus.Timeout, null, false, 0), TtlPingSender.Map(IPStatus.TimedOut, IPAddress.Any, Target, 1000, 1000));
        Assert.Null(TtlPingSender.Map(IPStatus.TtlExpired, IPAddress.IPv6Any, IPAddress.IPv6Loopback, 3, 1000).Responder);
    }

    [Fact]
    public void Late_reply_is_timeout() =>
        Assert.Equal(ProbeStatus.Timeout, TtlPingSender.Map(IPStatus.TtlExpired, Router, Target, 1001, 1000).Status);

    [Fact]
    public void Icmp_errors_keep_v1_mapping()
    {
        var o = TtlPingSender.Map(IPStatus.DestinationHostUnreachable, Router, Target, 3, 1000);
        Assert.Equal(ProbeStatus.Unreachable, o.Status);
        Assert.False(o.IsSuccess);
        Assert.Equal(ProbeStatus.NetworkUnavailable, TtlPingSender.Map(IPStatus.HardwareError, null, Target, 0, 1000).Status);
    }

    [Fact]
    public async Task Disposed_or_cancelled_sender_returns_error_without_throwing()
    {
        var sender = new TtlPingSender();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Equal(ProbeStatus.Error, (await sender.SendAsync(Target, 1, 100, 32, cts.Token)).Status);
        sender.Dispose();
        Assert.Equal(ProbeStatus.Error, (await sender.SendAsync(Target, 1, 100, 32, default)).Status);
    }
}

public class ReverseNameResolverTests
{
    private static readonly IPAddress A = IPAddress.Parse("10.0.0.1");

    [Fact]
    public async Task One_lookup_per_address_and_cached()
    {
        var calls = 0;
        var resolver = new ReverseNameResolver(2000, (a, _) => { Interlocked.Increment(ref calls); return Task.FromResult<string?>("box.lan."); });

        Assert.False(resolver.TryGetCached(A, out _));
        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => resolver.ResolveAsync(A, default).AsTask()));

        Assert.All(results, r => Assert.Equal("box.lan", r));
        Assert.Equal(1, calls);
        Assert.True(resolver.TryGetCached(A, out var name));
        Assert.Equal("box.lan", name);
    }

    [Fact]
    public async Task Failure_is_cached_as_null()
    {
        var calls = 0;
        var resolver = new ReverseNameResolver(2000, (_, _) => { calls++; throw new System.Net.Sockets.SocketException(11001); });

        Assert.Null(await resolver.ResolveAsync(A, default));
        Assert.Null(await resolver.ResolveAsync(A, default));
        Assert.Equal(1, calls);
        Assert.True(resolver.TryGetCached(A, out var name));
        Assert.Null(name);
    }

    [Fact]
    public async Task Timeout_gives_null()
    {
        var resolver = new ReverseNameResolver(50, async (_, ct) => { await Task.Delay(Timeout.Infinite, CancellationToken.None); return "never"; });
        Assert.Null(await resolver.ResolveAsync(A, default));
    }

    [Fact]
    public async Task Caller_cancellation_returns_null_and_lookup_continues()
    {
        var gate = new TaskCompletionSource<string?>();
        var resolver = new ReverseNameResolver(2000, (_, _) => gate.Task);
        using var cts = new CancellationTokenSource();
        var pending = resolver.ResolveAsync(A, cts.Token).AsTask();
        cts.Cancel();
        Assert.Null(await pending);

        gate.SetResult("late.example");
        Assert.Equal("late.example", await resolver.ResolveAsync(A, default));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("10.0.0.1")]
    [InlineData("192.168.1.1")]
    public void Address_like_names_are_ignored(string? name) => Assert.Null(ReverseNameResolver.Normalize(name, A));
}

public class HopSampleStoreTests
{
    private static HopSample S(int round, ProbeStatus status = ProbeStatus.Success) =>
        new(round, round * 1000, 5, status, status == ProbeStatus.Success ? SignalLevel.Good : SignalLevel.Lost, 0);

    [Fact]
    public void Rounds_start_at_first_round()
    {
        var store = new HopSampleStore(7);
        Assert.Equal((7, 7), (store.FirstRound, store.EndRound));

        store.Append(S(7));
        store.Append(S(8));

        Assert.Equal(9, store.EndRound);
        Assert.Equal(8, store[8].Round);
        Assert.Throws<ArgumentOutOfRangeException>(() => store[6]);
        Assert.Throws<ArgumentOutOfRangeException>(() => store[9]);
        Assert.Throws<ArgumentException>(() => store.Append(S(8)));
    }

    [Fact]
    public void Copy_is_bounded_to_first_round_and_spans_chunks()
    {
        var store = new HopSampleStore(3);
        for (var r = 3; r < 3 + HopSampleStore.ChunkSize + 10; r++)
        {
            store.Append(S(r));
        }

        var buffer = new HopSample[20];
        Assert.Equal(20, store.CopyTo(0, buffer));
        Assert.Equal(3, buffer[0].Round);

        Assert.Equal(20, store.CopyTo(HopSampleStore.ChunkSize - 10, buffer));
        Assert.Equal(Enumerable.Range(HopSampleStore.ChunkSize - 10, 20), buffer.Select(s => s.Round));
        Assert.Equal(0, store.CopyTo(store.EndRound, buffer));
    }

    [Fact]
    public void Gap_is_filled_with_pending_and_update_replaces()
    {
        var store = new HopSampleStore(0);
        store.Append(S(0));
        store.Append(S(3, ProbeStatus.Timeout));

        Assert.Equal(4, store.EndRound);
        Assert.Equal((ProbeStatus.Pending, SignalLevel.Pending, HopSample.NoResponder), (store[1].Status, store[1].Level, store[1].ResponderIndex));

        store.Update(store[3] with { Level = SignalLevel.Silent });
        Assert.Equal(SignalLevel.Silent, store[3].Level);
    }
}

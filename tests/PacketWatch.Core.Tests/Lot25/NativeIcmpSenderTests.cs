using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Tests.Probing;

namespace PacketWatch.Core.Tests.Lot25;

/// <summary>Faux de l'API ICMP native : réponse programmable, appels journalisés, handles comptés.</summary>
internal sealed class FakeIcmpApi : IIcmpApi
{
    private int _open;
    private int _opened;
    private int _concurrent;
    private int _maxConcurrent;

    public Func<IPAddress?, IPAddress, byte, NativeEchoReply> Reply { get; set; } =
        (_, _, _) => new NativeEchoReply(1, 0, 0, 7, null, 7.4);

    public ManualResetEventSlim? Gate { get; set; }
    public bool FailOpen { get; set; }
    public ConcurrentQueue<(IPAddress? Source, IPAddress Target, byte Ttl, int Timeout, int Size)> Calls { get; } = new();
    public int Opened => Volatile.Read(ref _opened);
    public int OpenHandles => Volatile.Read(ref _open);
    public int MaxConcurrent => Volatile.Read(ref _maxConcurrent);
    public List<AddressFamily> Families { get; } = [];

    public IIcmpHandle? Open(AddressFamily family)
    {
        if (FailOpen)
        {
            return null;
        }

        lock (Families)
        {
            Families.Add(family);
        }

        Interlocked.Increment(ref _opened);
        Interlocked.Increment(ref _open);
        return new Handle(this);
    }

    private sealed class Handle(FakeIcmpApi api) : IIcmpHandle
    {
        private int _disposed;

        public NativeEchoReply Send(IPAddress? source, IPAddress target, byte[] payload, byte ttl, int timeoutMs)
        {
            var now = Interlocked.Increment(ref api._concurrent);
            int max;
            while (now > (max = Volatile.Read(ref api._maxConcurrent))
                   && Interlocked.CompareExchange(ref api._maxConcurrent, now, max) != max)
            {
            }

            try
            {
                api.Calls.Enqueue((source, target, ttl, timeoutMs, payload.Length));
                api.Gate?.Wait(TimeSpan.FromSeconds(10));
                return api.Reply(source, target, ttl);
            }
            finally
            {
                Interlocked.Decrement(ref api._concurrent);
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Interlocked.Decrement(ref api._open);
            }
        }
    }
}

public class NativeIcmpSenderTests
{
    private static readonly IPAddress Target = IPAddress.Parse("8.8.8.8");
    private static readonly IPAddress Source = IPAddress.Parse("192.168.1.50");
    private static readonly IPAddress Hop = IPAddress.Parse("192.168.1.254");

    private readonly FakeIcmpApi _api = new();

    private NativeIcmpSender Create(IPAddress? source = null, bool dedicated = false) =>
        new(new SourceBinding(source ?? Source), _api, dedicated);

    private static NativeEchoReply Ok(uint rtt, IPAddress? from = null, double elapsed = 5) => new(1, 0, 0, rtt, from, elapsed);

    private static NativeEchoReply Status(uint status, IPAddress? from = null, double elapsed = 5) => new(1, 0, status, 0, from, elapsed);

    private static NativeEchoReply Win32(uint error) => new(0, error, 0, 0, null, 0);

    // ------------------------------------------------------------------ Ping du test

    [Fact]
    public async Task Success_uses_api_rtt_and_bound_source()
    {
        _api.Reply = (_, _, _) => Ok(12, Target, elapsed: 14.9);
        using var sender = Create();

        var outcome = await sender.SendAsync(Target, 1000, 32, CancellationToken.None);

        Assert.Equal(new PingOutcome(ProbeStatus.Success, 12), outcome);
        var call = Assert.Single(_api.Calls);
        Assert.Equal(Source, call.Source);
        Assert.Equal(Target, call.Target);
        Assert.Equal(NativeIcmpSender.DefaultTtl, call.Ttl);
        Assert.Equal(1000, call.Timeout);
        Assert.Equal(32, call.Size);
    }

    [Theory]
    [InlineData(11010u, ProbeStatus.Timeout)]
    [InlineData(11003u, ProbeStatus.Unreachable)]
    [InlineData(11002u, ProbeStatus.Unreachable)]
    [InlineData(11013u, ProbeStatus.Unreachable)]
    [InlineData(11050u, ProbeStatus.NetworkUnavailable)]
    [InlineData(11008u, ProbeStatus.NetworkUnavailable)]
    [InlineData(11011u, ProbeStatus.Error)]
    public void Ip_status_maps_like_dotnet(uint status, ProbeStatus expected)
    {
        Assert.Equal(expected, NativeIcmpSender.MapPing(Status(status), 1000).Status);
        Assert.Equal(PingSender.MapReply((IPStatus)(int)status, 0, 1000).Status, NativeIcmpSender.MapPing(Status(status), 1000).Status);
    }

    [Theory]
    [InlineData(1214u, ProbeStatus.NetworkUnavailable)]
    [InlineData(1231u, ProbeStatus.NetworkUnavailable)]
    [InlineData(1232u, ProbeStatus.NetworkUnavailable)]
    [InlineData(1222u, ProbeStatus.NetworkUnavailable)]
    [InlineData(10050u, ProbeStatus.NetworkUnavailable)]
    [InlineData(87u, ProbeStatus.Error)]
    [InlineData(5u, ProbeStatus.Error)]
    public void Win32_errors_without_reply_are_mapped(uint error, ProbeStatus expected) =>
        Assert.Equal(new PingOutcome(expected, 0), NativeIcmpSender.MapPing(Win32(error), 1000));

    [Fact]
    public async Task Source_missing_from_host_is_network_unavailable_never_a_timeout()
    {
        _api.Reply = (_, _, _) => Win32(NativeIcmpSender.ErrorInvalidNetName);
        using var sender = Create(IPAddress.Parse("10.255.255.1"));

        var outcome = await sender.SendAsync(Target, 1000, 32, CancellationToken.None);

        Assert.Equal(ProbeStatus.NetworkUnavailable, outcome.Status);
    }

    [Fact]
    public void Zero_return_with_ip_status_in_last_error_uses_it_when_buffer_is_empty()
    {
        var timedOut = new NativeEchoReply(0, 11010, 0, 0, null, 1000);
        Assert.Equal(ProbeStatus.Timeout, NativeIcmpSender.MapPing(timedOut, 1000).Status);

        var bufferStatus = new NativeEchoReply(0, 11010, 11013, 0, Hop, 3);
        Assert.Equal(ProbeStatus.Unreachable, NativeIcmpSender.MapPing(bufferStatus, 1000).Status);
    }

    [Fact]
    public void Late_success_is_a_loss()
    {
        Assert.Equal(ProbeStatus.Timeout, NativeIcmpSender.MapPing(Ok(1200), 1000).Status);
        Assert.Equal(new PingOutcome(ProbeStatus.Success, 1000), NativeIcmpSender.MapPing(Ok(1000), 1000));
    }

    [Fact]
    public void Api_failure_is_an_error()
    {
        Assert.Equal(ProbeStatus.Error, NativeIcmpSender.MapPing(NativeEchoReply.Failed, 1000).Status);
    }

    // ------------------------------------------------------------------ Ping à TTL

    [Fact]
    public async Task Ttl_expired_uses_stopwatch_rtt_and_responder()
    {
        _api.Reply = (_, _, ttl) => Status(11013, Hop, elapsed: 2.6); // RTT API = 0 (lot 24)
        ITtlPingSender sender = Create();

        var outcome = await sender.SendAsync(Target, 1, 1000, 32, CancellationToken.None);

        Assert.Equal(new TtlPingOutcome(ProbeStatus.Success, Hop, false, 3), outcome);
        Assert.Equal(1, Assert.Single(_api.Calls).Ttl);
        sender.Dispose();
    }

    [Fact]
    public async Task Ttl_success_from_destination_is_flagged()
    {
        _api.Reply = (_, _, _) => Ok(9, Target, elapsed: 9.2);
        using var sender = Create();

        var outcome = await ((ITtlPingSender)sender).SendAsync(Target, 30, 1000, 32, CancellationToken.None);

        Assert.True(outcome.IsDestination);
        Assert.Equal(Target, outcome.Responder);
        Assert.Equal(9, outcome.RttMs);
    }

    [Fact]
    public void Ttl_timeout_has_no_responder_even_if_buffer_has_one()
    {
        var outcome = NativeIcmpSender.MapTtl(new NativeEchoReply(0, 11010, 11010, 0, Hop, 1000), Target, 1000);
        Assert.Equal(new TtlPingOutcome(ProbeStatus.Timeout, null, false, 0), outcome);
    }

    [Fact]
    public void Ttl_card_lost_is_network_unavailable()
    {
        var outcome = NativeIcmpSender.MapTtl(Win32(1214), Target, 1000);
        Assert.Equal(ProbeStatus.NetworkUnavailable, outcome.Status);
        Assert.Null(outcome.Responder);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(300)]
    public async Task Ttl_is_clamped(int ttl)
    {
        using var sender = Create();
        await ((ITtlPingSender)sender).SendAsync(Target, ttl, 1000, 32, CancellationToken.None);
        Assert.Equal(ttl <= 0 ? 1 : 255, Assert.Single(_api.Calls).Ttl);
    }

    // ------------------------------------------------------------------ Source, familles

    [Fact]
    public async Task Binding_update_applies_to_next_sends()
    {
        var binding = new SourceBinding(Source);
        using var sender = new NativeIcmpSender(binding, _api, dedicatedThreads: false);
        await sender.SendAsync(Target, 1000, 32, CancellationToken.None);

        var renewed = IPAddress.Parse("192.168.1.9");
        Assert.True(binding.Update(renewed));
        Assert.False(binding.Update(renewed));
        await sender.SendAsync(Target, 1000, 32, CancellationToken.None);

        Assert.Equal([Source, renewed], _api.Calls.Select(c => c.Source));
        Assert.Equal(renewed, sender.SourceAddress);
    }

    [Fact]
    public async Task Source_family_mismatch_is_an_error_without_sending()
    {
        using var sender = Create(IPAddress.Parse("fe80::1%13"));
        var outcome = await sender.SendAsync(Target, 1000, 32, CancellationToken.None);
        Assert.Equal(ProbeStatus.Error, outcome.Status);
        Assert.Empty(_api.Calls);
    }

    [Fact]
    public async Task Ipv6_and_mapped_targets_open_the_right_family()
    {
        using var v6 = new NativeIcmpSender(new SourceBinding(IPAddress.Parse("2001:db8:a::8")), _api, false);
        await v6.SendAsync(IPAddress.Parse("2001:4860:4860::8888"), 1000, 32, CancellationToken.None);

        using var mapped = Create();
        await mapped.SendAsync(Target.MapToIPv6(), 1000, 32, CancellationToken.None);

        Assert.Equal([AddressFamily.InterNetworkV6, AddressFamily.InterNetwork], _api.Families);
        Assert.Equal(Target, _api.Calls.Last().Target);
    }

    [Fact]
    public async Task Automatic_source_is_passed_as_null()
    {
        using var sender = new NativeIcmpSender(new SourceBinding(), _api, false);
        await sender.SendAsync(Target, 1000, 32, CancellationToken.None);
        Assert.Null(Assert.Single(_api.Calls).Source);
        Assert.Null(sender.SourceAddress);
    }

    [Fact]
    public void Reports_native_implementation()
    {
        using var native = Create();
        using var dotnet = new PingSender();
        using var ttl = new TtlPingSender();
        Assert.Equal(PingImplementation.Native, native.Implementation);
        Assert.Equal(Source, native.SourceAddress);
        Assert.Equal(PingImplementation.DotNet, dotnet.Implementation);
        Assert.Null(dotnet.SourceAddress);
        Assert.Equal(PingImplementation.DotNet, ttl.Implementation);
        Assert.Null(ttl.SourceAddress);
    }

    // ------------------------------------------------------------------ Concurrence, robustesse

    [Fact]
    public async Task Concurrent_sends_use_one_handle_each_and_reuse_them()
    {
        _api.Gate = new ManualResetEventSlim(false);
        using var sender = Create(dedicated: true);

        var sends = Enumerable.Range(0, 8).Select(_ => sender.SendAsync(Target, 2000, 32, CancellationToken.None).AsTask()).ToArray();
        Wait.For(() => _api.Calls.Count == 8);
        Assert.Equal(8, _api.MaxConcurrent);
        _api.Gate.Set();
        var outcomes = await Task.WhenAll(sends);

        Assert.All(outcomes, o => Assert.Equal(ProbeStatus.Success, o.Status));
        Assert.Equal(8, _api.Opened);
        Wait.For(() => sender.PooledCount == 8);

        await sender.SendAsync(Target, 1000, 32, CancellationToken.None);
        Assert.Equal(8, _api.Opened); // handle du pool réutilisé
    }

    [Fact]
    public async Task Hung_call_is_a_timeout_and_its_handle_is_closed_later()
    {
        _api.Gate = new ManualResetEventSlim(false);
        using var sender = Create();

        var outcome = await sender.SendAsync(Target, 1, 32, CancellationToken.None); // délai 1 ms + garde 1 s

        Assert.Equal(ProbeStatus.Timeout, outcome.Status);
        Assert.Equal(1, _api.OpenHandles);
        _api.Gate.Set();
        Wait.For(() => _api.OpenHandles == 0);
        Assert.Equal(0, sender.PooledCount);
    }

    [Fact]
    public async Task Cancellation_returns_error_quickly()
    {
        _api.Gate = new ManualResetEventSlim(false);
        using var sender = Create();
        using var cts = new CancellationTokenSource();

        var send = sender.SendAsync(Target, 5000, 32, cts.Token).AsTask();
        Wait.For(() => !_api.Calls.IsEmpty);
        cts.Cancel();

        Assert.Equal(ProbeStatus.Error, (await send).Status);
        _api.Gate.Set();
        Wait.For(() => _api.OpenHandles == 0);
    }

    [Fact]
    public async Task Open_failure_and_disposed_sender_never_throw()
    {
        _api.FailOpen = true;
        var sender = Create();
        Assert.Equal(ProbeStatus.Error, (await sender.SendAsync(Target, 1000, 32, CancellationToken.None)).Status);

        _api.FailOpen = false;
        sender.Dispose();
        Assert.Equal(ProbeStatus.Error, (await sender.SendAsync(Target, 1000, 32, CancellationToken.None)).Status);
        Assert.Equal(ProbeStatus.Error, (await ((ITtlPingSender)sender).SendAsync(Target, 3, 1000, 32, CancellationToken.None)).Status);
        Assert.Empty(_api.Calls);
    }

    [Fact]
    public async Task Throwing_handle_becomes_an_error()
    {
        _api.Reply = (_, _, _) => throw new InvalidOperationException("boum");
        using var sender = Create();
        Assert.Equal(ProbeStatus.Error, (await sender.SendAsync(Target, 1000, 32, CancellationToken.None)).Status);
        Wait.For(() => _api.OpenHandles == 0); // handle défaillant fermé, pas remis au pool
    }

    [Fact]
    public async Task Dispose_closes_pooled_handles()
    {
        var sender = Create();
        await sender.SendAsync(Target, 1000, 32, CancellationToken.None);
        Wait.For(() => sender.PooledCount == 1);

        sender.Dispose();

        Assert.Equal(0, _api.OpenHandles);
        Assert.Equal(0, sender.PooledCount);
    }

    // ------------------------------------------------------------------ Lecture du tampon (disposition validée au lot 24)

    [Fact]
    public void Ipv4_reply_layout()
    {
        var buffer = new byte[40];
        Hop.GetAddressBytes().CopyTo(buffer, 0);
        BitConverter.GetBytes(11013u).CopyTo(buffer, 4);
        BitConverter.GetBytes(0u).CopyTo(buffer, 8);

        var (status, rtt, from) = WindowsIcmpApi.ReadIpv4Reply(buffer);

        Assert.Equal(11013u, status);
        Assert.Equal(0u, rtt);
        Assert.Equal(Hop, from);
        Assert.Equal(0xFE01A8C0u, WindowsIcmpApi.ToIpAddr(Hop)); // octets dans l'ordre du réseau
        Assert.Equal(0u, WindowsIcmpApi.ToIpAddr(null));
    }

    [Fact]
    public void Ipv6_reply_layout_and_sockaddr()
    {
        var gateway = IPAddress.Parse("fe80::6aa3:78ff:fe11:2233%13");
        var buffer = new byte[40];
        gateway.GetAddressBytes().CopyTo(buffer, 6);   // IPV6_ADDRESS_EX empaqueté : port 2 + flowinfo 4
        BitConverter.GetBytes(13u).CopyTo(buffer, 22);
        BitConverter.GetBytes(0u).CopyTo(buffer, 28);  // statut au décalage 28
        BitConverter.GetBytes(4u).CopyTo(buffer, 32);

        var (status, rtt, from) = WindowsIcmpApi.ReadIpv6Reply(buffer);
        Assert.Equal(0u, status);
        Assert.Equal(4u, rtt);
        Assert.Equal(gateway, from);

        var sockaddr = new byte[28];
        WindowsIcmpApi.WriteSockaddrIn6(sockaddr, gateway);
        Assert.Equal((short)AddressFamily.InterNetworkV6, BitConverter.ToInt16(sockaddr, 0));
        Assert.Equal(gateway.GetAddressBytes(), sockaddr[8..24]);
        Assert.Equal(13u, BitConverter.ToUInt32(sockaddr, 24));

        WindowsIcmpApi.WriteSockaddrIn6(sockaddr, null);
        Assert.All(sockaddr[2..], b => Assert.Equal(0, b));
    }

    [Fact]
    public void Real_api_is_unavailable_off_windows()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // mesuré sur le poste (V3Check, test 10 min)
        }

        Assert.Null(WindowsIcmpApi.Instance.Open(AddressFamily.InterNetwork));
        Assert.False(NativeIcmpSender.IsSupported);
    }
}

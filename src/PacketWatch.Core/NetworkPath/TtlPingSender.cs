using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using PacketWatch.Core.Probing;

namespace PacketWatch.Core.NetworkPath;

/// <summary>
/// Ping à TTL imposé via <see cref="Ping"/> + <see cref="PingOptions.Ttl"/> (§V2.2.1), sans droits administrateur.
/// Pool d'instances comme <see cref="PingSender"/> : une instance <see cref="Ping"/> par envoi en cours.
/// </summary>
/// <remarks>
/// Lot 11 : routeur → <c>TtlExpired</c> en IPv4 comme en IPv6 (<c>TimeExceeded</c> accepté aussi), destination → <c>Success</c>,
/// silence → <c>TimedOut</c> avec <c>0.0.0.0</c> / <c>::</c>. <c>RoundtripTime</c> vaut 0 sur les <c>TtlExpired</c> :
/// la latence est mesurée au <see cref="Stopwatch"/> pour tous les sauts. Ne lève jamais d'exception.
/// </remarks>
public sealed class TtlPingSender : ITtlPingSender, ISourceBoundSender
{
    /// <summary>Source choisie par la table de routage (« Automatique ») : jamais imposée. Ajouté au lot 25.</summary>
    public System.Net.IPAddress? SourceAddress => null;

    public PingImplementation Implementation => PingImplementation.DotNet;

    internal const int MaxPooledInstances = 32;

    private readonly ConcurrentBag<Ping> _pool = [];
    private readonly ConcurrentDictionary<int, byte[]> _buffers = new();
    private int _pooledCount;
    private volatile bool _disposed;

    public async ValueTask<TtlPingOutcome> SendAsync(IPAddress target, int ttl, int timeoutMs, int packetSize, CancellationToken cancellationToken)
    {
        if (_disposed || cancellationToken.IsCancellationRequested || target is null)
        {
            return new TtlPingOutcome(ProbeStatus.Error, null, false, 0);
        }

        var ping = Rent();
        using var guard = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        guard.CancelAfter(timeoutMs + PingSender.HangGuardMs);

        var reusable = true;
        var start = Stopwatch.GetTimestamp();
        try
        {
            var reply = await ping
                .SendPingAsync(target, TimeSpan.FromMilliseconds(timeoutMs), GetBuffer(packetSize),
                    new PingOptions(Math.Clamp(ttl, 1, 255), dontFragment: false), guard.Token)
                .ConfigureAwait(false);

            var outcome = Map(reply.Status, reply.Address, target, Stopwatch.GetElapsedTime(start).TotalMilliseconds, timeoutMs);
            return reply.Status == IPStatus.Success ? outcome with { ReplyTtl = reply.Options?.Ttl } : outcome;
        }
        catch (OperationCanceledException)
        {
            reusable = false;
            return cancellationToken.IsCancellationRequested
                ? new TtlPingOutcome(ProbeStatus.Error, null, false, 0)
                : new TtlPingOutcome(ProbeStatus.Timeout, null, false, 0);
        }
        catch (Exception ex)
        {
            var status = PingSender.MapException(ex);
            if (status == ProbeStatus.Error)
            {
                Trace.TraceError($"PacketWatch ping TTL {ttl} {target}: {ex}");
            }

            return new TtlPingOutcome(status, null, false, 0);
        }
        finally
        {
            Return(ping, reusable);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        while (_pool.TryTake(out var ping))
        {
            ping.Dispose();
        }

        Volatile.Write(ref _pooledCount, 0);
    }

    /// <summary>Traduit une réponse <see cref="Ping"/> à TTL imposé.</summary>
    internal static TtlPingOutcome Map(IPStatus status, IPAddress? address, IPAddress target, double elapsedMs, int timeoutMs)
    {
        var responder = address is null || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) ? null : address;

        if (status is IPStatus.Success or IPStatus.TtlExpired or IPStatus.TimeExceeded)
        {
            if (status == IPStatus.Success)
            {
                responder ??= target;
            }

            if (responder is null || elapsedMs > timeoutMs)
            {
                return new TtlPingOutcome(ProbeStatus.Timeout, null, false, 0);
            }

            var rtt = (ushort)Math.Clamp(Math.Round(elapsedMs), 0, ushort.MaxValue);
            var isDestination = status == IPStatus.Success || responder.Equals(target);
            return new TtlPingOutcome(ProbeStatus.Success, responder, isDestination, rtt);
        }

        if (status == IPStatus.TimedOut)
        {
            return new TtlPingOutcome(ProbeStatus.Timeout, null, false, 0);
        }

        return new TtlPingOutcome(PingSender.MapFailure(status), responder, false, 0);
    }

    private Ping Rent()
    {
        if (_pool.TryTake(out var ping))
        {
            Interlocked.Decrement(ref _pooledCount);
            return ping;
        }

        return new Ping();
    }

    private void Return(Ping ping, bool reusable)
    {
        if (!reusable || _disposed)
        {
            ping.Dispose();
            return;
        }

        if (Interlocked.Increment(ref _pooledCount) > MaxPooledInstances)
        {
            Interlocked.Decrement(ref _pooledCount);
            ping.Dispose();
            return;
        }

        _pool.Add(ping);
        if (_disposed && _pool.TryTake(out var late))
        {
            late.Dispose();
        }
    }

    private byte[] GetBuffer(int size) => _buffers.GetOrAdd(Math.Clamp(size, 0, 65500), static n =>
    {
        var buffer = new byte[n];
        for (var i = 0; i < n; i++)
        {
            buffer[i] = (byte)('a' + i % 23);
        }

        return buffer;
    });
}

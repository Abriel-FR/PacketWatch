using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace PacketWatch.Core.Probing;

/// <summary>
/// Envoi ICMP via <see cref="Ping"/> (dossier §5.1). Une instance de <see cref="Ping"/> ne supporte
/// qu'un envoi à la fois : chaque appel emprunte une instance au pool et la rend ensuite.
/// </summary>
/// <remarks>
/// Sous Windows, <see cref="Ping"/> repose sur <c>IcmpSendEcho2</c> : aucun droit administrateur requis.
/// Ne lève jamais d'exception ; toute erreur devient un <see cref="PingOutcome"/>.
/// </remarks>
public sealed class PingSender : IPingSender, ISourceBoundSender
{
    /// <summary>Source choisie par la table de routage (« Automatique ») : jamais imposée. Ajouté au lot 25.</summary>
    public System.Net.IPAddress? SourceAddress => null;

    public PingImplementation Implementation => PingImplementation.DotNet;

    /// <summary>Instances conservées au repos au-delà desquelles une instance rendue est libérée.</summary>
    internal const int MaxPooledInstances = 16;

    /// <summary>
    /// Marge au-delà du timeout avant abandon forcé d'un envoi qui ne rend pas la main
    /// (pile réseau bloquée, repli sur l'utilitaire <c>ping</c> sous Linux…).
    /// </summary>
    internal const int HangGuardMs = 1000;

    /// <summary>IP_GENERAL_FAILURE (11050), non défini dans <see cref="IPStatus"/> : typique d'un câble débranché.</summary>
    private const int IpGeneralFailure = 11050;

    private readonly ConcurrentBag<Ping> _pool = [];
    private readonly ConcurrentDictionary<int, byte[]> _buffers = new();
    private int _pooledCount;
    private volatile bool _disposed;

    /// <summary>Nombre d'instances au repos dans le pool (diagnostic).</summary>
    internal int PooledCount => Volatile.Read(ref _pooledCount);

    public async ValueTask<PingOutcome> SendAsync(IPAddress target, int timeoutMs, int packetSize, CancellationToken cancellationToken)
    {
        if (_disposed || cancellationToken.IsCancellationRequested)
        {
            return new PingOutcome(ProbeStatus.Error, 0);
        }

        var ping = Rent();
        using var guard = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        guard.CancelAfter(timeoutMs + HangGuardMs);

        var reusable = true;
        try
        {
            var reply = await ping
                .SendPingAsync(target, TimeSpan.FromMilliseconds(timeoutMs), GetBuffer(packetSize), options: null, guard.Token)
                .ConfigureAwait(false);

            return MapReply(reply.Status, reply.RoundtripTime, timeoutMs);
        }
        catch (OperationCanceledException)
        {
            // Instance potentiellement encore occupée : on ne la remet pas dans le pool.
            reusable = false;
            return cancellationToken.IsCancellationRequested
                ? new PingOutcome(ProbeStatus.Error, 0)
                : new PingOutcome(ProbeStatus.Timeout, 0);
        }
        catch (Exception ex)
        {
            var status = MapException(ex);
            if (status == ProbeStatus.Error)
            {
                Trace.TraceError($"PacketWatch ping {target}: {ex}");
            }

            return new PingOutcome(status, 0);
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

    /// <summary>Traduit une réponse <see cref="Ping"/> en issue (dossier §5.4 : tout échec s'affiche <c>X</c>).</summary>
    internal static PingOutcome MapReply(IPStatus status, long roundtripMs, int timeoutMs)
    {
        if (status == IPStatus.Success)
        {
            // Une réponse arrivée après le délai est une perte, quoi qu'en dise la pile.
            return roundtripMs > timeoutMs
                ? new PingOutcome(ProbeStatus.Timeout, 0)
                : new PingOutcome(ProbeStatus.Success, (ushort)Math.Clamp(roundtripMs, 0, ushort.MaxValue));
        }

        return new PingOutcome(MapFailure(status), 0);
    }

    internal static ProbeStatus MapFailure(IPStatus status) => status switch
    {
        IPStatus.TimedOut => ProbeStatus.Timeout,

        IPStatus.DestinationHostUnreachable
            or IPStatus.DestinationNetworkUnreachable
            or IPStatus.DestinationUnreachable
            or IPStatus.DestinationPortUnreachable
            or IPStatus.DestinationProtocolUnreachable
            or IPStatus.DestinationProhibited
            or IPStatus.DestinationScopeMismatch
            or IPStatus.BadRoute
            or IPStatus.TtlExpired
            or IPStatus.TimeExceeded
            or IPStatus.TtlReassemblyTimeExceeded
            or IPStatus.SourceQuench
            or IPStatus.ParameterProblem
            or IPStatus.IcmpError => ProbeStatus.Unreachable,

        IPStatus.HardwareError
            or IPStatus.NoResources => ProbeStatus.NetworkUnavailable,

        _ when (int)status == IpGeneralFailure => ProbeStatus.NetworkUnavailable,

        _ => ProbeStatus.Error,
    };

    /// <summary>Traduit une exception d'envoi : absence de réseau ou de route → réseau indisponible.</summary>
    internal static ProbeStatus MapException(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            switch (e)
            {
                case SocketException se when se.SocketErrorCode is SocketError.NetworkUnreachable
                    or SocketError.NetworkDown
                    or SocketError.HostUnreachable
                    or SocketError.AddressNotAvailable:
                    return ProbeStatus.NetworkUnavailable;

                // ERROR_NETWORK_UNREACHABLE, ERROR_HOST_UNREACHABLE, ERROR_NETWORK_NOT_AVAILABLE (WSAENETDOWN)
                case Win32Exception we when we.NativeErrorCode is 1231 or 1232 or 10050 or IpGeneralFailure:
                    return ProbeStatus.NetworkUnavailable;
            }
        }

        return ProbeStatus.Error;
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

        // Dispose concurrent : le pool vient peut-être d'être vidé.
        if (_disposed && _pool.TryTake(out var late))
        {
            late.Dispose();
        }
    }

    /// <summary>Charge utile identique à <c>ping.exe</c> : « abcdefghijklmnopqrstuvw » répété.</summary>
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

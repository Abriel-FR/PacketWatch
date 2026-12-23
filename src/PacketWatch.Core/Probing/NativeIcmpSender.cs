using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using PacketWatch.Core.NetworkPath;

namespace PacketWatch.Core.Probing;

/// <summary>
/// Envoi ICMP natif de Windows lié à une adresse source (plan V3 §A1, lot 25) : <c>IcmpSendEcho2Ex</c> en IPv4,
/// <c>Icmp6SendEcho2</c> en IPv6, sans droits administrateur. Sert au ping du test (<see cref="IPingSender"/>) et au ping
/// à TTL du chemin (<see cref="ITtlPingSender"/>) quand une carte est imposée.
/// </summary>
/// <remarks>
/// <para>Appels concurrents : un handle ICMP par envoi en cours (pool par famille). Chaque appel natif, synchrone, s'exécute
/// sur un thread dédié (jamais sur le pool de threads : 30 envois simultanés en découverte du chemin ne doivent pas l'affamer).
/// Un appel qui ne rend pas la main au-delà de timeout + <see cref="PingSender.HangGuardMs"/> est abandonné (perte) ;
/// son handle est fermé par le thread quand l'appel se termine.</para>
/// <para>Traduction : <c>IP_STATUS</c> = valeurs de <see cref="IPStatus"/> → mêmes règles que l'envoi .NET
/// (<see cref="PingSender.MapReply"/>, <see cref="TtlPingSender.Map"/>). RTT du ping : valeur de l'API (comme <c>Ping</c>) ;
/// RTT du ping à TTL : <see cref="Stopwatch"/> (l'API rend 0 sur les <c>TtlExpired</c>, mesure du lot 24).
/// Erreur Win32 1214 (<c>ERROR_INVALID_NETNAME</c> : adresse source absente du poste, carte perdue) et absences de réseau
/// → <see cref="ProbeStatus.NetworkUnavailable"/>, jamais un timeout. Ne lève jamais d'exception.</para>
/// </remarks>
public sealed class NativeIcmpSender : IPingSender, ITtlPingSender, ISourceBoundSender
{
    internal const int MaxPooledHandlesPerFamily = 32;

    /// <summary><c>ERROR_INVALID_NETNAME</c> : adresse source portée par aucune carte (carte retirée, désactivée, adresse changée).</summary>
    internal const uint ErrorInvalidNetName = 1214;

    /// <summary>TTL des pings du test (valeur par défaut de Windows).</summary>
    internal const byte DefaultTtl = 128;

    private readonly SourceBinding _binding;
    private readonly IIcmpApi _api;
    private readonly bool _dedicatedThreads;
    private readonly ConcurrentBag<IIcmpHandle> _pool4 = [];
    private readonly ConcurrentBag<IIcmpHandle> _pool6 = [];
    private readonly ConcurrentDictionary<int, byte[]> _buffers = new();
    private int _pooled4;
    private int _pooled6;
    private volatile bool _disposed;

    /// <summary>Envoi lié à une adresse source fixe (<c>null</c> = choix du système).</summary>
    public NativeIcmpSender(IPAddress? source)
        : this(new SourceBinding(source))
    {
    }

    /// <summary>Envoi lié à une source partagée, mise à jour par la session (changement d'adresse de la carte).</summary>
    public NativeIcmpSender(SourceBinding binding)
        : this(binding, WindowsIcmpApi.Instance, dedicatedThreads: true)
    {
    }

    /// <summary>Constructeur de test : API substituée ; <paramref name="dedicatedThreads"/> faux = exécution sur le pool.</summary>
    internal NativeIcmpSender(SourceBinding binding, IIcmpApi api, bool dedicatedThreads)
    {
        _binding = binding ?? throw new ArgumentNullException(nameof(binding));
        _api = api ?? throw new ArgumentNullException(nameof(api));
        _dedicatedThreads = dedicatedThreads;
    }

    /// <summary>Vrai si l'envoi natif est utilisable sur cette plateforme (Windows).</summary>
    public static bool IsSupported => OperatingSystem.IsWindows();

    public IPAddress? SourceAddress => _binding.Address;

    public PingImplementation Implementation => PingImplementation.Native;

    /// <summary>Handles au repos (diagnostic).</summary>
    internal int PooledCount => Volatile.Read(ref _pooled4) + Volatile.Read(ref _pooled6);

    /// <inheritdoc cref="IPingSender.SendAsync"/>
    public async ValueTask<PingOutcome> SendAsync(IPAddress target, int timeoutMs, int packetSize, CancellationToken cancellationToken)
    {
        var call = await CallAsync(target, DefaultTtl, timeoutMs, packetSize, cancellationToken).ConfigureAwait(false);
        return call.Kind switch
        {
            CallKind.Done => MapPing(call.Reply, timeoutMs),
            CallKind.Hung => new PingOutcome(ProbeStatus.Timeout, 0),
            _ => new PingOutcome(ProbeStatus.Error, 0),
        };
    }

    /// <inheritdoc cref="ITtlPingSender.SendAsync"/>
    public async ValueTask<TtlPingOutcome> SendAsync(IPAddress target, int ttl, int timeoutMs, int packetSize, CancellationToken cancellationToken)
    {
        var call = await CallAsync(target, (byte)Math.Clamp(ttl, 1, 255), timeoutMs, packetSize, cancellationToken).ConfigureAwait(false);
        return call.Kind switch
        {
            CallKind.Done => MapTtl(call.Reply, target, timeoutMs),
            CallKind.Hung => new TtlPingOutcome(ProbeStatus.Timeout, null, false, 0),
            _ => new TtlPingOutcome(ProbeStatus.Error, null, false, 0),
        };
    }

    public void Dispose()
    {
        _disposed = true;
        Drain(_pool4, ref _pooled4);
        Drain(_pool6, ref _pooled6);
    }

    // ------------------------------------------------------------------ Traduction (pure, testée sans Windows)

    /// <summary>
    /// Issue d'un appel natif : erreur Win32 immédiate (pas de réponse lisible) ou <c>IP_STATUS</c> à traduire.
    /// </summary>
    internal static (IPStatus? Status, ProbeStatus? Failure) Interpret(in NativeEchoReply reply)
    {
        if (reply.ReturnValue == 0 && reply.LastError < 11000)
        {
            return (null, MapWin32(reply.LastError));
        }

        if (reply.ReturnValue == 0 && reply.LastError == NativeEchoReply.ApiFailure)
        {
            return (null, ProbeStatus.Error);
        }

        var status = reply.ReturnValue == 0 && reply.Status == 0 ? reply.LastError : reply.Status;
        return ((IPStatus)(int)status, null);
    }

    /// <summary>Erreurs Win32 rendues sans réponse : absence de carte ou de réseau → réseau indisponible ; le reste → erreur.</summary>
    internal static ProbeStatus MapWin32(uint code) => code switch
    {
        ErrorInvalidNetName => ProbeStatus.NetworkUnavailable,  // source absente du poste (lot 24)
        1231 or 1232 => ProbeStatus.NetworkUnavailable,         // ERROR_NETWORK_UNREACHABLE, ERROR_HOST_UNREACHABLE
        1222 => ProbeStatus.NetworkUnavailable,                 // ERROR_NO_NETWORK
        10050 or 10051 => ProbeStatus.NetworkUnavailable,       // WSAENETDOWN, WSAENETUNREACH
        _ => ProbeStatus.Error,
    };

    internal static PingOutcome MapPing(in NativeEchoReply reply, int timeoutMs)
    {
        var (status, failure) = Interpret(reply);
        if (failure is { } f)
        {
            return new PingOutcome(f, 0);
        }

        return PingSender.MapReply(status!.Value, reply.RoundTripMs, timeoutMs);
    }

    internal static TtlPingOutcome MapTtl(in NativeEchoReply reply, IPAddress target, int timeoutMs)
    {
        var (status, failure) = Interpret(reply);
        if (failure is { } f)
        {
            return new TtlPingOutcome(f, null, false, 0);
        }

        var from = status == IPStatus.TimedOut ? null : reply.From;
        var outcome = TtlPingSender.Map(status!.Value, from, target, reply.ElapsedMs, timeoutMs);
        return status == IPStatus.Success ? outcome with { ReplyTtl = reply.ReplyTtl } : outcome;
    }

    // ------------------------------------------------------------------ Envoi

    private enum CallKind
    {
        Done,
        Hung,
        Failed,
    }

    private readonly record struct CallResult(CallKind Kind, NativeEchoReply Reply);

    private async ValueTask<CallResult> CallAsync(IPAddress target, byte ttl, int timeoutMs, int packetSize, CancellationToken cancellationToken)
    {
        if (_disposed || cancellationToken.IsCancellationRequested || target is null)
        {
            return new CallResult(CallKind.Failed, default);
        }

        if (target.IsIPv4MappedToIPv6)
        {
            target = target.MapToIPv4();
        }

        var family = target.AddressFamily;
        var source = _binding.Address;
        if (family is not (AddressFamily.InterNetwork or AddressFamily.InterNetworkV6)
            || (source is not null && source.AddressFamily != family))
        {
            return new CallResult(CallKind.Failed, default);
        }

        var handle = Rent(family);
        if (handle is null)
        {
            return new CallResult(CallKind.Failed, default);
        }

        var lease = new Lease(this, handle, family);
        var payload = GetBuffer(packetSize);
        var timeout = Math.Max(1, timeoutMs);
        Task<NativeEchoReply> work;
        try
        {
            work = _dedicatedThreads
                ? Task.Factory.StartNew(() => lease.Run(source, target, payload, ttl, timeout),
                    CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)
                : Task.Run(() => lease.Run(source, target, payload, ttl, timeout), CancellationToken.None);
        }
        catch (Exception ex)
        {
            Trace.TraceError($"PacketWatch ICMP natif {target} : {ex}");
            lease.Abandon();
            return new CallResult(CallKind.Failed, default);
        }

        try
        {
            var reply = await work.WaitAsync(TimeSpan.FromMilliseconds(timeout + PingSender.HangGuardMs), cancellationToken)
                .ConfigureAwait(false);
            return new CallResult(CallKind.Done, reply);
        }
        catch (TimeoutException)
        {
            lease.Abandon();
            return new CallResult(CallKind.Hung, default);
        }
        catch (OperationCanceledException)
        {
            lease.Abandon();
            return new CallResult(CallKind.Failed, default);
        }
        catch (Exception ex)
        {
            Trace.TraceError($"PacketWatch ICMP natif {target} : {ex}");
            lease.Abandon();
            return new CallResult(CallKind.Failed, default);
        }
    }

    /// <summary>
    /// Prêt d'un handle à un appel : rendu au pool par le thread d'envoi quand l'appel se termine, ou fermé si l'appelant
    /// a abandonné entre-temps (délai dépassé, annulation).
    /// </summary>
    private sealed class Lease(NativeIcmpSender owner, IIcmpHandle handle, AddressFamily family)
    {
        private const int Running = 0;
        private const int Finished = 1;
        private const int Abandoned = 2;
        private int _state;

        public NativeEchoReply Run(IPAddress? source, IPAddress target, byte[] payload, byte ttl, int timeoutMs)
        {
            NativeEchoReply reply;
            var reusable = true;
            try
            {
                reply = handle.Send(source, target, payload, ttl, timeoutMs);
            }
            catch (Exception ex)
            {
                Trace.TraceError($"PacketWatch ICMP natif {target} : {ex}");
                reply = NativeEchoReply.Failed;
                reusable = false;
            }

            if (Interlocked.CompareExchange(ref _state, Finished, Running) == Running && reusable)
            {
                owner.Return(handle, family);
            }
            else
            {
                DisposeQuietly(handle);
            }

            return reply;
        }

        /// <summary>L'appelant n'attend plus : le handle sera fermé à la fin de l'appel (ou tout de suite s'il est fini).</summary>
        public void Abandon() => Interlocked.CompareExchange(ref _state, Abandoned, Running);
    }

    private IIcmpHandle? Rent(AddressFamily family)
    {
        var pool = family == AddressFamily.InterNetworkV6 ? _pool6 : _pool4;
        if (pool.TryTake(out var handle))
        {
            if (family == AddressFamily.InterNetworkV6)
            {
                Interlocked.Decrement(ref _pooled6);
            }
            else
            {
                Interlocked.Decrement(ref _pooled4);
            }

            return handle;
        }

        try
        {
            return _api.Open(family);
        }
        catch (Exception ex)
        {
            Trace.TraceError($"PacketWatch ICMP natif : ouverture {family} : {ex}");
            return null;
        }
    }

    private void Return(IIcmpHandle handle, AddressFamily family)
    {
        if (_disposed)
        {
            DisposeQuietly(handle);
            return;
        }

        var v6 = family == AddressFamily.InterNetworkV6;
        var pool = v6 ? _pool6 : _pool4;
        ref var count = ref v6 ? ref _pooled6 : ref _pooled4;
        if (Interlocked.Increment(ref count) > MaxPooledHandlesPerFamily)
        {
            Interlocked.Decrement(ref count);
            DisposeQuietly(handle);
            return;
        }

        pool.Add(handle);

        // Dispose concurrent : le pool vient peut-être d'être vidé.
        if (_disposed && pool.TryTake(out var late))
        {
            DisposeQuietly(late);
        }
    }

    private static void Drain(ConcurrentBag<IIcmpHandle> pool, ref int count)
    {
        while (pool.TryTake(out var handle))
        {
            DisposeQuietly(handle);
        }

        Volatile.Write(ref count, 0);
    }

    private static void DisposeQuietly(IIcmpHandle handle)
    {
        try
        {
            handle.Dispose();
        }
        catch (Exception ex)
        {
            Trace.TraceError($"PacketWatch ICMP natif : fermeture : {ex}");
        }
    }

    /// <summary>Charge utile identique à <c>ping.exe</c> et à <see cref="PingSender"/> : « abcdefghijklmnopqrstuvw » répété.</summary>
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

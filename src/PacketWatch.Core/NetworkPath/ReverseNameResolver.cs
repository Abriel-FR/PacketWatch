using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;

namespace PacketWatch.Core.NetworkPath;

/// <summary>
/// DNS inverse (PTR) avec cache (§V2.2.1) : une requête par adresse, délai borné, échecs mis en cache.
/// Thread-safe, ne lève jamais d'exception.
/// </summary>
public sealed class ReverseNameResolver : IReverseNameResolver
{
    private readonly ConcurrentDictionary<IPAddress, Lazy<Task<string?>>> _cache = new();
    private readonly Func<IPAddress, CancellationToken, Task<string?>> _lookup;
    private readonly int _timeoutMs;

    /// <param name="timeoutMs">Délai par adresse (§V2.2.1 : 2 s).</param>
    /// <param name="lookup">Requête PTR ; <c>null</c> = <see cref="Dns.GetHostEntryAsync(string, CancellationToken)"/> (substituable en test).</param>
    public ReverseNameResolver(int timeoutMs = 2000, Func<IPAddress, CancellationToken, Task<string?>>? lookup = null)
    {
        _timeoutMs = Math.Max(1, timeoutMs);
        _lookup = lookup ?? DefaultLookupAsync;
    }

    public async ValueTask<string?> ResolveAsync(IPAddress address, CancellationToken cancellationToken)
    {
        if (address is null)
        {
            return null;
        }

        var task = _cache.GetOrAdd(address, a => new Lazy<Task<string?>>(() => LookupAsync(a))).Value;
        try
        {
            return await task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return null; // annulation de l'appelant : la requête continue et reste en cache
        }
    }

    public bool TryGetCached(IPAddress address, out string? name)
    {
        name = null;
        if (address is null || !_cache.TryGetValue(address, out var lazy) || !lazy.IsValueCreated)
        {
            return false;
        }

        var task = lazy.Value;
        if (!task.IsCompleted)
        {
            return false;
        }

        name = task.IsCompletedSuccessfully ? task.Result : null;
        return true;
    }

    private async Task<string?> LookupAsync(IPAddress address)
    {
        await Task.Yield();
        using var timeout = new CancellationTokenSource(_timeoutMs);
        try
        {
            var name = await _lookup(address, timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
            return Normalize(name, address);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (ex is not OperationCanceledException and not System.Net.Sockets.SocketException)
            {
                Trace.TraceWarning($"PacketWatch DNS inverse {address}: {ex.Message}");
            }

            return null;
        }
    }

    internal static string? Normalize(string? name, IPAddress address)
    {
        name = name?.Trim().TrimEnd('.');
        if (string.IsNullOrEmpty(name)
            || string.Equals(name, address.ToString(), StringComparison.OrdinalIgnoreCase)
            || IPAddress.TryParse(name, out _))
        {
            return null;
        }

        return name;
    }

    private static async Task<string?> DefaultLookupAsync(IPAddress address, CancellationToken cancellationToken)
    {
        var entry = await Dns.GetHostEntryAsync(address.ToString(), cancellationToken).ConfigureAwait(false);
        return entry.HostName;
    }
}

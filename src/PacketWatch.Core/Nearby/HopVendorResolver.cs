using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;

namespace PacketWatch.Core.Nearby;

/// <summary>
/// Fabricant d'un équipement du chemin d'après la table des voisins (saut 1, §V2.2.1 « Nom »).
/// Thread-safe, sans attente, ne lève jamais d'exception.
/// </summary>
public interface IHopVendorResolver
{
    /// <summary>
    /// Fabricant déjà connu, ou <c>null</c> (inconnu, absent de la table, adresse aléatoire, lecture en cours).
    /// La première demande pour une adresse lance la lecture en tâche de fond.
    /// </summary>
    string? GetVendor(IPAddress address);
}

/// <summary>
/// <see cref="IHopVendorResolver"/> sur <see cref="INeighborTable"/> et <see cref="IMacVendorLookup"/>, avec cache par adresse.
/// Une adresse absente de la table est relue au plus toutes les <see cref="RetryAfter"/>.
/// </summary>
public sealed class NeighborVendorResolver : IHopVendorResolver
{
    /// <summary>Délai avant de relire la table pour une adresse non trouvée.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(30);

    private readonly INeighborTable _table;
    private readonly IMacVendorLookup _vendors;
    private readonly TimeProvider _time;
    private readonly bool _background;
    private readonly ConcurrentDictionary<string, (string? Vendor, long CheckedAt)> _cache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _inFlight = new(StringComparer.Ordinal);

    public NeighborVendorResolver(INeighborTable table, IMacVendorLookup vendors, TimeProvider? timeProvider = null)
        : this(table, vendors, timeProvider, background: true)
    {
    }

    /// <summary>Tests : <paramref name="background"/> à <c>false</c>, la lecture est faite pendant l'appel.</summary>
    internal NeighborVendorResolver(INeighborTable table, IMacVendorLookup vendors, TimeProvider? timeProvider, bool background)
    {
        _table = table ?? throw new ArgumentNullException(nameof(table));
        _vendors = vendors ?? throw new ArgumentNullException(nameof(vendors));
        _time = timeProvider ?? TimeProvider.System;
        _background = background;
    }

    public string? GetVendor(IPAddress address)
    {
        if (address is null)
        {
            return null;
        }

        var key = NearbyAddress.Key(address);
        var known = _cache.TryGetValue(key, out var entry);
        if (known && (entry.Vendor is not null || _time.GetElapsedTime(entry.CheckedAt) < RetryAfter))
        {
            return entry.Vendor;
        }

        if (_inFlight.TryAdd(key, 0))
        {
            if (_background)
            {
                _ = Task.Run(() => Refresh(key, address));
            }
            else
            {
                Refresh(key, address);
                return _cache.TryGetValue(key, out entry) ? entry.Vendor : null;
            }
        }

        return known ? entry.Vendor : null;
    }

    private void Refresh(string key, IPAddress address)
    {
        try
        {
            var match = _table.GetEntries().FirstOrDefault(e => NearbyAddress.Same(e.Address, address));
            var vendor = match is null ? null : _vendors.Lookup(match.Mac).Vendor;
            _cache[key] = (vendor, _time.GetTimestamp());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceError("PacketWatch : fabricant du saut {0} : {1}", address, ex);
            _cache[key] = (null, _time.GetTimestamp());
        }
        finally
        {
            _inFlight.TryRemove(key, out _);
        }
    }
}

using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using PacketWatch.Core.Classification;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Routing;

namespace PacketWatch.Core.Nearby;

/// <summary>
/// Relevé des cibles à tester (§V2.4.1) : interface routée vers la référence (<see cref="IRouteResolver"/>),
/// ses passerelles / DNS / DHCP, la table des voisins de cette interface (regroupée par MAC), puis les repères Internet.
/// Interfaces sans adresse unicast (filtres WFP/QoS, WAN Miniport) ignorées. Ne lève jamais d'exception.
/// </summary>
public sealed class NearbyTargetsProvider : INearbyTargetsProvider
{
    private readonly IRouteResolver _routes;
    private readonly INeighborTable _neighbors;
    private readonly IMacVendorLookup _vendors;
    private readonly IReverseNameResolver? _names;
    private readonly ISignalClassifier _classifier;
    private readonly TimeProvider _time;
    private readonly int _reverseDnsTimeoutMs;
    private readonly Func<RouteInfo, InterfaceConfig?> _interfaces;

    /// <param name="routes">Résolution de la route vers la référence.</param>
    /// <param name="neighbors">Table des voisins.</param>
    /// <param name="vendors">Base des fabricants.</param>
    /// <param name="names">DNS inverse (partagé avec le chemin) ; <c>null</c> = pas de noms.</param>
    /// <param name="classifier">Profil de chaque cible ; <c>null</c> = <see cref="SignalClassifier.Instance"/>.</param>
    /// <param name="timeProvider">Horloge (instant du relevé).</param>
    /// <param name="reverseDnsTimeoutMs">Attente maximale des noms (§V2.2.1 : 2 s).</param>
    public NearbyTargetsProvider(
        IRouteResolver routes,
        INeighborTable neighbors,
        IMacVendorLookup vendors,
        IReverseNameResolver? names = null,
        ISignalClassifier? classifier = null,
        TimeProvider? timeProvider = null,
        int reverseDnsTimeoutMs = 2000)
        : this(routes, neighbors, vendors, names, classifier, timeProvider, reverseDnsTimeoutMs, ReadInterface)
    {
    }

    /// <summary>Tests : configuration d'interface substituée.</summary>
    internal NearbyTargetsProvider(
        IRouteResolver routes,
        INeighborTable neighbors,
        IMacVendorLookup vendors,
        IReverseNameResolver? names,
        ISignalClassifier? classifier,
        TimeProvider? timeProvider,
        int reverseDnsTimeoutMs,
        Func<RouteInfo, InterfaceConfig?> interfaces)
    {
        _routes = routes ?? throw new ArgumentNullException(nameof(routes));
        _neighbors = neighbors ?? throw new ArgumentNullException(nameof(neighbors));
        _vendors = vendors ?? throw new ArgumentNullException(nameof(vendors));
        _names = names;
        _classifier = classifier ?? SignalClassifier.Instance;
        _time = timeProvider ?? TimeProvider.System;
        _reverseDnsTimeoutMs = Math.Max(1, reverseDnsTimeoutMs);
        _interfaces = interfaces;
    }

    public async Task<NearbyTargetsSnapshot> GetTargetsAsync(IPAddress? reference, CancellationToken cancellationToken)
    {
        var landmarks = NearbyTargetDefaults.InternetLandmarks;
        RouteInfo? route = null;
        List<NearbyTarget> targets;
        try
        {
            route = _routes.Resolve(reference ?? landmarks[0]);
            var config = route is null ? null : _interfaces(route);
            var neighbors = config is null
                ? []
                : _neighbors.GetEntries().Where(e => config.Indexes.Contains(e.InterfaceIndex)).ToArray();
            targets = NearbyTargetBuilder.Build(config, neighbors, landmarks, _vendors, _classifier);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceError("PacketWatch : relevé des cibles : {0}", ex);
            targets = NearbyTargetBuilder.Build(null, [], landmarks, _vendors, _classifier);
        }

        if (_names is not null && targets.Count > 0)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(_reverseDnsTimeoutMs);
            var lookups = targets.Select(t => SafeResolveAsync(t.Address, cts.Token)).ToArray();
            var names = await Task.WhenAll(lookups).ConfigureAwait(false);
            for (var i = 0; i < targets.Count; i++)
            {
                if (names[i] is { } name)
                {
                    targets[i] = targets[i] with { HostName = name };
                }
            }
        }

        return new NearbyTargetsSnapshot(_time.GetLocalNow(), route, targets);
    }

    private async Task<string?> SafeResolveAsync(IPAddress address, CancellationToken token)
    {
        try
        {
            return await _names!.ResolveAsync(address, token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Interface portant l'IP source de la route ; celles sans adresse unicast sont ignorées (lot 11).</summary>
    private static InterfaceConfig? ReadInterface(RouteInfo route)
    {
        NetworkInterface[] all;
        try
        {
            all = NetworkInterface.GetAllNetworkInterfaces();
        }
        catch (NetworkInformationException)
        {
            return null;
        }

        foreach (var nic in all)
        {
            try
            {
                var props = nic.GetIPProperties();
                var unicast = props.UnicastAddresses.Select(u => u.Address).ToArray();
                if (unicast.Length == 0 || !unicast.Any(a => NearbyAddress.Same(a, route.SourceAddress)))
                {
                    continue;
                }

                var indexes = new HashSet<int>();
                TryAdd(indexes, () => props.GetIPv4Properties()?.Index);
                TryAdd(indexes, () => props.GetIPv6Properties()?.Index);

                var gateways = Safe(() => props.GatewayAddresses.Select(g => g.Address));
                var dns = Safe(() => props.DnsAddresses);
                var dhcp = OperatingSystem.IsWindows() ? ReadDhcp(props) : [];
                return new InterfaceConfig(nic.Name, indexes, gateways, dns, dhcp);
            }
            catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException or InvalidOperationException)
            {
                // Pseudo-interface ou interface disparue pendant l'énumération.
            }
        }

        return null;
    }

    /// <summary>Serveurs DHCP : exposés sous Windows seulement (lot 11).</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static IPAddress[] ReadDhcp(IPInterfaceProperties props)
    {
        try
        {
            return props.DhcpServerAddresses.ToArray();
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException or InvalidOperationException)
        {
            return [];
        }
    }

    private static void TryAdd(HashSet<int> set, Func<int?> read)
    {
        try
        {
            if (read() is { } index)
            {
                set.Add(index);
            }
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException or InvalidOperationException)
        {
        }
    }

    private static IPAddress[] Safe(Func<IEnumerable<IPAddress>> read)
    {
        try
        {
            return read().ToArray();
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException or InvalidOperationException)
        {
            return [];
        }
    }
}

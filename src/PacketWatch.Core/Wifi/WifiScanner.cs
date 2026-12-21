using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using PacketWatch.Core.Nearby;

namespace PacketWatch.Core.Wifi;

/// <summary>
/// Analyse des réseaux Wi-Fi à proximité par <c>wlanapi.dll</c> (§V2.4.2). Information uniquement.
/// Handle et mémoire de l'API libérés sur tous les chemins ; ne lève jamais d'exception : toute indisponibilité
/// (pas de carte, service arrêté ou absent, localisation refusée, Linux) passe par <see cref="WifiScanResult.Availability"/>.
/// </summary>
public sealed class WifiScanner : IWifiScanner
{
    /// <summary><c>ERROR_ACCESS_DENIED</c> : autorisation de localisation refusée (hypothèse du lot 11).</summary>
    internal const uint ErrorAccessDenied = 5;

    /// <summary><c>ERROR_SERVICE_DOES_NOT_EXIST</c>.</summary>
    internal const uint ErrorServiceDoesNotExist = 1060;

    /// <summary><c>ERROR_SERVICE_NOT_ACTIVE</c> : WlanSvc arrêté (mesuré au lot 11).</summary>
    internal const uint ErrorServiceNotActive = 1062;

    /// <summary>Attente maximale de la fin d'un balayage (« Actualiser »).</summary>
    public static TimeSpan ScanTimeout { get; } = TimeSpan.FromSeconds(10);

    private readonly IMacVendorLookup _vendors;
    private readonly IWifiElementParser _parser;
    private readonly IWifiChannelAnalyzer _channels;
    private readonly TimeProvider _time;
    private readonly Func<IWlanApi> _api;
    private readonly Func<bool> _supported;
    private readonly Func<bool> _hasWirelessAdapter;
    private readonly Func<Guid, AdapterInfo> _adapter;

    /// <summary>Câblage par défaut : base des fabricants partagée (<see cref="NearbyDefaults.MacVendors"/>).</summary>
    public WifiScanner()
        : this(NearbyDefaults.MacVendors)
    {
    }

    public WifiScanner(IMacVendorLookup vendors, IWifiElementParser? parser = null, IWifiChannelAnalyzer? channels = null, TimeProvider? timeProvider = null)
        : this(vendors, parser, channels, timeProvider, () => new NativeWlanApi(), OperatingSystem.IsWindows, HasWirelessAdapter, SystemAdapter)
    {
    }

    /// <summary>Tests : API, plateforme et cartes substituées.</summary>
    internal WifiScanner(
        IMacVendorLookup vendors,
        IWifiElementParser? parser,
        IWifiChannelAnalyzer? channels,
        TimeProvider? timeProvider,
        Func<IWlanApi> api,
        Func<bool> supported,
        Func<bool> hasWirelessAdapter,
        Func<Guid, AdapterInfo> adapter)
    {
        _vendors = vendors;
        _parser = parser ?? WifiElementParser.Instance;
        _channels = channels ?? WifiChannelAnalyzer.Instance;
        _time = timeProvider ?? TimeProvider.System;
        _api = api;
        _supported = supported;
        _hasWirelessAdapter = hasWirelessAdapter;
        _adapter = adapter;
    }

    /// <summary>Nom affiché et passerelle de l'interface réseau correspondant à une carte Wi-Fi.</summary>
    internal readonly record struct AdapterInfo(string? Name, IPAddress? Gateway);

    public async Task<WifiScanResult> ScanAsync(bool refresh, CancellationToken cancellationToken)
    {
        try
        {
            if (!_supported())
            {
                return WifiScanResult.Unavailable(WifiAvailability.UnsupportedPlatform, _time.GetLocalNow());
            }

            return await Task.Run(() => Scan(refresh, cancellationToken), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceError("PacketWatch : analyse Wi-Fi : {0}", ex);
            return WifiScanResult.Unavailable(WifiAvailability.Failed, _time.GetLocalNow());
        }
    }

    internal WifiScanResult Scan(bool refresh, CancellationToken cancellationToken)
    {
        IWlanApi? api = null;
        try
        {
            uint code;
            try
            {
                api = _api();
                code = api.Open();
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                Trace.TraceInformation("PacketWatch : wlanapi.dll indisponible : {0}", ex.Message);
                return Unavailable(WifiAvailability.ServiceMissing);
            }

            switch (code)
            {
                case 0:
                    break;
                case ErrorServiceNotActive:
                    return Unavailable(SafeHasAdapter() ? WifiAvailability.ServiceStopped : WifiAvailability.NoAdapter);
                case ErrorServiceDoesNotExist:
                    return Unavailable(WifiAvailability.ServiceMissing);
                default:
                    Trace.TraceWarning("PacketWatch : WlanOpenHandle = {0}", code);
                    return Unavailable(WifiAvailability.Failed);
            }

            code = api.EnumInterfaces(out var interfaces);
            if (code != 0)
            {
                Trace.TraceWarning("PacketWatch : WlanEnumInterfaces = {0}", code);
                return Unavailable(code == ErrorAccessDenied ? WifiAvailability.LocationDenied : WifiAvailability.Failed);
            }

            if (interfaces.Count == 0)
            {
                return Unavailable(WifiAvailability.NoAdapter);
            }

            return Collect(api, interfaces, refresh, cancellationToken);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceError("PacketWatch : analyse Wi-Fi : {0}", ex);
            return Unavailable(WifiAvailability.Failed);
        }
        finally
        {
            try
            {
                api?.Dispose();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceError("PacketWatch : fermeture wlanapi : {0}", ex);
            }
        }
    }

    private WifiScanResult Collect(IWlanApi api, IReadOnlyList<WlanInterfaceInfo> interfaces, bool refresh, CancellationToken cancellationToken)
    {
        var denied = false;
        var anyConnected = false;
        var failures = 0;
        var connections = new Dictionary<Guid, WlanConnectionInfo>();
        foreach (var itf in interfaces)
        {
            var code = api.QueryCurrentConnection(itf.Id, out var connection);
            if (code == ErrorAccessDenied)
            {
                denied = true;
            }

            if (itf.State == WlanLayout.StateConnected)
            {
                anyConnected = true;
            }

            if (code == 0 && connection is { State: WlanLayout.StateConnected })
            {
                connections[itf.Id] = connection;
                anyConnected = true;
            }
        }

        if (refresh && !cancellationToken.IsCancellationRequested)
        {
            var codes = api.Scan(interfaces.Select(i => i.Id).ToArray(), ScanTimeout, cancellationToken);
            denied |= codes.Values.Any(c => c == ErrorAccessDenied);
        }

        var byBssid = new Dictionary<string, WifiNetwork>(StringComparer.Ordinal);
        foreach (var itf in interfaces)
        {
            var code = api.GetBssList(itf.Id, out var entries);
            if (code != 0)
            {
                denied |= code == ErrorAccessDenied;
                failures++;
                Trace.TraceWarning("PacketWatch : WlanGetNetworkBssList({0}) = {1}", itf.Description, code);
                continue;
            }

            var adapter = SafeAdapter(itf.Id);
            connections.TryGetValue(itf.Id, out var connection);
            foreach (var entry in entries)
            {
                if (ToNetwork(entry, connection, adapter.Name ?? itf.Description) is not { } network)
                {
                    continue;
                }

                var key = Convert.ToHexString(entry.Bssid);
                if (!byBssid.TryGetValue(key, out var existing)
                    || (network.IsConnected && !existing.IsConnected)
                    || (network.IsConnected == existing.IsConnected && network.RssiDbm > existing.RssiDbm))
                {
                    byBssid[key] = network;
                }
            }
        }

        var networks = byBssid.Values
            .OrderByDescending(n => n.IsConnected)
            .ThenByDescending(n => n.RssiDbm)
            .ThenBy(n => n.Ssid, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();

        var current = Connection(interfaces, connections);
        var at = _time.GetLocalNow();
        if (denied || (networks.Length == 0 && anyConnected && failures < interfaces.Count))
        {
            return new WifiScanResult(WifiAvailability.LocationDenied, at, [], [], current);
        }

        if (failures == interfaces.Count)
        {
            return new WifiScanResult(WifiAvailability.Failed, at, [], [], current);
        }

        return new WifiScanResult(WifiAvailability.Available, at, networks, _channels.ComputeOccupancy(networks), current);
    }

    private WifiNetwork? ToNetwork(WlanBssEntry entry, WlanConnectionInfo? connection, string interfaceName)
    {
        if (entry.Bssid.Length != 6)
        {
            return null;
        }

        var (band, channel) = _channels.FromFrequency((int)(entry.CenterFrequencyKhz / 1000));
        var elements = _parser is WifiElementParser parser
            ? parser.Parse(entry.InformationElements, band, entry.Capability)
            : _parser.Parse(entry.InformationElements, band);
        var ssid = WifiElementParser.DecodeSsid(entry.Ssid) ?? WifiElementParser.ReadSsid(entry.InformationElements);
        var bssid = new PhysicalAddress(entry.Bssid);
        var connected = connection is not null && connection.Bssid.AsSpan().SequenceEqual(entry.Bssid);
        return new WifiNetwork(ssid, bssid, entry.RssiDbm, band, (int)(entry.CenterFrequencyKhz / 1000), channel, elements,
            SafeVendor(bssid), connected, interfaceName);
    }

    private WifiConnection? Connection(IReadOnlyList<WlanInterfaceInfo> interfaces, Dictionary<Guid, WlanConnectionInfo> connections)
    {
        foreach (var itf in interfaces)
        {
            if (!connections.TryGetValue(itf.Id, out var c))
            {
                continue;
            }

            var adapter = SafeAdapter(itf.Id);
            var bssid = c.Bssid.Length == 6 && c.Bssid.AsSpan().ContainsAnyExcept((byte)0) ? new PhysicalAddress(c.Bssid) : null;
            return new WifiConnection(WifiElementParser.DecodeSsid(c.Ssid), bssid, adapter.Name ?? itf.Description, adapter.Gateway);
        }

        return null;
    }

    private MacVendor SafeVendor(PhysicalAddress bssid)
    {
        try
        {
            return _vendors.Lookup(bssid);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceError("PacketWatch : fabricant du BSSID : {0}", ex);
            return MacVendor.Unknown;
        }
    }

    private bool SafeHasAdapter()
    {
        try
        {
            return _hasWirelessAdapter();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceError("PacketWatch : recherche des cartes Wi-Fi : {0}", ex);
            return false;
        }
    }

    private AdapterInfo SafeAdapter(Guid id)
    {
        try
        {
            return _adapter(id);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceError("PacketWatch : interface de la carte Wi-Fi : {0}", ex);
            return default;
        }
    }

    private WifiScanResult Unavailable(WifiAvailability availability) => WifiScanResult.Unavailable(availability, _time.GetLocalNow());

    private static bool HasWirelessAdapter() =>
        NetworkInterface.GetAllNetworkInterfaces().Any(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211);

    /// <summary>Interface réseau dont l'identifiant est le GUID de la carte (« {…} » sous Windows) : nom et passerelle (IPv4 d'abord).</summary>
    private static AdapterInfo SystemAdapter(Guid id)
    {
        var nic = NetworkInterface.GetAllNetworkInterfaces()
            .FirstOrDefault(n => Guid.TryParse(n.Id, out var g) && g == id);
        if (nic is null)
        {
            return default;
        }

        var gateways = nic.GetIPProperties().GatewayAddresses
            .Select(g => g.Address)
            .Where(a => !a.Equals(IPAddress.Any) && !a.Equals(IPAddress.IPv6Any))
            .ToArray();
        var gateway = gateways.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? gateways.FirstOrDefault();
        return new AdapterInfo(nic.Name, gateway);
    }
}

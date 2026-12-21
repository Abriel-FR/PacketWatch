using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.Versioning;
using PacketWatch.Core.Routing;

namespace PacketWatch.Core.Host;

/// <summary>Adresse unicast lue sur la carte (lot 27).</summary>
/// <param name="Address">Adresse (avec zone pour un lien local IPv6).</param>
/// <param name="IsTemporary">IPv6 temporaire (<c>SuffixOrigin.Random</c>, Windows) : tourne seule, ignorée par « adresse changée ».</param>
/// <param name="LeaseSeconds">Durée de bail DHCP restante (IPv4, Windows) ; <c>null</c> si inconnue ou adresse fixe.</param>
internal sealed record HostAddress(IPAddress Address, bool IsTemporary = false, long? LeaseSeconds = null)
{
    /// <summary>Retenue par « adresse changée » : ni lien local (fe80, 169.254), ni IPv6 temporaire.</summary>
    public bool IsStable => !IsTemporary && !IsLinkLocal(Address);

    internal static bool IsLinkLocal(IPAddress a) =>
        a.AddressFamily == AddressFamily.InterNetworkV6
            ? a.IsIPv6LinkLocal
            : a.AddressFamily == AddressFamily.InterNetwork && a.GetAddressBytes() is [169, 254, ..];
}

/// <summary>
/// Lecture brute d'une carte à un instant (lot 27), découplée de <see cref="NetworkInterface"/> pour les tests.
/// Un champ illisible vaut <c>null</c> (ou une liste vide) ; jamais d'exception.
/// </summary>
internal sealed record HostCardReading(
    string Id,
    string Name,
    InterfaceKind Kind,
    bool IsUp,
    long? SpeedBitsPerSecond,
    IReadOnlyList<HostAddress> Addresses,
    IReadOnlyList<IPAddress> Gateways,
    IReadOnlyList<IPAddress> DnsServers,
    bool? DhcpEnabled,
    IPAddress? DhcpServer,
    AdapterCounters Counters,
    int? IPv4Index)
{
    /// <summary>Carte absente du poste (désactivée, débranchée côté USB) : lien coupé, aucune adresse.</summary>
    public static HostCardReading Missing(string id, string? lastName, InterfaceKind lastKind) =>
        new(id, lastName ?? id, lastKind, false, null, [], [], [], null, null, AdapterCounters.Unavailable, null);

    /// <summary>Plus petite durée de bail restante des adresses IPv4 ; <c>null</c> si aucune.</summary>
    public long? LeaseSeconds => Addresses
        .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && a.LeaseSeconds is not null)
        .Select(a => a.LeaseSeconds)
        .Min();

    /// <summary>Passerelle IPv4 (passerelle nulle ignorée) ; <c>null</c> si aucune.</summary>
    public IPAddress? GatewayV4 => Gateways.FirstOrDefault(g => g.AddressFamily == AddressFamily.InterNetwork && !g.Equals(IPAddress.Any));
}

/// <summary>Relevé des cartes du poste (lot 27) ; faux en test.</summary>
internal interface IHostCardReader
{
    /// <summary>Lecture de la carte <paramref name="interfaceId"/> ; <c>null</c> si elle n'existe plus.</summary>
    HostCardReading? Read(string interfaceId);

    /// <summary>Carte qui porte l'adresse source de la route (sinon, de même nom) ; <c>null</c> si introuvable.</summary>
    string? FindInterfaceId(RouteInfo route);

    /// <summary>Vrai si la plateforme expose les baux DHCP (Windows).</summary>
    bool SupportsDhcp { get; }
}

/// <summary>Implémentation réelle : <see cref="NetworkInterface"/> (Windows et Linux, champs Windows seulement protégés).</summary>
internal sealed class SystemHostCardReader : IHostCardReader
{
    public bool SupportsDhcp => OperatingSystem.IsWindows();

    public HostCardReading? Read(string interfaceId)
    {
        NetworkInterface? nic;
        try
        {
            nic = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => string.Equals(n.Id, interfaceId, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException)
        {
            return null;
        }

        if (nic is null)
        {
            return null;
        }

        try
        {
            return Capture(nic);
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException or InvalidOperationException)
        {
            Trace.TraceWarning("PacketWatch : relevé de la carte {0} : {1}", interfaceId, ex.Message);
            return null;
        }
    }

    public string? FindInterfaceId(RouteInfo route)
    {
        ArgumentNullException.ThrowIfNull(route);
        try
        {
            var all = NetworkInterface.GetAllNetworkInterfaces();
            foreach (var nic in all)
            {
                var props = Try(nic.GetIPProperties);
                if (props is not null && Try(() => props.UnicastAddresses.Any(u => SameAddress(u.Address, route.SourceAddress))) == true)
                {
                    return nic.Id;
                }
            }

            return route.InterfaceName is { } name
                ? all.FirstOrDefault(n => string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase))?.Id
                : null;
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException)
        {
            return null;
        }
    }

    private static bool SameAddress(IPAddress a, IPAddress b)
    {
        if (a.AddressFamily != b.AddressFamily)
        {
            return false;
        }

        return a.AddressFamily == AddressFamily.InterNetworkV6
            ? a.GetAddressBytes().AsSpan().SequenceEqual(b.GetAddressBytes())
            : a.Equals(b);
    }

    private static HostCardReading Capture(NetworkInterface nic)
    {
        var props = Try(nic.GetIPProperties);
        var addresses = new List<HostAddress>();
        if (props is not null)
        {
            foreach (var u in Try(() => props.UnicastAddresses.ToArray()) ?? [])
            {
                var temporary = false;
                long? lease = null;
                if (OperatingSystem.IsWindows())
                {
                    temporary = IsTemporary(u);
                    lease = u.Address.AddressFamily == AddressFamily.InterNetwork ? Lease(u) : null;
                }

                addresses.Add(new HostAddress(u.Address, temporary, lease));
            }
        }

        var status = Try(() => (OperationalStatus?)nic.OperationalStatus);
        var speed = Try(() => (long?)nic.Speed);
        bool? dhcp = null;
        IPAddress? dhcpServer = null;
        int? index = null;
        if (props is not null)
        {
            if (OperatingSystem.IsWindows())
            {
                (dhcp, dhcpServer) = Dhcp(props);
            }

            index = Try(() => nic.Supports(NetworkInterfaceComponent.IPv4) ? (int?)props.GetIPv4Properties().Index : null);
        }

        return new HostCardReading(
            nic.Id,
            nic.Name,
            InterfaceClassifier.Classify(nic.NetworkInterfaceType, nic.Name, nic.Description),
            status == OperationalStatus.Up,
            speed is > 0 and <= 400_000_000_000 ? speed : null,
            addresses,
            props is null ? [] : Try(() => props.GatewayAddresses.Select(g => g.Address).ToArray()) ?? [],
            props is null ? [] : Try(() => props.DnsAddresses.ToArray()) ?? [],
            dhcp,
            dhcpServer,
            ReadCounters(nic),
            index);
    }

    /// <summary>Compteurs d'erreurs : chacun lu à part (Linux : partiel, compteur absent → <c>null</c>, masqué).</summary>
    private static AdapterCounters ReadCounters(NetworkInterface nic)
    {
        var stats = Try(nic.GetIPStatistics);
        if (stats is null)
        {
            return AdapterCounters.Unavailable;
        }

        return new AdapterCounters(
            Try(() => (long?)stats.IncomingPacketsWithErrors),
            Try(() => (long?)stats.IncomingPacketsDiscarded),
            Try(() => (long?)stats.OutgoingPacketsWithErrors),
            OperatingSystem.IsMacOS() ? null : OutDiscarded(stats));
    }

    [SupportedOSPlatform("windows")]
    private static bool IsTemporary(UnicastIPAddressInformation u) => Try(() => u.SuffixOrigin == SuffixOrigin.Random);

    [SupportedOSPlatform("windows")]
    private static long? Lease(UnicastIPAddressInformation u)
    {
        var v = Try(() => (long?)u.DhcpLeaseLifetime);
        return v is > 0 and < uint.MaxValue ? v : null;
    }

    [SupportedOSPlatform("windows")]
    private static (bool? Enabled, IPAddress? Server) Dhcp(IPInterfaceProperties props) =>
        (Try(() => (bool?)props.GetIPv4Properties()?.IsDhcpEnabled), Try(() => props.DhcpServerAddresses.FirstOrDefault()));

    [UnsupportedOSPlatform("macos")]
    private static long? OutDiscarded(IPInterfaceStatistics stats) => Try(() => (long?)stats.OutgoingPacketsDiscarded);

    private static T? Try<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or NetworkInformationException or NotImplementedException
                                       or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return default;
        }
    }
}

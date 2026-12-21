using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace PacketWatch.V3Check;

/// <summary>
/// Instantané d'une carte, champ par champ en texte (comparaison simple d'un relevé à l'autre).
/// Préfigure <c>HostSnapshot</c> (plan V3 §A3) ; chaque lecture est protégée : un champ illisible vaut « (n/d) ».
/// </summary>
internal sealed record CardState(
    string Id,
    string Name,
    string Description,
    string Type,
    string Status,
    string Speed,
    string Mac,
    string Addresses,
    string Gateways,
    string Dns,
    string Dhcp,
    string DhcpLease,
    long? InErrors,
    long? InDiscards,
    long? OutErrors,
    long? OutDiscards,
    long? BytesIn,
    long? BytesOut)
{
    public bool IsUp => Status == nameof(OperationalStatus.Up);

    /// <summary>Champs comparés par <c>host</c> (nom affiché → valeur).</summary>
    public IEnumerable<(string Field, string Value)> Fields()
    {
        yield return ("état", Status);
        yield return ("vitesse", Speed);
        yield return ("adresses", Addresses);
        yield return ("passerelle", Gateways);
        yield return ("DNS", Dns);
        yield return ("DHCP", Dhcp);
    }

    public string Counters() =>
        $"reçus err {N(InErrors)} · reçus rejetés {N(InDiscards)} · envoyés err {N(OutErrors)} · envoyés rejetés {N(OutDiscards)}";

    private static string N(long? v) => v?.ToString(CultureInfo.InvariantCulture) ?? "n/d";
}

internal static class NetState
{
    public static readonly IPAddress ReferenceV4 = IPAddress.Parse("8.8.8.8");
    public static readonly IPAddress ReferenceV6 = IPAddress.Parse("2001:4860:4860::8888");

    public static NetworkInterface[] All()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .ToArray();
        }
        catch (NetworkInformationException)
        {
            return [];
        }
    }

    public static CardState Capture(NetworkInterface n)
    {
        IPInterfaceProperties? p = Try(n.GetIPProperties);
        var unicast = p is null ? [] : Try(() => p.UnicastAddresses.ToArray()) ?? [];
        return new CardState(
            n.Id,
            n.Name,
            n.Description,
            n.NetworkInterfaceType.ToString(),
            Try(() => n.OperationalStatus.ToString()) ?? "(n/d)",
            Try(() => Speed(n.Speed)) ?? "(n/d)",
            Try(() => Output.Mac(n.GetPhysicalAddress().GetAddressBytes())) ?? "(n/d)",
            string.Join(", ", unicast.Select(u => $"{u.Address}/{Try(() => u.PrefixLength.ToString(CultureInfo.InvariantCulture)) ?? "?"}")),
            p is null ? "(n/d)" : Join(Try(() => p.GatewayAddresses.Select(g => g.Address).ToArray())),
            p is null ? "(n/d)" : Join(Try(() => p.DnsAddresses.ToArray())),
            p is null ? "(n/d)" : Dhcp(p),
            Lease(unicast),
            Stat(n, s => s.IncomingPacketsWithErrors),
            Stat(n, s => s.IncomingPacketsDiscarded),
            Stat(n, s => s.OutgoingPacketsWithErrors),
            OutDiscarded(n),
            Stat(n, s => s.BytesReceived),
            Stat(n, s => s.BytesSent));
    }

    /// <summary>Source + interface choisies par la table de routage pour <paramref name="destination"/>.</summary>
    public static string Route(IPAddress destination)
    {
        var source = Output.SourceFor(destination);
        if (source is null)
        {
            return "aucune route";
        }

        var itf = Output.InterfaceFor(source);
        return $"{source} via {itf?.Name ?? "?"}";
    }

    /// <summary>Première passerelle IPv4 de la carte qui porte la route vers 8.8.8.8, avec la source.</summary>
    public static (IPAddress? Gateway, IPAddress? Source) RoutedGateway()
    {
        var source = Output.SourceFor(ReferenceV4);
        var itf = source is null ? null : Output.InterfaceFor(source);
        var gw = itf is null ? null : Try(() => itf.GetIPProperties().GatewayAddresses
            .Select(g => g.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork));
        return (gw, source);
    }

    public static string Speed(long bps) => bps switch
    {
        < 0 or > 400_000_000_000 => "inconnue",
        >= 1_000_000_000 => $"{bps / 1_000_000_000.0:0.#} Gb/s",
        >= 1_000_000 => $"{bps / 1_000_000.0:0.#} Mb/s",
        _ => $"{bps} b/s",
    };

    private static string Dhcp(IPInterfaceProperties p)
    {
        IPAddress[]? servers = null;
        bool? enabled = null;
        try
        {
            if (!OperatingSystem.IsMacOS())
            {
                servers = p.DhcpServerAddresses.ToArray();
            }

            if (OperatingSystem.IsWindows())
            {
                enabled = p.GetIPv4Properties()?.IsDhcpEnabled;
            }
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or NetworkInformationException)
        {
            // Champ illisible : laissé à « ? ».
        }

        return $"{(enabled is null ? "?" : enabled.Value ? "oui" : "non")} · serveur {Join(servers)}";
    }

    private static long? OutDiscarded(NetworkInterface n)
    {
        try
        {
            return OperatingSystem.IsMacOS() ? null : n.GetIPStatistics().OutgoingPacketsDiscarded;
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or NetworkInformationException or NotImplementedException)
        {
            return null;
        }
    }

    /// <summary>Durée de bail restante (Windows) ; sert à repérer un renouvellement (durée qui remonte).</summary>
    private static string Lease(UnicastIPAddressInformation[] unicast)
    {
        if (!OperatingSystem.IsWindows())
        {
            return "n/d";
        }

        var leases = new List<long>();
        foreach (var u in unicast.Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork))
        {
            try
            {
                var v = u.DhcpLeaseLifetime;
                if (v is > 0 and < uint.MaxValue)
                {
                    leases.Add(v);
                }
            }
            catch (Exception ex) when (ex is PlatformNotSupportedException or NetworkInformationException)
            {
                // Bail illisible pour cette adresse.
            }
        }

        return leases.Count == 0 ? "—" : $"{leases.Min()} s";
    }

    private static long? Stat(NetworkInterface n, Func<IPInterfaceStatistics, long> read)
    {
        try
        {
            return read(n.GetIPStatistics());
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or NetworkInformationException or NotImplementedException)
        {
            return null;
        }
    }

    private static string Join(IEnumerable<IPAddress>? addresses) =>
        addresses is null ? "(n/d)" : addresses.Any() ? string.Join(", ", addresses.Select(a => a.ToString())) : "—";

    public static T? Try<T>(Func<T> read)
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

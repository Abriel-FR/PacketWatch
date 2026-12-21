using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace PacketWatch.V2Check;

/// <summary>Cibles de l'environnement (§V2.4.1) : interface routée, passerelles, DNS, DHCP, table des voisins.</summary>
internal static class NeighborsCommand
{
    private sealed record Neighbor(IPAddress Address, int InterfaceIndex, byte[] Mac, string State, bool IsRouter, bool IsUnreachable, uint ReachabilityTime)
    {
        /// <summary>Règle provisoire du dossier : états joignables/récents, hors multicast/diffusion.</summary>
        public bool Kept =>
            State is "Reachable" or "Stale" or "Delay" or "Probe" or "complete"
            && Mac.Length > 0 && !Mac.All(b => b == 0) && (Mac[0] & 0x01) == 0
            && !IsMulticastOrBroadcast(Address);
    }

    public static Task<int> RunAsync(string outDir) => Output.RunAsync(outDir, "neighbors", null, r =>
    {
        Execute(r);
        return Task.CompletedTask;
    });

    private static void Execute(Report r)
    {
        var neighbors = ReadNeighbors(r, out var neighborSource);
        var routed = new List<NetworkInterface>();

        foreach (var probe in new[] { IPAddress.Parse("8.8.8.8"), IPAddress.Parse("2001:4860:4860::8888") })
        {
            var family = probe.AddressFamily == AddressFamily.InterNetwork ? "IPv4" : "IPv6";
            r.Title($"Interface routée ({family}, vers {probe})");
            var source = Output.SourceFor(probe);
            if (source is null)
            {
                r.Line("Aucune route.");
                continue;
            }

            r.Line($"IP source   : {source}");
            var nic = Output.InterfaceFor(source);
            if (nic is null)
            {
                r.Line("Interface   : non rattachée");
                continue;
            }

            if (!routed.Any(n => n.Id == nic.Id))
            {
                routed.Add(nic);
            }

            PrintInterface(r, nic);
        }

        foreach (var nic in routed)
        {
            r.Title($"Passerelles de « {nic.Name} » dans la table des voisins");
            var index = Indexes(nic);
            foreach (var gw in nic.GetIPProperties().GatewayAddresses.Select(g => g.Address))
            {
                var match = neighbors.FirstOrDefault(n => n.Address.Equals(gw) && (index.Count == 0 || index.Contains(n.InterfaceIndex)))
                            ?? neighbors.FirstOrDefault(n => n.Address.Equals(gw));
                r.Line(match is null
                    ? $"{gw,-40} absente de la table"
                    : $"{gw,-40} MAC {Output.Mac(match.Mac)}  état {match.State}  routeur={match.IsRouter}  {Output.MacFlags(match.Mac)}");
            }
        }

        r.Title("Toutes les interfaces actives");
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up))
        {
            PrintInterface(r, nic);
            r.Line();
        }

        r.Title($"Table des voisins ({neighborSource}) — {neighbors.Count} entrées, {neighbors.Count(n => n.Kept)} retenues");
        var names = InterfaceNames();
        r.Line($"{"Ret",3} {"If",4} {"Interface",-22} {"Adresse",-40} {"MAC",-18} {"État",-12} {"Rtr",3} {"Unr",3} {"Reach",8}  Indicateurs MAC");
        foreach (var n in neighbors
                     .OrderBy(n => n.InterfaceIndex)
                     .ThenBy(n => n.Address.AddressFamily)
                     .ThenBy(n => n.Address.GetAddressBytes(), Comparer<byte[]>.Create((a, b) => a.AsSpan().SequenceCompareTo(b))))
        {
            var ifName = names.TryGetValue(n.InterfaceIndex, out var nm) ? nm : "?";
            if (ifName.Length > 22)
            {
                ifName = ifName[..22];
            }

            r.Line($"{(n.Kept ? "oui" : ""),3} {n.InterfaceIndex,4} {ifName,-22} {n.Address,-40} {Output.Mac(n.Mac),-18} {n.State,-12} {(n.IsRouter ? "R" : ""),3} {(n.IsUnreachable ? "U" : ""),3} {n.ReachabilityTime,8}  {Output.MacFlags(n.Mac)}");
        }

        if (OperatingSystem.IsLinux())
        {
            r.Title("ip neigh show (contrôle)");
            r.Line(Output.RunProcess("ip", "neigh show"));
        }
    }

    private static void PrintInterface(Report r, NetworkInterface nic)
    {
        var p = nic.GetIPProperties();
        r.Line($"Nom         : {nic.Name}");
        r.Line($"Description : {nic.Description}");
        r.Line($"Id          : {nic.Id}");
        r.Line($"Type        : {nic.NetworkInterfaceType} · {nic.OperationalStatus} · {Try(() => (nic.Speed / 1_000_000).ToString(CultureInfo.InvariantCulture) + " Mb/s")}");
        r.Line($"MAC         : {Output.Mac(nic.GetPhysicalAddress().GetAddressBytes())}");
        r.Line($"Index       : IPv4 {Try(() => p.GetIPv4Properties()?.Index.ToString(CultureInfo.InvariantCulture) ?? "—")} · IPv6 {Try(() => p.GetIPv6Properties()?.Index.ToString(CultureInfo.InvariantCulture) ?? "—")}");
        r.Line($"Unicast     : {string.Join(", ", p.UnicastAddresses.Select(u => $"{u.Address}/{u.PrefixLength}"))}");
        r.Line($"Passerelles : {Join(p.GatewayAddresses.Select(g => g.Address))}");
        r.Line($"DNS         : {Join(p.DnsAddresses)}");
        if (OperatingSystem.IsWindows())
        {
            string dhcpEnabled;
            try
            {
                dhcpEnabled = p.GetIPv4Properties()?.IsDhcpEnabled.ToString() ?? "—";
            }
            catch (NetworkInformationException ex)
            {
                dhcpEnabled = $"({ex.GetType().Name})";
            }

            r.Line($"DHCP        : {Join(p.DhcpServerAddresses)} (DHCP actif : {dhcpEnabled})");
            r.Line($"Suffixe DNS : {p.DnsSuffix}");
        }
        else
        {
            r.Line("DHCP        : non exposé par .NET sous Linux");
        }
    }

    private static List<Neighbor> ReadNeighbors(Report r, out string source)
    {
        var list = new List<Neighbor>();
        if (OperatingSystem.IsWindows())
        {
            source = "GetIpNetTable2";
            var code = IpHlp.GetIpNetTable2(IpHlp.AfUnspec, out var table);
            r.Line($"GetIpNetTable2(AF_UNSPEC) → {code}");
            if (code != 0)
            {
                return list;
            }

            try
            {
                var count = Marshal.ReadInt32(table);
                var row = new byte[IpHlp.RowSize];
                for (var i = 0; i < count; i++)
                {
                    Marshal.Copy(table + IpHlp.TableOffset + i * IpHlp.RowSize, row, 0, IpHlp.RowSize);
                    var n = ParseRow(row);
                    if (n is not null)
                    {
                        list.Add(n);
                    }
                }
            }
            finally
            {
                IpHlp.FreeMibTable(table);
            }

            return list;
        }

        source = "/proc/net/arp";
        try
        {
            // IP address  HW type  Flags  HW address  Mask  Device
            foreach (var line in File.ReadLines("/proc/net/arp").Skip(1))
            {
                var f = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (f.Length < 6 || !IPAddress.TryParse(f[0], out var ip))
                {
                    continue;
                }

                var flags = Convert.ToInt32(f[2], 16);
                var mac = f[3].Split(':').Select(x => Convert.ToByte(x, 16)).ToArray();
                var idx = Try(() => NetworkInterface.GetAllNetworkInterfaces().First(n => n.Name == f[5]).GetIPProperties().GetIPv4Properties().Index.ToString(CultureInfo.InvariantCulture));
                list.Add(new Neighbor(ip, int.TryParse(idx, out var k) ? k : -1, mac, (flags & 0x02) != 0 ? "complete" : $"flags 0x{flags:X}", false, false, 0));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            r.Line($"/proc/net/arp illisible : {ex.Message}");
        }

        return list;
    }

    // MIB_IPNET_ROW2 : SOCKADDR_INET @0 (28) · InterfaceIndex @28 · InterfaceLuid @32 · PhysicalAddress[32] @40
    //                  PhysicalAddressLength @72 · State @76 · Flags @80 · ReachabilityTime @84
    private static Neighbor? ParseRow(byte[] row)
    {
        var span = row.AsSpan();
        var family = BinaryPrimitives.ReadUInt16LittleEndian(span);
        IPAddress address;
        if (family == IpHlp.AfInet)
        {
            address = new IPAddress(span.Slice(4, 4));
        }
        else if (family == IpHlp.AfInet6)
        {
            address = new IPAddress(span.Slice(8, 16).ToArray(), BinaryPrimitives.ReadUInt32LittleEndian(span[24..]));
        }
        else
        {
            return null;
        }

        var ifIndex = BinaryPrimitives.ReadInt32LittleEndian(span[28..]);
        var macLength = Math.Min(32, BinaryPrimitives.ReadInt32LittleEndian(span[72..]));
        var mac = span.Slice(40, Math.Max(0, macLength)).ToArray();
        var state = BinaryPrimitives.ReadInt32LittleEndian(span[76..]);
        var flags = row[80];
        var reach = BinaryPrimitives.ReadUInt32LittleEndian(span[84..]);
        var stateName = state >= 0 && state < IpHlp.StateNames.Length ? IpHlp.StateNames[state] : $"? ({state})";
        return new Neighbor(address, ifIndex, mac, stateName, (flags & 0x01) != 0, (flags & 0x02) != 0, reach);
    }

    private static bool IsMulticastOrBroadcast(IPAddress a)
    {
        if (a.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return a.IsIPv6Multicast;
        }

        var b = a.GetAddressBytes();
        return b[0] >= 224 || b.All(x => x == 0xFF);
    }

    private static HashSet<int> Indexes(NetworkInterface nic)
    {
        var set = new HashSet<int>();
        var p = nic.GetIPProperties();
        if (int.TryParse(Try(() => p.GetIPv4Properties()?.Index.ToString(CultureInfo.InvariantCulture) ?? ""), out var v4))
        {
            set.Add(v4);
        }

        if (int.TryParse(Try(() => p.GetIPv6Properties()?.Index.ToString(CultureInfo.InvariantCulture) ?? ""), out var v6))
        {
            set.Add(v6);
        }

        return set;
    }

    private static Dictionary<int, string> InterfaceNames()
    {
        var map = new Dictionary<int, string>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            foreach (var i in Indexes(nic))
            {
                map.TryAdd(i, nic.Name);
            }
        }

        return map;
    }

    private static string Join(IEnumerable<IPAddress> addresses)
    {
        var s = string.Join(", ", addresses.Select(a => a.ToString()));
        return s.Length == 0 ? "—" : s;
    }

    private static string Try(Func<string> f)
    {
        try
        {
            return f();
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException or InvalidOperationException)
        {
            return $"({ex.GetType().Name})";
        }
    }
}

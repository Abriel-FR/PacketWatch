using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace PacketWatch.V3Check;

/// <summary>
/// <c>cards</c> : cartes actives (nom, type, état, vitesse, adresses, passerelle, DNS, DHCP, Wi-Fi) et commandes
/// <c>icmp</c> suggérées pour lier un ping à chacune (plan V3 §A1, liste « Interface »).
/// </summary>
internal static class CardsCommand
{
    public static Task<int> RunAsync(string outDir) => Output.RunAsync(outDir, "cards", null, Body);

    private static Task Body(Report r)
    {
        var all = NetState.All();
        var up = all.Where(n => NetState.Try(() => n.OperationalStatus) == OperationalStatus.Up).ToList();
        var wifi = Wlan.Query(out var wifiFailure);

        r.Title("Routes");
        r.Line($"Vers {NetState.ReferenceV4,-22}: {NetState.Route(NetState.ReferenceV4)}");
        r.Line($"Vers {NetState.ReferenceV6,-22}: {NetState.Route(NetState.ReferenceV6)}");

        var suggestions = new List<string>();
        var number = 0;
        foreach (var n in up)
        {
            var s = NetState.Capture(n);
            r.Title($"Carte {++number} : {s.Name}");
            r.Line($"Description : {s.Description}");
            r.Line($"Type        : {s.Type} · état {s.Status} · vitesse {s.Speed}");
            r.Line($"Id / MAC    : {s.Id} · {s.Mac}");
            r.Line($"Index       : IPv4 {Index(n, AddressFamily.InterNetwork)} · IPv6 {Index(n, AddressFamily.InterNetworkV6)}");
            r.Line($"Adresses    : {s.Addresses}");
            r.Line($"Passerelle  : {s.Gateways}");
            r.Line($"DNS         : {s.Dns}");
            r.Line($"DHCP        : {s.Dhcp} · bail restant {s.DhcpLease}");
            r.Line($"Compteurs   : {s.Counters()}");
            var w = wifi.FirstOrDefault(c => string.Equals(c.Guid.ToString("B"), n.Id, StringComparison.OrdinalIgnoreCase)
                                             || string.Equals(c.Guid.ToString(), n.Id.Trim('{', '}'), StringComparison.OrdinalIgnoreCase));
            if (w is not null)
            {
                r.Line($"Wi-Fi       : {w.State} · SSID {w.Ssid ?? "—"} · BSSID {w.Bssid ?? "—"} · qualité {w.Quality?.ToString() ?? "—"} · RSSI {w.Rssi?.ToString() ?? "—"} dBm · canal {w.Channel?.ToString() ?? "—"}{(w.Error == 0 ? "" : $" · current_connection {w.Error}{(w.Error == 5 ? " (localisation refusée)" : "")}")}");
            }

            var props = NetState.Try(n.GetIPProperties);
            if (props is null)
            {
                continue;
            }

            foreach (var family in new[] { AddressFamily.InterNetwork, AddressFamily.InterNetworkV6 })
            {
                var src = props.UnicastAddresses.Select(u => u.Address)
                    .FirstOrDefault(a => a.AddressFamily == family && !a.IsIPv6LinkLocal);
                var gw = props.GatewayAddresses.Select(g => g.Address).FirstOrDefault(a => a.AddressFamily == family);
                if (src is not null && gw is not null)
                {
                    suggestions.Add($"icmp {gw} --source {src}            ({s.Name}, passerelle)");
                    suggestions.Add($"icmp {gw} --source {src} --ttl 1    ({s.Name}, TTL 1)");
                }

                if (src is not null)
                {
                    var reference = family == AddressFamily.InterNetwork ? NetState.ReferenceV4 : NetState.ReferenceV6;
                    suggestions.Add($"icmp {reference} --source {src}      ({s.Name}, Internet)");
                }
            }
        }

        var down = all.Except(up).ToList();
        r.Title($"Autres cartes ({down.Count}, non actives)");
        foreach (var n in down)
        {
            r.Line($"{n.Name} · {n.NetworkInterfaceType} · {NetState.Try(() => n.OperationalStatus.ToString()) ?? "?"} · {n.Description}");
        }

        r.Title("Wi-Fi (wlanapi)");
        if (wifiFailure is not null)
        {
            r.Line($"Indisponible : {wifiFailure}");
        }
        else if (wifi.Count == 0)
        {
            r.Line("Aucune carte Wi-Fi.");
        }
        else
        {
            foreach (var w in wifi)
            {
                r.Line($"{w.Description} ({w.Guid}) : {w.State} · SSID {w.Ssid ?? "—"} · débit rx/tx {w.RxRateKbps?.ToString() ?? "—"}/{w.TxRateKbps?.ToString() ?? "—"} kb/s");
            }
        }

        r.Title("Commandes suggérées");
        foreach (var line in suggestions.Distinct())
        {
            r.Line("PacketWatch.V3Check " + line);
        }

        return Task.CompletedTask;
    }

    private static string Index(NetworkInterface n, AddressFamily family)
    {
        var props = NetState.Try(n.GetIPProperties);
        if (props is null)
        {
            return "—";
        }

        var value = family == AddressFamily.InterNetwork
            ? NetState.Try(() => props.GetIPv4Properties()?.Index)
            : NetState.Try(() => props.GetIPv6Properties()?.Index);
        return value?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "—";
    }
}

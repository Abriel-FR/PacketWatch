using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;

namespace PacketWatch.V3Check;

/// <summary>
/// <c>host [--seconds 600]</c> : relevé du poste chaque seconde (plan V3 §A3, lot 27). Journal horodaté des seuls changements
/// (état, vitesse, adresses, passerelle, DNS, DHCP, bail, compteurs d'erreurs, interface routée, MAC de la passerelle, Wi-Fi,
/// événements <c>NetworkChange</c>, trou d'horloge &gt; 5 s) et instantané complet toutes les 60 s.
/// </summary>
internal static class HostCommand
{
    private const int SleepGapMs = 5000;
    private const int SnapshotEverySeconds = 60;
    private const int SlowPollSeconds = 5;

    public static Task<int> RunAsync(string[] args, string outDir)
    {
        var seconds = 600;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--seconds" && i + 1 < args.Length
                && int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var s))
            {
                seconds = Math.Clamp(s, 5, 24 * 3600);
            }
        }

        return Output.RunAsync(outDir, "host", $"{seconds}s", r => BodyAsync(r, seconds));
    }

    private static async Task BodyAsync(Report r, int seconds)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var gate = new object();
        void Log(string category, string text)
        {
            lock (gate)
            {
                counts[category] = counts.GetValueOrDefault(category) + 1;
                r.Line($"{Stamp()}  {text}");
            }
        }

        NetworkAddressChangedEventHandler onAddress = (_, _) => Log("NetworkChange", "[NetworkChange] NetworkAddressChanged");
        NetworkAvailabilityChangedEventHandler onAvailability = (_, e) => Log("NetworkChange", $"[NetworkChange] NetworkAvailabilityChanged : {(e.IsAvailable ? "disponible" : "indisponible")}");
        NetworkChange.NetworkAddressChanged += onAddress;
        NetworkChange.NetworkAvailabilityChanged += onAvailability;

        r.Title($"Relevé pendant {seconds} s (1 s ; MAC passerelle et Wi-Fi toutes les {SlowPollSeconds} s ; instantané toutes les {SnapshotEverySeconds} s)");
        r.Line("Pendant le relevé : débrancher / rebrancher le câble, forcer 100 Mb/s puis Auto, mettre en veille 1 min, changer de point d'accès…");
        r.Line("Ctrl+C arrête proprement (le fichier est écrit au fil de l'eau).");

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };
        Console.CancelKeyPress += onCancel;

        var previous = new Dictionary<string, CardState>(StringComparer.Ordinal);
        var wifiPrevious = new Dictionary<Guid, Wlan.Connection>();
        string? routePrevious = null;
        string? macPrevious = null;
        var wallPrevious = DateTimeOffset.UtcNow;
        var tickPrevious = Environment.TickCount64;
        var stopwatch = Stopwatch.StartNew();
        var swPrevious = 0L;
        var maxGapMs = 0L;
        var iteration = 0;

        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            do
            {
                iteration++;

                // Trou d'horloge : l'horloge murale avance de plus de 5 s entre deux relevés d'une seconde (veille, gel).
                var wall = DateTimeOffset.UtcNow;
                var tick = Environment.TickCount64;
                var sw = stopwatch.ElapsedMilliseconds;
                var wallDelta = (long)(wall - wallPrevious).TotalMilliseconds;
                if (iteration > 1 && wallDelta > SleepGapMs)
                {
                    maxGapMs = Math.Max(maxGapMs, wallDelta);
                    Log("Veille", $"[poste] TROU D'HORLOGE {wallDelta / 1000.0:0.0} s (TickCount64 +{(tick - tickPrevious) / 1000.0:0.0} s · Stopwatch +{(sw - swPrevious) / 1000.0:0.0} s) → retour de veille probable");
                }

                wallPrevious = wall;
                tickPrevious = tick;
                swPrevious = sw;

                // Cartes.
                var current = NetState.All().Select(NetState.Capture).ToDictionary(c => c.Id, StringComparer.Ordinal);
                foreach (var (id, now) in current)
                {
                    if (!previous.TryGetValue(id, out var before))
                    {
                        if (iteration > 1)
                        {
                            Log("Carte", $"[{now.Name}] carte apparue · {now.Type} · {now.Status}");
                        }

                        continue;
                    }

                    foreach (var ((field, a), (_, b)) in before.Fields().Zip(now.Fields()))
                    {
                        if (a != b)
                        {
                            Log(field, $"[{now.Name}] {field} : {a} → {b}");
                        }
                    }

                    if (LeaseRenewed(before.DhcpLease, now.DhcpLease))
                    {
                        Log("Bail DHCP", $"[{now.Name}] bail DHCP renouvelé : {before.DhcpLease} → {now.DhcpLease}");
                    }

                    var deltas = Deltas(before, now);
                    if (deltas.Length > 0)
                    {
                        Log("Compteurs", $"[{now.Name}] compteurs : {deltas}");
                    }
                }

                foreach (var (id, gone) in previous)
                {
                    if (!current.ContainsKey(id))
                    {
                        Log("Carte", $"[{gone.Name}] carte disparue");
                    }
                }

                previous = current;

                // Interface routée vers 8.8.8.8.
                var route = NetState.Route(NetState.ReferenceV4);
                if (route != routePrevious)
                {
                    Log("Route", $"[route 8.8.8.8] {routePrevious ?? "(début)"} → {route}");
                    routePrevious = route;
                }

                // MAC de la passerelle et Wi-Fi : toutes les 5 s (sans balayage).
                if (iteration % SlowPollSeconds == 1)
                {
                    var (gateway, source) = NetState.RoutedGateway();
                    var mac = gateway is null ? "(pas de passerelle IPv4)" : $"{gateway} = {Arp.Lookup(gateway, source) ?? "inconnue"}";
                    if (mac != macPrevious)
                    {
                        Log("MAC passerelle", $"[passerelle] MAC : {macPrevious ?? "(début)"} → {mac}");
                        macPrevious = mac;
                    }

                    foreach (var w in Wlan.Query(out _))
                    {
                        if (!wifiPrevious.TryGetValue(w.Guid, out var wb))
                        {
                            Log("Wi-Fi", $"[Wi-Fi {w.Description}] {Wifi(w)}");
                        }
                        else
                        {
                            if (wb.State != w.State || wb.Ssid != w.Ssid || wb.Bssid != w.Bssid)
                            {
                                Log("Wi-Fi point d'accès", $"[Wi-Fi {w.Description}] {Wifi(wb)} → {Wifi(w)}");
                            }
                            else if (w.Rssi is { } rssi && wb.Rssi is { } rb && Math.Abs(rssi - rb) >= 6)
                            {
                                Log("Wi-Fi signal", $"[Wi-Fi {w.Description}] RSSI {rb} → {rssi} dBm{(rssi < -75 ? " (faible < −75)" : "")}");
                            }
                        }

                        wifiPrevious[w.Guid] = w;
                    }
                }

                if (iteration == 1 || iteration % SnapshotEverySeconds == 0)
                {
                    Snapshot(r, current.Values, route, macPrevious, wifiPrevious.Values);
                }
            }
            while (await timer.WaitForNextTickAsync(cts.Token));
        }
        catch (OperationCanceledException)
        {
            // Fin de durée ou Ctrl+C.
        }
        finally
        {
            NetworkChange.NetworkAddressChanged -= onAddress;
            NetworkChange.NetworkAvailabilityChanged -= onAvailability;
            Console.CancelKeyPress -= onCancel;
        }

        Snapshot(r, previous.Values, routePrevious, macPrevious, wifiPrevious.Values);
        r.Title("Bilan");
        r.Line($"Relevés : {iteration} · durée {stopwatch.Elapsed:hh\\:mm\\:ss} · plus grand trou d'horloge {(maxGapMs == 0 ? "aucun" : $"{maxGapMs / 1000.0:0.0} s")}");
        lock (gate)
        {
            foreach (var (category, n) in counts.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                r.Line($"{category,-22}: {n}");
            }
        }
    }

    private static void Snapshot(Report r, IEnumerable<CardState> cards, string? route, string? mac, IEnumerable<Wlan.Connection> wifi)
    {
        r.Line($"{Stamp()}  ── instantané ── route 8.8.8.8 : {route ?? "—"} · passerelle {mac ?? "—"}");
        foreach (var c in cards.Where(c => c.IsUp))
        {
            r.Line($"              [{c.Name}] {c.Type} · {c.Speed} · {c.Addresses} · gw {c.Gateways} · DNS {c.Dns} · bail {c.DhcpLease}");
            r.Line($"              [{c.Name}] {c.Counters()}");
        }

        foreach (var w in wifi)
        {
            r.Line($"              [Wi-Fi {w.Description}] {Wifi(w)}");
        }
    }

    private static string Deltas(CardState a, CardState b)
    {
        var parts = new List<string>();
        Add("reçus en erreur", a.InErrors, b.InErrors);
        Add("reçus rejetés", a.InDiscards, b.InDiscards);
        Add("envoyés en erreur", a.OutErrors, b.OutErrors);
        Add("envoyés rejetés", a.OutDiscards, b.OutDiscards);
        return string.Join(" · ", parts);

        void Add(string name, long? x, long? y)
        {
            if (x is { } p && y is { } q && q != p)
            {
                parts.Add($"{name} {(q > p ? "+" : "")}{q - p} (total {q})");
            }
        }
    }

    /// <summary>Bail qui remonte de plus de 10 s d'un relevé à l'autre (il décroît d'une seconde par relevé sinon).</summary>
    private static bool LeaseRenewed(string before, string after) =>
        TryLease(before, out var a) && TryLease(after, out var b) && b > a + 10;

    private static bool TryLease(string text, out long seconds) =>
        long.TryParse(text.Replace(" s", "", StringComparison.Ordinal), NumberStyles.Integer, CultureInfo.InvariantCulture, out seconds);

    private static string Wifi(Wlan.Connection w) =>
        $"{w.State} · SSID {w.Ssid ?? "—"} · BSSID {w.Bssid ?? "—"} · RSSI {w.Rssi?.ToString(CultureInfo.InvariantCulture) ?? "—"} dBm · canal {w.Channel?.ToString(CultureInfo.InvariantCulture) ?? "—"}{(w.Error == 0 ? "" : $" · current_connection {w.Error}")}";

    private static string Stamp() => DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
}

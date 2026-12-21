using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace PacketWatch.V2Check;

/// <summary>Ping à TTL imposé (§V2.2.1) : découverte parallèle TTL 1 à 30, puis suivi à 1 tour/s.</summary>
internal static class TtlCommand
{
    private const int MaxTtl = 30;
    private const int TimeoutMs = 1000;
    private const int DiscoveryRounds = 3;
    private const int TrackingTours = 5;
    private static readonly byte[] Payload = new byte[32];

    private sealed record Hop(int Ttl, IPStatus? Status, IPAddress? Address, long ApiRttMs, double WallMs, string? Error)
    {
        public bool IsDestination => Status == IPStatus.Success;

        public bool IsRouter => Status is IPStatus.TtlExpired or IPStatus.TimeExceeded;

        public bool HasResponder => Address is not null && !Address.Equals(IPAddress.Any) && !Address.Equals(IPAddress.IPv6Any);
    }

    public static Task<int> RunAsync(string[] args, string outDir)
    {
        string? destination = null;
        AddressFamily? family = null;
        foreach (var a in args)
        {
            switch (a)
            {
                case "-4": family = AddressFamily.InterNetwork; break;
                case "-6": family = AddressFamily.InterNetworkV6; break;
                default: destination ??= a; break;
            }
        }

        if (destination is null)
        {
            Console.WriteLine("Usage : ttl <destination> [-4|-6]");
            return Task.FromResult(1);
        }

        var detail = Output.Safe(destination) + (family == AddressFamily.InterNetwork ? "-4" : family == AddressFamily.InterNetworkV6 ? "-6" : "");
        return Output.RunAsync(outDir, "ttl", detail, r => ExecuteAsync(r, destination, family));
    }

    private static async Task ExecuteAsync(Report r, string destination, AddressFamily? family)
    {
        r.Title("Résolution");
        var target = await ResolveAsync(r, destination, family);
        if (target is null)
        {
            return;
        }

        var source = Output.SourceFor(target);
        var nic = source is null ? null : Output.InterfaceFor(source);
        r.Line($"Cible       : {target}");
        r.Line($"IP source   : {source?.ToString() ?? "(aucune route)"}");
        r.Line($"Interface   : {nic?.Name ?? "—"} ({nic?.Description})");
        r.Line($"Paramètres  : TTL 1–{MaxTtl}, timeout {TimeoutMs} ms, {Payload.Length} octets, une instance Ping par envoi");

        // Découverte : 3 tours, les 30 TTL en parallèle.
        var rounds = new List<Hop[]>();
        for (var round = 1; round <= DiscoveryRounds; round++)
        {
            var sw = Stopwatch.StartNew();
            var hops = await Task.WhenAll(Enumerable.Range(1, MaxTtl).Select(ttl => SendAsync(target, ttl)));
            sw.Stop();
            rounds.Add(hops);

            r.Title($"Découverte — tour {round}/{DiscoveryRounds} (durée {sw.ElapsedMilliseconds} ms)");
            r.Line($"{"TTL",3}  {"Statut",-24} {"Code",6}  {"Adresse qui répond",-42} {"RTT API",7} {"Chrono",8}");
            foreach (var h in hops)
            {
                r.Line(FormatHop(h));
            }

            var reached = hops.FirstOrDefault(h => h.IsDestination);
            r.Line(reached is null
                ? "→ destination non atteinte sur ce tour"
                : $"→ destination atteinte au TTL {reached.Ttl}");

            if (round < DiscoveryRounds)
            {
                await Task.Delay(1000);
            }
        }

        // Synthèse de la découverte.
        r.Title("Synthèse de la découverte");
        var all = rounds.SelectMany(x => x).ToList();
        var pathLength = all.Where(h => h.IsDestination).Select(h => h.Ttl).DefaultIfEmpty(0).Min();
        var lastRouter = all.Where(h => h.IsRouter && h.HasResponder).Select(h => h.Ttl).DefaultIfEmpty(0).Max();
        var hopCount = pathLength > 0 ? pathLength : lastRouter;
        r.Line(pathLength > 0
            ? $"Longueur du chemin : {pathLength} (TTL de la première réponse de la destination)"
            : $"La destination ne répond pas au ping ; dernier saut ayant répondu : {(lastRouter > 0 ? lastRouter.ToString(CultureInfo.InvariantCulture) : "aucun")}");

        for (var ttl = 1; ttl <= hopCount; ttl++)
        {
            var at = rounds.Select(x => x[ttl - 1]).ToList();
            var responders = at.Where(h => h.HasResponder)
                .GroupBy(h => h.Address!.ToString())
                .Select(g => $"{g.Key} ×{g.Count()}");
            var statuses = at.GroupBy(h => h.Status?.ToString() ?? "exception").Select(g => $"{g.Key} ×{g.Count()}");
            var mute = at.All(h => !h.HasResponder) ? "  [MUET sur les 3 tours]" : "";
            r.Line($"Saut {ttl,2} : {string.Join(", ", responders).PadRight(48)} {string.Join(", ", statuses)}{mute}");
        }

        var intermediate = all.Where(h => h.IsRouter).ToList();
        if (intermediate.Count > 0)
        {
            var zero = intermediate.Count(h => h.ApiRttMs == 0);
            r.Line();
            r.Line($"RTT API nul sur les réponses intermédiaires : {zero}/{intermediate.Count} → {(zero == intermediate.Count ? "mesurer au chronomètre" : "RoundtripTime exploitable")}");
        }

        var statusesSeen = all.GroupBy(h => h.Status is { } s ? $"{s} ({(int)s})" : "exception").Select(g => $"{g.Key} ×{g.Count()}");
        r.Line($"Statuts rencontrés : {string.Join(", ", statusesSeen)}");
        foreach (var err in all.Where(h => h.Error is not null).Select(h => h.Error).Distinct())
        {
            r.Line($"Erreur : {err}");
        }

        if (hopCount == 0)
        {
            return;
        }

        // Suivi continu : un ping par saut, un tour par seconde.
        r.Title($"Suivi — {TrackingTours} tours à 1 tour/s, sauts 1 à {hopCount} (latence au chronomètre, X = sans réponse)");
        var tours = new List<Hop[]>();
        for (var tour = 0; tour < TrackingTours; tour++)
        {
            var sw = Stopwatch.StartNew();
            tours.Add(await Task.WhenAll(Enumerable.Range(1, hopCount).Select(ttl => SendAsync(target, ttl))));
            var wait = 1000 - (int)sw.ElapsedMilliseconds;
            if (wait > 0 && tour < TrackingTours - 1)
            {
                await Task.Delay(wait);
            }
        }

        for (var ttl = 1; ttl <= hopCount; ttl++)
        {
            var cells = tours.Select(t => t[ttl - 1]).Select(h => (h.HasResponder
                ? h.WallMs.ToString("F0", CultureInfo.InvariantCulture) + (h.ApiRttMs > 0 ? "/" + h.ApiRttMs.ToString(CultureInfo.InvariantCulture) : "")
                : "X").PadLeft(10));
            var who = tours.Select(t => t[ttl - 1]).Where(h => h.HasResponder).Select(h => h.Address!.ToString()).Distinct();
            r.Line($"Saut {ttl,2} {string.Join("", cells)}  {string.Join(" | ", who)}");
        }

        r.Line("(valeur = chrono ms ; /n = RoundtripTime de l'API si non nul)");
    }

    private static async Task<IPAddress?> ResolveAsync(Report r, string input, AddressFamily? family)
    {
        IPAddress[] addresses;
        if (IPAddress.TryParse(input, out var ip))
        {
            addresses = [ip];
        }
        else
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                addresses = await Dns.GetHostAddressesAsync(input, cts.Token);
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException or ArgumentException)
            {
                r.Line($"Impossible de résoudre « {input} » : {ex.GetType().Name} — {ex.Message}");
                return null;
            }
        }

        r.Line($"Saisie      : {input}");
        r.Line($"Adresses    : {string.Join(", ", addresses.Select(a => a.ToString()))}");
        var chosen = addresses.FirstOrDefault(a => family is null
            ? a.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6
            : a.AddressFamily == family);
        if (chosen is null)
        {
            r.Line("Aucune adresse dans la famille demandée.");
        }

        return chosen;
    }

    private static async Task<Hop> SendAsync(IPAddress target, int ttl)
    {
        using var ping = new Ping();
        var sw = Stopwatch.StartNew();
        try
        {
            var reply = await ping.SendPingAsync(target, TimeoutMs, Payload, new PingOptions(ttl, false));
            sw.Stop();
            return new Hop(ttl, reply.Status, reply.Address, reply.RoundtripTime, sw.Elapsed.TotalMilliseconds, null);
        }
        catch (Exception ex) when (ex is PingException or SocketException or InvalidOperationException or PlatformNotSupportedException)
        {
            sw.Stop();
            var inner = ex.InnerException is { } i ? $" ← {i.GetType().Name} : {i.Message}" : "";
            return new Hop(ttl, null, null, 0, sw.Elapsed.TotalMilliseconds, $"{ex.GetType().Name} : {ex.Message}{inner}");
        }
    }

    private static string FormatHop(Hop h)
    {
        var status = h.Status?.ToString() ?? "EXCEPTION";
        var code = h.Status is { } s ? ((int)s).ToString(CultureInfo.InvariantCulture) : "—";
        var address = h.Error ?? h.Address?.ToString() ?? "(null)";
        return $"{h.Ttl,3}  {status,-24} {code,6}  {address,-42} {h.ApiRttMs,7} {h.WallMs,8:F1}";
    }
}

using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace PacketWatch.V3Check;

/// <summary>
/// <c>icmp &lt;cible&gt; [--source ip] [--ttl n] [--count n] [--timeout ms] [--interval ms] [--raw]</c> :
/// ping natif (adresse source imposée, sans admin) comparé au <c>Ping</c> de .NET, envoi par envoi (plan V3 §A1, lot 25).
/// </summary>
internal static class IcmpCommand
{
    private sealed record Sample(string Status, long RttMs, IPAddress? From, long StopwatchMs);

    public static Task<int> RunAsync(string[] args, string outDir)
    {
        if (args.Length == 0 || args[0].StartsWith('-'))
        {
            Console.WriteLine("Usage : PacketWatch.V3Check icmp <cible> [--source <ip>] [--ttl n] [--count n] [--timeout ms] [--interval ms] [--raw]");
            return Task.FromResult(1);
        }

        var target = args[0];
        string? sourceText = null;
        int ttl = 128, count = 10, timeout = 1000, interval = 1000;
        var raw = false;
        for (var i = 1; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--source" when i + 1 < args.Length: sourceText = args[++i]; break;
                case "--ttl" when i + 1 < args.Length: ttl = Math.Clamp(Int(args[++i], ttl), 1, 255); break;
                case "--count" when i + 1 < args.Length: count = Math.Clamp(Int(args[++i], count), 1, 100_000); break;
                case "--timeout" when i + 1 < args.Length: timeout = Math.Clamp(Int(args[++i], timeout), 100, 10_000); break;
                case "--interval" when i + 1 < args.Length: interval = Math.Clamp(Int(args[++i], interval), 50, 60_000); break;
                case "--raw": raw = true; break;
                default: Console.WriteLine($"Option ignorée : {args[i]}"); break;
            }
        }

        var detail = Output.Safe(target) + (sourceText is null ? "" : "_src-" + Output.Safe(sourceText)) + (ttl != 128 ? $"_ttl{ttl}" : "");
        return Output.RunAsync(outDir, "icmp", detail, r => RunBodyAsync(r, target, sourceText, ttl, count, timeout, interval, raw));
    }

    private static async Task RunBodyAsync(Report r, string targetText, string? sourceText, int ttl, int count, int timeout, int interval, bool raw)
    {
        IPAddress? source = null;
        if (sourceText is not null && !IPAddress.TryParse(sourceText, out source))
        {
            r.Line($"Adresse source invalide : {sourceText}");
            return;
        }

        var target = await ResolveAsync(r, targetText, source?.AddressFamily);
        if (target is null)
        {
            return;
        }

        r.Title("Paramètres");
        r.Line($"Cible        : {targetText} → {target}");
        r.Line($"Source       : {(source is null ? "automatique (table de routage)" : source.ToString())}");
        var routed = Output.SourceFor(target);
        r.Line($"Route        : source {routed?.ToString() ?? "—"} · interface {Describe(routed)}");
        if (source is not null)
        {
            var itf = Output.InterfaceFor(source);
            r.Line($"Carte source : {(itf is null ? "AUCUNE carte ne porte cette adresse" : $"{itf.Name} ({itf.NetworkInterfaceType}, {itf.OperationalStatus})")}");
            if (routed is not null && !routed.Equals(source))
            {
                r.Line("               ≠ route automatique : l'envoi natif doit sortir par la carte imposée (à vérifier sur les réponses).");
            }
        }

        r.Line($"TTL / hop    : {ttl} · {count} envoi(s) · timeout {timeout} ms · intervalle {interval} ms · charge 32 octets");
        r.Line(".NET Ping     : adresse source non imposable (référence = route automatique)");

        if (!OperatingSystem.IsWindows())
        {
            r.Line("Envoi natif  : non disponible hors Windows (seul le Ping .NET est mesuré).");
        }

        var native = OperatingSystem.IsWindows() ? NativeSender.Create(target.AddressFamily, r) : null;
        try
        {
            r.Title("Envois (natif | .NET)");
            var nativeSamples = new List<Sample>();
            var dotnetSamples = new List<Sample>();
            var agree = 0;
            using var ping = new Ping();
            var payload = new byte[32];
            for (var i = 0; i < 32; i++)
            {
                payload[i] = (byte)('a' + i % 23);
            }

            for (var n = 1; n <= count; n++)
            {
                var tick = Stopwatch.StartNew();
                Sample? a = null;
                if (native is not null)
                {
                    a = await Task.Run(() => native.Send(source, target, payload, ttl, timeout, raw ? r : null));
                    nativeSamples.Add(a);
                }

                var b = await DotNetAsync(ping, target, payload, ttl, timeout);
                dotnetSamples.Add(b);
                var same = a is not null && a.Status == b.Status && Equals(a.From, b.From);
                if (same)
                {
                    agree++;
                }

                r.Line($"#{n,4}  {Stamp()}  natif : {Format(a)}  |  .NET : {Format(b)}  {(a is null ? "" : same ? "≡" : "≠")}");
                var wait = interval - (int)tick.ElapsedMilliseconds;
                if (wait > 0 && n < count)
                {
                    await Task.Delay(wait);
                }
            }

            r.Title("Bilan");
            if (native is not null)
            {
                Summary(r, "Natif", nativeSamples);
            }

            Summary(r, ".NET ", dotnetSamples);
            if (native is not null)
            {
                r.Line($"Concordance (statut + répondant) : {agree}/{count}");
                var ttlExpired = nativeSamples.Count(s => s.Status == "TtlExpired");
                if (ttlExpired > 0)
                {
                    var hop = nativeSamples.FirstOrDefault(s => s.Status == "TtlExpired")?.From;
                    r.Line($"TtlExpired natif : {ttlExpired} · répondant {hop} · RTT API {(nativeSamples.Where(s => s.Status == "TtlExpired").Max(s => s.RttMs))} ms max (0 attendu ⇒ chrono Stopwatch)");
                }
            }
        }
        finally
        {
            native?.Dispose();
        }
    }

    private static async Task<IPAddress?> ResolveAsync(Report r, string text, AddressFamily? family)
    {
        if (IPAddress.TryParse(text, out var parsed))
        {
            if (family is not null && parsed.AddressFamily != family)
            {
                r.Line($"La cible {parsed} n'est pas de la famille de la source ({family}).");
                return null;
            }

            return parsed;
        }

        try
        {
            var all = await Dns.GetHostAddressesAsync(text);
            var pick = all.FirstOrDefault(a => family is null ? a.AddressFamily == AddressFamily.InterNetwork : a.AddressFamily == family)
                       ?? all.FirstOrDefault(a => family is null || a.AddressFamily == family);
            if (pick is null)
            {
                r.Line($"Aucune adresse {(family is null ? "" : family + " ")}pour {text} ({string.Join(", ", all.Select(a => a.ToString()))}).");
            }

            return pick;
        }
        catch (SocketException ex)
        {
            r.Line($"Résolution impossible de {text} : {ex.SocketErrorCode}");
            return null;
        }
    }

    private static async Task<Sample> DotNetAsync(Ping ping, IPAddress target, byte[] payload, int ttl, int timeout)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var reply = await ping.SendPingAsync(target, timeout, payload, new PingOptions(ttl, false));
            var from = reply.Address is { } a && !a.Equals(IPAddress.Any) && !a.Equals(IPAddress.IPv6Any) ? a : null;
            return new Sample(reply.Status.ToString(), reply.RoundtripTime, from, sw.ElapsedMilliseconds);
        }
        catch (PingException ex)
        {
            return new Sample("PingException:" + (ex.InnerException?.GetType().Name ?? "?"), 0, null, sw.ElapsedMilliseconds);
        }
    }

    private static void Summary(Report r, string label, List<Sample> samples)
    {
        var groups = string.Join(" · ", samples.GroupBy(s => s.Status).Select(g => $"{g.Key} {g.Count()}"));
        var ok = samples.Where(s => s.Status is "Success" or "TtlExpired").ToList();
        var rtt = ok.Count == 0 ? "—" : $"min {ok.Min(s => s.StopwatchMs)} / moy {ok.Average(s => s.StopwatchMs):0.0} / max {ok.Max(s => s.StopwatchMs)} ms (Stopwatch)";
        var from = string.Join(", ", samples.Where(s => s.From is not null).Select(s => s.From!.ToString()).Distinct());
        r.Line($"{label} : {groups} · {rtt} · répondant(s) {(from.Length == 0 ? "—" : from)}");
    }

    private static string Format(Sample? s) =>
        s is null ? "—" : $"{s.Status,-22} {s.RttMs,4} ms (sw {s.StopwatchMs,4}) de {s.From?.ToString() ?? "—",-15}";

    private static string Describe(IPAddress? source)
    {
        var itf = source is null ? null : Output.InterfaceFor(source);
        return itf is null ? "—" : $"{itf.Name} ({itf.NetworkInterfaceType})";
    }

    private static string Stamp() => DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);

    private static int Int(string s, int fallback) =>
        int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;

    /// <summary>Handle ICMP natif (IPv4 ou IPv6), un envoi synchrone à la fois.</summary>
    private sealed class NativeSender : IDisposable
    {
        private readonly IntPtr _handle;
        private readonly AddressFamily _family;
        private readonly IntPtr _reply = Marshal.AllocHGlobal(Icmp.ReplyBufferSize);

        private NativeSender(IntPtr handle, AddressFamily family)
        {
            _handle = handle;
            _family = family;
        }

        public static NativeSender? Create(AddressFamily family, Report r)
        {
            try
            {
                var h = family == AddressFamily.InterNetworkV6 ? Icmp.Icmp6CreateFile() : Icmp.IcmpCreateFile();
                if (h == IntPtr.Zero || h == new IntPtr(-1))
                {
                    r.Line($"Envoi natif  : création du handle impossible ({Marshal.GetLastWin32Error()})");
                    return null;
                }

                r.Line($"Envoi natif  : {(family == AddressFamily.InterNetworkV6 ? "Icmp6CreateFile + Icmp6SendEcho2" : "IcmpCreateFile + IcmpSendEcho2Ex")} — handle ouvert");
                return new NativeSender(h, family);
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                r.Line($"Envoi natif  : {ex.GetType().Name}");
                return null;
            }
        }

        public Sample Send(IPAddress? source, IPAddress target, byte[] payload, int ttl, int timeout, Report? raw)
        {
            var options = new Icmp.IpOptionInformation { Ttl = (byte)ttl };
            var sw = Stopwatch.StartNew();
            uint replies;
            if (_family == AddressFamily.InterNetworkV6)
            {
                var src = Icmp.SockaddrIn6.From(source);
                var dst = Icmp.SockaddrIn6.From(target);
                replies = Icmp.Icmp6SendEcho2(_handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, ref src, ref dst,
                    payload, (ushort)payload.Length, ref options, _reply, Icmp.ReplyBufferSize, (uint)timeout);
            }
            else
            {
                replies = Icmp.IcmpSendEcho2Ex(_handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, Icmp.ToIpAddr(source), Icmp.ToIpAddr(target),
                    payload, (ushort)payload.Length, ref options, _reply, Icmp.ReplyBufferSize, (uint)timeout);
            }

            var elapsed = sw.ElapsedMilliseconds;
            var lastError = replies == 0 ? (uint)Marshal.GetLastWin32Error() : 0u;
            if (raw is not null)
            {
                var bytes = new byte[40];
                Marshal.Copy(_reply, bytes, 0, bytes.Length);
                raw.Line($"       brut : retour {replies} · GetLastError {Icmp.StatusName(lastError)} · {Convert.ToHexString(bytes)}");
            }

            // Retour 0 : erreur Win32 (< 11000) → pas de réponse lisible ; IP_STATUS (≥ 11000) → la réponse porte le statut.
            if (replies == 0 && lastError < 11000)
            {
                return new Sample(Icmp.Short(lastError), 0, null, elapsed);
            }

            uint status, rtt;
            IPAddress? from;
            if (_family == AddressFamily.InterNetworkV6)
            {
                var reply = Marshal.PtrToStructure<Icmp.Icmp6EchoReply>(_reply);
                status = reply.Status;
                rtt = reply.RoundTripTime;
                from = reply.Address.Address is { Length: 16 } a ? new IPAddress(a, reply.Address.ScopeId) : null;
            }
            else
            {
                from = new IPAddress(BitConverter.GetBytes((uint)Marshal.ReadInt32(_reply, 0)));
                status = (uint)Marshal.ReadInt32(_reply, 4);
                rtt = (uint)Marshal.ReadInt32(_reply, 8);
            }

            if (replies == 0 && status == 0)
            {
                status = lastError;
            }

            if (from is not null && (from.Equals(IPAddress.Any) || from.Equals(IPAddress.IPv6Any)))
            {
                from = null;
            }

            if (status is 11010)
            {
                from = null;
            }

            return new Sample(Icmp.Short(status), rtt, from, elapsed);
        }

        public void Dispose()
        {
            Icmp.IcmpCloseHandle(_handle);
            Marshal.FreeHGlobal(_reply);
        }
    }
}

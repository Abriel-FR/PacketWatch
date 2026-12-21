#:project ../../src/PacketWatch.Core/PacketWatch.Core.csproj

// Rapport Excel d'exemple (lot 21, relevé du poste au lot 31), à ouvrir dans Excel pour la vérification visuelle.
//
// Depuis le dossier de la solution :
//     dotnet run tools/XlsxSamples/GenerateReportSample.cs
//     dotnet run tools/XlsxSamples/GenerateReportSample.cs -- C:\dossier\de\sortie
//
// Écrit (par défaut dans tools/XlsxSamples/out/) :
//     rapport-exemple-1h.xlsx   test simulé d'une heure à 200 ms vers 8.8.8.8 (Ethernet) : pertes isolées, pics de latence,
//                               série de 6 pertes, pause de 2 min, coupure réseau de 8 s, changement de répondant au saut 5,
//                               saut 3 muet, saut 6 qui limite ses réponses ICMP, Wi-Fi indisponible (aucune carte),
//                               onglet « Données » inclus.
//     rapport-exemple-1h-sans-donnees.xlsx   le même, réglages par défaut de la fenêtre (sans « Données »).
//     Lot 31 : carte imposée (Ethernet), événements du poste (lien coupé / rétabli autour de la coupure réseau, bail DHCP
//              renouvelé, erreurs de carte), onglet « Poste » (états, compteurs, corrélation, cause probable « lien réseau »).
//     rapport-exemple-1h-no-host.xlsx   le même test lancé avec --no-host (onglet « Poste » en clair, aucun événement du poste).
//     rapport-exemple-1h.csv            CSV du test (format français, colonne finale « origine », lignes « poste »).

using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Export;
using PacketWatch.Core.Host;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;
using PacketWatch.Core.Wifi;

var outDir = args.Length > 0 ? args[0] : Path.Combine("tools", "XlsxSamples", "out");
Directory.CreateDirectory(outDir);

TimeZoneInfo zone;
try { zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Paris"); }
catch (TimeZoneNotFoundException) { zone = TimeZoneInfo.Local; }

var start = new DateTimeOffset(2026, 10, 25, 8, 15, 32, TimeSpan.FromHours(1));
const int Interval = 200;
const int DurationMs = 60 * 60 * 1000;
var target = IPAddress.Parse("8.8.8.8");
var route = new RouteInfo(IPAddress.Parse("192.168.1.25"), "Ethernet", "Intel(R) Ethernet Connection (17) I219-V", InterfaceKind.Ethernet);
var rng = new Random(21);

// Événements (ms depuis le démarrage).
const int PauseAt = 20 * 60_000, PauseEnd = 22 * 60_000;
const int BurstAt = 12 * 60_000 + 30_000;                    // 6 pertes consécutives
const int LostAt = 41 * 60_000 + 10_000, RestoredAt = LostAt + 8_000;
const int ChangeAt = 35 * 60_000;
const int DhcpAt = 30 * 60_000, ErrorsAt = 52 * 60_000;      // lot 31 : événements du poste sans perte

// Lot 31 : événements du poste tels que levés (marquages) ; les versions complétées sont dans le relevé joint à l'export.
HostEvent[] hostRaised =
[
    new(start.AddMilliseconds(LostAt + 300), HostEventKind.LinkDown, "{ETH-1}", "1 Gb/s"),
    new(start.AddMilliseconds(RestoredAt + 150), HostEventKind.LinkUp, "{ETH-1}", null, "1 Gb/s") { Duration = TimeSpan.FromMilliseconds(RestoredAt + 150 - LostAt - 300) },
    new(start.AddMilliseconds(DhcpAt), HostEventKind.DhcpRenewed, "{ETH-1}", null, "20 h 00 min"),
    new(start.AddMilliseconds(ErrorsAt), HostEventKind.AdapterErrors, "{ETH-1}") { CounterDelta = new AdapterCounters(3, 0, 0, null) },
];

var results = new ResultStore();
var markers = new List<SessionMarker>();
var seq = 0;
var pausedLogged = false;
var lostLogged = false;
for (var t = 0; t < DurationMs; t += Interval)
{
    if (t >= PauseAt && t < PauseEnd)
    {
        if (!pausedLogged)
        {
            markers.Add(new SessionMarker(seq, PauseAt, MarkerKind.Paused));
            markers.Add(new SessionMarker(seq, PauseEnd, MarkerKind.Resumed));
            pausedLogged = true;
        }

        continue;
    }

    if (t >= LostAt && !lostLogged)
    {
        markers.Add(new SessionMarker(seq, LostAt, MarkerKind.NetworkLost));
        lostLogged = true;
    }

    if (t >= LostAt + 300 && markers.All(m => m.HostEvent?.Kind != HostEventKind.LinkDown))
    {
        markers.Add(new SessionMarker(seq, LostAt + 300, MarkerKind.HostEvent, HostEvent: hostRaised[0]));   // relevé 300 ms après la 1re perte
    }

    if (t >= RestoredAt && markers.Count(m => m.Kind == MarkerKind.NetworkRestored) == 0)
    {
        markers.Add(new SessionMarker(seq, RestoredAt, MarkerKind.NetworkRestored, route));
        markers.Add(new SessionMarker(seq, RestoredAt + 150, MarkerKind.HostEvent, HostEvent: hostRaised[1]));
    }

    if (t >= DhcpAt && markers.All(m => m.HostEvent?.Kind != HostEventKind.DhcpRenewed))
    {
        markers.Add(new SessionMarker(seq, DhcpAt, MarkerKind.HostEvent, HostEvent: hostRaised[2]));
    }

    if (t >= ErrorsAt && markers.All(m => m.HostEvent?.Kind != HostEventKind.AdapterErrors))
    {
        markers.Add(new SessionMarker(seq, ErrorsAt, MarkerKind.HostEvent, HostEvent: hostRaised[3]));
    }

    if (t >= ChangeAt + 600 && markers.All(m => m.Kind != MarkerKind.PathChanged))
    {
        markers.Add(new SessionMarker(seq, ChangeAt + 600, MarkerKind.PathChanged,
            PathChange: new PathChange(5, IPAddress.Parse("203.0.113.11"), IPAddress.Parse("203.0.113.19"))));
    }

    ProbeStatus status;
    ushort rtt = 0;
    if (t >= LostAt && t < RestoredAt) status = ProbeStatus.NetworkUnavailable;
    else if (t >= BurstAt && t < BurstAt + 6 * Interval) status = ProbeStatus.Timeout;
    else if (rng.NextDouble() < 0.002) status = ProbeStatus.Timeout;
    else
    {
        status = ProbeStatus.Success;
        var x = rng.NextDouble();
        rtt = (ushort)(x < 0.002 ? rng.Next(150, 260) : x < 0.012 ? rng.Next(50, 149) : 10 + rng.Next(0, 9));
    }

    results.Append(new ProbeResult(seq, t, 0, ProbeStatus.Pending));
    results.Complete(new ProbeResult(seq, t, rtt, status));
    seq++;
}

var captured = results[results.Count - 1].OffsetMs + Interval;

// ------------------------------------------------------------------ Chemin : 9 sauts, un tour par seconde

string?[] addresses =
[
    "192.168.1.254", "10.0.0.1", null, "203.0.113.31", "203.0.113.11", "203.0.113.21", "198.51.100.68", "198.51.100.135", "8.8.8.8",
];
string?[] names =
[
    "box.lan", null, null, "lag-10.region1.example.net", "ae41-0.region2.example.net", "198.51.100.26", null, null, "dns.google",
];
int[] baseRtt = [1, 3, 0, 6, 8, 9, 10, 11, 12];
var stores = new Dictionary<int, IHopSampleStore>();
var samples = Enumerable.Range(0, 9).Select(_ => new List<HopSample>()).ToArray();
var round = 0;
for (var t = 300; t < captured; t += 1000)
{
    if (t >= PauseAt && t < PauseEnd) continue;
    for (var h = 0; h < 9; h++)
    {
        var offset = t + 2;
        var level = SignalLevel.Good;
        ProbeStatus status;
        ushort rtt = 0;
        byte responder = 0;
        if (t >= LostAt && t < RestoredAt) { status = ProbeStatus.NetworkUnavailable; level = SignalLevel.Lost; responder = HopSample.NoResponder; }
        else if (addresses[h] is null) { status = ProbeStatus.Timeout; level = SignalLevel.Silent; responder = HopSample.NoResponder; }
        else if (h == 5 && t > captured - 90_000 && rng.NextDouble() < 0.25) { status = ProbeStatus.Timeout; level = SignalLevel.Lost; responder = HopSample.NoResponder; }
        else
        {
            status = ProbeStatus.Success;
            rtt = (ushort)(baseRtt[h] + rng.Next(0, 3));
            var profile = h < 2 ? ThresholdProfile.Lan : ThresholdProfile.Internet;
            level = rtt < profile.MediumFromMs ? SignalLevel.Good : rtt < profile.BadFromMs ? SignalLevel.Medium : SignalLevel.Bad;
            if (h == 4 && t >= ChangeAt) responder = 1;
        }

        samples[h].Add(new HopSample(round, offset, rtt, status, level, responder));
    }

    round++;
}

var hops = new List<PathHop>();
for (var h = 0; h < 9; h++)
{
    stores[h + 1] = new ListStore(samples[h]);
    var ok = samples[h].Where(s => s.IsSuccess).ToList();
    var lost = samples[h].Count(s => s.IsLoss);
    var stats = new StatisticsSnapshot(samples[h].Count(s => s.Level != SignalLevel.Silent), ok.Count, lost,
        ok.Count > 0 ? ok.Min(s => s.RttMs) : null, ok.Count > 0 ? ok.Average(s => s.RttMs) : null, ok.Count > 0 ? ok.Max(s => s.RttMs) : null,
        0, null);
    var recentWindow = samples[h].Where(s => s.OffsetMs >= captured - 60_000 && s.Level != SignalLevel.Silent).ToList();
    var recent = recentWindow.Count == 0 ? 0 : recentWindow.Count(s => s.IsLoss) * 100.0 / recentWindow.Count;
    var responders = new List<HopResponder>();
    if (addresses[h] is { } a)
    {
        if (h == 4)
        {
            responders.Add(new HopResponder(IPAddress.Parse(a), names[h], null, ok.Count(s => s.ResponderIndex == 0), ok.Where(s => s.ResponderIndex == 0).Max(s => s.Round)));
            responders.Add(new HopResponder(IPAddress.Parse("203.0.113.19"), "ae42-0.region2.example.net", null, ok.Count(s => s.ResponderIndex == 1), round - 1));
        }
        else
        {
            responders.Add(new HopResponder(IPAddress.Parse(a), names[h], h == 0 ? "Freebox SAS" : null, ok.Count, round - 1));
        }
    }

    var role = h == 0 ? HopRole.Gateway : h == 8 ? HopRole.Destination : h == 1 ? HopRole.PrivateNetwork : HopRole.None;
    hops.Add(new PathHop(h + 1, responders, responders.LastOrDefault(), role, h < 2 ? ThresholdProfile.Lan : ThresholdProfile.Internet,
        addresses[h] is null, false, stats, recent));
}

var path = new PathSnapshot(PathState.Stopped, target, hops, round, true, ChangeAt + 600, captured - 25_000,
    [new PathFinding(PathFindingKind.NotPropagated, 6, hops[5].RecentLossPercent, hops[8].RecentLossPercent)])
{
    Rediscoveries = 118,
};

// ------------------------------------------------------------------ Réseaux à proximité (poste Ethernet : pas de Wi-Fi)

var nearbyAt = start.AddMilliseconds(captured - 600_000);
NearbyTarget Target(string ip, TargetRoles roles, string? host, string? mac, string? vendor, int? agoSeconds, ThresholdProfile profile) =>
    new(IPAddress.Parse(ip), roles, host, mac is null ? null : PhysicalAddress.Parse(mac), new MacVendor(vendor, false),
        agoSeconds is { } s ? TimeSpan.FromSeconds(s) : null, profile);
var targets = new NearbyTargetsSnapshot(nearbyAt, route,
[
    Target("192.168.1.254", TargetRoles.Gateway | TargetRoles.Dns | TargetRoles.Dhcp, "box.lan", "F4-CA-E5-11-22-33", "Freebox SAS", 4, ThresholdProfile.Lan),
    Target("fe80::f6ca:e5ff:fe11:2233", TargetRoles.Gateway, null, "F4-CA-E5-11-22-33", "Freebox SAS", 4, ThresholdProfile.Lan),
    Target("192.168.1.20", TargetRoles.Neighbor, "nas.lan", "00-11-32-AA-BB-CC", "Synology Incorporated", 8, ThresholdProfile.Lan),
    Target("192.168.1.30", TargetRoles.Neighbor, null, "3C-52-82-AA-BB-CC", "HP Inc.", 95, ThresholdProfile.Lan),
    Target("8.8.8.8", TargetRoles.InternetLandmark, "dns.google", null, null, null, ThresholdProfile.Internet),
    Target("1.1.1.1", TargetRoles.InternetLandmark, "one.one.one.one", null, null, null, ThresholdProfile.Internet),
    Target("9.9.9.9", TargetRoles.InternetLandmark, "dns9.quad9.net", null, null, null, ThresholdProfile.Internet),
]);
var wifi = WifiScanResult.Unavailable(WifiAvailability.NoAdapter, nearbyAt);

// ------------------------------------------------------------------ Relevé du poste (lot 31)

HostEvent[] hostEvents =
[
    new(start.AddSeconds(-40), HostEventKind.DnsChanged, "{ETH-1}", "1.1.1.1", "192.168.1.254"),   // avant le test : sans impact
    hostRaised[2],
    hostRaised[0] with { Duration = hostRaised[1].Duration },
    hostRaised[1],
    hostRaised[3] with { CounterDelta = new AdapterCounters(7, 0, 0, null), Count = 3 },
];
HostSnapshot HostState(int offsetMs, AdapterCounters counters) => new(start.AddMilliseconds(offsetMs), "{ETH-1}", "Ethernet",
    InterfaceKind.Ethernet, true, 1_000_000_000, [route.SourceAddress], [IPAddress.Parse("192.168.1.254")], [IPAddress.Parse("192.168.1.254")],
    IPAddress.Parse("192.168.1.254"), "68:A3:78:11:22:33", "Freebox SAS", false, null, counters);
var hostOptions = new HostOptions();
var correlation = HostCorrelator.Instance.Correlate(results, results.Count, hostEvents, start, hostOptions);
var host = new HostExportSnapshot(HostState(0, new AdapterCounters(12, 0, 0, null)), HostState(captured, new AdapterCounters(19, 0, 0, null)),
    hostEvents, correlation);
Console.WriteLine($"Corrélation : {correlation.Series.Count} séries, {correlation.LinkedCount} liées, cause {correlation.ProbableCause?.ToString() ?? "aucune"}");

// ------------------------------------------------------------------ Export

var card = new SourceInterface("{ETH-1}", 13, "Ethernet", route.InterfaceDescription, InterfaceKind.Ethernet, [route.SourceAddress]);
var info = new SessionInfo("8.8.8.8", target, ThresholdProfile.Internet, start, route) { SourceInterface = card };
var source = new ExportSource(info, results, results.Count, markers, path, stores, round, captured, StatisticsSnapshot.Empty)
{
    State = SessionState.Stopped,
    Stability = StabilityState.MinorInstability,
    Options = new SessionOptions("8.8.8.8") { Probe = new ProbeOptions { IntervalMs = Interval }, SourceInterface = card },
    Nearby = new NearbySnapshot(targets, wifi),
    Host = host,
};
var noHost = source with
{
    Markers = markers.Where(m => m.Kind != MarkerKind.HostEvent).ToArray(),
    Host = HostExportSnapshot.Off,
    Options = source.Options with { Host = new HostOptions { Enabled = false } },
};

var exporter = new XlsxReportExporter(new CsvExporter(zone), timeProvider: new FixedTime(start.AddMilliseconds(captured + 75_000)), machineName: "PC-EXEMPLE");
foreach (var (name, withData, src) in new[]
         {
             ("rapport-exemple-1h.xlsx", true, source), ("rapport-exemple-1h-sans-donnees.xlsx", false, source),
             ("rapport-exemple-1h-no-host.xlsx", false, noHost),
         })
{
    var options = new ExportOptions { IncludeRawData = withData };
    var estimate = exporter.Estimate(src, options);
    var file = Path.Combine(outDir, name);
    var sw = Stopwatch.StartNew();
    var result = await exporter.ExportAsync(src, options, file, null, CancellationToken.None);
    sw.Stop();
    if (!result.Success)
    {
        Console.Error.WriteLine($"Échec : {result.Error} {result.Detail}");
        return 1;
    }

    Console.WriteLine($"{file} : {new FileInfo(file).Length:N0} octets (estimé {estimate.EstimatedBytes:N0}), {result.RowsWritten:N0} lignes "
                      + $"(estimé {estimate.TotalRows:N0}), grille {estimate.GridRows} lignes, données {estimate.DataRows:N0} lignes, {sw.ElapsedMilliseconds} ms");
}

// CSV du test (lot 31 : colonne finale « origine », lignes « poste »).
{
    var csvFile = Path.Combine(outDir, "rapport-exemple-1h.csv");
    var csvResult = await new CsvExporter(zone).ExportAsync(source,
        new ExportOptions { FileFormat = ExportFileFormat.Csv, IncludeSummary = false }, csvFile, null, null, CancellationToken.None);
    if (!csvResult.Success)
    {
        Console.Error.WriteLine($"Échec : {csvResult.Error} {csvResult.Detail}");
        return 1;
    }

    Console.WriteLine($"{csvFile} : {new FileInfo(csvFile).Length:N0} octets, {csvResult.RowsWritten:N0} lignes");
}

return 0;

/// <summary>Date « Exporté le » fixe : une minute après la fin du test simulé.</summary>
sealed class FixedTime(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
}

/// <summary>Magasin d'échantillons en liste (le magasin du Core n'expose pas l'écriture).</summary>
sealed class ListStore(List<HopSample> samples) : IHopSampleStore
{
    public int FirstRound => 0;
    public int EndRound => samples.Count;
    public HopSample this[int round] => samples[round];

    public int CopyTo(int startRound, Span<HopSample> destination)
    {
        var n = Math.Clamp(samples.Count - startRound, 0, destination.Length);
        for (var i = 0; i < n; i++) destination[i] = samples[startRound + i];
        return n;
    }
}

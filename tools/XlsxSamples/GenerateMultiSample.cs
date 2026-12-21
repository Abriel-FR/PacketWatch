#:project ../../src/PacketWatch.Core/PacketWatch.Core.csproj

// Rapport multi-cibles d'exemple (lot 31), à ouvrir dans Excel pour la vérification visuelle.
//
// Depuis le dossier de la solution :
//     dotnet run tools/XlsxSamples/GenerateMultiSample.cs
//     dotnet run tools/XlsxSamples/GenerateMultiSample.cs -- C:\dossier\de\sortie
//
// Écrit (par défaut dans tools/XlsxSamples/out/) :
//     multi-exemple-21min.xlsx   diagnostic multi-cibles simulé de 21 min à 200 ms vers 8.8.8.8 (Ethernet, carte automatique) :
//                                passerelle · DNS, opérateur, Internet, destination ; « nas.lan » ajouté à chaud à 10 min ;
//                                pause d'une minute à 15 min ; bail DHCP renouvelé à 5 min ; câble WAN de la box débranché
//                                20 s à 20 min (opérateur, Internet et destination perdent ensemble) → verdict « accès opérateur ».
//                                Onglets Récap, Couloirs, Poste, Données.
//     multi-exemple-21min.csv    CSV multi-cibles (format français, une ligne par (tour, cible) + événements).

using System.Diagnostics;
using System.Net;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Export;
using PacketWatch.Core.Host;
using PacketWatch.Core.Multi;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

var outDir = args.Length > 0 ? args[0] : Path.Combine("tools", "XlsxSamples", "out");
Directory.CreateDirectory(outDir);

TimeZoneInfo zone;
try { zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Paris"); }
catch (TimeZoneNotFoundException) { zone = TimeZoneInfo.Local; }

var start = new DateTimeOffset(2026, 10, 26, 9, 30, 12, TimeSpan.FromHours(1));
const int Interval = 200;
const int Rounds = 21 * 60 * 1000 / Interval - 300;          // 21 min moins la minute de pause
const int AddedAt = 10 * 60 * 1000 / Interval;               // nas.lan ajouté à 10 min
const int PauseRound = 15 * 60 * 1000 / Interval, PauseMs = 60_000;
const int WanFrom = (20 * 60 * 1000 - PauseMs) / Interval, WanTo = WanFrom + 100;   // 20 s de pertes
const int DhcpRound = 5 * 60 * 1000 / Interval;
var route = new RouteInfo(IPAddress.Parse("192.168.1.50"), "Ethernet", "Realtek PCIe GbE Family Controller", InterfaceKind.Ethernet);
var rng = new Random(31);

int OffsetOf(int round) => round * Interval + (round >= PauseRound ? PauseMs : 0) + 1;

(string Id, LaneRole Role, string Label, string Ip, int First, int BaseRtt)[] lanes =
[
    ("gw", LaneRole.Gateway, "Passerelle · DNS", "192.168.1.254", 0, 1),
    ("c1", LaneRole.Custom, "nas.lan", "192.168.1.20", AddedAt, 1),
    ("op", LaneRole.Operator, "Opérateur", "203.0.113.31", 0, 6),
    ("net", LaneRole.Internet, "Internet", "1.1.1.1", 0, 10),
    ("dst", LaneRole.Destination, "8.8.8.8", "8.8.8.8", 0, 12),
];

var stores = new Dictionary<string, IResultStore>();
var raw = new Dictionary<string, ResultStore>();
foreach (var lane in lanes)
{
    var store = new ResultStore();
    for (var r = 0; r < Rounds; r++)
    {
        if (r < lane.First)
        {
            store.Append(new ProbeResult(r, -1, 0, ProbeStatus.Pending));
            continue;
        }

        var t = OffsetOf(r);
        var wan = r >= WanFrom && r < WanTo && lane.Id is "op" or "net" or "dst";
        var lost = wan || rng.NextDouble() < (lane.Id == "dst" ? 0.001 : 0.0003);
        var x = rng.NextDouble();
        var rtt = (ushort)(lane.BaseRtt + rng.Next(0, 3) + (x < 0.003 ? rng.Next(40, 160) : 0));
        store.Append(new ProbeResult(r, t, 0, ProbeStatus.Pending));
        store.Complete(new ProbeResult(r, t, lost ? (ushort)0 : rtt, lost ? ProbeStatus.Timeout : ProbeStatus.Success));
    }

    stores[lane.Id] = store;
    raw[lane.Id] = store;
}

// Statistiques par couloir (comme StatisticsAccumulator) et pertes simultanées (fenêtre de 60 s, cumul).
var classifier = SignalClassifier.Instance;
var windowFrom = Rounds - 60_000 / Interval;
var dstStore = raw["dst"];
var snapshots = new List<LaneSnapshot>();
foreach (var lane in lanes)
{
    var store = raw[lane.Id];
    long sent = 0, ok = 0, lost = 0, sum = 0, jitterSum = 0, jitterN = 0;
    int? min = null, max = null, worstAt = null;
    int streak = 0, worst = 0, previous = -1, windowLost = 0, windowDone = 0, simWindow = 0, dstWindowLost = 0, simTotal = 0, dstTotalLost = 0;
    for (var r = lane.First; r < Rounds; r++)
    {
        var p = store[r];
        sent++;
        var d = dstStore[r];
        if (p.IsSuccess)
        {
            ok++;
            sum += p.RttMs;
            min = Math.Min(min ?? int.MaxValue, p.RttMs);
            max = Math.Max(max ?? 0, p.RttMs);
            if (previous >= 0) { jitterSum += Math.Abs(p.RttMs - previous); jitterN++; }
            previous = p.RttMs;
            streak = 0;
        }
        else
        {
            lost++;
            if (++streak > worst) { worst = streak; worstAt = p.OffsetMs - (streak - 1) * Interval; }
        }

        if (d.IsFailure) dstTotalLost++;
        if (d.IsFailure && p.IsFailure) simTotal++;
        if (r >= windowFrom)
        {
            windowDone++;
            if (p.IsFailure) windowLost++;
            if (d.IsFailure) dstWindowLost++;
            if (d.IsFailure && p.IsFailure) simWindow++;
        }
    }

    var stats = new StatisticsSnapshot(sent, ok, lost, min, ok == 0 ? null : (double)sum / ok, max, worst, worstAt,
        jitterN == 0 ? null : (double)jitterSum / jitterN);
    var isDst = lane.Role == LaneRole.Destination;
    snapshots.Add(new LaneSnapshot(new LaneDefinition(lane.Id, lane.Role, lane.Label, lane.Ip) { MergedWithDns = lane.Id == "gw" },
        IPAddress.Parse(lane.Ip), lane.First, stats, windowDone == 0 ? 0 : windowLost * 100.0 / windowDone,
        isDst || dstWindowLost == 0 ? null : simWindow * 100.0 / dstWindowLost,
        isDst || dstTotalLost == 0 ? null : simTotal * 100.0 / dstTotalLost));
}

var dstWindowLoss = snapshots[^1].WindowLossPercent;
var verdict = new LocalizationVerdict(LocalizationZone.OperatorAccess, "op", dstWindowLoss, false);
var snapshot = new MultiSnapshot(Rounds, snapshots, verdict);

// Marquages communs : pause, bail DHCP renouvelé (poste).
var dhcp = new HostEvent(start.AddMilliseconds(OffsetOf(DhcpRound) - 120), HostEventKind.DhcpRenewed, "{ETH-1}", null, "20 h 00 min");
var markers = new List<SessionMarker>
{
    new(DhcpRound, OffsetOf(DhcpRound) - 120, MarkerKind.HostEvent, HostEvent: dhcp),
    new(PauseRound, OffsetOf(PauseRound) - PauseMs - 100, MarkerKind.Paused),
    new(PauseRound, OffsetOf(PauseRound) - 100, MarkerKind.Resumed),
};

HostSnapshot HostState(int offsetMs) => new(start.AddMilliseconds(offsetMs), "{ETH-1}", "Ethernet", InterfaceKind.Ethernet, true,
    1_000_000_000, [route.SourceAddress], [IPAddress.Parse("192.168.1.254")], [IPAddress.Parse("192.168.1.254")],
    IPAddress.Parse("192.168.1.254"), "68:A3:78:11:22:33", "Freebox SAS", false, null, new AdapterCounters(0, 0, 0, 0));
var captured = OffsetOf(Rounds - 1) + Interval;
var correlation = HostCorrelator.Instance.Correlate(dstStore, Rounds, [dhcp], start, new HostOptions());
var host = new HostExportSnapshot(HostState(0), HostState(captured), [dhcp], correlation);

var info = new SessionInfo("8.8.8.8", IPAddress.Parse("8.8.8.8"), ThresholdProfile.Internet, start, route);
var source = new MultiExportSource(info, snapshot, stores, Rounds, markers, captured)
{
    State = SessionState.Stopped,
    Options = new MultiTargetOptions("8.8.8.8") { Probe = new ProbeOptions { IntervalMs = Interval } },
    Host = host,
};

var exporter = new XlsxMultiReportExporter(zone, timeProvider: new FixedTime(start.AddMilliseconds(captured + 45_000)), machineName: "PC-EXEMPLE");
foreach (var (name, options) in new[]
         {
             ("multi-exemple-21min.xlsx", new ExportOptions { IncludeRawData = true }),
             ("multi-exemple-21min.csv", new ExportOptions { FileFormat = ExportFileFormat.Csv }),
         })
{
    var estimate = exporter.Estimate(source, options);
    var file = Path.Combine(outDir, name);
    var sw = Stopwatch.StartNew();
    var result = await exporter.ExportAsync(source, options, file, null, CancellationToken.None);
    sw.Stop();
    if (!result.Success)
    {
        Console.Error.WriteLine($"Échec : {result.Error} {result.Detail}");
        return 1;
    }

    Console.WriteLine($"{file} : {new FileInfo(file).Length:N0} octets (estimé {estimate.EstimatedBytes:N0}), {result.RowsWritten:N0} lignes "
                      + $"(estimé {estimate.TotalRows:N0}), couloirs {estimate.GridRows} lignes, données {estimate.DataRows:N0} lignes, {sw.ElapsedMilliseconds} ms");
}

Console.WriteLine($"Verdict : {MultiReportText.VerdictTitle(verdict.Zone)} · {MultiReportText.Chain(snapshot, route.SourceAddress.ToString())}");
return 0;

/// <summary>Date « Exporté le » fixe.</summary>
sealed class FixedTime(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
}

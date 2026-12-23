// Essai jetable : le code livré, sur un réseau d'essai. À retirer de la branche.
using System.Diagnostics;
using System.Net;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Service;

var permission = new RouterReplyPermission();
if (args[0] == "--autoriser")
{
    Console.WriteLine($"demande : {await permission.RequestAsync()} ; règle présente : {await permission.IsGrantedAsync(default)}");
    return;
}

var target = IPAddress.Parse(args[0]);
Console.WriteLine($"{Environment.UserName} règle présente : {await permission.IsGrantedAsync(default)}");
await using var tracker = new PathTracker(new PathOptions(), new TtlPingSender());
tracker.Start(target, Stopwatch.GetTimestamp());
await Task.Delay(9000);
var path = tracker.Snapshot();
Console.WriteLine($"{target} route : {string.Join(" > ", path.Hops.Select(h => h.Current?.Address.ToString() ?? "muet"))} atteint={path.DestinationReached} ttl={path.ReplyTtl} retour={ReturnRoute.From(path)} piste={ReturnRoute.From(path)?.IsProbablyDifferent}");
foreach (var port in args.Skip(1).Select(int.Parse))
{
    var start = Stopwatch.GetTimestamp();
    var report = await new ServiceTester().RunAsync(new ServiceTarget(target.ToString(), port, false), new ServiceTestOptions(), null, default);
    var step = report[ServiceStep.Port];
    var route = await new ServiceRouteTracer().TraceAsync(new IPEndPoint(target, port), null, step, path, default);
    Console.WriteLine($"  {port,5} {step.Issue,-14} {route?.Verdict.ToString() ?? "rien",-17} dernier={route?.LastHop} {route?.Last} suivant={route?.Next} refus={route?.RefusedBy} caché={route?.AreRepliesHidden} [{string.Join(',', route?.Answering ?? [])}] {Stopwatch.GetElapsedTime(start).TotalSeconds:0.0} s");
}

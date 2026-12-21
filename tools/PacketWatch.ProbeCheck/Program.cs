// Outil de validation du lot 3 (non livré) : PacketWatch.ProbeCheck <destination> [--interval 100|200|500|1000] [--timeout ms] [--count n] [-4|-6]
// Affiche les pings dans l'ordre de séquence, même quand les réponses arrivent dans le désordre. Ctrl+C pour arrêter.
using System.Globalization;
using PacketWatch.Core.Probing;

const int PerLine = 60;

string? destination = null;
var options = new ProbeOptions();
var family = AddressFamilyPreference.Any;
var count = 0;

for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--interval" when i + 1 < args.Length:
            options = options with { IntervalMs = int.Parse(args[++i], CultureInfo.InvariantCulture) };
            break;
        case "--timeout" when i + 1 < args.Length:
            options = options with { TimeoutMs = int.Parse(args[++i], CultureInfo.InvariantCulture) };
            break;
        case "--count" when i + 1 < args.Length:
            count = int.Parse(args[++i], CultureInfo.InvariantCulture);
            break;
        case "-4":
            family = AddressFamilyPreference.IPv4Only;
            break;
        case "-6":
            family = AddressFamilyPreference.IPv6Only;
            break;
        default:
            destination = args[i];
            break;
    }
}

if (destination is null)
{
    Console.WriteLine("Usage : PacketWatch.ProbeCheck <destination> [--interval 100|200|500|1000] [--timeout ms] [--count n] [-4|-6]");
    return 1;
}

var resolution = await new DestinationResolver().ResolveAsync(destination, family, CancellationToken.None);
if (!resolution.Success)
{
    Console.WriteLine($"Résolution impossible : {resolution.Error}");
    return 2;
}

var target = resolution.Address!;
Console.WriteLine($"Destination : {destination}  →  {target}");
Console.WriteLine($"Intervalle {options.IntervalMs} ms · timeout {options.TimeoutMs} ms · {options.PacketSize} octets · max en vol {options.MaxInFlight}");
Console.WriteLine("| réponse  X échec  (ordre de séquence)");
Console.WriteLine();

var gate = new object();
var results = new SortedDictionary<int, ProbeResult>();
var started = DateTime.Now;
var printed = 0;
long received = 0, lost = 0, rttSum = 0;
int rttMin = int.MaxValue, rttMax = 0, outOfOrder = 0, lastCompleted = -1, maxInFlight = 0, inFlight = 0;
var done = new TaskCompletionSource();

using var sender = new PingSender();
await using var scheduler = new ProbeScheduler(sender);

scheduler.ProbeSent += r =>
{
    lock (gate)
    {
        inFlight++;
        maxInFlight = Math.Max(maxInFlight, inFlight);
    }
};

scheduler.ProbeCompleted += r =>
{
    lock (gate)
    {
        inFlight--;
        if (r.Sequence < lastCompleted)
        {
            outOfOrder++;
        }

        lastCompleted = Math.Max(lastCompleted, r.Sequence);
        if (r.IsSuccess)
        {
            received++;
            rttSum += r.RttMs;
            rttMin = Math.Min(rttMin, r.RttMs);
            rttMax = Math.Max(rttMax, r.RttMs);
        }
        else
        {
            lost++;
        }

        results[r.Sequence] = r;

        // N'imprime que le préfixe contigu : la grille reste dans l'ordre d'envoi.
        while (results.Remove(printed, out var next))
        {
            if (printed % PerLine == 0)
            {
                Console.Write($"{(printed == 0 ? "" : Environment.NewLine)}{started.AddMilliseconds(next.OffsetMs):HH:mm:ss}  ");
            }

            Console.ForegroundColor = next.IsSuccess ? ConsoleColor.Green : ConsoleColor.Red;
            Console.Write(next.IsSuccess ? '|' : 'X');
            Console.ResetColor();
            printed++;
        }

        if (count > 0 && printed >= count)
        {
            done.TrySetResult();
        }
    }
};

Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    done.TrySetResult();
};

scheduler.Start(target, options);
await done.Task;
await scheduler.StopAsync();

lock (gate)
{
    var sent = scheduler.NextSequence;
    Console.WriteLine();
    Console.WriteLine();
    Console.WriteLine($"Envoyés {sent} · réponses {received} · perdus {lost} · perte {(received + lost == 0 ? 0 : lost * 100.0 / (received + lost)):0.00} %");
    if (received > 0)
    {
        Console.WriteLine($"Latence min {rttMin} ms · moy {(double)rttSum / received:0.0} ms · max {rttMax} ms");
    }

    Console.WriteLine($"Réponses arrivées dans le désordre : {outOfOrder} · max en vol observé : {maxInFlight}");
}

return 0;

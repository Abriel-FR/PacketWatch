// Lot 2 — mini console de validation du Routing (dossier §5.3).
//
//   PacketWatch.RouteCheck [destination ...] [--list] [--watch]
//
//   destination  IP ou nom (défaut : jeu de destinations de test)
//   --list       affiche aussi toutes les interfaces de la machine
//   --watch      reste ouvert et réaffiche à chaque changement réseau (VPN, câble…)

using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using PacketWatch.Core.Routing;

var list = args.Contains("--list");
var watch = args.Contains("--watch");
var destinations = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToList();
if (destinations.Count == 0)
{
    destinations = ["8.8.8.8", "2001:4860:4860::8888", "192.168.1.1", "10.0.0.1", "127.0.0.1", "::1"];
}

var resolver = new RouteResolver();

// Résolution DNS une seule fois, comme le fera le moteur (§5.2).
var targets = new List<(string Input, IPAddress? Address)>();
foreach (var d in destinations)
{
    targets.Add((d, await ResolveAsync(d)));
}

if (list)
{
    PrintInterfaces();
}

PrintRoutes();

if (!watch)
{
    return;
}

using var monitor = new NetworkChangeMonitor();
monitor.NetworkChanged += () =>
{
    Console.WriteLine();
    Console.WriteLine($"── Changement réseau détecté à {DateTime.Now:HH:mm:ss} ──");
    PrintRoutes();
};

Console.WriteLine();
Console.WriteLine("Surveillance active (activer/couper un VPN, débrancher un câble…). Ctrl+C pour quitter.");
var exit = new TaskCompletionSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; exit.TrySetResult(); };
await exit.Task;

void PrintRoutes()
{
    Console.WriteLine();
    Console.WriteLine($"{"Destination",-26} {"IP cible",-26} {"IP source",-28} {"Interface",-30} Type");
    Console.WriteLine(new string('─', 120));

    foreach (var (input, address) in targets)
    {
        if (address is null)
        {
            Write(ConsoleColor.Red, $"{input,-26} Impossible de résoudre ce nom");
            continue;
        }

        var route = resolver.Resolve(address);
        if (route is null)
        {
            Write(ConsoleColor.DarkYellow, $"{input,-26} {address,-26} Aucune route (réseau indisponible)");
            continue;
        }

        var color = route.Kind switch
        {
            InterfaceKind.Vpn => ConsoleColor.Magenta,
            InterfaceKind.Virtual => ConsoleColor.DarkCyan,
            InterfaceKind.Loopback => ConsoleColor.DarkGray,
            _ => ConsoleColor.Green,
        };
        Write(color, $"{input,-26} {address,-26} {route.SourceAddress,-28} {route.InterfaceName ?? "(non rattachée)",-30} {route.Kind}");
        if (route.InterfaceDescription is { } desc && desc != route.InterfaceName)
        {
            Write(ConsoleColor.DarkGray, $"{"",-82} {desc}");
        }
    }
}

static void PrintInterfaces()
{
    Console.WriteLine();
    Console.WriteLine("Interfaces de la machine");
    Console.WriteLine(new string('─', 120));
    foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
    {
        var props = nic.GetIPProperties();
        var addrs = string.Join(", ", props.UnicastAddresses.Select(u => u.Address));
        Console.WriteLine($"{nic.Name,-30} {nic.OperationalStatus,-6} {nic.NetworkInterfaceType,-16} {addrs}");
        Console.ForegroundColor = ConsoleColor.DarkGray;
        Console.WriteLine($"{"",-30} {nic.Description}");
        Console.ResetColor();
    }
}

static async Task<IPAddress?> ResolveAsync(string input)
{
    if (IPAddress.TryParse(input, out var ip))
    {
        return ip;
    }

    try
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var all = await Dns.GetHostAddressesAsync(input, cts.Token);
        return all.FirstOrDefault(a => a.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6);
    }
    catch (Exception ex) when (ex is SocketException or OperationCanceledException or ArgumentException)
    {
        return null;
    }
}

static void Write(ConsoleColor color, string text)
{
    Console.ForegroundColor = color;
    Console.WriteLine(text);
    Console.ResetColor();
}

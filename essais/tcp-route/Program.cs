// Essai jetable : route d'une connexion TCP, sans droits administrateur. Jamais livré avec PacketWatch.
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Principal;
using System.Text;

const int IpProtoTcp = 6, FailConnectOnIcmpError = 18, IcmpErrorInfo = 19;   // ws2ipdef.h, Windows 10 2004
const int TimeoutMs = 3000;

Console.OutputEncoding = Encoding.UTF8;
var admin = OperatingSystem.IsWindows() && new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
Console.WriteLine($"utilisateur={Environment.UserName} administrateur={admin} {Environment.OSVersion}");

var target = IPAddress.Parse(args[0]);
var max = int.Parse(args[1]);
await PingRoute();
foreach (var port in args.Skip(2).Select(int.Parse)) await TcpRoute(port);

async Task PingRoute()
{
    Console.WriteLine($"-- ping {target}");
    var replies = await Task.WhenAll(Enumerable.Range(1, max).Select(async ttl =>
    {
        using var ping = new Ping();
        return (ttl, reply: await ping.SendPingAsync(target, TimeSpan.FromMilliseconds(TimeoutMs), new byte[32], new PingOptions(ttl, false)));
    }));
    foreach (var (ttl, reply) in replies)
    {
        Console.WriteLine($"  {ttl,2} {reply.Status,-12} {reply.Address,-15} ttl-reponse={reply.Options?.Ttl}");
        if (reply.Status == IPStatus.Success) break;
    }
}

async Task TcpRoute(int port)
{
    Console.WriteLine($"-- tcp {target}:{port}");
    var lines = await Task.WhenAll(Enumerable.Range(1, max).Select(ttl => Probe(port, (short)ttl)));
    foreach (var (ttl, text, end) in lines)
    {
        Console.WriteLine($"  {ttl,2} {text}");
        if (end) break;
    }
}

async Task<(int Ttl, string Text, bool End)> Probe(int port, short ttl)
{
    using var socket = new Socket(target.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { Ttl = ttl };
    var option = "";
    try { socket.SetRawSocketOption(IpProtoTcp, FailConnectOnIcmpError, BitConverter.GetBytes(1)); }
    catch (SocketException ex) { option = $" [option refusee : {ex.SocketErrorCode}]"; }

    var start = Stopwatch.GetTimestamp();
    var connect = socket.ConnectAsync(target, port);
    var done = await Task.WhenAny(connect, Task.Delay(TimeoutMs)) == connect;
    var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    var error = !done ? "SansReponse" : connect.Exception?.InnerException is SocketException se ? se.SocketErrorCode.ToString() : connect.IsFaulted ? connect.Exception!.InnerException!.GetType().Name : "Ouvert";
    var icmp = Icmp(socket);
    if (!done) { socket.Dispose(); try { await connect; } catch (Exception) { /* connexion abandonnée */ } }
    return (ttl, $"{error,-18} {ms,6:0} ms  icmp={icmp}{option}", error is "Ouvert" or "ConnectionRefused");
}

// ICMP_ERROR_INFO : SOCKADDR_INET (28 octets), IPPROTO (4), type, code, alignement.
static string Icmp(Socket socket)
{
    var info = new byte[36];
    try
    {
        var n = socket.GetRawSocketOption(IpProtoTcp, IcmpErrorInfo, info);
        var v6 = BitConverter.ToUInt16(info, 0) == 23;
        var from = new IPAddress(v6 ? info.AsSpan(8, 16) : info.AsSpan(4, 4));
        return $"{from} type={info[32]} code={info[33]} ({n} octets)";
    }
    catch (SocketException ex) { return $"aucun ({ex.SocketErrorCode})"; }
    catch (ObjectDisposedException) { return "socket fermee"; }
}

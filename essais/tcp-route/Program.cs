// Essai jetable : route d'une connexion TCP, sans droits administrateur. Jamais livré avec PacketWatch.
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

const int TimeoutMs = 2000;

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
    foreach (var mode in new[] { "ConnectEx", "connect", "sonde" })
    {
        Console.WriteLine($"-- tcp {target}:{port} [{mode}]");
        var lines = await Task.WhenAll(Enumerable.Range(1, max).Select(ttl => Task.Factory.StartNew(() => Probe(port, (short)ttl, mode), TaskCreationOptions.LongRunning)));
        foreach (var (ttl, text, end) in lines)
        {
            Console.WriteLine($"  {ttl,2} {text}");
            if (end) break;
        }
    }
}

(int Ttl, string Text, bool End) Probe(int port, short ttl, string mode)
{
    using var socket = new Socket(target.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { Ttl = ttl };
    var set = Native.WSASetFailConnectOnIcmpError(socket.Handle, 1);
    var option = set == 0 ? "" : $" [option refusee : {Marshal.GetLastPInvokeError()}]";

    var start = Stopwatch.GetTimestamp();
    var error = "SansReponse";
    var icmp = "";
    if (mode == "ConnectEx")
    {
        var connect = socket.ConnectAsync(target, port);
        try { if (connect.Wait(TimeoutMs)) error = "Ouvert"; }
        catch (AggregateException ex) { error = ex.InnerException is SocketException se ? se.SocketErrorCode.ToString() : ex.InnerException!.GetType().Name; }
        icmp = Icmp(socket);
    }
    else if (mode == "connect")
    {
        // connect() bloquant ; la fermeture depuis un autre fil borne l'attente
        using var limit = new Timer(_ => socket.Dispose(), null, TimeoutMs + 500, Timeout.Infinite);
        try { socket.Connect(target, port); error = "Ouvert"; }
        catch (SocketException se) { error = se.SocketErrorCode.ToString(); }
        catch (ObjectDisposedException) { error = "SansReponse"; }
        icmp = Icmp(socket);
    }
    else
    {
        socket.Blocking = false;
        try { socket.Connect(target, port); } catch (SocketException se) when (se.SocketErrorCode == SocketError.WouldBlock) { }
        while (Stopwatch.GetElapsedTime(start).TotalMilliseconds < TimeoutMs)
        {
            icmp = Icmp(socket);
            if (socket.Poll(0, SelectMode.SelectWrite)) { error = "Ouvert"; break; }
            if (socket.Poll(0, SelectMode.SelectError)) { error = ((SocketError)(int)socket.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.Error)!).ToString(); icmp = Icmp(socket); break; }
            if (icmp.Contains("type=")) { error = "IcmpRecu"; break; }
            Thread.Sleep(20);
        }
    }

    var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    return (ttl, $"{error,-18} {ms,6:0} ms  icmp={icmp}{option}", error is "Ouvert" or "ConnectionRefused");
}

// ICMP_ERROR_INFO : SOCKADDR_INET (28 octets), IPPROTO (4), type, code, alignement.
static string Icmp(Socket socket)
{
    var info = new byte[36];
    try
    {
        if (Native.WSAGetIcmpErrorInfo(socket.Handle, info) != 0) return $"aucun ({(SocketError)Marshal.GetLastPInvokeError()})";
    }
    catch (ObjectDisposedException) { return "socket fermee"; }
    if (info.All(x => x == 0)) return "vide";
    var v6 = BitConverter.ToUInt16(info, 0) == 23;
    return $"{new IPAddress(v6 ? info.AsSpan(8, 16) : info.AsSpan(4, 4))} type={info[32]} code={info[33]}";
}

internal static class Native
{
    [DllImport("ws2_32.dll", SetLastError = true)] internal static extern int WSASetFailConnectOnIcmpError(nint socket, uint enabled);
    [DllImport("ws2_32.dll", SetLastError = true)] internal static extern int WSAGetIcmpErrorInfo(nint socket, byte[] info);
}

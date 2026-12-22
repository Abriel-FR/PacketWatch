using System.Net;
using System.Net.Sockets;
using System.Text;
using PacketWatch.Core.Discovery;

System.Diagnostics.Trace.Listeners.Add(new System.Diagnostics.ConsoleTraceListener());
switch (args[0])
{
    case "send":
        using (var u = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
        {
            u.Bind(new IPEndPoint(IPAddress.Parse(args[1]), 0));
            if (args[4] == "if") u.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, IPAddress.Parse(args[1]).GetAddressBytes());
            u.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, int.Parse(args[3]));
            var ep = IPEndPoint.Parse(args[2]);
            for (var i = 0; i < 3; i++) { Console.WriteLine($"send {string.Join(' ', args[1..])}: {u.SendTo(Encoding.ASCII.GetBytes(string.Join(' ', args[2..])), ep)}"); await Task.Delay(200); }
        }
        break;
    case "discover":
        var found = await new DeviceDiscovery().DiscoverAsync(IPAddress.Parse(args[1]), CancellationToken.None);
        Console.WriteLine($"DISCOVER from {args[1]}: {found.Count} device(s)");
        foreach (var d in found) Console.WriteLine($"  {d.Address} {d.Identity}");
        break;
    case "listen":   // témoin : écoute permanente des ports connus
        using (var u = new UdpClient(AddressFamily.InterNetwork))
        {
            u.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            u.Client.Bind(new IPEndPoint(IPAddress.Any, 5353));
            u.JoinMulticastGroup(IPAddress.Parse("224.0.0.251"));
            var t = new TcpListener(IPAddress.Any, 18080); t.Start();
            _ = u.ReceiveAsync();
            await Task.Delay(5000);
            t.Stop();
        }
        Console.WriteLine("LISTEN done");
        break;
    case "respond":
        var http = new TcpListener(IPAddress.Any, 8200); http.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                using var c = await http.AcceptTcpClientAsync();
                _ = await c.GetStream().ReadAsync(new byte[2048]);
                var body = "<root><device><deviceType>urn:schemas-upnp-org:device:MediaRenderer:1</deviceType><friendlyName>TV du salon</friendlyName><manufacturer>Samsung</manufacturer><modelName>TV QE55</modelName></device></root>";
                await c.GetStream().WriteAsync(Encoding.UTF8.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}"));
            }
        });
        async Task Answer(string group, int port, Func<IPAddress, byte[]> reply)
        {
            using var u = new UdpClient(AddressFamily.InterNetwork);
            u.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            u.Client.Bind(new IPEndPoint(IPAddress.Any, port));
            foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                foreach (var a in nic.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address)))
                {
                    u.JoinMulticastGroup(IPAddress.Parse(group), a.Address); Console.WriteLine($"join {group} on {a.Address}");
                }
            Console.WriteLine($"ready {port}");
            while (true)
            {
                var r = await u.ReceiveAsync();
                Console.WriteLine($"{port}: {r.Buffer.Length} bytes from {r.RemoteEndPoint} {(r.Buffer.Length < 60 ? Encoding.ASCII.GetString(r.Buffer) : "")}");
                using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                probe.Connect(r.RemoteEndPoint);
                await u.SendAsync(reply(((IPEndPoint)probe.LocalEndPoint!).Address), r.RemoteEndPoint);
            }
        }
        static byte[] Mdns(IPAddress _)
        {
            var m = new List<byte> { 0, 0, 0x84, 0, 0, 0, 0, 1, 0, 0, 0, 0 };
            void L(string s) { m.Add((byte)s.Length); m.AddRange(Encoding.ASCII.GetBytes(s)); }
            L("_ipp"); L("_tcp"); L("local"); m.Add(0); m.AddRange([0, 12, 0, 1, 0, 0, 0, 10]);
            m.AddRange([0, 13]); L("Imprimante"); m.AddRange([0xC0, 12]);
            return [.. m];
        }
        await Task.WhenAll(
            Answer("224.0.0.251", 5353, Mdns),
            Answer("239.1.2.3", 1901, Mdns),
            Answer("239.255.255.250", 1902, Mdns),
            Answer("239.255.255.250", 1900, ip => Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nLOCATION: http://{ip}:8200/d.xml\r\nST: upnp:rootdevice\r\n\r\n")));
        break;
}

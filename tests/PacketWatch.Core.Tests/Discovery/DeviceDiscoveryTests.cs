using System.Net;
using System.Net.Sockets;
using System.Text;
using PacketWatch.Core.Discovery;

namespace PacketWatch.Core.Tests.Discovery;

/// <summary>Recherche complète face à de faux appareils sur la boucle locale.</summary>
public sealed class DeviceDiscoveryTests
{
    private static UdpClient Listen() => new(new IPEndPoint(IPAddress.Loopback, 0));

    private static IPEndPoint EndPoint(UdpClient client) => (IPEndPoint)client.Client.LocalEndPoint!;

    [Fact]
    public async Task Printer_and_television_introduce_themselves()
    {
        using var mdns = Listen();
        using var ssdp = Listen();
        using var web = new TcpListener(IPAddress.Loopback, 0);
        web.Start();
        var port = ((IPEndPoint)web.LocalEndpoint).Port;

        var questions = new List<string>();
        var printer = Task.Run(async () =>
        {
            for (var i = 0; i < MdnsClues.QueryGroups.Count * 2; i++)
            {
                var question = await mdns.ReceiveAsync();
                questions.Add(Encoding.ASCII.GetString(question.Buffer));
                if (i == 0) await mdns.SendAsync(new byte[] { 1, 2, 3 }, question.RemoteEndPoint);   // paquet illisible : ignoré
                await mdns.SendAsync(MdnsPacket.Service("_ipp._tcp", "Bureau", IPAddress.Loopback).ToArray(), question.RemoteEndPoint);
            }
        });
        var television = Task.Run(async () =>
        {
            var question = await ssdp.ReceiveAsync();
            Assert.StartsWith("M-SEARCH * HTTP/1.1\r\n", Encoding.ASCII.GetString(question.Buffer));
            await ssdp.SendAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nLOCATION: http://127.0.0.1:{port}/d.xml\r\n\r\n"), question.RemoteEndPoint);
            using var client = await web.AcceptTcpClientAsync();
            var stream = client.GetStream();
            _ = await stream.ReadAsync(new byte[2048]);
            const string card = "<root><device><manufacturer>HP</manufacturer><modelName>OfficeJet</modelName></device></root>";
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {card.Length}\r\nConnection: close\r\n\r\n{card}"));
        });

        var discovery = new DeviceDiscovery(EndPoint(mdns), EndPoint(ssdp), () => []);
        var device = Assert.Single(await discovery.DiscoverAsync(IPAddress.Loopback, CancellationToken.None));
        await Task.WhenAll(printer, television).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(new DiscoveredDevice(IPAddress.Loopback, new DeviceIdentity(DeviceKind.Printer, "Bureau", "HP OfficeJet")), device);
        Assert.Contains(questions, q => q.Contains("_googlecast", StringComparison.Ordinal));
    }

    [Fact]
    public async Task This_computer_is_not_listed_as_a_device()
    {
        using var mdns = Listen();
        using var ssdp = Listen();
        var answer = Task.Run(async () =>
        {
            var question = await mdns.ReceiveAsync();
            await mdns.SendAsync(MdnsPacket.Service("_smb._tcp", "moi", null).ToArray(), question.RemoteEndPoint);
        });

        var discovery = new DeviceDiscovery(EndPoint(mdns), EndPoint(ssdp), () => [IPAddress.Loopback]);
        Assert.Empty(await discovery.DiscoverAsync(IPAddress.Loopback, CancellationToken.None));
        await answer;
    }

    [Fact]
    public async Task Cancellation_stops_at_once_and_other_addresses_give_nothing()
    {
        using var mdns = Listen();
        using var ssdp = Listen();
        var discovery = new DeviceDiscovery(EndPoint(mdns), EndPoint(ssdp), () => []);
        Assert.Empty(await discovery.DiscoverAsync(IPAddress.IPv6Loopback, CancellationToken.None));
        Assert.Empty(await discovery.DiscoverAsync(IPAddress.Parse("192.0.2.1"), CancellationToken.None));   // carte disparue

        using var cts = new CancellationTokenSource(100);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => discovery.DiscoverAsync(IPAddress.Loopback, cts.Token));
    }
}

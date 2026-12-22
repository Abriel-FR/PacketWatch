using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace PacketWatch.Core.Discovery;

/// <summary>
/// Recherche mDNS et UPnP depuis un port éphémère : les appareils répondent directement à ce port, que le pare-feu de
/// Windows laisse ouvert quelques secondes après la question. Aucun port connu (5353, 1900) n'est écouté : c'est ce qui
/// évite la demande d'autorisation du pare-feu.
/// </summary>
public sealed class DeviceDiscovery : IDeviceDiscovery
{
    /// <summary>Durée d'écoute ; en dessous des 4 s pendant lesquelles Windows accepte les réponses.</summary>
    private static readonly TimeSpan ListenTime = TimeSpan.FromSeconds(3);

    /// <summary>Seconde question : en Wi-Fi, un message adressé à tous se perd facilement.</summary>
    private static readonly TimeSpan RepeatDelay = TimeSpan.FromMilliseconds(700);

    private static readonly TimeSpan DescriptionTimeout = TimeSpan.FromSeconds(2);

    private const int MaxDescriptions = 64;
    private const int MaxDescriptionsPerDevice = 3;
    private const int MaxDescriptionBytes = 256 * 1024;
    private const int MaxPackets = 2000;

    private readonly IPEndPoint _mdns;
    private readonly IPEndPoint _ssdp;
    private readonly Func<IReadOnlyCollection<IPAddress>> _localAddresses;

    public DeviceDiscovery()
        : this(new IPEndPoint(IPAddress.Parse("224.0.0.251"), 5353), new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900), ReadLocalAddresses)
    {
    }

    /// <summary>Tests : faux appareils sur la boucle locale.</summary>
    internal DeviceDiscovery(IPEndPoint mdns, IPEndPoint ssdp, Func<IReadOnlyCollection<IPAddress>> localAddresses)
    {
        _mdns = mdns;
        _ssdp = ssdp;
        _localAddresses = localAddresses;
    }

    public async Task<IReadOnlyList<DiscoveredDevice>> DiscoverAsync(IPAddress source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        if (source.IsIPv4MappedToIPv6) source = source.MapToIPv4();
        if (source.AddressFamily != AddressFamily.InterNetwork) return [];

        var collector = new DeviceCollector();
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Bind(new IPEndPoint(source, 0));
            socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, source.GetAddressBytes());

            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false })
            {
                Timeout = DescriptionTimeout,
                MaxResponseContentBufferSize = MaxDescriptionBytes,
            };
            using var listening = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            listening.CancelAfter(ListenTime);
            var asking = AskAsync(socket, listening.Token);
            var descriptions = await ListenAsync(socket, http, collector, listening.Token, cancellationToken).ConfigureAwait(false);
            await asking.ConfigureAwait(false);
            await Task.WhenAll(descriptions).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or NetworkInformationException)
        {
            Trace.TraceWarning("PacketWatch : recherche des appareils : {0}", ex.Message);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return collector.ToDevices();
    }

    private async Task AskAsync(Socket socket, CancellationToken token)
    {
        try
        {
            for (var round = 0; round < 2; round++)
            {
                if (round > 0) await Task.Delay(RepeatDelay, token).ConfigureAwait(false);
                foreach (var group in MdnsClues.QueryGroups)
                {
                    await socket.SendToAsync(DnsMessage.PtrQuery(group), _mdns, token).ConfigureAwait(false);
                }

                await socket.SendToAsync(UpnpClues.SearchRequest, _ssdp, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (SocketException ex)
        {
            Trace.TraceWarning("PacketWatch : question aux appareils : {0}", ex.Message);
        }
    }

    /// <summary>Lit les réponses jusqu'à la fin de l'écoute ; rend les lectures de fiches UPnP encore en cours.</summary>
    private async Task<IReadOnlyCollection<Task>> ListenAsync(
        Socket socket, HttpClient http, DeviceCollector collector, CancellationToken listening, CancellationToken cancellation)
    {
        var local = _localAddresses();
        var descriptions = new Dictionary<Uri, Task>();
        var perDevice = new Dictionary<IPAddress, int>();
        var buffer = new byte[9000];   // taille maximale d'une réponse mDNS
        for (var i = 0; i < MaxPackets; i++)
        {
            SocketReceiveFromResult received;
            try
            {
                received = await socket.ReceiveFromAsync(buffer, new IPEndPoint(IPAddress.Any, 0), listening).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (SocketException)
            {
                continue;   // réponse ICMP à un envoi précédent, ou paquet trop grand : les suivants restent lisibles
            }

            var sender = ((IPEndPoint)received.RemoteEndPoint).Address;
            if (local.Contains(sender)) continue;
            var packet = buffer.AsSpan(0, received.ReceivedBytes);
            if (UpnpClues.DescriptionUri(packet, sender) is { } uri)
            {
                var count = perDevice.GetValueOrDefault(sender);
                if (descriptions.Count >= MaxDescriptions || count >= MaxDescriptionsPerDevice || descriptions.ContainsKey(uri)) continue;
                perDevice[sender] = count + 1;
                descriptions[uri] = ReadDescriptionAsync(http, uri, sender, collector, cancellation);
                continue;
            }

            foreach (var clue in MdnsClues.Read(DnsMessage.ParseResponse(packet), sender)) collector.Add(sender, clue);
        }

        return descriptions.Values;
    }

    /// <summary>Fiche publiée par l'appareil lui-même, à l'adresse qu'il vient d'indiquer.</summary>
    private static async Task ReadDescriptionAsync(HttpClient http, Uri uri, IPAddress device, DeviceCollector collector, CancellationToken token)
    {
        try
        {
            var bytes = await http.GetByteArrayAsync(uri, token).ConfigureAwait(false);
            if (UpnpClues.ReadDescription(new MemoryStream(bytes)) is { } clue) collector.Add(device, clue);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidOperationException or IOException)
        {
            // Fiche absente ou trop lente : l'appareil garde ce que mDNS a appris.
        }
    }

    private static IReadOnlyCollection<IPAddress> ReadLocalAddresses()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(u => u.Address).ToHashSet();
        }
        catch (NetworkInformationException)
        {
            return [];
        }
    }
}

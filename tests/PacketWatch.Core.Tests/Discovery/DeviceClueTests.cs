using System.Net;
using System.Text;
using PacketWatch.Core.Discovery;

namespace PacketWatch.Core.Tests.Discovery;

public sealed class DeviceClueTests
{
    private static readonly IPAddress Device = IPAddress.Parse("192.168.1.40");

    private static DeviceIdentity? Identify(params byte[][] packets)
    {
        var collector = new DeviceCollector();
        foreach (var packet in packets)
        {
            foreach (var clue in MdnsClues.Read(DnsMessage.ParseResponse(packet), Device)) collector.Add(Device, clue);
        }

        return collector.ToDevices().SingleOrDefault()?.Identity;
    }

    private static byte[] Mdns(string service, string instance, params string[] text) =>
        MdnsPacket.Service(service, instance, Device, text).ToArray();

    [Theory]
    [InlineData("_ipp._tcp", "HP OfficeJet [12AB34]", "ty=HP OfficeJet Pro 9010", DeviceKind.Printer, "HP OfficeJet [12AB34]", "HP OfficeJet Pro 9010")]
    [InlineData("_googlecast._tcp", "Chromecast-0a1b", "fn=TV du salon|md=Chromecast Ultra|ca=4101", DeviceKind.Television, "TV du salon", "Chromecast Ultra")]
    [InlineData("_googlecast._tcp", "Google-Nest-Mini-0a1b", "fn=Cuisine|md=Google Nest Mini|ca=199172", DeviceKind.Speaker, "Cuisine", "Google Nest Mini")]
    [InlineData("_airplay._tcp", "Chambre", "model=AudioAccessory5,1", DeviceKind.Speaker, "Chambre", "AudioAccessory5,1")]
    [InlineData("_airplay._tcp", "MacBook", "model=MacBookPro18,3", DeviceKind.Computer, "MacBook", "MacBookPro18,3")]
    [InlineData("_raop._tcp", "0011AABBCCDD@Salon", "am=AppleTV11,1", DeviceKind.Television, "Salon", "AppleTV11,1")]
    [InlineData("_http._tcp", "NAS.maison", "vendor=Synology|model=DS220+", DeviceKind.Nas, "NAS.maison", "Synology DS220+")]
    [InlineData("_workstation._tcp", "serveur [00:11:22:33:44:55]", "", DeviceKind.Computer, "serveur", null)]
    [InlineData("_hap._tcp", "Entrée", "ci=17|md=Cam 2", DeviceKind.Camera, "Entrée", "Cam 2")]
    [InlineData("_hue._tcp", "Hue Bridge - 1A2B3C", "", DeviceKind.SmartHome, "Hue Bridge - 1A2B3C", null)]
    public void Service_tells_kind_name_and_model(string service, string instance, string text, DeviceKind kind, string name, string? model) =>
        Assert.Equal(new DeviceIdentity(kind, name, model), Identify(Mdns(service, instance, text.Split('|', StringSplitOptions.RemoveEmptyEntries))));

    [Fact]
    public void Most_reliable_clue_wins_for_each_field()
    {
        var tv = Identify(
            Mdns("_spotify-connect._tcp", "a1b2c3"),
            Mdns("_airplay._tcp", "[LG] webOS TV", "model=OLED55C1"),
            Mdns("_googlecast._tcp", "x", "fn=Télé du salon", "md=LG TV", "ca=5"));

        Assert.Equal(new DeviceIdentity(DeviceKind.Television, "Télé du salon", "LG TV"), tv);
    }

    [Fact]
    public void Printer_shared_by_a_computer_and_speaker_group_are_ignored()
    {
        Assert.Null(Identify(Mdns("_ipp._tcp", "HP LaserJet @ serveur", "ty=HP LaserJet")));
        Assert.Null(Identify(Mdns("_googlecast._tcp", "Google-Cast-Group-1", "fn=Toute la maison", "md=Google Cast Group", "ca=199204")));
    }

    [Fact]
    public void Answer_given_for_another_device_is_ignored()
    {
        var proxied = MdnsPacket.Service("_ipp._tcp", "Imprimante", IPAddress.Parse("192.168.1.99")).ToArray();
        Assert.Null(Identify(proxied));
        Assert.NotNull(Identify(MdnsPacket.Service("_ipp._tcp", "Imprimante", null).ToArray()));
    }

    [Fact]
    public void Text_from_the_network_is_cleaned_and_bounded()
    {
        Assert.Equal("TV salon", DeviceCollector.Clean(" TV\u0007 sa\u202Elon\r\n"));
        Assert.Null(DeviceCollector.Clean("\n \t"));
        Assert.Equal(80, DeviceCollector.Clean(new string('a', 500))!.Length);
    }

    [Fact]
    public void Compressed_names_are_read()
    {
        byte[] packet =
        [
            0, 0, 0x84, 0, 0, 1, 0, 1, 0, 0, 0, 0,
            4, (byte)'_', (byte)'i', (byte)'p', (byte)'p', 4, (byte)'_', (byte)'t', (byte)'c', (byte)'p',
            5, (byte)'l', (byte)'o', (byte)'c', (byte)'a', (byte)'l', 0, 0, 12, 0, 1,
            0xC0, 12, 0, 12, 0, 1, 0, 0, 0, 10, 0, 5, 2, (byte)'H', (byte)'P', 0xC0, 12,
        ];
        Assert.Equal(new DeviceIdentity(DeviceKind.Printer, "HP", null), Identify(packet));
    }

    [Fact]
    public void Damaged_packets_never_throw()
    {
        var valid = Mdns("_ipp._tcp", "Imprimante", "ty=HP");
        for (var length = 0; length < valid.Length; length++) DnsMessage.ParseResponse(valid.AsSpan(0, length));

        var random = new Random(7);
        for (var i = 0; i < 20_000; i++)
        {
            var damaged = (byte[])valid.Clone();
            for (var j = 0; j < 4; j++) damaged[random.Next(damaged.Length)] = (byte)random.Next(256);
            _ = MdnsClues.Read(DnsMessage.ParseResponse(damaged), Device).ToArray();
        }

        // Renvoi vers lui-même : refusé au lieu de tourner sans fin.
        Assert.Empty(DnsMessage.ParseResponse([0, 0, 0x84, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0xC0, 12, 0, 12, 0, 1, 0, 0, 0, 0, 0, 0]));
    }

    [Fact]
    public void Every_service_asked_has_a_reading()
    {
        Assert.All(MdnsClues.QueryGroups, g => Assert.InRange(DnsMessage.PtrQuery(g).Length, 1, 512));
        Assert.All(MdnsClues.QueryGroups.SelectMany(g => g), s => Assert.NotNull(
            MdnsClues.Read(DnsMessage.ParseResponse(Mdns(s, "x")), Device).SingleOrDefault()));
    }

    // ── UPnP ─────────────────────────────────────────────────────────────

    private static Uri? Location(string location) => UpnpClues.DescriptionUri(
        Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nCACHE-CONTROL: max-age=1800\r\nLocation: {location}\r\nST: upnp:rootdevice\r\n\r\n"), Device);

    [Fact]
    public void Description_is_only_read_on_the_device_that_answered()
    {
        Assert.Equal(new Uri("http://192.168.1.40:8200/d.xml"), Location("http://192.168.1.40:8200/d.xml"));
        Assert.Null(Location("http://192.168.1.1/admin?reboot=1"));
        Assert.Null(Location("http://exemple.fr/d.xml"));
        Assert.Null(Location("http://a:b@192.168.1.40/d.xml"));
        Assert.Null(Location("file:///etc/passwd"));
        Assert.Null(UpnpClues.DescriptionUri(Encoding.ASCII.GetBytes("NOTIFY * HTTP/1.1\r\nLOCATION: http://192.168.1.40/\r\n\r\n"), Device));
    }

    private static DeviceIdentity? Describe(string xml)
    {
        if (UpnpClues.ReadDescription(new MemoryStream(Encoding.UTF8.GetBytes(xml))) is not { } clue) return null;
        var collector = new DeviceCollector();
        collector.Add(Device, clue);
        return collector.ToDevices().SingleOrDefault()?.Identity;
    }

    private static string Card(string type, string name, string maker, string model) =>
        $"""
        <?xml version="1.0"?>
        <root xmlns="urn:schemas-upnp-org:device-1-0"><specVersion><major>1</major></specVersion>
        <device><deviceType>urn:schemas-upnp-org:device:{type}:1</deviceType><iconList><icon><url>/i.png</url></icon></iconList>
        <friendlyName>{name}</friendlyName><manufacturer>{maker}</manufacturer><modelName>{model}</modelName>
        <deviceList><device><friendlyName>Sous-appareil</friendlyName></device></deviceList></device></root>
        """;

    [Theory]
    [InlineData("InternetGatewayDevice", "Freebox Server", "Freebox", "Freebox v7", DeviceKind.Router, "Freebox v7")]
    [InlineData("MediaRenderer", "[TV] Samsung 7", "Samsung Electronics", "UE55", DeviceKind.Television, "Samsung Electronics UE55")]
    [InlineData("MediaRenderer", "Ampli", "Denon", "AVR-X2700H", DeviceKind.MediaPlayer, "Denon AVR-X2700H")]
    [InlineData("ZonePlayer", "Cuisine", "Sonos, Inc.", "Sonos One", DeviceKind.Speaker, "Sonos, Inc. Sonos One")]
    [InlineData("Basic", "nas", "Synology", "DS220+", DeviceKind.Nas, "Synology DS220+")]
    [InlineData("Basic", "Bureau", "Exemple", "Boîtier", DeviceKind.Unknown, "Exemple Boîtier")]
    public void Description_tells_kind_name_and_model(string type, string name, string maker, string model, DeviceKind kind, string expectedModel) =>
        Assert.Equal(new DeviceIdentity(kind, name, expectedModel), Describe(Card(type, name, maker, model)));

    [Fact]
    public void Unusable_description_gives_nothing()
    {
        Assert.Null(Describe("<html><body>404</body>"));
        Assert.Null(Describe(""));
        Assert.Null(Describe("<!DOCTYPE r [<!ENTITY a \"x\">]><root><device><friendlyName>&a;</friendlyName></device></root>"));
        Assert.Equal("Coupée", Describe("<root><device><friendlyName>Coupée</friendlyName><modelName>X</modelName><manuf")?.Name);
    }
}

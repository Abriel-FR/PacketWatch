using System.Net.NetworkInformation;
using PacketWatch.Core.Discovery;
using PacketWatch.Core.Nearby;

namespace PacketWatch.Core.Tests.Discovery;

public sealed class MacVendorCluesTests
{
    [Theory]
    [InlineData("Nintendo Co.,Ltd", DeviceKind.GameConsole)]
    [InlineData("CANON INC.", DeviceKind.Printer)]
    [InlineData("Espressif Inc.", DeviceKind.SmartHome)]
    [InlineData("Samsung Electronics Co.,Ltd", DeviceKind.Phone)]
    [InlineData("LG Electronics (Mobile Communications)", DeviceKind.Phone)]
    [InlineData("LG Electronics", DeviceKind.Television)]
    [InlineData("Intel Corporate", DeviceKind.Computer)]
    [InlineData("FREEBOX SAS", DeviceKind.Router)]
    [InlineData("Sonos, Inc.", DeviceKind.Speaker)]
    [InlineData("Hangzhou Hikvision Digital Technology Co.,Ltd.", DeviceKind.Camera)]
    public void Makers_give_the_most_likely_kind(string vendor, DeviceKind kind) =>
        Assert.Equal(new DeviceIdentity(kind, null, null), MacVendorClues.Identify(new MacVendor(vendor, false)));

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData("Amazon Technologies Inc.")]    // enceinte, télé, liseuse ou caméra
    [InlineData("Google, Inc.")]
    [InlineData("SonoSite, Inc.")]
    [InlineData("Brother, Brother & Sons ApS")]
    public void Other_makers_say_nothing(string? vendor) => Assert.Null(MacVendorClues.Identify(new MacVendor(vendor, false)));

    [Fact]
    public void A_random_address_is_most_often_a_phone() =>
        Assert.Equal(DeviceKind.Phone, MacVendorClues.Identify(new MacVendor(null, true))?.Kind);

    [Fact]
    public void The_embedded_database_spells_the_vendors_as_expected()
    {
        var synology = new MacVendorLookup().Lookup(PhysicalAddress.Parse("00-11-32-00-00-01"));
        Assert.Equal(DeviceKind.Nas, MacVendorClues.Identify(synology)?.Kind);
    }
}

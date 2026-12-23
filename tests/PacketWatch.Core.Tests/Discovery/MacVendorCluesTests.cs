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
    [InlineData("Sonos, Inc.", DeviceKind.Speaker)]
    [InlineData("Hangzhou Hikvision Digital Technology Co.,Ltd.", DeviceKind.Camera)]
    public void Makers_of_a_single_type_of_device_give_a_kind(string vendor, DeviceKind kind) =>
        Assert.Equal(new DeviceIdentity(kind, null, null), MacVendorClues.Identify(vendor));

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData("Samsung Electronics Co.,Ltd")]
    [InlineData("Apple, Inc.")]
    [InlineData("Xiaomi Communications Co Ltd")]
    [InlineData("FREEBOX SAS")]                 // Server, Player ou répéteur
    [InlineData("SonoSite, Inc.")]
    [InlineData("Brother, Brother & Sons ApS")]
    public void Other_makers_say_nothing(string? vendor) => Assert.Null(MacVendorClues.Identify(vendor));

    [Fact]
    public void The_embedded_database_spells_the_vendors_as_expected()
    {
        var synology = new MacVendorLookup().Lookup(PhysicalAddress.Parse("00-11-32-00-00-01"));
        Assert.Equal(DeviceKind.Nas, MacVendorClues.Identify(synology.Vendor)?.Kind);
    }
}

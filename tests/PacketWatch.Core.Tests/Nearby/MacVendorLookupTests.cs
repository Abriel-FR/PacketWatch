using System.IO.Compression;
using PacketWatch.Core.Nearby;
using static PacketWatch.Core.Tests.Nearby.NearbyFakes;

namespace PacketWatch.Core.Tests.Nearby;

public class MacVendorLookupTests
{
    [Theory]
    [InlineData("f4:ca:e5:11:22:33", "FREEBOX SAS")]
    [InlineData("28:6f:b9:00:00:01", "Nokia Shanghai Bell Co., Ltd.")]
    [InlineData("00:1a:2b:ff:ff:ff", "Ayecom Technology Co., Ltd.")]
    [InlineData("b8:27:eb:aa:bb:cc", "Raspberry Pi Foundation")]
    public void Known_prefix_returns_vendor(string mac, string vendor)
    {
        var v = SmallDatabase().Lookup(Mac(mac));
        Assert.Equal(vendor, v.Vendor);
        Assert.False(v.IsLocallyAdministered);
    }

    [Fact]
    public void Unknown_prefix_returns_unknown() =>
        Assert.Equal(MacVendor.Unknown, SmallDatabase().Lookup(Mac("00:1a:2c:00:00:00")));

    [Theory]
    [InlineData("02:11:22:33:44:55")]
    [InlineData("f6:ca:e5:11:22:33")] // F4 avec le bit 0x02 : pas FREEBOX
    [InlineData("da:a1:19:00:00:01")]
    public void Locally_administered_address_is_random_without_vendor(string mac)
    {
        var v = SmallDatabase().Lookup(Mac(mac));
        Assert.True(v.IsLocallyAdministered);
        Assert.Null(v.Vendor);
    }

    [Fact]
    public void Locally_administered_bit_is_0x02_of_first_byte()
    {
        Assert.True(MacVendorLookup.IsLocallyAdministered([0x02, 0, 0]));
        Assert.True(MacVendorLookup.IsLocallyAdministered([0xFE, 0, 0]));
        Assert.False(MacVendorLookup.IsLocallyAdministered([0xFD, 0, 0]));
        Assert.False(MacVendorLookup.IsLocallyAdministered([0x00, 0x02, 0]));
    }

    [Fact]
    public void Missing_or_corrupt_database_gives_unknown_but_keeps_random_flag()
    {
        var missing = new MacVendorLookup(() => null);
        Assert.Equal(0, missing.Count);
        Assert.Equal(MacVendor.Unknown, missing.Lookup(Mac("f4:ca:e5:11:22:33")));
        Assert.True(missing.Lookup(Mac("02:11:22:33:44:55")).IsLocallyAdministered);

        var corrupt = new MacVendorLookup(() => new MemoryStream([1, 2, 3, 4]));
        Assert.Equal(MacVendor.Unknown, corrupt.Lookup(Mac("f4:ca:e5:11:22:33")));

        var throwing = new MacVendorLookup(() => throw new IOException());
        Assert.Equal(MacVendor.Unknown, throwing.Lookup(Mac("f4:ca:e5:11:22:33")));
    }

    [Fact]
    public void Wrong_header_is_rejected()
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true))
        {
            gz.Write("XXXX\u0001"u8);
        }

        var bytes = ms.ToArray();
        Assert.Equal(0, new MacVendorLookup(() => new MemoryStream(bytes)).Count);
    }

    [Fact]
    public void Short_or_null_mac_is_unknown()
    {
        var db = SmallDatabase();
        Assert.Equal(MacVendor.Unknown, db.Lookup(new System.Net.NetworkInformation.PhysicalAddress([0xF4, 0xCA])));
        Assert.Equal(MacVendor.Unknown, db.Lookup(null!));
    }

    [Fact]
    public void Writer_dedupes_names_skips_invalid_and_keeps_first_duplicate()
    {
        using var ms = new MemoryStream();
        var count = MacVendorDatabaseFormat.Write(ms,
        [
            new(0x00000A, "  Same Co  "),
            new(0x00000B, "Same Co"),
            new(0x00000A, "Other"),
            new(-1, "Invalid"),
            new(0x1000000, "Too big"),
            new(0x00000C, " "),
        ]);
        Assert.Equal(2, count);

        var bytes = ms.ToArray();
        var db = new MacVendorLookup(() => new MemoryStream(bytes));
        Assert.Equal(2, db.Count);
        Assert.Equal("Same Co", db.Lookup(Mac("00:00:0a:00:00:00")).Vendor);
        Assert.Equal("Same Co", db.Lookup(Mac("00:00:0b:00:00:00")).Vendor);
        Assert.Null(db.Lookup(Mac("00:00:0c:00:00:00")).Vendor);
    }

    [Fact]
    public void Concurrent_first_lookups_load_once()
    {
        var opened = 0;
        var bytes = DatabaseBytes((0xF4CAE5, "FREEBOX SAS"));
        var db = new MacVendorLookup(() =>
        {
            Interlocked.Increment(ref opened);
            return new MemoryStream(bytes);
        });

        Parallel.For(0, 32, _ => Assert.Equal("FREEBOX SAS", db.Lookup(Mac("f4:ca:e5:00:00:01")).Vendor));
        Assert.Equal(1, opened);
    }

    /// <summary>La base du dépôt est dans <c>PacketWatch.Core</c>, quel que soit le système qui compile (absente des releases jusqu'à la 2.0.0).</summary>
    [Fact]
    public void Embedded_database_is_present_and_readable()
    {
        var db = new MacVendorLookup();
        Assert.True(db.Count > 10_000, $"Base embarquée absente ou incomplète : {db.Count} préfixes.");
        Assert.Equal("FREEBOX SAS", db.Lookup(Mac("f4:ca:e5:00:00:01")).Vendor);
    }
}

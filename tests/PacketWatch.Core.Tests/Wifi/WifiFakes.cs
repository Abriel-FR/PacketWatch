using System.Globalization;
using System.Net;
using System.Text.Json;
using PacketWatch.Core.Nearby;
using PacketWatch.Core.Wifi;

namespace PacketWatch.Core.Tests.Wifi;

/// <summary>Faux <c>wlanapi</c> : codes retour programmables, compte des fermetures.</summary>
internal sealed class FakeWlanApi : IWlanApi
{
    public static readonly Guid Card = Guid.Parse("6f2b8c1e-0d4a-4b7e-9a51-3c2d1e0f9a88");

    public uint OpenCode { get; set; }
    public Exception? OpenThrows { get; set; }
    public uint EnumCode { get; set; }
    public List<WlanInterfaceInfo> Interfaces { get; } = [new(Card, "Intel(R) Wi-Fi 6 AX201", WlanLayout.StateConnected)];
    public uint ConnectionCode { get; set; }
    public WlanConnectionInfo? Connection { get; set; }
    public uint ScanCode { get; set; }
    public Exception? BssThrows { get; set; }
    public Dictionary<Guid, uint> BssCodes { get; } = [];
    public Dictionary<Guid, List<WlanBssEntry>> Entries { get; } = [];
    public int ScanCalls { get; private set; }
    public int DisposeCalls { get; private set; }

    public uint Open() => OpenThrows is { } ex ? throw ex : OpenCode;

    public uint EnumInterfaces(out IReadOnlyList<WlanInterfaceInfo> interfaces)
    {
        interfaces = EnumCode == 0 ? Interfaces.ToArray() : [];
        return EnumCode;
    }

    public uint QueryCurrentConnection(Guid interfaceId, out WlanConnectionInfo? connection)
    {
        connection = ConnectionCode == 0 && interfaceId == Card ? Connection : null;
        return ConnectionCode;
    }

    public IReadOnlyDictionary<Guid, uint> Scan(IReadOnlyList<Guid> interfaceIds, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ScanCalls++;
        return interfaceIds.ToDictionary(i => i, _ => ScanCode);
    }

    public uint GetBssList(Guid interfaceId, out IReadOnlyList<WlanBssEntry> entries)
    {
        if (BssThrows is { } ex)
        {
            throw ex;
        }

        var code = BssCodes.GetValueOrDefault(interfaceId);
        entries = code == 0 && Entries.TryGetValue(interfaceId, out var list) ? list.ToArray() : [];
        return code;
    }

    public void Dispose() => DisposeCalls++;
}

/// <summary>Captures Wi-Fi au format de <c>tools/PacketWatch.V2Check</c> : <c>ifN/NN_&lt;BSSID&gt;_&lt;SSID&gt;.bin</c> + <c>index.json</c>.</summary>
internal static class WifiFixtures
{
    public static string Root => Path.Combine(AppContext.BaseDirectory, "Wifi", "Fixtures");

    public static string Synthetic => Path.Combine(Root, "synthetic", "if1");

    /// <summary>Tous les dossiers de captures (synthétiques et, plus tard, réelles déposées sous Fixtures).</summary>
    public static IEnumerable<string> AllCaptureDirectories() =>
        Directory.Exists(Root) ? Directory.EnumerateFiles(Root, "index.json", SearchOption.AllDirectories).Select(Path.GetDirectoryName)!.OfType<string>() : [];

    public sealed record Capture(string File, WlanBssEntry Entry, bool Connected);

    public static IReadOnlyList<Capture> Load(string directory)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, "index.json")));
        var list = new List<Capture>();
        foreach (var e in doc.RootElement.GetProperty("entries").EnumerateArray())
        {
            var file = e.GetProperty("file").GetString()!;
            var bssid = e.GetProperty("bssid").GetString()!.Split(':').Select(h => byte.Parse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToArray();
            var entry = new WlanBssEntry(
                Convert.FromHexString(e.GetProperty("ssidHex").GetString()!),
                bssid,
                e.GetProperty("rssi").GetInt32(),
                (ushort)e.GetProperty("capability").GetInt32(),
                e.GetProperty("centerFrequencyKhz").GetUInt32(),
                File.ReadAllBytes(Path.Combine(directory, file)));
            list.Add(new Capture(file, entry, e.TryGetProperty("connected", out var c) && c.GetBoolean()));
        }

        return list;
    }

    /// <summary>Faux wlanapi alimenté par une capture (réseau connecté d'après <c>connected</c>).</summary>
    public static FakeWlanApi Api(string directory)
    {
        var captures = Load(directory);
        var api = new FakeWlanApi();
        api.Entries[FakeWlanApi.Card] = captures.Select(c => c.Entry).ToList();
        var connected = captures.FirstOrDefault(c => c.Connected);
        api.Connection = connected is null ? null : new WlanConnectionInfo(WlanLayout.StateConnected, connected.Entry.Ssid, connected.Entry.Bssid);
        return api;
    }

    public static WifiScanner Scanner(FakeWlanApi api, IMacVendorLookup? vendors = null, bool supported = true, bool hasAdapter = true) =>
        new(vendors ?? new MacVendorLookup(() => null), null, null, null, () => api, () => supported, () => hasAdapter,
            _ => new WifiScanner.AdapterInfo("Wi-Fi", IPAddress.Parse("192.168.1.254")));
}

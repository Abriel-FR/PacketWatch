using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace PacketWatch.V2Check;

/// <summary>Wi-Fi à proximité (§V2.4.2) : wlanapi, réseau connecté, liste BSS, localisation, service.</summary>
internal static class WifiCommand
{
    public static Task<int> RunAsync(string[] args, string outDir)
    {
        var scan = !args.Contains("--no-scan");
        return Output.RunAsync(outDir, "wifi", null, r =>
        {
            if (!OperatingSystem.IsWindows())
            {
                r.Line("Wi-Fi : indisponible sous Linux (comportement prévu, §V2.1).");
                return Task.CompletedTask;
            }

            Execute(r, scan);
            return Task.CompletedTask;
        });
    }

    [SupportedOSPlatform("windows")]
    private static void Execute(Report r, bool scan)
    {
        var verdicts = new List<string>();
        PrintEnvironment(r);

        r.Title("WlanOpenHandle");
        IntPtr handle;
        uint code;
        try
        {
            code = Wlan.WlanOpenHandle(Wlan.ClientVersion, IntPtr.Zero, out var negotiated, out handle);
            r.Line($"→ {Code(code)} · version négociée {negotiated}");
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            r.Line($"→ {ex.GetType().Name} : {ex.Message}");
            verdicts.Add("wlanapi.dll absente : fonction « Service de réseau local sans fil » non installée (Server) → section « Wi-Fi indisponible »");
            PrintVerdicts(r, verdicts);
            return;
        }

        if (code != 0)
        {
            verdicts.Add(code switch
            {
                1062 => "Service WLAN (WlanSvc) arrêté ou désactivé → « service Wi-Fi absent »",
                5 => "Accès refusé dès l'ouverture",
                _ => $"Ouverture impossible ({code})",
            });
            PrintVerdicts(r, verdicts);
            return;
        }

        try
        {
            code = Wlan.WlanEnumInterfaces(handle, IntPtr.Zero, out var list);
            r.Title("WlanEnumInterfaces");
            r.Line($"→ {Code(code)}");
            if (code != 0)
            {
                verdicts.Add($"Énumération impossible ({code})");
                return;
            }

            var interfaces = new List<(Guid Guid, string Description, int State)>();
            try
            {
                var count = Marshal.ReadInt32(list);
                for (var i = 0; i < count; i++)
                {
                    var p = list + 8 + i * Wlan.InterfaceInfoSize;
                    interfaces.Add((Marshal.PtrToStructure<Guid>(p), Marshal.PtrToStringUni(p + 16) ?? "", Marshal.ReadInt32(p + 16 + 512)));
                }
            }
            finally
            {
                Wlan.WlanFreeMemory(list);
            }

            r.Line($"{interfaces.Count} interface(s) Wi-Fi");
            if (interfaces.Count == 0)
            {
                verdicts.Add("Aucune carte Wi-Fi");
            }

            var n = 0;
            foreach (var itf in interfaces)
            {
                ProbeInterface(r, handle, itf.Guid, itf.Description, itf.State, scan, ++n, verdicts);
            }
        }
        finally
        {
            Wlan.WlanCloseHandle(handle, IntPtr.Zero);
            PrintVerdicts(r, verdicts);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void PrintEnvironment(Report r)
    {
        r.Title("Localisation (registre) et service WLAN");
        const string store = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\location";
        r.Line($"HKLM …\\ConsentStore\\location : Value = {Output.Reg(Registry.LocalMachine, store, "Value") ?? "(absent)"}   (localisation de l'appareil)");
        r.Line($"HKCU …\\ConsentStore\\location : Value = {Output.Reg(Registry.CurrentUser, store, "Value") ?? "(absent)"}   (accès des applications)");
        r.Line($"HKCU …\\location\\NonPackaged  : Value = {Output.Reg(Registry.CurrentUser, store + @"\NonPackaged", "Value") ?? "(absent)"}   (applications de bureau)");
        r.Line($"Stratégie AppPrivacy           : LetAppsAccessLocation = {Output.Reg(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\AppPrivacy", "LetAppsAccessLocation") ?? "(absent)"}");
        r.Line($"Service lfsvc (géolocalisation): Start = {Output.Reg(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Services\lfsvc", "Start") ?? "(absent)"}");
        r.Line($"Service WlanSvc                : Start = {Output.Reg(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Services\WlanSvc", "Start") ?? "(absent : service non installé)"}");
        r.Line($"wlanapi.dll (System32)         : {(File.Exists(Path.Combine(Environment.SystemDirectory, "wlanapi.dll")) ? "présente" : "ABSENTE")}");
        r.Line("sc query WlanSvc :");
        foreach (var line in Output.RunProcess("sc", "query WlanSvc").Split('\n'))
        {
            r.Line("   " + line.TrimEnd('\r'));
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ProbeInterface(Report r, IntPtr h, Guid guid, string description, int state, bool scan, int number, List<string> verdicts)
    {
        r.Title($"Interface {number} : {description}");
        r.Line($"GUID : {guid}");
        r.Line($"État : {Wlan.Name(Wlan.InterfaceStates, state)}");

        // Réseau connecté.
        byte[]? connectedBssid = null;
        var code = Wlan.WlanQueryInterface(h, ref guid, Wlan.OpcodeCurrentConnection, IntPtr.Zero, out var size, out var data, IntPtr.Zero);
        r.Line();
        r.Line($"WlanQueryInterface(current_connection) → {Code(code)} · {size} octets");
        if (code == 0)
        {
            try
            {
                var a = new byte[Math.Min((int)size, Wlan.ConnectionAttributesSize)];
                Marshal.Copy(data, a, 0, a.Length);
                if (a.Length >= Wlan.ConnectionAttributesSize)
                {
                    connectedBssid = a.AsSpan(560, 6).ToArray();
                    PrintConnection(r, a);
                }
            }
            finally
            {
                Wlan.WlanFreeMemory(data);
            }
        }
        else if (code == 5)
        {
            verdicts.Add($"{description} : current_connection refusé (ERROR_ACCESS_DENIED) → localisation refusée probable");
        }

        QueryInt(r, h, guid, Wlan.OpcodeChannelNumber, "channel_number");
        QueryInt(r, h, guid, Wlan.OpcodeRssi, "rssi");

        // Analyse.
        if (scan)
        {
            Scan(r, h, guid, description, verdicts);
        }

        // Réseaux disponibles (comparaison du code retour avec la liste BSS).
        code = Wlan.WlanGetAvailableNetworkList(h, ref guid, 0, IntPtr.Zero, out var available);
        r.Line();
        r.Line($"WlanGetAvailableNetworkList → {Code(code)}{(code == 0 ? $" · {Marshal.ReadInt32(available)} réseau(x)" : "")}");
        if (code == 0)
        {
            Wlan.WlanFreeMemory(available);
        }

        // Liste BSS.
        code = Wlan.WlanGetNetworkBssList(h, ref guid, IntPtr.Zero, Wlan.BssTypeAny, false, IntPtr.Zero, out var bss);
        r.Line($"WlanGetNetworkBssList       → {Code(code)}");
        if (code != 0)
        {
            verdicts.Add(code == 5
                ? $"{description} : liste BSS refusée (ERROR_ACCESS_DENIED) → autorisation de localisation refusée, afficher le lien ms-settings:privacy-location"
                : $"{description} : liste BSS impossible ({code})");
            return;
        }

        try
        {
            DumpBssList(r, bss, guid, description, number, connectedBssid, verdicts);
        }
        finally
        {
            Wlan.WlanFreeMemory(bss);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void Scan(Report r, IntPtr h, Guid guid, string description, List<string> verdicts)
    {
        using var done = new ManualResetEventSlim();
        var outcome = "aucune notification";
        var pDataOffset = IntPtr.Size == 8 ? 32 : 28;
        Wlan.NotificationCallback callback = (data, _) =>
        {
            var source = (uint)Marshal.ReadInt32(data);
            var notification = Marshal.ReadInt32(data, 4);
            var itf = Marshal.PtrToStructure<Guid>(data + 8);
            if (source != Wlan.NotificationSourceAcm || itf != guid)
            {
                return;
            }

            if (notification == Wlan.AcmScanComplete)
            {
                outcome = "scan_complete";
                done.Set();
            }
            else if (notification == Wlan.AcmScanFail)
            {
                var dataSize = Marshal.ReadInt32(data, 24);
                var p = Marshal.ReadIntPtr(data, pDataOffset);
                var reason = dataSize >= 4 && p != IntPtr.Zero ? Marshal.ReadInt32(p) : -1;
                outcome = $"scan_fail, WLAN_REASON_CODE 0x{reason:X}";
                done.Set();
            }
        };

        var reg = Wlan.WlanRegisterNotification(h, Wlan.NotificationSourceAcm, true, callback, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        r.Line();
        r.Line($"WlanRegisterNotification(ACM) → {Code(reg)}");
        var sw = Stopwatch.StartNew();
        var code = Wlan.WlanScan(h, ref guid, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        r.Line($"WlanScan → {Code(code)}");
        if (code == 0)
        {
            var signaled = done.Wait(TimeSpan.FromSeconds(10));
            r.Line($"Fin d'analyse : {outcome} après {sw.ElapsedMilliseconds} ms{(signaled ? "" : " (délai de 10 s dépassé)")}");
            if (outcome.StartsWith("scan_fail", StringComparison.Ordinal))
            {
                verdicts.Add($"{description} : analyse en échec ({outcome})");
            }
        }
        else if (code == 5)
        {
            verdicts.Add($"{description} : WlanScan refusé (ERROR_ACCESS_DENIED) → localisation refusée probable");
        }

        Wlan.WlanRegisterNotification(h, Wlan.NotificationSourceNone, true, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        GC.KeepAlive(callback);
    }

    // WLAN_CONNECTION_ATTRIBUTES : isState @0 · mode @4 · profil WCHAR[256] @8
    //   association @520 : SSID (len @520, octets @524) · bssType @556 · BSSID @560 · phy @568 · phyIndex @572 · qualité @576 · rx @580 · tx @584
    //   sécurité @588 : enabled @588 · 802.1X @592 · auth @596 · cipher @600
    private static void PrintConnection(Report r, byte[] a)
    {
        var s = a.AsSpan();
        var profile = Encoding.Unicode.GetString(a, 8, 512).TrimEnd('\0');
        var ssid = s.Slice(524, Math.Min(32, BinaryPrimitives.ReadInt32LittleEndian(s[520..])));
        r.Line($"   Profil     : {profile}");
        r.Line($"   SSID       : {SsidText(ssid)}   (hex {Convert.ToHexString(ssid)})");
        r.Line($"   BSSID      : {Output.Mac(s.Slice(560, 6).ToArray())}");
        r.Line($"   PHY        : {Wlan.Name(Wlan.PhyTypes, BinaryPrimitives.ReadInt32LittleEndian(s[568..]))}");
        r.Line($"   Qualité    : {BinaryPrimitives.ReadUInt32LittleEndian(s[576..])} %");
        r.Line($"   Débit      : rx {BinaryPrimitives.ReadUInt32LittleEndian(s[580..]) / 1000} Mb/s · tx {BinaryPrimitives.ReadUInt32LittleEndian(s[584..]) / 1000} Mb/s");
        r.Line($"   Sécurité   : activée={BinaryPrimitives.ReadInt32LittleEndian(s[588..]) != 0} · 802.1X={BinaryPrimitives.ReadInt32LittleEndian(s[592..]) != 0} · {Wlan.Auth(BinaryPrimitives.ReadInt32LittleEndian(s[596..]))} · {Wlan.Cipher(BinaryPrimitives.ReadInt32LittleEndian(s[600..]))}");
    }

    [SupportedOSPlatform("windows")]
    private static void QueryInt(Report r, IntPtr h, Guid guid, int opcode, string name)
    {
        var code = Wlan.WlanQueryInterface(h, ref guid, opcode, IntPtr.Zero, out var size, out var data, IntPtr.Zero);
        var value = code == 0 && size >= 4 ? Marshal.ReadInt32(data).ToString(CultureInfo.InvariantCulture) : "—";
        if (code == 0)
        {
            Wlan.WlanFreeMemory(data);
        }

        r.Line($"WlanQueryInterface({name}) → {Code(code)} · valeur {value}");
    }

    // WLAN_BSS_ENTRY : SSID @0 (len) @4 (octets) · phyId @36 · BSSID @40 · bssType @48 · phyType @52 · rssi @56 · linkQuality @60
    //   inRegDomain @64 · beaconPeriod @66 · timestamp @72 · hostTimestamp @80 · capability @88 · centerFreq kHz @92
    //   rateSet @96 (len) @100 (USHORT[126]) · ieOffset @352 · ieSize @356
    private static void DumpBssList(Report r, IntPtr list, Guid guid, string description, int number, byte[]? connectedBssid, List<string> verdicts)
    {
        var count = Marshal.ReadInt32(list, 4);
        var dir = Path.Combine(r.ArtifactDirectory, $"if{number}");
        Directory.CreateDirectory(dir);
        r.Title($"Points d'accès ({count}) — fichiers .bin dans {dir}");
        if (count == 0)
        {
            verdicts.Add($"{description} : liste BSS vide (aucun réseau, radio coupée, ou filtrage silencieux par la localisation ?)");
        }

        using var json = new Utf8JsonWriter(File.Create(Path.Combine(dir, "index.json")), new JsonWriterOptions { Indented = true });
        json.WriteStartObject();
        json.WriteString("interface", description);
        json.WriteString("guid", guid.ToString());
        json.WriteString("captured", DateTimeOffset.Now.ToString("o", CultureInfo.InvariantCulture));
        json.WriteString("machine", Environment.MachineName);
        json.WriteStartArray("entries");

        var raw = new byte[Wlan.BssEntrySize];
        for (var i = 0; i < count; i++)
        {
            var entry = list + 8 + i * Wlan.BssEntrySize;
            Marshal.Copy(entry, raw, 0, raw.Length);
            var s = raw.AsSpan();
            var ssid = s.Slice(4, Math.Min(32, BinaryPrimitives.ReadInt32LittleEndian(s))).ToArray();
            var bssid = s.Slice(40, 6).ToArray();
            var phy = BinaryPrimitives.ReadInt32LittleEndian(s[52..]);
            var rssi = BinaryPrimitives.ReadInt32LittleEndian(s[56..]);
            var quality = BinaryPrimitives.ReadUInt32LittleEndian(s[60..]);
            var capability = BinaryPrimitives.ReadUInt16LittleEndian(s[88..]);
            var freqKhz = BinaryPrimitives.ReadUInt32LittleEndian(s[92..]);
            var ieOffset = BinaryPrimitives.ReadInt32LittleEndian(s[352..]);
            var ieSize = BinaryPrimitives.ReadInt32LittleEndian(s[356..]);
            var ie = new byte[Math.Max(0, ieSize)];
            if (ie.Length > 0)
            {
                Marshal.Copy(entry + ieOffset, ie, 0, ie.Length);
            }

            var connected = connectedBssid is not null && bssid.AsSpan().SequenceEqual(connectedBssid);
            var file = $"{i + 1:D2}_{Convert.ToHexString(bssid)}_{Output.Safe(SsidText(ssid))}.bin";
            File.WriteAllBytes(Path.Combine(dir, file), ie);

            var mhz = freqKhz / 1000;
            r.Line();
            r.Line($"{i + 1,2}. {SsidText(ssid),-32} {Output.Mac(bssid)}  {rssi,4} dBm  q {quality,3} %  {mhz} MHz canal {Channel(mhz)}  {Wlan.Name(Wlan.PhyTypes, phy)}  cap 0x{capability:X4}  IE {ie.Length} o{(connected ? "  [CONNECTÉ]" : "")}");
            IeDump.Summarize(r, ie, "      ");

            json.WriteStartObject();
            json.WriteString("file", file);
            json.WriteString("ssid", SsidText(ssid));
            json.WriteString("ssidHex", Convert.ToHexString(ssid));
            json.WriteString("bssid", Output.Mac(bssid));
            json.WriteNumber("bssType", BinaryPrimitives.ReadInt32LittleEndian(s[48..]));
            json.WriteNumber("phyType", phy);
            json.WriteNumber("rssi", rssi);
            json.WriteNumber("linkQuality", quality);
            json.WriteBoolean("inRegDomain", raw[64] != 0);
            json.WriteNumber("beaconPeriod", BinaryPrimitives.ReadUInt16LittleEndian(s[66..]));
            json.WriteNumber("capability", capability);
            json.WriteNumber("centerFrequencyKhz", freqKhz);
            json.WriteNumber("channel", Channel(mhz));
            json.WriteNumber("ieSize", ie.Length);
            json.WriteBoolean("connected", connected);
            json.WriteEndObject();
        }

        json.WriteEndArray();
        json.WriteEndObject();
    }

    private static int Channel(uint mhz) => mhz switch
    {
        2484 => 14,
        >= 2412 and <= 2472 => (int)(mhz - 2407) / 5,
        5935 => 2,
        >= 5000 and < 5925 => (int)(mhz - 5000) / 5,
        >= 5925 and <= 7125 => (int)(mhz - 5950) / 5,
        _ => 0,
    };

    public static string SsidText(ReadOnlySpan<byte> ssid)
    {
        if (ssid.Length == 0 || !ssid.ContainsAnyExcept((byte)0))
        {
            return "(réseau masqué)";
        }

        var text = Encoding.UTF8.GetString(ssid);
        return new string(text.Select(c => char.IsControl(c) ? '·' : c).ToArray());
    }

    private static string Code(uint code) =>
        code == 0 ? "0 (OK)" : $"{code} (0x{code:X8}) {new Win32Exception(unchecked((int)code)).Message}";

    private static void PrintVerdicts(Report r, List<string> verdicts)
    {
        r.Title("Constats");
        if (verdicts.Count == 0)
        {
            r.Line("Aucune indisponibilité détectée.");
        }

        foreach (var v in verdicts)
        {
            r.Line("• " + v);
        }
    }
}

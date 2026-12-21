using System.Runtime.InteropServices;

namespace PacketWatch.V2Check;

/// <summary>iphlpapi.dll — table des voisins (GetIpNetTable2, sans droits admin).</summary>
internal static class IpHlp
{
    public const ushort AfUnspec = 0;
    public const ushort AfInet = 2;
    public const ushort AfInet6 = 23;

    /// <summary>sizeof(MIB_IPNET_ROW2) en x86 comme en x64 ; la table commence à +8 (alignement du NET_LUID).</summary>
    public const int RowSize = 88;
    public const int TableOffset = 8;

    [DllImport("iphlpapi.dll")]
    public static extern int GetIpNetTable2(ushort family, out IntPtr table);

    [DllImport("iphlpapi.dll")]
    public static extern void FreeMibTable(IntPtr memory);

    public static readonly string[] StateNames =
        ["Unreachable", "Incomplete", "Probe", "Delay", "Stale", "Reachable", "Permanent"];
}

/// <summary>wlanapi.dll — API Wi-Fi native.</summary>
internal static class Wlan
{
    private const string Dll = "wlanapi.dll";

    public const uint ClientVersion = 2;
    public const int BssTypeAny = 3;
    public const int OpcodeCurrentConnection = 7;
    public const int OpcodeChannelNumber = 8;
    public const int OpcodeRssi = 0x10000102;
    public const uint NotificationSourceNone = 0;
    public const uint NotificationSourceAcm = 0x08;
    public const int AcmScanComplete = 7;
    public const int AcmScanFail = 8;

    /// <summary>sizeof(WLAN_INTERFACE_INFO) : GUID (16) + WCHAR[256] (512) + état (4).</summary>
    public const int InterfaceInfoSize = 532;
    /// <summary>sizeof(WLAN_BSS_ENTRY).</summary>
    public const int BssEntrySize = 360;
    /// <summary>sizeof(WLAN_CONNECTION_ATTRIBUTES).</summary>
    public const int ConnectionAttributesSize = 604;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    public delegate void NotificationCallback(IntPtr data, IntPtr context);

    [DllImport(Dll)]
    public static extern uint WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiatedVersion, out IntPtr clientHandle);

    [DllImport(Dll)]
    public static extern uint WlanCloseHandle(IntPtr clientHandle, IntPtr reserved);

    [DllImport(Dll)]
    public static extern uint WlanEnumInterfaces(IntPtr clientHandle, IntPtr reserved, out IntPtr interfaceList);

    [DllImport(Dll)]
    public static extern uint WlanScan(IntPtr clientHandle, ref Guid interfaceGuid, IntPtr dot11Ssid, IntPtr ieData, IntPtr reserved);

    [DllImport(Dll)]
    public static extern uint WlanGetNetworkBssList(IntPtr clientHandle, ref Guid interfaceGuid, IntPtr dot11Ssid, int bssType,
        [MarshalAs(UnmanagedType.Bool)] bool securityEnabled, IntPtr reserved, out IntPtr bssList);

    [DllImport(Dll)]
    public static extern uint WlanGetAvailableNetworkList(IntPtr clientHandle, ref Guid interfaceGuid, uint flags, IntPtr reserved, out IntPtr networkList);

    [DllImport(Dll)]
    public static extern uint WlanQueryInterface(IntPtr clientHandle, ref Guid interfaceGuid, int opCode, IntPtr reserved,
        out uint dataSize, out IntPtr data, IntPtr opcodeValueType);

    [DllImport(Dll)]
    public static extern uint WlanRegisterNotification(IntPtr clientHandle, uint notificationSource,
        [MarshalAs(UnmanagedType.Bool)] bool ignoreDuplicate, NotificationCallback? callback, IntPtr context, IntPtr reserved, IntPtr previousSource);

    [DllImport(Dll)]
    public static extern void WlanFreeMemory(IntPtr memory);

    public static readonly string[] InterfaceStates =
        ["not_ready", "connected", "ad_hoc_network_formed", "disconnecting", "disconnected", "associating", "discovering", "authenticating"];

    public static readonly string[] PhyTypes =
        ["unknown", "fhss", "dsss", "irbaseband", "ofdm (a)", "hrdsss (b)", "erp (g)", "ht (n)", "vht (ac)", "dmg (ad)", "he (ax)", "eht (be)"];

    public static string Name(string[] names, long value) =>
        value >= 0 && value < names.Length ? $"{names[value]} ({value})" : $"? ({value})";

    public static string Auth(int v) => v switch
    {
        1 => "open", 2 => "shared_key", 3 => "WPA", 4 => "WPA_PSK", 5 => "WPA_NONE", 6 => "RSNA", 7 => "RSNA_PSK",
        8 => "WPA3_ENT_192", 9 => "WPA3_SAE", 10 => "OWE", 11 => "WPA3_ENT",
        _ => "?",
    } + $" ({v})";

    public static string Cipher(int v) => v switch
    {
        0 => "none", 1 => "WEP40", 2 => "TKIP", 4 => "CCMP", 5 => "WEP104", 6 => "BIP", 8 => "GCMP", 9 => "GCMP-256", 10 => "CCMP-256",
        0x100 => "USE_GROUP", 0x101 => "WEP",
        _ => "?",
    } + $" (0x{v:X})";
}

using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace PacketWatch.Core.Wifi;

/// <summary>Carte Wi-Fi (<c>WLAN_INTERFACE_INFO</c>).</summary>
internal sealed record WlanInterfaceInfo(Guid Id, string Description, int State);

/// <summary>Réseau connecté (<c>WLAN_CONNECTION_ATTRIBUTES</c>, partie association).</summary>
internal sealed record WlanConnectionInfo(int State, byte[] Ssid, byte[] Bssid);

/// <summary>Entrée BSS (<c>WLAN_BSS_ENTRY</c>) et ses éléments d'information bruts (contenu des fichiers <c>.bin</c> de V2Check).</summary>
internal sealed record WlanBssEntry(byte[] Ssid, byte[] Bssid, int RssiDbm, ushort Capability, uint CenterFrequencyKhz, byte[] InformationElements);

/// <summary>
/// Accès à <c>wlanapi.dll</c>, isolé pour les tests. Une instance = un handle client, fermé par <see cref="IDisposable.Dispose"/>.
/// Les codes retour Win32 sont rendus tels quels ; <see cref="Open"/> peut lever <see cref="DllNotFoundException"/>.
/// </summary>
internal interface IWlanApi : IDisposable
{
    uint Open();

    uint EnumInterfaces(out IReadOnlyList<WlanInterfaceInfo> interfaces);

    uint QueryCurrentConnection(Guid interfaceId, out WlanConnectionInfo? connection);

    /// <summary><c>WlanScan</c> sur chaque carte puis attente des notifications de fin (ou délai / annulation). Code de <c>WlanScan</c> par carte.</summary>
    IReadOnlyDictionary<Guid, uint> Scan(IReadOnlyList<Guid> interfaceIds, TimeSpan timeout, CancellationToken cancellationToken);

    uint GetBssList(Guid interfaceId, out IReadOnlyList<WlanBssEntry> entries);
}

/// <summary>Dispositions mémoire mesurées au lot 11 (identiques en x86 et x64 pour ces structures).</summary>
internal static class WlanLayout
{
    /// <summary><c>WLAN_INTERFACE_INFO</c> : GUID (16) + WCHAR[256] (512) + état (4).</summary>
    public const int InterfaceInfoSize = 532;

    /// <summary><c>WLAN_BSS_ENTRY</c>.</summary>
    public const int BssEntrySize = 360;

    /// <summary><c>WLAN_CONNECTION_ATTRIBUTES</c>.</summary>
    public const int ConnectionAttributesSize = 604;

    /// <summary>Listes (<c>WLAN_INTERFACE_INFO_LIST</c>, <c>WLAN_BSS_LIST</c>) : éléments à partir de +8.</summary>
    public const int ListHeaderSize = 8;

    /// <summary><c>wlan_interface_state_connected</c>.</summary>
    public const int StateConnected = 1;

    /// <summary>Taille maximale acceptée pour les éléments d'information d'une entrée (garde-fou).</summary>
    public const int MaxInformationElements = 64 * 1024;

    public static WlanInterfaceInfo ParseInterface(ReadOnlySpan<byte> b)
    {
        var id = new Guid(b[..16]);
        var name = MemoryMarshal.Cast<byte, char>(b.Slice(16, 512));
        var end = name.IndexOf('\0');
        var description = new string(end >= 0 ? name[..end] : name);
        return new WlanInterfaceInfo(id, description, BinaryPrimitives.ReadInt32LittleEndian(b[528..]));
    }

    /// <summary>isState @0 · SSID (longueur @520, octets @524) · BSSID @560.</summary>
    public static WlanConnectionInfo ParseConnection(ReadOnlySpan<byte> b)
    {
        var ssidLength = Math.Clamp(BinaryPrimitives.ReadInt32LittleEndian(b[520..]), 0, 32);
        return new WlanConnectionInfo(BinaryPrimitives.ReadInt32LittleEndian(b), b.Slice(524, ssidLength).ToArray(), b.Slice(560, 6).ToArray());
    }

    /// <summary>SSID (longueur @0, octets @4) · BSSID @40 · rssi @56 · capacités @88 · fréquence centrale (kHz) @92 · IE : décalage @352, taille @356.</summary>
    public static WlanBssEntry ParseBssEntry(ReadOnlySpan<byte> entry, ReadOnlySpan<byte> informationElements)
    {
        var ssidLength = Math.Clamp(BinaryPrimitives.ReadInt32LittleEndian(entry), 0, 32);
        return new WlanBssEntry(
            entry.Slice(4, ssidLength).ToArray(),
            entry.Slice(40, 6).ToArray(),
            BinaryPrimitives.ReadInt32LittleEndian(entry[56..]),
            BinaryPrimitives.ReadUInt16LittleEndian(entry[88..]),
            BinaryPrimitives.ReadUInt32LittleEndian(entry[92..]),
            informationElements.ToArray());
    }

    /// <summary>Emplacement des éléments d'information d'une entrée, vérifié contre la taille totale de la liste.</summary>
    public static (int Offset, int Size)? InformationElementsRange(ReadOnlySpan<byte> entry, long entryOffsetInList, long listTotalSize)
    {
        var offset = BinaryPrimitives.ReadInt32LittleEndian(entry[352..]);
        var size = BinaryPrimitives.ReadInt32LittleEndian(entry[356..]);
        if (size <= 0)
        {
            return (0, 0);
        }

        if (offset < BssEntrySize || size > MaxInformationElements || entryOffsetInList + offset + size > listTotalSize)
        {
            return null;
        }

        return (offset, size);
    }
}

/// <summary>Implémentation réelle (Windows). Toute mémoire rendue par l'API est libérée par <c>WlanFreeMemory</c> dans un <c>finally</c>.</summary>
internal sealed class NativeWlanApi : IWlanApi
{
    private const uint ClientVersion = 2;
    private const int OpcodeCurrentConnection = 7;
    private const int BssTypeAny = 3;
    private const uint NotificationSourceNone = 0;
    private const uint NotificationSourceAcm = 0x08;
    private const int AcmScanComplete = 7;
    private const int AcmScanFail = 8;

    private IntPtr _handle;

    public uint Open()
    {
        var code = Native.WlanOpenHandle(ClientVersion, IntPtr.Zero, out _, out var handle);
        if (code == 0)
        {
            _handle = handle;
        }

        return code;
    }

    public uint EnumInterfaces(out IReadOnlyList<WlanInterfaceInfo> interfaces)
    {
        interfaces = [];
        var code = Native.WlanEnumInterfaces(_handle, IntPtr.Zero, out var list);
        if (code != 0 || list == IntPtr.Zero)
        {
            return code;
        }

        try
        {
            var count = Math.Clamp(Marshal.ReadInt32(list), 0, 64);
            var result = new List<WlanInterfaceInfo>(count);
            var raw = new byte[WlanLayout.InterfaceInfoSize];
            for (var i = 0; i < count; i++)
            {
                Marshal.Copy(list + WlanLayout.ListHeaderSize + i * WlanLayout.InterfaceInfoSize, raw, 0, raw.Length);
                result.Add(WlanLayout.ParseInterface(raw));
            }

            interfaces = result;
            return 0;
        }
        finally
        {
            Native.WlanFreeMemory(list);
        }
    }

    public uint QueryCurrentConnection(Guid interfaceId, out WlanConnectionInfo? connection)
    {
        connection = null;
        var code = Native.WlanQueryInterface(_handle, ref interfaceId, OpcodeCurrentConnection, IntPtr.Zero, out var size, out var data, IntPtr.Zero);
        if (code != 0 || data == IntPtr.Zero)
        {
            return code;
        }

        try
        {
            if (size >= WlanLayout.ConnectionAttributesSize)
            {
                var raw = new byte[WlanLayout.ConnectionAttributesSize];
                Marshal.Copy(data, raw, 0, raw.Length);
                connection = WlanLayout.ParseConnection(raw);
            }

            return 0;
        }
        finally
        {
            Native.WlanFreeMemory(data);
        }
    }

    public IReadOnlyDictionary<Guid, uint> Scan(IReadOnlyList<Guid> interfaceIds, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var codes = new Dictionary<Guid, uint>();
        var pending = new HashSet<Guid>();
        var gate = new object();
        using var done = new ManualResetEventSlim();
        Native.NotificationCallback callback = (data, _) =>
        {
            try
            {
                var source = (uint)Marshal.ReadInt32(data);
                var notification = Marshal.ReadInt32(data, 4);
                var id = Marshal.PtrToStructure<Guid>(data + 8);
                if (source != NotificationSourceAcm || notification is not (AcmScanComplete or AcmScanFail))
                {
                    return;
                }

                lock (gate)
                {
                    if (pending.Remove(id) && pending.Count == 0)
                    {
                        done.Set();
                    }
                }
            }
            catch (Exception)
            {
                // Rappel natif : aucune exception ne doit remonter vers wlanapi.
            }
        };

        var registered = Native.WlanRegisterNotification(_handle, NotificationSourceAcm, true, callback, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) == 0;
        try
        {
            foreach (var id in interfaceIds)
            {
                lock (gate)
                {
                    pending.Add(id);
                }

                var copy = id;
                var code = Native.WlanScan(_handle, ref copy, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                codes[id] = code;
                if (code != 0)
                {
                    lock (gate)
                    {
                        pending.Remove(id);
                    }
                }
            }

            bool wait;
            lock (gate)
            {
                wait = pending.Count > 0;
            }

            if (wait)
            {
                // Sans notification (inscription refusée), le délai fixe tient lieu d'attente.
                try
                {
                    done.Wait(registered ? timeout : TimeSpan.FromMilliseconds(Math.Min(timeout.TotalMilliseconds, 4000)), cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    // Annulation : lecture de ce qui est déjà connu.
                }
            }
        }
        finally
        {
            if (registered)
            {
                Native.WlanRegisterNotification(_handle, NotificationSourceNone, true, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            }

            GC.KeepAlive(callback);
        }

        return codes;
    }

    public uint GetBssList(Guid interfaceId, out IReadOnlyList<WlanBssEntry> entries)
    {
        entries = [];
        var code = Native.WlanGetNetworkBssList(_handle, ref interfaceId, IntPtr.Zero, BssTypeAny, false, IntPtr.Zero, out var list);
        if (code != 0 || list == IntPtr.Zero)
        {
            return code;
        }

        try
        {
            var total = (uint)Marshal.ReadInt32(list);
            var count = (uint)Marshal.ReadInt32(list, 4);
            var result = new List<WlanBssEntry>();
            var raw = new byte[WlanLayout.BssEntrySize];
            for (long i = 0; i < count; i++)
            {
                var offset = WlanLayout.ListHeaderSize + i * WlanLayout.BssEntrySize;
                if (offset + WlanLayout.BssEntrySize > total)
                {
                    break;
                }

                var entry = list + (nint)offset;
                Marshal.Copy(entry, raw, 0, raw.Length);
                var range = WlanLayout.InformationElementsRange(raw, offset, total);
                var ie = Array.Empty<byte>();
                if (range is { Size: > 0 } r)
                {
                    ie = new byte[r.Size];
                    Marshal.Copy(entry + r.Offset, ie, 0, ie.Length);
                }

                result.Add(WlanLayout.ParseBssEntry(raw, ie));
            }

            entries = result;
            return 0;
        }
        finally
        {
            Native.WlanFreeMemory(list);
        }
    }

    public void Dispose()
    {
        var handle = Interlocked.Exchange(ref _handle, IntPtr.Zero);
        if (handle != IntPtr.Zero)
        {
            Native.WlanCloseHandle(handle, IntPtr.Zero);
        }
    }

    private static class Native
    {
        private const string Dll = "wlanapi.dll";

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
        public static extern uint WlanQueryInterface(IntPtr clientHandle, ref Guid interfaceGuid, int opCode, IntPtr reserved,
            out uint dataSize, out IntPtr data, IntPtr opcodeValueType);

        [DllImport(Dll)]
        public static extern uint WlanRegisterNotification(IntPtr clientHandle, uint notificationSource,
            [MarshalAs(UnmanagedType.Bool)] bool ignoreDuplicate, NotificationCallback? callback, IntPtr context, IntPtr reserved, IntPtr previousSource);

        [DllImport(Dll)]
        public static extern void WlanFreeMemory(IntPtr memory);
    }
}

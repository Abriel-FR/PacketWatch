using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using PacketWatch.Core.Wifi;

namespace PacketWatch.Core.Host;

/// <summary>État Wi-Fi d'une carte (lot 27) ; faux en test.</summary>
internal interface IHostWifiReader
{
    /// <summary>
    /// État de la carte <paramref name="interfaceId"/> (<c>current_connection</c> + RSSI + canal, sans balayage) ;
    /// déconnectée → état sans BSSID ; <c>null</c> si illisible (pas une carte Wi-Fi, service arrêté, localisation refusée, Linux).
    /// </summary>
    HostWifiState? Read(string interfaceId);
}

/// <summary>
/// <c>wlanapi.dll</c> (Windows) : un handle par lecture (toutes les 5 s), mémoire rendue par l'API libérée dans un <c>finally</c>.
/// Reprend les opcodes mesurés par V3Check (lot 24) : <c>current_connection</c> (7), canal (8), RSSI (0x10000102).
/// </summary>
internal sealed class WlanHostWifiReader : IHostWifiReader
{
    private const uint ClientVersion = 2;
    private const int OpcodeCurrentConnection = 7;
    private const int OpcodeChannelNumber = 8;
    private const int OpcodeRssi = 0x10000102;
    private const uint ErrorAccessDenied = 5;

    private int _unavailable; // 1 : wlanapi.dll absente, plus aucun appel

    public HostWifiState? Read(string interfaceId)
    {
        if (!OperatingSystem.IsWindows() || Volatile.Read(ref _unavailable) == 1 || !Guid.TryParse(interfaceId, out var guid))
        {
            return null;
        }

        IntPtr handle;
        try
        {
            if (Native.WlanOpenHandle(ClientVersion, IntPtr.Zero, out _, out handle) != 0)
            {
                return null; // service WLAN arrêté (1062) ou autre
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            Volatile.Write(ref _unavailable, 1);
            return null;
        }

        try
        {
            var code = Native.WlanQueryInterface(handle, ref guid, OpcodeCurrentConnection, IntPtr.Zero, out var size, out var data, IntPtr.Zero);
            if (code == ErrorAccessDenied)
            {
                return null;
            }

            if (code != 0 || data == IntPtr.Zero)
            {
                return new HostWifiState(null, null, null, null); // carte Wi-Fi non connectée (ou pas une carte Wi-Fi : filtrée par l'appelant)
            }

            WlanConnectionInfo connection;
            try
            {
                if (size < WlanLayout.ConnectionAttributesSize)
                {
                    return null;
                }

                var raw = new byte[WlanLayout.ConnectionAttributesSize];
                Marshal.Copy(data, raw, 0, raw.Length);
                connection = WlanLayout.ParseConnection(raw);
            }
            finally
            {
                Native.WlanFreeMemory(data);
            }

            if (connection.State != WlanLayout.StateConnected)
            {
                return new HostWifiState(null, null, null, null);
            }

            return new HostWifiState(
                connection.Ssid.Length == 0 ? null : Encoding.UTF8.GetString(connection.Ssid),
                HostText.Mac(connection.Bssid),
                QueryInt(handle, guid, OpcodeRssi),
                QueryInt(handle, guid, OpcodeChannelNumber));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning("PacketWatch : lecture Wi-Fi {0} : {1}", interfaceId, ex.Message);
            return null;
        }
        finally
        {
            Native.WlanCloseHandle(handle, IntPtr.Zero);
        }
    }

    private static int? QueryInt(IntPtr handle, Guid guid, int opcode)
    {
        if (Native.WlanQueryInterface(handle, ref guid, opcode, IntPtr.Zero, out var size, out var data, IntPtr.Zero) != 0 || data == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return size >= 4 ? Marshal.ReadInt32(data) : null;
        }
        finally
        {
            Native.WlanFreeMemory(data);
        }
    }

    private static class Native
    {
        private const string Dll = "wlanapi.dll";

        [DllImport(Dll)]
        public static extern uint WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiatedVersion, out IntPtr clientHandle);

        [DllImport(Dll)]
        public static extern uint WlanCloseHandle(IntPtr clientHandle, IntPtr reserved);

        [DllImport(Dll)]
        public static extern uint WlanQueryInterface(IntPtr clientHandle, ref Guid interfaceGuid, int opCode, IntPtr reserved,
            out uint dataSize, out IntPtr data, IntPtr opcodeValueType);

        [DllImport(Dll)]
        public static extern void WlanFreeMemory(IntPtr memory);
    }
}

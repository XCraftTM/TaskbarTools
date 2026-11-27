using System.Runtime.InteropServices;

namespace TaskbarTools.Core.Bluetooth;

/// <summary>
/// Direkter Zugriff auf Geräte-Eigenschaften über die Configuration-Manager-API (cfgmgr32).
/// Schnell, synchron, ohne WMI (das langsam ist und Handles leckt).
/// </summary>
internal static class CfgMgr32
{
    private const uint CR_SUCCESS = 0x00;
    private const uint CR_BUFFER_SMALL = 0x1A;
    private const uint CM_GETIDLIST_FILTER_ENUMERATOR = 0x1;
    private const uint CM_LOCATE_DEVNODE_PHANTOM = 0x1;

    private const uint DEVPROP_TYPE_BYTE = 0x03;
    private const uint DEVPROP_TYPE_BOOLEAN = 0x11;
    private const uint DEVPROP_TYPE_STRING = 0x12;

    [StructLayout(LayoutKind.Sequential)]
    public struct DEVPROPKEY(Guid fmtid, uint pid)
    {
        public Guid Fmtid = fmtid;
        public uint Pid = pid;
    }

    /// <summary>Akkustand in Prozent (Byte). Bei Classic-Geräten am "Hands-Free AG"-Knoten, bei BLE am Geräteknoten.</summary>
    public static readonly DEVPROPKEY BatteryLevel = new(new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"), 2);

    /// <summary>Verbunden ja/nein (Boolean) am Geräteknoten (BTHENUM\DEV_… bzw. BTHLE\DEV_…).</summary>
    public static readonly DEVPROPKEY IsConnected = new(new Guid("83DA6326-97A6-4088-9453-A1923F573B29"), 15);

    /// <summary>DEVPKEY_Device_FriendlyName</summary>
    public static readonly DEVPROPKEY FriendlyName = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_List_SizeW(out uint pulLen, string? pszFilter, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_ListW(string? pszFilter, [Out] char[] buffer, uint bufferLen, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNodeW(out uint pdnDevInst, string pDeviceID, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_DevNode_PropertyW(uint dnDevInst, ref DEVPROPKEY propertyKey, out uint propertyType, [Out] byte[]? propertyBuffer, ref uint propertyBufferSize, uint ulFlags);

    /// <summary>Alle Geräte-Instanz-IDs eines Enumerators (z. B. "BTHENUM", "BTHLE"), auch nicht vorhandene.</summary>
    public static IReadOnlyList<string> GetDeviceIds(string enumerator)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (CM_Get_Device_ID_List_SizeW(out var length, enumerator, CM_GETIDLIST_FILTER_ENUMERATOR) != CR_SUCCESS) return [];
            var buffer = new char[length];
            var result = CM_Get_Device_ID_ListW(enumerator, buffer, length, CM_GETIDLIST_FILTER_ENUMERATOR);
            if (result == CR_BUFFER_SMALL) continue; // Liste hat sich zwischendurch geändert
            if (result != CR_SUCCESS) return [];
            return new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        }
        return [];
    }

    public static bool TryLocate(string instanceId, out uint devInst) => CM_Locate_DevNodeW(out devInst, instanceId, CM_LOCATE_DEVNODE_PHANTOM) == CR_SUCCESS;

    public static byte? GetByte(uint devInst, DEVPROPKEY key) =>
        TryGetProperty(devInst, key, DEVPROP_TYPE_BYTE, out var data) && data.Length >= 1 ? data[0] : null;

    public static bool? GetBool(uint devInst, DEVPROPKEY key) =>
        TryGetProperty(devInst, key, DEVPROP_TYPE_BOOLEAN, out var data) && data.Length >= 1 ? data[0] != 0 : null;

    public static string? GetString(uint devInst, DEVPROPKEY key) =>
        TryGetProperty(devInst, key, DEVPROP_TYPE_STRING, out var data) ? System.Text.Encoding.Unicode.GetString(data).TrimEnd('\0') : null;

    private static bool TryGetProperty(uint devInst, DEVPROPKEY key, uint expectedType, out byte[] data)
    {
        data = [];
        uint size = 0;
        var result = CM_Get_DevNode_PropertyW(devInst, ref key, out var type, null, ref size, 0);
        if (result != CR_BUFFER_SMALL || size == 0) return false;

        var buffer = new byte[size];
        result = CM_Get_DevNode_PropertyW(devInst, ref key, out type, buffer, ref size, 0);
        if (result != CR_SUCCESS || type != expectedType) return false;

        data = buffer;
        return true;
    }
}

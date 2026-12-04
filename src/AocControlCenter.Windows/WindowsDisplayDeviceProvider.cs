using System.Runtime.InteropServices;
using AocControlCenter.Core.Diagnostics;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Results;

namespace AocControlCenter.Windows;

/// <summary>
/// Reads display and monitor device records with <c>EnumDisplayDevices</c> to associate DDC/CI monitors
/// with Windows displays. Read-only: it never changes display configuration.
/// </summary>
public sealed class WindowsDisplayDeviceProvider : IDisplayDeviceProvider
{
    private const uint StateAttachedToDesktop = 0x1;
    private const uint StatePrimaryDevice = 0x4;
    private const uint StateActive = 0x1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [DllImport("user32.dll", EntryPoint = "EnumDisplayDevicesW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

    private static DISPLAY_DEVICE NewRecord() => new()
    {
        cb = Marshal.SizeOf<DISPLAY_DEVICE>(), DeviceName = "", DeviceString = "", DeviceID = "", DeviceKey = "",
    };

    /// <inheritdoc />
    public HardwareOperationResult<IReadOnlyList<DisplayAdapterInfo>> GetDisplays()
    {
        if (!OperatingSystem.IsWindows())
            return HardwareOperationResult.Failure<IReadOnlyList<DisplayAdapterInfo>>(
                HardwareError.Other("EnumDisplayDevices", "Only available on Windows."));

        var result = new List<DisplayAdapterInfo>();
        for (uint i = 0; ; i++)
        {
            var adapter = NewRecord();
            if (!EnumDisplayDevices(null, i, ref adapter, 0))
                break; // End of list (the API reports the end as failure).

            if ((adapter.StateFlags & StateAttachedToDesktop) == 0) continue;

            var monitors = new List<DisplayMonitorInfo>();
            for (uint j = 0; ; j++)
            {
                var mon = NewRecord();
                if (!EnumDisplayDevices(adapter.DeviceName, j, ref mon, 0)) break;
                if ((mon.StateFlags & StateActive) == 0) continue;
                monitors.Add(new DisplayMonitorInfo(mon.DeviceName, mon.DeviceString, mon.DeviceID, mon.DeviceKey));
            }

            result.Add(new DisplayAdapterInfo(
                adapter.DeviceName, adapter.DeviceString, (adapter.StateFlags & StatePrimaryDevice) != 0, monitors));
        }
        return HardwareOperationResult.Success<IReadOnlyList<DisplayAdapterInfo>>(result);
    }
}

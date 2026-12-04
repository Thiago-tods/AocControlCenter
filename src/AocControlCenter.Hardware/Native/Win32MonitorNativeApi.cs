using System.Runtime.InteropServices;
using System.Text;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Results;

namespace AocControlCenter.Hardware.Native;

/// <summary>Real implementation of <see cref="IMonitorNativeApi"/> over User32 and Dxva2. Read-only.</summary>
public sealed class Win32MonitorNativeApi : IMonitorNativeApi
{
    private const uint MaxCapabilitiesLength = 64 * 1024;

    /// <inheritdoc />
    public string? UnavailableReason =>
        OperatingSystem.IsWindows() ? null : "The Windows Monitor Configuration API is only available on Windows.";

    /// <inheritdoc />
    public HardwareOperationResult<IReadOnlyList<DisplayMonitorEntry>> EnumerateDisplayMonitors()
    {
        var entries = new List<DisplayMonitorEntry>();
        Exception? callbackFailure = null;

        // Exceptions must not cross the native boundary: capture them and stop enumeration.
        NativeMethods.MonitorEnumProc callback = (nint h, nint hdc, ref NativeMethods.RECT r, nint data) =>
        {
            try
            {
                entries.Add(DescribeMonitor(h));
                return true;
            }
            catch (Exception ex)
            {
                callbackFailure = ex;
                return false;
            }
        };

        var ok = NativeMethods.EnumDisplayMonitors(0, 0, callback, 0);
        var error = Marshal.GetLastWin32Error();
        GC.KeepAlive(callback);

        if (callbackFailure is not null)
            return HardwareOperationResult.Failure<IReadOnlyList<DisplayMonitorEntry>>(
                HardwareError.Other("EnumDisplayMonitors", $"Callback failed: {callbackFailure.GetType().Name}: {callbackFailure.Message}"));
        if (!ok)
            return HardwareOperationResult.Failure<IReadOnlyList<DisplayMonitorEntry>>(
                HardwareError.FromWin32("EnumDisplayMonitors", error));
        return HardwareOperationResult.Success<IReadOnlyList<DisplayMonitorEntry>>(entries);
    }

    private static DisplayMonitorEntry DescribeMonitor(nint hMonitor)
    {
        var info = new NativeMethods.MONITORINFOEX { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFOEX>(), szDevice = "" };
        if (!NativeMethods.GetMonitorInfo(hMonitor, ref info))
            return new DisplayMonitorEntry(hMonitor, null, null, null, null,
                HardwareError.FromWin32("GetMonitorInfo", Marshal.GetLastWin32Error()));

        return new DisplayMonitorEntry(
            hMonitor, info.szDevice,
            new ScreenRect(info.rcMonitor.Left, info.rcMonitor.Top, info.rcMonitor.Right, info.rcMonitor.Bottom),
            new ScreenRect(info.rcWork.Left, info.rcWork.Top, info.rcWork.Right, info.rcWork.Bottom),
            (info.dwFlags & NativeMethods.MONITORINFOF_PRIMARY) != 0, null);
    }

    /// <inheritdoc />
    public HardwareOperationResult<IPhysicalMonitorSet> GetPhysicalMonitors(nint hMonitor)
    {
        if (!NativeMethods.GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out var count))
            return HardwareOperationResult.Failure<IPhysicalMonitorSet>(
                HardwareError.FromWin32("GetNumberOfPhysicalMonitorsFromHMONITOR", Marshal.GetLastWin32Error()));

        if (count == 0)
            return HardwareOperationResult.Success<IPhysicalMonitorSet>(new PhysicalMonitorSet([]));

        var array = new NativeMethods.PHYSICAL_MONITOR[count];
        if (!NativeMethods.GetPhysicalMonitorsFromHMONITOR(hMonitor, count, array))
        {
            // On failure no handles are owned, so nothing is destroyed.
            return HardwareOperationResult.Failure<IPhysicalMonitorSet>(
                HardwareError.FromWin32("GetPhysicalMonitorsFromHMONITOR", Marshal.GetLastWin32Error()));
        }
        return HardwareOperationResult.Success<IPhysicalMonitorSet>(new PhysicalMonitorSet(array));
    }

    /// <inheritdoc />
    public HardwareOperationResult<string> GetCapabilitiesString(nint physicalMonitor)
    {
        if (!NativeMethods.GetCapabilitiesStringLength(physicalMonitor, out var length))
            return HardwareOperationResult.Failure<string>(
                HardwareError.FromWin32("GetCapabilitiesStringLength", Marshal.GetLastWin32Error()));

        if (length == 0) return HardwareOperationResult.Success("");
        if (length > MaxCapabilitiesLength)
            return HardwareOperationResult.Failure<string>(
                HardwareError.Other("GetCapabilitiesStringLength", $"Implausible capabilities length {length}; refusing to allocate."));

        var buffer = new byte[length];
        if (!NativeMethods.CapabilitiesRequestAndCapabilitiesReply(physicalMonitor, buffer, length))
            return HardwareOperationResult.Failure<string>(
                HardwareError.FromWin32("CapabilitiesRequestAndCapabilitiesReply", Marshal.GetLastWin32Error()));

        var nul = Array.IndexOf(buffer, (byte)0);
        var count = nul >= 0 ? nul : buffer.Length;
        return HardwareOperationResult.Success(Encoding.ASCII.GetString(buffer, 0, count));
    }

    /// <inheritdoc />
    public HardwareOperationResult<RawVcpReply> GetVcpFeature(nint physicalMonitor, byte code)
    {
        if (!NativeMethods.GetVCPFeatureAndVCPFeatureReply(physicalMonitor, code, out var type, out var current, out var max))
            return HardwareOperationResult.Failure<RawVcpReply>(
                HardwareError.FromWin32("GetVCPFeatureAndVCPFeatureReply", Marshal.GetLastWin32Error()));
        return HardwareOperationResult.Success(new RawVcpReply(type, current, max));
    }
}

using System.Runtime.InteropServices;

namespace AocControlCenter.Hardware.Native;

/// <summary>
/// Native declarations. This class is intentionally read-only: no <c>SetVCPFeature</c>,
/// <c>SaveCurrentSettings</c> or any other write entry point is declared, and a test enforces that.
/// </summary>
internal static class NativeMethods
{
    private const string User32 = "user32.dll";
    private const string Dxva2 = "dxva2.dll";

    /// <summary>Size of <c>PHYSICAL_MONITOR.szPhysicalMonitorDescription</c> in characters.</summary>
    internal const int PhysicalMonitorDescriptionLength = 128;

    /// <summary>Size of <c>MONITORINFOEXW.szDevice</c> in characters (CCHDEVICENAME).</summary>
    internal const int DeviceNameLength = 32;

    [StructLayout(LayoutKind.Sequential)]
    internal struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    /// <summary>MONITORINFOEXW. cbSize must be set to the structure size.</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = DeviceNameLength)]
        public string szDevice;
    }

    internal const uint MONITORINFOF_PRIMARY = 1;

    /// <summary>PHYSICAL_MONITOR. The SDK header declares this structure with 1-byte packing.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 1, CharSet = CharSet.Unicode)]
    internal struct PHYSICAL_MONITOR
    {
        public nint hPhysicalMonitor;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = PhysicalMonitorDescriptionLength)]
        public string szPhysicalMonitorDescription;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal delegate bool MonitorEnumProc(nint hMonitor, nint hdcMonitor, ref RECT lprcMonitor, nint dwData);

    [DllImport(User32, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool EnumDisplayMonitors(nint hdc, nint lprcClip, MonitorEnumProc lpfnEnum, nint dwData);

    [DllImport(User32, EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetMonitorInfo(nint hMonitor, ref MONITORINFOEX lpmi);

    [DllImport(Dxva2, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(nint hMonitor, out uint pdwNumberOfPhysicalMonitors);

    [DllImport(Dxva2, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetPhysicalMonitorsFromHMONITOR(
        nint hMonitor, uint dwPhysicalMonitorArraySize, [Out] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    /// <summary>Destroys one handle. Declared for completeness; ownership uses <see cref="DestroyPhysicalMonitors"/>.</summary>
    [DllImport(Dxva2, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DestroyPhysicalMonitor(nint hMonitor);

    [DllImport(Dxva2, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DestroyPhysicalMonitors(uint dwPhysicalMonitorArraySize, PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport(Dxva2, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetCapabilitiesStringLength(nint hMonitor, out uint pdwCapabilitiesStringLengthInCharacters);

    /// <summary>The capabilities string is an ANSI (ASCII) LPSTR, so a byte buffer is used.</summary>
    [DllImport(Dxva2, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool CapabilitiesRequestAndCapabilitiesReply(
        nint hMonitor, byte[] pszASCIICapabilitiesString, uint dwCapabilitiesStringLengthInCharacters);

    /// <summary>Reads a VCP feature. <paramref name="pvct"/> receives <c>MC_VCP_CODE_TYPE</c>.</summary>
    [DllImport(Dxva2, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetVCPFeatureAndVCPFeatureReply(
        nint hMonitor, byte bVCPCode, out int pvct, out uint pdwCurrentValue, out uint pdwMaximumValue);
}

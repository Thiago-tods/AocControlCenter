using System.Runtime.InteropServices;

namespace AocControlCenter.Windows.Display;

/// <summary>Read-only native imports for display discovery: mode enumeration, monitor handles and DPI. Nothing here changes any setting.</summary>
internal static class NativeDisplayMethods
{
    internal const int EnumCurrentSettings = -1;
    internal delegate bool MonitorEnumProc(nint monitor, nint hdc, nint rect, nint data);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct MONITORINFOEX
    {
        public int cbSize;
        public int left, top, right, bottom, workLeft, workTop, workRight, workBottom;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    [DllImport("user32.dll", EntryPoint = "EnumDisplaySettingsExW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool EnumDisplaySettingsEx(string deviceName, int modeNum, ref WindowsDisplayModeProvider.DEVMODE devMode, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool EnumDisplayMonitors(nint hdc, nint clip, MonitorEnumProc callback, nint data);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetMonitorInfo(nint monitor, ref MONITORINFOEX info);

    [DllImport("shcore.dll")]
    internal static extern int GetDpiForMonitor(nint monitor, int dpiType, out uint dpiX, out uint dpiY);

    // Thread-scoped, restored right after use; asks Windows for the real per-monitor DPI instead of the process-wide value.
    [DllImport("user32.dll")]
    internal static extern nint SetThreadDpiAwarenessContext(nint context);

    internal static readonly nint PerMonitorAwareV2 = -4;
    internal const int MdtEffectiveDpi = 0;
}

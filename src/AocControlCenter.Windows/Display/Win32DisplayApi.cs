using System.Runtime.InteropServices;
using AocControlCenter.Core.Diagnostics;
using AocControlCenter.Core.Display;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Results;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AocControlCenter.Windows.Display;

/// <summary>
/// Reads Windows display state. Architecture: <c>EnumDisplayDevices</c> gives each display, its primary flag and its monitor;
/// <c>QueryDisplayConfig</c> + <c>DisplayConfigGetDeviceInfo</c> give the monitor device path, the connector, and the exact
/// rational refresh rate; <c>EnumDisplaySettingsEx</c> gives the current mode and the modes the driver lists for that display
/// (without <c>EDS_RAWMODE</c>, so modes the display is not validated for are excluded); <c>GetDpiForMonitor</c> gives scaling.
/// Read-only.
/// </summary>
public sealed class Win32DisplayApi(
    IDisplayDeviceProvider devices, IDisplayConnectionProvider connections, ILogger<Win32DisplayApi>? log = null) : IDisplayApi
{
    private const int MaxModes = 8192;
    private const uint DmDisplayOrientation = 0x00000080, DmInterlaced = 0x2;
    private readonly ILogger _log = (ILogger?)log ?? NullLogger.Instance;

    /// <inheritdoc />
    public HardwareOperationResult<IReadOnlyList<DisplayDescriptor>> GetDisplays()
    {
        if (!OperatingSystem.IsWindows())
            return HardwareOperationResult.Failure<IReadOnlyList<DisplayDescriptor>>(HardwareError.Other("EnumDisplaySettingsEx", "Only available on Windows."));
        try
        {
            if (!devices.GetDisplays().TryGetValue(out var adapters, out var error))
                return HardwareOperationResult.Failure<IReadOnlyList<DisplayDescriptor>>(error!);

            IReadOnlyList<DisplayConnectionInfo> paths = [];
            if (connections.GetConnections().TryGetValue(out var list, out var connError)) paths = list;
            else _log.LogWarning("Display connection query failed: {Error}", connError);
            var dpi = ReadDpi();

            var result = new List<DisplayDescriptor>();
            foreach (var adapter in adapters)
            {
                var current = new WindowsDisplayModeProvider.DEVMODE { dmDeviceName = "", dmFormName = "", dmSize = (ushort)Marshal.SizeOf<WindowsDisplayModeProvider.DEVMODE>() };
                if (!NativeDisplayMethods.EnumDisplaySettingsEx(adapter.DeviceName, NativeDisplayMethods.EnumCurrentSettings, ref current, 0))
                    return HardwareOperationResult.Failure<IReadOnlyList<DisplayDescriptor>>(
                        HardwareError.FromWin32($"EnumDisplaySettingsEx({adapter.DeviceName})", Marshal.GetLastWin32Error()));

                var conn = paths.FirstOrDefault(p => string.Equals(p.GdiDeviceName, adapter.DeviceName, StringComparison.OrdinalIgnoreCase));
                var monitor = adapter.Monitors.FirstOrDefault();
                var orientation = OrientationOf(current);
                var currentMode = Normalize(current, orientation);
                RefreshRate? exact = conn is { RefreshNumerator: { } n, RefreshDenominator: { } d } ? new RefreshRate(n, d) : null;
                if (exact is { } e && !e.SameNominal(currentMode.RefreshRate) && !currentMode.RefreshRate.IsDefault) exact = null;   // path and mode disagree: trust the listed rate

                result.Add(new DisplayDescriptor
                {
                    Identity = new DisplayIdentity(adapter.DeviceName, conn?.MonitorDevicePath, HardwareIdOf(monitor?.DeviceId), conn?.FriendlyName),
                    IsPrimary = adapter.IsPrimary, IsActive = true,
                    PositionX = current.dmPositionX, PositionY = current.dmPositionY,
                    Current = currentMode, Orientation = orientation, ExactRefreshRate = exact,
                    Connection = conn?.Output ?? DisplayOutputTechnology.Unknown, AdapterDescription = adapter.AdapterDescription,
                    EffectiveDpi = dpi.TryGetValue(adapter.DeviceName, out var dpiValue) ? dpiValue : null,
                    Modes = ReadModes(adapter.DeviceName, orientation),
                });
            }
            return HardwareOperationResult.Success<IReadOnlyList<DisplayDescriptor>>(result);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException)
        {
            return HardwareOperationResult.Failure<IReadOnlyList<DisplayDescriptor>>(HardwareError.Other("DisplayDiscovery", ex.Message));
        }
    }

    private static IReadOnlyList<DisplayMode> ReadModes(string gdi, DisplayOrientation currentOrientation)
    {
        var seen = new HashSet<(int, int, uint, int, bool)>();
        var modes = new List<DisplayMode>();
        for (var i = 0; i < MaxModes; i++)
        {
            var dm = new WindowsDisplayModeProvider.DEVMODE { dmDeviceName = "", dmFormName = "", dmSize = (ushort)Marshal.SizeOf<WindowsDisplayModeProvider.DEVMODE>() };
            if (!NativeDisplayMethods.EnumDisplaySettingsEx(gdi, i, ref dm, 0)) break;
            var o = (dm.dmFields & DmDisplayOrientation) != 0 ? OrientationOf(dm) : currentOrientation;
            var mode = Normalize(dm, o);
            if (mode.BitsPerPixel != 32) continue;
            if (seen.Add((mode.Width, mode.Height, mode.RefreshRate.Numerator, mode.BitsPerPixel, mode.Interlaced))) modes.Add(mode);
        }
        return modes.OrderBy(m => m.Resolution).ThenBy(m => m.RefreshRate).ToList();
    }

    /// <summary>Converts a DEVMODE to a landscape-normalized mode (a portrait DEVMODE reports width and height swapped).</summary>
    internal static DisplayMode Normalize(WindowsDisplayModeProvider.DEVMODE dm, DisplayOrientation orientation)
    {
        var portrait = orientation is DisplayOrientation.Portrait or DisplayOrientation.PortraitFlipped;
        var w = (int)(portrait ? dm.dmPelsHeight : dm.dmPelsWidth);
        var h = (int)(portrait ? dm.dmPelsWidth : dm.dmPelsHeight);
        return new DisplayMode(w, h, RefreshRate.FromHz((int)dm.dmDisplayFrequency), (int)dm.dmBitsPerPel, (dm.dmDisplayFlags & DmInterlaced) != 0);
    }

    internal static DisplayOrientation OrientationOf(WindowsDisplayModeProvider.DEVMODE dm) =>
        (dm.dmFields & DmDisplayOrientation) == 0 ? DisplayOrientation.Unknown : OrientationFromNative(dm.dmDisplayOrientation);

    /// <summary>Maps <c>DMDO_*</c> (0, 1, 2, 3).</summary>
    internal static DisplayOrientation OrientationFromNative(uint value) => value switch
    {
        0 => DisplayOrientation.Landscape, 1 => DisplayOrientation.Portrait,
        2 => DisplayOrientation.LandscapeFlipped, 3 => DisplayOrientation.PortraitFlipped, _ => DisplayOrientation.Unknown,
    };

    /// <summary>The hardware ID from a PnP monitor device ID such as <c>MONITOR\AOC2203\{guid}\0000</c>.</summary>
    internal static string? HardwareIdOf(string? deviceId)
    {
        var parts = deviceId?.Split('\\');
        return parts is { Length: >= 2 } && parts[0].Equals("MONITOR", StringComparison.OrdinalIgnoreCase) ? parts[1] : null;
    }

    private Dictionary<string, uint> ReadDpi()
    {
        var map = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        // Ask for per-monitor DPI on this thread only, then put the previous awareness back.
        var previous = NativeDisplayMethods.SetThreadDpiAwarenessContext(NativeDisplayMethods.PerMonitorAwareV2);
        try
        {
            NativeDisplayMethods.EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
            {
                var info = new NativeDisplayMethods.MONITORINFOEX { cbSize = Marshal.SizeOf<NativeDisplayMethods.MONITORINFOEX>(), szDevice = "" };
                if (NativeDisplayMethods.GetMonitorInfo(monitor, ref info) &&
                    NativeDisplayMethods.GetDpiForMonitor(monitor, NativeDisplayMethods.MdtEffectiveDpi, out var x, out _) == 0)
                    map[info.szDevice] = x;
                return true;
            }, 0);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { _log.LogWarning(ex, "DPI query unavailable"); }
        finally { if (previous != 0) NativeDisplayMethods.SetThreadDpiAwarenessContext(previous); }
        return map;
    }
}

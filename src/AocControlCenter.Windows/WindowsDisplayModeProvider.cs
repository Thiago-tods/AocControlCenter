using System.Runtime.InteropServices;
using AocControlCenter.Core.Diagnostics;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Results;

namespace AocControlCenter.Windows;

/// <summary>
/// Reads the current resolution, refresh rate and orientation of each display with <c>EnumDisplaySettingsW</c>
/// (<c>ENUM_CURRENT_SETTINGS</c>). Read-only: no <c>ChangeDisplaySettings</c> or display-configuration call exists in this assembly.
/// </summary>
public sealed class WindowsDisplayModeProvider(IDisplayDeviceProvider displays) : IDisplayModeProvider
{
    private const int EnumCurrentSettings = -1;
    private const uint DmDisplayOrientation = 0x00000080;

    /// <summary>DEVMODEW, display-oriented union member. Total size is 220 bytes.</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public uint dmFields;
        public int dmPositionX, dmPositionY;
        public uint dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public uint dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [DllImport("user32.dll", EntryPoint = "EnumDisplaySettingsW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettings(string deviceName, int modeNum, ref DEVMODE devMode);

    /// <summary>Size of the native structure, exposed so a test can pin the layout.</summary>
    internal static int NativeStructSize => Marshal.SizeOf<DEVMODE>();

    /// <inheritdoc />
    public HardwareOperationResult<IReadOnlyList<DisplayModeInfo>> GetCurrentModes()
    {
        if (!OperatingSystem.IsWindows())
            return HardwareOperationResult.Failure<IReadOnlyList<DisplayModeInfo>>(
                HardwareError.Other("EnumDisplaySettings", "Only available on Windows."));

        if (!displays.GetDisplays().TryGetValue(out var adapters, out var error))
            return HardwareOperationResult.Failure<IReadOnlyList<DisplayModeInfo>>(error!);

        var result = new List<DisplayModeInfo>();
        foreach (var adapter in adapters)
        {
            var dm = new DEVMODE { dmDeviceName = "", dmFormName = "", dmSize = (ushort)Marshal.SizeOf<DEVMODE>() };
            if (!EnumDisplaySettings(adapter.DeviceName, EnumCurrentSettings, ref dm))
                return HardwareOperationResult.Failure<IReadOnlyList<DisplayModeInfo>>(
                    HardwareError.FromWin32($"EnumDisplaySettings({adapter.DeviceName})", Marshal.GetLastWin32Error()));

            var orientation = (dm.dmFields & DmDisplayOrientation) == 0
                ? DisplayOrientation.Unknown
                : dm.dmDisplayOrientation switch
                {
                    0 => DisplayOrientation.Landscape,
                    1 => DisplayOrientation.Portrait,
                    2 => DisplayOrientation.LandscapeFlipped,
                    3 => DisplayOrientation.PortraitFlipped,
                    _ => DisplayOrientation.Unknown,
                };

            // 0 and 1 mean "hardware default" in DEVMODE.
            var hz = dm.dmDisplayFrequency <= 1 ? 0 : (int)dm.dmDisplayFrequency;
            result.Add(new DisplayModeInfo(
                adapter.DeviceName, (int)dm.dmPelsWidth, (int)dm.dmPelsHeight, hz, orientation,
                (int)dm.dmBitsPerPel, dm.dmPositionX, dm.dmPositionY, adapter.AdapterDescription, adapter.IsPrimary));
        }
        return HardwareOperationResult.Success<IReadOnlyList<DisplayModeInfo>>(result);
    }
}

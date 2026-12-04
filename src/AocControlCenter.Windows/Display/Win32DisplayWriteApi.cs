using System.Runtime.InteropServices;
using AocControlCenter.Core.Display;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Results;

namespace AocControlCenter.Windows.Display;

/// <summary>Maps the <c>DISP_CHANGE_*</c> results of <c>ChangeDisplaySettingsEx</c>.</summary>
public static class DisplayChangeCodes
{
    /// <summary>A readable description for a return code.</summary>
    public static string Describe(int code) => code switch
    {
        0 => "DISP_CHANGE_SUCCESSFUL (0)",
        1 => "DISP_CHANGE_RESTART (1): a restart is required for this mode",
        -1 => "DISP_CHANGE_FAILED (-1): the display driver failed the requested mode",
        -2 => "DISP_CHANGE_BADMODE (-2): the graphics mode is not supported",
        -3 => "DISP_CHANGE_NOTUPDATED (-3): the settings could not be written to the registry",
        -4 => "DISP_CHANGE_BADFLAGS (-4): an invalid set of flags was passed",
        -5 => "DISP_CHANGE_BADPARAM (-5): an invalid parameter was passed",
        -6 => "DISP_CHANGE_BADDUALVIEW (-6): the settings are not valid for a DualView system",
        _ => $"Unknown display change result ({code})",
    };
}

/// <summary>
/// Changes one display with <c>ChangeDisplaySettingsEx</c> (documented). Temporary changes omit <c>CDS_UPDATEREGISTRY</c>, so a
/// restart returns to the saved setting; <see cref="TestMode"/> uses <c>CDS_TEST</c>, which changes nothing. The call always names
/// the display, so unrelated displays are never passed to Windows.
/// </summary>
public sealed class Win32DisplayWriteApi : IDisplayWriteApi
{
    private const uint CdsUpdateRegistry = 0x1, CdsTest = 0x2;
    private const uint DmPosition = 0x20, DmOrientation = 0x80, DmBits = 0x40000, DmWidth = 0x80000, DmHeight = 0x100000,
        DmDisplayFlags = 0x200000, DmFrequency = 0x400000;
    private const uint DmInterlaced = 0x2;

    /// <summary>Builds the native structure for a request: a portrait request swaps width and height, an unset position is omitted.</summary>
    internal static WindowsDisplayModeProvider.DEVMODE Build(DisplayApplyRequest r)
    {
        var portrait = r.Orientation is DisplayOrientation.Portrait or DisplayOrientation.PortraitFlipped;
        var dm = new WindowsDisplayModeProvider.DEVMODE
        {
            dmDeviceName = "", dmFormName = "", dmSize = (ushort)Marshal.SizeOf<WindowsDisplayModeProvider.DEVMODE>(),
            dmPelsWidth = (uint)(portrait ? r.Mode.Height : r.Mode.Width),
            dmPelsHeight = (uint)(portrait ? r.Mode.Width : r.Mode.Height),
            dmBitsPerPel = (uint)r.Mode.BitsPerPixel,
            dmDisplayFlags = r.Mode.Interlaced ? DmInterlaced : 0,
            dmDisplayOrientation = r.Orientation switch
            {
                DisplayOrientation.Portrait => 1u, DisplayOrientation.LandscapeFlipped => 2u, DisplayOrientation.PortraitFlipped => 3u, _ => 0u,
            },
            dmFields = DmWidth | DmHeight | DmBits | DmDisplayFlags | DmOrientation,
        };
        if (!r.Mode.RefreshRate.IsDefault)
        {
            dm.dmDisplayFrequency = (uint)r.Mode.RefreshRate.NominalHz;
            dm.dmFields |= DmFrequency;
        }
        if (r.PositionX is { } x && r.PositionY is { } y)
        {
            dm.dmPositionX = x;
            dm.dmPositionY = y;
            dm.dmFields |= DmPosition;
        }
        return dm;
    }

    private static HardwareError? Run(DisplayApplyRequest request, uint flags, string operation)
    {
        if (!OperatingSystem.IsWindows()) return HardwareError.Other(operation, "Only available on Windows.");
        try
        {
            var dm = Build(request);
            var code = NativeDisplayWriteMethods.ChangeDisplaySettingsEx(request.GdiDeviceName, ref dm, 0, flags, 0);
            return code == 0 ? null : HardwareError.Other($"{operation}({request.GdiDeviceName})", DisplayChangeCodes.Describe(code));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException)
        {
            return HardwareError.Other(operation, ex.Message);
        }
    }

    /// <inheritdoc />
    public HardwareError? TestMode(DisplayApplyRequest request) => Run(request, CdsTest, "ChangeDisplaySettingsEx[CDS_TEST]");

    /// <inheritdoc />
    public HardwareError? ApplyTemporary(DisplayApplyRequest request) => Run(request, 0, "ChangeDisplaySettingsEx");

    /// <inheritdoc />
    public HardwareError? ApplyPersistent(DisplayApplyRequest request) => Run(request, CdsUpdateRegistry, "ChangeDisplaySettingsEx[CDS_UPDATEREGISTRY]");
}

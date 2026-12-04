using AocControlCenter.Core.Results;

namespace AocControlCenter.Core.Monitors;

/// <summary>Screen orientation as reported by Windows.</summary>
public enum DisplayOrientation
{
    /// <summary>Not reported.</summary>
    Unknown,
    /// <summary>Default landscape.</summary>
    Landscape,
    /// <summary>Rotated 90 degrees.</summary>
    Portrait,
    /// <summary>Rotated 180 degrees.</summary>
    LandscapeFlipped,
    /// <summary>Rotated 270 degrees.</summary>
    PortraitFlipped,
}

/// <summary>The current display mode of one Windows display. Read-only information.</summary>
/// <param name="GdiDeviceName">Device name, for example <c>\\.\DISPLAY1</c>.</param>
/// <param name="Width">Width in pixels.</param>
/// <param name="Height">Height in pixels.</param>
/// <param name="RefreshRateHz">Refresh rate in Hz, or 0 when Windows reports "hardware default".</param>
/// <param name="Orientation">Orientation.</param>
/// <param name="BitsPerPixel">Color depth.</param>
/// <param name="PositionX">Left edge in virtual-screen coordinates.</param>
/// <param name="PositionY">Top edge in virtual-screen coordinates.</param>
/// <param name="AdapterDescription">Graphics adapter description.</param>
/// <param name="IsPrimary">True for the primary display.</param>
public sealed record DisplayModeInfo(
    string GdiDeviceName, int Width, int Height, int RefreshRateHz, DisplayOrientation Orientation,
    int BitsPerPixel, int PositionX, int PositionY, string? AdapterDescription, bool IsPrimary);

/// <summary>Reads current display modes. Never changes them.</summary>
public interface IDisplayModeProvider
{
    /// <summary>Gets the current mode of every attached display.</summary>
    HardwareOperationResult<IReadOnlyList<DisplayModeInfo>> GetCurrentModes();
}

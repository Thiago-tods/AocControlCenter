namespace AocControlCenter.Core.Monitors;

/// <summary>A rectangle in virtual-screen coordinates.</summary>
public sealed record ScreenRect(int Left, int Top, int Right, int Bottom)
{
    /// <summary>Width in pixels.</summary>
    public int Width => Right - Left;
    /// <summary>Height in pixels.</summary>
    public int Height => Bottom - Top;
}

/// <summary>How the physical monitor was matched to a Windows display-device record.</summary>
public enum AssociationMethod
{
    /// <summary>No Windows device record could be matched.</summary>
    None,
    /// <summary>One physical monitor and one device record on the display: unambiguous.</summary>
    Exact,
    /// <summary>Matched by index among several monitors on the display; may be wrong if Windows orders them differently.</summary>
    IndexBestEffort,
}

/// <summary>The Windows display (GDI) a physical monitor belongs to.</summary>
public sealed record DisplayAssociation
{
    /// <summary>GDI device name, for example <c>\\.\DISPLAY1</c>.</summary>
    public string? GdiDeviceName { get; init; }
    /// <summary>Display bounds.</summary>
    public ScreenRect? Bounds { get; init; }
    /// <summary>Work area.</summary>
    public ScreenRect? WorkArea { get; init; }
    /// <summary>True for the primary display.</summary>
    public bool? IsPrimary { get; init; }
    /// <summary>Graphics adapter description, when known.</summary>
    public string? AdapterDescription { get; init; }
    /// <summary>Zero-based index of this monitor among physical monitors of the same display.</summary>
    public int PhysicalIndexOnDisplay { get; init; }
    /// <summary>Number of physical monitors on the same display.</summary>
    public int PhysicalCountOnDisplay { get; init; }
    /// <summary>How the identity record was matched.</summary>
    public AssociationMethod Method { get; init; }
}

/// <summary>What Windows and the monitor driver say this monitor is.</summary>
public sealed record MonitorIdentity
{
    /// <summary>Description from <c>PHYSICAL_MONITOR</c>.</summary>
    public string? PhysicalDescription { get; init; }
    /// <summary>Device string from <c>EnumDisplayDevices</c> (often "Generic PnP Monitor").</summary>
    public string? DeviceString { get; init; }
    /// <summary>PnP device ID, for example <c>MONITOR\XXX1234\{...}\0001</c>.</summary>
    public string? DeviceId { get; init; }
    /// <summary>Registry key of the device.</summary>
    public string? DeviceKey { get; init; }
    /// <summary>Hardware ID segment of <see cref="DeviceId"/> (manufacturer + product code), when parseable.</summary>
    public string? HardwareId { get; init; }
}

/// <summary>A physical monitor found by discovery.</summary>
public sealed record MonitorDevice
{
    /// <summary>Zero-based discovery order across all displays.</summary>
    public required int Index { get; init; }
    /// <summary>Identity data.</summary>
    public required MonitorIdentity Identity { get; init; }
    /// <summary>Display association.</summary>
    public required DisplayAssociation Display { get; init; }
}

/// <summary>A display (GDI device) with its attached monitors, as reported by Windows.</summary>
/// <param name="DeviceName">GDI device name, for example <c>\\.\DISPLAY1</c>.</param>
/// <param name="AdapterDescription">Graphics adapter description.</param>
/// <param name="IsPrimary">True for the primary display.</param>
/// <param name="Monitors">Monitor records attached to the display.</param>
public sealed record DisplayAdapterInfo(
    string DeviceName, string AdapterDescription, bool IsPrimary, IReadOnlyList<DisplayMonitorInfo> Monitors);

/// <summary>A monitor record under a display.</summary>
/// <param name="DeviceName">Device name, for example <c>\\.\DISPLAY1\Monitor0</c>.</param>
/// <param name="DeviceString">Device string.</param>
/// <param name="DeviceId">PnP device ID.</param>
/// <param name="DeviceKey">Registry key.</param>
public sealed record DisplayMonitorInfo(string DeviceName, string DeviceString, string DeviceId, string DeviceKey);

using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Results;

namespace AocControlCenter.Hardware;

/// <summary>An <c>HMONITOR</c> found by enumeration, with its GDI info or the error getting it.</summary>
/// <param name="Handle">The HMONITOR (not owned; no release needed).</param>
/// <param name="GdiDeviceName">Device name such as <c>\\.\DISPLAY1</c>.</param>
/// <param name="Bounds">Monitor bounds.</param>
/// <param name="WorkArea">Work area.</param>
/// <param name="IsPrimary">Primary flag.</param>
/// <param name="InfoError">Set when <c>GetMonitorInfo</c> failed; the other info fields are then null.</param>
public sealed record DisplayMonitorEntry(
    nint Handle, string? GdiDeviceName, ScreenRect? Bounds, ScreenRect? WorkArea, bool? IsPrimary, HardwareError? InfoError);

/// <summary>A physical monitor handle owned by a <see cref="IPhysicalMonitorSet"/>.</summary>
/// <param name="Index">Index within its set.</param>
/// <param name="Handle">Native handle; valid only while the owning set is not disposed.</param>
/// <param name="Description">Description from <c>PHYSICAL_MONITOR</c>.</param>
public sealed record PhysicalMonitorRef(int Index, nint Handle, string Description);

/// <summary>Owns the physical monitor handles of one HMONITOR. Disposal destroys them exactly once.</summary>
public interface IPhysicalMonitorSet : IDisposable
{
    /// <summary>The monitors. Throws <see cref="ObjectDisposedException"/> after disposal.</summary>
    IReadOnlyList<PhysicalMonitorRef> Monitors { get; }

    /// <summary>The error from destroying the handles, available after disposal.</summary>
    HardwareError? DestroyError { get; }
}

/// <summary>Raw reply from a VCP read.</summary>
/// <param name="NativeType">Raw <c>MC_VCP_CODE_TYPE</c>.</param>
/// <param name="Current">Current value.</param>
/// <param name="Maximum">Maximum value.</param>
public sealed record RawVcpReply(int NativeType, uint Current, uint Maximum);

/// <summary>
/// The read-only native surface used by discovery. Exists so the service can be tested without hardware.
/// There is deliberately no write method.
/// </summary>
public interface IMonitorNativeApi
{
    /// <summary>Null when the API can be used; otherwise the reason it cannot (for example non-Windows OS).</summary>
    string? UnavailableReason { get; }

    /// <summary>Enumerates display monitors (HMONITORs).</summary>
    HardwareOperationResult<IReadOnlyList<DisplayMonitorEntry>> EnumerateDisplayMonitors();

    /// <summary>Gets the physical monitors behind an HMONITOR. The caller must dispose the set.</summary>
    HardwareOperationResult<IPhysicalMonitorSet> GetPhysicalMonitors(nint hMonitor);

    /// <summary>Fetches the raw capabilities string.</summary>
    HardwareOperationResult<string> GetCapabilitiesString(nint physicalMonitor);

    /// <summary>Reads one VCP feature.</summary>
    HardwareOperationResult<RawVcpReply> GetVcpFeature(nint physicalMonitor, byte code);
}

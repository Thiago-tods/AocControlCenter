using AocControlCenter.Core.Diagnostics;
using AocControlCenter.Core.Results;
using AocControlCenter.Core.Settings;

namespace AocControlCenter.Core.Monitors;

/// <summary>How a display is physically connected, as Windows reports it.</summary>
public enum DisplayOutputTechnology
{
    /// <summary>Windows did not say.</summary>
    Unknown,
    /// <summary>Analog VGA (HD15).</summary>
    VGA,
    /// <summary>DVI.</summary>
    DVI,
    /// <summary>HDMI.</summary>
    HDMI,
    /// <summary>DisplayPort, external or embedded.</summary>
    DisplayPort,
    /// <summary>Built-in panel or LVDS.</summary>
    Internal,
    /// <summary>Any other connector.</summary>
    Other,
}

/// <summary>Maps Windows' <c>D3DKMDT_VIDEO_OUTPUT_TECHNOLOGY</c> values.</summary>
public static class DisplayOutputTechnologies
{
    /// <summary>Converts the native value.</summary>
    public static DisplayOutputTechnology FromNative(long native) => native switch
    {
        0 => DisplayOutputTechnology.VGA,
        4 => DisplayOutputTechnology.DVI,
        5 => DisplayOutputTechnology.HDMI,
        10 or 11 => DisplayOutputTechnology.DisplayPort,
        6 or 0x80000000L or -2147483648L => DisplayOutputTechnology.Internal,
        -1 => DisplayOutputTechnology.Unknown,
        _ => DisplayOutputTechnology.Other,
    };
}

/// <summary>Connection details Windows holds for one display (read-only query).</summary>
/// <param name="GdiDeviceName">The display, for example <c>\\.\DISPLAY11</c>.</param>
/// <param name="Output">Connector type.</param>
/// <param name="FriendlyName">Name from the monitor's EDID, when present.</param>
/// <param name="MonitorDevicePath">Windows' stable device path of the monitor.</param>
/// <param name="RefreshNumerator">Exact refresh rate numerator from the display path, when reported.</param>
/// <param name="RefreshDenominator">Exact refresh rate denominator from the display path, when reported.</param>
/// <param name="Interlaced">True when the display path reports interlaced scan-out, false when progressive, null when unspecified.</param>
public sealed record DisplayConnectionInfo(
    string GdiDeviceName, DisplayOutputTechnology Output, string? FriendlyName, string? MonitorDevicePath,
    uint? RefreshNumerator = null, uint? RefreshDenominator = null, bool? Interlaced = null);

/// <summary>Reads connector information. Read-only.</summary>
public interface IDisplayConnectionProvider
{
    /// <summary>Lists the connection details of every active display.</summary>
    HardwareOperationResult<IReadOnlyList<DisplayConnectionInfo>> GetConnections();
}

/// <summary>Maps monitor-ID prefixes (the three-letter PnP manufacturer code) to names.</summary>
public static class ManufacturerNames
{
    private static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AOC"] = "AOC", ["ACR"] = "Acer", ["AUS"] = "ASUS", ["BNQ"] = "BenQ", ["DEL"] = "Dell", ["GSM"] = "LG",
        ["HWP"] = "HP", ["LEN"] = "Lenovo", ["MSI"] = "MSI", ["PHL"] = "Philips", ["SAM"] = "Samsung", ["VSC"] = "ViewSonic",
        ["GBT"] = "Gigabyte", ["IVM"] = "Iiyama", ["NEC"] = "NEC", ["SNY"] = "Sony", ["EIZ"] = "EIZO",
    };

    /// <summary>The manufacturer for a hardware ID such as <c>AOC2203</c>, or its three-letter code when unknown, or null.</summary>
    public static string? FromHardwareId(string? hardwareId)
    {
        if (hardwareId is null || hardwareId.Length < 3) return null;
        var code = hardwareId[..3];
        return Known.TryGetValue(code, out var name) ? name : code.ToUpperInvariant();
    }
}

/// <summary>The monitor identity that is remembered between runs. Contains no personal data.</summary>
/// <param name="HardwareId">PnP hardware ID, for example <c>AOC2203</c>.</param>
/// <param name="DeviceId">PnP device instance ID.</param>
/// <param name="Model">Model from the capabilities string, for example <c>22B30HM23</c>.</param>
/// <param name="GdiDeviceName">Display the monitor was on when saved (informational; it can change).</param>
/// <param name="DisplayName">Name shown to the user when the monitor is absent.</param>
public sealed record SavedMonitor(string? HardwareId, string? DeviceId, string? Model, string? GdiDeviceName, string? DisplayName);

/// <summary>Persists the selected monitor identity.</summary>
public interface ISelectedMonitorStore
{
    /// <summary>Loads the saved selection, or null when none was saved. Throws <see cref="InvalidDataException"/> when the file is corrupt.</summary>
    Task<SavedMonitor?> LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>Saves the selection (null clears it).</summary>
    Task SaveAsync(SavedMonitor? monitor, CancellationToken cancellationToken = default);
}

/// <summary>A connected physical monitor as the UI lists it.</summary>
public sealed record MonitorChoice
{
    /// <summary>Discovery order. Never used to pick a monitor.</summary>
    public required int Index { get; init; }
    /// <summary>PnP hardware ID.</summary>
    public string? HardwareId { get; init; }
    /// <summary>PnP device instance ID.</summary>
    public string? DeviceId { get; init; }
    /// <summary>Windows display name.</summary>
    public string? GdiDeviceName { get; init; }
    /// <summary>Model from the capabilities string.</summary>
    public string? Model { get; init; }
    /// <summary>Description from the monitor driver.</summary>
    public string? Description { get; init; }
    /// <summary>Manufacturer name or code.</summary>
    public string? Manufacturer { get; init; }
    /// <summary>Connector type.</summary>
    public DisplayOutputTechnology Connection { get; init; }
    /// <summary>Current width in pixels.</summary>
    public int? Width { get; init; }
    /// <summary>Current height in pixels.</summary>
    public int? Height { get; init; }
    /// <summary>Refresh rate in Hz (0 = hardware default).</summary>
    public int? RefreshRateHz { get; init; }
    /// <summary>True for the primary display.</summary>
    public bool IsPrimary { get; init; }
    /// <summary>True when the capabilities string was read, so DDC/CI is working.</summary>
    public bool DdcWorking { get; init; }
    /// <summary>Another connected monitor has the same hardware ID.</summary>
    public bool DuplicateHardwareId { get; init; }
    /// <summary>Another connected monitor has the same device instance ID too: it cannot be told apart reliably.</summary>
    public bool Indistinguishable { get; init; }

    /// <summary>Stable key: hardware ID plus device instance. Falls back to the display name when the ID is missing.</summary>
    public string Key => HardwareId is null && DeviceId is null
        ? $"gdi:{GdiDeviceName}#{Index}"
        : $"{HardwareId}|{DeviceId}";

    /// <summary>The best name to show.</summary>
    public string Name => Model ?? Description ?? HardwareId ?? "?";

    /// <summary>True when the monitor may be controlled: its identity is unique.</summary>
    public bool IsSelectable => !Indistinguishable;

    /// <summary>The identity to remember.</summary>
    public SavedMonitor ToSaved() => new(HardwareId, DeviceId, Model, GdiDeviceName, Name);

    /// <summary>The selector the writer uses. Carries every identity field so the writer can refuse ambiguity.</summary>
    public MonitorSelector ToSelector() => HardwareId is null && DeviceId is null && GdiDeviceName is null
        ? new MonitorSelector(Index: Index)
        : new MonitorSelector(HardwareId: HardwareId, GdiDeviceName: GdiDeviceName, DeviceId: DeviceId);
}

/// <summary>How the selected monitor was determined.</summary>
public enum SelectionOutcome
{
    /// <summary>No physical monitor is connected.</summary>
    NoMonitors,
    /// <summary>The remembered monitor is connected.</summary>
    Matched,
    /// <summary>Nothing was remembered and exactly one monitor is connected, so it was chosen.</summary>
    AutoSelected,
    /// <summary>The remembered monitor is not connected. No other monitor is substituted.</summary>
    NotFound,
    /// <summary>The remembered monitor's hardware ID is present but its model differs.</summary>
    ModelMismatch,
    /// <summary>More than one connected monitor matches the remembered identity.</summary>
    Ambiguous,
    /// <summary>Nothing was remembered and several monitors are connected: the user must choose.</summary>
    SelectionRequired,
}

/// <summary>Result of resolving the selection.</summary>
/// <param name="Outcome">What happened.</param>
/// <param name="Choice">The monitor to control, only for <see cref="SelectionOutcome.Matched"/> and <see cref="SelectionOutcome.AutoSelected"/>.</param>
public sealed record SelectionResult(SelectionOutcome Outcome, MonitorChoice? Choice)
{
    /// <summary>True when a monitor is selected and can be controlled.</summary>
    public bool HasMonitor => Choice is not null;
}

/// <summary>Builds the monitor list and resolves which monitor to control. Never picks "the first one".</summary>
public static class MonitorMatcher
{
    /// <summary>Lists the monitors found by discovery with their display, connector and resolution.</summary>
    public static IReadOnlyList<MonitorChoice> BuildChoices(
        DiscoveryReport report, IReadOnlyList<DisplayModeInfo> modes, IReadOnlyList<DisplayConnectionInfo> connections)
    {
        var raw = report.Monitors.Select(m =>
        {
            var gdi = m.Device.Display.GdiDeviceName;
            var mode = modes.FirstOrDefault(x => string.Equals(x.GdiDeviceName, gdi, StringComparison.OrdinalIgnoreCase));
            var conn = connections.FirstOrDefault(x => string.Equals(x.GdiDeviceName, gdi, StringComparison.OrdinalIgnoreCase));
            var hardwareId = m.Device.Identity.HardwareId;
            return new MonitorChoice
            {
                Index = m.Device.Index, HardwareId = hardwareId, DeviceId = m.Device.Identity.DeviceId, GdiDeviceName = gdi,
                Model = m.CapabilitiesQuery.Capabilities?.Model, Description = m.Device.Identity.PhysicalDescription,
                Manufacturer = ManufacturerNames.FromHardwareId(hardwareId),
                Connection = conn?.Output ?? DisplayOutputTechnology.Unknown,
                Width = mode?.Width, Height = mode?.Height, RefreshRateHz = mode?.RefreshRateHz, IsPrimary = mode?.IsPrimary ?? m.Device.Display.IsPrimary ?? false,
                DdcWorking = m.CapabilitiesQuery.Status == StepStatus.Succeeded,
            };
        }).ToList();

        return raw.Select(c => c with
        {
            DuplicateHardwareId = c.HardwareId is not null && raw.Count(o => Same(o.HardwareId, c.HardwareId)) > 1,
            Indistinguishable = raw.Count(o => o.Key == c.Key) > 1,
        }).ToList();
    }

    /// <summary>
    /// Decides which monitor to control. A remembered monitor must match by device instance (when remembered) and
    /// hardware ID, and by model when both models are known; a missing monitor is never replaced by another one.
    /// With nothing remembered, only a lone monitor is chosen; with several the user must choose.
    /// </summary>
    public static SelectionResult Resolve(IReadOnlyList<MonitorChoice> choices, SavedMonitor? saved)
    {
        if (choices.Count == 0) return new(SelectionOutcome.NoMonitors, null);

        if (saved is null || (saved.HardwareId is null && saved.DeviceId is null))
        {
            return choices.Count == 1 && choices[0].IsSelectable
                ? new(SelectionOutcome.AutoSelected, choices[0])
                : new(SelectionOutcome.SelectionRequired, null);
        }

        var candidates = choices.Where(c => IdentityMatches(c, saved)).ToList();
        if (candidates.Count == 0) return new(SelectionOutcome.NotFound, null);

        if (candidates.Count > 1)
        {
            // Same device instance on several displays: the display name is the only remaining tie-breaker.
            var byDisplay = candidates.Where(c => Same(c.GdiDeviceName, saved.GdiDeviceName)).ToList();
            if (byDisplay.Count != 1) return new(SelectionOutcome.Ambiguous, null);
            candidates = byDisplay;
        }

        var match = candidates[0];
        if (!match.IsSelectable) return new(SelectionOutcome.Ambiguous, null);
        if (saved.Model is not null && match.Model is not null && !Same(saved.Model, match.Model))
            return new(SelectionOutcome.ModelMismatch, null);
        return new(SelectionOutcome.Matched, match);
    }

    private static bool IdentityMatches(MonitorChoice c, SavedMonitor saved) =>
        saved.DeviceId is not null
            ? Same(c.DeviceId, saved.DeviceId) && (saved.HardwareId is null || Same(c.HardwareId, saved.HardwareId))
            : Same(c.HardwareId, saved.HardwareId);

    private static bool Same(string? a, string? b) => a is not null && b is not null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

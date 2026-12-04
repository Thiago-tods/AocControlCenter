using AocControlCenter.Core.Results;

namespace AocControlCenter.Core.Settings;

/// <summary>
/// The only features that can be written. A closed enum on purpose: callers cannot send arbitrary VCP codes.
/// </summary>
public enum WritableFeature
{
    /// <summary>VCP 0x10.</summary>
    Brightness,
    /// <summary>VCP 0x12.</summary>
    Contrast,
    /// <summary>VCP 0x16 (video gain, red).</summary>
    RedGain,
    /// <summary>VCP 0x18 (video gain, green).</summary>
    GreenGain,
    /// <summary>VCP 0x1A (video gain, blue).</summary>
    BlueGain,
    /// <summary>VCP 0x14 (select color preset). Discrete: only values the monitor lists can be written.</summary>
    ColorPreset,
    /// <summary>VCP 0x60 (input source). Discrete, and only written after explicit user confirmation.</summary>
    InputSource,
}

/// <summary>Maps <see cref="WritableFeature"/> to its VCP code.</summary>
public static class WritableFeatures
{
    /// <summary>All writable features.</summary>
    public static IReadOnlyList<WritableFeature> All { get; } =
    [
        WritableFeature.Brightness, WritableFeature.Contrast, WritableFeature.RedGain, WritableFeature.GreenGain,
        WritableFeature.BlueGain, WritableFeature.ColorPreset, WritableFeature.InputSource,
    ];

    /// <summary>
    /// Order in which a snapshot is restored: the preset first (a preset change can move the gains), then the gains,
    /// then brightness and contrast. The input source is never restored automatically.
    /// </summary>
    public static IReadOnlyList<WritableFeature> RestoreOrder { get; } =
    [
        WritableFeature.ColorPreset, WritableFeature.RedGain, WritableFeature.GreenGain, WritableFeature.BlueGain,
        WritableFeature.Brightness, WritableFeature.Contrast,
    ];

    /// <summary>True for features whose value is one of a listed set rather than a range.</summary>
    public static bool IsDiscrete(WritableFeature feature) => feature is WritableFeature.ColorPreset or WritableFeature.InputSource;

    /// <summary>The VCP code for a feature.</summary>
    public static byte GetCode(WritableFeature feature) => feature switch
    {
        WritableFeature.Brightness => 0x10,
        WritableFeature.Contrast => 0x12,
        WritableFeature.RedGain => 0x16,
        WritableFeature.GreenGain => 0x18,
        WritableFeature.BlueGain => 0x1A,
        WritableFeature.ColorPreset => 0x14,
        WritableFeature.InputSource => 0x60,
        _ => throw new ArgumentOutOfRangeException(nameof(feature), feature, "Feature is not writable."),
    };
}

/// <summary>
/// Picks one physical monitor by its discovery attributes. At least one field must be set; every set field must match,
/// and exactly one monitor must match.
/// </summary>
/// <param name="Index">Discovery order index, as in the diagnostic report.</param>
/// <param name="HardwareId">PnP hardware ID, for example <c>AOC2203</c>.</param>
/// <param name="GdiDeviceName">Display device name, for example <c>\\.\DISPLAY1</c>.</param>
/// <param name="DeviceId">PnP device instance ID. Tells apart two monitors of the same model.</param>
public sealed record MonitorSelector(int? Index = null, string? HardwareId = null, string? GdiDeviceName = null, string? DeviceId = null)
{
    /// <summary>True when at least one field is set.</summary>
    public bool IsSpecified => Index is not null || HardwareId is not null || GdiDeviceName is not null || DeviceId is not null;
}

/// <summary>Per-request options.</summary>
/// <param name="DryRun">Validate and report what would be written, without writing.</param>
/// <param name="TakeSnapshot">Save a snapshot of current values before writing. Only disable when restoring one.</param>
/// <param name="ConfirmInputSwitch">
/// Must be true to switch the input source. It is set only by code that acts on an explicit user confirmation;
/// without it an input write is rejected (a dry run still works).
/// </param>
/// <param name="ConfirmPresetChange">
/// Must be true to change the color preset (VCP 0x14), for the same reason: it is set only by code that acts on an
/// explicit user confirmation. Restoring a snapshot is itself an explicit user action and sets it.
/// </param>
public sealed record WriteRequestOptions(bool DryRun = false, bool TakeSnapshot = true, bool ConfirmInputSwitch = false, bool ConfirmPresetChange = false);

/// <summary>Why a native write failed, when it did.</summary>
public enum WriteFailureKind
{
    /// <summary>No failure.</summary>
    None,
    /// <summary>Any other native failure.</summary>
    Other,
    /// <summary>The DDC/CI bus exchange failed (I2C transmit/receive error): the monitor refused or did not take the command.</summary>
    DeviceBus,
}

/// <summary>Settings of the write layer.</summary>
public sealed record WriteOptions
{
    /// <summary>Wait after a write before reading back (monitors apply changes asynchronously).</summary>
    public TimeSpan VerifyDelay { get; init; } = TimeSpan.FromMilliseconds(300);

    /// <summary>Wait after an input switch before reading back; the monitor may be re-syncing its signal.</summary>
    public TimeSpan InputVerifyDelay { get; init; } = TimeSpan.FromSeconds(2);
}

/// <summary>Outcome of a write request.</summary>
public enum FeatureWriteStatus
{
    /// <summary>A precondition failed; nothing was written. See <see cref="FeatureWriteResult.Rejection"/>.</summary>
    Rejected,
    /// <summary>Dry run: all checks passed and nothing was written.</summary>
    DryRun,
    /// <summary>The monitor already had the requested value; nothing was written.</summary>
    NoChange,
    /// <summary>The write succeeded and a read-back returned the requested value.</summary>
    Applied,
    /// <summary>The write call succeeded but the read-back failed or returned a different value.</summary>
    AppliedUnverified,
    /// <summary>The native write call failed.</summary>
    WriteFailed,
}

/// <summary>Why a request was rejected before writing.</summary>
public enum WriteRejection
{
    /// <summary>Not rejected.</summary>
    None,
    /// <summary>Hardware access is unavailable.</summary>
    HardwareUnavailable,
    /// <summary>The selector was empty.</summary>
    SelectorMissing,
    /// <summary>No monitor matched.</summary>
    MonitorNotFound,
    /// <summary>More than one monitor matched.</summary>
    AmbiguousMonitor,
    /// <summary>The capabilities string could not be obtained.</summary>
    CapabilitiesUnavailable,
    /// <summary>The capabilities string does not list the feature.</summary>
    FeatureNotSupported,
    /// <summary>The capabilities string lists discrete values for a feature expected to be a range.</summary>
    FeatureShapeUnexpected,
    /// <summary>The current value could not be read or was inconsistent.</summary>
    CurrentValueUnreadable,
    /// <summary>The requested value exceeds the monitor's maximum.</summary>
    ValueOutOfRange,
    /// <summary>The snapshot could not be saved, so no write was attempted.</summary>
    SnapshotFailed,
    /// <summary>The value is not one the monitor lists for this feature.</summary>
    ValueNotAllowed,
    /// <summary>An input switch was requested without explicit user confirmation.</summary>
    ConfirmationRequired,
}

/// <summary>Result of one write request.</summary>
public sealed record FeatureWriteResult
{
    /// <summary>Feature requested.</summary>
    public required WritableFeature Feature { get; init; }
    /// <summary>VCP code.</summary>
    public required byte Code { get; init; }
    /// <summary>Requested value.</summary>
    public required uint Requested { get; init; }
    /// <summary>Outcome.</summary>
    public required FeatureWriteStatus Status { get; init; }
    /// <summary>Reason when rejected.</summary>
    public WriteRejection Rejection { get; init; }
    /// <summary>Human readable explanation.</summary>
    public required string Message { get; init; }
    /// <summary>Value before the write, if it was read.</summary>
    public uint? Previous { get; init; }
    /// <summary>Maximum, if it was read.</summary>
    public uint? Maximum { get; init; }
    /// <summary>Value read back after the write.</summary>
    public uint? ReadBack { get; init; }
    /// <summary>For a failed write: what the monitor reported when read again afterwards (null when it could not be read). Never a claim of success.</summary>
    public uint? ValueAfterFailure { get; init; }
    /// <summary>For a failed write: the kind of failure.</summary>
    public WriteFailureKind FailureKind { get; init; }
    /// <summary>Native error, if any.</summary>
    public HardwareError? Error { get; init; }
    /// <summary>Where the pre-write snapshot was stored.</summary>
    public string? SnapshotLocation { get; init; }
    /// <summary>The monitor written to.</summary>
    public string? MonitorHardwareId { get; init; }
    /// <summary>Time of the request (UTC).</summary>
    public DateTimeOffset TimestampUtc { get; init; }
}

/// <summary>One saved value.</summary>
/// <param name="Feature">Feature.</param>
/// <param name="Code">VCP code.</param>
/// <param name="Current">Value at snapshot time.</param>
/// <param name="Maximum">Maximum at snapshot time.</param>
public sealed record SnapshotValue(WritableFeature Feature, byte Code, uint Current, uint Maximum);

/// <summary>Values of the writable features of one monitor, taken before a change.</summary>
public sealed record MonitorSnapshot
{
    /// <summary>Unique ID.</summary>
    public required Guid Id { get; init; }
    /// <summary>When taken (UTC).</summary>
    public required DateTimeOffset TakenAtUtc { get; init; }
    /// <summary>Hardware ID of the monitor.</summary>
    public string? HardwareId { get; init; }
    /// <summary>PnP device instance ID of the monitor (tells apart two monitors of one model).</summary>
    public string? DeviceId { get; init; }
    /// <summary>Display device name.</summary>
    public string? GdiDeviceName { get; init; }
    /// <summary>Monitor description.</summary>
    public string? Description { get; init; }
    /// <summary>Saved values.</summary>
    public required IReadOnlyList<SnapshotValue> Values { get; init; }
}

/// <summary>Persists snapshots.</summary>
public interface ISnapshotStore
{
    /// <summary>Saves a snapshot and returns where it was stored. Must throw or fail visibly on error.</summary>
    Task<string> SaveAsync(MonitorSnapshot snapshot, CancellationToken cancellationToken = default);

    /// <summary>Loads a snapshot from a location returned by <see cref="SaveAsync"/>.</summary>
    Task<MonitorSnapshot> LoadAsync(string location, CancellationToken cancellationToken = default);
}

/// <summary>Writes the <see cref="WritableFeature"/> set, with checks, a snapshot and read-back verification.</summary>
public interface IMonitorSettingsWriter
{
    /// <summary>Sets a feature on one monitor.</summary>
    Task<FeatureWriteResult> SetFeatureAsync(
        MonitorSelector monitor, WritableFeature feature, uint value,
        WriteRequestOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>Restores the values in a snapshot. Returns one result per value.</summary>
    Task<IReadOnlyList<FeatureWriteResult>> RestoreAsync(MonitorSnapshot snapshot, CancellationToken cancellationToken = default);
}

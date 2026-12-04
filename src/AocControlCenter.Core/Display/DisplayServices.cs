using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Results;

namespace AocControlCenter.Core.Display;

/// <summary>Reads display state. Never changes anything.</summary>
public interface IDisplayApi
{
    /// <summary>Lists every display with its current mode, supported modes, connector and scaling.</summary>
    HardwareOperationResult<IReadOnlyList<DisplayDescriptor>> GetDisplays();
}

/// <summary>One display-mode change as handed to the native layer.</summary>
/// <param name="GdiDeviceName">The display to change.</param>
/// <param name="Mode">Mode (landscape-normalized).</param>
/// <param name="Orientation">Orientation.</param>
/// <param name="PositionX">Left edge to keep, or null to leave the position alone.</param>
/// <param name="PositionY">Top edge to keep, or null.</param>
public sealed record DisplayApplyRequest(string GdiDeviceName, DisplayMode Mode, DisplayOrientation Orientation, int? PositionX = null, int? PositionY = null);

/// <summary>
/// The only way to change a display. Only <c>DisplayConfigurationService</c> and <c>DisplayRecoveryService</c> may hold it
/// (a test enforces that). Every method acts on exactly the display it is given.
/// </summary>
public interface IDisplayWriteApi
{
    /// <summary>Asks Windows whether it would accept the mode (<c>CDS_TEST</c>). Changes nothing.</summary>
    HardwareError? TestMode(DisplayApplyRequest request);

    /// <summary>Applies the mode for the running session only (not written to the registry), so a reboot returns to the saved setting.</summary>
    HardwareError? ApplyTemporary(DisplayApplyRequest request);

    /// <summary>Applies the mode and saves it as the display's setting.</summary>
    HardwareError? ApplyPersistent(DisplayApplyRequest request);
}

/// <summary>What was in flight when the app stopped, so the next start can offer manual recovery.</summary>
/// <param name="SnapshotLocation">The original configuration's file.</param>
/// <param name="Description">What was being changed.</param>
/// <param name="StartedAtUtc">When the change was applied.</param>
public sealed record PendingChangeMarker(string SnapshotLocation, string Description, DateTimeOffset StartedAtUtc);

/// <summary>Persists recovery snapshots. Each snapshot is its own file and is never overwritten.</summary>
public interface IDisplaySnapshotStore
{
    /// <summary>Saves a snapshot and returns its location. Throws when it cannot be written.</summary>
    Task<string> SaveAsync(DisplayConfigurationSnapshot snapshot, CancellationToken cancellationToken = default);

    /// <summary>Loads a snapshot.</summary>
    Task<DisplayConfigurationSnapshot> LoadAsync(string location, CancellationToken cancellationToken = default);

    /// <summary>Records that a change is awaiting confirmation.</summary>
    Task SetPendingAsync(PendingChangeMarker marker, CancellationToken cancellationToken = default);

    /// <summary>Returns the marker left by a change that was never confirmed or reverted, or null.</summary>
    Task<PendingChangeMarker?> GetPendingAsync(CancellationToken cancellationToken = default);

    /// <summary>Removes the marker (the snapshot file is kept).</summary>
    Task ClearPendingAsync(CancellationToken cancellationToken = default);
}

/// <summary>Time source for the confirmation countdown, replaceable in tests.</summary>
public interface ICountdownClock
{
    /// <summary>Completes after <paramref name="delay"/>, or throws when cancelled.</summary>
    Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken);
}

/// <summary>A change that is applied and waiting for the user.</summary>
/// <param name="Request">What was requested.</param>
/// <param name="Before">The configuration before the change.</param>
/// <param name="After">The verified configuration after it.</param>
/// <param name="Remaining">Time left to confirm.</param>
/// <param name="Total">The confirmation window.</param>
/// <param name="SnapshotLocation">The recovery snapshot.</param>
public sealed record PendingDisplayChange(
    DisplayModeRequest Request, DisplayConfigurationSnapshot Before, DisplayConfigurationSnapshot After, TimeSpan Remaining, TimeSpan Total, string SnapshotLocation);

/// <summary>Windows display management: discovery, validation, and transactional changes with confirmation and rollback.</summary>
public interface IDisplayConfigurationService
{
    /// <summary>Raised when the pending change or its countdown changes.</summary>
    event EventHandler? PendingChanged;

    /// <summary>The change waiting for confirmation, or null.</summary>
    PendingDisplayChange? Pending { get; }

    /// <summary>Seconds the user has to keep a change before it is reverted.</summary>
    TimeSpan ConfirmationTimeout { get; set; }

    /// <summary>The outcome of the last change that ended without a caller waiting for it (timeout rollback, disconnection), or null.</summary>
    DisplayChangeResult? LastBackgroundResult { get; }

    /// <summary>Reads every display (read-only).</summary>
    Task<HardwareOperationResult<IReadOnlyList<DisplayDescriptor>>> DiscoverAsync(CancellationToken cancellationToken = default);

    /// <summary>Checks a request against the displays Windows reports now, without changing anything.</summary>
    DisplayModeValidationResult Validate(DisplayModeRequest request, IReadOnlyList<DisplayDescriptor> displays);

    /// <summary>Applies a request transactionally. Returns <see cref="DisplayChangeStatus.PendingConfirmation"/> only after the new configuration was read back and matched.</summary>
    Task<DisplayChangeResult> ApplyAsync(DisplayModeRequest request, CancellationToken cancellationToken = default);

    /// <summary>Keeps the pending change.</summary>
    Task<DisplayChangeResult> KeepAsync(CancellationToken cancellationToken = default);

    /// <summary>Reverts the pending change to the original configuration.</summary>
    Task<DisplayChangeResult> RevertAsync(CancellationToken cancellationToken = default);

    /// <summary>Returns the marker of a change that was never confirmed or reverted (the app stopped during the countdown), or null. Nothing is applied.</summary>
    Task<PendingChangeMarker?> GetInterruptedChangeAsync(CancellationToken cancellationToken = default);

    /// <summary>Restores the configuration of an interrupted change. Runs only when the user asks for it.</summary>
    Task<DisplayChangeResult> RestoreInterruptedChangeAsync(CancellationToken cancellationToken = default);
}

/// <summary>A resolved gaming target: the highest progressive rate Windows lists at the wanted resolution.</summary>
/// <param name="Request">The mode to request.</param>
/// <param name="Resolution">Resolution.</param>
/// <param name="Rate">The highest exact rate listed.</param>
/// <param name="AllRates">Every rate listed at that resolution, ascending.</param>
public sealed record GamingModeCandidate(DisplayModeRequest Request, DisplayResolution Resolution, RefreshRate Rate, IReadOnlyList<RefreshRate> AllRates);

/// <summary>Prepares (never applies) the CS2 configuration: 1280 × 960 at the highest rate Windows verifiably lists for the display.</summary>
public static class GamingModePlanner
{
    /// <summary>The CS2 resolution.</summary>
    public static readonly DisplayResolution Cs2Resolution = new(1280, 960);

    /// <summary>
    /// Finds the candidate from the display's own mode list; nothing is assumed (no 120 Hz or 144 Hz constant).
    /// Returns null when the display lists no progressive 32-bit mode at that resolution.
    /// </summary>
    public static GamingModeCandidate? Plan(DisplayDescriptor display, DisplayResolution? resolution = null)
    {
        var wanted = resolution ?? Cs2Resolution;
        var modes = display.Modes.Where(m => m.Resolution == wanted && !m.Interlaced && m.BitsPerPixel == 32 && !m.RefreshRate.IsDefault)
            .OrderBy(m => m.RefreshRate).ToList();
        if (modes.Count == 0) return null;
        var best = modes[^1];
        return new GamingModeCandidate(new DisplayModeRequest(display.Identity, best, display.Orientation), wanted, best.RefreshRate,
            modes.Select(m => m.RefreshRate).Distinct().ToList());
    }
}

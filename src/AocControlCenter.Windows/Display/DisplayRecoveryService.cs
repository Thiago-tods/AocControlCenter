using AocControlCenter.Core.Display;
using AocControlCenter.Core.Results;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AocControlCenter.Windows.Display;

/// <summary>Outcome of restoring a snapshot.</summary>
/// <param name="Succeeded">True when every display that is still connected matches the snapshot again.</param>
/// <param name="After">The configuration read back after the restore, when it could be read.</param>
/// <param name="Error">The first failure, when it did not succeed.</param>
/// <param name="Restored">How many displays had to be changed.</param>
public sealed record DisplayRestoreOutcome(bool Succeeded, DisplayConfigurationSnapshot? After, HardwareError? Error, int Restored);

/// <summary>
/// Saves recovery snapshots and restores them. A restore touches only the displays whose mode or orientation differs from
/// the snapshot, so unrelated displays are never changed, and a display that is no longer connected is skipped.
/// </summary>
public sealed class DisplayRecoveryService(
    IDisplayApi read, IDisplayWriteApi write, IDisplaySnapshotStore store, ILogger<DisplayRecoveryService>? log = null, TimeProvider? time = null)
{
    private readonly ILogger _log = (ILogger?)log ?? NullLogger.Instance;
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Takes a snapshot of the whole configuration and persists it as a new file. Throws when it cannot be saved.</summary>
    public async Task<(DisplayConfigurationSnapshot Snapshot, string Location)> CaptureAsync(
        IReadOnlyList<DisplayDescriptor> displays, string reason, CancellationToken cancellationToken = default)
    {
        var snapshot = DisplayConfigurationSnapshot.From(displays, reason, _time.GetUtcNow());
        var location = await store.SaveAsync(snapshot, cancellationToken).ConfigureAwait(false);
        // Read it back: a snapshot that cannot be loaded is not a recovery point.
        var reloaded = await store.LoadAsync(location, cancellationToken).ConfigureAwait(false);
        if (reloaded.Id != snapshot.Id || reloaded.Displays.Count != snapshot.Displays.Count)
            throw new InvalidDataException("The recovery snapshot did not read back correctly.");
        _log.LogInformation("Display recovery snapshot {Id} saved to {Location} ({Count} displays)", snapshot.Id, location, snapshot.Displays.Count);
        return (snapshot, location);
    }

    /// <summary>Restores <paramref name="snapshot"/> and verifies the result by reading the displays again.</summary>
    public Task<DisplayRestoreOutcome> RestoreAsync(DisplayConfigurationSnapshot snapshot, CancellationToken cancellationToken = default) =>
        Task.Run(() => Restore(snapshot), cancellationToken);

    /// <summary>Synchronous restore (also used when the application is shutting down).</summary>
    public DisplayRestoreOutcome Restore(DisplayConfigurationSnapshot snapshot)
    {
        if (!read.GetDisplays().TryGetValue(out var now, out var readError))
            return new DisplayRestoreOutcome(false, null, readError, 0);

        HardwareError? firstError = null;
        var changed = 0;
        foreach (var entry in snapshot.Displays)
        {
            var current = now.FirstOrDefault(d => d.IsActive && d.Identity.Matches(entry.Identity));
            if (current is null)
            {
                _log.LogWarning("Restore: {Display} is not connected; skipped", entry.Identity.GdiDeviceName);
                continue;
            }
            if (Same(current, entry)) continue;        // never touch a display that is already right

            _log.LogWarning("Restoring {Display} to {Width}x{Height} {Rate} {Orientation}", current.Identity.GdiDeviceName,
                entry.Mode.Width, entry.Mode.Height, entry.Mode.RefreshRate, entry.Orientation);
            var error = write.ApplyTemporary(new DisplayApplyRequest(current.Identity.GdiDeviceName, entry.Mode, entry.Orientation, entry.PositionX, entry.PositionY));
            changed++;
            if (error is not null)
            {
                _log.LogError("Restoring {Display} failed: {Error}", current.Identity.GdiDeviceName, error);
                firstError ??= error;
            }
        }

        if (!read.GetDisplays().TryGetValue(out var after, out var verifyError))
            return new DisplayRestoreOutcome(false, null, firstError ?? verifyError, changed);
        var afterSnapshot = DisplayConfigurationSnapshot.From(after, "after restore", _time.GetUtcNow());
        foreach (var entry in snapshot.Displays)
        {
            var current = after.FirstOrDefault(d => d.IsActive && d.Identity.Matches(entry.Identity));
            if (current is not null && !Same(current, entry))
                firstError ??= HardwareError.Other("VerifyRestore", $"{current.Identity.GdiDeviceName} is still {current.EffectiveResolution} {current.CurrentRefreshRate}, not the saved configuration.");
        }
        return new DisplayRestoreOutcome(firstError is null, afterSnapshot, firstError, changed);
    }

    /// <summary>True when the display is in the snapshot's mode and orientation. Positions may legitimately shift when another display changes size, so they are not compared.</summary>
    internal static bool Same(DisplayDescriptor d, DisplaySnapshotEntry e) =>
        d.Current.SameAs(e.Mode) && d.Orientation == e.Orientation;
}

using AocControlCenter.Core.Display;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Results;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AocControlCenter.Windows.Display;

/// <summary>Real-time countdown clock.</summary>
public sealed class SystemCountdownClock : ICountdownClock
{
    /// <inheritdoc />
    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) => Task.Delay(delay, cancellationToken);
}

/// <summary>
/// Transactional display changes: validate, snapshot, apply, verify, confirm-or-revert. Nothing is applied at construction or
/// during discovery; a change only ever starts from <see cref="ApplyAsync"/>.
/// </summary>
public sealed class DisplayConfigurationService : IDisplayConfigurationService, IDisposable
{
    private readonly IDisplayApi _read;
    private readonly IDisplayWriteApi _write;
    private readonly IDisplaySnapshotStore _store;
    private readonly DisplayRecoveryService _recovery;
    private readonly ICountdownClock _clock;
    private readonly ILogger _log;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CancellationTokenSource? _countdown;
    private PendingDisplayChange? _pending;
    private bool _disposed;

    /// <summary>Creates the service.</summary>
    public DisplayConfigurationService(
        IDisplayApi read, IDisplayWriteApi write, IDisplaySnapshotStore store, ICountdownClock? clock = null,
        ILogger<DisplayConfigurationService>? log = null, TimeProvider? time = null, ILogger<DisplayRecoveryService>? recoveryLog = null)
    {
        _read = read;
        _write = write;
        _store = store;
        _clock = clock ?? new SystemCountdownClock();
        _log = (ILogger?)log ?? NullLogger.Instance;
        _time = time ?? TimeProvider.System;
        _recovery = new DisplayRecoveryService(read, write, store, recoveryLog, _time);
    }

    /// <inheritdoc />
    public event EventHandler? PendingChanged;

    /// <inheritdoc />
    public PendingDisplayChange? Pending => Volatile.Read(ref _pending);

    /// <summary>The result of the last change that ended without a caller waiting for it (timeout, disconnection).</summary>
    public DisplayChangeResult? LastBackgroundResult { get; private set; }

    /// <inheritdoc />
    public TimeSpan ConfirmationTimeout { get; set; } = TimeSpan.FromSeconds(15);

    /// <inheritdoc />
    public Task<HardwareOperationResult<IReadOnlyList<DisplayDescriptor>>> DiscoverAsync(CancellationToken cancellationToken = default) =>
        Task.Run(_read.GetDisplays, cancellationToken);

    // ---- validation ---------------------------------------------------------------------------------------------

    /// <inheritdoc />
    public DisplayModeValidationResult Validate(DisplayModeRequest request, IReadOnlyList<DisplayDescriptor> displays)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Mode.Width <= 0 || request.Mode.Height <= 0 || request.Orientation == DisplayOrientation.Unknown)
            return new(DisplayValidationOutcome.InvalidRequest, "The request has no valid size or orientation.");

        var display = displays.FirstOrDefault(d => d.Identity.Matches(request.Target));
        if (display is null)
            return new(DisplayValidationOutcome.DisplayNotFound, $"{request.Target.GdiDeviceName} is not connected.");
        if (!display.IsActive)
            return new(DisplayValidationOutcome.DisplayInactive, $"{display.Identity.GdiDeviceName} is not attached to the desktop.", display);

        // Never assume a resolution the GPU can do is supported by this display: only this display's own list counts.
        var sameSize = display.Modes.Where(m => m.Resolution == request.Mode.Resolution).ToList();
        if (sameSize.Count == 0)
            return new(DisplayValidationOutcome.UnsupportedResolution, $"{display.Identity.GdiDeviceName} does not list {request.Mode.Resolution}.", display);
        var sameRate = sameSize.Where(m => m.RefreshRate.Equals(request.Mode.RefreshRate)).ToList();
        if (sameRate.Count == 0)
            return new(DisplayValidationOutcome.UnsupportedRefreshRate,
                $"{display.Identity.GdiDeviceName} does not list {request.Mode.Resolution} at {request.Mode.RefreshRate}.", display);
        if (!sameRate.Any(m => m.Interlaced == request.Mode.Interlaced && m.BitsPerPixel == request.Mode.BitsPerPixel))
            return new(DisplayValidationOutcome.UnsupportedMode,
                $"{display.Identity.GdiDeviceName} lists {request.Mode.Resolution} at {request.Mode.RefreshRate} but not as {(request.Mode.Interlaced ? "interlaced" : "progressive")} {request.Mode.BitsPerPixel}-bit.", display);

        if (display.Current.SameAs(request.Mode) && display.Orientation == request.Orientation)
            return new(DisplayValidationOutcome.NoChange, "The display is already in this mode.", display);
        return new(DisplayValidationOutcome.Valid, "The mode is listed for this display.", display);
    }

    private static DisplayApplyRequest ToApply(DisplayModeRequest r, DisplayDescriptor? keepPosition = null) =>
        new(keepPosition?.Identity.GdiDeviceName ?? r.Target.GdiDeviceName, r.Mode, r.Orientation);

    // ---- apply --------------------------------------------------------------------------------------------------

    /// <inheritdoc />
    public async Task<DisplayChangeResult> ApplyAsync(DisplayModeRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_disposed) throw new ObjectDisposedException(nameof(DisplayConfigurationService));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Pending is not null)
                return new() { Status = DisplayChangeStatus.Rejected, Message = "Another display change is waiting for confirmation." };
            return await ApplyLockedAsync(request, cancellationToken).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private async Task<DisplayChangeResult> ApplyLockedAsync(DisplayModeRequest request, CancellationToken ct)
    {
        try
        {
            // 1. Read the complete current configuration.
            var read = await Task.Run(_read.GetDisplays, ct).ConfigureAwait(false);
            if (!read.TryGetValue(out var before, out var readError))
                return new() { Status = DisplayChangeStatus.NativeFailure, Message = "The displays could not be read; nothing was changed.", Error = readError };

            // 3. Validate. 4. Confirm the display still exists (part of validation).
            var validation = Validate(request, before);
            if (validation.Outcome == DisplayValidationOutcome.NoChange)
                return new() { Status = DisplayChangeStatus.NoChange, Message = validation.Message, Validation = validation };
            if (!validation.IsValid)
                return new() { Status = DisplayChangeStatus.Rejected, Message = validation.Message, Validation = validation };
            var target = validation.Display!;

            // Ask Windows itself (CDS_TEST changes nothing).
            var testError = _write.TestMode(ToApply(request, target));
            if (testError is not null)
            {
                var rejected = new DisplayModeValidationResult(DisplayValidationOutcome.RejectedByWindows, $"Windows rejected the mode: {testError.Message}", target, testError);
                return new() { Status = DisplayChangeStatus.Rejected, Message = rejected.Message, Validation = rejected, Error = testError };
            }

            // 2. Persist a recovery snapshot BEFORE anything changes. If that fails, nothing is changed.
            DisplayConfigurationSnapshot snapshot;
            string location;
            try
            {
                (snapshot, location) = await _recovery.CaptureAsync(before, $"before {Describe(request)}", ct).ConfigureAwait(false);
                await _store.SetPendingAsync(new PendingChangeMarker(location, Describe(request), _time.GetUtcNow()), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogError(ex, "Recovery snapshot could not be saved; display change aborted");
                return new() { Status = DisplayChangeStatus.Rejected, Message = $"The recovery snapshot could not be saved ({ex.Message}); nothing was changed.", Error = HardwareError.Other("Snapshot", ex.Message) };
            }

            // The display could have been unplugged while the snapshot was written.
            ct.ThrowIfCancellationRequested();
            var recheck = await Task.Run(_read.GetDisplays, ct).ConfigureAwait(false);
            if (!recheck.TryGetValue(out var latest, out _) || !latest.Any(d => d.IsActive && d.Identity.Matches(request.Target)))
            {
                await _store.ClearPendingAsync(CancellationToken.None).ConfigureAwait(false);
                return new() { Status = DisplayChangeStatus.DisplayDisconnected, Message = "The display disappeared before the change; nothing was changed.", Before = snapshot, SnapshotLocation = location };
            }
            var current = latest.First(d => d.Identity.Matches(request.Target));

            // 5. Apply (temporary: not saved to the registry until the user keeps it).
            _log.LogWarning("APPLYING display change: {Request}", Describe(request));
            HardwareError? applyError;
            try { applyError = await Task.Run(() => _write.ApplyTemporary(ToApply(request, current)), CancellationToken.None).ConfigureAwait(false); }
            catch (Exception ex) { applyError = HardwareError.Other("ApplyTemporary", $"{ex.GetType().Name}: {ex.Message}"); }

            if (applyError is not null)
            {
                _log.LogError("Windows refused the display change: {Error}", applyError);
                return await RollbackAsync(snapshot, location, DisplayChangeStatus.NativeFailure, "Windows refused the change.", applyError).ConfigureAwait(false);
            }

            // 6. Verify the actual resulting configuration. Cancellation after this point still rolls back.
            try
            {
                ct.ThrowIfCancellationRequested();
                var verify = VerifyApplied(request, snapshot);
                if (verify is not null)
                    return await RollbackAsync(snapshot, location, DisplayChangeStatus.VerificationFailed, verify.Message, verify).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return await RollbackAsync(snapshot, location, DisplayChangeStatus.Cancelled, "The change was cancelled and the original configuration was restored.", null).ConfigureAwait(false);
            }

            var after = DisplayConfigurationSnapshot.From(_read.GetDisplays().TryGetValue(out var afterList, out _) ? afterList : [], $"after {Describe(request)}", _time.GetUtcNow());

            // 7. Start the confirmation countdown.
            var total = ConfirmationTimeout;
            var pending = new PendingDisplayChange(request, snapshot, after, total, total, location);
            _countdown = new CancellationTokenSource();
            Volatile.Write(ref _pending, pending);
            _ = Task.Run(() => RunCountdownAsync(pending, _countdown.Token));
            RaisePending();
            return new() { Status = DisplayChangeStatus.PendingConfirmation, Message = "Applied and verified; waiting for confirmation.", Before = snapshot, After = after, SnapshotLocation = location };
        }
        catch (OperationCanceledException)
        {
            // Cancelled before anything was applied: drop the marker so the next start does not offer a pointless restore.
            await SafeClearPendingAsync().ConfigureAwait(false);
            return new() { Status = DisplayChangeStatus.Cancelled, Message = "Cancelled before any change was made." };
        }
    }

    /// <summary>Reads the displays again and compares them with the request. Returns null when everything matches, else the problem.</summary>
    private HardwareError? VerifyApplied(DisplayModeRequest request, DisplayConfigurationSnapshot before)
    {
        if (!_read.GetDisplays().TryGetValue(out var now, out var error))
            return HardwareError.Other("Verify", $"The displays could not be read back: {error!.Message}");
        var target = now.FirstOrDefault(d => d.IsActive && d.Identity.Matches(request.Target));
        if (target is null) return HardwareError.Other("Verify", "The display is not present after the change.");
        if (!target.Current.SameAs(request.Mode) || target.Orientation != request.Orientation)
            return HardwareError.Other("Verify", $"Windows reports {target.EffectiveResolution} {target.CurrentRefreshRate} {target.Orientation}, not the requested {request.Mode.Resolution} {request.Mode.RefreshRate} {request.Orientation}.");

        // Unrelated displays must be untouched.
        foreach (var entry in before.Displays.Where(e => !e.Identity.Matches(request.Target)))
        {
            var other = now.FirstOrDefault(d => d.IsActive && d.Identity.Matches(entry.Identity));
            if (other is null) return HardwareError.Other("Verify", $"{entry.Identity.GdiDeviceName} disappeared during the change.");
            if (!DisplayRecoveryService.Same(other, entry)) return HardwareError.Other("Verify", $"{entry.Identity.GdiDeviceName} changed although it was not the target.");
        }
        return null;
    }

    private async Task<DisplayChangeResult> RollbackAsync(
        DisplayConfigurationSnapshot snapshot, string location, DisplayChangeStatus status, string message, HardwareError? error)
    {
        var outcome = await Task.Run(() => _recovery.Restore(snapshot)).ConfigureAwait(false);
        if (outcome.Succeeded)
        {
            await SafeClearPendingAsync().ConfigureAwait(false);
            return new() { Status = status, Message = message, Error = error, Before = snapshot, After = outcome.After, SnapshotLocation = location };
        }
        _log.LogCritical("RECOVERY FAILED: {Error}. Snapshot: {Location}", outcome.Error, location);
        return new()
        {
            Status = DisplayChangeStatus.RecoveryFailed, Message = $"The original configuration could not be restored automatically. {message}",
            Error = error, RecoveryError = outcome.Error, Before = snapshot, After = outcome.After, SnapshotLocation = location,
        };
    }

    private async Task SafeClearPendingAsync()
    {
        try { await _store.ClearPendingAsync(CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) { _log.LogWarning(ex, "Could not clear the pending-change marker"); }
    }

    // ---- countdown ----------------------------------------------------------------------------------------------

    private async Task RunCountdownAsync(PendingDisplayChange pending, CancellationToken token)
    {
        var remaining = pending.Total;
        var step = TimeSpan.FromSeconds(1);
        try
        {
            while (remaining > TimeSpan.Zero)
            {
                var wait = remaining < step ? remaining : step;
                await _clock.DelayAsync(wait, token).ConfigureAwait(false);
                remaining -= wait;
                if (!ReferenceEquals(Pending, pending) && Pending is null) return;

                // Monitor disconnection: the target is gone, so there is nothing to confirm.
                if (_read.GetDisplays().TryGetValue(out var now, out _) && !now.Any(d => d.IsActive && d.Identity.Matches(pending.Request.Target)))
                {
                    await EndPendingAsync(pending, async () =>
                    {
                        var r = await RollbackAsync(pending.Before, pending.SnapshotLocation, DisplayChangeStatus.DisplayDisconnected,
                            "The display was disconnected while waiting for confirmation.", null).ConfigureAwait(false);
                        return r;
                    }).ConfigureAwait(false);
                    return;
                }

                var updated = pending with { Remaining = remaining };
                if (!ReferenceEquals(Interlocked.CompareExchange(ref _pending, updated, pending), pending)) return;
                pending = updated;
                RaisePending();
            }
        }
        catch (OperationCanceledException) { return; }

        // Time ran out: restore the original configuration.
        await EndPendingAsync(pending, () => RollbackAsync(pending.Before, pending.SnapshotLocation, DisplayChangeStatus.RevertedByTimeout,
            "No confirmation within the time limit; the original configuration was restored.", null)).ConfigureAwait(false);
    }

    private async Task EndPendingAsync(PendingDisplayChange expected, Func<Task<DisplayChangeResult>> action)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var current = Pending;
            if (current is null || !current.Request.Equals(expected.Request) || current.SnapshotLocation != expected.SnapshotLocation) return;
            var result = await action().ConfigureAwait(false);
            LastBackgroundResult = result;
            Volatile.Write(ref _pending, null);
        }
        finally { _gate.Release(); }
        RaisePending();
    }

    // ---- keep / revert ------------------------------------------------------------------------------------------

    /// <inheritdoc />
    public async Task<DisplayChangeResult> KeepAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var pending = Pending;
            if (pending is null) return new() { Status = DisplayChangeStatus.Rejected, Message = "There is no change waiting for confirmation." };
            StopCountdown();

            var current = _read.GetDisplays().TryGetValue(out var list, out _) ? list.FirstOrDefault(d => d.Identity.Matches(pending.Request.Target)) : null;
            if (current is null)
            {
                var gone = await RollbackAsync(pending.Before, pending.SnapshotLocation, DisplayChangeStatus.DisplayDisconnected, "The display is no longer connected.", null).ConfigureAwait(false);
                Volatile.Write(ref _pending, null);
                RaisePending();
                return gone;
            }

            // Save it as the display's setting, then verify once more.
            var persistError = await Task.Run(() => _write.ApplyPersistent(ToApply(pending.Request, current)), CancellationToken.None).ConfigureAwait(false);
            var verify = VerifyApplied(pending.Request, pending.Before);
            if (verify is not null)
            {
                var failed = await RollbackAsync(pending.Before, pending.SnapshotLocation, DisplayChangeStatus.VerificationFailed, verify.Message, verify).ConfigureAwait(false);
                Volatile.Write(ref _pending, null);
                RaisePending();
                return failed;
            }

            if (persistError is not null) _log.LogWarning("The change was verified but could not be saved to the registry: {Error}", persistError);
            await SafeClearPendingAsync().ConfigureAwait(false);
            Volatile.Write(ref _pending, null);
            RaisePending();
            return new()
            {
                Status = DisplayChangeStatus.Confirmed, Message = persistError is null ? "The change was kept." : "The change was kept for this session only.",
                Before = pending.Before, After = pending.After, SnapshotLocation = pending.SnapshotLocation, Error = persistError, NotPersisted = persistError is not null,
            };
        }
        finally { _gate.Release(); }
    }

    /// <inheritdoc />
    public async Task<DisplayChangeResult> RevertAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var pending = Pending;
            if (pending is null) return new() { Status = DisplayChangeStatus.Rejected, Message = "There is no change waiting for confirmation." };
            StopCountdown();
            var result = await RollbackAsync(pending.Before, pending.SnapshotLocation, DisplayChangeStatus.Reverted, "The original configuration was restored.", null).ConfigureAwait(false);
            Volatile.Write(ref _pending, null);
            RaisePending();
            return result;
        }
        finally { _gate.Release(); }
    }

    // ---- interrupted changes ------------------------------------------------------------------------------------

    /// <inheritdoc />
    public async Task<PendingChangeMarker?> GetInterruptedChangeAsync(CancellationToken cancellationToken = default) =>
        Pending is null ? await _store.GetPendingAsync(cancellationToken).ConfigureAwait(false) : null;

    /// <inheritdoc />
    public async Task<DisplayChangeResult> RestoreInterruptedChangeAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Pending is not null) return new() { Status = DisplayChangeStatus.Rejected, Message = "A change is waiting for confirmation." };
            var marker = await _store.GetPendingAsync(cancellationToken).ConfigureAwait(false);
            if (marker is null) return new() { Status = DisplayChangeStatus.Rejected, Message = "There is no interrupted change to restore." };
            DisplayConfigurationSnapshot snapshot;
            try { snapshot = await _store.LoadAsync(marker.SnapshotLocation, cancellationToken).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return new() { Status = DisplayChangeStatus.RecoveryFailed, Message = "The recovery snapshot could not be read.", RecoveryError = HardwareError.Other("LoadSnapshot", ex.Message), SnapshotLocation = marker.SnapshotLocation };
            }
            return await RollbackAsync(snapshot, marker.SnapshotLocation, DisplayChangeStatus.Reverted, "The configuration from before the interrupted change was restored.", null).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    // ---- helpers ------------------------------------------------------------------------------------------------

    private static string Describe(DisplayModeRequest r) =>
        $"{r.Target.GdiDeviceName} → {r.Mode.Resolution} {r.Mode.RefreshRate} {r.Orientation}";

    private void StopCountdown()
    {
        var cts = Interlocked.Exchange(ref _countdown, null);
        cts?.Cancel();
        cts?.Dispose();
    }

    private void RaisePending() => PendingChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>Application shutdown while a change is pending: stop the countdown and restore the original configuration.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopCountdown();
        var pending = Pending;
        if (pending is not null)
        {
            try
            {
                var outcome = _recovery.Restore(pending.Before);
                if (outcome.Succeeded) _store.ClearPendingAsync().GetAwaiter().GetResult();
                else _log.LogCritical("Shutdown recovery failed: {Error}. Snapshot: {Location}", outcome.Error, pending.SnapshotLocation);
            }
            catch (Exception ex) { _log.LogCritical(ex, "Shutdown recovery crashed. Snapshot: {Location}", pending.SnapshotLocation); }
            Volatile.Write(ref _pending, null);
        }
        _gate.Dispose();
    }
}

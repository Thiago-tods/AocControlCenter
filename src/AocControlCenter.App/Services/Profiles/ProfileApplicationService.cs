using AocControlCenter.Core.Display;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Profiles;
using AocControlCenter.Core.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AocControlCenter.App.Services.Profiles;

/// <summary>
/// Applies a profile as one transaction: validate, resolve, capture, persist a snapshot, change Windows display mode (through
/// the Sprint 5 service, with its own verification and Keep/Revert), write monitor settings with read-back, and only then
/// mark the profile active. If anything fails, everything already changed is restored and every restore failure is reported.
/// Never touches the input source or the color preset.
/// </summary>
public sealed class ProfileApplicationService(
    ProfileCatalog catalog, ProfileValidator validator, IMonitorSession session, IDisplayConfigurationService display,
    IProfileSnapshotStore snapshots, IProfileHistoryStore history, IProfileGate gate, ProfileStateService state,
    ProfileRestorationService restoration, ILogger<ProfileApplicationService>? log = null, TimeProvider? time = null) : IProfileApplier
{
    private readonly ILogger _log = (ILogger?)log ?? NullLogger.Instance;
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly SemaphoreSlim _busy = new(1, 1);

    /// <summary>True while a profile is being applied.</summary>
    public bool IsApplying => _busy.CurrentCount == 0;

    /// <summary>Result text when another profile is already being applied (the UI shows a translation).</summary>
    public const string BusyMessage = "Another profile is being applied.";

    /// <summary>Result text when there is no snapshot to restore (the UI shows a translation).</summary>
    public const string NothingToRestoreMessage = "There is nothing to restore.";

    /// <inheritdoc />
    public async Task<ProfileExecutionResult> ApplyAsync(Guid profileId, ProfileTrigger trigger, CancellationToken cancellationToken = default)
    {
        var started = _time.GetUtcNow();
        if (!await _busy.WaitAsync(0, CancellationToken.None).ConfigureAwait(false))
            return await FinishAsync(new() { ProfileId = profileId, Trigger = trigger, Status = ProfileExecutionStatus.Rejected, Message = BusyMessage }, started);
        try { return await RunAsync(profileId, trigger, started, cancellationToken).ConfigureAwait(false); }
        finally { _busy.Release(); }
    }

    /// <inheritdoc />
    public Task<ProfileExecutionResult> RestoreLastAsync(ProfileTrigger trigger, CancellationToken cancellationToken = default) =>
        state.State.LastSnapshotLocation is { } location
            ? restoration.RestoreSnapshotAsync(location, trigger, cancellationToken)
            : Task.FromResult(new ProfileExecutionResult { Status = ProfileExecutionStatus.Rejected, Trigger = trigger, Message = NothingToRestoreMessage, StartedUtc = _time.GetUtcNow(), CompletedUtc = _time.GetUtcNow() });

    private async Task<ProfileExecutionResult> RunAsync(Guid profileId, ProfileTrigger trigger, DateTimeOffset started, CancellationToken ct)
    {
        var stages = new List<StageResult>();
        ProfileExecutionResult Result(ProfileExecutionStatus status, string message, Profile? p = null, IReadOnlyList<ProfileIssue>? issues = null, string? snapshot = null) =>
            new() { ProfileId = profileId, ProfileName = p?.Name ?? "", Trigger = trigger, Status = status, Message = message, Stages = stages.ToList(), Issues = issues ?? [], SnapshotLocation = snapshot };

        // 1. Load and validate the requested profile.
        if (catalog.Get(profileId) is not { } profile)
            return await FinishAsync(Result(ProfileExecutionStatus.Rejected, "The profile no longer exists."), started);

        var allowed = gate.DisplayChangesAllowed;
        var monitorState = session.State;
        IReadOnlyList<DisplayDescriptor> displays = [];
        if (profile.ChangesDisplay && allowed)
        {
            var read = await display.DiscoverAsync(ct).ConfigureAwait(false);
            if (!read.TryGetValue(out var list, out var readError))
            {
                stages.Add(new(ProfileStage.Resolve, "Display", StageOutcome.Failed, readError?.Message ?? "The displays could not be read."));
                return await FinishAsync(Result(ProfileExecutionStatus.Rejected, "The displays could not be read; nothing was changed.", profile), started);
            }
            displays = list;
        }

        var context = ProfileContexts.Build(monitorState, displays, allowed);
        var validation = validator.Validate(profile, context);
        if (!validation.IsValid)
        {
            stages.Add(new(ProfileStage.Validate, "", StageOutcome.Failed, string.Join("; ", validation.Errors.Select(e => e.Message))));
            return await FinishAsync(Result(ProfileExecutionStatus.Rejected, "The profile cannot be applied right now; nothing was changed.", profile, validation.Issues), started);
        }
        stages.Add(new(ProfileStage.Validate, "", StageOutcome.Succeeded));

        // 2. Stable identity of the monitor and its display (already matched inside the context, never by index).
        var displaySkipped = profile.ChangesDisplay && !allowed;
        if (displaySkipped) stages.Add(new(ProfileStage.Display, "Display", StageOutcome.Skipped, "Live display changes are disabled."));
        stages.Add(new(ProfileStage.Resolve, monitorState.Selected?.Key ?? "", StageOutcome.Succeeded));

        // 3-5. Capture the original monitor values and the original display configuration.
        var plan = new List<(WritableFeature Feature, uint Original, uint Target)>();
        foreach (var (feature, percent) in profile.Monitor.Requested())
        {
            var code = WritableFeatures.GetCode(feature);
            var reading = monitorState.Reading(code)!;     // validated readable
            var target = ProfileContexts.ToRaw(percent, reading.Maximum ?? 100);
            if (reading.Current == target) stages.Add(new(ProfileStage.Monitor, feature.ToString(), StageOutcome.Unchanged, $"already {target}"));
            else plan.Add((feature, reading.Current, target));
        }

        DisplayModeRequest? request = null;
        var displayUnchanged = false;
        if (profile.ChangesDisplay && allowed)
        {
            request = ProfileDisplayPlanner.BuildRequest(profile.Display, context.Display!);
            displayUnchanged = request is null || display.Validate(request, [context.Display!]).Outcome == DisplayValidationOutcome.NoChange;
            if (displayUnchanged) { stages.Add(new(ProfileStage.Display, "Display", StageOutcome.Unchanged, "already in this mode")); request = null; }
        }
        stages.Add(new(ProfileStage.Capture, "", StageOutcome.Succeeded));

        string? location = null;
        if (plan.Count > 0 || request is not null)
        {
            // 6. Persist a complete recovery snapshot before anything changes. If that fails, nothing is changed.
            try
            {
                var snap = new ProfileRecoverySnapshot
                {
                    TakenAtUtc = _time.GetUtcNow(), ProfileId = profile.Id, ProfileName = profile.Name, MonitorKey = monitorState.Selected?.Key,
                    MonitorValues = plan.Select(p => new MonitorValueEntry(p.Feature, p.Original)).ToList(),
                    Display = request is null ? null : DisplayConfigurationSnapshot.From(displays, $"before profile {profile.Name}", _time.GetUtcNow()),
                    TargetDisplay = request is null ? null : context.Display!.Identity,
                };
                location = await snapshots.SaveAsync(snap, ct).ConfigureAwait(false);
                stages.Add(new(ProfileStage.Snapshot, "", StageOutcome.Succeeded, location));
            }
            catch (OperationCanceledException) { return await FinishAsync(Result(ProfileExecutionStatus.Cancelled, "Cancelled before anything was changed.", profile), started); }
            catch (Exception ex)
            {
                _log.LogError(ex, "Recovery snapshot could not be saved");
                stages.Add(new(ProfileStage.Snapshot, "", StageOutcome.Failed, ex.Message));
                return await FinishAsync(Result(ProfileExecutionStatus.Rejected, "The recovery snapshot could not be saved; nothing was changed.", profile, validation.Issues), started);
            }
        }

        // 7-10. Apply. From here on every failure rolls back.
        var changed = new List<MonitorValueEntry>();
        var displayPending = false;
        var originalMode = context.Display is { } shown ? new DisplayModeRequest(shown.Identity, shown.Current, shown.Orientation) : null;
        try
        {
            if (request is not null)
            {
                var r = await display.ApplyAsync(request, ct).ConfigureAwait(false);
                switch (r.Status)
                {
                    case DisplayChangeStatus.PendingConfirmation:
                        displayPending = true;
                        stages.Add(new(ProfileStage.Display, "Display", StageOutcome.Succeeded, "applied and verified; waiting for confirmation"));
                        break;
                    case DisplayChangeStatus.NoChange:
                        stages.Add(new(ProfileStage.Display, "Display", StageOutcome.Unchanged));
                        break;
                    case DisplayChangeStatus.RecoveryFailed:
                        stages.Add(new(ProfileStage.Display, "Display", StageOutcome.Failed, r.Message));
                        stages.Add(new(ProfileStage.Rollback, "Display", StageOutcome.Failed, r.RecoveryError?.Message ?? "The display configuration could not be restored."));
                        await PreserveSnapshotAsync(location).ConfigureAwait(false);
                        return await FinishAsync(Result(ProfileExecutionStatus.RollbackIncomplete, "The display change failed and the original display configuration could not be restored.", profile, validation.Issues, location), started);
                    case DisplayChangeStatus.Cancelled:
                        stages.Add(new(ProfileStage.Display, "Display", StageOutcome.Failed, r.Message));
                        return await FinishAsync(Result(ProfileExecutionStatus.Cancelled, "Cancelled; the original display configuration was restored.", profile, validation.Issues, location), started);
                    default:
                        stages.Add(new(ProfileStage.Display, "Display", StageOutcome.Failed, r.Message));
                        return await FinishAsync(Result(ProfileExecutionStatus.FailedRolledBack, $"The display change failed: {r.Message}", profile, validation.Issues, location), started);
                }
            }

            foreach (var (feature, original, target) in plan)
            {
                ct.ThrowIfCancellationRequested();
                var w = await session.WriteAsync(feature, target, ct).ConfigureAwait(false);
                if (w.Status is FeatureWriteStatus.Applied or FeatureWriteStatus.NoChange)
                {
                    changed.Add(new(feature, original));
                    stages.Add(new(ProfileStage.Monitor, feature.ToString(), StageOutcome.Succeeded, $"{original} → {target}, read back"));
                    continue;
                }
                // A failed or unverified write may still have changed the monitor, so it is restored too (a rejected one sent nothing).
                if (w.Status is FeatureWriteStatus.WriteFailed or FeatureWriteStatus.AppliedUnverified) changed.Add(new(feature, original));
                stages.Add(new(ProfileStage.Monitor, feature.ToString(), StageOutcome.Failed, $"{w.Status}: {w.Message}"));
                return await RollbackAsync(Result, "A monitor setting could not be applied and verified.", ProfileExecutionStatus.FailedRolledBack, changed, displayPending, stages, profile, validation.Issues, location, started, request, originalMode).ConfigureAwait(false);
            }

            // The Sprint 5 service owns the Keep/Revert decision; the profile only becomes active if the display was kept.
            if (displayPending)
            {
                await DisplayDecision.WaitAsync(display, ct).ConfigureAwait(false);
                var kept = await DisplayDecision.IsInModeAsync(display, request!).ConfigureAwait(false);
                stages.Add(new(ProfileStage.DisplayConfirmation, "Display", kept ? StageOutcome.Succeeded : StageOutcome.Failed, kept ? "kept" : "reverted or not confirmed"));
                if (!kept)
                {
                    displayPending = false;      // the service already restored it
                    return await RollbackAsync(Result, "The display change was not confirmed.", ProfileExecutionStatus.NotConfirmed, changed, false, stages, profile, validation.Issues, location, started, request, originalMode).ConfigureAwait(false);
                }
                displayPending = false;
            }
        }
        catch (OperationCanceledException)
        {
            return await RollbackAsync(Result, "Cancelled; everything already changed was restored.", ProfileExecutionStatus.Cancelled, changed, displayPending, stages, profile, validation.Issues, location, started, request, originalMode).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Profile application failed");
            stages.Add(new(ProfileStage.Monitor, "", StageOutcome.Failed, ex.Message));
            return await RollbackAsync(Result, $"Unexpected error: {ex.Message}", ProfileExecutionStatus.FailedRolledBack, changed, displayPending, stages, profile, validation.Issues, location, started, request, originalMode).ConfigureAwait(false);
        }

        // 11-12. Everything required succeeded: mark active and record.
        var previous = state.State.ActiveProfileId;
        try
        {
            await state.UpdateAsync(s => s with
            {
                ActiveProfileId = profile.Id, ActiveIsPartial = displaySkipped, LastSnapshotLocation = location ?? s.LastSnapshotLocation,
                PreviousProfileId = previous is { } p && p != profile.Id ? p : s.PreviousProfileId,
            }, CancellationToken.None).ConfigureAwait(false);
            stages.Add(new(ProfileStage.Activate, "", StageOutcome.Succeeded));
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "The active profile could not be saved");
            stages.Add(new(ProfileStage.Activate, "", StageOutcome.Failed, $"applied, but the active profile could not be saved: {ex.Message}"));
        }

        var partial = displaySkipped;
        return await FinishAsync(Result(partial ? ProfileExecutionStatus.AppliedPartially : ProfileExecutionStatus.Applied,
            partial ? "Applied. The display part was skipped because live display changes are disabled." : "Applied and verified.", profile, validation.Issues, location), started);
    }

    private async Task<ProfileExecutionResult> RollbackAsync(
        Func<ProfileExecutionStatus, string, Profile?, IReadOnlyList<ProfileIssue>?, string?, ProfileExecutionResult> result, string message,
        ProfileExecutionStatus failedStatus, List<MonitorValueEntry> changed, bool displayPending, List<StageResult> stages,
        Profile profile, IReadOnlyList<ProfileIssue> issues, string? location, DateTimeOffset started,
        DisplayModeRequest? target, DisplayModeRequest? original)
    {
        var allRestored = true;

        // The display and the monitor are restored independently: a failure of one never skips the other.
        if (displayPending)
        {
            try
            {
                var r = await display.RevertAsync(CancellationToken.None).ConfigureAwait(false);
                if (r.Status == DisplayChangeStatus.Reverted)
                    stages.Add(new(ProfileStage.Rollback, "Display", StageOutcome.Succeeded, "original display configuration restored"));
                else if (r.Status == DisplayChangeStatus.Rejected)
                {
                    // Nothing was pending any more: it timed out and was reverted, or the user already kept the new mode.
                    if (target is not null && original is not null && await DisplayDecision.IsInModeAsync(display, target).ConfigureAwait(false))
                    {
                        var back = await restoration.RestoreDisplayAsync(original).ConfigureAwait(false);
                        stages.Add(back);
                        allRestored &= back.Outcome != StageOutcome.Failed;
                    }
                    else stages.Add(new(ProfileStage.Rollback, "Display", StageOutcome.Succeeded, "the display was already back in its original mode"));
                }
                else
                {
                    stages.Add(new(ProfileStage.Rollback, "Display", StageOutcome.Failed, r.Message));
                    allRestored = false;
                }
            }
            catch (Exception ex)
            {
                stages.Add(new(ProfileStage.Rollback, "Display", StageOutcome.Failed, ex.Message));
                allRestored = false;
            }
        }

        var restored = await restoration.RestoreMonitorAsync(changed).ConfigureAwait(false);
        stages.AddRange(restored);
        allRestored &= restored.All(r => r.Outcome != StageOutcome.Failed);

        if (!allRestored)
        {
            _log.LogCritical("Profile {Profile}: rollback incomplete. Snapshot: {Location}", profile.Name, location);
            await PreserveSnapshotAsync(location).ConfigureAwait(false);
        }
        var status = allRestored ? failedStatus : ProfileExecutionStatus.RollbackIncomplete;
        var text = allRestored ? message : $"{message} Restoring the original settings did not fully work; some settings may still have the profile's values.";
        return await FinishAsync(result(status, text, profile, issues, location), started).ConfigureAwait(false);
    }

    /// <summary>After an incomplete rollback the snapshot is the only way back, so it becomes the one "Restore previous settings" uses.</summary>
    private async Task PreserveSnapshotAsync(string? location)
    {
        if (location is null) return;
        try { await state.UpdateAsync(s => s with { LastSnapshotLocation = location }, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) { _log.LogError(ex, "The recovery snapshot location could not be remembered: {Location}", location); }
    }

    private async Task<ProfileExecutionResult> FinishAsync(ProfileExecutionResult r, DateTimeOffset started)
    {
        var done = r with { StartedUtc = started, CompletedUtc = _time.GetUtcNow() };
        try { await history.AppendAsync(ProfileHistoryEntry.From(done), CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) { _log.LogWarning(ex, "History entry could not be saved"); }
        return done;
    }
}

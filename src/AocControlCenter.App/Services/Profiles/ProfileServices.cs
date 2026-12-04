using AocControlCenter.Core.Capabilities;
using AocControlCenter.Core.Display;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Preferences;
using AocControlCenter.Core.Profiles;
using AocControlCenter.Core.Settings;
using AocControlCenter.Core.Vcp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AocControlCenter.App.Services.Profiles;

/// <summary>
/// Whether profiles may change Windows display modes. Off until Sprint 5's physical display testing has been separately
/// authorized and completed; while off, the display part of every profile is skipped and reported as skipped.
/// </summary>
public interface IProfileGate
{
    /// <summary>True when live display-mode changes are allowed.</summary>
    bool DisplayChangesAllowed { get; }
}

/// <summary>The gate backed by the user's saved settings (default off).</summary>
public sealed class SettingsProfileGate(ISettingsService settings) : IProfileGate
{
    /// <inheritdoc />
    public bool DisplayChangesAllowed => settings.Current.AllowProfileDisplayChanges;
}

/// <summary>Applies profiles. Automation depends on this interface only.</summary>
public interface IProfileApplier
{
    /// <summary>Applies a profile transactionally.</summary>
    Task<ProfileExecutionResult> ApplyAsync(Guid profileId, ProfileTrigger trigger, CancellationToken cancellationToken = default);

    /// <summary>Restores the settings saved before the last applied profile.</summary>
    Task<ProfileExecutionResult> RestoreLastAsync(ProfileTrigger trigger, CancellationToken cancellationToken = default);
}

/// <summary>The remembered active profile. Changed only after a transaction succeeded.</summary>
public sealed class ProfileStateService(IProfileStore store)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Current state.</summary>
    public ProfileState State { get; private set; } = new();

    /// <summary>Raised after the state changed.</summary>
    public event EventHandler? Changed;

    /// <summary>Loads the saved state.</summary>
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        State = await store.LoadStateAsync(cancellationToken).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Changes and saves the state. The in-memory state changes even if saving fails (the exception is rethrown).</summary>
    public async Task UpdateAsync(Func<ProfileState, ProfileState> change, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            State = change(State);
            Changed?.Invoke(this, EventArgs.Empty);
            await store.SaveStateAsync(State, cancellationToken).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }
}

/// <summary>Builds the validation context from what the monitor session and Windows report now.</summary>
public static class ProfileContexts
{
    private static readonly WritableFeature[] Gains = [WritableFeature.Brightness, WritableFeature.Contrast, WritableFeature.RedGain, WritableFeature.GreenGain, WritableFeature.BlueGain];

    /// <summary>Builds the context. <paramref name="displays"/> may be empty when display settings are not involved.</summary>
    public static ProfileContext Build(MonitorState state, IReadOnlyList<DisplayDescriptor> displays, bool displayChangesAllowed)
    {
        var features = new Dictionary<WritableFeature, MonitorFeatureInfo>();
        foreach (var f in Gains)
        {
            var code = WritableFeatures.GetCode(f);
            var feature = state.Feature(code);
            var reading = state.Reading(code);
            features[f] = new MonitorFeatureInfo(feature?.Support == FeatureSupport.Supported, reading is not null, reading?.Maximum ?? 100);
        }
        return new ProfileContext
        {
            MonitorConnected = state.Status == ConnectionStatus.Connected && state.Monitor is not null,
            Features = features, DisplayChangesAllowed = displayChangesAllowed, Display = DisplayOf(state, displays),
        };
    }

    /// <summary>The display of the selected monitor, matched by hardware ID and display name (never by position).</summary>
    public static DisplayDescriptor? DisplayOf(MonitorState state, IReadOnlyList<DisplayDescriptor> displays)
    {
        if (state.Selected is not { } choice || string.IsNullOrEmpty(choice.GdiDeviceName)) return null;
        var wanted = new DisplayIdentity(choice.GdiDeviceName, null, choice.HardwareId, null);
        return displays.FirstOrDefault(d => d.IsActive && wanted.Matches(d.Identity));
    }

    /// <summary>Converts a percent to the monitor's raw value.</summary>
    public static uint ToRaw(int percent, uint maximum) => (uint)Math.Round(Math.Clamp(percent, 0, 100) / 100.0 * maximum, MidpointRounding.AwayFromZero);
}

internal static class DisplayDecision
{
    /// <summary>Waits until the display service has no pending change (the user kept it, reverted it, or it timed out).</summary>
    public static async Task WaitAsync(IDisplayConfigurationService display, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(object? s, EventArgs e) { if (display.Pending is null) tcs.TrySetResult(); }
        display.PendingChanged += Handler;
        try
        {
            if (display.Pending is null) return;
            using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
            await tcs.Task.ConfigureAwait(false);
        }
        finally { display.PendingChanged -= Handler; }
    }

    /// <summary>True when the display is in the requested mode now (the user kept it).</summary>
    public static async Task<bool> IsInModeAsync(IDisplayConfigurationService display, DisplayModeRequest request)
    {
        var read = await display.DiscoverAsync().ConfigureAwait(false);
        if (!read.TryGetValue(out var list, out _)) return false;
        var target = list.FirstOrDefault(d => d.IsActive && d.Identity.Matches(request.Target));
        return target is not null && display.Validate(request, [target]).Outcome == DisplayValidationOutcome.NoChange;
    }
}

/// <summary>Puts settings back: monitor values from a snapshot, and (when allowed) the Windows display configuration.</summary>
public sealed class ProfileRestorationService(
    IMonitorSession session, IDisplayConfigurationService display, IProfileSnapshotStore snapshots,
    IProfileHistoryStore history, IProfileGate gate, ProfileStateService state,
    ILogger<ProfileRestorationService>? log = null, TimeProvider? time = null)
{
    private readonly ILogger _log = (ILogger?)log ?? NullLogger.Instance;
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Writes the given original values back, newest change first. Every failure is reported individually.</summary>
    public async Task<IReadOnlyList<StageResult>> RestoreMonitorAsync(IEnumerable<MonitorValueEntry> values)
    {
        var results = new List<StageResult>();
        foreach (var v in values.Reverse())
        {
            try
            {
                var r = await session.WriteAsync(v.Feature, v.Value, CancellationToken.None).ConfigureAwait(false);
                var ok = r.Status is FeatureWriteStatus.Applied or FeatureWriteStatus.NoChange;
                results.Add(new(ProfileStage.Rollback, v.Feature.ToString(), ok ? StageOutcome.Succeeded : StageOutcome.Failed,
                    ok ? $"restored to {v.Value}" : $"could not restore to {v.Value}: {r.Message}"));
                if (!ok) _log.LogError("Rollback of {Feature} failed: {Message}", v.Feature, r.Message);
            }
            catch (Exception ex)
            {
                results.Add(new(ProfileStage.Rollback, v.Feature.ToString(), StageOutcome.Failed, $"could not restore to {v.Value}: {ex.Message}"));
                _log.LogError(ex, "Rollback of {Feature} threw", v.Feature);
            }
        }
        return results;
    }

    /// <summary>
    /// Puts the display back in <paramref name="original"/> through the Sprint 5 service (so it is validated, snapshotted and
    /// confirmed like any change). If the user does not keep the restored mode the service reverts it, which is reported as failed.
    /// </summary>
    public async Task<StageResult> RestoreDisplayAsync(DisplayModeRequest original, CancellationToken cancellationToken = default)
    {
        try
        {
            var r = await display.ApplyAsync(original, cancellationToken).ConfigureAwait(false);
            switch (r.Status)
            {
                case DisplayChangeStatus.NoChange:
                    return new(ProfileStage.Rollback, "Display", StageOutcome.Succeeded, "the display was already in its original mode");
                case DisplayChangeStatus.PendingConfirmation:
                    await DisplayDecision.WaitAsync(display, cancellationToken).ConfigureAwait(false);
                    var ok = await DisplayDecision.IsInModeAsync(display, original).ConfigureAwait(false);
                    return new(ProfileStage.Rollback, "Display", ok ? StageOutcome.Succeeded : StageOutcome.Failed,
                        ok ? "original display configuration restored" : "the original display mode was not kept; the display may still be in the profile's mode");
                default:
                    return new(ProfileStage.Rollback, "Display", StageOutcome.Failed, $"the original display configuration could not be restored: {r.Message}");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new(ProfileStage.Rollback, "Display", StageOutcome.Failed, ex.Message);
        }
    }

    /// <summary>Restores the settings saved before a profile was applied. Records the outcome in the history.</summary>
    public async Task<ProfileExecutionResult> RestoreSnapshotAsync(string location, ProfileTrigger trigger = ProfileTrigger.Restore, CancellationToken cancellationToken = default)
    {
        var started = _time.GetUtcNow();
        var stages = new List<StageResult>();
        ProfileRecoverySnapshot snapshot;
        try { snapshot = await snapshots.LoadAsync(location, cancellationToken).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return await FinishAsync(new() { Status = ProfileExecutionStatus.Rejected, Message = $"The recovery snapshot could not be read: {ex.Message}", SnapshotLocation = location, Trigger = trigger }, started);
        }

        var result = new ProfileExecutionResult { Status = ProfileExecutionStatus.Applied, ProfileId = snapshot.ProfileId, ProfileName = snapshot.ProfileName, Trigger = trigger, SnapshotLocation = location };
        var failed = false;

        if (snapshot.MonitorValues.Count > 0)
        {
            if (session.State.Status != ConnectionStatus.Connected)
            {
                stages.Add(new(ProfileStage.Rollback, "Monitor", StageOutcome.Failed, "The monitor is not connected."));
                failed = true;
            }
            else
            {
                var restored = await RestoreMonitorAsync(snapshot.MonitorValues.Reverse()).ConfigureAwait(false);   // reversed twice: original order
                stages.AddRange(restored);
                failed |= restored.Any(r => r.Outcome == StageOutcome.Failed);
            }
        }

        var partial = false;
        if (snapshot.Display is { } original && snapshot.TargetDisplay is { } target)
        {
            var entry = original.Find(target);
            if (!gate.DisplayChangesAllowed) { stages.Add(new(ProfileStage.Display, "Display", StageOutcome.Skipped, "Live display changes are disabled.")); partial = true; }
            else if (entry is null) { stages.Add(new(ProfileStage.Display, "Display", StageOutcome.Failed, "The display is not in the snapshot.")); failed = true; }
            else
            {
                var request = new DisplayModeRequest(entry.Identity, entry.Mode, entry.Orientation);
                var r = await display.ApplyAsync(request, cancellationToken).ConfigureAwait(false);
                switch (r.Status)
                {
                    case DisplayChangeStatus.NoChange: stages.Add(new(ProfileStage.Display, "Display", StageOutcome.Unchanged)); break;
                    case DisplayChangeStatus.PendingConfirmation:
                        await DisplayDecision.WaitAsync(display, cancellationToken).ConfigureAwait(false);
                        var ok = await DisplayDecision.IsInModeAsync(display, request).ConfigureAwait(false);
                        stages.Add(new(ProfileStage.DisplayConfirmation, "Display", ok ? StageOutcome.Succeeded : StageOutcome.Failed, ok ? "" : "The restored display mode was not kept."));
                        failed |= !ok;
                        break;
                    default:
                        stages.Add(new(ProfileStage.Display, "Display", StageOutcome.Failed, r.Message));
                        failed = true;
                        break;
                }
            }
        }

        var status = failed ? ProfileExecutionStatus.RollbackIncomplete : partial ? ProfileExecutionStatus.AppliedPartially : ProfileExecutionStatus.Applied;
        var message = failed ? "Some settings could not be restored. They may still have the profile's values."
            : partial ? "Monitor settings were restored; the display part was skipped." : "The previous settings were restored.";
        if (!failed)
            await state.UpdateAsync(s => s with { ActiveProfileId = null, ActiveIsPartial = false, PreviousProfileId = null }, CancellationToken.None).ConfigureAwait(false);
        return await FinishAsync(result with { Status = status, Message = message, Stages = stages }, started);
    }

    private async Task<ProfileExecutionResult> FinishAsync(ProfileExecutionResult r, DateTimeOffset started)
    {
        var done = r with { StartedUtc = started, CompletedUtc = _time.GetUtcNow() };
        try { await history.AppendAsync(ProfileHistoryEntry.From(done), CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) { _log.LogWarning(ex, "History entry could not be saved"); }
        return done;
    }
}

using AocControlCenter.Core.Display;
using AocControlCenter.Core.Settings;

namespace AocControlCenter.Core.Profiles;

/// <summary>What started a profile application.</summary>
public enum ProfileTrigger
{
    /// <summary>The user pressed Apply.</summary>
    Manual,
    /// <summary>Application startup rule.</summary>
    Startup,
    /// <summary>Time-of-day rule.</summary>
    TimeOfDay,
    /// <summary>Windows session unlock rule.</summary>
    SessionUnlock,
    /// <summary>A watched application started.</summary>
    ApplicationStarted,
    /// <summary>A watched application closed (restoring the previous profile).</summary>
    ApplicationClosed,
    /// <summary>The app is exiting (optional restoration).</summary>
    AppExit,
    /// <summary>The user restored the previous settings.</summary>
    Restore,
}

/// <summary>A step of the profile transaction.</summary>
public enum ProfileStage
{
    /// <summary>Profile loaded and validated against current capabilities.</summary>
    Validate,
    /// <summary>Monitor and display resolved by stable identity.</summary>
    Resolve,
    /// <summary>Original monitor and display settings captured.</summary>
    Capture,
    /// <summary>Recovery snapshot persisted.</summary>
    Snapshot,
    /// <summary>Windows display configuration applied and verified (Sprint 5 service).</summary>
    Display,
    /// <summary>One monitor setting written and read back.</summary>
    Monitor,
    /// <summary>The user confirmed or reverted the display change.</summary>
    DisplayConfirmation,
    /// <summary>Profile marked active.</summary>
    Activate,
    /// <summary>A previously changed setting restored.</summary>
    Rollback,
}

/// <summary>How a stage ended.</summary>
public enum StageOutcome
{
    /// <summary>Done and verified.</summary>
    Succeeded,
    /// <summary>Nothing to do: already at the wanted value.</summary>
    Unchanged,
    /// <summary>Deliberately not done (for example live display changes are gated off).</summary>
    Skipped,
    /// <summary>Failed.</summary>
    Failed,
}

/// <summary>One stage result.</summary>
/// <param name="Stage">Which stage.</param>
/// <param name="Subject">What it was about (a setting name), or empty.</param>
/// <param name="Outcome">How it ended.</param>
/// <param name="Detail">Plain-language detail.</param>
public sealed record StageResult(ProfileStage Stage, string Subject, StageOutcome Outcome, string Detail = "");

/// <summary>How a profile application ended.</summary>
public enum ProfileExecutionStatus
{
    /// <summary>Everything requested was applied and verified.</summary>
    Applied,
    /// <summary>Applied and verified, but some requested parts were skipped on purpose (see stages).</summary>
    AppliedPartially,
    /// <summary>Refused before anything changed (validation, disconnection, snapshot could not be saved, busy).</summary>
    Rejected,
    /// <summary>A stage failed; everything already changed was restored.</summary>
    FailedRolledBack,
    /// <summary>The user reverted or did not confirm the display change; everything was restored.</summary>
    NotConfirmed,
    /// <summary>Cancelled; everything already changed was restored.</summary>
    Cancelled,
    /// <summary>A stage failed AND restoring did not fully work. Settings may be in a mixed state.</summary>
    RollbackIncomplete,
    /// <summary>An automation trigger was ignored (already active, duplicate, overridden).</summary>
    Skipped,
}

/// <summary>Result of applying or restoring a profile.</summary>
public sealed record ProfileExecutionResult
{
    /// <summary>Profile id.</summary>
    public Guid ProfileId { get; init; }
    /// <summary>Profile name at the time.</summary>
    public string ProfileName { get; init; } = "";
    /// <summary>What started it.</summary>
    public ProfileTrigger Trigger { get; init; }
    /// <summary>How it ended.</summary>
    public required ProfileExecutionStatus Status { get; init; }
    /// <summary>Summary (English; the UI localizes from the status).</summary>
    public string Message { get; init; } = "";
    /// <summary>Per-stage results, including rollback steps.</summary>
    public IReadOnlyList<StageResult> Stages { get; init; } = [];
    /// <summary>Validation issues, when validation ran.</summary>
    public IReadOnlyList<ProfileIssue> Issues { get; init; } = [];
    /// <summary>Where the recovery snapshot was saved.</summary>
    public string? SnapshotLocation { get; init; }
    /// <summary>When it started.</summary>
    public DateTimeOffset StartedUtc { get; init; }
    /// <summary>When it ended.</summary>
    public DateTimeOffset CompletedUtc { get; init; }

    /// <summary>True only when everything requested that was attempted succeeded and nothing is left half-done.</summary>
    public bool IsSuccess => Status is ProfileExecutionStatus.Applied or ProfileExecutionStatus.AppliedPartially;
    /// <summary>True when the machine is back in its original state (or was never changed).</summary>
    public bool IsSafe => Status != ProfileExecutionStatus.RollbackIncomplete;
    /// <summary>Rollback steps that failed.</summary>
    public IEnumerable<StageResult> FailedRollbacks => Stages.Where(s => s.Stage == ProfileStage.Rollback && s.Outcome == StageOutcome.Failed);
}

/// <summary>One line of the execution history.</summary>
public sealed record ProfileHistoryEntry
{
    /// <summary>Id.</summary>
    public Guid Id { get; init; } = Guid.NewGuid();
    /// <summary>When.</summary>
    public DateTimeOffset TimestampUtc { get; init; }
    /// <summary>Profile id.</summary>
    public Guid ProfileId { get; init; }
    /// <summary>Profile name.</summary>
    public string ProfileName { get; init; } = "";
    /// <summary>Trigger.</summary>
    public ProfileTrigger Trigger { get; init; }
    /// <summary>Outcome.</summary>
    public ProfileExecutionStatus Status { get; init; }
    /// <summary>Summary.</summary>
    public string Message { get; init; } = "";
    /// <summary>Failed or skipped stage details.</summary>
    public IReadOnlyList<string> Details { get; init; } = [];
    /// <summary>Recovery snapshot.</summary>
    public string? SnapshotLocation { get; init; }

    /// <summary>Builds an entry from a result.</summary>
    public static ProfileHistoryEntry From(ProfileExecutionResult r) => new()
    {
        TimestampUtc = r.CompletedUtc, ProfileId = r.ProfileId, ProfileName = r.ProfileName, Trigger = r.Trigger, Status = r.Status,
        Message = r.Message, SnapshotLocation = r.SnapshotLocation,
        Details = r.Stages.Where(s => s.Outcome is StageOutcome.Failed or StageOutcome.Skipped)
            .Select(s => $"{s.Stage} {s.Subject}: {s.Outcome} {s.Detail}".Replace("  ", " ").Trim()).ToList(),
    };
}

/// <summary>One monitor value in a recovery snapshot.</summary>
/// <param name="Feature">Which setting.</param>
/// <param name="Value">Raw value read before the change.</param>
public sealed record MonitorValueEntry(WritableFeature Feature, uint Value);

/// <summary>
/// Everything needed to put the machine back after a profile application: the monitor values that were about to change and
/// the complete Windows display configuration. Saved before anything changes and kept afterwards.
/// </summary>
public sealed record ProfileRecoverySnapshot
{
    /// <summary>Id.</summary>
    public Guid Id { get; init; } = Guid.NewGuid();
    /// <summary>When it was taken.</summary>
    public DateTimeOffset TakenAtUtc { get; init; }
    /// <summary>The profile about to be applied.</summary>
    public Guid ProfileId { get; init; }
    /// <summary>Profile name.</summary>
    public string ProfileName { get; init; } = "";
    /// <summary>Stable key of the monitor the values belong to.</summary>
    public string? MonitorKey { get; init; }
    /// <summary>Original monitor values (only the settings the profile changes).</summary>
    public IReadOnlyList<MonitorValueEntry> MonitorValues { get; init; } = [];
    /// <summary>Original Windows display configuration, or null when display settings are not part of the profile.</summary>
    public DisplayConfigurationSnapshot? Display { get; init; }
    /// <summary>The display the profile targets, when it has display settings.</summary>
    public DisplayIdentity? TargetDisplay { get; init; }
}

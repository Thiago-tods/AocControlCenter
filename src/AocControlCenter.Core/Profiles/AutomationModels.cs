namespace AocControlCenter.Core.Profiles;

/// <summary>What fires an automation rule.</summary>
public enum AutomationTrigger
{
    /// <summary>When the application starts.</summary>
    Startup,
    /// <summary>At a time of day.</summary>
    TimeOfDay,
    /// <summary>When the Windows session is unlocked.</summary>
    SessionUnlock,
    /// <summary>While an executable is running (applies on start, optionally restores on close).</summary>
    ApplicationRunning,
    /// <summary>When the application exits (optional restoration).</summary>
    AppExit,
}

/// <summary>An automation rule. Rules are off until the user enables them.</summary>
public sealed record AutomationRule
{
    /// <summary>Id.</summary>
    public Guid Id { get; init; } = Guid.NewGuid();
    /// <summary>Name shown in the list.</summary>
    public string Name { get; init; } = "";
    /// <summary>Only enabled rules ever run.</summary>
    public bool Enabled { get; init; }
    /// <summary>Trigger.</summary>
    public AutomationTrigger Trigger { get; init; }
    /// <summary>Local time for <see cref="AutomationTrigger.TimeOfDay"/>.</summary>
    public TimeOnly? Time { get; init; }
    /// <summary>Days of the week for the time trigger; null or empty means every day.</summary>
    public IReadOnlyList<DayOfWeek>? Days { get; init; }
    /// <summary>The profile to apply.</summary>
    public Guid ProfileId { get; init; }
    /// <summary>Executable file name (for example <c>cs2.exe</c>) for <see cref="AutomationTrigger.ApplicationRunning"/>. Never a path.</summary>
    public string? ExecutableName { get; init; }
    /// <summary>Re-apply the profile that was active before when the application closes.</summary>
    public bool RestorePreviousOnClose { get; init; }
}

/// <summary>The persisted rules.</summary>
public sealed record AutomationDocument
{
    /// <summary>Schema version.</summary>
    public int SchemaVersion { get; init; } = 1;
    /// <summary>Rules.</summary>
    public IReadOnlyList<AutomationRule> Rules { get; init; } = [];
}

/// <summary>Persists automation rules atomically.</summary>
public interface IAutomationStore
{
    /// <summary>Loads the rules, or null when none were saved.</summary>
    Task<AutomationDocument?> LoadAsync(CancellationToken cancellationToken = default);
    /// <summary>Saves atomically.</summary>
    Task SaveAsync(AutomationDocument document, CancellationToken cancellationToken = default);
}

/// <summary>The disabled example rules created the first time: a night schedule and Counter-Strike 2.</summary>
public static class DefaultAutomation
{
    /// <summary>Creates the examples. All are disabled.</summary>
    public static IReadOnlyList<AutomationRule> Create() =>
    [
        new() { Name = "Night at 22:00", Trigger = AutomationTrigger.TimeOfDay, Time = new TimeOnly(22, 0), ProfileId = DefaultProfiles.NightId },
        new() { Name = "Counter-Strike 2", Trigger = AutomationTrigger.ApplicationRunning, ExecutableName = "cs2.exe", ProfileId = DefaultProfiles.GamingId, RestorePreviousOnClose = true },
    ];
}

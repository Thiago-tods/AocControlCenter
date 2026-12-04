using AocControlCenter.Core.Display;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Settings;

namespace AocControlCenter.Core.Profiles;

/// <summary>Where a profile came from. Built-in profiles are editable like any other.</summary>
public enum ProfileKind
{
    /// <summary>Competitive gaming.</summary>
    Gaming,
    /// <summary>Everyday work.</summary>
    Work,
    /// <summary>Low brightness.</summary>
    Night,
    /// <summary>User defined.</summary>
    Custom,
}

/// <summary>Windows display settings of a profile. A null value means "leave this unchanged".</summary>
public sealed record ProfileDisplaySettings
{
    /// <summary>Landscape width, or null.</summary>
    public int? Width { get; init; }
    /// <summary>Landscape height, or null.</summary>
    public int? Height { get; init; }
    /// <summary>Exact refresh rate, or null.</summary>
    public RefreshRate? RefreshRate { get; init; }
    /// <summary>Orientation, or null.</summary>
    public DisplayOrientation? Orientation { get; init; }

    /// <summary>True when a resolution is configured.</summary>
    public bool HasResolution => Width is > 0 && Height is > 0;
    /// <summary>True when any display setting is configured.</summary>
    public bool Any => HasResolution || RefreshRate is not null || Orientation is not null;
}

/// <summary>
/// Monitor (DDC/CI) settings of a profile, as percent of the monitor's own range. A null value means "leave unchanged".
/// There is deliberately no input source and no color preset here: profiles never touch them.
/// </summary>
public sealed record ProfileMonitorSettings
{
    /// <summary>Brightness percent 0–100.</summary>
    public int? Brightness { get; init; }
    /// <summary>Contrast percent 0–100.</summary>
    public int? Contrast { get; init; }
    /// <summary>Red gain percent 0–100.</summary>
    public int? RedGain { get; init; }
    /// <summary>Green gain percent 0–100.</summary>
    public int? GreenGain { get; init; }
    /// <summary>Blue gain percent 0–100.</summary>
    public int? BlueGain { get; init; }

    /// <summary>True when any setting is configured.</summary>
    public bool Any => Requested().Any();

    /// <summary>The configured settings in the order they are applied.</summary>
    public IEnumerable<(WritableFeature Feature, int Percent)> Requested()
    {
        if (Brightness is { } b) yield return (WritableFeature.Brightness, b);
        if (Contrast is { } c) yield return (WritableFeature.Contrast, c);
        if (RedGain is { } r) yield return (WritableFeature.RedGain, r);
        if (GreenGain is { } g) yield return (WritableFeature.GreenGain, g);
        if (BlueGain is { } bl) yield return (WritableFeature.BlueGain, bl);
    }
}

/// <summary>A workstation profile. Every setting is optional.</summary>
public sealed record Profile
{
    /// <summary>Stable id.</summary>
    public required Guid Id { get; init; }
    /// <summary>Unique, non-empty name.</summary>
    public required string Name { get; init; }
    /// <summary>Free text.</summary>
    public string Description { get; init; } = "";
    /// <summary>Kind.</summary>
    public ProfileKind Kind { get; init; } = ProfileKind.Custom;
    /// <summary>Windows display settings.</summary>
    public ProfileDisplaySettings Display { get; init; } = new();
    /// <summary>Monitor settings.</summary>
    public ProfileMonitorSettings Monitor { get; init; } = new();
    /// <summary>Executable name (for example <c>cs2.exe</c>) associated with this profile, or null. Never a path.</summary>
    public string? ExecutableName { get; init; }
    /// <summary>When it was last modified.</summary>
    public DateTimeOffset ModifiedUtc { get; init; }

    /// <summary>True when applying the profile would change Windows display modes.</summary>
    public bool ChangesDisplay => Display.Any;
    /// <summary>True when applying the profile would write to the monitor.</summary>
    public bool ChangesMonitor => Monitor.Any;
}

/// <summary>The persisted collection of profiles.</summary>
public sealed record ProfileDocument
{
    /// <summary>Current schema version.</summary>
    public const int CurrentVersion = 1;
    /// <summary>Schema version of this document.</summary>
    public int SchemaVersion { get; init; } = CurrentVersion;
    /// <summary>Profiles.</summary>
    public IReadOnlyList<Profile> Profiles { get; init; } = [];
}

/// <summary>Which profile is active, remembered between runs. Updated only after a transaction succeeded.</summary>
public sealed record ProfileState
{
    /// <summary>The active profile, or null.</summary>
    public Guid? ActiveProfileId { get; init; }
    /// <summary>True when the active profile was only partly applied (for example the display part was gated off).</summary>
    public bool ActiveIsPartial { get; init; }
    /// <summary>The profile that was active before, for "restore previous".</summary>
    public Guid? PreviousProfileId { get; init; }
    /// <summary>The recovery snapshot of the last transaction.</summary>
    public string? LastSnapshotLocation { get; init; }
}

/// <summary>Built-in profiles. Stable ids, so "restore defaults" and automation rules always find them.</summary>
public static class DefaultProfiles
{
    /// <summary>Gaming id.</summary>
    public static readonly Guid GamingId = new("6a1f0c10-0000-4000-8000-000000000001");
    /// <summary>Work id.</summary>
    public static readonly Guid WorkId = new("6a1f0c10-0000-4000-8000-000000000002");
    /// <summary>Night id.</summary>
    public static readonly Guid NightId = new("6a1f0c10-0000-4000-8000-000000000003");
    /// <summary>Custom id.</summary>
    public static readonly Guid CustomId = new("6a1f0c10-0000-4000-8000-000000000004");

    /// <summary>Resource suffix (<c>Gaming</c>, <c>Work</c>, <c>Night</c>, <c>Custom</c>) of a built-in profile, or null for any other id.</summary>
    public static string? ResourceKey(Guid id) =>
        id == GamingId ? "Gaming" : id == WorkId ? "Work" : id == NightId ? "Night" : id == CustomId ? "Custom" : null;

    /// <summary>True when <paramref name="name"/> is still the shipped name of the built-in profile <paramref name="id"/>, so it may be shown translated.</summary>
    public static bool IsDefaultName(Guid id, string name) =>
        Create(DateTimeOffset.MinValue).FirstOrDefault(p => p.Id == id) is { } d && string.Equals(d.Name, name, StringComparison.Ordinal);

    /// <summary>True when <paramref name="description"/> is still the shipped description of the built-in profile <paramref name="id"/>.</summary>
    public static bool IsDefaultDescription(Guid id, string description) =>
        Create(DateTimeOffset.MinValue).FirstOrDefault(p => p.Id == id) is { } d && string.Equals(d.Description, description, StringComparison.Ordinal);

    /// <summary>
    /// The four initial profiles. Refresh rates are only suggestions: they are applied only when the display lists them.
    /// No profile sets a color preset, an input source, or (by default) RGB gains.
    /// </summary>
    public static IReadOnlyList<Profile> Create(DateTimeOffset now) =>
    [
        new() { Id = GamingId, Name = "Gaming", Kind = ProfileKind.Gaming, ModifiedUtc = now,
                Description = "1280 × 960 at 120 Hz for CS2 and competitive games.",
                Display = new() { Width = 1280, Height = 960, RefreshRate = RefreshRate.FromHz(120), Orientation = DisplayOrientation.Landscape },
                ExecutableName = "cs2.exe" },
        new() { Id = WorkId, Name = "Work", Kind = ProfileKind.Work, ModifiedUtc = now,
                Description = "1920 × 1080 at 120 Hz for everyday work.",
                Display = new() { Width = 1920, Height = 1080, RefreshRate = RefreshRate.FromHz(120), Orientation = DisplayOrientation.Landscape } },
        new() { Id = NightId, Name = "Night", Kind = ProfileKind.Night, ModifiedUtc = now,
                Description = "Reduced brightness. The display mode is left as it is.",
                Monitor = new() { Brightness = 25 } },
        new() { Id = CustomId, Name = "Custom", Kind = ProfileKind.Custom, ModifiedUtc = now,
                Description = "Your own settings. Nothing is changed until you configure it." },
    ];
}

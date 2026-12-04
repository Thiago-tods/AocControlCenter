using AocControlCenter.Core.Display;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Settings;

namespace AocControlCenter.Core.Profiles;

/// <summary>Which setting an issue is about.</summary>
public enum ProfileSetting
{
    /// <summary>General.</summary>
    General,
    /// <summary>Resolution.</summary>
    Resolution,
    /// <summary>RefreshRate.</summary>
    RefreshRate,
    /// <summary>Orientation.</summary>
    Orientation,
    /// <summary>Brightness.</summary>
    Brightness,
    /// <summary>Contrast.</summary>
    Contrast,
    /// <summary>RedGain.</summary>
    RedGain,
    /// <summary>GreenGain.</summary>
    GreenGain,
    /// <summary>BlueGain.</summary>
    BlueGain,
    /// <summary>Executable.</summary>
    Executable,
}

/// <summary>Why a setting was flagged.</summary>
public enum ProfileIssueCode
{
    /// <summary>Name missing, too long or duplicated.</summary>
    InvalidName,
    /// <summary>A number is outside its range or half a resolution was given.</summary>
    InvalidValue,
    /// <summary>The executable name is not a plain file name.</summary>
    InvalidExecutable,
    /// <summary>No monitor is connected to write to.</summary>
    MonitorUnavailable,
    /// <summary>The monitor does not support this feature (per its capabilities).</summary>
    FeatureUnsupported,
    /// <summary>The feature's current value cannot be read, so it could not be restored.</summary>
    FeatureNotReadable,
    /// <summary>The feature is supported but not physically verified on this monitor.</summary>
    FeatureUnverified,
    /// <summary>The display for the selected monitor was not found.</summary>
    DisplayUnavailable,
    /// <summary>The display does not list the requested mode.</summary>
    ModeUnsupported,
    /// <summary>Live display changes are disabled, so the display part will be skipped.</summary>
    DisplayChangesDisabled,
}

/// <summary>Why a profile file was refused.</summary>
public enum ProfileFileError
{
    /// <summary>The text is not valid JSON.</summary>
    NotJson,
    /// <summary>The file is empty or is not a profile document.</summary>
    Empty,
    /// <summary>The file is far larger than any real profile file.</summary>
    TooLarge,
    /// <summary>The file was written by a newer version of the app.</summary>
    NewerVersion,
    /// <summary>The version field is not a number.</summary>
    InvalidVersion,
    /// <summary>A field has an unexpected type or value.</summary>
    Unexpected,
    /// <summary>The file holds more profiles than allowed.</summary>
    TooManyProfiles,
    /// <summary>The file holds no profiles.</summary>
    NoProfiles,
}

/// <summary>
/// Attaches a machine-readable reason to the <see cref="InvalidDataException"/> thrown for a refused profile or file, so the UI can show
/// the reason in the current language while everything else keeps catching the ordinary exception type.
/// </summary>
public static class ProfileErrorInfo
{
    private const string FileKey = "aoc.profileFileError";
    private const string IssueKey = "aoc.profileIssue";

    /// <summary>A refused profile file.</summary>
    public static InvalidDataException File(ProfileFileError error, string message, Exception? inner = null)
    {
        var ex = new InvalidDataException(message, inner);
        ex.Data[FileKey] = error;
        return ex;
    }

    /// <summary>A profile that failed validation.</summary>
    public static InvalidDataException Validation(ProfileIssue issue)
    {
        var ex = new InvalidDataException(issue.Message);
        ex.Data[IssueKey] = issue;
        return ex;
    }

    /// <summary>The file error attached to <paramref name="ex"/>, if any.</summary>
    public static ProfileFileError? FileErrorOf(Exception ex) => ex.Data[FileKey] as ProfileFileError?;

    /// <summary>The validation finding attached to <paramref name="ex"/>, if any.</summary>
    public static ProfileIssue? IssueOf(Exception ex) => ex.Data[IssueKey] as ProfileIssue;
}

/// <summary>A validation finding.</summary>
/// <param name="IsError">Errors stop the application; warnings do not.</param>
/// <param name="Setting">The setting.</param>
/// <param name="Code">The reason.</param>
/// <param name="Message">Plain-language text.</param>
public sealed record ProfileIssue(bool IsError, ProfileSetting Setting, ProfileIssueCode Code, string Message);

/// <summary>What the monitor can do, per writable feature.</summary>
/// <param name="Supported">Capabilities list the feature as supported.</param>
/// <param name="Readable">The current value could be read (needed to restore it).</param>
/// <param name="Maximum">The feature's maximum value.</param>
public sealed record MonitorFeatureInfo(bool Supported, bool Readable, uint Maximum);

/// <summary>What the profile is validated against.</summary>
public sealed record ProfileContext
{
    /// <summary>True when the selected monitor answers.</summary>
    public bool MonitorConnected { get; init; }
    /// <summary>Per-feature capability, only for features that exist in the report.</summary>
    public IReadOnlyDictionary<WritableFeature, MonitorFeatureInfo> Features { get; init; } = new Dictionary<WritableFeature, MonitorFeatureInfo>();
    /// <summary>The display of the selected monitor, or null when not found.</summary>
    public DisplayDescriptor? Display { get; init; }
    /// <summary>Whether live display changes are enabled (see Sprint 5 hardware testing).</summary>
    public bool DisplayChangesAllowed { get; init; }
}

/// <summary>Validation outcome.</summary>
/// <param name="Issues">Everything found.</param>
public sealed record ProfileValidationResult(IReadOnlyList<ProfileIssue> Issues)
{
    /// <summary>True when there is no error.</summary>
    public bool IsValid => Issues.All(i => !i.IsError);
    /// <summary>Errors only.</summary>
    public IEnumerable<ProfileIssue> Errors => Issues.Where(i => i.IsError);
}

/// <summary>Turns a profile's display settings into a request for the Sprint 5 service. Nothing is assumed: missing parts come from the display itself.</summary>
public static class ProfileDisplayPlanner
{
    /// <summary>
    /// Builds the request. An unset resolution keeps the current one, an unset orientation keeps the current one, and an unset
    /// rate keeps the current rate when the display lists it at that resolution, otherwise the highest listed progressive rate.
    /// </summary>
    public static DisplayModeRequest? BuildRequest(ProfileDisplaySettings settings, DisplayDescriptor display)
    {
        if (!settings.Any) return null;
        var size = settings.HasResolution ? new DisplayResolution(settings.Width!.Value, settings.Height!.Value) : display.Current.Resolution;
        var orientation = settings.Orientation ?? display.Orientation;
        var atSize = display.Modes.Where(m => m.Resolution == size).ToList();

        RefreshRate rate;
        if (settings.RefreshRate is { } wanted) rate = wanted;
        else if (atSize.Any(m => m.RefreshRate.SameNominal(display.Current.RefreshRate))) rate = display.Current.RefreshRate;
        else rate = atSize.Where(m => !m.Interlaced).Select(m => m.RefreshRate).DefaultIfEmpty(display.Current.RefreshRate).Max();

        // Use the listed mode when there is one, so scan type and depth come from the display, not from a guess.
        var listed = atSize.FirstOrDefault(m => m.RefreshRate.Equals(rate) && !m.Interlaced) ?? atSize.FirstOrDefault(m => m.RefreshRate.Equals(rate));
        var mode = listed ?? new DisplayMode(size.Width, size.Height, rate, display.Current.BitsPerPixel, false);
        return new DisplayModeRequest(display.Identity, mode, orientation);
    }
}

/// <summary>Validates profiles: their definition alone, and against what the monitor and display can actually do.</summary>
public sealed class ProfileValidator(IDisplayConfigurationService? displays = null)
{
    /// <summary>Longest allowed name.</summary>
    public const int MaxNameLength = 60;

    /// <summary>Longest allowed description.</summary>
    public const int MaxDescriptionLength = 500;

    /// <summary>Longest allowed executable file name.</summary>
    public const int MaxExecutableLength = 128;

    /// <summary>Features that exist in the capabilities but were not physically verified on the AOC 22B30HM23.</summary>
    private static readonly HashSet<WritableFeature> Unverified = [WritableFeature.GreenGain, WritableFeature.BlueGain];

    /// <summary>Checks the profile on its own (no hardware needed). <paramref name="otherNames"/> are the names of the other profiles.</summary>
    public ProfileValidationResult ValidateDefinition(Profile profile, IEnumerable<string>? otherNames = null)
    {
        var issues = new List<ProfileIssue>();
        var name = profile.Name?.Trim() ?? "";
        if (name.Length == 0) issues.Add(new(true, ProfileSetting.General, ProfileIssueCode.InvalidName, "The name is empty."));
        else if (name.Length > MaxNameLength) issues.Add(new(true, ProfileSetting.General, ProfileIssueCode.InvalidName, $"The name is longer than {MaxNameLength} characters."));
        else if (otherNames?.Any(n => string.Equals(n.Trim(), name, StringComparison.OrdinalIgnoreCase)) == true)
            issues.Add(new(true, ProfileSetting.General, ProfileIssueCode.InvalidName, "Another profile already has this name."));

        if (name.Any(char.IsControl)) issues.Add(new(true, ProfileSetting.General, ProfileIssueCode.InvalidName, "The name contains control characters."));
        if (profile.Description is { } text && (text.Length > MaxDescriptionLength || text.Any(c => char.IsControl(c) && !char.IsWhiteSpace(c))))
            issues.Add(new(true, ProfileSetting.General, ProfileIssueCode.InvalidValue, $"The description is longer than {MaxDescriptionLength} characters or contains control characters."));

        var d = profile.Display;
        if ((d.Width is null) != (d.Height is null) || d.Width is <= 0 || d.Height is <= 0 || d.Width > 16384 || d.Height > 16384)
            issues.Add(new(true, ProfileSetting.Resolution, ProfileIssueCode.InvalidValue, "The resolution needs a valid width and height."));
        if (d.RefreshRate is { } r && (r.IsDefault || r.NominalHz is < 1 or > 1000))
            issues.Add(new(true, ProfileSetting.RefreshRate, ProfileIssueCode.InvalidValue, "The refresh rate is not valid."));
        if (d.Orientation is DisplayOrientation.Unknown)
            issues.Add(new(true, ProfileSetting.Orientation, ProfileIssueCode.InvalidValue, "The orientation is not valid."));

        foreach (var (feature, percent) in profile.Monitor.Requested())
            if (percent is < 0 or > 100)
                issues.Add(new(true, SettingOf(feature), ProfileIssueCode.InvalidValue, $"{feature} must be between 0 and 100."));

        if (profile.ExecutableName is { } exe && (exe.Trim().Length == 0 || exe.IndexOfAny(['\\', '/', ':']) >= 0 || exe.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || exe.Length > MaxExecutableLength || exe.Any(char.IsControl)))
            issues.Add(new(true, ProfileSetting.Executable, ProfileIssueCode.InvalidExecutable, "The executable must be a file name such as cs2.exe, not a path."));
        return new ProfileValidationResult(issues);
    }

    /// <summary>Checks every requested setting against what the monitor and display report now.</summary>
    public ProfileValidationResult Validate(Profile profile, ProfileContext context, IEnumerable<string>? otherNames = null)
    {
        var issues = ValidateDefinition(profile, otherNames).Issues.ToList();

        foreach (var (feature, _) in profile.Monitor.Requested())
        {
            var setting = SettingOf(feature);
            if (!context.MonitorConnected)
            {
                issues.Add(new(true, setting, ProfileIssueCode.MonitorUnavailable, "The monitor is not connected."));
                continue;
            }
            if (!context.Features.TryGetValue(feature, out var info) || !info.Supported)
                issues.Add(new(true, setting, ProfileIssueCode.FeatureUnsupported, $"{feature} is not supported by this monitor."));
            else if (!info.Readable)
                issues.Add(new(true, setting, ProfileIssueCode.FeatureNotReadable, $"{feature} cannot be read, so it could not be restored."));
            else if (Unverified.Contains(feature))
                issues.Add(new(false, setting, ProfileIssueCode.FeatureUnverified, $"{feature} is supported but has not been physically verified on this monitor."));
        }

        if (profile.Display.Any)
        {
            if (!context.DisplayChangesAllowed)
                issues.Add(new(false, ProfileSetting.Resolution, ProfileIssueCode.DisplayChangesDisabled, "Live display changes are disabled; the display part will be skipped."));
            else if (context.Display is not { } display)
                issues.Add(new(true, ProfileSetting.Resolution, ProfileIssueCode.DisplayUnavailable, "The display of the selected monitor was not found."));
            else if (ProfileDisplayPlanner.BuildRequest(profile.Display, display) is { } request && displays is not null)
            {
                var v = displays.Validate(request, [display]);
                if (!v.IsValid && v.Outcome != DisplayValidationOutcome.NoChange)
                    issues.Add(new(true, v.Outcome == DisplayValidationOutcome.UnsupportedRefreshRate ? ProfileSetting.RefreshRate
                        : v.Outcome == DisplayValidationOutcome.UnsupportedOrientation ? ProfileSetting.Orientation : ProfileSetting.Resolution,
                        ProfileIssueCode.ModeUnsupported, v.Message));
            }
        }
        return new ProfileValidationResult(issues);
    }

    private static ProfileSetting SettingOf(WritableFeature f) => f switch
    {
        WritableFeature.Brightness => ProfileSetting.Brightness, WritableFeature.Contrast => ProfileSetting.Contrast,
        WritableFeature.RedGain => ProfileSetting.RedGain, WritableFeature.GreenGain => ProfileSetting.GreenGain,
        WritableFeature.BlueGain => ProfileSetting.BlueGain, _ => ProfileSetting.General,
    };
}

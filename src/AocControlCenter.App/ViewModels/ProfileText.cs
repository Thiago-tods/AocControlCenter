using AocControlCenter.App.Localization;
using AocControlCenter.Core.Profiles;

namespace AocControlCenter.App.ViewModels;

/// <summary>
/// Display text of profiles. The built-in profiles are stored with their English names and descriptions and keep their ids;
/// the text is translated only while it is shown, and only while the stored text is still the shipped one. A profile the person
/// renamed or re-described is always shown exactly as stored.
/// </summary>
public static class ProfileText
{
    /// <summary>The name to show for a profile.</summary>
    public static string Name(ILocalizer loc, Guid id, string stored) =>
        DefaultProfiles.ResourceKey(id) is { } key && DefaultProfiles.IsDefaultName(id, stored) ? loc[$"Profile.{key}"] : stored;

    /// <summary>The description to show for a profile.</summary>
    public static string Description(ILocalizer loc, Guid id, string stored) =>
        DefaultProfiles.ResourceKey(id) is { } key && DefaultProfiles.IsDefaultDescription(id, stored) ? loc[$"Profile.{key}.Desc"] : stored;

    /// <summary>The name to show for <paramref name="profile"/>.</summary>
    public static string Name(ILocalizer loc, Profile profile) => Name(loc, profile.Id, profile.Name);

    /// <summary>
    /// The text to store after editing: when the person left the translated name or description as shown, the original stored
    /// text is kept, so saving a built-in profile never replaces its persisted text with a translation.
    /// </summary>
    public static string ToStored(ILocalizer loc, Profile original, string edited, bool description)
    {
        var key = DefaultProfiles.ResourceKey(original.Id);
        if (key is null) return edited;
        var stored = description ? original.Description : original.Name;
        var isDefault = description ? DefaultProfiles.IsDefaultDescription(original.Id, stored) : DefaultProfiles.IsDefaultName(original.Id, stored);
        var shown = loc[description ? $"Profile.{key}.Desc" : $"Profile.{key}"];
        return isDefault && string.Equals(edited, shown, StringComparison.Ordinal) ? stored : edited;
    }
}

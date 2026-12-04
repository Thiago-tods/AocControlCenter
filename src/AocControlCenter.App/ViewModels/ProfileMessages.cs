using AocControlCenter.App.Localization;
using AocControlCenter.App.Services.Profiles;
using AocControlCenter.Core.Profiles;

namespace AocControlCenter.App.ViewModels;

/// <summary>Shows validation findings, refused files and fixed service messages in the current language.</summary>
public static class ProfileMessages
{
    /// <summary>The text for one validation finding.</summary>
    public static string Issue(ILocalizer loc, ProfileIssue issue) => loc.Format($"Issue.{issue.Code}", loc[$"Setting.{issue.Setting}"]);

    /// <summary>The text for an exception thrown by profile validation or import; any other exception keeps its own message.</summary>
    public static string Error(ILocalizer loc, Exception ex) =>
        ProfileErrorInfo.IssueOf(ex) is { } issue ? Issue(loc, issue)
        : ProfileErrorInfo.FileErrorOf(ex) is { } file ? loc[$"File.{file}"]
        : ex.Message;

    /// <summary>The explanation for a rejected or skipped result.</summary>
    public static string Result(ILocalizer loc, ProfileExecutionResult result)
    {
        if (result.Message == ProfileApplicationService.BusyMessage) return loc["Result.Busy"];
        if (result.Message == ProfileApplicationService.NothingToRestoreMessage) return loc["Result.NothingToRestore"];
        var errors = result.Issues.Where(i => i.IsError).Select(i => Issue(loc, i)).ToList();
        return errors.Count > 0 ? string.Join(" ", errors) : result.Message;
    }
}

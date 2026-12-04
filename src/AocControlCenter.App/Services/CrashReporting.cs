using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using AocControlCenter.Infrastructure.Settings;

namespace AocControlCenter.App.Services;

/// <summary>
/// Writes a plain-text crash report to the local disk. Nothing is ever sent anywhere: the person decides whether to share the
/// file. Reports hold the exception, the app and Windows versions, and the last log lines, with user and machine names removed.
/// They never contain monitor serial numbers, profile contents or settings.
/// </summary>
public sealed partial class CrashReporter
{
    /// <summary>Reports kept on disk; older ones are removed (crash reports only, never recovery data).</summary>
    public const int MaxReports = 20;

    private readonly IAppInfo _info;
    private readonly TimeProvider _time;
    private readonly object _gate = new();

    /// <summary>Creates a reporter that writes below <paramref name="directory"/> (default: the application data folder).</summary>
    public CrashReporter(string? directory = null, IAppInfo? info = null, TimeProvider? time = null)
    {
        Directory = directory ?? AppDataLocation.Combine("crash-reports");
        _info = info ?? new AppInfo();
        _time = time ?? TimeProvider.System;
    }

    /// <summary>The folder that holds the reports.</summary>
    public string Directory { get; }

    /// <summary>Writes a report and returns its path, or null when the disk refused (reporting must never throw).</summary>
    public string? Write(string source, Exception exception, IEnumerable<OperationEntry>? recent = null)
    {
        try
        {
            lock (_gate)
            {
                System.IO.Directory.CreateDirectory(Directory);
                var now = _time.GetUtcNow();
                var path = Path.Combine(Directory, $"crash-{now:yyyyMMdd-HHmmss-fff}.txt");
                var text = new StringBuilder()
                    .AppendLine("AOC Control Center crash report")
                    .AppendLine("This file stays on this computer. Nothing is sent anywhere; share it only if you choose to.")
                    .AppendLine()
                    .AppendLine($"Time (UTC): {now:u}")
                    .AppendLine($"Source:     {source}")
                    .AppendLine($"Version:    {_info.Version}")
                    .AppendLine($"Runtime:    {_info.Runtime}")
                    .AppendLine($"Windows:    {_info.OperatingSystem}")
                    .AppendLine()
                    .AppendLine("Exception")
                    .AppendLine(exception.ToString());
                if (recent is not null)
                {
                    text.AppendLine().AppendLine("Recent operations (newest first)");
                    foreach (var e in recent.Take(30)) text.AppendLine($"{e.TimestampUtc:HH:mm:ss} {e.Level} {e.Source}: {e.Message}{(e.Details is null ? "" : " | " + FirstLine(e.Details))}");
                }
                File.WriteAllText(path, Sanitize(text.ToString()), Encoding.UTF8);
                Prune();
                return path;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    /// <summary>The saved reports, newest first.</summary>
    public IReadOnlyList<string> List() =>
        System.IO.Directory.Exists(Directory)
            ? System.IO.Directory.EnumerateFiles(Directory, "crash-*.txt").OrderByDescending(f => f, StringComparer.Ordinal).ToList()
            : [];

    private void Prune()
    {
        foreach (var old in List().Skip(MaxReports))
        {
            try { File.Delete(old); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static string FirstLine(string text) => text.Split('\n', 2)[0].Trim();

    /// <summary>Removes the Windows user name (from profile paths and the user profile folder) and the machine name.</summary>
    public static string Sanitize(string text)
    {
        var result = UserFolder().Replace(text, "${prefix}<user>");
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (profile.Length > 3) result = result.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        var machine = Environment.MachineName;
        if (machine.Length >= 3) result = Regex.Replace(result, $@"\b{Regex.Escape(machine)}\b", "<machine>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return result;
    }

    [GeneratedRegex(@"(?<prefix>[A-Za-z]:\\Users\\)[^\\\s""'<>|]+", RegexOptions.IgnoreCase)]
    private static partial Regex UserFolder();
}

/// <summary>
/// Turns an unexpected error into a visible entry on the Diagnostics page plus a local crash report.
/// It never throws, never uploads, and never touches a monitor or the display configuration.
/// </summary>
public sealed class UnhandledErrorHandler(CrashReporter reporter, OperationLog log)
{
    /// <summary>Records the error and returns the report path (null when no report could be written).</summary>
    public string? Handle(string source, Exception exception)
    {
        string? path = null;
        try
        {
            IReadOnlyList<OperationEntry> recent;
            try { recent = [.. log.Entries]; } catch (InvalidOperationException) { recent = []; }
            path = reporter.Write(source, exception, recent);
            var where = path is null ? "A crash report could not be saved." : $"A crash report was saved to {path}";
            log.Add(OperationLevel.Error, source, $"Unexpected error: {exception.GetType().Name}. {where}", CrashReporter.Sanitize(exception.ToString()));
        }
        catch (Exception)
        {
            // Last resort: reporting a failure must not become a second failure.
        }
        return path;
    }
}

/// <summary>Runs shutdown work with an upper time limit so closing the app can never hang on a slow monitor.</summary>
public static class ShutdownGuard
{
    /// <summary>
    /// Runs <paramref name="work"/> and waits at most <paramref name="timeout"/>. Returns true when it finished in time.
    /// A fault or a timeout is reported through <paramref name="onProblem"/>; nothing is thrown.
    /// </summary>
    public static bool RunBounded(Func<Task> work, TimeSpan timeout, Action<string>? onProblem = null)
    {
        try
        {
            var task = Task.Run(work);
            if (task.Wait(timeout)) return true;
            onProblem?.Invoke($"Shutdown work did not finish within {timeout.TotalSeconds:0.#} seconds and was abandoned.");
            return false;
        }
        catch (Exception ex)
        {
            onProblem?.Invoke(ex is AggregateException a ? a.GetBaseException().Message : ex.Message);
            return false;
        }
    }
}

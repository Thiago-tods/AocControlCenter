using System.Diagnostics;
using Microsoft.Win32;

namespace AocControlCenter.App.Services.Profiles;

/// <summary>Time source and delay for automation, replaceable in tests.</summary>
public interface IAutomationClock
{
    /// <summary>Local time now.</summary>
    DateTimeOffset Now { get; }
    /// <summary>Completes after the delay or throws when cancelled.</summary>
    Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken);
}

/// <summary>The real clock.</summary>
public sealed class SystemAutomationClock : IAutomationClock
{
    /// <inheritdoc />
    public DateTimeOffset Now => DateTimeOffset.Now;
    /// <inheritdoc />
    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) => Task.Delay(delay, cancellationToken);
}

/// <summary>Which executables are running right now.</summary>
public interface IRunningApplications
{
    /// <summary>Lower-case executable names without the extension (<c>cs2</c>).</summary>
    IReadOnlySet<string> RunningNames();
}

/// <summary>
/// Lists process names only. It never opens a process, reads modules, injects, hooks or attaches: it asks Windows for the
/// list of names, so it cannot disturb a game or trip anti-cheat.
/// </summary>
public sealed class ProcessRunningApplications : IRunningApplications
{
    /// <inheritdoc />
    public IReadOnlySet<string> RunningNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            try { names.Add(p.ProcessName); }
            catch (InvalidOperationException) { /* exited meanwhile */ }
            finally { p.Dispose(); }
        }
        return names;
    }

    /// <summary>Normalizes <c>CS2.EXE</c> to <c>cs2</c>.</summary>
    public static string Normalize(string executableName)
    {
        var n = executableName.Trim();
        return n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n[..^4] : n;
    }
}

/// <summary>Windows session events used by automation.</summary>
public interface ISessionEvents
{
    /// <summary>Raised when the Windows session is unlocked.</summary>
    event EventHandler? Unlocked;
}

/// <summary>Session unlock from <see cref="SystemEvents"/>.</summary>
public sealed class SystemEventsSessionEvents : ISessionEvents, IDisposable
{
    private EventHandler? _unlocked;

    /// <inheritdoc />
    public event EventHandler? Unlocked
    {
        add { if (_unlocked is null) SystemEvents.SessionSwitch += OnSwitch; _unlocked += value; }
        remove { _unlocked -= value; if (_unlocked is null) SystemEvents.SessionSwitch -= OnSwitch; }
    }

    private void OnSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionUnlock) _unlocked?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc />
    public void Dispose() => SystemEvents.SessionSwitch -= OnSwitch;
}

/// <summary>Asks the user for a file. Replaceable in tests.</summary>
public interface IFilePicker
{
    /// <summary>Asks for a file to open; null when cancelled.</summary>
    string? PickOpen(string filter);

    /// <summary>Asks where to save; null when cancelled.</summary>
    string? PickSave(string filter, string suggestedName);
}

/// <summary>WPF file dialogs.</summary>
public sealed class WpfFilePicker : IFilePicker
{
    /// <inheritdoc />
    public string? PickOpen(string filter)
    {
        var d = new OpenFileDialog { Filter = filter, CheckFileExists = true };
        return d.ShowDialog() == true ? d.FileName : null;
    }

    /// <inheritdoc />
    public string? PickSave(string filter, string suggestedName)
    {
        var d = new SaveFileDialog { Filter = filter, FileName = suggestedName, OverwritePrompt = true };
        return d.ShowDialog() == true ? d.FileName : null;
    }
}

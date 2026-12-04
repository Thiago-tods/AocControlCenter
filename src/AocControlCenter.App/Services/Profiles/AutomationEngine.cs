using System.IO;
using AocControlCenter.Core.Profiles;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AocControlCenter.App.Services.Profiles;

/// <summary>
/// Rule-based automation: startup, time of day, session unlock, a watched application, and application exit.
/// One lightweight loop runs only while an enabled time or application rule exists; everything else is event driven.
/// Rules never run unless the user enabled them, and every outcome (including ignored triggers) goes to the history.
/// </summary>
public sealed class AutomationEngine : IDisposable
{
    /// <summary>How often the loop looks at the clock and the process list.</summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);
    /// <summary>A time rule that was missed by more than this (the app was not running) is not run late.</summary>
    public static readonly TimeSpan MissedGrace = TimeSpan.FromMinutes(10);

    private readonly IAutomationStore _store;
    private readonly IProfileApplier _applier;
    private readonly ProfileCatalog _catalog;
    private readonly ProfileStateService _state;
    private readonly IProfileHistoryStore _history;
    private readonly IAutomationClock _clock;
    private readonly IRunningApplications _apps;
    private readonly ISessionEvents? _session;
    private readonly ILogger _log;
    private readonly SemaphoreSlim _exec = new(1, 1);
    private readonly SemaphoreSlim _rulesGate = new(1, 1);
    private readonly Dictionary<Guid, DateOnly> _lastFired = [];
    private readonly Dictionary<Guid, bool> _appRunning = [];
    private readonly Dictionary<Guid, Guid?> _previousBeforeApp = [];
    private CancellationTokenSource? _current;
    private CancellationTokenSource? _loop;
    private DateTimeOffset _lastUnlock = DateTimeOffset.MinValue;
    private List<AutomationRule> _rules = [];
    private bool _disposed;

    /// <summary>Creates the engine.</summary>
    public AutomationEngine(
        IAutomationStore store, IProfileApplier applier, ProfileCatalog catalog, ProfileStateService state, IProfileHistoryStore history,
        IAutomationClock clock, IRunningApplications apps, ISessionEvents? session = null, ILogger<AutomationEngine>? log = null)
    {
        _store = store; _applier = applier; _catalog = catalog; _state = state; _history = history; _clock = clock; _apps = apps; _session = session;
        _log = (ILogger?)log ?? NullLogger.Instance;
    }

    /// <summary>Raised after the rule list changed.</summary>
    public event EventHandler? RulesChanged;
    /// <summary>Raised after an automatic execution finished (including ignored triggers).</summary>
    public event EventHandler<ProfileExecutionResult>? Executed;
    /// <summary>Raised when an automation step threw.</summary>
    public event EventHandler<string>? ErrorOccurred;

    /// <summary>The rules.</summary>
    public IReadOnlyList<AutomationRule> Rules => Volatile.Read(ref _rules);

    /// <summary>How long a manual apply suppresses automatic triggers.</summary>
    public TimeSpan OverrideDuration { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>When the manual override ends, or null.</summary>
    public DateTimeOffset? OverrideUntil { get; private set; }

    /// <summary>True while a manual override is active.</summary>
    public bool IsOverrideActive => OverrideUntil is { } until && _clock.Now < until;

    /// <summary>True while the polling loop runs.</summary>
    public bool IsLoopRunning => _loop is not null;

    // ---- rules --------------------------------------------------------------------------------------------------

    /// <summary>Loads the rules (seeding the disabled examples the first time).</summary>
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        AutomationDocument? doc = null;
        try { doc = await _store.LoadAsync(cancellationToken).ConfigureAwait(false); }
        catch (InvalidDataException ex) { Report($"Automation rules could not be loaded: {ex.Message}"); }
        if (doc is null)
        {
            _rules = DefaultAutomation.Create().ToList();
            try { await _store.SaveAsync(new AutomationDocument { Rules = _rules }, cancellationToken).ConfigureAwait(false); }
            catch (Exception ex) { Report($"Automation rules could not be saved: {ex.Message}"); }
        }
        else _rules = doc.Rules.ToList();
        RulesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Adds or replaces a rule and saves.</summary>
    public async Task SaveRuleAsync(AutomationRule rule, CancellationToken cancellationToken = default)
    {
        await ChangeAsync(list =>
        {
            var i = list.FindIndex(r => r.Id == rule.Id);
            if (i >= 0) list[i] = rule; else list.Add(rule);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Removes a rule and saves.</summary>
    public Task DeleteRuleAsync(Guid id, CancellationToken cancellationToken = default) => ChangeAsync(list => list.RemoveAll(r => r.Id == id), cancellationToken);

    /// <summary>Enables or disables a rule and saves.</summary>
    public Task SetEnabledAsync(Guid id, bool enabled, CancellationToken cancellationToken = default) =>
        ChangeAsync(list => { var i = list.FindIndex(r => r.Id == id); if (i >= 0) list[i] = list[i] with { Enabled = enabled }; }, cancellationToken);

    private async Task ChangeAsync(Action<List<AutomationRule>> change, CancellationToken ct)
    {
        await _rulesGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var next = _rules.ToList();
            change(next);
            await _store.SaveAsync(new AutomationDocument { Rules = next }, ct).ConfigureAwait(false);   // memory only changes if disk did
            _rules = next;
        }
        finally { _rulesGate.Release(); }
        RulesChanged?.Invoke(this, EventArgs.Empty);
        EnsureLoop();
    }

    // ---- lifecycle ----------------------------------------------------------------------------------------------

    /// <summary>Loads rules, runs the enabled startup rules once, and starts the loop if it is needed.</summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await LoadAsync(cancellationToken).ConfigureAwait(false);
        if (_session is not null) _session.Unlocked += OnUnlocked;
        EnsureLoop();
        foreach (var rule in Rules.Where(r => r.Enabled && r.Trigger == AutomationTrigger.Startup))
            await RunAsync(rule.ProfileId, ProfileTrigger.Startup, rule, respectOverride: false, cancellationToken).ConfigureAwait(false);
    }

    private void EnsureLoop()
    {
        if (_disposed) return;
        var needed = Rules.Any(r => r.Enabled && r.Trigger is AutomationTrigger.TimeOfDay or AutomationTrigger.ApplicationRunning);
        if (needed && _loop is null)
        {
            var cts = new CancellationTokenSource();
            _loop = cts;
            _ = Task.Run(() => LoopAsync(cts.Token));
        }
        else if (!needed && _loop is { } running)
        {
            _loop = null;
            running.Cancel();
            running.Dispose();
        }
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await _clock.DelayAsync(PollInterval, ct).ConfigureAwait(false);
                await TickAsync(ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Report($"The automation loop stopped: {ex.Message}"); _log.LogError(ex, "Automation loop failed"); }
    }

    // ---- triggers -----------------------------------------------------------------------------------------------

    /// <summary>Evaluates the time and application rules once. The loop calls this; tests call it with a manual clock.</summary>
    public async Task TickAsync(CancellationToken cancellationToken = default)
    {
        var now = _clock.Now;
        foreach (var rule in Rules.Where(r => r.Enabled && r.Trigger == AutomationTrigger.TimeOfDay && r.Time is not null))
        {
            var today = DateOnly.FromDateTime(now.DateTime);
            if (rule.Days is { Count: > 0 } days && !days.Contains(now.DayOfWeek)) continue;
            var scheduled = new DateTimeOffset(now.Date + rule.Time!.Value.ToTimeSpan(), now.Offset);
            if (now < scheduled || now - scheduled > MissedGrace) continue;
            if (_lastFired.TryGetValue(rule.Id, out var last) && last == today) continue;    // duplicate prevention: once per day per rule
            _lastFired[rule.Id] = today;
            await RunAsync(rule.ProfileId, ProfileTrigger.TimeOfDay, rule, respectOverride: true, cancellationToken).ConfigureAwait(false);
        }

        var appRules = Rules.Where(r => r.Enabled && r.Trigger == AutomationTrigger.ApplicationRunning && !string.IsNullOrWhiteSpace(r.ExecutableName)).ToList();
        if (appRules.Count == 0) return;
        IReadOnlySet<string> running;
        try { running = _apps.RunningNames(); }
        catch (Exception ex) { Report($"The running applications could not be listed: {ex.Message}"); return; }

        foreach (var rule in appRules)
        {
            var isRunning = running.Contains(ProcessRunningApplications.Normalize(rule.ExecutableName!));
            var wasRunning = _appRunning.GetValueOrDefault(rule.Id);
            _appRunning[rule.Id] = isRunning;
            if (isRunning == wasRunning) continue;          // no transition: never re-apply while the application stays open

            if (isRunning)
            {
                _previousBeforeApp[rule.Id] = _state.State.ActiveProfileId;
                await RunAsync(rule.ProfileId, ProfileTrigger.ApplicationStarted, rule, respectOverride: true, cancellationToken).ConfigureAwait(false);
            }
            else if (rule.RestorePreviousOnClose)
            {
                await RestoreAfterCloseAsync(rule, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task RestoreAfterCloseAsync(AutomationRule rule, CancellationToken ct)
    {
        _previousBeforeApp.TryGetValue(rule.Id, out var previous);
        _previousBeforeApp.Remove(rule.Id);
        if (IsOverrideActive) { await RecordSkippedAsync(rule, ProfileTrigger.ApplicationClosed, "A manual override is active."); return; }
        if (_state.State.ActiveProfileId != rule.ProfileId) { await RecordSkippedAsync(rule, ProfileTrigger.ApplicationClosed, "The profile was changed meanwhile; nothing to restore."); return; }
        if (previous is { } id && _catalog.Get(id) is not null)
            await RunAsync(id, ProfileTrigger.ApplicationClosed, rule, respectOverride: false, ct).ConfigureAwait(false);
        else
            await ExecuteAsync(t => _applier.RestoreLastAsync(ProfileTrigger.ApplicationClosed, t), rule, ct).ConfigureAwait(false);
    }

    private void OnUnlocked(object? sender, EventArgs e) => _ = Task.Run(() => UnlockedAsync());

    /// <summary>Runs the enabled unlock rules. Public so tests do not need a real Windows session.</summary>
    public async Task UnlockedAsync(CancellationToken cancellationToken = default)
    {
        var now = _clock.Now;
        if (now - _lastUnlock < TimeSpan.FromSeconds(5)) return;        // Windows can raise it twice
        _lastUnlock = now;
        foreach (var rule in Rules.Where(r => r.Enabled && r.Trigger == AutomationTrigger.SessionUnlock))
            await RunAsync(rule.ProfileId, ProfileTrigger.SessionUnlock, rule, respectOverride: true, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Runs the enabled exit rules (optional restoration). Called when the application closes.</summary>
    public async Task ExitAsync(CancellationToken cancellationToken = default)
    {
        foreach (var rule in Rules.Where(r => r.Enabled && r.Trigger == AutomationTrigger.AppExit))
            await RunAsync(rule.ProfileId, ProfileTrigger.AppExit, rule, respectOverride: false, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The user applied a profile themselves. Any automatic execution in progress is cancelled (and rolled back), the profile is
    /// applied, and automatic triggers are suppressed for <see cref="OverrideDuration"/>.
    /// </summary>
    public async Task<ProfileExecutionResult> ManualApplyAsync(Guid profileId, CancellationToken cancellationToken = default)
    {
        CancelCurrent();
        await _exec.WaitAsync(cancellationToken).ConfigureAwait(false);
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _current = cts;
        try
        {
            var result = await _applier.ApplyAsync(profileId, ProfileTrigger.Manual, cts.Token).ConfigureAwait(false);
            if (result.Status is not (ProfileExecutionStatus.Rejected or ProfileExecutionStatus.Cancelled))
                OverrideUntil = _clock.Now + OverrideDuration;
            return result;
        }
        finally { _current = null; cts.Dispose(); _exec.Release(); }
    }

    /// <summary>Lets automatic triggers run again.</summary>
    public void ClearOverride() => OverrideUntil = null;

    /// <summary>Cancels the automatic execution in progress, if any. The profile service rolls back what it changed.</summary>
    public void CancelCurrent()
    {
        try { _current?.Cancel(); } catch (ObjectDisposedException) { }
    }

    // ---- execution ----------------------------------------------------------------------------------------------

    private async Task RunAsync(Guid profileId, ProfileTrigger trigger, AutomationRule rule, bool respectOverride, CancellationToken ct)
    {
        if (respectOverride && IsOverrideActive) { await RecordSkippedAsync(rule, trigger, "A manual override is active."); return; }
        if (_catalog.Get(profileId) is null) { await RecordSkippedAsync(rule, trigger, "The profile of this rule no longer exists."); return; }
        if (_state.State is { ActiveIsPartial: false } s && s.ActiveProfileId == profileId && trigger != ProfileTrigger.ApplicationClosed)
        { await RecordSkippedAsync(rule, trigger, "The profile is already active."); return; }
        await ExecuteAsync(t => _applier.ApplyAsync(profileId, trigger, t), rule, ct, trigger).ConfigureAwait(false);
    }

    private async Task ExecuteAsync(Func<CancellationToken, Task<ProfileExecutionResult>> run, AutomationRule rule, CancellationToken ct, ProfileTrigger trigger = ProfileTrigger.ApplicationClosed)
    {
        if (!await _exec.WaitAsync(0, CancellationToken.None).ConfigureAwait(false))
        { await RecordSkippedAsync(rule, trigger, "Another profile is being applied."); return; }
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _current = cts;
        try
        {
            var result = await run(cts.Token).ConfigureAwait(false);
            Executed?.Invoke(this, result);
            if (!result.IsSuccess && result.Status != ProfileExecutionStatus.Skipped) Report($"{rule.Name}: {result.Message}");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _log.LogError(ex, "Automation rule {Rule} failed", rule.Name);
            Report($"{rule.Name}: {ex.Message}");
        }
        finally
        {
            _current = null;
            cts.Dispose();
            _exec.Release();
        }
    }

    private async Task RecordSkippedAsync(AutomationRule rule, ProfileTrigger trigger, string reason)
    {
        var now = _clock.Now.ToUniversalTime();
        var result = new ProfileExecutionResult
        {
            ProfileId = rule.ProfileId, ProfileName = _catalog.Get(rule.ProfileId)?.Name ?? rule.Name, Trigger = trigger,
            Status = ProfileExecutionStatus.Skipped, Message = reason, StartedUtc = now, CompletedUtc = now,
        };
        try { await _history.AppendAsync(ProfileHistoryEntry.From(result)).ConfigureAwait(false); }
        catch (Exception ex) { _log.LogWarning(ex, "History entry could not be saved"); }
        Executed?.Invoke(this, result);
    }

    private void Report(string message) => ErrorOccurred?.Invoke(this, message);

    /// <summary>Stops the loop and unsubscribes.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_session is not null) _session.Unlocked -= OnUnlocked;
        CancelCurrent();
        _loop?.Cancel();
        _loop?.Dispose();
        _loop = null;
    }
}

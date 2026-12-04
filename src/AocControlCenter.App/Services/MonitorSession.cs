using AocControlCenter.Core.Diagnostics;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Results;
using AocControlCenter.Core.Settings;
using Microsoft.Extensions.Logging;

namespace AocControlCenter.App.Services;

/// <summary>The UI's single entry point to the monitor. All hardware operations are serialized here.</summary>
public interface IMonitorSession
{
    /// <summary>The latest state.</summary>
    MonitorState State { get; }

    /// <summary>Raised after <see cref="State"/> changed. Raised on the UI context.</summary>
    event EventHandler? StateChanged;

    /// <summary>True when a pre-change snapshot exists that <see cref="RestoreOriginalAsync"/> can restore.</summary>
    bool HasRestorePoint { get; }

    /// <summary>Runs read-only discovery.</summary>
    Task RefreshAsync(CancellationToken cancellationToken = default);

    /// <summary>Writes brightness or contrast through the safety-checked writer. Never reports success before read-back.</summary>
    Task<FeatureWriteResult> WriteAsync(WritableFeature feature, uint value, CancellationToken cancellationToken = default);

    /// <summary>
    /// Changes the color preset. <paramref name="userConfirmed"/> must be true, and only code that acts on an explicit
    /// user confirmation may pass it; without it nothing is sent. Success is reported only after read-back.
    /// </summary>
    Task<FeatureWriteResult> ApplyPresetAsync(byte value, bool userConfirmed, CancellationToken cancellationToken = default);

    /// <summary>
    /// Switches the input source. <paramref name="userConfirmed"/> must be true, and only code that acts on an explicit
    /// user confirmation may pass it. Success is reported only after the monitor itself confirms the new input.
    /// </summary>
    Task<InputSwitchResult> SwitchInputAsync(byte value, bool userConfirmed, CancellationToken cancellationToken = default);

    /// <summary>Remembers <paramref name="key"/> (a <see cref="MonitorChoice.Key"/>) as the monitor to control. False when it is not selectable.</summary>
    Task<bool> SelectMonitorAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Restores the values saved before the first write of this session.</summary>
    Task<IReadOnlyList<FeatureWriteResult>> RestoreOriginalAsync(CancellationToken cancellationToken = default);

    /// <summary>Starts reconnect polling and display-change detection (read-only).</summary>
    void StartMonitoring();
}

/// <summary>How an input switch ended.</summary>
public enum InputSwitchOutcome
{
    /// <summary>The caller did not pass explicit confirmation; nothing was sent.</summary>
    NotConfirmed,
    /// <summary>A precondition failed; nothing was sent. See <see cref="InputSwitchResult.Write"/>.</summary>
    Rejected,
    /// <summary>The native command failed; the input was not changed by this request.</summary>
    Failed,
    /// <summary>The monitor was already on that input.</summary>
    AlreadyActive,
    /// <summary>The monitor reported the new input right after the command.</summary>
    Confirmed,
    /// <summary>The monitor stopped answering, then came back reporting the new input.</summary>
    ConfirmedAfterReconnect,
    /// <summary>The monitor came back reporting a different input than requested.</summary>
    MismatchAfterReconnect,
    /// <summary>The monitor did not answer again before the timeout. The switch is NOT confirmed.</summary>
    NoResponse,
}

/// <summary>Result of an input switch.</summary>
/// <param name="Outcome">How it ended.</param>
/// <param name="Requested">The input value requested.</param>
/// <param name="Write">The writer's result, when the writer was reached.</param>
/// <param name="Observed">The input the monitor reported afterwards, when it could be read.</param>
/// <param name="Elapsed">How long the switch and recovery took.</param>
public sealed record InputSwitchResult(InputSwitchOutcome Outcome, byte Requested, FeatureWriteResult? Write, uint? Observed, TimeSpan Elapsed);

/// <summary>Raised when Windows reports that the display configuration changed (monitor plugged, unplugged, mode change).</summary>
public interface IDisplayChangeNotifier
{
    /// <summary>Raised on any thread.</summary>
    event EventHandler? Changed;
}

/// <summary>Timing for <see cref="MonitorSession"/>.</summary>
public sealed record SessionOptions
{
    /// <summary>How often to look for a monitor while none is connected.</summary>
    public TimeSpan ReconnectInterval { get; init; } = TimeSpan.FromSeconds(5);
    /// <summary>Wait after a display-change event before rediscovering.</summary>
    public TimeSpan DisplayChangeDelay { get; init; } = TimeSpan.FromMilliseconds(1500);
    /// <summary>How long to wait for the monitor to answer again after an input switch it could not confirm.</summary>
    public TimeSpan InputRecoveryTimeout { get; init; } = TimeSpan.FromSeconds(25);
    /// <summary>How often to look for the monitor while waiting.</summary>
    public TimeSpan InputRecoveryInterval { get; init; } = TimeSpan.FromSeconds(2);
}

/// <inheritdoc cref="IMonitorSession" />
public sealed class MonitorSession : IMonitorSession, IDisposable
{
    private readonly IMonitorDiagnosticService _diagnostics;
    private readonly IMonitorSettingsWriter _writer;
    private readonly IDisplayModeProvider _modes;
    private readonly ISnapshotStore _snapshots;
    private readonly IDisplayChangeNotifier _changes;
    private readonly IDisplayConnectionProvider? _connections;
    private readonly ISelectedMonitorStore? _selectionStore;
    private readonly OperationLog _log;
    private readonly ILogger<MonitorSession> _logger;
    private readonly SessionOptions _options;
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;
    private readonly SemaphoreSlim _hardware = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dictionary<string, string> _baselines = [];
    private CancellationTokenSource? _changeDebounce;
    private SavedMonitor? _saved;
    private bool _savedLoaded;
    private bool _monitoring;

    /// <summary>Creates the session. Construct on the UI thread.</summary>
    public MonitorSession(
        IMonitorDiagnosticService diagnostics, IMonitorSettingsWriter writer, IDisplayModeProvider modes,
        ISnapshotStore snapshots, IDisplayChangeNotifier changes, OperationLog log,
        ILogger<MonitorSession> logger, SessionOptions? options = null,
        IDisplayConnectionProvider? connections = null, ISelectedMonitorStore? selectionStore = null)
    {
        _connections = connections;
        _selectionStore = selectionStore;
        _diagnostics = diagnostics;
        _writer = writer;
        _modes = modes;
        _snapshots = snapshots;
        _changes = changes;
        _log = log;
        _logger = logger;
        _options = options ?? new SessionOptions();
    }

    /// <inheritdoc />
    public MonitorState State { get; private set; } = MonitorState.Initial;

    /// <inheritdoc />
    public event EventHandler? StateChanged;

    /// <inheritdoc />
    public bool HasRestorePoint => State.Selector is { } s && _baselines.ContainsKey(Key(s));

    private static string Key(MonitorSelector s) => $"{s.HardwareId}|{s.DeviceId}|{s.Index}";

    private void SetState(MonitorState state)
    {
        State = state;
        if (_context is null || SynchronizationContext.Current == _context) StateChanged?.Invoke(this, EventArgs.Empty);
        else _context.Post(_ => StateChanged?.Invoke(this, EventArgs.Empty), null);
    }

    /// <inheritdoc />
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        await _hardware.WaitAsync(cancellationToken);
        try
        {
            var previous = State;
            SetState(previous with { IsBusy = true }); // keep the last status: no flicker while polling
            await EnsureSelectionLoadedAsync(cancellationToken);

            DiscoveryReport? report = null;
            string? failure = null;
            try { report = await _diagnostics.RunAsync(cancellationToken); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                failure = $"{ex.GetType().Name}: {ex.Message}";
                _log.Add(OperationLevel.Error, "Discovery", "Discovery failed unexpectedly.", failure);
                _logger.LogError(ex, "Discovery failed");
            }

            IReadOnlyList<DisplayModeInfo> allModes = [];
            string? modeError = null;
            try
            {
                var modes = await Task.Run(_modes.GetCurrentModes, cancellationToken);
                if (modes.TryGetValue(out var list, out var error)) allModes = list;
                else modeError = error!.ToString();
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                modeError = $"{ex.GetType().Name}: {ex.Message}";
                _logger.LogError(ex, "Reading display modes failed");
            }

            IReadOnlyList<DisplayConnectionInfo> connections = [];
            if (_connections is not null)
            {
                try
                {
                    var found = await Task.Run(_connections.GetConnections, cancellationToken);
                    if (found.TryGetValue(out var list, out var error)) connections = list;
                    else _logger.LogWarning("Reading display connections failed: {Error}", error);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { _logger.LogWarning(ex, "Reading display connections failed"); }
            }

            var next = await BuildAsync(report, failure, allModes, modeError, connections, cancellationToken);
            if (previous.Status != next.Status)
            {
                var level = next.Status == ConnectionStatus.Connected ? OperationLevel.Info : OperationLevel.Warning;
                _log.Add(level, "Connection", $"Monitor status: {previous.Status} -> {next.Status}", next.ErrorMessage);
            }
            else if (next.Status == ConnectionStatus.Connected)
                _log.Add(OperationLevel.Info, "Discovery", $"Monitor refreshed: {next.ModelName}");
            SetState(next);
        }
        finally { _hardware.Release(); }
    }

    private async Task EnsureSelectionLoadedAsync(CancellationToken ct)
    {
        if (_savedLoaded) return;
        _savedLoaded = true;
        if (_selectionStore is null) return;
        try { _saved = await _selectionStore.LoadAsync(ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _saved = null;
            _log.Add(OperationLevel.Warning, "Selection", "The remembered monitor could not be read; choose the monitor again.", ex.Message);
        }
    }

    private async Task PersistSelectionAsync(CancellationToken ct)
    {
        if (_selectionStore is null) return;
        try { await _selectionStore.SaveAsync(_saved, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { _log.Add(OperationLevel.Warning, "Selection", "The selected monitor could not be saved.", ex.Message); }
    }

    private async Task<MonitorState> BuildAsync(
        DiscoveryReport? report, string? failure, IReadOnlyList<DisplayModeInfo> modes, string? modeError,
        IReadOnlyList<DisplayConnectionInfo> connections, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        if (report is null)
            return new MonitorState { Status = ConnectionStatus.Error, UpdatedAtUtc = now, ErrorMessage = failure, AllModes = modes, Saved = _saved };

        var choices = MonitorMatcher.BuildChoices(report, modes, connections);
        var selection = MonitorMatcher.Resolve(choices, _saved);

        if (selection.Outcome == SelectionOutcome.AutoSelected && selection.Choice is { } only)
        {
            // Exactly one monitor and nothing remembered: remember it, so a second monitor later cannot take over.
            _saved = only.ToSaved();
            await PersistSelectionAsync(ct);
            _log.Add(OperationLevel.Info, "Selection", $"Selected the only connected monitor: {only.Name} ({only.HardwareId}).");
        }

        var monitor = selection.Choice is { } c ? report.Monitors.FirstOrDefault(m => m.Device.Index == c.Index) : null;
        var hardwareFailure = report.Errors.Any(e => e.Operation is "EnumDisplayMonitors" or "Initialization");
        var status = selection.Outcome switch
        {
            SelectionOutcome.Matched or SelectionOutcome.AutoSelected when monitor is not null => ConnectionStatus.Connected,
            SelectionOutcome.SelectionRequired or SelectionOutcome.Ambiguous => ConnectionStatus.SelectionRequired,
            SelectionOutcome.NoMonitors when hardwareFailure => ConnectionStatus.Error,
            _ => ConnectionStatus.Disconnected,
        };

        var gdi = monitor?.Device.Display.GdiDeviceName;
        var mode = gdi is null ? null : modes.FirstOrDefault(m => string.Equals(m.GdiDeviceName, gdi, StringComparison.OrdinalIgnoreCase));
        return new MonitorState
        {
            Status = status, UpdatedAtUtc = now, Report = report, Monitor = monitor, Choices = choices, Selected = monitor is null ? null : selection.Choice,
            Selection = selection.Outcome, Saved = _saved, Mode = mode, AllModes = modes,
            ErrorMessage = status == ConnectionStatus.Error ? string.Join("; ", report.Errors.Select(e => e.ToString()))
                : status == ConnectionStatus.Disconnected && monitor is null && choices.Count == 0 ? report.StatusMessage
                : modeError,
        };
    }

    /// <inheritdoc />
    public Task<FeatureWriteResult> WriteAsync(WritableFeature feature, uint value, CancellationToken cancellationToken = default) =>
        WriteCoreAsync(feature, value, confirmPreset: false, cancellationToken);

    /// <inheritdoc />
    public async Task<FeatureWriteResult> ApplyPresetAsync(byte value, bool userConfirmed, CancellationToken cancellationToken = default)
    {
        if (!userConfirmed)
        {
            _log.Add(OperationLevel.Warning, "Write", "A color preset change was refused: no explicit confirmation.");
            return new FeatureWriteResult
            {
                Feature = WritableFeature.ColorPreset, Code = 0x14, Requested = value, Status = FeatureWriteStatus.Rejected,
                Rejection = WriteRejection.ConfirmationRequired, Message = "Changing the color preset requires explicit user confirmation; nothing written.",
                TimestampUtc = DateTimeOffset.UtcNow,
            };
        }
        return await WriteCoreAsync(WritableFeature.ColorPreset, value, confirmPreset: true, cancellationToken);
    }

    private async Task<FeatureWriteResult> WriteCoreAsync(WritableFeature feature, uint value, bool confirmPreset, CancellationToken cancellationToken)
    {
        await _hardware.WaitAsync(cancellationToken);
        FeatureWriteResult result;
        try
        {
            var selector = State.Selector;
            if (selector is null)
            {
                result = new FeatureWriteResult
                {
                    Feature = feature, Code = WritableFeatures.GetCode(feature), Requested = value,
                    Status = FeatureWriteStatus.Rejected, Rejection = WriteRejection.MonitorNotFound,
                    Message = "No monitor is connected.", TimestampUtc = DateTimeOffset.UtcNow,
                };
            }
            else
            {
                var key = Key(selector);
                // One snapshot per session and monitor, before the first write; later writes reuse it.
                var needSnapshot = !_baselines.ContainsKey(key);
                result = await _writer.SetFeatureAsync(selector, feature, value, new WriteRequestOptions(TakeSnapshot: needSnapshot, ConfirmPresetChange: confirmPreset), cancellationToken);
                if (needSnapshot && result.SnapshotLocation is { } path) _baselines[key] = path;

                if (result.Status is FeatureWriteStatus.Applied or FeatureWriteStatus.AppliedUnverified && result.ReadBack is { } rb)
                    SetState(State.WithConfirmed(result.Code, rb));
                else if (result.Status == FeatureWriteStatus.NoChange && result.Previous is { } prev)
                    SetState(State.WithConfirmed(result.Code, prev));
            }
        }
        finally { _hardware.Release(); }

        LogResult(result);
        if (result.Rejection is WriteRejection.MonitorNotFound or WriteRejection.HardwareUnavailable ||
            result.Status == FeatureWriteStatus.WriteFailed)
            _ = RefreshInBackgroundAsync("a failed write");
        else if (feature == WritableFeature.ColorPreset && result.Status is FeatureWriteStatus.Applied or FeatureWriteStatus.AppliedUnverified)
            _ = RefreshInBackgroundAsync("a color preset change"); // a preset can move the RGB gains: read them again
        return result;
    }

    /// <inheritdoc />
    public async Task<InputSwitchResult> SwitchInputAsync(byte value, bool userConfirmed, CancellationToken cancellationToken = default)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        if (!userConfirmed)
        {
            _log.Add(OperationLevel.Warning, "Input", "An input switch was refused: no explicit confirmation.");
            return new InputSwitchResult(InputSwitchOutcome.NotConfirmed, value, null, null, started.Elapsed);
        }

        FeatureWriteResult write;
        await _hardware.WaitAsync(cancellationToken);
        try
        {
            var selector = State.Selector;
            if (selector is null)
            {
                write = new FeatureWriteResult
                {
                    Feature = WritableFeature.InputSource, Code = 0x60, Requested = value, Status = FeatureWriteStatus.Rejected,
                    Rejection = WriteRejection.MonitorNotFound, Message = "No monitor is selected and connected.", TimestampUtc = DateTimeOffset.UtcNow,
                };
            }
            else
            {
                var key = Key(selector);
                var needSnapshot = !_baselines.ContainsKey(key);
                _log.Add(OperationLevel.Warning, "Input", $"Switching input to 0x{value:X2} (confirmed by the user).");
                write = await _writer.SetFeatureAsync(selector, WritableFeature.InputSource, value,
                    new WriteRequestOptions(TakeSnapshot: needSnapshot, ConfirmInputSwitch: true), cancellationToken);
                if (needSnapshot && write.SnapshotLocation is { } path) _baselines[key] = path;
            }
        }
        finally { _hardware.Release(); }
        LogResult(write);

        switch (write.Status)
        {
            case FeatureWriteStatus.Rejected:
                return new InputSwitchResult(InputSwitchOutcome.Rejected, value, write, null, started.Elapsed);
            case FeatureWriteStatus.NoChange:
                return new InputSwitchResult(InputSwitchOutcome.AlreadyActive, value, write, write.Previous, started.Elapsed);
            case FeatureWriteStatus.WriteFailed:
                _ = RefreshInBackgroundAsync("a failed input switch");
                return new InputSwitchResult(InputSwitchOutcome.Failed, value, write, null, started.Elapsed);
            case FeatureWriteStatus.Applied:
                SetState(State.WithConfirmed(0x60, write.ReadBack ?? value));
                return new InputSwitchResult(InputSwitchOutcome.Confirmed, value, write, write.ReadBack, started.Elapsed);
        }

        // The command was sent but the monitor did not confirm it (or answered with something else). The display may be
        // re-syncing or have lost its signal: never assume it worked. Look for the monitor until it answers or time runs out.
        _log.Add(OperationLevel.Warning, "Input", "The monitor did not confirm the input switch; waiting for it to answer again.");
        while (started.Elapsed < _options.InputRecoveryTimeout)
        {
            await Task.Delay(_options.InputRecoveryInterval, cancellationToken);
            try { await RefreshAsync(cancellationToken); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { _logger.LogWarning(ex, "Refresh while waiting for the monitor failed"); }

            if (State.Status == ConnectionStatus.Connected && State.Reading(0x60) is { } reading)
            {
                var observed = reading.Current & 0xFF;
                var outcome = observed == value ? InputSwitchOutcome.ConfirmedAfterReconnect : InputSwitchOutcome.MismatchAfterReconnect;
                _log.Add(outcome == InputSwitchOutcome.ConfirmedAfterReconnect ? OperationLevel.Info : OperationLevel.Warning, "Input",
                    $"Monitor answered again on input 0x{observed:X2} (requested 0x{value:X2}).");
                return new InputSwitchResult(outcome, value, write, observed, started.Elapsed);
            }
        }
        _log.Add(OperationLevel.Error, "Input", "The monitor did not answer within the timeout after the input switch.");
        return new InputSwitchResult(InputSwitchOutcome.NoResponse, value, write, null, started.Elapsed);
    }

    /// <inheritdoc />
    public async Task<bool> SelectMonitorAsync(string key, CancellationToken cancellationToken = default)
    {
        var choice = State.Choices.FirstOrDefault(c => c.Key == key);
        if (choice is null || !choice.IsSelectable) return false;

        await _hardware.WaitAsync(cancellationToken);
        try
        {
            _saved = choice.ToSaved();
            await PersistSelectionAsync(cancellationToken);
            _log.Add(OperationLevel.Info, "Selection", $"Monitor selected: {choice.Name} ({choice.HardwareId}, {choice.GdiDeviceName}).");
        }
        finally { _hardware.Release(); }
        await RefreshAsync(cancellationToken);
        return true;
    }

    private void LogResult(FeatureWriteResult r)
    {
        var level = r.Status switch
        {
            FeatureWriteStatus.Applied or FeatureWriteStatus.NoChange or FeatureWriteStatus.DryRun => OperationLevel.Info,
            FeatureWriteStatus.AppliedUnverified => OperationLevel.Warning,
            _ => OperationLevel.Error,
        };
        var text = $"{r.Feature} -> {r.Requested}: {r.Status}" + (r.Rejection != WriteRejection.None ? $" ({r.Rejection})" : "");
        _log.Add(level, "Write", text, r.Error?.ToString() ?? (r.Status is FeatureWriteStatus.Rejected or FeatureWriteStatus.AppliedUnverified ? r.Message : null));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<FeatureWriteResult>> RestoreOriginalAsync(CancellationToken cancellationToken = default)
    {
        await _hardware.WaitAsync(cancellationToken);
        IReadOnlyList<FeatureWriteResult> results;
        try
        {
            if (State.Selector is not { } selector || !_baselines.TryGetValue(Key(selector), out var path)) return [];
            var snapshot = await _snapshots.LoadAsync(path, cancellationToken);
            results = await _writer.RestoreAsync(snapshot, cancellationToken);
            foreach (var r in results.Where(r => r.Status is FeatureWriteStatus.Applied or FeatureWriteStatus.AppliedUnverified or FeatureWriteStatus.NoChange))
                if ((r.ReadBack ?? r.Previous) is { } v) SetState(State.WithConfirmed(r.Code, v));
        }
        finally { _hardware.Release(); }

        foreach (var r in results) LogResult(r);
        return results;
    }

    /// <inheritdoc />
    public void StartMonitoring()
    {
        if (_monitoring) return;
        _monitoring = true;
        _changes.Changed += OnDisplayChanged;
        _ = ReconnectLoopAsync(_lifetime.Token);
    }

    private void OnDisplayChanged(object? sender, EventArgs e)
    {
        _changeDebounce?.Cancel();
        var cts = _changeDebounce = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _ = DebouncedRefreshAsync(cts.Token);
    }

    private async Task DebouncedRefreshAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(_options.DisplayChangeDelay, token);
            await RefreshInBackgroundAsync("a display change");
        }
        catch (OperationCanceledException) { /* superseded or shutting down */ }
    }

    private async Task ReconnectLoopAsync(CancellationToken token)
    {
        try
        {
            using var timer = new PeriodicTimer(_options.ReconnectInterval);
            while (await timer.WaitForNextTickAsync(token))
                if (State.Status is ConnectionStatus.Disconnected or ConnectionStatus.Error)
                    await RefreshInBackgroundAsync("reconnect polling");
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }

    private async Task RefreshInBackgroundAsync(string reason)
    {
        try { await RefreshAsync(_lifetime.Token); }
        catch (OperationCanceledException) { /* shutting down */ }
        catch (Exception ex)
        {
            _log.Add(OperationLevel.Error, "Discovery", $"Refresh after {reason} failed.", ex.Message);
            _logger.LogError(ex, "Refresh after {Reason} failed", reason);
        }
    }

    /// <summary>Stops background work.</summary>
    public void Dispose()
    {
        _changes.Changed -= OnDisplayChanged;
        _lifetime.Cancel();
        _lifetime.Dispose();
        _hardware.Dispose();
    }
}

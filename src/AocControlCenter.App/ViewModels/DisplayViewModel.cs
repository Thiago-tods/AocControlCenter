using System.Collections.ObjectModel;
using AocControlCenter.App.Localization;
using AocControlCenter.App.Mvvm;
using AocControlCenter.App.Services;
using AocControlCenter.Core.Display;
using AocControlCenter.Core.Monitors;

namespace AocControlCenter.App.ViewModels;

/// <summary>A display in the selector.</summary>
public sealed record DisplayItem(DisplayIdentity Identity, string Title, string Subtitle, string StatusText, bool IsPrimary, bool IsActive, Tone Tone)
{
    /// <summary>Stable key.</summary>
    public string Key => Identity.Key;
}

/// <summary>A selectable resolution, refresh rate or orientation.</summary>
public sealed record ChoiceItem<T>(T Value, string Text);

/// <summary>
/// Windows display management page. All native work happens in <see cref="IDisplayConfigurationService"/>; this class only
/// shows state and forwards the user's explicit commands. Nothing is applied until an Apply button is pressed, and every
/// change waits for Keep / Revert.
/// </summary>
public sealed class DisplayViewModel : PageViewModel
{
    private readonly IDisplayConfigurationService _service;
    private readonly IMonitorSession _session;
    private readonly OperationLog _log;
    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;
    private IReadOnlyList<DisplayDescriptor> _displays = [];
    private DisplayItem? _selectedDisplay;
    private ChoiceItem<DisplayResolution>? _selectedResolution;
    private ChoiceItem<RefreshRate>? _selectedRate;
    private ChoiceItem<DisplayOrientation>? _selectedOrientation;
    private DisplayChangeResult? _result;
    private PendingChangeMarker? _interrupted;
    private PendingDisplayChange? _lastPending;
    private bool _busy;
    private bool _suppress;

    /// <summary>Creates the page. Reading displays starts immediately; nothing is ever applied here.</summary>
    public DisplayViewModel(IDisplayConfigurationService service, IMonitorSession session, ILocalizer loc, OperationLog log)
        : base(loc, "Nav.Display", "")
    {
        _service = service;
        _session = session;
        _log = log;
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, Fail("Refreshing the displays failed."));
        ApplyResolutionCommand = new AsyncRelayCommand(() => ApplyAsync(Build(resolution: true)), Fail("Applying the resolution failed."), () => !_busy && CanApply());
        ApplyRefreshRateCommand = new AsyncRelayCommand(() => ApplyAsync(Build(rate: true)), Fail("Applying the refresh rate failed."), () => !_busy && CanApply());
        ApplyOrientationCommand = new AsyncRelayCommand(() => ApplyAsync(Build(orientation: true)), Fail("Applying the orientation failed."), () => !_busy && CanApply());
        KeepCommand = new AsyncRelayCommand(KeepAsync, Fail("Keeping the change failed."), () => HasPending);
        RevertCommand = new AsyncRelayCommand(RevertAsync, Fail("Reverting the change failed."), () => HasPending);
        SelectCs2Command = new RelayCommand(SelectCs2, () => Cs2 is not null);
        RestoreInterruptedCommand = new AsyncRelayCommand(RestoreInterruptedAsync, Fail("Restoring the display configuration failed."), () => _interrupted is not null);

        _service.PendingChanged += (_, _) => Post(OnPendingChanged);
        _session.StateChanged += (_, _) => Post(() => { RebuildDisplays(); });
        loc.CultureChanged += (_, _) => Post(() => { RebuildDisplays(); RebuildChoices(); });
        _ = StartAsync();
    }

    private Action<Exception> Fail(string message) => ex => _log.Add(OperationLevel.Error, "Display", message, ex.ToString());

    private void Post(Action action)
    {
        if (_ui is null || SynchronizationContext.Current == _ui) action();
        else _ui.Post(_ => action(), null);
    }

    // ---- commands -----------------------------------------------------------------------------------------------

    /// <summary>Re-reads the displays.</summary>
    public AsyncRelayCommand RefreshCommand { get; }
    /// <summary>Applies the selected resolution (with the current orientation).</summary>
    public AsyncRelayCommand ApplyResolutionCommand { get; }
    /// <summary>Applies the selected refresh rate.</summary>
    public AsyncRelayCommand ApplyRefreshRateCommand { get; }
    /// <summary>Applies the selected orientation.</summary>
    public AsyncRelayCommand ApplyOrientationCommand { get; }
    /// <summary>Keeps the pending change.</summary>
    public AsyncRelayCommand KeepCommand { get; }
    /// <summary>Reverts the pending change.</summary>
    public AsyncRelayCommand RevertCommand { get; }
    /// <summary>Selects the CS2 resolution and highest rate in the pickers. It does not apply anything.</summary>
    public RelayCommand SelectCs2Command { get; }
    /// <summary>Restores the configuration from before a change that was interrupted. Runs only when the user presses it.</summary>
    public AsyncRelayCommand RestoreInterruptedCommand { get; }

    // ---- lists --------------------------------------------------------------------------------------------------

    /// <summary>Connected displays.</summary>
    public ObservableCollection<DisplayItem> DisplayItems { get; } = [];
    /// <summary>Resolutions the selected display lists.</summary>
    public ObservableCollection<ChoiceItem<DisplayResolution>> Resolutions { get; } = [];
    /// <summary>Refresh rates the selected display lists at the selected resolution.</summary>
    public ObservableCollection<ChoiceItem<RefreshRate>> RefreshRates { get; } = [];
    /// <summary>The four orientations.</summary>
    public ObservableCollection<ChoiceItem<DisplayOrientation>> Orientations { get; } = [];

    /// <summary>The display being managed.</summary>
    public DisplayItem? SelectedDisplay
    {
        get => _selectedDisplay;
        set
        {
            if (_suppress || value is null || ReferenceEquals(value, _selectedDisplay)) return;
            _selectedDisplay = value;
            OnPropertyChanged();
            RebuildChoices();
        }
    }

    /// <summary>Chosen resolution.</summary>
    public ChoiceItem<DisplayResolution>? SelectedResolution
    {
        get => _selectedResolution;
        set
        {
            if (_suppress || value is null || ReferenceEquals(value, _selectedResolution)) return;
            _selectedResolution = value;
            OnPropertyChanged();
            RebuildRates();
            RaiseCanExecute();
        }
    }

    /// <summary>Chosen refresh rate.</summary>
    public ChoiceItem<RefreshRate>? SelectedRefreshRate
    {
        get => _selectedRate;
        set { if (!_suppress && SetField(ref _selectedRate, value)) RaiseCanExecute(); }
    }

    /// <summary>Chosen orientation.</summary>
    public ChoiceItem<DisplayOrientation>? SelectedOrientation
    {
        get => _selectedOrientation;
        set { if (!_suppress && SetField(ref _selectedOrientation, value)) RaiseCanExecute(); }
    }

    // ---- current values -----------------------------------------------------------------------------------------

    private DisplayDescriptor? Current => _selectedDisplay is null ? null : _displays.FirstOrDefault(d => d.Identity.Matches(_selectedDisplay.Identity));

    /// <summary>Current resolution of the selected display.</summary>
    public string CurrentResolution => Current is { } d ? d.EffectiveResolution.ToString() : Dash;
    /// <summary>Current refresh rate.</summary>
    public string CurrentRefreshRate => Current is { } d ? RateText(d.CurrentRefreshRate, d.Current.Interlaced) : Dash;
    /// <summary>Current orientation.</summary>
    public string CurrentOrientation => Current is { } d ? Loc[$"Orientation.{d.Orientation}"] : Dash;
    /// <summary>Windows scaling of the selected display. Read-only.</summary>
    public string ScalingText => Current?.ScalingPercent is { } p ? $"{p} %" : Loc["Display.ScalingUnknown"];
    /// <summary>Effective DPI.</summary>
    public string DpiText => Current?.EffectiveDpi is { } dpi ? $"{dpi} DPI" : Dash;
    /// <summary>Connector of the selected display.</summary>
    public string ConnectionText => Current is { } d && d.Connection != DisplayOutputTechnology.Unknown ? Loc[$"Output.{d.Connection}"] : Dash;
    /// <summary>Error text from reading the displays, or empty.</summary>
    public string ReadError { get; private set; } = "";
    /// <summary>True when <see cref="ReadError"/> has text.</summary>
    public bool HasReadError => ReadError.Length > 0;
    /// <summary>True while at least one display is listed.</summary>
    public bool HasDisplays => DisplayItems.Count > 0;

    private string RateText(RefreshRate r, bool interlaced) =>
        (r.IsDefault ? Loc["Value.HardwareDefault"] : r.ToString()) + (interlaced ? " " + Loc["Display.Interlaced"] : "");

    // ---- CS2 ----------------------------------------------------------------------------------------------------

    private GamingModeCandidate? Cs2 => Current is { } d ? GamingModePlanner.Plan(d) : null;

    /// <summary>What the CS2 preparation found for the selected display.</summary>
    public string Cs2Text => Current is null ? Dash
        : Cs2 is { } c ? Loc.Format("Display.Cs2.Found", c.Resolution, c.Rate)
        : Loc.Format("Display.Cs2.None", GamingModePlanner.Cs2Resolution);

    // ---- pending change / results -------------------------------------------------------------------------------

    /// <summary>True while a change waits for Keep / Revert.</summary>
    public bool HasPending => _service.Pending is not null;
    /// <summary>The configuration just applied.</summary>
    public string PendingNewText => _service.Pending is { } p ? Describe(p.Request.Target, p.After) : "";
    /// <summary>The configuration that will come back.</summary>
    public string PendingPreviousText => _service.Pending is { } p ? Describe(p.Request.Target, p.Before) : "";
    /// <summary>Seconds left, as text.</summary>
    public string RemainingText => _service.Pending is { } p ? Loc.Format("Display.Confirm.Remaining", (int)Math.Ceiling(p.Remaining.TotalSeconds)) : "";
    /// <summary>Fraction of the window left (0..1).</summary>
    public double RemainingFraction => _service.Pending is { } p && p.Total > TimeSpan.Zero ? Math.Clamp(p.Remaining / p.Total, 0, 1) : 0;

    private string Describe(DisplayIdentity target, DisplayConfigurationSnapshot snapshot)
    {
        var e = snapshot.Find(target);
        if (e is null) return Dash;
        var size = e.Orientation is DisplayOrientation.Portrait or DisplayOrientation.PortraitFlipped ? new DisplayResolution(e.Mode.Height, e.Mode.Width) : e.Mode.Resolution;
        return $"{size} · {RateText(e.Mode.RefreshRate, e.Mode.Interlaced)} · {Loc[$"Orientation.{e.Orientation}"]}";
    }

    /// <summary>Outcome of the last operation, localized.</summary>
    public string StatusText { get; private set; } = "";
    /// <summary>Tone of <see cref="StatusText"/>.</summary>
    public Tone StatusTone { get; private set; } = Tone.Neutral;
    /// <summary>True when <see cref="StatusText"/> has text.</summary>
    public bool HasStatus => StatusText.Length > 0;
    /// <summary>True when automatic recovery failed. The page shows manual instructions.</summary>
    public bool RecoveryFailed => _result?.Status == DisplayChangeStatus.RecoveryFailed;
    /// <summary>Manual recovery instructions.</summary>
    public string RecoveryText => RecoveryFailed
        ? Loc.Format("Display.Recovery.Instructions", _result?.SnapshotLocation ?? Dash, _result?.RecoveryError?.Message ?? Dash) : "";
    /// <summary>Text for an interrupted change found at start.</summary>
    public string InterruptedText => _interrupted is { } m ? Loc.Format("Display.Interrupted", m.Description, m.StartedAtUtc.ToLocalTime().ToString("g", Loc.Culture)) : "";
    /// <summary>True when a change was interrupted by the app stopping.</summary>
    public bool HasInterrupted => _interrupted is not null && !HasPending;

    /// <summary>True while a command is running.</summary>
    public bool IsBusy => _busy;

    // ---- operations ---------------------------------------------------------------------------------------------

    private async Task StartAsync()
    {
        try
        {
            await RefreshAsync().ConfigureAwait(false);
            var marker = await _service.GetInterruptedChangeAsync().ConfigureAwait(false);
            Post(() => { _interrupted = marker; OnPropertyChanged(nameof(InterruptedText)); OnPropertyChanged(nameof(HasInterrupted)); RestoreInterruptedCommand.RaiseCanExecuteChanged(); });
        }
        catch (Exception ex) { _log.Add(OperationLevel.Error, "Display", "Reading the displays failed.", ex.ToString()); }
    }

    /// <summary>Reads the displays (read-only) and refreshes every list.</summary>
    public async Task RefreshAsync()
    {
        var result = await _service.DiscoverAsync().ConfigureAwait(false);
        Post(() =>
        {
            if (result.TryGetValue(out var list, out var error)) { _displays = list; ReadError = ""; }
            else { _displays = []; ReadError = error?.Message ?? ""; }
            RebuildDisplays();
        });
    }

    private void RebuildDisplays()
    {
        var keep = _selectedDisplay?.Identity;
        _suppress = true;
        try
        {
            DisplayItems.Clear();
            var monitorGdi = _session.State.Mode?.GdiDeviceName;
            foreach (var d in _displays) DisplayItems.Add(ToItem(d, monitorGdi));
            _selectedDisplay = (keep is null ? null : DisplayItems.FirstOrDefault(i => i.Identity.Matches(keep)))
                ?? DisplayItems.FirstOrDefault(i => monitorGdi is not null && string.Equals(i.Identity.GdiDeviceName, monitorGdi, StringComparison.OrdinalIgnoreCase))
                ?? DisplayItems.FirstOrDefault(i => i.IsPrimary) ?? DisplayItems.FirstOrDefault();
        }
        finally { _suppress = false; }
        OnPropertyChanged(nameof(SelectedDisplay));
        OnPropertyChanged(nameof(HasDisplays));
        OnPropertyChanged(nameof(ReadError));
        OnPropertyChanged(nameof(HasReadError));
        RebuildChoices();
    }

    private DisplayItem ToItem(DisplayDescriptor d, string? monitorGdi)
    {
        var name = d.Identity.FriendlyName ?? d.Identity.HardwareId ?? Loc["Monitor.Unknown"];
        var parts = new List<string> { d.Identity.GdiDeviceName };
        if (d.Identity.HardwareId is { } hw) parts.Add(hw);
        if (d.Connection != DisplayOutputTechnology.Unknown) parts.Add(Loc[$"Output.{d.Connection}"]);
        parts.Add(d.EffectiveResolution.ToString());
        var isAoc = monitorGdi is not null && string.Equals(d.Identity.GdiDeviceName, monitorGdi, StringComparison.OrdinalIgnoreCase);
        return new DisplayItem(d.Identity, isAoc ? $"{name} ★" : name, string.Join(" · ", parts),
            d.IsActive ? Loc["Display.Status.Active"] : Loc["Display.Status.Inactive"], d.IsPrimary, d.IsActive, d.IsActive ? Tone.Good : Tone.Warning);
    }

    private void RebuildChoices()
    {
        var d = Current;
        _suppress = true;
        try
        {
            Resolutions.Clear();
            Orientations.Clear();
            if (d is not null)
            {
                foreach (var r in d.Modes.Select(m => m.Resolution).Distinct().OrderByDescending(r => (long)r.Width * r.Height).ThenByDescending(r => r.Width))
                    Resolutions.Add(new(r, r.ToString()));
                foreach (var o in new[] { DisplayOrientation.Landscape, DisplayOrientation.Portrait, DisplayOrientation.LandscapeFlipped, DisplayOrientation.PortraitFlipped })
                    Orientations.Add(new(o, Loc[$"Orientation.{o}"]));
            }
            _selectedResolution = d is null ? null : Resolutions.FirstOrDefault(r => r.Value == d.Current.Resolution);
            _selectedOrientation = d is null ? null : Orientations.FirstOrDefault(o => o.Value == d.Orientation);
        }
        finally { _suppress = false; }
        RebuildRates();
        OnPropertyChanged(nameof(SelectedResolution));
        OnPropertyChanged(nameof(SelectedOrientation));
        foreach (var n in new[] { nameof(CurrentResolution), nameof(CurrentRefreshRate), nameof(CurrentOrientation), nameof(ScalingText), nameof(DpiText),
                     nameof(ConnectionText), nameof(Cs2Text), nameof(HasPending), nameof(PendingNewText), nameof(PendingPreviousText), nameof(HasInterrupted),
                     nameof(InterruptedText), nameof(StatusText), nameof(StatusTone), nameof(HasStatus), nameof(RecoveryFailed), nameof(RecoveryText) })
            OnPropertyChanged(n);
        RaiseCanExecute();
    }

    private void RebuildRates()
    {
        var d = Current;
        _suppress = true;
        try
        {
            RefreshRates.Clear();
            if (d is not null && _selectedResolution is { } res)
            {
                foreach (var m in d.Modes.Where(m => m.Resolution == res.Value).OrderByDescending(m => m.RefreshRate).ThenBy(m => m.Interlaced))
                    if (!RefreshRates.Any(x => x.Value == m.RefreshRate)) RefreshRates.Add(new(m.RefreshRate, RateText(m.RefreshRate, m.Interlaced)));
            }
            _selectedRate = d is null ? null : RefreshRates.FirstOrDefault(r => r.Value.SameNominal(d.CurrentRefreshRate)) ?? RefreshRates.FirstOrDefault();
        }
        finally { _suppress = false; }
        OnPropertyChanged(nameof(SelectedRefreshRate));
        RaiseCanExecute();
    }

    private bool CanApply() => Current is { IsActive: true } && !HasPending;

    private void RaiseCanExecute()
    {
        ApplyResolutionCommand.RaiseCanExecuteChanged();
        ApplyRefreshRateCommand.RaiseCanExecuteChanged();
        ApplyOrientationCommand.RaiseCanExecuteChanged();
        KeepCommand.RaiseCanExecuteChanged();
        RevertCommand.RaiseCanExecuteChanged();
        SelectCs2Command.RaiseCanExecuteChanged();
        RestoreInterruptedCommand.RaiseCanExecuteChanged();
    }

    /// <summary>Builds the request for one Apply button. Only the section's own value is taken from the pickers.</summary>
    private DisplayModeRequest? Build(bool resolution = false, bool rate = false, bool orientation = false)
    {
        var d = Current;
        if (d is null) return null;
        var size = resolution && _selectedResolution is { } r ? r.Value : d.Current.Resolution;
        var orient = orientation && _selectedOrientation is { } o ? o.Value : d.Orientation;
        RefreshRate hz;
        if (rate && _selectedRate is { } sr) hz = sr.Value;
        else if (resolution && size != d.Current.Resolution && _selectedRate is { } keepRate && d.Modes.Any(m => m.Resolution == size && m.RefreshRate == keepRate.Value)) hz = keepRate.Value;
        else if (resolution && size != d.Current.Resolution)
            hz = d.Modes.Where(m => m.Resolution == size && !m.Interlaced).Select(m => m.RefreshRate).DefaultIfEmpty(d.Current.RefreshRate).Max();
        else hz = d.Current.RefreshRate;
        var interlaced = d.Modes.Any(m => m.Resolution == size && m.RefreshRate == hz && m.Interlaced) && !d.Modes.Any(m => m.Resolution == size && m.RefreshRate == hz && !m.Interlaced);
        return new DisplayModeRequest(d.Identity, new DisplayMode(size.Width, size.Height, hz, d.Current.BitsPerPixel, interlaced), orient);
    }

    /// <summary>Applies a request through the transactional service (used by the Apply commands and by tests).</summary>
    public async Task ApplyAsync(DisplayModeRequest? request)
    {
        if (request is null) return;
        SetBusy(true);
        try
        {
            var result = await _service.ApplyAsync(request).ConfigureAwait(false);
            Post(() => Show(result));
        }
        finally { Post(() => SetBusy(false)); }
    }

    private async Task KeepAsync() => Post2(await _service.KeepAsync().ConfigureAwait(false));
    private async Task RevertAsync() => Post2(await _service.RevertAsync().ConfigureAwait(false));

    private async Task RestoreInterruptedAsync()
    {
        var result = await _service.RestoreInterruptedChangeAsync().ConfigureAwait(false);
        Post(() =>
        {
            Show(result);
            if (result.Status != DisplayChangeStatus.RecoveryFailed) _interrupted = null;
            OnPropertyChanged(nameof(HasInterrupted));
        });
        await RefreshAsync().ConfigureAwait(false);
    }

    private void Post2(DisplayChangeResult result)
    {
        Post(() => Show(result));
        _ = RefreshAsync();
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        OnPropertyChanged(nameof(IsBusy));
        RaiseCanExecute();
    }

    private void OnPendingChanged()
    {
        var pending = _service.Pending;
        // The countdown ended on its own (timeout, disconnection): report what the service did.
        if (pending is null && _lastPending is not null && _service.LastBackgroundResult is { } bg && _result != bg) { Show(bg); _ = RefreshAsync(); }
        _lastPending = pending;
        foreach (var n in new[] { nameof(HasPending), nameof(PendingNewText), nameof(PendingPreviousText), nameof(RemainingText), nameof(RemainingFraction), nameof(HasInterrupted) })
            OnPropertyChanged(n);
        RaiseCanExecute();
    }

    private void Show(DisplayChangeResult result)
    {
        _result = result;
        var (key, tone) = result.Status switch
        {
            DisplayChangeStatus.PendingConfirmation => ("Display.Result.Pending", Tone.Warning),
            DisplayChangeStatus.Confirmed => (result.NotPersisted ? "Display.Result.ConfirmedSession" : "Display.Result.Confirmed", result.NotPersisted ? Tone.Warning : Tone.Good),
            DisplayChangeStatus.Rejected => ("Display.Result.Rejected", Tone.Warning),
            DisplayChangeStatus.NoChange => ("Display.Result.NoChange", Tone.Neutral),
            DisplayChangeStatus.NativeFailure => ("Display.Result.NativeFailure", Tone.Bad),
            DisplayChangeStatus.VerificationFailed => ("Display.Result.VerificationFailed", Tone.Bad),
            DisplayChangeStatus.Reverted => ("Display.Result.Reverted", Tone.Good),
            DisplayChangeStatus.RevertedByTimeout => ("Display.Result.Timeout", Tone.Warning),
            DisplayChangeStatus.DisplayDisconnected => ("Display.Result.Disconnected", Tone.Warning),
            DisplayChangeStatus.Cancelled => ("Display.Result.Cancelled", Tone.Warning),
            _ => ("Display.Result.RecoveryFailed", Tone.Bad),
        };
        var detail = result.Validation is { IsValid: false } v ? v.Message : result.Error?.Message ?? "";
        StatusText = detail.Length > 0 && result.Status is not (DisplayChangeStatus.Confirmed or DisplayChangeStatus.Reverted)
            ? $"{Loc[key]} {detail}" : Loc[key];
        StatusTone = tone;
        if (!result.IsSafe || result.Status is DisplayChangeStatus.NativeFailure or DisplayChangeStatus.VerificationFailed)
            _log.Add(OperationLevel.Error, "Display", StatusText, result.SnapshotLocation ?? "");
        foreach (var n in new[] { nameof(StatusText), nameof(StatusTone), nameof(HasStatus), nameof(RecoveryFailed), nameof(RecoveryText) })
            OnPropertyChanged(n);
    }

    private void SelectCs2()
    {
        if (Cs2 is not { } c) return;
        _suppress = true;
        try { _selectedResolution = Resolutions.FirstOrDefault(r => r.Value == c.Resolution); }
        finally { _suppress = false; }
        OnPropertyChanged(nameof(SelectedResolution));
        RebuildRates();
        _suppress = true;
        try { _selectedRate = RefreshRates.FirstOrDefault(r => r.Value == c.Rate); }
        finally { _suppress = false; }
        OnPropertyChanged(nameof(SelectedRefreshRate));
    }

    /// <summary>The overlay is shown by the window; it needs the page itself.</summary>
    public DisplayViewModel Self => this;
}

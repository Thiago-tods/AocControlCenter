using System.Collections.ObjectModel;
using AocControlCenter.App.Localization;
using AocControlCenter.App.Mvvm;
using AocControlCenter.App.Services;
using AocControlCenter.Core.Settings;
using AocControlCenter.Core.Vcp;

namespace AocControlCenter.App.ViewModels;

/// <summary>One selectable value of a discrete feature. It exists only when the monitor listed the value.</summary>
public sealed class DiscreteOption : ObservableObject
{
    private readonly Action<byte> _picked;
    private bool _isSelected;
    private string _label;
    private bool _isCurrent;

    /// <summary>Creates the option.</summary>
    public DiscreteOption(byte value, string label, Action<byte> picked)
    {
        Value = value;
        _label = label;
        _picked = picked;
        PickCommand = new RelayCommand(() => _picked(Value));
    }

    /// <summary>The VCP value.</summary>
    public byte Value { get; }

    /// <summary>Hex form, for example <c>0x11</c>.</summary>
    public string ValueHex => $"0x{Value:X2}";

    /// <summary>Displayed name.</summary>
    public string Label { get => _label; set => SetField(ref _label, value); }

    /// <summary>For radio-style lists: set by the user's click, which asks the owner to pick this value.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set { if (SetField(ref _isSelected, value) && value) _picked(Value); }
    }

    /// <summary>True when the monitor reports this value as active.</summary>
    public bool IsCurrent { get => _isCurrent; set => SetField(ref _isCurrent, value); }

    /// <summary>For button-style lists.</summary>
    public RelayCommand PickCommand { get; }

    /// <summary>Marks the option as selected without asking the owner to pick it.</summary>
    public void SetSelectedSilently(bool value) { _isSelected = value; OnPropertyChanged(nameof(IsSelected)); }
}

/// <summary>
/// Shared logic of the color-preset and input-source controls: options come only from what the monitor listed,
/// the current value comes from the monitor, and everything is unavailable unless support was confirmed.
/// </summary>
public abstract class DiscreteFeatureViewModel : ObservableObject, IDisposable
{
    private readonly byte _code;
    private SliderState _state = SliderState.Unavailable;
    private bool _available;
    private Tone _tone = Tone.Neutral;
    private string _statusText = "";
    private string _detail = "";
    private string _unavailableKey = "Slider.Unavailable.NoMonitor";
    private VcpFeature? _capability;
    private byte? _current;
    private string _optionSignature = "";

    /// <summary>Creates the view model and reads the session's current state (never writes).</summary>
    protected DiscreteFeatureViewModel(WritableFeature feature, IMonitorSession session, ILocalizer loc, OperationLog log)
    {
        Feature = feature;
        Session = session;
        Loc = loc;
        Log = log;
        _code = WritableFeatures.GetCode(feature);
        Session.StateChanged += OnSessionChanged;
        Loc.CultureChanged += OnCultureChanged;
    }

    /// <summary>Finishes construction in derived classes (virtual calls are not safe inside this constructor).</summary>
    protected void Initialize() => OnSessionChanged(null, EventArgs.Empty);

    /// <summary>The feature.</summary>
    public WritableFeature Feature { get; }

    /// <summary>The session.</summary>
    protected IMonitorSession Session { get; }

    /// <summary>Localizer.</summary>
    protected ILocalizer Loc { get; }

    /// <summary>Operation log.</summary>
    protected OperationLog Log { get; }

    /// <summary>Selectable values, as listed by the monitor.</summary>
    public ObservableCollection<DiscreteOption> Options { get; } = [];

    /// <summary>The active value reported by the monitor, when readable.</summary>
    public byte? CurrentValue => _current;

    /// <summary>Name of the active value.</summary>
    public string CurrentText => !_available ? "—" : _current is { } c ? Describe(c) : "—";

    /// <summary>True when the monitor is connected and confirmed this feature, so the control can be used.</summary>
    public bool IsAvailable => _available;

    /// <summary>True while a write is running.</summary>
    public bool IsBusy => _state == SliderState.Applying;

    /// <summary>True when the options can be clicked.</summary>
    public bool CanPick => _available && !IsBusy;

    /// <summary>State in the write cycle.</summary>
    public SliderState State
    {
        get => _state;
        protected set
        {
            if (!SetField(ref _state, value)) return;
            OnPropertyChanged(nameof(IsBusy));
            OnPropertyChanged(nameof(CanPick));
        }
    }

    /// <summary>Localized status line.</summary>
    public string StatusText { get => _statusText; protected set => SetField(ref _statusText, value); }

    /// <summary>Tone of the status line.</summary>
    public Tone Tone { get => _tone; protected set => SetField(ref _tone, value); }

    /// <summary>Technical details (native error code) of the last failure.</summary>
    public string Detail { get => _detail; protected set => SetField(ref _detail, value); }

    /// <summary>Why the control is unavailable (localized).</summary>
    public string UnavailableReason => Loc[_unavailableKey];

    /// <summary>Capability indicator, for example "Supported · Readable".</summary>
    public string CapabilityText => _capability is null
        ? Loc["Support.Unknown"]
        : $"{Loc[$"Support.{_capability.Support}"]} · {Loc[$"Read.{_capability.ReadStatus}"]}";

    /// <summary>Tone of the capability indicator.</summary>
    public Tone CapabilityTone => _capability is { Support: FeatureSupport.Supported, ReadStatus: VcpReadStatus.Readable } ? Tone.Good
        : _capability is { Support: FeatureSupport.Unsupported } ? Tone.Neutral : Tone.Warning;

    /// <summary>Name of a value, for example "HDMI-1". Unknown values show their code, never a guess.</summary>
    public abstract string Describe(byte value);

    /// <summary>Called when the user picks an option.</summary>
    protected abstract void OnOptionPicked(byte value);

    /// <summary>Called after the options or current value changed from the monitor (not from the user).</summary>
    protected virtual void OnMonitorStateApplied() { }

    private void OnCultureChanged(object? sender, EventArgs e)
    {
        foreach (var o in Options) o.Label = Describe(o.Value);
        OnPropertyChanged(string.Empty);
    }

    private void OnSessionChanged(object? sender, EventArgs e)
    {
        var state = Session.State;
        _capability = state.Feature(_code);

        string? why = null;
        if (state.Status != ConnectionStatus.Connected) why = "Slider.Unavailable.NoMonitor";
        else if (_capability is null || _capability.Support == FeatureSupport.Unknown) why = "Slider.Unavailable.Unknown";
        else if (_capability.Support == FeatureSupport.Unsupported) why = "Slider.Unavailable.NotSupported";
        else if (_capability.ReadStatus != VcpReadStatus.Readable || state.Reading(_code) is null) why = "Slider.Unavailable.Unreadable";
        else if (_capability.SupportedValues.Count == 0) why = "Discrete.NoOptions";

        if (why is not null)
        {
            _unavailableKey = why;
            _available = false;
            _current = null;
            foreach (var o in Options) { o.IsCurrent = false; o.SetSelectedSilently(false); }
            // A running write keeps its progress text: the monitor may vanish during an input switch.
            if (_state != SliderState.Applying)
            {
                StatusText = "";
                Tone = Tone.Neutral;
                Detail = "";
                State = SliderState.Unavailable;
            }
            OnPropertyChanged(nameof(UnavailableReason));
        }
        else
        {
            // Only values the monitor listed become options.
            var values = _capability!.SupportedValues.Select(v => v.Value).Distinct().ToList();
            var signature = string.Join(",", values);
            if (signature != _optionSignature)
            {
                _optionSignature = signature;
                Options.Clear();
                foreach (var v in values) Options.Add(new DiscreteOption(v, Describe(v), PickedByUser));
            }
            _available = true;
            if (_state == SliderState.Unavailable) State = SliderState.Idle;
            _current = (byte)(state.Reading(_code)!.Current & 0xFF);
            SyncSelection();
        }
        OnPropertyChanged(nameof(IsAvailable));
        OnPropertyChanged(nameof(CanPick));
        OnPropertyChanged(nameof(CurrentValue));
        OnPropertyChanged(nameof(CurrentText));
        OnPropertyChanged(nameof(CapabilityText));
        OnPropertyChanged(nameof(CapabilityTone));
        OnMonitorStateApplied();
    }

    /// <summary>Marks the option that matches the monitor's reported value.</summary>
    protected void SyncSelection()
    {
        foreach (var o in Options)
        {
            var on = _current == o.Value;
            o.IsCurrent = on;
            o.SetSelectedSilently(on);
        }
        OnPropertyChanged(nameof(CurrentText));
    }

    /// <summary>Records a value the monitor confirmed.</summary>
    protected void SetCurrent(byte value)
    {
        _current = value;
        OnPropertyChanged(nameof(CurrentValue));
        SyncSelection();
    }

    private void PickedByUser(byte value)
    {
        if (!CanPick || _current == value)
        {
            SyncSelection(); // a click that cannot be acted on must not leave the radio on the wrong option
            return;
        }
        OnOptionPicked(value);
    }

    /// <summary>Sets the status line.</summary>
    protected void SetStatus(SliderState state, Tone tone, string text, string detail)
    {
        State = state;
        Tone = tone;
        StatusText = text;
        Detail = detail;
    }

    /// <summary>Detaches from the session.</summary>
    public virtual void Dispose()
    {
        Session.StateChanged -= OnSessionChanged;
        Loc.CultureChanged -= OnCultureChanged;
    }
}

/// <summary>
/// Color temperature preset (VCP 0x14). The list shows only presets the monitor confirmed in its capabilities.
/// Picking one never writes: it asks for confirmation first, and only the confirmation sends the command. Success is
/// shown only after the monitor reports the new preset; a monitor that refuses (DDC/CI bus error) is reported as such.
/// </summary>
public sealed class PresetViewModel : DiscreteFeatureViewModel
{
    private DiscreteOption? _pending;
    private bool _isConfirming;

    /// <summary>Creates the preset control.</summary>
    public PresetViewModel(IMonitorSession session, ILocalizer loc, OperationLog log)
        : base(WritableFeature.ColorPreset, session, loc, log)
    {
        ConfirmCommand = new AsyncRelayCommand(ConfirmAsync, ReportError, () => _pending is not null && !IsBusy);
        CancelCommand = new RelayCommand(Cancel, () => _isConfirming && !IsBusy);
        Initialize();
    }

    /// <summary>Sends the change. Enabled only while a confirmation is showing.</summary>
    public AsyncRelayCommand ConfirmCommand { get; }

    /// <summary>Dismisses the confirmation without sending anything.</summary>
    public RelayCommand CancelCommand { get; }

    /// <summary>True while the confirmation is showing.</summary>
    public bool IsConfirming { get => _isConfirming; private set => SetField(ref _isConfirming, value); }

    /// <summary>The preset waiting for confirmation.</summary>
    public DiscreteOption? Pending => _pending;

    /// <summary>Confirmation heading.</summary>
    public string ConfirmTitle => Loc["Preset.ConfirmTitle"];

    /// <summary>Confirmation explanation.</summary>
    public string ConfirmBody => _pending is null ? "" : Loc.Format("Preset.ConfirmBody", _pending.Label);

    /// <summary>Label of the confirm button.</summary>
    public string ConfirmButton => _pending is null ? "" : Loc.Format("Preset.ConfirmYes", _pending.Label);

    /// <inheritdoc />
    public override string Describe(byte value) => value switch
    {
        0x02 => Loc["Preset.Native"],
        0x0B or 0x0C or 0x0D => Loc.Format("Preset.User", value - 0x0A),
        _ => VcpInterpreter.DescribeValue(0x14, value) ?? Loc.Format("Value.UnknownCode", value),
    };

    /// <inheritdoc />
    protected override void OnOptionPicked(byte value)
    {
        // Never write from a click. Ask first.
        _pending = Options.FirstOrDefault(o => o.Value == value);
        IsConfirming = _pending is not null;
        Detail = "";
        RaisePending();
        SyncSelection();
    }

    /// <inheritdoc />
    protected override void OnMonitorStateApplied()
    {
        if (_isConfirming && (!IsAvailable || (_pending is not null && Options.All(o => o.Value != _pending.Value)))) Cancel();
        ConfirmCommand.RaiseCanExecuteChanged();
        CancelCommand.RaiseCanExecuteChanged();
    }

    /// <summary>Dismisses the confirmation.</summary>
    public void Cancel()
    {
        _pending = null;
        IsConfirming = false;
        RaisePending();
    }

    private void RaisePending()
    {
        OnPropertyChanged(nameof(Pending));
        OnPropertyChanged(nameof(ConfirmBody));
        OnPropertyChanged(nameof(ConfirmButton));
        OnPropertyChanged(nameof(ConfirmTitle));
        ConfirmCommand.RaiseCanExecuteChanged();
        CancelCommand.RaiseCanExecuteChanged();
    }

    private void ReportError(Exception ex)
    {
        Log.Add(OperationLevel.Error, "UI", "Preset change crashed.", ex.ToString());
        SetStatus(SliderState.Failed, Tone.Bad, Loc["Slider.UnexpectedError"], $"{ex.GetType().Name}: {ex.Message}");
        SyncSelection();
    }

    private async Task ConfirmAsync()
    {
        if (_pending is not { } target || !CanPick) return;
        IsConfirming = false;
        var value = target.Value;
        // The only call that can change the preset, and only with the user's confirmation.
        try { await ApplyConfirmedAsync(value); }
        finally
        {
            _pending = null;
            RaisePending();
        }
    }

    private async Task ApplyConfirmedAsync(byte value)
    {
        try
        {
            SetStatus(SliderState.Applying, Tone.Neutral, Loc["Slider.Applying"], "");
            var result = await Session.ApplyPresetAsync(value, userConfirmed: true);
            switch (result.Status)
            {
                case FeatureWriteStatus.Applied:
                    SetCurrent((byte)(result.ReadBack ?? value));
                    SetStatus(SliderState.Verified, Tone.Good, Loc.Format("Preset.Verified", Describe((byte)(result.ReadBack ?? value))), "");
                    break;
                case FeatureWriteStatus.NoChange:
                    SetStatus(SliderState.Verified, Tone.Good, Loc.Format("Preset.AlreadyAt", Describe(value)), "");
                    break;
                case FeatureWriteStatus.AppliedUnverified:
                    if (result.ReadBack is { } back) SetCurrent((byte)back);
                    SetStatus(SliderState.Unverified, Tone.Warning,
                        result.ReadBack is { } v ? Loc.Format("Preset.UnverifiedMismatch", Describe(value), Describe((byte)v)) : Loc["Preset.UnverifiedNoReadback"],
                        result.Error?.ToString() ?? "");
                    break;
                case FeatureWriteStatus.WriteFailed when result.FailureKind == WriteFailureKind.DeviceBus:
                    SetStatus(SliderState.Failed, Tone.Bad, DeviceRejectedText(value, result), result.Error?.ToString() ?? result.Message);
                    break;
                case FeatureWriteStatus.WriteFailed:
                    SetStatus(SliderState.Failed, Tone.Bad, Loc["Slider.WriteFailed"], result.Error?.ToString() ?? result.Message);
                    break;
                case FeatureWriteStatus.Rejected:
                    SetStatus(SliderState.Failed, Tone.Bad, Loc[$"Reject.{result.Rejection}"], result.Error?.ToString() ?? result.Message);
                    break;
                default:
                    SetStatus(SliderState.Failed, Tone.Bad, Loc["Slider.UnexpectedError"], result.Message);
                    break;
            }
        }
        catch (Exception ex)
        {
            SetStatus(SliderState.Failed, Tone.Bad, Loc["Slider.UnexpectedError"], $"{ex.GetType().Name}: {ex.Message}");
            Log.Add(OperationLevel.Error, "UI", "Preset write crashed.", ex.ToString());
        }
        finally { SyncSelection(); }
    }

    // After a refused command: say whether the monitor still shows what it showed before (the usual case) or not.
    private string DeviceRejectedText(byte requested, FeatureWriteResult r)
    {
        var wanted = Describe(requested);
        if (r.ValueAfterFailure is not { } now) return Loc.Format("Preset.DeviceRejectedUnknown", wanted);
        var shown = Describe((byte)(now & 0xFF));
        return r.Previous is { } before && (before & 0xFF) == (now & 0xFF)
            ? Loc.Format("Preset.DeviceRejectedUnchanged", wanted, shown)
            : Loc.Format("Preset.DeviceRejectedChanged", wanted, shown);
    }
}

/// <summary>
/// Input source (VCP 0x60). Picking an input never switches it: it asks for confirmation first, explains the risk,
/// and only the confirmation sends the command. After a switch the monitor may disappear for a while; the result is
/// reported only when the monitor itself confirms the input.
/// </summary>
public sealed class InputSourceViewModel : DiscreteFeatureViewModel
{
    private DiscreteOption? _pending;
    private bool _isConfirming;
    private string _progressText = "";

    /// <summary>Creates the input control.</summary>
    public InputSourceViewModel(IMonitorSession session, ILocalizer loc, OperationLog log) : base(WritableFeature.InputSource, session, loc, log)
    {
        ConfirmCommand = new AsyncRelayCommand(ConfirmAsync, ReportError, () => _pending is not null && !IsBusy);
        CancelCommand = new RelayCommand(Cancel, () => _isConfirming && !IsBusy);
        Initialize();
    }

    /// <summary>Sends the switch. Enabled only while a confirmation is showing.</summary>
    public AsyncRelayCommand ConfirmCommand { get; }

    /// <summary>Dismisses the confirmation without sending anything.</summary>
    public RelayCommand CancelCommand { get; }

    /// <summary>True while the confirmation is showing.</summary>
    public bool IsConfirming { get => _isConfirming; private set { if (SetField(ref _isConfirming, value)) { OnPropertyChanged(nameof(ConfirmTitle)); } } }

    /// <summary>The input waiting for confirmation.</summary>
    public DiscreteOption? Pending => _pending;

    /// <summary>Confirmation heading.</summary>
    public string ConfirmTitle => Loc["Input.ConfirmTitle"];

    /// <summary>Confirmation explanation: the display may blank or disconnect.</summary>
    public string ConfirmBody => _pending is null ? "" : Loc.Format("Input.ConfirmBody", _pending.Label);

    /// <summary>Label of the confirm button.</summary>
    public string ConfirmButton => _pending is null ? "" : Loc.Format("Input.ConfirmYes", _pending.Label);

    /// <summary>Progress while switching or waiting for the monitor to answer.</summary>
    public string ProgressText { get => _progressText; private set => SetField(ref _progressText, value); }

    /// <inheritdoc />
    public override string Describe(byte value) =>
        VcpInterpreter.DescribeValue(0x60, value) ?? Loc.Format("Value.UnknownCode", value);

    /// <inheritdoc />
    protected override void OnOptionPicked(byte value)
    {
        // Never switch from a click. Ask first.
        _pending = Options.FirstOrDefault(o => o.Value == value);
        IsConfirming = _pending is not null;
        Detail = "";
        OnPropertyChanged(nameof(Pending));
        OnPropertyChanged(nameof(ConfirmBody));
        OnPropertyChanged(nameof(ConfirmButton));
        ConfirmCommand.RaiseCanExecuteChanged();
        CancelCommand.RaiseCanExecuteChanged();
        SyncSelection();
    }

    /// <inheritdoc />
    protected override void OnMonitorStateApplied()
    {
        // If the monitor went away or its input list changed while asking, the question no longer applies.
        if (_isConfirming && (!IsAvailable || (_pending is not null && Options.All(o => o.Value != _pending.Value)))) Cancel();
        ConfirmCommand.RaiseCanExecuteChanged();
        CancelCommand.RaiseCanExecuteChanged();
    }

    /// <summary>Dismisses the confirmation.</summary>
    public void Cancel()
    {
        _pending = null;
        IsConfirming = false;
        OnPropertyChanged(nameof(Pending));
        OnPropertyChanged(nameof(ConfirmBody));
        OnPropertyChanged(nameof(ConfirmButton));
        ConfirmCommand.RaiseCanExecuteChanged();
        CancelCommand.RaiseCanExecuteChanged();
    }

    private async Task ConfirmAsync()
    {
        if (_pending is not { } target || !CanPick) return;
        var label = target.Label;
        IsConfirming = false;
        SetStatus(SliderState.Applying, Tone.Neutral, Loc.Format("Input.Switching", label), "");
        ProgressText = Loc["Input.Waiting"];
        InputSwitchResult result;
        try
        {
            // The only call that can switch the input, and only with the user's confirmation.
            result = await Session.SwitchInputAsync(target.Value, userConfirmed: true);
        }
        finally
        {
            ProgressText = "";
            _pending = null;
            OnPropertyChanged(nameof(Pending));
            ConfirmCommand.RaiseCanExecuteChanged();
            CancelCommand.RaiseCanExecuteChanged();
        }

        var observed = result.Observed is { } o ? Describe((byte)o) : "";
        var detail = result.Write?.Error?.ToString() ?? "";
        switch (result.Outcome)
        {
            case InputSwitchOutcome.Confirmed:
            case InputSwitchOutcome.ConfirmedAfterReconnect:
                SetCurrent(result.Requested);
                SetStatus(SliderState.Verified, Tone.Good,
                    Loc.Format(result.Outcome == InputSwitchOutcome.Confirmed ? "Input.Confirmed" : "Input.ConfirmedAfterReconnect", label), "");
                break;
            case InputSwitchOutcome.AlreadyActive:
                SetStatus(SliderState.Verified, Tone.Good, Loc.Format("Input.Already", label), "");
                break;
            case InputSwitchOutcome.MismatchAfterReconnect:
                SetStatus(SliderState.Unverified, Tone.Warning, Loc.Format("Input.Mismatch", label, observed), detail);
                break;
            case InputSwitchOutcome.NoResponse:
                SetStatus(SliderState.Unverified, Tone.Warning,
                    Loc.Format("Input.NoResponse", (int)result.Elapsed.TotalSeconds, label), detail);
                break;
            case InputSwitchOutcome.Failed:
                SetStatus(SliderState.Failed, Tone.Bad, Loc["Input.Failed"], result.Write?.Error?.ToString() ?? result.Write?.Message ?? "");
                break;
            case InputSwitchOutcome.Rejected:
                SetStatus(SliderState.Failed, Tone.Bad, Loc[$"Reject.{result.Write?.Rejection ?? WriteRejection.MonitorNotFound}"], result.Write?.Message ?? "");
                break;
            default:
                SetStatus(SliderState.Failed, Tone.Bad, Loc["Slider.UnexpectedError"], result.Outcome.ToString());
                break;
        }
        SyncSelection();
    }

    private void ReportError(Exception ex)
    {
        Log.Add(OperationLevel.Error, "UI", "Input switch crashed.", ex.ToString());
        SetStatus(SliderState.Failed, Tone.Bad, Loc["Slider.UnexpectedError"], $"{ex.GetType().Name}: {ex.Message}");
        ProgressText = "";
        SyncSelection();
    }
}

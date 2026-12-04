using AocControlCenter.App.Localization;
using AocControlCenter.App.Mvvm;
using AocControlCenter.App.Services;
using AocControlCenter.Core.Settings;
using AocControlCenter.Core.Vcp;

namespace AocControlCenter.App.ViewModels;

/// <summary>Visual tone of a status.</summary>
public enum Tone
{
    /// <summary>Plain.</summary>
    Neutral,
    /// <summary>Success or healthy.</summary>
    Good,
    /// <summary>Needs attention.</summary>
    Warning,
    /// <summary>Failure.</summary>
    Bad,
}

/// <summary>Where a slider is in its write cycle.</summary>
public enum SliderState
{
    /// <summary>The control cannot be used; see <see cref="FeatureSliderViewModel.UnavailableReason"/>.</summary>
    Unavailable,
    /// <summary>Showing the monitor's value; nothing pending.</summary>
    Idle,
    /// <summary>The user moved the slider; waiting for them to stop before writing.</summary>
    Pending,
    /// <summary>A write and its verification are running.</summary>
    Applying,
    /// <summary>The value was written and read back correctly (or already matched).</summary>
    Verified,
    /// <summary>The write was accepted but could not be verified.</summary>
    Unverified,
    /// <summary>The write was rejected or failed; the slider shows the last confirmed value again.</summary>
    Failed,
}

/// <summary>
/// A slider for a continuous feature: brightness, contrast or an RGB gain. Changes are debounced, coalesced to the latest value, and written one at a time through
/// <see cref="IMonitorSession"/>. Success is shown only after the read-back confirmed the value. Setting the value from
/// hardware readings never triggers a write.
/// </summary>
public sealed class FeatureSliderViewModel : ObservableObject, IDisposable
{
    private readonly WritableFeature _feature;
    private readonly IMonitorSession _session;
    private readonly ILocalizer _loc;
    private readonly OperationLog _log;
    private readonly TimeSpan _debounce;
    private CancellationTokenSource? _debounceCts;
    private bool _suppress;
    private bool _writing;
    private double _value;
    private double _maximum = 100;
    private uint? _confirmed;
    private SliderState _state = SliderState.Unavailable;
    private string _detail = "";
    private string _unavailableKey = "Slider.Unavailable.NoMonitor";
    private Tone _tone = Tone.Neutral;
    private string _statusText = "";
    private VcpFeature? _capability;

    /// <summary>Creates the slider.</summary>
    public FeatureSliderViewModel(WritableFeature feature, IMonitorSession session, ILocalizer loc, OperationLog log, TimeSpan debounce)
    {
        _feature = feature;
        _session = session;
        _loc = loc;
        _log = log;
        _debounce = debounce;
        _session.StateChanged += OnSessionChanged;
        _loc.CultureChanged += (_, _) => { RebuildStatus(); OnPropertyChanged(string.Empty); };
        OnSessionChanged(null, EventArgs.Empty);
    }

    /// <summary>The feature this slider controls.</summary>
    public WritableFeature Feature => _feature;

    /// <summary>Localized title.</summary>
    public string Title => _loc[_feature switch
    {
        WritableFeature.Brightness => "Picture.Brightness",
        WritableFeature.Contrast => "Picture.Contrast",
        WritableFeature.RedGain => "Color.Red",
        WritableFeature.GreenGain => "Color.Green",
        WritableFeature.BlueGain => "Color.Blue",
        _ => throw new InvalidOperationException($"{_feature} is not a slider feature."),
    }];

    /// <summary>Glyph for the title (empty for color gains, which show a swatch instead).</summary>
    public string Glyph => _feature switch
    {
        WritableFeature.Brightness => "",
        WritableFeature.Contrast => "",
        _ => "",
    };

    /// <summary>Swatch color of an RGB gain, or null for other features. Semantic, so it does not follow the theme.</summary>
    public string? SwatchColor => _feature switch
    {
        WritableFeature.RedGain => "#EF4444",
        WritableFeature.GreenGain => "#22C55E",
        WritableFeature.BlueGain => "#3B82F6",
        _ => null,
    };

    /// <summary>True when <see cref="SwatchColor"/> is set.</summary>
    public bool HasSwatch => SwatchColor is not null;

    /// <summary>True when the title uses an icon glyph.</summary>
    public bool HasGlyph => Glyph.Length > 0;

    /// <summary>Slider value (what the user sees). Changing it from the UI schedules a debounced write.</summary>
    public double Value
    {
        get => _value;
        set
        {
            var clamped = Math.Clamp(Math.Round(value), 0, _maximum);
            if (!SetField(ref _value, clamped)) return;
            OnPropertyChanged(nameof(ValueText));
            if (!_suppress) OnUserChanged();
        }
    }

    /// <summary>Upper bound reported by the monitor.</summary>
    public double Maximum { get => _maximum; private set => SetField(ref _maximum, value); }

    /// <summary>Numeric display, for example <c>55 / 100</c>.</summary>
    public string ValueText => IsAvailable ? $"{(uint)_value} / {(uint)_maximum}" : "—";

    /// <summary>The value last confirmed by the monitor.</summary>
    public uint? ConfirmedValue => _confirmed;

    /// <summary>True when the user can move the slider.</summary>
    public bool IsAvailable => _state != SliderState.Unavailable;

    /// <summary>State in the write cycle.</summary>
    public SliderState State { get => _state; private set { if (SetField(ref _state, value)) { OnPropertyChanged(nameof(IsAvailable)); OnPropertyChanged(nameof(IsBusy)); OnPropertyChanged(nameof(ValueText)); } } }

    /// <summary>True while a write is running.</summary>
    public bool IsBusy => _state == SliderState.Applying;

    /// <summary>Localized status line.</summary>
    public string StatusText { get => _statusText; private set => SetField(ref _statusText, value); }

    /// <summary>Technical details (native error code) for the last failure.</summary>
    public string Detail { get => _detail; private set => SetField(ref _detail, value); }

    /// <summary>Tone of <see cref="StatusText"/>.</summary>
    public Tone Tone { get => _tone; private set => SetField(ref _tone, value); }

    /// <summary>Why the slider is unavailable (localized).</summary>
    public string UnavailableReason => _loc[_unavailableKey];

    /// <summary>Capability indicator, for example "Supported · Readable".</summary>
    public string CapabilityText => _capability is null
        ? _loc["Support.Unknown"]
        : $"{_loc[$"Support.{_capability.Support}"]} · {_loc[$"Read.{_capability.ReadStatus}"]}";

    /// <summary>Tone of the capability indicator.</summary>
    public Tone CapabilityTone => _capability is { Support: FeatureSupport.Supported, ReadStatus: VcpReadStatus.Readable } ? Tone.Good
        : _capability is { Support: FeatureSupport.Unsupported } ? Tone.Neutral : Tone.Warning;

    private void OnSessionChanged(object? sender, EventArgs e)
    {
        var state = _session.State;
        var code = WritableFeatures.GetCode(_feature);
        _capability = state.Feature(code);

        string? why = null;
        if (state.Status != ConnectionStatus.Connected) why = "Slider.Unavailable.NoMonitor";
        else if (_capability is null || _capability.Support == FeatureSupport.Unknown) why = "Slider.Unavailable.Unknown";
        else if (_capability.Support == FeatureSupport.Unsupported) why = "Slider.Unavailable.NotSupported";
        else if (_capability.ReadStatus != VcpReadStatus.Readable || state.Reading(code) is not { Maximum: > 0 }) why = "Slider.Unavailable.Unreadable";

        if (why is not null)
        {
            _unavailableKey = why;
            CancelPending();
            _confirmed = null;
            SetValueSilently(0);
            State = SliderState.Unavailable;
            StatusText = "";
            Tone = Tone.Neutral;
            OnPropertyChanged(nameof(UnavailableReason));
        }
        else
        {
            var reading = state.Reading(code)!;
            Maximum = reading.Maximum!.Value;
            _confirmed = reading.Current;
            // Never overwrite what the user is dragging or what is being written.
            if (_state is SliderState.Unavailable or SliderState.Idle or SliderState.Verified or SliderState.Unverified or SliderState.Failed
                && !_writing)
            {
                SetValueSilently(reading.Current);
                if (_state == SliderState.Unavailable) State = SliderState.Idle;
            }
        }
        OnPropertyChanged(nameof(CapabilityText));
        OnPropertyChanged(nameof(CapabilityTone));
        OnPropertyChanged(nameof(ConfirmedValue));
    }

    private void SetValueSilently(double v)
    {
        _suppress = true;
        try { Value = v; }
        finally { _suppress = false; }
    }

    private void CancelPending()
    {
        _debounceCts?.Cancel();
        _debounceCts = null;
    }

    private void OnUserChanged()
    {
        if (!IsAvailable) return;
        State = SliderState.Pending;
        Detail = "";
        RebuildStatus();
        CancelPending();
        var cts = _debounceCts = new CancellationTokenSource();
        _ = DebounceAsync(cts.Token);
    }

    private async Task DebounceAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(_debounce, token);
            await FlushAsync();
        }
        catch (OperationCanceledException) { /* a newer change replaced this one */ }
        catch (Exception ex)
        {
            Fail(_loc["Slider.UnexpectedError"], $"{ex.GetType().Name}: {ex.Message}");
            _log.Add(OperationLevel.Error, "UI", $"{_feature} write crashed.", ex.ToString());
        }
    }

    /// <summary>Writes the current value now (used by the debounce timer and by tests).</summary>
    public async Task FlushAsync()
    {
        if (_writing) return; // the running loop re-checks the value when its write finishes
        _writing = true;
        try
        {
            while (true)
            {
                var target = (uint)Math.Round(_value);
                if (_confirmed == target)
                {
                    State = SliderState.Idle;
                    RebuildStatus();
                    break;
                }

                State = SliderState.Applying;
                RebuildStatus();
                var result = await _session.WriteAsync(_feature, target);
                var failed = Apply(result, target);
                if (failed || (uint)Math.Round(_value) == target) break;
                // The user moved the slider during the write: coalesce to the latest value.
            }
        }
        finally { _writing = false; }
    }

    private bool Apply(FeatureWriteResult r, uint target)
    {
        switch (r.Status)
        {
            case FeatureWriteStatus.Applied:
                _confirmed = r.ReadBack;
                if ((uint)Math.Round(_value) == target && r.ReadBack is { } rb) SetValueSilently(rb);
                SetStatus(SliderState.Verified, Tone.Good, _loc.Format("Slider.Verified", r.ReadBack), "");
                return false;
            case FeatureWriteStatus.NoChange:
                _confirmed = r.Previous;
                SetStatus(SliderState.Verified, Tone.Good, _loc.Format("Slider.AlreadyAt", r.Previous), "");
                return false;
            case FeatureWriteStatus.AppliedUnverified:
                _confirmed = r.ReadBack ?? _confirmed;
                if (r.ReadBack is { } back) SetValueSilently(back);
                SetStatus(SliderState.Unverified, Tone.Warning,
                    r.ReadBack is { } v ? _loc.Format("Slider.UnverifiedMismatch", target, v) : _loc["Slider.UnverifiedNoReadback"],
                    r.Error?.ToString() ?? "");
                return true;
            case FeatureWriteStatus.WriteFailed:
                Fail(_loc["Slider.WriteFailed"], r.Error?.ToString() ?? r.Message);
                return true;
            case FeatureWriteStatus.Rejected:
                Fail(_loc[$"Reject.{r.Rejection}"], r.Error?.ToString() ?? r.Message);
                return true;
            default:
                Fail(_loc["Slider.UnexpectedError"], r.Message);
                return true;
        }
    }

    private void Fail(string text, string detail)
    {
        if (_confirmed is { } c) SetValueSilently(c);
        SetStatus(SliderState.Failed, Tone.Bad, text, detail);
    }

    private void SetStatus(SliderState state, Tone tone, string text, string detail)
    {
        State = state;
        Tone = tone;
        StatusText = text;
        Detail = detail;
    }

    private void RebuildStatus()
    {
        switch (_state)
        {
            case SliderState.Pending: Tone = Tone.Neutral; StatusText = _loc["Slider.Pending"]; break;
            case SliderState.Applying: Tone = Tone.Neutral; StatusText = _loc["Slider.Applying"]; break;
            case SliderState.Idle: Tone = Tone.Neutral; StatusText = ""; break;
        }
    }

    /// <summary>Cancels any pending write and detaches from the session.</summary>
    public void Dispose()
    {
        CancelPending();
        _session.StateChanged -= OnSessionChanged;
    }
}

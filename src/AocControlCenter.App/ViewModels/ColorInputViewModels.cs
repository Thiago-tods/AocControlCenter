using AocControlCenter.App.Localization;
using AocControlCenter.App.Mvvm;
using AocControlCenter.App.Services;
using AocControlCenter.Core.Settings;

namespace AocControlCenter.App.ViewModels;

/// <summary>
/// RGB gains (VCP 0x16, 0x18, 0x1A) and the color preset (VCP 0x14). Loading this page only reads. Gains are written
/// through the same debounced, serialized, read-back-verified path as brightness; the preset list shows only what the
/// monitor confirmed.
/// </summary>
public sealed class ColorViewModel : PageViewModel
{
    private readonly IMonitorSession _session;
    private readonly OperationLog _log;
    private string _restoreText = "";
    private Tone _restoreTone = Tone.Neutral;

    /// <summary>Creates the page.</summary>
    public ColorViewModel(IMonitorSession session, ILocalizer loc, OperationLog log, TimeSpan? debounce = null) : base(loc, "Nav.Color", "")
    {
        _session = session;
        _log = log;
        var wait = debounce ?? TimeSpan.FromMilliseconds(450);
        Red = new FeatureSliderViewModel(WritableFeature.RedGain, session, loc, log, wait);
        Green = new FeatureSliderViewModel(WritableFeature.GreenGain, session, loc, log, wait);
        Blue = new FeatureSliderViewModel(WritableFeature.BlueGain, session, loc, log, wait);
        Preset = new PresetViewModel(session, loc, log);
        RestoreCommand = new AsyncRelayCommand(RestoreAsync, ReportError, CanRestore);
        RefreshCommand = new AsyncRelayCommand(() => _session.RefreshAsync(), ReportError);
        _session.StateChanged += (_, _) => { RestoreCommand.RaiseCanExecuteChanged(); OnPropertyChanged(string.Empty); };
        foreach (var slider in new[] { Red, Green, Blue })
            slider.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(FeatureSliderViewModel.State)) RestoreCommand.RaiseCanExecuteChanged(); };
        Preset.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(PresetViewModel.State)) RestoreCommand.RaiseCanExecuteChanged(); };
    }

    /// <summary>Red gain (VCP 0x16).</summary>
    public FeatureSliderViewModel Red { get; }

    /// <summary>Green gain (VCP 0x18).</summary>
    public FeatureSliderViewModel Green { get; }

    /// <summary>Blue gain (VCP 0x1A).</summary>
    public FeatureSliderViewModel Blue { get; }

    /// <summary>Color preset (VCP 0x14).</summary>
    public PresetViewModel Preset { get; }

    /// <summary>Restores the values saved before the first change of this session.</summary>
    public AsyncRelayCommand RestoreCommand { get; }

    /// <summary>Re-reads the monitor.</summary>
    public AsyncRelayCommand RefreshCommand { get; }

    /// <summary>True while discovery runs.</summary>
    public bool IsBusy => _session.State.IsBusy;

    /// <summary>True when the selected monitor is connected.</summary>
    public bool IsConnected => _session.State.Status == ConnectionStatus.Connected;

    /// <summary>Message shown when the monitor is not usable.</summary>
    public string ConnectionMessage => Loc[_session.State.MessageKey];

    /// <summary>Outcome of the last restore.</summary>
    public string RestoreText { get => _restoreText; private set => SetField(ref _restoreText, value); }

    /// <summary>Tone of <see cref="RestoreText"/>.</summary>
    public Tone RestoreTone { get => _restoreTone; private set => SetField(ref _restoreTone, value); }

    private bool CanRestore() => _session.HasRestorePoint && !Red.IsBusy && !Green.IsBusy && !Blue.IsBusy && !Preset.IsBusy;

    private async Task RestoreAsync()
    {
        var results = await _session.RestoreOriginalAsync();
        if (results.Count == 0)
        {
            RestoreTone = Tone.Warning;
            RestoreText = Loc["Picture.NoRestorePoint"];
            return;
        }
        var ok = results.All(r => r.Status is FeatureWriteStatus.Applied or FeatureWriteStatus.NoChange);
        RestoreTone = ok ? Tone.Good : Tone.Bad;
        RestoreText = ok ? Loc["Picture.RestoreVerified"] : Loc["Picture.RestoreFailed"];
    }

    private void ReportError(Exception ex)
    {
        _log.Add(OperationLevel.Error, "UI", "A command failed.", ex.ToString());
        RestoreTone = Tone.Bad;
        RestoreText = $"{Loc["Slider.UnexpectedError"]} {ex.Message}";
    }
}

/// <summary>The input source page: current input, available inputs, and the explicit confirmation before any switch.</summary>
public sealed class InputViewModel : PageViewModel
{
    private readonly IMonitorSession _session;

    /// <summary>Creates the page.</summary>
    public InputViewModel(IMonitorSession session, ILocalizer loc, OperationLog log) : base(loc, "Nav.Input", "")
    {
        _session = session;
        Source = new InputSourceViewModel(session, loc, log);
        RefreshCommand = new AsyncRelayCommand(() => _session.RefreshAsync(),
            ex => log.Add(OperationLevel.Error, "UI", "Refresh failed.", ex.ToString()), () => !Source.IsBusy);
        Source.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(InputSourceViewModel.State)) RefreshCommand.RaiseCanExecuteChanged(); };
        _session.StateChanged += (_, _) => OnPropertyChanged(string.Empty);
    }

    /// <summary>The input control.</summary>
    public InputSourceViewModel Source { get; }

    /// <summary>Re-reads the monitor.</summary>
    public AsyncRelayCommand RefreshCommand { get; }

    /// <summary>True while discovery runs.</summary>
    public bool IsBusy => _session.State.IsBusy;

    /// <summary>True when the selected monitor is connected.</summary>
    public bool IsConnected => _session.State.Status == ConnectionStatus.Connected;

    /// <summary>Message shown when the monitor is not usable.</summary>
    public string ConnectionMessage => Loc[_session.State.MessageKey];
}

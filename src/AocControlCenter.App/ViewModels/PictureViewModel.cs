using AocControlCenter.App.Localization;
using AocControlCenter.App.Mvvm;
using AocControlCenter.App.Services;
using AocControlCenter.Core.Settings;

namespace AocControlCenter.App.ViewModels;

/// <summary>Brightness and contrast controls. Loading this page only reads; it never writes.</summary>
public sealed class PictureViewModel : PageViewModel
{
    private readonly IMonitorSession _session;
    private readonly OperationLog _log;
    private string _restoreText = "";
    private Tone _restoreTone = Tone.Neutral;

    /// <summary>Creates the page.</summary>
    public PictureViewModel(IMonitorSession session, ILocalizer loc, OperationLog log, TimeSpan? debounce = null)
        : base(loc, "Nav.Picture", "")
    {
        _session = session;
        _log = log;
        var wait = debounce ?? TimeSpan.FromMilliseconds(450);
        Brightness = new FeatureSliderViewModel(WritableFeature.Brightness, session, loc, log, wait);
        Contrast = new FeatureSliderViewModel(WritableFeature.Contrast, session, loc, log, wait);
        RestoreCommand = new AsyncRelayCommand(RestoreAsync, ReportError, () => _session.HasRestorePoint && !Brightness.IsBusy && !Contrast.IsBusy);
        RefreshCommand = new AsyncRelayCommand(() => _session.RefreshAsync(), ReportError);
        _session.StateChanged += (_, _) => { RestoreCommand.RaiseCanExecuteChanged(); OnPropertyChanged(string.Empty); };
        Brightness.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(FeatureSliderViewModel.State)) RestoreCommand.RaiseCanExecuteChanged(); };
        Contrast.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(FeatureSliderViewModel.State)) RestoreCommand.RaiseCanExecuteChanged(); };
    }

    /// <summary>Brightness slider (VCP 0x10).</summary>
    public FeatureSliderViewModel Brightness { get; }

    /// <summary>Contrast slider (VCP 0x12).</summary>
    public FeatureSliderViewModel Contrast { get; }

    /// <summary>Restores the values saved before the first change of this session.</summary>
    public AsyncRelayCommand RestoreCommand { get; }

    /// <summary>Re-reads the monitor.</summary>
    public AsyncRelayCommand RefreshCommand { get; }

    /// <summary>True while discovery is running.</summary>
    public bool IsBusy => _session.State.IsBusy;

    /// <summary>True when a monitor is connected.</summary>
    public bool IsConnected => _session.State.Status == ConnectionStatus.Connected;

    /// <summary>Message shown when no monitor is connected.</summary>
    public string ConnectionMessage => Loc[_session.State.MessageKey];

    /// <summary>Outcome of the last restore.</summary>
    public string RestoreText { get => _restoreText; private set => SetField(ref _restoreText, value); }

    /// <summary>Tone of <see cref="RestoreText"/>.</summary>
    public Tone RestoreTone { get => _restoreTone; private set => SetField(ref _restoreTone, value); }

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

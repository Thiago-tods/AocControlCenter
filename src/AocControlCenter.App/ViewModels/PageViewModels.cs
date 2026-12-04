using System.Collections.ObjectModel;
using AocControlCenter.App.Localization;
using AocControlCenter.App.Mvvm;
using AocControlCenter.App.Services;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Preferences;
using AocControlCenter.Core.Vcp;

namespace AocControlCenter.App.ViewModels;

/// <summary>Base of all pages: a title, an icon and culture-change refresh.</summary>
public abstract class PageViewModel : ObservableObject
{
    private readonly string _titleKey;

    /// <summary>Creates the page.</summary>
    protected PageViewModel(ILocalizer loc, string titleKey, string glyph)
    {
        Loc = loc;
        _titleKey = titleKey;
        Glyph = glyph;
        loc.CultureChanged += (_, _) => OnPropertyChanged(string.Empty);
    }

    /// <summary>Localizer.</summary>
    protected ILocalizer Loc { get; }

    /// <summary>Localized page title.</summary>
    public string Title => Loc[_titleKey];

    /// <summary>Segoe icon glyph.</summary>
    public string Glyph { get; }

    /// <summary>Placeholder for values that are not available.</summary>
    protected const string Dash = "—";

    /// <summary>
    /// Formats a feature value, or explains why none is available (not supported / unknown / not readable).
    /// </summary>
    protected string ReadingText(MonitorState state, byte code, Func<FeatureReading, string> format)
    {
        if (state.Status != ConnectionStatus.Connected) return Dash;
        var feature = state.Feature(code);
        if (feature is null || feature.Support == FeatureSupport.Unknown) return Loc["Value.Unknown"];
        if (feature.Support == FeatureSupport.Unsupported) return Loc["Value.NotSupported"];
        if (state.Reading(code) is not { } reading) return feature.ReadStatus == VcpReadStatus.Failed ? Loc["Value.ReadFailed"] : Loc["Value.NotRead"];
        return format(reading);
    }

    /// <summary>"90 / 100".</summary>
    protected static string OfMax(FeatureReading r) => r.Maximum is { } m ? $"{r.Current} / {m}" : r.Current.ToString();

    /// <summary>Description when known, otherwise hex of the low byte.</summary>
    protected static string Discrete(FeatureReading r) => r.Description ?? $"0x{r.Current & 0xFF:X2}";
}

/// <summary>Overview of the monitor. Every value comes from the session (real services).</summary>
public sealed class DashboardViewModel : PageViewModel
{
    private readonly IMonitorSession _session;

    /// <summary>Creates the page.</summary>
    public DashboardViewModel(IMonitorSession session, ILocalizer loc, OperationLog log) : base(loc, "Nav.Dashboard", "")
    {
        _session = session;
        RefreshCommand = new AsyncRelayCommand(() => session.RefreshAsync(), ex => log.Add(OperationLevel.Error, "UI", "Refresh failed.", ex.ToString()));
        session.StateChanged += (_, _) => OnPropertyChanged(string.Empty);
    }

    private MonitorState S => _session.State;

    /// <summary>Re-reads the monitor.</summary>
    public AsyncRelayCommand RefreshCommand { get; }

    /// <summary>True while discovery runs.</summary>
    public bool IsBusy => S.IsBusy;

    /// <summary>Model name.</summary>
    public string Model => S.ModelName ?? (S.Status == ConnectionStatus.Detecting ? Loc["Connection.Detecting"] : Loc["Value.NoMonitor"]);

    /// <summary>Localized connection status.</summary>
    public string ConnectionText => Loc[$"Connection.{S.Status}"];

    /// <summary>Tone of the connection status.</summary>
    public Tone ConnectionTone => S.Status switch
    {
        ConnectionStatus.Connected => S.Monitor?.CapabilitiesQuery.Status == Core.Diagnostics.StepStatus.Succeeded ? Tone.Good : Tone.Warning,
        ConnectionStatus.Detecting => Tone.Neutral,
        _ => Tone.Bad,
    };

    /// <summary>Hint under the connection status.</summary>
    public string ConnectionHint => S.Status == ConnectionStatus.Connected
        ? (S.Monitor?.CapabilitiesQuery.Status == Core.Diagnostics.StepStatus.Succeeded ? Loc["Connection.Hint.Ddc"] : Loc["Connection.Hint.NoDdc"])
        : Loc[S.MessageKey];

    /// <summary>Active input (VCP 0x60).</summary>
    public string ActiveInput => ReadingText(S, 0x60, Discrete);

    /// <summary>Brightness (VCP 0x10).</summary>
    public string Brightness => ReadingText(S, 0x10, OfMax);

    /// <summary>Contrast (VCP 0x12).</summary>
    public string Contrast => ReadingText(S, 0x12, OfMax);

    /// <summary>Resolution of the display this monitor is on.</summary>
    public string Resolution => S.Mode is { } m ? $"{m.Width} × {m.Height}" : Dash;

    /// <summary>Refresh rate of the display.</summary>
    public string RefreshRate => S.Mode is { } m ? (m.RefreshRateHz > 0 ? $"{m.RefreshRateHz} Hz" : Loc["Value.HardwareDefault"]) : Dash;

    /// <summary>Profiles are not applied in this version.</summary>
    public string ActiveProfile => Loc["Dashboard.NoProfile"];
}

/// <summary>A row of the supported-codes list.</summary>
public sealed record CodeRow(string Code, string Name, string Support, string Read, string Value, string Values, Tone Tone);

/// <summary>Identity, DDC/CI status, capabilities, recent operations and errors.</summary>
public sealed class DiagnosticsViewModel : PageViewModel
{
    private readonly IMonitorSession _session;

    /// <summary>Creates the page.</summary>
    public DiagnosticsViewModel(IMonitorSession session, ILocalizer loc, OperationLog log) : base(loc, "Nav.Diagnostics", "")
    {
        _session = session;
        Operations = log.Entries;
        RefreshCommand = new AsyncRelayCommand(() => session.RefreshAsync(), ex => log.Add(OperationLevel.Error, "UI", "Refresh failed.", ex.ToString()));
        session.StateChanged += (_, _) => OnPropertyChanged(string.Empty);
    }

    private MonitorState S => _session.State;
    private Core.Diagnostics.MonitorDiagnosticResult? M => S.Monitor;
    private Core.Capabilities.MonitorCapabilities? Caps => M?.CapabilitiesQuery.Capabilities;

    /// <summary>Re-reads the monitor.</summary>
    public AsyncRelayCommand RefreshCommand { get; }

    /// <summary>Recent operations, newest first.</summary>
    public ObservableCollection<OperationEntry> Operations { get; }

    /// <summary>True while discovery runs.</summary>
    public bool IsBusy => S.IsBusy;

    /// <summary>Description reported by the monitor driver.</summary>
    public string Identity => M?.Device.Identity.PhysicalDescription ?? Dash;

    /// <summary>Model from the capabilities string.</summary>
    public string Model => Caps?.Model ?? Dash;

    /// <summary>PnP hardware ID.</summary>
    public string HardwareId => M?.Device.Identity.HardwareId ?? Dash;

    /// <summary>PnP device ID.</summary>
    public string DeviceId => M?.Device.Identity.DeviceId ?? Dash;

    /// <summary>Display the monitor is on.</summary>
    public string DisplayName => M?.Device.Display.GdiDeviceName ?? Dash;

    /// <summary>DDC/CI status.</summary>
    public string DdcStatus => M is null ? Dash
        : M.CapabilitiesQuery.Status == Core.Diagnostics.StepStatus.Succeeded
            ? Loc.Format("Diag.DdcOk", M.CapabilitiesQuery.Attempts)
            : Loc.Format("Diag.DdcFailed", M.CapabilitiesQuery.Attempts, M.CapabilitiesQuery.Error?.ToString() ?? "");

    /// <summary>Tone of the DDC/CI status.</summary>
    public Tone DdcTone => M is null ? Tone.Neutral : M.CapabilitiesQuery.Status == Core.Diagnostics.StepStatus.Succeeded ? Tone.Good : Tone.Bad;

    /// <summary>MCCS version.</summary>
    public string MccsVersion => Caps?.MccsVersion ?? Dash;

    /// <summary>Protocol class.</summary>
    public string Protocol => Caps?.Protocol ?? Dash;

    /// <summary>Raw capabilities string.</summary>
    public string RawCapabilities => string.IsNullOrEmpty(Caps?.RawString) ? Dash : Caps!.RawString;

    /// <summary>Supported VCP codes with read status.</summary>
    public IReadOnlyList<CodeRow> Codes => M is null ? [] : M.Features
        .Where(f => f.Support == FeatureSupport.Supported || f.IsCataloged)
        .Select(f => new CodeRow(
            f.CodeHex, f.IsCataloged ? f.Name : Loc["Diag.UnknownFeature"], Loc[$"Support.{f.Support}"], Loc[$"Read.{f.ReadStatus}"],
            f.Value is { } v ? (v.Description is { } d ? $"{v.Current} ({d})" : v.Maximum is { } mx ? $"{v.Current} / {mx}" : v.Current.ToString()) : Dash,
            f.SupportedValues.Count == 0 ? "" : string.Join(", ", f.SupportedValues.Select(x => x.Description is { } dd ? $"{x.ValueHex} {dd}" : x.ValueHex)),
            f.ReadStatus == VcpReadStatus.Failed ? Tone.Bad : f.Support == FeatureSupport.Supported ? Tone.Good : Tone.Neutral))
        .ToList();

    /// <summary>Errors from the latest discovery.</summary>
    public IReadOnlyList<string> Errors
    {
        get
        {
            var list = new List<string>();
            if (S.Status is ConnectionStatus.Error && S.ErrorMessage is { } e) list.Add(e);
            if (S.Report is { } r) list.AddRange(r.Errors.Select(x => x.ToString()));
            if (M is { } m)
            {
                if (m.CapabilitiesQuery.Error is { } ce) list.Add(ce.ToString());
                list.AddRange(m.Features.Where(f => f.Error is not null).Select(f => $"{f.CodeHex} {f.Name}: {f.Error}"));
                if (m.CapabilitiesQuery.Capabilities is { } c) list.AddRange(c.Issues.Select(i => $"{Loc["Diag.ParseIssue"]}: {i}"));
            }
            return list;
        }
    }

    /// <summary>True when there are no errors.</summary>
    public bool HasNoErrors => Errors.Count == 0;
}

/// <summary>An option in a radio group.</summary>
public sealed class ChoiceViewModel(string code, string label, Action<string> select) : ObservableObject
{
    private bool _isSelected;
    private string _label = label;

    /// <summary>The stored code.</summary>
    public string Code { get; } = code;

    /// <summary>Displayed text.</summary>
    public string Label { get => _label; set => SetField(ref _label, value); }

    /// <summary>Selected flag, bound two-way to a RadioButton.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set { if (SetField(ref _isSelected, value) && value) select(Code); }
    }

    /// <summary>Sets the flag without invoking the callback.</summary>
    public void SetSelectedSilently(bool value) { _isSelected = value; OnPropertyChanged(nameof(IsSelected)); }
}

/// <summary>Language, theme, start-with-Windows (off by default) and version information.</summary>
public sealed class SettingsViewModel : PageViewModel
{
    private readonly ISettingsService _settings;
    private readonly IAppInfo _info;
    private readonly OperationLog _log;
    private bool _startWithWindows;
    private string _error = "";

    /// <summary>Creates the page.</summary>
    public SettingsViewModel(ISettingsService settings, IAppInfo info, ILocalizer loc, OperationLog log) : base(loc, "Nav.Settings", "")
    {
        _settings = settings;
        _info = info;
        _log = log;
        Languages =
        [
            new(AppLanguages.System, "", code => _ = ChangeAsync(s => s with { Language = code })),
            new(AppLanguages.English, "English", code => _ = ChangeAsync(s => s with { Language = code })),
            new(AppLanguages.PortugueseBrazil, "Português (Brasil)", code => _ = ChangeAsync(s => s with { Language = code })),
        ];
        Themes =
        [
            new(AppThemes.Dark, "", code => _ = ChangeAsync(s => s with { Theme = code })),
            new(AppThemes.Light, "", code => _ = ChangeAsync(s => s with { Theme = code })),
            new(AppThemes.System, "", code => _ = ChangeAsync(s => s with { Theme = code })),
        ];
        Reload();
        loc.CultureChanged += (_, _) => RelabelChoices();
        RelabelChoices();
    }

    /// <summary>Language options.</summary>
    public IReadOnlyList<ChoiceViewModel> Languages { get; }

    /// <summary>Theme options.</summary>
    public IReadOnlyList<ChoiceViewModel> Themes { get; }

    /// <summary>Whether the app starts with Windows.</summary>
    public bool StartWithWindows
    {
        get => _startWithWindows;
        set { if (SetField(ref _startWithWindows, value)) _ = ChangeAsync(s => s with { StartWithWindows = value }); }
    }

    /// <summary>Last settings error, localized, or empty.</summary>
    public string Error { get => _error; private set => SetField(ref _error, value); }

    /// <summary>Application version.</summary>
    public string Version => _info.Version;

    /// <summary>.NET runtime.</summary>
    public string Runtime => _info.Runtime;

    /// <summary>Operating system.</summary>
    public string OperatingSystem => _info.OperatingSystem;

    /// <summary>Folder that holds profiles, snapshots and settings.</summary>
    public string DataFolder => AocControlCenter.Infrastructure.Settings.AppDataLocation.Root;

    /// <summary>Folder that holds local crash reports (nothing is uploaded).</summary>
    public string CrashReportsFolder => AocControlCenter.Infrastructure.Settings.AppDataLocation.Combine("crash-reports");

    /// <summary>Syncs the controls with the stored settings.</summary>
    public void Reload()
    {
        var s = _settings.Current;
        foreach (var l in Languages) l.SetSelectedSilently(l.Code == s.Language);
        foreach (var t in Themes) t.SetSelectedSilently(t.Code == s.Theme);
        _startWithWindows = s.StartWithWindows;
        OnPropertyChanged(nameof(StartWithWindows));
    }

    private void RelabelChoices()
    {
        Languages[0].Label = Loc["Settings.Language.System"];
        Themes[0].Label = Loc["Settings.Theme.Dark"];
        Themes[1].Label = Loc["Settings.Theme.Light"];
        Themes[2].Label = Loc["Settings.Theme.System"];
    }

    private async Task ChangeAsync(Func<AppSettings, AppSettings> change)
    {
        try
        {
            await _settings.UpdateAsync(change(_settings.Current));
            Error = "";
        }
        catch (Exception ex)
        {
            Error = Loc.Format("Settings.SaveFailed", ex.Message);
            _log.Add(OperationLevel.Error, "Settings", "Saving settings failed.", ex.ToString());
            Reload();
        }
    }
}

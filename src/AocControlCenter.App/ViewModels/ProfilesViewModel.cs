using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using AocControlCenter.App.Localization;
using AocControlCenter.App.Mvvm;
using AocControlCenter.App.Services;
using AocControlCenter.App.Services.Profiles;
using AocControlCenter.Core.Display;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Profiles;
using AocControlCenter.Core.Preferences;
using AocControlCenter.Core.Settings;
using AocControlCenter.Core.Vcp;

namespace AocControlCenter.App.ViewModels;

/// <summary>A profile card.</summary>
public sealed class ProfileCardViewModel : ObservableObject
{
    /// <summary>Creates a card.</summary>
    public ProfileCardViewModel(ProfilesViewModel owner, Profile profile, bool isActive, bool isPartial, ILocalizer loc)
    {
        Profile = profile;
        IsActive = isActive;
        IsPartial = isPartial;
        Glyph = profile.Kind switch { ProfileKind.Gaming => "", ProfileKind.Work => "", ProfileKind.Night => "", _ => "" };
        Summary = ProfilesViewModel.Summarize(profile, loc);
        Name = ProfileText.Name(loc, profile);
        Description = ProfileText.Description(loc, profile.Id, profile.Description);
        ApplyCommand = new AsyncRelayCommand(() => owner.RequestApplyAsync(profile), owner.Fail, () => !owner.IsBusy);
        EditCommand = new RelayCommand(() => owner.BeginEdit(profile));
        DuplicateCommand = new AsyncRelayCommand(() => owner.DuplicateAsync(profile), owner.Fail);
        DeleteCommand = new RelayCommand(() => owner.RequestDelete(profile));
        ExportCommand = new RelayCommand(() => owner.Export(profile));
    }

    /// <summary>The profile.</summary>
    public Profile Profile { get; }
    /// <summary>Name.</summary>
    public string Name { get; }
    /// <summary>Description.</summary>
    public string Description { get; }
    /// <summary>Segoe icon.</summary>
    public string Glyph { get; }
    /// <summary>What it changes, one line per area.</summary>
    public string Summary { get; }
    /// <summary>True for the active profile.</summary>
    public bool IsActive { get; }
    /// <summary>True when the active profile was only partly applied.</summary>
    public bool IsPartial { get; }
    /// <summary>Apply.</summary>
    public AsyncRelayCommand ApplyCommand { get; }
    /// <summary>Edit.</summary>
    public RelayCommand EditCommand { get; }
    /// <summary>Duplicate.</summary>
    public AsyncRelayCommand DuplicateCommand { get; }
    /// <summary>Delete (asks first).</summary>
    public RelayCommand DeleteCommand { get; }
    /// <summary>Export to a file.</summary>
    public RelayCommand ExportCommand { get; }

    internal void Refresh() => ApplyCommand.RaiseCanExecuteChanged();
}

/// <summary>A row of the history.</summary>
public sealed record HistoryRow(string When, string Profile, string Trigger, string Status, string Message, Tone Tone);

/// <summary>A rule in the automation list.</summary>
public sealed class RuleRowViewModel : ObservableObject
{
    private readonly ProfilesViewModel _owner;
    private bool _enabled;

    /// <summary>Creates a row.</summary>
    public RuleRowViewModel(ProfilesViewModel owner, AutomationRule rule, string profileName, ILocalizer loc)
    {
        _owner = owner;
        Rule = rule;
        _enabled = rule.Enabled;
        Name = rule.Name;
        Summary = rule.Trigger switch
        {
            AutomationTrigger.TimeOfDay => loc.Format("Rule.Summary.Time", rule.Time?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "--:--", profileName),
            AutomationTrigger.ApplicationRunning => loc.Format("Rule.Summary.App", rule.ExecutableName ?? "?", profileName) + (rule.RestorePreviousOnClose ? " · " + loc["Rule.RestoreOnClose"] : ""),
            AutomationTrigger.Startup => loc.Format("Rule.Summary.Startup", profileName),
            AutomationTrigger.SessionUnlock => loc.Format("Rule.Summary.Unlock", profileName),
            _ => loc.Format("Rule.Summary.Exit", profileName),
        };
        DeleteCommand = new AsyncRelayCommand(() => owner.DeleteRuleAsync(rule), owner.Fail);
    }

    /// <summary>The rule.</summary>
    public AutomationRule Rule { get; }
    /// <summary>Name.</summary>
    public string Name { get; }
    /// <summary>What it does.</summary>
    public string Summary { get; }
    /// <summary>Delete.</summary>
    public AsyncRelayCommand DeleteCommand { get; }

    /// <summary>Enables or disables the rule (saved at once).</summary>
    public bool Enabled
    {
        get => _enabled;
        set { if (SetField(ref _enabled, value)) _ = _owner.SetRuleEnabledAsync(Rule, value); }
    }
}

/// <summary>Editor for one profile. Every setting has a "change" switch: unchecked means "leave unchanged".</summary>
public sealed class ProfileEditorViewModel : ObservableObject
{
    private static readonly WritableFeature[] Features =
        [WritableFeature.Brightness, WritableFeature.Contrast, WritableFeature.RedGain, WritableFeature.GreenGain, WritableFeature.BlueGain];

    private string _name;
    private string _description;
    private string _executable;
    private bool _changeResolution, _changeRefresh, _changeOrientation;
    private string _resolutionText, _refreshText;
    private ChoiceItem<DisplayOrientation>? _orientation;
    private readonly Dictionary<WritableFeature, (bool Change, double Value)> _monitor = [];
    private readonly Dictionary<WritableFeature, bool> _supported = [];
    private string _error = "";

    /// <summary>Creates an editor for <paramref name="profile"/>.</summary>
    public ProfileEditorViewModel(Profile profile, bool isNew, ILocalizer loc, Func<WritableFeature, bool> isSupported, string displayHint)
    {
        Original = profile;
        IsNew = isNew;
        _name = ProfileText.Name(loc, profile);
        _description = ProfileText.Description(loc, profile.Id, profile.Description);
        _executable = profile.ExecutableName ?? "";
        _changeResolution = profile.Display.HasResolution;
        _resolutionText = profile.Display.HasResolution ? $"{profile.Display.Width} × {profile.Display.Height}" : "1920 × 1080";
        _changeRefresh = profile.Display.RefreshRate is not null;
        _refreshText = profile.Display.RefreshRate is { } r ? r.ToString().Replace(" Hz", "") : "60";
        foreach (var o in new[] { DisplayOrientation.Landscape, DisplayOrientation.Portrait, DisplayOrientation.LandscapeFlipped, DisplayOrientation.PortraitFlipped })
            Orientations.Add(new(o, loc[$"Orientation.{o}"]));
        _changeOrientation = profile.Display.Orientation is not null;
        _orientation = Orientations.First(o => o.Value == (profile.Display.Orientation ?? DisplayOrientation.Landscape));
        var requested = profile.Monitor.Requested().ToList();
        foreach (var f in Features)
        {
            var has = requested.Any(x => x.Feature == f);
            _monitor[f] = (has, has ? requested.First(x => x.Feature == f).Percent : 50);
            _supported[f] = isSupported(f);
        }
        DisplayHint = displayHint;
    }

    /// <summary>The profile being edited.</summary>
    public Profile Original { get; }
    /// <summary>True for a profile that does not exist yet.</summary>
    public bool IsNew { get; }
    /// <summary>Orientation choices.</summary>
    public ObservableCollection<ChoiceItem<DisplayOrientation>> Orientations { get; } = [];
    /// <summary>Info about the current display mode.</summary>
    public string DisplayHint { get; }

    /// <summary>Name.</summary>
    public string Name { get => _name; set => SetField(ref _name, value); }
    /// <summary>Description.</summary>
    public string Description { get => _description; set => SetField(ref _description, value); }
    /// <summary>Executable file name for application association.</summary>
    public string ExecutableName { get => _executable; set => SetField(ref _executable, value); }
    /// <summary>Change the resolution.</summary>
    public bool ChangeResolution { get => _changeResolution; set => SetField(ref _changeResolution, value); }
    /// <summary>Resolution text, for example 1280 × 960.</summary>
    public string ResolutionText { get => _resolutionText; set => SetField(ref _resolutionText, value); }
    /// <summary>Change the refresh rate.</summary>
    public bool ChangeRefreshRate { get => _changeRefresh; set => SetField(ref _changeRefresh, value); }
    /// <summary>Refresh rate text, for example 120.</summary>
    public string RefreshRateText { get => _refreshText; set => SetField(ref _refreshText, value); }
    /// <summary>Change the orientation.</summary>
    public bool ChangeOrientation { get => _changeOrientation; set => SetField(ref _changeOrientation, value); }
    /// <summary>Chosen orientation.</summary>
    public ChoiceItem<DisplayOrientation>? SelectedOrientation { get => _orientation; set => SetField(ref _orientation, value); }
    /// <summary>Validation message from the last save attempt.</summary>
    public string Error { get => _error; set { if (SetField(ref _error, value)) OnPropertyChanged(nameof(HasError)); } }
    /// <summary>True when <see cref="Error"/> has text.</summary>
    public bool HasError => _error.Length > 0;

    private bool GetChange(WritableFeature f) => _monitor[f].Change;
    private void SetChange(WritableFeature f, bool v, string n) { _monitor[f] = (v, _monitor[f].Value); OnPropertyChanged(n); }
    private double GetValue(WritableFeature f) => _monitor[f].Value;
    private void SetValue(WritableFeature f, double v, string n) { _monitor[f] = (_monitor[f].Change, Math.Round(v)); OnPropertyChanged(n); }

    /// <summary>Change brightness.</summary>
    public bool ChangeBrightness { get => GetChange(WritableFeature.Brightness); set => SetChange(WritableFeature.Brightness, value, nameof(ChangeBrightness)); }
    /// <summary>Brightness percent.</summary>
    public double Brightness { get => GetValue(WritableFeature.Brightness); set => SetValue(WritableFeature.Brightness, value, nameof(Brightness)); }
    /// <summary>Change contrast.</summary>
    public bool ChangeContrast { get => GetChange(WritableFeature.Contrast); set => SetChange(WritableFeature.Contrast, value, nameof(ChangeContrast)); }
    /// <summary>Contrast percent.</summary>
    public double Contrast { get => GetValue(WritableFeature.Contrast); set => SetValue(WritableFeature.Contrast, value, nameof(Contrast)); }
    /// <summary>Change red gain.</summary>
    public bool ChangeRed { get => GetChange(WritableFeature.RedGain); set => SetChange(WritableFeature.RedGain, value, nameof(ChangeRed)); }
    /// <summary>Red gain percent.</summary>
    public double Red { get => GetValue(WritableFeature.RedGain); set => SetValue(WritableFeature.RedGain, value, nameof(Red)); }
    /// <summary>Change green gain.</summary>
    public bool ChangeGreen { get => GetChange(WritableFeature.GreenGain); set => SetChange(WritableFeature.GreenGain, value, nameof(ChangeGreen)); }
    /// <summary>Green gain percent.</summary>
    public double Green { get => GetValue(WritableFeature.GreenGain); set => SetValue(WritableFeature.GreenGain, value, nameof(Green)); }
    /// <summary>Change blue gain.</summary>
    public bool ChangeBlue { get => GetChange(WritableFeature.BlueGain); set => SetChange(WritableFeature.BlueGain, value, nameof(ChangeBlue)); }
    /// <summary>Blue gain percent.</summary>
    public double Blue { get => GetValue(WritableFeature.BlueGain); set => SetValue(WritableFeature.BlueGain, value, nameof(Blue)); }

    /// <summary>Gains are editable only when the monitor explicitly supports them.</summary>
    public bool RedSupported => _supported[WritableFeature.RedGain];
    /// <summary>See <see cref="RedSupported"/>.</summary>
    public bool GreenSupported => _supported[WritableFeature.GreenGain];
    /// <summary>See <see cref="RedSupported"/>.</summary>
    public bool BlueSupported => _supported[WritableFeature.BlueGain];
    /// <summary>True when the monitor supports brightness.</summary>
    public bool BrightnessSupported => _supported[WritableFeature.Brightness];
    /// <summary>True when the monitor supports contrast.</summary>
    public bool ContrastSupported => _supported[WritableFeature.Contrast];

    /// <summary>Builds the profile from the fields. Returns null (and sets <see cref="Error"/>) when a text field cannot be parsed.</summary>
    public Profile? Build(ILocalizer loc)
    {
        int? w = null, h = null;
        RefreshRate? rate = null;
        if (ChangeResolution)
        {
            if (!DisplayResolution.TryParse(ResolutionText, out var res)) { Error = loc["Editor.BadResolution"]; return null; }
            (w, h) = (res.Width, res.Height);
        }
        if (ChangeRefreshRate)
        {
            if (!RefreshRate.TryParse(RefreshRateText, out var r)) { Error = loc["Editor.BadRefresh"]; return null; }
            rate = r;
        }
        static int? P(bool change, double v) => change ? (int)Math.Round(v) : null;
        var exe = string.IsNullOrWhiteSpace(ExecutableName) ? null : ExecutableName.Trim();
        return Original with
        {
            Name = ProfileText.ToStored(loc, Original, Name.Trim(), description: false), Description = ProfileText.ToStored(loc, Original, Description.Trim(), description: true), ExecutableName = exe,
            Display = new ProfileDisplaySettings { Width = w, Height = h, RefreshRate = rate, Orientation = ChangeOrientation ? SelectedOrientation?.Value : null },
            Monitor = new ProfileMonitorSettings
            {
                Brightness = P(ChangeBrightness, Brightness), Contrast = P(ChangeContrast, Contrast),
                RedGain = P(ChangeRed, Red), GreenGain = P(ChangeGreen, Green), BlueGain = P(ChangeBlue, Blue),
            },
        };
    }
}

/// <summary>A confirmation the user must answer on the page.</summary>
public enum PendingKind
{
    /// <summary>Applying a profile that changes the display mode.</summary>
    ApplyDisplay,
    /// <summary>Deleting a profile.</summary>
    Delete,
    /// <summary>Restoring the built-in profiles.</summary>
    RestoreDefaults,
}

/// <summary>
/// Profiles page: cards, editor, automation rules, history and errors. All hardware work happens in services; applying a
/// profile that changes the display asks for confirmation first, and the display itself still goes through Keep/Revert.
/// </summary>
public sealed class ProfilesViewModel : PageViewModel
{
    private readonly ProfileCatalog _catalog;
    private readonly ProfileStateService _state;
    private readonly AutomationEngine _engine;
    private readonly IProfileApplier _applier;
    private readonly IProfileHistoryStore _history;
    private readonly IProfileGate _gate;
    private readonly IMonitorSession _session;
    private readonly IFilePicker _files;
    private readonly OperationLog _log;
    private readonly ISettingsService _settings;
    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;
    private ProfileEditorViewModel? _editor;
    private RuleEditor? _ruleEditor;
    private Profile? _pendingProfile;
    private PendingKind _pendingKind;
    private bool _hasPending;
    private bool _busy;
    private string _status = "";
    private Tone _statusTone = Tone.Neutral;

    /// <summary>Creates the page. Loading is read-only; nothing is applied.</summary>
    public ProfilesViewModel(
        ProfileCatalog catalog, ProfileStateService state, AutomationEngine engine, IProfileApplier applier, IProfileHistoryStore history,
        IProfileGate gate, ISettingsService settings, IMonitorSession session, IFilePicker files, ILocalizer loc, OperationLog log)
        : base(loc, "Nav.Profiles", "")
    {
        _catalog = catalog; _state = state; _engine = engine; _applier = applier; _history = history; _gate = gate; _settings = settings;
        _session = session; _files = files; _log = log;

        CreateCommand = new RelayCommand(BeginCreate);
        ImportCommand = new AsyncRelayCommand(ImportAsync, Fail);
        RestoreDefaultsCommand = new RelayCommand(() => SetPending(PendingKind.RestoreDefaults, null));
        ConfirmCommand = new AsyncRelayCommand(ConfirmAsync, Fail, () => _hasPending);
        CancelPendingCommand = new RelayCommand(ClearPending);
        SaveEditorCommand = new AsyncRelayCommand(SaveEditorAsync, Fail);
        CancelEditorCommand = new RelayCommand(() => Editor = null);
        RestoreLastCommand = new AsyncRelayCommand(RestoreLastAsync, Fail, () => _state.State.LastSnapshotLocation is not null && !_busy);
        CancelRunningCommand = new RelayCommand(() => _engine.CancelCurrent());
        ClearOverrideCommand = new RelayCommand(() => { _engine.ClearOverride(); OnPropertyChanged(nameof(OverrideText)); OnPropertyChanged(nameof(HasOverride)); });
        ClearHistoryCommand = new AsyncRelayCommand(async () => { await _history.ClearAsync(); await ReloadHistoryAsync(); }, Fail);
        NewRuleCommand = new RelayCommand(() => RuleEditor = new RuleEditor(this, Loc));
        SaveRuleCommand = new AsyncRelayCommand(SaveRuleAsync, Fail);
        CancelRuleCommand = new RelayCommand(() => RuleEditor = null);
        ClearErrorsCommand = new RelayCommand(ClearErrors);

        _catalog.Changed += (_, _) => Post(RebuildCards);
        _state.Changed += (_, _) => Post(() => { RebuildCards(); OnPropertyChanged(nameof(RestoreLastAvailable)); RestoreLastCommand.RaiseCanExecuteChanged(); });
        _engine.RulesChanged += (_, _) => Post(RebuildRules);
        _engine.Executed += (_, r) => Post(() => { ShowResult(r); _ = ReloadHistoryAsync(); });
        _engine.ErrorOccurred += (_, m) => Post(() => AddError(m));
        _session.StateChanged += (_, _) => Post(() => OnPropertyChanged(nameof(MonitorAvailable)));
        Loc.CultureChanged += (_, _) => Post(() => { RebuildCards(); RebuildRules(); _ = ReloadHistoryAsync(); });
        _ = StartAsync();
    }

    internal void Fail(Exception ex)
    {
        _log.Add(OperationLevel.Error, "Profiles", ex.Message, ex.ToString());
        Post(() => AddError(ProfileMessages.Error(Loc, ex)));
    }

    private void Post(Action action)
    {
        if (_ui is null || SynchronizationContext.Current == _ui) action();
        else _ui.Post(_ => action(), null);
    }

    private async Task StartAsync()
    {
        try
        {
            await _catalog.LoadAsync().ConfigureAwait(false);
            await _state.LoadAsync().ConfigureAwait(false);
            await _engine.LoadAsync().ConfigureAwait(false);
            Post(() => { if (_catalog.LoadError is { } e) AddError(Loc.Format("Profiles.LoadError", e)); });
            await ReloadHistoryAsync().ConfigureAwait(false);
        }
        catch (Exception ex) { Fail(ex); }
    }

    // ---- state shown --------------------------------------------------------------------------------------------

    /// <summary>The profile cards.</summary>
    public ObservableCollection<ProfileCardViewModel> Cards { get; } = [];
    /// <summary>The automation rules.</summary>
    public ObservableCollection<RuleRowViewModel> Rules { get; } = [];
    /// <summary>Execution history, newest first.</summary>
    public ObservableCollection<HistoryRow> History { get; } = [];
    /// <summary>Errors from profiles and automation, newest first.</summary>
    public ObservableCollection<string> Errors { get; } = [];

    /// <summary>True when there are errors to show.</summary>
    public bool HasErrors => Errors.Count > 0;
    /// <summary>True when there is history.</summary>
    public bool HasHistory => History.Count > 0;
    /// <summary>True while a profile is being applied.</summary>
    public bool IsBusy => _busy;
    /// <summary>True when the monitor is connected (monitor settings can be written).</summary>
    public bool MonitorAvailable => _session.State.Status == ConnectionStatus.Connected;
    /// <summary>Outcome of the last operation.</summary>
    public string StatusText { get => _status; private set { if (SetField(ref _status, value)) OnPropertyChanged(nameof(HasStatus)); } }
    /// <summary>Tone of <see cref="StatusText"/>.</summary>
    public Tone StatusTone { get => _statusTone; private set => SetField(ref _statusTone, value); }
    /// <summary>True when there is a status.</summary>
    public bool HasStatus => _status.Length > 0;

    /// <summary>Name of the active profile, or a placeholder.</summary>
    public string ActiveText => _state.State.ActiveProfileId is { } id && _catalog.Get(id) is { } p
        ? ProfileText.Name(Loc, p) + (_state.State.ActiveIsPartial ? " · " + Loc["Profiles.Partial"] : "") : Loc["Profiles.NoneActive"];
    /// <summary>True when a profile can be restored from its snapshot.</summary>
    public bool RestoreLastAvailable => _state.State.LastSnapshotLocation is not null;
    /// <summary>True while manual override suppresses automation.</summary>
    public bool HasOverride => _engine.IsOverrideActive;
    /// <summary>Text for the manual override.</summary>
    public string OverrideText => _engine.OverrideUntil is { } u && _engine.IsOverrideActive ? Loc.Format("Automation.Override", u.ToString("t", Loc.Culture)) : "";

    /// <summary>Whether profiles may change Windows display modes. Off by default (Sprint 5 hardware testing is pending).</summary>
    public bool AllowDisplayChanges
    {
        get => _settings.Current.AllowProfileDisplayChanges;
        set
        {
            if (value == _settings.Current.AllowProfileDisplayChanges) return;
            _ = SetGateAsync(value);
        }
    }

    private async Task SetGateAsync(bool value)
    {
        try { await _settings.UpdateAsync(_settings.Current with { AllowProfileDisplayChanges = value }).ConfigureAwait(false); }
        catch (Exception ex) { Fail(ex); }
        Post(() => OnPropertyChanged(nameof(AllowDisplayChanges)));
    }

    // ---- commands -----------------------------------------------------------------------------------------------

    /// <summary>Create a profile.</summary>
    public RelayCommand CreateCommand { get; }
    /// <summary>Import from a file.</summary>
    public AsyncRelayCommand ImportCommand { get; }
    /// <summary>Restore the built-in profiles (asks first).</summary>
    public RelayCommand RestoreDefaultsCommand { get; }
    /// <summary>Answer the pending confirmation with yes.</summary>
    public AsyncRelayCommand ConfirmCommand { get; }
    /// <summary>Answer the pending confirmation with no.</summary>
    public RelayCommand CancelPendingCommand { get; }
    /// <summary>Save the editor.</summary>
    public AsyncRelayCommand SaveEditorCommand { get; }
    /// <summary>Close the editor.</summary>
    public RelayCommand CancelEditorCommand { get; }
    /// <summary>Restore the settings from before the last profile.</summary>
    public AsyncRelayCommand RestoreLastCommand { get; }
    /// <summary>Cancel the profile being applied (it is rolled back).</summary>
    public RelayCommand CancelRunningCommand { get; }
    /// <summary>Let automation run again.</summary>
    public RelayCommand ClearOverrideCommand { get; }
    /// <summary>Clear the history.</summary>
    public AsyncRelayCommand ClearHistoryCommand { get; }
    /// <summary>Start a new automation rule.</summary>
    public RelayCommand NewRuleCommand { get; }
    /// <summary>Save the rule being edited.</summary>
    public AsyncRelayCommand SaveRuleCommand { get; }
    /// <summary>Close the rule editor.</summary>
    public RelayCommand CancelRuleCommand { get; }
    /// <summary>Dismiss the errors.</summary>
    public RelayCommand ClearErrorsCommand { get; }

    // ---- editor -------------------------------------------------------------------------------------------------

    /// <summary>The profile editor, or null.</summary>
    public ProfileEditorViewModel? Editor
    {
        get => _editor;
        private set { if (SetField(ref _editor, value)) OnPropertyChanged(nameof(IsEditing)); }
    }
    /// <summary>True while the editor is open.</summary>
    public bool IsEditing => _editor is not null;

    /// <summary>The rule editor, or null.</summary>
    public RuleEditor? RuleEditor { get => _ruleEditor; private set { if (SetField(ref _ruleEditor, value)) OnPropertyChanged(nameof(IsEditingRule)); } }
    /// <summary>True while the rule editor is open.</summary>
    public bool IsEditingRule => _ruleEditor is not null;

    private ProfileEditorViewModel NewEditor(Profile p, bool isNew)
    {
        var state = _session.State;
        bool Supported(WritableFeature f) => state.Status == ConnectionStatus.Connected && state.Feature(WritableFeatures.GetCode(f))?.Support == Core.Vcp.FeatureSupport.Supported;
        var hint = state.Mode is { } m ? Loc.Format("Editor.DisplayHint", $"{m.Width} × {m.Height}", m.RefreshRateHz) : "";
        return new ProfileEditorViewModel(p, isNew, Loc, Supported, hint);
    }

    internal void BeginEdit(Profile profile) => Editor = NewEditor(profile, isNew: false);

    private void BeginCreate() =>
        Editor = NewEditor(new Profile { Id = Guid.NewGuid(), Name = Loc["Profiles.NewName"], Kind = ProfileKind.Custom }, isNew: true);

    private async Task SaveEditorAsync()
    {
        if (Editor is not { } editor) return;
        editor.Error = "";
        if (editor.Build(Loc) is not { } built) return;
        try
        {
            if (editor.IsNew)
            {
                var created = await _catalog.CreateAsync(built.Name, built.Description).ConfigureAwait(false);
                await _catalog.UpdateAsync(built with { Id = created.Id, Kind = ProfileKind.Custom }).ConfigureAwait(false);
            }
            else await _catalog.UpdateAsync(built).ConfigureAwait(false);
            Post(() => Editor = null);
        }
        catch (Exception ex) when (ex is InvalidDataException or KeyNotFoundException)
        {
            Post(() => editor.Error = ProfileMessages.Error(Loc, ex));
        }
    }

    internal async Task DuplicateAsync(Profile p)
    {
        // The copy is a new user profile, so it is stored with the text shown now (a built-in "Jogos" becomes "Jogos (cópia)").
        var suffix = $" ({Loc["Profiles.CopySuffix"]})";
        var shown = ProfileText.Name(Loc, p);
        if (shown.Length + suffix.Length > ProfileValidator.MaxNameLength) shown = shown[..(ProfileValidator.MaxNameLength - suffix.Length)];
        await _catalog.DuplicateAsync(p.Id, shown + suffix, ProfileText.Description(Loc, p.Id, p.Description)).ConfigureAwait(false);
    }

    // ---- apply / confirm ----------------------------------------------------------------------------------------

    /// <summary>The kind of the pending confirmation.</summary>
    public PendingKind PendingKindValue => _pendingKind;
    /// <summary>True while a confirmation waits for an answer.</summary>
    public bool HasPending => _hasPending;
    /// <summary>Title of the confirmation.</summary>
    public string PendingTitle => _pendingKind switch
    {
        PendingKind.ApplyDisplay => Loc.Format("Pending.ApplyTitle", _pendingProfile is null ? "" : ProfileText.Name(Loc, _pendingProfile)),
        PendingKind.Delete => Loc.Format("Pending.DeleteTitle", _pendingProfile is null ? "" : ProfileText.Name(Loc, _pendingProfile)),
        _ => Loc["Pending.RestoreTitle"],
    };
    /// <summary>Details of the confirmation.</summary>
    public string PendingBody => _pendingKind switch
    {
        PendingKind.ApplyDisplay => (_pendingProfile is { } p ? Summarize(p, Loc) + "\n" : "") + Loc[_gate.DisplayChangesAllowed ? "Pending.ApplyBody" : "Pending.ApplyBodyGated"],
        PendingKind.Delete => Loc["Pending.DeleteBody"],
        _ => Loc["Pending.RestoreBody"],
    };
    /// <summary>Text of the yes button.</summary>
    public string PendingConfirmText => Loc[_pendingKind switch { PendingKind.ApplyDisplay => "Pending.ApplyYes", PendingKind.Delete => "Pending.DeleteYes", _ => "Pending.RestoreYes" }];

    private void SetPending(PendingKind kind, Profile? profile)
    {
        _pendingKind = kind;
        _pendingProfile = profile;
        _hasPending = true;
        NotifyPending();
    }

    private void ClearPending()
    {
        _hasPending = false;
        _pendingProfile = null;
        NotifyPending();
    }

    private void NotifyPending()
    {
        foreach (var n in new[] { nameof(HasPending), nameof(PendingTitle), nameof(PendingBody), nameof(PendingConfirmText), nameof(PendingKindValue) }) OnPropertyChanged(n);
        ConfirmCommand.RaiseCanExecuteChanged();
    }

    /// <summary>The Apply button. Display-changing profiles ask for confirmation first; others apply at once.</summary>
    public Task RequestApplyAsync(Profile profile)
    {
        if (!profile.ChangesDisplay) return ApplyAsync(profile);
        SetPending(PendingKind.ApplyDisplay, profile);
        return Task.CompletedTask;
    }

    internal void RequestDelete(Profile profile) => SetPending(PendingKind.Delete, profile);

    private async Task ConfirmAsync()
    {
        var kind = _pendingKind;
        var profile = _pendingProfile;
        ClearPending();
        switch (kind)
        {
            case PendingKind.ApplyDisplay when profile is not null: await ApplyAsync(profile).ConfigureAwait(false); break;
            case PendingKind.Delete when profile is not null: await _catalog.DeleteAsync(profile.Id).ConfigureAwait(false); break;
            case PendingKind.RestoreDefaults: await _catalog.RestoreDefaultsAsync().ConfigureAwait(false); break;
        }
    }

    /// <summary>Applies a profile (after any confirmation) as a manual action.</summary>
    public async Task ApplyAsync(Profile profile)
    {
        Post(() => SetBusy(true));
        try
        {
            var result = await _engine.ManualApplyAsync(profile.Id).ConfigureAwait(false);
            Post(() => ShowResult(result));
            await ReloadHistoryAsync().ConfigureAwait(false);
        }
        finally { Post(() => SetBusy(false)); }
    }

    private async Task RestoreLastAsync()
    {
        Post(() => SetBusy(true));
        try
        {
            var result = await _applier.RestoreLastAsync(ProfileTrigger.Restore).ConfigureAwait(false);
            Post(() => ShowResult(result));
            await ReloadHistoryAsync().ConfigureAwait(false);
        }
        finally { Post(() => SetBusy(false)); }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        OnPropertyChanged(nameof(IsBusy));
        foreach (var c in Cards) c.Refresh();
        RestoreLastCommand.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(HasOverride));
        OnPropertyChanged(nameof(OverrideText));
    }

    private static Tone ToneOf(ProfileExecutionStatus s) => s switch
    {
        ProfileExecutionStatus.Applied => Tone.Good,
        ProfileExecutionStatus.AppliedPartially or ProfileExecutionStatus.Skipped or ProfileExecutionStatus.Cancelled or ProfileExecutionStatus.NotConfirmed => Tone.Warning,
        _ => Tone.Bad,
    };

    private void ShowResult(ProfileExecutionResult r)
    {
        var text = Loc.Format("Profiles.Result", ProfileText.Name(Loc, r.ProfileId, r.ProfileName), Loc[$"Profiles.Status.{r.Status}"]);
        var failed = r.Stages.Where(s => s.Outcome == StageOutcome.Failed).Select(s => $"{s.Stage} {s.Subject}: {s.Detail}".Replace("  ", " ").Trim()).ToList();
        if (failed.Count > 0) text += " " + string.Join("; ", failed);
        else if (r.Status is ProfileExecutionStatus.Rejected or ProfileExecutionStatus.Skipped) text += " " + ProfileMessages.Result(Loc, r);
        StatusText = text;
        StatusTone = ToneOf(r.Status);
        if (r.Status == ProfileExecutionStatus.RollbackIncomplete) AddError(text);
        RebuildCards();
        OnPropertyChanged(nameof(ActiveText));
        OnPropertyChanged(nameof(HasOverride));
        OnPropertyChanged(nameof(OverrideText));
    }

    // ---- import / export ----------------------------------------------------------------------------------------

    private async Task ImportAsync()
    {
        var path = _files.PickOpen("Profile files (*.json)|*.json");
        if (path is null) return;
        try
        {
            var json = await File.ReadAllTextAsync(path).ConfigureAwait(false);
            var added = await _catalog.ImportAsync(json).ConfigureAwait(false);
            Post(() => { StatusText = Loc.Format("Profiles.Imported", added.Count); StatusTone = Tone.Good; });
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            Post(() => AddError(Loc.Format("Profiles.ImportFailed", ProfileMessages.Error(Loc, ex))));
        }
    }

    internal void Export(Profile profile)
    {
        var path = _files.PickSave("Profile files (*.json)|*.json", profile.Name + ".json");
        if (path is null) return;
        try
        {
            File.WriteAllText(path, _catalog.Export(profile.Id));
            StatusText = Loc.Format("Profiles.Exported", profile.Name);
            StatusTone = Tone.Good;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AddError(Loc.Format("Profiles.ExportFailed", ex.Message)); }
    }

    // ---- automation ---------------------------------------------------------------------------------------------

    internal async Task SetRuleEnabledAsync(AutomationRule rule, bool enabled)
    {
        try { await _engine.SetEnabledAsync(rule.Id, enabled).ConfigureAwait(false); }
        catch (Exception ex) { Fail(ex); }
    }

    internal Task DeleteRuleAsync(AutomationRule rule) => _engine.DeleteRuleAsync(rule.Id);

    private async Task SaveRuleAsync()
    {
        if (RuleEditor is not { } e) return;
        if (e.Build(Loc) is not { } rule) return;
        await _engine.SaveRuleAsync(rule).ConfigureAwait(false);
        Post(() => RuleEditor = null);
    }

    /// <summary>The profiles a rule can target.</summary>
    public IReadOnlyList<Profile> AvailableProfiles => _catalog.Profiles;

    // ---- rebuild ------------------------------------------------------------------------------------------------

    private void RebuildCards()
    {
        var st = _state.State;
        Cards.Clear();
        foreach (var p in _catalog.Profiles) Cards.Add(new ProfileCardViewModel(this, p, st.ActiveProfileId == p.Id, st.ActiveProfileId == p.Id && st.ActiveIsPartial, Loc));
        OnPropertyChanged(nameof(ActiveText));
    }

    private void RebuildRules()
    {
        Rules.Clear();
        foreach (var r in _engine.Rules) Rules.Add(new RuleRowViewModel(this, r, _catalog.Get(r.ProfileId) is { } rp ? ProfileText.Name(Loc, rp) : Loc["Profiles.Missing"], Loc));
    }

    private async Task ReloadHistoryAsync()
    {
        var entries = await _history.ListAsync(50).ConfigureAwait(false);
        Post(() =>
        {
            History.Clear();
            foreach (var h in entries)
                History.Add(new HistoryRow(h.TimestampUtc.ToLocalTime().ToString("g", Loc.Culture), ProfileText.Name(Loc, h.ProfileId, h.ProfileName), Loc[$"Profiles.Trigger.{h.Trigger}"],
                    Loc[$"Profiles.Status.{h.Status}"], h.Message, ToneOf(h.Status)));
            OnPropertyChanged(nameof(HasHistory));
        });
    }

    private void AddError(string message)
    {
        Errors.Insert(0, $"{DateTime.Now:t} {message}");
        while (Errors.Count > 20) Errors.RemoveAt(Errors.Count - 1);
        OnPropertyChanged(nameof(HasErrors));
    }

    private void ClearErrors() { Errors.Clear(); OnPropertyChanged(nameof(HasErrors)); }

    /// <summary>One-line-per-area description of what a profile changes.</summary>
    public static string Summarize(Profile p, ILocalizer loc)
    {
        var parts = new List<string>();
        if (p.Display.Any)
        {
            var d = new List<string>();
            if (p.Display.HasResolution) d.Add($"{p.Display.Width} × {p.Display.Height}");
            if (p.Display.RefreshRate is { } r) d.Add(r.ToString());
            if (p.Display.Orientation is { } o) d.Add(loc[$"Orientation.{o}"]);
            parts.Add(loc["Summary.Display"] + " " + string.Join(" · ", d));
        }
        if (p.Monitor.Any)
            parts.Add(loc["Summary.Monitor"] + " " + string.Join(" · ", p.Monitor.Requested().Select(x => $"{loc[$"Feature.{x.Feature}"]} {x.Percent} %")));
        return parts.Count == 0 ? loc["Summary.None"] : string.Join("\n", parts);
    }
}

/// <summary>Editor for an automation rule.</summary>
public sealed class RuleEditor : ObservableObject
{
    private string _name;
    private ChoiceItem<AutomationTrigger> _trigger;
    private ChoiceItem<Guid>? _profile;
    private string _time = "22:00";
    private string _executable = "cs2.exe";
    private bool _restore = true;
    private string _error = "";

    /// <summary>Creates a rule editor with defaults.</summary>
    public RuleEditor(ProfilesViewModel owner, ILocalizer loc)
    {
        foreach (var t in new[] { AutomationTrigger.TimeOfDay, AutomationTrigger.ApplicationRunning, AutomationTrigger.Startup, AutomationTrigger.SessionUnlock, AutomationTrigger.AppExit })
            Triggers.Add(new(t, loc[$"Trigger.{t}"]));
        foreach (var p in owner.AvailableProfiles) Profiles.Add(new(p.Id, ProfileText.Name(loc, p)));
        _trigger = Triggers[0];
        _profile = Profiles.FirstOrDefault();
        _name = loc["Rule.NewName"];
    }

    /// <summary>Trigger choices.</summary>
    public ObservableCollection<ChoiceItem<AutomationTrigger>> Triggers { get; } = [];
    /// <summary>Profile choices.</summary>
    public ObservableCollection<ChoiceItem<Guid>> Profiles { get; } = [];
    /// <summary>Name.</summary>
    public string Name { get => _name; set => SetField(ref _name, value); }
    /// <summary>Trigger.</summary>
    public ChoiceItem<AutomationTrigger> Trigger
    {
        get => _trigger;
        set { if (value is not null && SetField(ref _trigger, value)) { OnPropertyChanged(nameof(IsTime)); OnPropertyChanged(nameof(IsApp)); } }
    }
    /// <summary>Profile.</summary>
    public ChoiceItem<Guid>? Profile { get => _profile; set => SetField(ref _profile, value); }
    /// <summary>HH:mm.</summary>
    public string Time { get => _time; set => SetField(ref _time, value); }
    /// <summary>Executable file name.</summary>
    public string Executable { get => _executable; set => SetField(ref _executable, value); }
    /// <summary>Restore previous profile when the application closes.</summary>
    public bool RestorePrevious { get => _restore; set => SetField(ref _restore, value); }
    /// <summary>True for a time rule.</summary>
    public bool IsTime => _trigger.Value == AutomationTrigger.TimeOfDay;
    /// <summary>True for an application rule.</summary>
    public bool IsApp => _trigger.Value == AutomationTrigger.ApplicationRunning;
    /// <summary>Validation message.</summary>
    public string Error { get => _error; set { if (SetField(ref _error, value)) OnPropertyChanged(nameof(HasError)); } }
    /// <summary>True when there is an error.</summary>
    public bool HasError => _error.Length > 0;

    /// <summary>Builds the rule. New rules start disabled: the user enables them on purpose.</summary>
    public AutomationRule? Build(ILocalizer loc)
    {
        Error = "";
        if (Profile is null) { Error = loc["Rule.NeedProfile"]; return null; }
        TimeOnly? time = null;
        if (IsTime)
        {
            if (!TimeOnly.TryParseExact(Time.Trim(), ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)) { Error = loc["Rule.BadTime"]; return null; }
            time = t;
        }
        string? exe = null;
        if (IsApp)
        {
            exe = Executable.Trim();
            if (exe.Length == 0 || exe.IndexOfAny(['\\', '/', ':']) >= 0) { Error = loc["Rule.BadExecutable"]; return null; }
        }
        return new AutomationRule
        {
            Name = string.IsNullOrWhiteSpace(Name) ? Trigger.Text : Name.Trim(), Enabled = false, Trigger = Trigger.Value, Time = time,
            ProfileId = Profile.Value, ExecutableName = exe, RestorePreviousOnClose = IsApp && RestorePrevious,
        };
    }
}

using System.Collections.ObjectModel;
using AocControlCenter.App.Localization;
using AocControlCenter.App.Mvvm;
using AocControlCenter.App.Services;
using AocControlCenter.Core.Monitors;

namespace AocControlCenter.App.ViewModels;

/// <summary>One monitor in the selector.</summary>
public sealed class MonitorItemViewModel : ObservableObject
{
    /// <summary>Creates an item.</summary>
    public MonitorItemViewModel(string key, string title, string subtitle, string detail, string warning, bool isPresent, bool isSelectable)
    {
        Key = key; Title = title; Subtitle = subtitle; Detail = detail; Warning = warning; IsPresent = isPresent; IsSelectable = isSelectable;
    }

    /// <summary>Stable identity key.</summary>
    public string Key { get; }
    /// <summary>Model or best available name.</summary>
    public string Title { get; }
    /// <summary>Manufacturer, connection and resolution.</summary>
    public string Subtitle { get; }
    /// <summary>Display name and hardware ID.</summary>
    public string Detail { get; }
    /// <summary>Warning about duplicates or missing DDC/CI, or empty.</summary>
    public string Warning { get; }
    /// <summary>False for a remembered monitor that is not connected.</summary>
    public bool IsPresent { get; }
    /// <summary>False when the monitor cannot be told apart from another one.</summary>
    public bool IsSelectable { get; }
    /// <summary>Tone of the status dot.</summary>
    public Tone Tone => !IsPresent ? Tone.Bad : !IsSelectable ? Tone.Warning : Tone.Good;
}

/// <summary>
/// Lists every connected physical monitor and lets the user choose which one the app controls. The choice is remembered
/// by hardware ID and device instance, never by position.
/// </summary>
public sealed class MonitorSelectorViewModel : ObservableObject
{
    private readonly IMonitorSession _session;
    private readonly ILocalizer _loc;
    private readonly OperationLog _log;
    private MonitorItemViewModel? _selected;
    private bool _suppress;

    /// <summary>Creates the selector.</summary>
    public MonitorSelectorViewModel(IMonitorSession session, ILocalizer loc, OperationLog log)
    {
        _session = session;
        _loc = loc;
        _log = log;
        RefreshCommand = new AsyncRelayCommand(() => _session.RefreshAsync(),
            ex => _log.Add(OperationLevel.Error, "UI", "Refresh failed.", ex.ToString()));
        _session.StateChanged += (_, _) => Rebuild();
        _loc.CultureChanged += (_, _) => RebuildOnUi();
        Rebuild();
    }

    /// <summary>Connected monitors (plus the remembered one when it is absent).</summary>
    public ObservableCollection<MonitorItemViewModel> Items { get; } = [];

    /// <summary>Re-reads the monitors and reconnects.</summary>
    public AsyncRelayCommand RefreshCommand { get; }

    /// <summary>The monitor being controlled. Setting it from the UI selects that monitor.</summary>
    public MonitorItemViewModel? SelectedItem
    {
        get => _selected;
        set
        {
            if (_suppress || value is null || ReferenceEquals(value, _selected)) return;
            if (!value.IsPresent || !value.IsSelectable)
            {
                _ = ResyncAsync();   // not a valid target: put the highlight back where it was
                return;
            }
            _selected = value;
            OnPropertyChanged();
            _ = SelectAsync(value.Key);
        }
    }

    /// <summary>True when any monitor is listed.</summary>
    public bool HasItems => Items.Count > 0;

    /// <summary>Connection status of the selected monitor, localized.</summary>
    public string StatusText => _loc[$"Connection.{_session.State.Status}"];

    /// <summary>Tone of <see cref="StatusText"/>.</summary>
    public Tone StatusTone => _session.State.Status switch
    {
        ConnectionStatus.Connected => Tone.Good,
        ConnectionStatus.Detecting => Tone.Neutral,
        _ => Tone.Warning,
    };

    /// <summary>Explanation when the monitor is not usable, otherwise empty.</summary>
    public string Hint => _session.State.Status is ConnectionStatus.Connected or ConnectionStatus.Detecting ? "" : _loc[_session.State.MessageKey];

    /// <summary>True when <see cref="Hint"/> has text.</summary>
    public bool HasHint => Hint.Length > 0;

    /// <summary>Selects a monitor by key (used by the UI and by tests).</summary>
    public async Task SelectAsync(string key)
    {
        try { await _session.SelectMonitorAsync(key); }
        catch (Exception ex) { _log.Add(OperationLevel.Error, "UI", "Selecting the monitor failed.", ex.ToString()); }
    }

    private async Task ResyncAsync()
    {
        await Task.Yield();
        OnPropertyChanged(nameof(SelectedItem));
    }

    private string Name(MonitorChoice c) => c.Model ?? c.Description ?? c.HardwareId ?? _loc["Monitor.Unknown"];

    private MonitorItemViewModel ToItem(MonitorChoice c)
    {
        var parts = new List<string>();
        if (c.Manufacturer is { } m) parts.Add(m);
        if (c.Connection != DisplayOutputTechnology.Unknown) parts.Add(_loc[$"Output.{c.Connection}"]);
        if (c.Width is { } w && c.Height is { } h) parts.Add($"{w} × {h}");

        var detail = string.Join(" · ", new[] { c.GdiDeviceName, c.HardwareId }.Where(x => !string.IsNullOrEmpty(x)));
        var warning = c.Indistinguishable ? _loc["Monitor.Indistinguishable"]
            : c.DuplicateHardwareId ? _loc["Monitor.Duplicate"]
            : !c.DdcWorking ? _loc["Monitor.NoDdc"] : "";
        return new MonitorItemViewModel(c.Key, Name(c), string.Join(" · ", parts), detail, warning, isPresent: true, isSelectable: c.IsSelectable);
    }

    // The language can change from any thread; the bound collection may only change on the UI thread.
    private void RebuildOnUi()
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) Rebuild();
        else dispatcher.BeginInvoke(new Action(Rebuild));
    }

    private void Rebuild()
    {
        var state = _session.State;
        _suppress = true;
        try
        {
            Items.Clear();
            foreach (var c in state.Choices) Items.Add(ToItem(c));

            // The remembered monitor is gone: show it as absent, never swap in another one.
            if (state.Saved is { } saved && state.Selected is null && state.Selection is SelectionOutcome.NotFound or SelectionOutcome.ModelMismatch)
            {
                Items.Insert(0, new MonitorItemViewModel("saved:" + saved.DeviceId, saved.DisplayName ?? saved.Model ?? saved.HardwareId ?? _loc["Monitor.Unknown"],
                    _loc["Monitor.NotConnected"], saved.HardwareId ?? "", "", isPresent: false, isSelectable: false));
            }

            _selected = state.Selected is { } sel ? Items.FirstOrDefault(i => i.Key == sel.Key)
                : state.Selection is SelectionOutcome.NotFound or SelectionOutcome.ModelMismatch ? Items.FirstOrDefault(i => !i.IsPresent)
                : null;
        }
        finally { _suppress = false; }
        OnPropertyChanged(nameof(SelectedItem));
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusTone));
        OnPropertyChanged(nameof(Hint));
        OnPropertyChanged(nameof(HasHint));
    }
}

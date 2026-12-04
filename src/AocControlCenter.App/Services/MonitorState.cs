using AocControlCenter.Core.Diagnostics;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Settings;
using AocControlCenter.Core.Vcp;

namespace AocControlCenter.App.Services;

/// <summary>Whether a monitor is currently available.</summary>
public enum ConnectionStatus
{
    /// <summary>Discovery is running and no monitor has been found yet.</summary>
    Detecting,
    /// <summary>A physical monitor was found.</summary>
    Connected,
    /// <summary>Discovery finished and found no physical monitor.</summary>
    Disconnected,
    /// <summary>Discovery itself failed.</summary>
    Error,
    /// <summary>Monitors are connected but none is selected (several, or an ambiguous identity): the user must choose.</summary>
    SelectionRequired,
}

/// <summary>A value read from the monitor.</summary>
/// <param name="Current">Current value.</param>
/// <param name="Maximum">Maximum, for continuous features.</param>
/// <param name="Description">Provisional description for discrete features.</param>
public sealed record FeatureReading(uint Current, uint? Maximum, string? Description);

/// <summary>Immutable snapshot of everything the UI shows about the monitor. All values come from real services.</summary>
public sealed record MonitorState
{
    /// <summary>State before the first discovery finished.</summary>
    public static MonitorState Initial { get; } = new() { Status = ConnectionStatus.Detecting, IsBusy = true };

    /// <summary>Connection status.</summary>
    public required ConnectionStatus Status { get; init; }
    /// <summary>True while a discovery is running.</summary>
    public bool IsBusy { get; init; }
    /// <summary>When the data was read (UTC).</summary>
    public DateTimeOffset? UpdatedAtUtc { get; init; }
    /// <summary>Full discovery report.</summary>
    public DiscoveryReport? Report { get; init; }
    /// <summary>The monitor the UI controls: the selected one, never "the first one found".</summary>
    public MonitorDiagnosticResult? Monitor { get; init; }
    /// <summary>Every connected physical monitor, for the selector.</summary>
    public IReadOnlyList<MonitorChoice> Choices { get; init; } = [];
    /// <summary>The selected monitor's entry in <see cref="Choices"/>.</summary>
    public MonitorChoice? Selected { get; init; }
    /// <summary>How the selection was determined.</summary>
    public SelectionOutcome Selection { get; init; } = SelectionOutcome.NoMonitors;
    /// <summary>The remembered monitor identity, which may not be connected right now.</summary>
    public SavedMonitor? Saved { get; init; }
    /// <summary>Current mode of the display this monitor is on.</summary>
    public DisplayModeInfo? Mode { get; init; }
    /// <summary>Current mode of every display.</summary>
    public IReadOnlyList<DisplayModeInfo> AllModes { get; init; } = [];
    /// <summary>Technical description when <see cref="Status"/> is <see cref="ConnectionStatus.Error"/>, or mode-read failures.</summary>
    public string? ErrorMessage { get; init; }
    /// <summary>Values confirmed by a verified write since discovery.</summary>
    public IReadOnlyDictionary<byte, uint> Confirmed { get; init; } = new Dictionary<byte, uint>();

    /// <summary>Display model: from capabilities when available, otherwise the Windows description.</summary>
    public string? ModelName =>
        Monitor?.CapabilitiesQuery.Capabilities?.Model ?? Monitor?.Device.Identity.PhysicalDescription;

    /// <summary>Selector for the writer. Null when no monitor is selected and connected.</summary>
    public MonitorSelector? Selector => Selected?.ToSelector();

    /// <summary>Resource key of the message that explains the current state.</summary>
    public string MessageKey => Status == ConnectionStatus.Disconnected && Selection == SelectionOutcome.NotFound
        ? "Connection.Message.SelectedMissing"
        : Status == ConnectionStatus.Disconnected && Selection == SelectionOutcome.ModelMismatch
            ? "Connection.Message.ModelMismatch"
            : Status == ConnectionStatus.SelectionRequired && Selection == SelectionOutcome.Ambiguous
                ? "Connection.Message.Ambiguous"
                : $"Connection.Message.{Status}";

    /// <summary>The feature report for a VCP code.</summary>
    public VcpFeature? Feature(byte code) => Monitor?.Features.FirstOrDefault(f => f.Code == code);

    /// <summary>The latest known value for a code: a verified write wins over the discovery read.</summary>
    public FeatureReading? Reading(byte code)
    {
        var f = Feature(code);
        if (f?.Value is not { } v) return null;
        var current = Confirmed.TryGetValue(code, out var c) ? c : v.Current;
        // A confirmed write changes the value, so a discrete description must follow the value, not the earlier read.
        var description = f.Kind == VcpFeatureKind.NonContinuous
            ? (Confirmed.ContainsKey(code) ? VcpInterpreter.DescribeValue(code, (byte)(current & 0xFF)) : v.Description)
            : null;
        return new FeatureReading(current, v.Maximum, description);
    }

    /// <summary>Returns a copy with a confirmed value.</summary>
    public MonitorState WithConfirmed(byte code, uint value) =>
        this with { Confirmed = new Dictionary<byte, uint>(Confirmed) { [code] = value } };
}

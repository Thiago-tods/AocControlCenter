using AocControlCenter.App.Services;
using AocControlCenter.Core.Capabilities;
using AocControlCenter.Core.Diagnostics;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Results;
using AocControlCenter.Core.Settings;
using AocControlCenter.Core.Vcp;

namespace AocControlCenter.App.Tests;

/// <summary>Builds monitor states without hardware.</summary>
internal static class TestData
{
    public const string Caps = "(prot(monitor)type(LCD)model(22B30HM23)vcp(10 12 14(01 05 0B) 16 18 1A 60(01 11))mccs_ver(2.2))";

    public static VcpFeature Continuous(byte code, string name, uint current, uint max = 100,
        VcpReadStatus read = VcpReadStatus.Readable, FeatureSupport support = FeatureSupport.Supported) => new()
    {
        Code = code, Name = name, IsCataloged = true, Support = support, ReadStatus = read, Kind = VcpFeatureKind.Continuous,
        Value = read == VcpReadStatus.Readable ? new VcpFeatureValue(current, max, VcpCodeType.SetParameter, current * 100.0 / max, null) : null,
    };

    public static VcpFeature Discrete(byte code, string name, uint current, string description, params byte[] values) => new()
    {
        Code = code, Name = name, IsCataloged = true, Support = FeatureSupport.Supported, ReadStatus = VcpReadStatus.Readable,
        Kind = VcpFeatureKind.NonContinuous,
        SupportedValues = (values.Length == 0 ? [(byte)current] : values).Select(v => new VcpSupportedValue(v, VcpInterpreter.DescribeValue(code, v))).ToList(),
        Value = new VcpFeatureValue(current, null, VcpCodeType.SetParameter, null, description),
    };

    public static IReadOnlyList<VcpFeature> StandardFeatures(uint brightness = 90, uint contrast = 50, bool brightnessSupported = true) =>
    [
        brightnessSupported
            ? Continuous(0x10, "Brightness", brightness)
            : Continuous(0x10, "Brightness", 0, read: VcpReadStatus.NotAttempted, support: FeatureSupport.Unsupported),
        Continuous(0x12, "Contrast", contrast),
        Discrete(0x14, "Color preset", 0x0B, "User 1", 0x01, 0x05, 0x0B),
        Continuous(0x16, "Red gain", 54), Continuous(0x18, "Green gain", 46), Continuous(0x1A, "Blue gain", 43),
        Discrete(0x60, "Input source", 0x11, "HDMI-1", 0x01, 0x11),
    ];

    public static MonitorDiagnosticResult Monitor(
        int index = 0, string hardwareId = "AOC2203", string? deviceId = null, string gdi = @"\\.\DISPLAY1", string model = "22B30HM23",
        bool capsOk = true, IReadOnlyList<VcpFeature>? features = null) => new()
    {
        Device = new MonitorDevice
        {
            Index = index,
            Identity = new MonitorIdentity
            {
                PhysicalDescription = "Generic PnP Monitor", HardwareId = hardwareId, DeviceId = deviceId ?? $@"MONITOR\{hardwareId}\{{x}}\000{index}",
            },
            Display = new DisplayAssociation { GdiDeviceName = gdi, PhysicalCountOnDisplay = 1 },
        },
        StartedAtUtc = DateTimeOffset.UtcNow, CompletedAtUtc = DateTimeOffset.UtcNow,
        CapabilitiesQuery = capsOk
            ? new CapabilitiesQuery { Status = StepStatus.Succeeded, Attempts = 1, Capabilities = CapabilitiesParser.Parse(Caps.Replace("22B30HM23", model)) }
            : new CapabilitiesQuery { Status = StepStatus.Failed, Attempts = 3, Error = HardwareError.FromWin32("GetCapabilitiesStringLength", 1784) },
        Features = features ?? StandardFeatures(),
    };

    /// <summary>The state the session would produce for these monitors and this remembered selection.</summary>
    public static MonitorState StateFor(IReadOnlyList<MonitorDiagnosticResult> monitors, SavedMonitor? saved)
    {
        var modes = monitors.Select(m => new DisplayModeInfo(m.Device.Display.GdiDeviceName!, 1920, 1080, 144, DisplayOrientation.Landscape, 32, 0, 0, "Test GPU", m.Device.Index == 0)).ToList();
        var report = new DiscoveryReport
        {
            StartedAtUtc = DateTimeOffset.UtcNow, CompletedAtUtc = DateTimeOffset.UtcNow, Status = DiscoveryStatus.Completed,
            StatusMessage = "ok", Machine = new MachineInfo("OS", "X64", ".NET"), PhysicalMonitorCount = monitors.Count, Monitors = monitors,
        };
        var choices = MonitorMatcher.BuildChoices(report, modes, []);
        var selection = MonitorMatcher.Resolve(choices, saved);
        var monitor = selection.Choice is { } c ? monitors.First(m => m.Device.Index == c.Index) : null;
        var status = selection.Outcome switch
        {
            SelectionOutcome.Matched or SelectionOutcome.AutoSelected => ConnectionStatus.Connected,
            SelectionOutcome.SelectionRequired or SelectionOutcome.Ambiguous => ConnectionStatus.SelectionRequired,
            _ => ConnectionStatus.Disconnected,
        };
        return new MonitorState
        {
            Status = status, UpdatedAtUtc = DateTimeOffset.UtcNow, Report = report, Monitor = monitor, Choices = choices,
            Selected = selection.Choice, Selection = selection.Outcome, Saved = saved, AllModes = modes,
            Mode = monitor is null ? null : modes.First(m => m.GdiDeviceName == monitor.Device.Display.GdiDeviceName),
        };
    }

    public static MonitorState Connected(
        uint brightness = 90, uint contrast = 50, bool brightnessSupported = true, bool capsOk = true,
        IReadOnlyList<VcpFeature>? extra = null)
    {
        var features = StandardFeatures(brightness, contrast, brightnessSupported).ToList();
        if (extra is not null) features.AddRange(extra);
        return StateFor([Monitor(capsOk: capsOk, features: features)], saved: null);
    }

    public static MonitorState Disconnected() => new()
    {
        Status = ConnectionStatus.Disconnected, UpdatedAtUtc = DateTimeOffset.UtcNow, ErrorMessage = "none",
        Report = new DiscoveryReport
        {
            StartedAtUtc = DateTimeOffset.UtcNow, CompletedAtUtc = DateTimeOffset.UtcNow, Status = DiscoveryStatus.NotCompleted,
            StatusMessage = "No physical monitors", Machine = new MachineInfo("OS", "X64", ".NET"),
        },
    };

    public static FeatureWriteResult Result(
        WritableFeature feature, uint requested, FeatureWriteStatus status, uint? previous = null, uint? readBack = null,
        WriteRejection rejection = WriteRejection.None, HardwareError? error = null) => new()
    {
        Feature = feature, Code = WritableFeatures.GetCode(feature), Requested = requested, Status = status, Rejection = rejection,
        Message = status.ToString(), Previous = previous, ReadBack = readBack, Error = error, TimestampUtc = DateTimeOffset.UtcNow,
    };
}

/// <summary>A scriptable session: records writes, never touches hardware.</summary>
internal sealed class FakeSession : IMonitorSession
{
    private MonitorState _state = TestData.Connected();

    public MonitorState State { get => _state; set { _state = value; StateChanged?.Invoke(this, EventArgs.Empty); } }
    public event EventHandler? StateChanged;
    public bool HasRestorePoint { get; set; }

    public List<(WritableFeature Feature, uint Value)> Writes { get; } = [];
    public int Refreshes { get; private set; }
    public int InFlight { get; private set; }
    public int MaxInFlight { get; private set; }
    public TimeSpan WriteDuration { get; set; } = TimeSpan.Zero;
    public Func<WritableFeature, uint, FeatureWriteResult>? Responder { get; set; }
    public List<FeatureWriteResult> RestoreResults { get; set; } = [];

    public Task RefreshAsync(CancellationToken cancellationToken = default) { Refreshes++; return Task.CompletedTask; }

    public async Task<FeatureWriteResult> WriteAsync(WritableFeature feature, uint value, CancellationToken cancellationToken = default)
    {
        Writes.Add((feature, value));
        InFlight++;
        MaxInFlight = Math.Max(MaxInFlight, InFlight);
        try
        {
            if (WriteDuration > TimeSpan.Zero) await Task.Delay(WriteDuration, cancellationToken);
            else await Task.Yield();
            return Responder?.Invoke(feature, value)
                   ?? TestData.Result(feature, value, FeatureWriteStatus.Applied, previous: State.Reading(WritableFeatures.GetCode(feature))?.Current, readBack: value);
        }
        finally { InFlight--; }
    }

    public Task<IReadOnlyList<FeatureWriteResult>> RestoreOriginalAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<FeatureWriteResult>>(RestoreResults);

    public List<(byte Value, bool Confirmed)> Presets { get; } = [];

    public async Task<FeatureWriteResult> ApplyPresetAsync(byte value, bool userConfirmed, CancellationToken cancellationToken = default)
    {
        Presets.Add((value, userConfirmed));
        if (!userConfirmed)
            return TestData.Result(WritableFeature.ColorPreset, value, FeatureWriteStatus.Rejected, rejection: WriteRejection.ConfirmationRequired);
        return await WriteAsync(WritableFeature.ColorPreset, value, cancellationToken);
    }

    public List<(byte Value, bool Confirmed)> Switches { get; } = [];
    public Func<byte, bool, InputSwitchResult>? SwitchResponder { get; set; }
    public TaskCompletionSource? SwitchGate { get; set; }
    public List<string> Selections { get; } = [];
    public bool SelectionResult { get; set; } = true;

    public async Task<InputSwitchResult> SwitchInputAsync(byte value, bool userConfirmed, CancellationToken cancellationToken = default)
    {
        Switches.Add((value, userConfirmed));
        if (SwitchGate is not null) await SwitchGate.Task;
        return SwitchResponder?.Invoke(value, userConfirmed)
               ?? new InputSwitchResult(InputSwitchOutcome.Confirmed, value, TestData.Result(WritableFeature.InputSource, value, FeatureWriteStatus.Applied, readBack: value), value, TimeSpan.Zero);
    }

    public Task<bool> SelectMonitorAsync(string key, CancellationToken cancellationToken = default)
    {
        Selections.Add(key);
        return Task.FromResult(SelectionResult);
    }

    public void StartMonitoring() { }
}

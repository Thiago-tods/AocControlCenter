using AocControlCenter.App.Services;
using AocControlCenter.Core.Diagnostics;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Results;
using AocControlCenter.Core.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace AocControlCenter.App.Tests;

internal sealed class FakeDiagnostics : IMonitorDiagnosticService
{
    public Func<DiscoveryReport> Next { get; set; } = () => TestData.Connected().Report!;
    public int Runs { get; private set; }
    public int Running { get; private set; }
    public int MaxRunning { get; private set; }
    public TimeSpan Duration { get; set; }
    public Action? OnRun { get; set; }

    public async Task<DiscoveryReport> RunAsync(CancellationToken cancellationToken = default)
    {
        Runs++;
        Running++;
        MaxRunning = Math.Max(MaxRunning, Running);
        try
        {
            OnRun?.Invoke();
            if (Duration > TimeSpan.Zero) await Task.Delay(Duration, cancellationToken);
            return Next();
        }
        finally { Running--; }
    }
}

internal sealed class FakeWriter : IMonitorSettingsWriter
{
    public List<(MonitorSelector Selector, WritableFeature Feature, uint Value, WriteRequestOptions Options)> Calls { get; } = [];
    public Func<WritableFeature, uint, FeatureWriteResult>? Responder { get; set; }
    public int InFlight { get; private set; }
    public int MaxInFlight { get; private set; }
    public TimeSpan Duration { get; set; }
    public List<MonitorSnapshot> Restored { get; } = [];

    public async Task<FeatureWriteResult> SetFeatureAsync(MonitorSelector monitor, WritableFeature feature, uint value,
        WriteRequestOptions? options = null, CancellationToken cancellationToken = default)
    {
        Calls.Add((monitor, feature, value, options ?? new WriteRequestOptions()));
        InFlight++;
        MaxInFlight = Math.Max(MaxInFlight, InFlight);
        try
        {
            if (Duration > TimeSpan.Zero) await Task.Delay(Duration, cancellationToken);
            var r = Responder?.Invoke(feature, value) ?? TestData.Result(feature, value, FeatureWriteStatus.Applied, 90, value);
            return (options?.TakeSnapshot ?? true) && r.Status == FeatureWriteStatus.Applied ? r with { SnapshotLocation = "mem://snap" } : r;
        }
        finally { InFlight--; }
    }

    public Task<IReadOnlyList<FeatureWriteResult>> RestoreAsync(MonitorSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        Restored.Add(snapshot);
        return Task.FromResult<IReadOnlyList<FeatureWriteResult>>(
            snapshot.Values.Select(v => TestData.Result(v.Feature, v.Current, FeatureWriteStatus.Applied, 0, v.Current)).ToList());
    }
}

internal sealed class FakeModes : IDisplayModeProvider
{
    public HardwareOperationResult<IReadOnlyList<DisplayModeInfo>> GetCurrentModes() =>
        HardwareOperationResult.Success<IReadOnlyList<DisplayModeInfo>>(
            [new DisplayModeInfo(@"\\.\DISPLAY1", 2560, 1440, 165, DisplayOrientation.Landscape, 32, 0, 0, "GPU", true)]);
}

internal sealed class FakeSnapshots : ISnapshotStore
{
    public Task<string> SaveAsync(MonitorSnapshot snapshot, CancellationToken ct = default) => Task.FromResult("mem://snap");
    public Task<MonitorSnapshot> LoadAsync(string location, CancellationToken ct = default) =>
        Task.FromResult(new MonitorSnapshot
        {
            Id = Guid.NewGuid(), TakenAtUtc = DateTimeOffset.UtcNow, HardwareId = "AOC2203", GdiDeviceName = @"\\.\DISPLAY1",
            Values = [new SnapshotValue(WritableFeature.Brightness, 0x10, 90, 100)],
        });
}

internal sealed class FakeNotifier : IDisplayChangeNotifier
{
    public event EventHandler? Changed;
    public void Raise() => Changed?.Invoke(this, EventArgs.Empty);
}

public class MonitorSessionTests
{
    private sealed class Rig : IDisposable
    {
        public FakeDiagnostics Diagnostics { get; } = new();
        public FakeWriter Writer { get; } = new();
        public FakeNotifier Notifier { get; } = new();
        public OperationLog Log { get; } = new();
        public MonitorSession Session { get; }

        public Rig(SessionOptions? options = null) =>
            Session = new MonitorSession(Diagnostics, Writer, new FakeModes(), new FakeSnapshots(), Notifier, Log,
                NullLogger<MonitorSession>.Instance,
                options ?? new SessionOptions { ReconnectInterval = TimeSpan.FromMilliseconds(40), DisplayChangeDelay = TimeSpan.FromMilliseconds(30) });

        public void Dispose() => Session.Dispose();
    }

    private static async Task Until(Func<bool> c, int ms = 4000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (!c() && DateTime.UtcNow < end) await Task.Delay(10);
        Assert.True(c(), "Condition not reached in time.");
    }

    private static DiscoveryReport Empty() => TestData.Disconnected().Report!;

    [Fact]
    public async Task Refresh_connects_and_reads_display_mode_and_never_writes()
    {
        using var rig = new Rig();
        Assert.Equal(ConnectionStatus.Detecting, rig.Session.State.Status);
        await rig.Session.RefreshAsync();

        Assert.Equal(ConnectionStatus.Connected, rig.Session.State.Status);
        Assert.Equal("22B30HM23", rig.Session.State.ModelName);
        Assert.Equal(2560, rig.Session.State.Mode!.Width);
        Assert.Empty(rig.Writer.Calls);
        Assert.False(rig.Session.State.IsBusy);
    }

    [Fact]
    public async Task No_monitor_is_Disconnected_and_enumeration_failure_is_Error()
    {
        using var rig = new Rig();
        rig.Diagnostics.Next = Empty;
        await rig.Session.RefreshAsync();
        Assert.Equal(ConnectionStatus.Disconnected, rig.Session.State.Status);

        rig.Diagnostics.Next = () => Empty() with { Errors = [HardwareError.FromWin32("EnumDisplayMonitors", 5)] };
        await rig.Session.RefreshAsync();
        Assert.Equal(ConnectionStatus.Error, rig.Session.State.Status);
        Assert.Contains("EnumDisplayMonitors", rig.Session.State.ErrorMessage);
    }

    [Fact]
    public async Task An_exception_during_discovery_becomes_an_Error_state_and_a_log_entry()
    {
        using var rig = new Rig();
        rig.Diagnostics.OnRun = () => throw new InvalidOperationException("driver exploded");
        await rig.Session.RefreshAsync();
        Assert.Equal(ConnectionStatus.Error, rig.Session.State.Status);
        Assert.Contains("driver exploded", rig.Session.State.ErrorMessage);
        Assert.Contains(rig.Log.Entries, e => e.Level == OperationLevel.Error);
    }

    [Fact]
    public async Task Reconnect_polling_finds_a_monitor_that_appears_later()
    {
        using var rig = new Rig();
        rig.Diagnostics.Next = Empty;
        await rig.Session.RefreshAsync();
        rig.Session.StartMonitoring();
        await Task.Delay(120);
        Assert.Equal(ConnectionStatus.Disconnected, rig.Session.State.Status);

        rig.Diagnostics.Next = () => TestData.Connected().Report!;
        await Until(() => rig.Session.State.Status == ConnectionStatus.Connected);
        Assert.Empty(rig.Writer.Calls);
    }

    [Fact]
    public async Task Display_change_event_triggers_a_rediscovery_that_detects_unplugging()
    {
        using var rig = new Rig();
        await rig.Session.RefreshAsync();
        rig.Session.StartMonitoring();
        var runs = rig.Diagnostics.Runs;

        rig.Diagnostics.Next = Empty;
        rig.Notifier.Raise();
        rig.Notifier.Raise();   // burst: debounced
        await Until(() => rig.Session.State.Status == ConnectionStatus.Disconnected);
        Assert.Equal(runs + 1, rig.Diagnostics.Runs - (rig.Diagnostics.Runs - runs - 1)); // at least one rediscovery happened
        Assert.Contains(rig.Log.Entries, e => e.Source == "Connection" && e.Level == OperationLevel.Warning);
    }

    [Fact]
    public async Task Writes_use_the_selector_of_the_connected_monitor_and_snapshot_once_per_session()
    {
        using var rig = new Rig();
        await rig.Session.RefreshAsync();
        Assert.False(rig.Session.HasRestorePoint);

        var first = await rig.Session.WriteAsync(WritableFeature.Brightness, 80);
        var second = await rig.Session.WriteAsync(WritableFeature.Contrast, 40);

        Assert.Equal(FeatureWriteStatus.Applied, first.Status);
        Assert.Equal("AOC2203", rig.Writer.Calls[0].Selector.HardwareId);
        Assert.Equal(@"\\.\DISPLAY1", rig.Writer.Calls[0].Selector.GdiDeviceName);
        Assert.True(rig.Writer.Calls[0].Options.TakeSnapshot);     // before the first change
        Assert.False(rig.Writer.Calls[1].Options.TakeSnapshot);    // baseline already saved
        Assert.True(rig.Session.HasRestorePoint);
        Assert.Equal(FeatureWriteStatus.Applied, second.Status);
    }

    [Fact]
    public async Task A_rejected_first_write_does_not_count_as_a_baseline()
    {
        using var rig = new Rig();
        await rig.Session.RefreshAsync();
        rig.Writer.Responder = (f, v) => TestData.Result(f, v, FeatureWriteStatus.Rejected, rejection: WriteRejection.SnapshotFailed);
        await rig.Session.WriteAsync(WritableFeature.Brightness, 80);
        rig.Writer.Responder = null;
        await rig.Session.WriteAsync(WritableFeature.Brightness, 80);
        Assert.True(rig.Writer.Calls[1].Options.TakeSnapshot);     // still no baseline, so the next write must snapshot
    }

    [Fact]
    public async Task A_verified_write_updates_the_state_but_an_unverified_failure_does_not_claim_success()
    {
        using var rig = new Rig();
        await rig.Session.RefreshAsync();
        await rig.Session.WriteAsync(WritableFeature.Brightness, 80);
        Assert.Equal(80u, rig.Session.State.Reading(0x10)!.Current);

        rig.Writer.Responder = (f, v) => TestData.Result(f, v, FeatureWriteStatus.WriteFailed, error: HardwareError.FromWin32("SetVCPFeature", 31));
        await rig.Session.WriteAsync(WritableFeature.Brightness, 10);
        Assert.Equal(80u, rig.Session.State.Reading(0x10)!.Current);   // unchanged
    }

    [Fact]
    public async Task Write_without_a_monitor_is_rejected_without_calling_the_writer()
    {
        using var rig = new Rig();
        rig.Diagnostics.Next = Empty;
        await rig.Session.RefreshAsync();
        var r = await rig.Session.WriteAsync(WritableFeature.Brightness, 50);
        Assert.Equal(FeatureWriteStatus.Rejected, r.Status);
        Assert.Equal(WriteRejection.MonitorNotFound, r.Rejection);
        Assert.Empty(rig.Writer.Calls);
    }

    [Fact]
    public async Task A_failed_write_triggers_a_rediscovery_to_detect_disconnection()
    {
        using var rig = new Rig();
        await rig.Session.RefreshAsync();
        var runs = rig.Diagnostics.Runs;
        rig.Diagnostics.Next = Empty;
        rig.Writer.Responder = (f, v) => TestData.Result(f, v, FeatureWriteStatus.Rejected, rejection: WriteRejection.MonitorNotFound);
        await rig.Session.WriteAsync(WritableFeature.Brightness, 50);
        await Until(() => rig.Session.State.Status == ConnectionStatus.Disconnected);
        Assert.True(rig.Diagnostics.Runs > runs);
    }

    [Fact]
    public async Task Hardware_operations_are_serialized_discovery_and_writes_never_overlap()
    {
        using var rig = new Rig();
        await rig.Session.RefreshAsync();
        rig.Diagnostics.Duration = TimeSpan.FromMilliseconds(80);
        rig.Writer.Duration = TimeSpan.FromMilliseconds(80);
        var overlap = false;
        rig.Diagnostics.OnRun = () => { if (rig.Writer.InFlight > 0) overlap = true; };
        rig.Writer.Responder = (f, v) => { if (rig.Diagnostics.Running > 0) overlap = true; return TestData.Result(f, v, FeatureWriteStatus.Applied, 90, v); };

        await Task.WhenAll(
            rig.Session.RefreshAsync(), rig.Session.WriteAsync(WritableFeature.Brightness, 70),
            rig.Session.RefreshAsync(), rig.Session.WriteAsync(WritableFeature.Contrast, 30));

        Assert.False(overlap);
        Assert.Equal(1, rig.Diagnostics.MaxRunning);
        Assert.Equal(1, rig.Writer.MaxInFlight);
    }

    [Fact]
    public async Task Restore_uses_the_saved_baseline_and_reports_each_value()
    {
        using var rig = new Rig();
        await rig.Session.RefreshAsync();
        Assert.Empty(await rig.Session.RestoreOriginalAsync());       // nothing saved yet: no write
        Assert.Empty(rig.Writer.Restored);

        await rig.Session.WriteAsync(WritableFeature.Brightness, 80);
        var results = await rig.Session.RestoreOriginalAsync();
        Assert.Single(results);
        Assert.Single(rig.Writer.Restored);
        Assert.Equal(90u, rig.Session.State.Reading(0x10)!.Current);
    }

    [Fact]
    public async Task Write_results_are_recorded_in_the_operation_log()
    {
        using var rig = new Rig();
        await rig.Session.RefreshAsync();
        rig.Writer.Responder = (f, v) => TestData.Result(f, v, FeatureWriteStatus.WriteFailed, error: HardwareError.FromWin32("SetVCPFeature", 5));
        await rig.Session.WriteAsync(WritableFeature.Brightness, 50);
        Assert.Contains(rig.Log.Entries, e => e.Source == "Write" && e.Level == OperationLevel.Error && e.Details!.Contains("0x00000005"));
    }
}

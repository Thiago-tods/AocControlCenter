using AocControlCenter.App.Services;
using AocControlCenter.Core.Diagnostics;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Results;
using AocControlCenter.Core.Settings;
using AocControlCenter.Core.Vcp;
using Microsoft.Extensions.Logging.Abstractions;

namespace AocControlCenter.App.Tests;

internal sealed class MemorySelectionStore : ISelectedMonitorStore
{
    public SavedMonitor? Value { get; set; }
    public bool Corrupt { get; set; }
    public int Saves { get; private set; }
    public Task<SavedMonitor?> LoadAsync(CancellationToken ct = default) =>
        Corrupt ? throw new System.IO.InvalidDataException("corrupt") : Task.FromResult(Value);
    public Task SaveAsync(SavedMonitor? monitor, CancellationToken ct = default) { Saves++; Value = monitor; return Task.CompletedTask; }
}

internal sealed class MultiModes(params string[] displays) : IDisplayModeProvider
{
    public HardwareOperationResult<IReadOnlyList<DisplayModeInfo>> GetCurrentModes() =>
        HardwareOperationResult.Success<IReadOnlyList<DisplayModeInfo>>(
            displays.Select((d, i) => new DisplayModeInfo(d, 1920, 1080, 60, DisplayOrientation.Landscape, 32, 0, 0, "GPU", i == 0)).ToList());
}

internal sealed class FixedConnections : IDisplayConnectionProvider
{
    public HardwareOperationResult<IReadOnlyList<DisplayConnectionInfo>> GetConnections() =>
        HardwareOperationResult.Success<IReadOnlyList<DisplayConnectionInfo>>(
            [new DisplayConnectionInfo(@"\\.\DISPLAY1", DisplayOutputTechnology.HDMI, "22B30HM23", null)]);
}

public class Sprint4SessionTests
{
    private const string Aoc = "AOC2203|MONITOR\\AOC2203\\{x}\\0000";

    private sealed class Rig : IDisposable
    {
        public FakeDiagnostics Diagnostics { get; } = new();
        public FakeWriter Writer { get; } = new();
        public MemorySelectionStore Store { get; } = new();
        public OperationLog Log { get; } = new();
        public MonitorSession Session { get; }

        public Rig(MemorySelectionStore? store = null, SessionOptions? options = null)
        {
            Store = store ?? new MemorySelectionStore();
            Session = new MonitorSession(Diagnostics, Writer, new MultiModes(@"\\.\DISPLAY1", @"\\.\DISPLAY2"), new FakeSnapshots(), new FakeNotifier(),
                Log, NullLogger<MonitorSession>.Instance,
                options ?? new SessionOptions
                {
                    ReconnectInterval = TimeSpan.FromMilliseconds(40), DisplayChangeDelay = TimeSpan.FromMilliseconds(30),
                    InputRecoveryTimeout = TimeSpan.FromMilliseconds(300), InputRecoveryInterval = TimeSpan.FromMilliseconds(20),
                }, new FixedConnections(), Store);
        }

        public void Show(params MonitorDiagnosticResult[] monitors) => Diagnostics.Next = () => ReportOf(monitors);
        public void Dispose() => Session.Dispose();
    }

    private static DiscoveryReport ReportOf(IReadOnlyList<MonitorDiagnosticResult> monitors) =>
        TestData.StateFor(monitors, saved: null).Report!;

    private static MonitorDiagnosticResult Aoc0(string gdi = @"\\.\DISPLAY1", IReadOnlyList<VcpFeature>? features = null) =>
        TestData.Monitor(0, "AOC2203", gdi: gdi, features: features);
    private static MonitorDiagnosticResult Dell1() => TestData.Monitor(1, "DEL4000", gdi: @"\\.\DISPLAY2", model: "U2415");

    private static IReadOnlyList<VcpFeature> WithInput(uint current)
    {
        var list = TestData.StandardFeatures().Where(f => f.Code != 0x60).ToList();
        list.Add(TestData.Discrete(0x60, "Input source", current, "x", 0x01, 0x11));
        return list;
    }

    private static async Task Until(Func<bool> c, int ms = 4000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (!c() && DateTime.UtcNow < end) await Task.Delay(10);
        Assert.True(c(), "Condition not reached in time.");
    }

    [Fact]
    public async Task Two_monitors_and_no_saved_choice_never_connect_and_never_write()
    {
        using var rig = new Rig();
        rig.Show(Dell1(), Aoc0());   // the Dell is enumerated first on purpose
        await rig.Session.RefreshAsync();

        Assert.Equal(ConnectionStatus.SelectionRequired, rig.Session.State.Status);
        Assert.Equal(2, rig.Session.State.Choices.Count);
        Assert.Null(rig.Session.State.Selector);
        var r = await rig.Session.WriteAsync(WritableFeature.Brightness, 50);
        Assert.Equal(WriteRejection.MonitorNotFound, r.Rejection);
        Assert.Empty(rig.Writer.Calls);
        Assert.Null(rig.Store.Value);
    }

    [Fact]
    public async Task Selecting_a_monitor_connects_it_saves_the_identity_and_targets_the_writer_at_it()
    {
        using var rig = new Rig();
        rig.Show(Dell1(), Aoc0());
        await rig.Session.RefreshAsync();
        var aocKey = rig.Session.State.Choices.Single(c => c.HardwareId == "AOC2203").Key;

        Assert.True(await rig.Session.SelectMonitorAsync(aocKey));
        Assert.Equal(ConnectionStatus.Connected, rig.Session.State.Status);
        Assert.Equal("22B30HM23", rig.Session.State.ModelName);
        Assert.Equal("AOC2203", rig.Store.Value!.HardwareId);
        Assert.NotNull(rig.Store.Value.DeviceId);

        await rig.Session.WriteAsync(WritableFeature.Brightness, 80);
        var selector = rig.Writer.Calls.Single().Selector;
        Assert.Equal("AOC2203", selector.HardwareId);
        Assert.Equal(rig.Store.Value.DeviceId, selector.DeviceId);
    }

    [Fact]
    public async Task Selecting_an_unknown_key_is_refused_and_changes_nothing()
    {
        using var rig = new Rig();
        rig.Show(Dell1(), Aoc0());
        await rig.Session.RefreshAsync();
        Assert.False(await rig.Session.SelectMonitorAsync("NOPE|NOPE"));
        Assert.Equal(ConnectionStatus.SelectionRequired, rig.Session.State.Status);
        Assert.Equal(0, rig.Store.Saves);
    }

    [Fact]
    public async Task The_saved_monitor_is_found_after_a_restart_even_when_the_enumeration_order_changed()
    {
        var store = new MemorySelectionStore();
        using (var first = new Rig(store))
        {
            first.Show(TestData.Monitor(0, "AOC2203", deviceId: @"MONITOR\AOC2203\{fixed}\0001"), Dell1());
            await first.Session.RefreshAsync();
            await first.Session.SelectMonitorAsync(first.Session.State.Choices.Single(c => c.HardwareId == "AOC2203").Key);
        }

        using var second = new Rig(store);
        var aocNowSecond = TestData.Monitor(1, "AOC2203", deviceId: @"MONITOR\AOC2203\{fixed}\0001", gdi: @"\\.\DISPLAY2");
        var dellNowFirst = TestData.Monitor(0, "DEL4000", gdi: @"\\.\DISPLAY1", model: "U2415");
        second.Show(dellNowFirst, aocNowSecond);
        await second.Session.RefreshAsync();

        Assert.Equal(ConnectionStatus.Connected, second.Session.State.Status);
        Assert.Equal("AOC2203", second.Session.State.Selector!.HardwareId);
        Assert.Equal(@"\\.\DISPLAY2", second.Session.State.Selector.GdiDeviceName);
    }

    [Fact]
    public async Task When_the_selected_monitor_disappears_the_other_one_is_not_substituted_and_writes_are_refused()
    {
        using var rig = new Rig();
        rig.Show(Aoc0(), Dell1());
        await rig.Session.RefreshAsync();
        await rig.Session.SelectMonitorAsync(rig.Session.State.Choices.Single(c => c.HardwareId == "AOC2203").Key);
        Assert.Equal(ConnectionStatus.Connected, rig.Session.State.Status);

        rig.Show(TestData.Monitor(0, "DEL4000", gdi: @"\\.\DISPLAY1", model: "U2415"));   // only the Dell is left
        await rig.Session.RefreshAsync();

        Assert.Equal(ConnectionStatus.Disconnected, rig.Session.State.Status);
        Assert.Equal("Connection.Message.SelectedMissing", rig.Session.State.MessageKey);
        Assert.Null(rig.Session.State.Selector);
        Assert.Equal("AOC2203", rig.Store.Value!.HardwareId);   // still remembered
        var r = await rig.Session.WriteAsync(WritableFeature.Brightness, 10);
        Assert.Equal(WriteRejection.MonitorNotFound, r.Rejection);
        Assert.Empty(rig.Writer.Calls);
    }

    [Fact]
    public async Task The_selected_monitor_reconnects_by_itself_when_it_returns()
    {
        using var rig = new Rig();
        rig.Show(Aoc0());
        await rig.Session.RefreshAsync();    // auto-selected and remembered
        Assert.Equal("AOC2203", rig.Store.Value!.HardwareId);

        rig.Show();
        await rig.Session.RefreshAsync();
        Assert.Equal(ConnectionStatus.Disconnected, rig.Session.State.Status);

        rig.Show(Aoc0());
        rig.Session.StartMonitoring();
        await Until(() => rig.Session.State.Status == ConnectionStatus.Connected);
        Assert.Empty(rig.Writer.Calls);
    }

    [Fact]
    public async Task Two_monitors_with_the_same_identity_are_ambiguous_and_cannot_be_controlled()
    {
        using var rig = new Rig();
        var a = TestData.Monitor(0, "AOC2203", deviceId: "SAME", gdi: @"\\.\DISPLAY1");
        var b = TestData.Monitor(1, "AOC2203", deviceId: "SAME", gdi: @"\\.\DISPLAY2");
        rig.Show(a, b);
        await rig.Session.RefreshAsync();

        Assert.NotEqual(ConnectionStatus.Connected, rig.Session.State.Status);
        Assert.All(rig.Session.State.Choices, c => Assert.True(c.Indistinguishable));
        Assert.False(await rig.Session.SelectMonitorAsync(rig.Session.State.Choices[0].Key));
        Assert.Empty(rig.Writer.Calls);
    }

    [Fact]
    public async Task A_corrupt_selection_file_does_not_crash_and_does_not_pick_a_monitor_among_several()
    {
        using var rig = new Rig(new MemorySelectionStore { Corrupt = true });
        rig.Show(Dell1(), Aoc0());
        await rig.Session.RefreshAsync();
        Assert.Equal(ConnectionStatus.SelectionRequired, rig.Session.State.Status);
        Assert.Contains(rig.Log.Entries, e => e.Source == "Selection" && e.Level == OperationLevel.Warning);
    }

    [Fact]
    public async Task Choices_show_manufacturer_connection_and_resolution()
    {
        using var rig = new Rig();
        rig.Show(Aoc0(), Dell1());
        await rig.Session.RefreshAsync();
        var c = rig.Session.State.Choices.Single(x => x.HardwareId == "AOC2203");
        Assert.Equal("AOC", c.Manufacturer);
        Assert.Equal(DisplayOutputTechnology.HDMI, c.Connection);
        Assert.Equal((1920, 1080), (c.Width, c.Height));
        Assert.Equal("Dell", rig.Session.State.Choices.Single(x => x.HardwareId == "DEL4000").Manufacturer);
    }

    // ---- input switching ----------------------------------------------------------------------------------------

    [Fact]
    public async Task Input_switch_without_explicit_confirmation_sends_nothing()
    {
        using var rig = new Rig();
        rig.Show(Aoc0());
        await rig.Session.RefreshAsync();
        var r = await rig.Session.SwitchInputAsync(0x01, userConfirmed: false);
        Assert.Equal(InputSwitchOutcome.NotConfirmed, r.Outcome);
        Assert.Empty(rig.Writer.Calls);
    }

    [Fact]
    public async Task Refreshing_and_reconnecting_never_switch_the_input()
    {
        using var rig = new Rig();
        rig.Show(Aoc0());
        await rig.Session.RefreshAsync();
        rig.Show();
        await rig.Session.RefreshAsync();
        rig.Show(Aoc0());
        await rig.Session.RefreshAsync();
        Assert.Empty(rig.Writer.Calls);
    }

    [Fact]
    public async Task Confirmed_switch_asks_the_writer_for_confirmation_and_reports_the_verified_input()
    {
        using var rig = new Rig();
        rig.Show(Aoc0(features: WithInput(0x11)));
        await rig.Session.RefreshAsync();
        var r = await rig.Session.SwitchInputAsync(0x01, userConfirmed: true);

        Assert.Equal(InputSwitchOutcome.Confirmed, r.Outcome);
        var call = rig.Writer.Calls.Single();
        Assert.Equal(WritableFeature.InputSource, call.Feature);
        Assert.True(call.Options.ConfirmInputSwitch);
        Assert.Equal(0x01u, rig.Session.State.Reading(0x60)!.Current);
    }

    [Fact]
    public async Task A_command_the_monitor_did_not_confirm_is_not_reported_as_success_until_it_answers_again()
    {
        using var rig = new Rig();
        rig.Show(Aoc0(features: WithInput(0x11)));
        await rig.Session.RefreshAsync();
        rig.Writer.Responder = (f, v) => TestData.Result(f, v, FeatureWriteStatus.AppliedUnverified, 0x11, null);
        rig.Show();   // the monitor vanishes while it re-syncs
        var task = rig.Session.SwitchInputAsync(0x01, true);
        await Task.Delay(80);
        rig.Show(Aoc0(features: WithInput(0x01)));   // and returns on the new input
        var r = await task;

        Assert.Equal(InputSwitchOutcome.ConfirmedAfterReconnect, r.Outcome);
        Assert.Equal(0x01u, r.Observed);
    }

    [Fact]
    public async Task A_monitor_that_returns_on_another_input_is_a_mismatch()
    {
        using var rig = new Rig();
        rig.Show(Aoc0(features: WithInput(0x11)));
        await rig.Session.RefreshAsync();
        rig.Writer.Responder = (f, v) => TestData.Result(f, v, FeatureWriteStatus.AppliedUnverified, 0x11, 0x11);
        var r = await rig.Session.SwitchInputAsync(0x01, true);   // it keeps answering 0x11
        Assert.Equal(InputSwitchOutcome.MismatchAfterReconnect, r.Outcome);
        Assert.Equal(0x11u, r.Observed);
    }

    [Fact]
    public async Task A_monitor_that_never_answers_again_ends_in_no_response_not_success()
    {
        using var rig = new Rig();
        rig.Show(Aoc0(features: WithInput(0x11)));
        await rig.Session.RefreshAsync();
        rig.Writer.Responder = (f, v) => TestData.Result(f, v, FeatureWriteStatus.AppliedUnverified, 0x11, null);
        rig.Show();
        var r = await rig.Session.SwitchInputAsync(0x01, true);
        Assert.Equal(InputSwitchOutcome.NoResponse, r.Outcome);
        Assert.Null(r.Observed);
        Assert.Contains(rig.Log.Entries, e => e.Source == "Input" && e.Level == OperationLevel.Error);
    }

    [Fact]
    public async Task A_failed_native_command_is_reported_as_failed()
    {
        using var rig = new Rig();
        rig.Show(Aoc0(features: WithInput(0x11)));
        await rig.Session.RefreshAsync();
        rig.Writer.Responder = (f, v) => TestData.Result(f, v, FeatureWriteStatus.WriteFailed, error: HardwareError.FromWin32("SetVCPFeature", 31));
        Assert.Equal(InputSwitchOutcome.Failed, (await rig.Session.SwitchInputAsync(0x01, true)).Outcome);
    }

    [Fact]
    public async Task A_rejected_switch_and_an_already_active_input_are_reported_without_waiting()
    {
        using var rig = new Rig();
        rig.Show(Aoc0(features: WithInput(0x11)));
        await rig.Session.RefreshAsync();
        rig.Writer.Responder = (f, v) => TestData.Result(f, v, FeatureWriteStatus.Rejected, rejection: WriteRejection.ValueNotAllowed);
        Assert.Equal(InputSwitchOutcome.Rejected, (await rig.Session.SwitchInputAsync(0x0F, true)).Outcome);
        rig.Writer.Responder = (f, v) => TestData.Result(f, v, FeatureWriteStatus.NoChange, 0x11, 0x11);
        Assert.Equal(InputSwitchOutcome.AlreadyActive, (await rig.Session.SwitchInputAsync(0x11, true)).Outcome);
    }

    [Fact]
    public async Task Input_switch_without_a_selected_monitor_is_rejected_before_the_writer()
    {
        using var rig = new Rig();
        rig.Show(Dell1(), Aoc0());
        await rig.Session.RefreshAsync();
        var r = await rig.Session.SwitchInputAsync(0x01, true);
        Assert.Equal(InputSwitchOutcome.Rejected, r.Outcome);
        Assert.Empty(rig.Writer.Calls);
    }

    // ---- preset confirmation ------------------------------------------------------------------------------------

    [Fact]
    public async Task A_preset_without_explicit_confirmation_sends_nothing_through_either_session_entry_point()
    {
        using var rig = new Rig();
        rig.Show(Aoc0());
        await rig.Session.RefreshAsync();

        var refused = await rig.Session.ApplyPresetAsync(0x05, userConfirmed: false);
        Assert.Equal(WriteRejection.ConfirmationRequired, refused.Rejection);
        Assert.Empty(rig.Writer.Calls);

        // The generic entry point never carries the confirmation, so the writer is the second line of defence.
        await rig.Session.WriteAsync(WritableFeature.ColorPreset, 0x05);
        var call = rig.Writer.Calls.Single();
        Assert.False(call.Options.ConfirmPresetChange);
    }

    [Fact]
    public async Task A_confirmed_preset_passes_the_confirmation_to_the_writer()
    {
        using var rig = new Rig();
        rig.Show(Aoc0());
        await rig.Session.RefreshAsync();
        await rig.Session.ApplyPresetAsync(0x05, userConfirmed: true);
        var call = rig.Writer.Calls.Single();
        Assert.Equal(WritableFeature.ColorPreset, call.Feature);
        Assert.True(call.Options.ConfirmPresetChange);
    }

    [Fact]
    public async Task A_device_bus_failure_on_a_preset_does_not_change_the_state_and_is_logged_as_an_error()
    {
        using var rig = new Rig();
        rig.Show(Aoc0());
        await rig.Session.RefreshAsync();
        var before = rig.Session.State.Reading(0x14)!.Current;
        rig.Writer.Responder = (f, v) => TestData.Result(f, v, FeatureWriteStatus.WriteFailed, before, error: HardwareError.FromWin32("SetVCPFeature", unchecked((int)0xC0262582)))
            with { FailureKind = WriteFailureKind.DeviceBus, ValueAfterFailure = before };
        var r = await rig.Session.ApplyPresetAsync(0x01, userConfirmed: true);
        Assert.Equal(FeatureWriteStatus.WriteFailed, r.Status);
        Assert.Equal(before, rig.Session.State.Reading(0x14)!.Current);
        Assert.Single(rig.Writer.Calls);
        Assert.Contains(rig.Log.Entries, e => e.Source == "Write" && e.Level == OperationLevel.Error);
    }
}

using AocControlCenter.App.Localization;
using AocControlCenter.App.Mvvm;
using AocControlCenter.App.Services;
using AocControlCenter.App.ViewModels;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Preferences;
using AocControlCenter.Core.Results;
using AocControlCenter.Core.Settings;
using AocControlCenter.Core.Vcp;

namespace AocControlCenter.App.Tests;

public class Sprint4ViewModelTests
{
    private static LocalizationManager En() { var l = new LocalizationManager(); l.SetLanguage(AppLanguages.English); return l; }

    // ---- RGB ----------------------------------------------------------------------------------------------------

    [Fact]
    public void Rgb_sliders_show_the_values_and_maximums_the_monitor_reported()
    {
        var c = new ColorViewModel(new FakeSession(), En(), new OperationLog());
        Assert.Equal(new[] { "54 / 100", "46 / 100", "43 / 100" }, new[] { c.Red.ValueText, c.Green.ValueText, c.Blue.ValueText });
        Assert.All(new[] { c.Red, c.Green, c.Blue }, s => Assert.True(s.IsAvailable));
        Assert.Equal([WritableFeature.RedGain, WritableFeature.GreenGain, WritableFeature.BlueGain], new[] { c.Red.Feature, c.Green.Feature, c.Blue.Feature });
    }

    [Fact]
    public void Unsupported_rgb_gains_are_shown_as_unavailable_not_as_zero()
    {
        var features = TestData.StandardFeatures().Where(f => f.Code is not (0x16 or 0x18 or 0x1A)).ToList();
        var session = new FakeSession { State = TestData.StateFor([TestData.Monitor(features: features)], null) };
        var c = new ColorViewModel(session, En(), new OperationLog());
        Assert.All(new[] { c.Red, c.Green, c.Blue }, s => { Assert.False(s.IsAvailable); Assert.Equal("—", s.ValueText); });
        Assert.NotEmpty(c.Red.UnavailableReason);
    }

    [Fact]
    public void Loading_the_color_page_never_writes()
    {
        var session = new FakeSession();
        _ = new ColorViewModel(session, En(), new OperationLog());
        session.State = TestData.Connected(contrast: 40);
        session.State = TestData.Disconnected();
        session.State = TestData.Connected();
        Assert.Empty(session.Writes);
        Assert.Empty(session.Switches);
    }

    [Fact]
    public async Task Rgb_slider_change_is_written_once_through_the_session_and_confirmed_by_readback()
    {
        var session = new FakeSession();
        var c = new ColorViewModel(session, En(), new OperationLog(), TimeSpan.FromMilliseconds(20));
        c.Red.Value = 70;
        var end = DateTime.UtcNow.AddSeconds(3);
        while (session.Writes.Count == 0 && DateTime.UtcNow < end) await Task.Delay(10);
        await Task.Delay(100);
        Assert.Equal([(WritableFeature.RedGain, 70u)], session.Writes);
        Assert.Equal(SliderState.Verified, c.Red.State);
    }

    // ---- presets ------------------------------------------------------------------------------------------------

    [Fact]
    public void Preset_options_are_exactly_the_values_the_monitor_confirmed()
    {
        var p = new PresetViewModel(new FakeSession(), En(), new OperationLog());
        Assert.Equal(new byte[] { 0x01, 0x05, 0x0B }, p.Options.Select(o => o.Value));
        Assert.Equal(new[] { "sRGB", "6500 K", "User 1" }, p.Options.Select(o => o.Label));
        Assert.DoesNotContain(p.Options, o => o.Value is 0x06 or 0x08);   // 7500 K / 9300 K are not listed by this monitor
        Assert.Equal((byte)0x0B, p.CurrentValue);
        Assert.True(p.Options.Single(o => o.Value == 0x0B).IsCurrent);
    }

    [Fact]
    public void A_monitor_without_a_preset_list_offers_no_options()
    {
        var features = TestData.StandardFeatures().Where(f => f.Code != 0x14).ToList();
        var p = new PresetViewModel(new FakeSession { State = TestData.StateFor([TestData.Monitor(features: features)], null) }, En(), new OperationLog());
        Assert.Empty(p.Options);
        Assert.False(p.IsAvailable);
    }

    [Fact]
    public async Task Applying_a_preset_goes_through_the_session_and_reports_the_verified_value()
    {
        var session = new FakeSession();
        var p = new PresetViewModel(session, En(), new OperationLog());
        await ConfirmPresetAsync(p, 0x05);
        Assert.Equal([(WritableFeature.ColorPreset, 5u)], session.Writes);
        Assert.Equal(SliderState.Verified, p.State);
        Assert.Contains("6500 K", p.StatusText);
    }

    [Fact]
    public async Task A_preset_the_monitor_did_not_confirm_is_shown_as_unverified()
    {
        var session = new FakeSession
        {
            Responder = (f, v) => TestData.Result(f, v, FeatureWriteStatus.AppliedUnverified, 0x0B, 0x0B),
        };
        var p = new PresetViewModel(session, En(), new OperationLog());
        await ConfirmPresetAsync(p, 0x05);
        Assert.Equal(SliderState.Unverified, p.State);
        Assert.Equal(Tone.Warning, p.Tone);
    }

    [Fact]
    public async Task A_rejected_preset_shows_a_clear_error()
    {
        var session = new FakeSession
        {
            Responder = (f, v) => TestData.Result(f, v, FeatureWriteStatus.Rejected, rejection: WriteRejection.ValueNotAllowed),
        };
        var p = new PresetViewModel(session, En(), new OperationLog());
        await ConfirmPresetAsync(p, 0x05);
        Assert.Equal(SliderState.Failed, p.State);
        Assert.False(string.IsNullOrWhiteSpace(p.StatusText));
        Assert.DoesNotContain("Reject.", p.StatusText);
    }

    private static async Task ConfirmPresetAsync(PresetViewModel p, byte value)
    {
        p.Options.Single(o => o.Value == value).PickCommand.Execute(null);
        await p.ConfirmCommand.ExecuteAsync();
    }

    [Fact]
    public void Picking_a_preset_only_asks_for_confirmation_and_sends_nothing()
    {
        var session = new FakeSession();
        var p = new PresetViewModel(session, En(), new OperationLog());
        p.Options.Single(o => o.Value == 0x01).PickCommand.Execute(null);
        Assert.True(p.IsConfirming);
        Assert.Equal((byte)0x01, p.Pending!.Value);
        Assert.Empty(session.Writes);
        Assert.Empty(session.Presets);
    }

    [Fact]
    public void Cancelling_the_preset_confirmation_sends_nothing()
    {
        var session = new FakeSession();
        var p = new PresetViewModel(session, En(), new OperationLog());
        p.Options.Single(o => o.Value == 0x01).PickCommand.Execute(null);
        p.CancelCommand.Execute(null);
        Assert.False(p.IsConfirming);
        Assert.Empty(session.Presets);
    }

    [Fact]
    public async Task Confirming_a_preset_sends_it_once_with_the_confirmation_flag()
    {
        var session = new FakeSession();
        var p = new PresetViewModel(session, En(), new OperationLog());
        await ConfirmPresetAsync(p, 0x01);
        Assert.Equal([((byte)0x01, true)], session.Presets);
    }

    [Fact]
    public async Task A_monitor_that_refuses_the_preset_with_an_i2c_error_is_reported_as_unchanged()
    {
        var session = new FakeSession
        {
            Responder = (f, v) => TestData.Result(f, v, FeatureWriteStatus.WriteFailed, 0x0B, error: HardwareError.FromWin32("SetVCPFeature", unchecked((int)0xC0262582)))
                with { FailureKind = WriteFailureKind.DeviceBus, ValueAfterFailure = 0x0B },
        };
        var p = new PresetViewModel(session, En(), new OperationLog());
        await ConfirmPresetAsync(p, 0x01);
        Assert.Equal(SliderState.Failed, p.State);
        Assert.Equal(Tone.Bad, p.Tone);
        Assert.Contains("refused", p.StatusText);
        Assert.Contains("User 1", p.StatusText);
        Assert.Contains("nothing was changed", p.StatusText);
        Assert.Contains("0xC0262582", p.Detail);
        Assert.Equal((byte)0x0B, p.CurrentValue);            // still the old preset: no success is shown
        Assert.True(p.Options.Single(o => o.Value == 0x0B).IsCurrent);
        Assert.Single(session.Writes);                        // and it was not retried
    }

    [Fact]
    public async Task A_refused_preset_whose_state_could_not_be_read_says_so_and_a_changed_state_is_flagged()
    {
        var unknown = new FakeSession
        {
            Responder = (f, v) => TestData.Result(f, v, FeatureWriteStatus.WriteFailed, 0x0B, error: HardwareError.FromWin32("SetVCPFeature", unchecked((int)0xC0262582)))
                with { FailureKind = WriteFailureKind.DeviceBus },
        };
        var p = new PresetViewModel(unknown, En(), new OperationLog());
        await ConfirmPresetAsync(p, 0x01);
        Assert.Contains("could not be read", p.StatusText);

        var changed = new FakeSession
        {
            Responder = (f, v) => TestData.Result(f, v, FeatureWriteStatus.WriteFailed, 0x0B, error: HardwareError.FromWin32("SetVCPFeature", unchecked((int)0xC0262582)))
                with { FailureKind = WriteFailureKind.DeviceBus, ValueAfterFailure = 0x05 },
        };
        var q = new PresetViewModel(changed, En(), new OperationLog());
        await ConfirmPresetAsync(q, 0x01);
        Assert.Contains("Check the preset", q.StatusText);
    }

    // ---- input source -------------------------------------------------------------------------------------------

    [Fact]
    public void Input_options_are_only_what_the_monitor_lists_and_the_current_input_is_marked()
    {
        var i = new InputSourceViewModel(new FakeSession(), En(), new OperationLog());
        Assert.Equal(new byte[] { 0x01, 0x11 }, i.Options.Select(o => o.Value));
        Assert.Equal("HDMI-1", i.CurrentText);
        Assert.True(i.Options.Single(o => o.Value == 0x11).IsCurrent);
    }

    [Fact]
    public void Picking_an_input_only_asks_for_confirmation_and_sends_nothing()
    {
        var session = new FakeSession();
        var i = new InputSourceViewModel(session, En(), new OperationLog());
        i.Options.Single(o => o.Value == 0x01).PickCommand.Execute(null);
        Assert.True(i.IsConfirming);
        Assert.Equal((byte)0x01, i.Pending!.Value);
        Assert.Contains("disconnect", i.ConfirmBody, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(session.Switches);
        Assert.Empty(session.Writes);
    }

    [Fact]
    public void Cancelling_the_confirmation_sends_nothing()
    {
        var session = new FakeSession();
        var i = new InputSourceViewModel(session, En(), new OperationLog());
        i.Options.Single(o => o.Value == 0x01).PickCommand.Execute(null);
        i.CancelCommand.Execute(null);
        Assert.False(i.IsConfirming);
        Assert.Null(i.Pending);
        Assert.Empty(session.Switches);
    }

    [Fact]
    public async Task Confirming_switches_exactly_once_and_only_with_the_confirmation_flag()
    {
        var session = new FakeSession();
        var i = new InputSourceViewModel(session, En(), new OperationLog());
        i.Options.Single(o => o.Value == 0x01).PickCommand.Execute(null);
        await i.ConfirmCommand.ExecuteAsync();
        Assert.Equal([((byte)0x01, true)], session.Switches);
        Assert.False(i.IsConfirming);
        Assert.Equal(SliderState.Verified, i.State);
    }

    [Fact]
    public async Task Confirming_without_a_pending_choice_does_nothing()
    {
        var session = new FakeSession();
        var i = new InputSourceViewModel(session, En(), new OperationLog());
        await i.ConfirmCommand.ExecuteAsync();
        Assert.Empty(session.Switches);
    }

    [Theory]
    [InlineData(InputSwitchOutcome.NoResponse, SliderState.Unverified)]
    [InlineData(InputSwitchOutcome.MismatchAfterReconnect, SliderState.Unverified)]
    [InlineData(InputSwitchOutcome.Failed, SliderState.Failed)]
    [InlineData(InputSwitchOutcome.Rejected, SliderState.Failed)]
    [InlineData(InputSwitchOutcome.ConfirmedAfterReconnect, SliderState.Verified)]
    public async Task Every_outcome_is_reported_honestly(InputSwitchOutcome outcome, SliderState expected)
    {
        var session = new FakeSession
        {
            SwitchResponder = (v, _) => new InputSwitchResult(outcome, v, TestData.Result(WritableFeature.InputSource, v, FeatureWriteStatus.AppliedUnverified), 0x11, TimeSpan.FromSeconds(25)),
        };
        var i = new InputSourceViewModel(session, En(), new OperationLog());
        i.Options.Single(o => o.Value == 0x01).PickCommand.Execute(null);
        await i.ConfirmCommand.ExecuteAsync();
        Assert.Equal(expected, i.State);
        Assert.False(string.IsNullOrWhiteSpace(i.StatusText));
        Assert.DoesNotContain("Input.", i.StatusText);
    }

    [Fact]
    public async Task While_the_monitor_is_away_the_controls_stay_disabled_and_progress_is_not_overwritten()
    {
        var gate = new TaskCompletionSource();
        var session = new FakeSession { SwitchGate = gate };
        var i = new InputSourceViewModel(session, En(), new OperationLog());
        i.Options.Single(o => o.Value == 0x01).PickCommand.Execute(null);
        var running = i.ConfirmCommand.ExecuteAsync();

        session.State = TestData.Disconnected();   // the display drops during the switch
        Assert.True(i.IsBusy);
        Assert.False(i.CanPick);
        Assert.NotEmpty(i.ProgressText);

        session.State = TestData.Connected();
        Assert.True(i.IsBusy);   // still waiting for the verdict
        gate.SetResult();
        await running;
        Assert.False(i.IsBusy);
        Assert.Empty(i.ProgressText);
    }

    [Fact]
    public void A_disconnected_monitor_disables_the_input_choices()
    {
        var session = new FakeSession { State = TestData.Disconnected() };
        var i = new InputSourceViewModel(session, En(), new OperationLog());
        Assert.False(i.IsAvailable);
        Assert.False(i.CanPick);
        Assert.Equal("—", i.CurrentText);
    }

    // ---- monitor selector ---------------------------------------------------------------------------------------

    private static MonitorState TwoMonitors(SavedMonitor? saved = null) =>
        TestData.StateFor([TestData.Monitor(0, "AOC2203", gdi: @"\\.\DISPLAY1"), TestData.Monitor(1, "DEL4000", gdi: @"\\.\DISPLAY2", model: "U2415")], saved);

    [Fact]
    public void The_selector_lists_every_monitor_and_requires_a_choice_when_nothing_is_remembered()
    {
        var session = new FakeSession { State = TwoMonitors() };
        var m = new MonitorSelectorViewModel(session, En(), new OperationLog());
        Assert.Equal(2, m.Items.Count);
        Assert.Null(m.SelectedItem);
        Assert.True(m.HasHint);
        Assert.Equal(Tone.Warning, m.StatusTone);
        Assert.Contains("Dell", m.Items.Single(x => x.Title == "U2415").Subtitle);
    }

    [Fact]
    public async Task Choosing_an_item_selects_that_monitor_through_the_session()
    {
        var session = new FakeSession { State = TwoMonitors() };
        var m = new MonitorSelectorViewModel(session, En(), new OperationLog());
        var aoc = m.Items.Single(x => x.Title == "22B30HM23");
        await m.SelectAsync(aoc.Key);
        Assert.Equal([aoc.Key], session.Selections);
    }

    [Fact]
    public void A_remembered_monitor_that_is_gone_is_listed_as_absent_and_other_monitors_stay_unselected()
    {
        var saved = new SavedMonitor("AOC2203", @"MONITOR\AOC2203\{x}\0000", "22B30HM23", @"\\.\DISPLAY1", "22B30HM23");
        var only = TestData.StateFor([TestData.Monitor(0, "DEL4000", gdi: @"\\.\DISPLAY2", model: "U2415")], saved);
        var m = new MonitorSelectorViewModel(new FakeSession { State = only }, En(), new OperationLog());

        var ghost = m.Items.First();
        Assert.False(ghost.IsPresent);
        Assert.False(ghost.IsSelectable);
        Assert.Equal(Tone.Bad, ghost.Tone);
        Assert.Same(ghost, m.SelectedItem);
        Assert.Contains("Dell", m.Items.Last().Subtitle);
        Assert.True(m.HasHint);
    }

    [Fact]
    public void Selecting_the_absent_item_from_the_ui_does_nothing()
    {
        var saved = new SavedMonitor("AOC2203", @"MONITOR\AOC2203\{x}\0000", "22B30HM23", @"\\.\DISPLAY1", "22B30HM23");
        var session = new FakeSession { State = TestData.StateFor([TestData.Monitor(0, "DEL4000", gdi: @"\\.\DISPLAY2", model: "U2415")], saved) };
        var m = new MonitorSelectorViewModel(session, En(), new OperationLog());
        m.SelectedItem = m.Items.Last();   // the Dell: not what the user remembered, but selectable
        Assert.Single(session.Selections);
        m.SelectedItem = m.Items.First();  // the ghost
        Assert.Single(session.Selections);
    }

    [Fact]
    public async Task Refresh_asks_the_session_to_rediscover()
    {
        var session = new FakeSession();
        var m = new MonitorSelectorViewModel(session, En(), new OperationLog());
        await m.RefreshCommand.ExecuteAsync();
        Assert.Equal(1, session.Refreshes);
    }

    [Fact]
    public void The_selector_follows_a_disconnect_and_reconnect()
    {
        var session = new FakeSession();
        var m = new MonitorSelectorViewModel(session, En(), new OperationLog());
        Assert.Equal("Connected", m.StatusText);
        Assert.False(m.HasHint);
        session.State = TestData.Disconnected();
        Assert.Equal("Disconnected", m.StatusText);
        Assert.True(m.HasHint);
        session.State = TestData.Connected();
        Assert.Equal("Connected", m.StatusText);
    }
}

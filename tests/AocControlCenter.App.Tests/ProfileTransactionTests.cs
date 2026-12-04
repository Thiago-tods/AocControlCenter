using AocControlCenter.Core.Display;
using AocControlCenter.Core.Profiles;
using AocControlCenter.Core.Results;
using AocControlCenter.Core.Settings;

namespace AocControlCenter.App.Tests;

public class ProfileTransactionTests
{
    private static Profile Custom(string name, int? brightness = null, int? contrast = null, bool display = false, int? green = null) => new()
    {
        Id = Guid.NewGuid(), Name = name,
        Monitor = new ProfileMonitorSettings { Brightness = brightness, Contrast = contrast, GreenGain = green },
        Display = display ? new ProfileDisplaySettings { Width = 1920, Height = 1080, RefreshRate = RefreshRate.FromHz(120) } : new(),
    };

    private static async Task<Profile> AddAsync(ProfileRig rig, Profile p)
    {
        var created = await rig.Catalog.CreateAsync(p.Name);
        return await rig.Catalog.UpdateAsync(p with { Id = created.Id });
    }

    private static FeatureWriteResult Ok(WritableFeature f, uint v) => TestData.Result(f, v, FeatureWriteStatus.Applied, readBack: v);

    // ---- success ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_monitor_only_profile_writes_with_read_back_snapshots_first_and_becomes_active()
    {
        using var rig = await new ProfileRig().InitAsync();
        var r = await rig.Service.ApplyAsync(DefaultProfiles.NightId, ProfileTrigger.Manual);

        Assert.Equal(ProfileExecutionStatus.Applied, r.Status);
        Assert.True(r.IsSuccess);
        Assert.Equal([(WritableFeature.Brightness, 25u)], rig.Session.Writes);
        Assert.Equal(DefaultProfiles.NightId, rig.State.State.ActiveProfileId);
        Assert.False(rig.State.State.ActiveIsPartial);

        var snap = Assert.Single(rig.Snapshots.Saved.Values);
        Assert.Equal([new MonitorValueEntry(WritableFeature.Brightness, 90)], snap.MonitorValues);
        Assert.Equal(r.SnapshotLocation, rig.State.State.LastSnapshotLocation);

        Assert.Empty(rig.Display.Write.Calls);            // a monitor-only profile never touches the display
        var entry = Assert.Single(rig.History.Entries);
        Assert.Equal(ProfileExecutionStatus.Applied, entry.Status);
        Assert.Equal(ProfileTrigger.Manual, entry.Trigger);
    }

    [Fact]
    public async Task Stages_follow_the_documented_order()
    {
        using var rig = await new ProfileRig().InitAsync();
        var r = await rig.Service.ApplyAsync(DefaultProfiles.NightId, ProfileTrigger.Manual);
        var order = r.Stages.Select(s => s.Stage).ToList();
        Assert.True(order.IndexOf(ProfileStage.Validate) < order.IndexOf(ProfileStage.Resolve));
        Assert.True(order.IndexOf(ProfileStage.Resolve) < order.IndexOf(ProfileStage.Capture));
        Assert.True(order.IndexOf(ProfileStage.Capture) < order.IndexOf(ProfileStage.Snapshot));
        Assert.True(order.IndexOf(ProfileStage.Snapshot) < order.IndexOf(ProfileStage.Monitor));
        Assert.True(order.IndexOf(ProfileStage.Monitor) < order.IndexOf(ProfileStage.Activate));
    }

    [Fact]
    public async Task Values_that_already_match_are_not_written_and_no_snapshot_is_needed()
    {
        using var rig = await new ProfileRig().InitAsync();
        var p = await AddAsync(rig, Custom("Same", brightness: 90));
        var r = await rig.Service.ApplyAsync(p.Id, ProfileTrigger.Manual);
        Assert.Equal(ProfileExecutionStatus.Applied, r.Status);
        Assert.Empty(rig.Session.Writes);
        Assert.Empty(rig.Snapshots.Saved);
        Assert.Contains(r.Stages, s => s.Stage == ProfileStage.Monitor && s.Outcome == StageOutcome.Unchanged);
    }

    [Fact]
    public async Task With_the_gate_off_the_display_part_is_skipped_and_the_result_says_so()
    {
        using var rig = await new ProfileRig(gate: false).InitAsync();
        var p = await AddAsync(rig, Custom("Mixed", brightness: 30, display: true));
        var r = await rig.Service.ApplyAsync(p.Id, ProfileTrigger.Manual);

        Assert.Equal(ProfileExecutionStatus.AppliedPartially, r.Status);
        Assert.True(r.IsSafe);
        Assert.Empty(rig.Display.Write.Calls);
        Assert.Equal(0, rig.Display.Api.Reads);                    // the display was not even read
        Assert.Contains(r.Stages, s => s.Stage == ProfileStage.Display && s.Outcome == StageOutcome.Skipped);
        Assert.Contains(r.Issues, i => i.Code == ProfileIssueCode.DisplayChangesDisabled);
        Assert.Equal([(WritableFeature.Brightness, 30u)], rig.Session.Writes);
        Assert.True(rig.State.State.ActiveIsPartial);
    }

    [Fact]
    public async Task With_the_gate_on_the_display_goes_through_the_sprint_5_service_and_waits_for_keep()
    {
        using var rig = await new ProfileRig(gate: true).InitAsync();
        var p = await AddAsync(rig, Custom("Mixed", brightness: 30, display: true));
        var r = await rig.ApplyAndKeepAsync(p.Id);

        Assert.Equal(ProfileExecutionStatus.Applied, r.Status);
        Assert.Equal(RefreshRate.FromHz(120), rig.Display.Aoc.Current.RefreshRate);
        Assert.Contains(r.Stages, s => s.Stage == ProfileStage.DisplayConfirmation && s.Outcome == StageOutcome.Succeeded);
        Assert.Equal(p.Id, rig.State.State.ActiveProfileId);
        var snap = Assert.Single(rig.Snapshots.Saved.Values);
        Assert.NotNull(snap.Display);                              // the Windows configuration is part of the recovery snapshot
        Assert.NotNull(snap.TargetDisplay);
        Assert.Single(rig.Display.Store.Snapshots);                // and the Sprint 5 recovery system took its own snapshot
        Assert.All(rig.Display.Write.Calls, c => Assert.Equal(DisplayData.AocGdi, c.Request.GdiDeviceName));   // only the monitor's display
    }

    // ---- failures and rollback -------------------------------------------------------------------------------------

    [Fact]
    public async Task A_failed_monitor_write_rolls_back_everything_already_changed()
    {
        using var rig = await new ProfileRig().InitAsync();
        rig.Session.Responder = (f, v) => f == WritableFeature.Contrast && v == 20
            ? TestData.Result(f, v, FeatureWriteStatus.WriteFailed) : Ok(f, v);
        var p = await AddAsync(rig, Custom("Two", brightness: 30, contrast: 20));
        var r = await rig.Service.ApplyAsync(p.Id, ProfileTrigger.Manual);

        Assert.Equal(ProfileExecutionStatus.FailedRolledBack, r.Status);
        Assert.True(r.IsSafe);
        Assert.False(r.IsSuccess);
        Assert.Contains((WritableFeature.Brightness, 90u), rig.Session.Writes);    // restored
        Assert.Contains((WritableFeature.Contrast, 50u), rig.Session.Writes);      // the failed write may have changed it, so it is restored too
        Assert.Null(rig.State.State.ActiveProfileId);
        Assert.Single(rig.Snapshots.Saved);                                         // the snapshot is kept
        Assert.Equal(ProfileExecutionStatus.FailedRolledBack, Assert.Single(rig.History.Entries).Status);
    }

    [Fact]
    public async Task A_rejected_write_sent_nothing_so_only_earlier_changes_are_restored()
    {
        using var rig = await new ProfileRig().InitAsync();
        rig.Session.Responder = (f, v) => f == WritableFeature.Contrast
            ? TestData.Result(f, v, FeatureWriteStatus.Rejected, rejection: WriteRejection.ValueOutOfRange) : Ok(f, v);
        var p = await AddAsync(rig, Custom("Two", brightness: 30, contrast: 20));
        var r = await rig.Service.ApplyAsync(p.Id, ProfileTrigger.Manual);
        Assert.Equal(ProfileExecutionStatus.FailedRolledBack, r.Status);
        Assert.DoesNotContain((WritableFeature.Contrast, 50u), rig.Session.Writes);
        Assert.Contains((WritableFeature.Brightness, 90u), rig.Session.Writes);
    }

    [Fact]
    public async Task When_a_restore_also_fails_the_result_is_never_reported_as_success()
    {
        using var rig = await new ProfileRig().InitAsync();
        rig.Session.Responder = (f, v) =>
            (f == WritableFeature.Contrast && v == 20) || (f == WritableFeature.Brightness && v == 90)
                ? TestData.Result(f, v, FeatureWriteStatus.WriteFailed) : Ok(f, v);
        var p = await AddAsync(rig, Custom("Two", brightness: 30, contrast: 20));
        var r = await rig.Service.ApplyAsync(p.Id, ProfileTrigger.Manual);

        Assert.Equal(ProfileExecutionStatus.RollbackIncomplete, r.Status);
        Assert.False(r.IsSuccess);
        Assert.False(r.IsSafe);
        var failed = Assert.Single(r.FailedRollbacks);
        Assert.Equal("Brightness", failed.Subject);
        Assert.Contains("could not restore to 90", failed.Detail);
        Assert.Null(rig.State.State.ActiveProfileId);
        Assert.Single(rig.Snapshots.Saved);                        // the original is preserved for a manual restore
        Assert.Equal(ProfileExecutionStatus.RollbackIncomplete, Assert.Single(rig.History.Entries).Status);
    }

    [Fact]
    public async Task A_restore_that_throws_is_reported_not_swallowed()
    {
        using var rig = await new ProfileRig().InitAsync();
        rig.Session.Responder = (f, v) => v switch
        {
            20 => TestData.Result(f, v, FeatureWriteStatus.WriteFailed),
            90 => throw new InvalidOperationException("monitor vanished"),
            _ => Ok(f, v),
        };
        var p = await AddAsync(rig, Custom("Two", brightness: 30, contrast: 20));
        var r = await rig.Service.ApplyAsync(p.Id, ProfileTrigger.Manual);
        Assert.Equal(ProfileExecutionStatus.RollbackIncomplete, r.Status);
        Assert.Contains(r.FailedRollbacks, s => s.Detail.Contains("monitor vanished"));
    }

    [Fact]
    public async Task When_the_snapshot_cannot_be_saved_nothing_is_changed()
    {
        using var rig = await new ProfileRig(gate: true).InitAsync();
        rig.Snapshots.FailSave = true;
        var p = await AddAsync(rig, Custom("Mixed", brightness: 30, display: true));
        var r = await rig.Service.ApplyAsync(p.Id, ProfileTrigger.Manual);

        Assert.Equal(ProfileExecutionStatus.Rejected, r.Status);
        Assert.Contains(r.Stages, s => s.Stage == ProfileStage.Snapshot && s.Outcome == StageOutcome.Failed);
        Assert.Empty(rig.Session.Writes);
        Assert.Empty(rig.Display.Write.Calls);
        Assert.Null(rig.State.State.ActiveProfileId);
        Assert.Equal(RefreshRate.FromHz(144), rig.Display.Aoc.Current.RefreshRate);
    }

    [Fact]
    public async Task An_unsupported_monitor_setting_is_rejected_before_anything_is_written()
    {
        using var rig = await new ProfileRig().InitAsync();
        rig.Session.State = TestData.Connected(brightnessSupported: false);
        var r = await rig.Service.ApplyAsync(DefaultProfiles.NightId, ProfileTrigger.Manual);
        Assert.Equal(ProfileExecutionStatus.Rejected, r.Status);
        Assert.Contains(r.Issues, i => i.Code == ProfileIssueCode.FeatureUnsupported);
        Assert.Empty(rig.Session.Writes);
        Assert.Empty(rig.Snapshots.Saved);
    }

    [Fact]
    public async Task A_disconnected_monitor_is_rejected()
    {
        using var rig = await new ProfileRig().InitAsync();
        rig.Session.State = TestData.Disconnected();
        var r = await rig.Service.ApplyAsync(DefaultProfiles.NightId, ProfileTrigger.Manual);
        Assert.Equal(ProfileExecutionStatus.Rejected, r.Status);
        Assert.Contains(r.Issues, i => i.Code == ProfileIssueCode.MonitorUnavailable);
        Assert.Empty(rig.Session.Writes);
    }

    [Fact]
    public async Task A_disconnected_display_is_rejected_without_changing_the_monitor()
    {
        using var rig = await new ProfileRig(gate: true).InitAsync();
        rig.Display.Api.Remove(DisplayData.AocGdi);
        var p = await AddAsync(rig, Custom("Mixed", brightness: 30, display: true));
        var r = await rig.Service.ApplyAsync(p.Id, ProfileTrigger.Manual);
        Assert.Equal(ProfileExecutionStatus.Rejected, r.Status);
        Assert.Contains(r.Issues, i => i.Code == ProfileIssueCode.DisplayUnavailable);
        Assert.Empty(rig.Session.Writes);
        Assert.Equal(0, rig.Display.Write.Writes);
    }

    [Fact]
    public async Task A_display_change_that_windows_refuses_leaves_the_monitor_alone()
    {
        using var rig = await new ProfileRig(gate: true).InitAsync();
        rig.Display.Write.Hook = (op, _) => op == "Temporary" ? HardwareError.FromWin32("ChangeDisplaySettingsEx", 5) : null;
        var p = await AddAsync(rig, Custom("Mixed", brightness: 30, display: true));
        var r = await rig.Service.ApplyAsync(p.Id, ProfileTrigger.Manual);
        Assert.Equal(ProfileExecutionStatus.FailedRolledBack, r.Status);
        Assert.Empty(rig.Session.Writes);                          // the display is applied first, so a failure stops before the monitor
        Assert.Null(rig.State.State.ActiveProfileId);
        Assert.Equal(RefreshRate.FromHz(144), rig.Display.Aoc.Current.RefreshRate);
    }

    [Fact]
    public async Task A_display_change_the_user_does_not_keep_rolls_the_monitor_back_too()
    {
        using var rig = await new ProfileRig(gate: true).InitAsync();
        var p = await AddAsync(rig, Custom("Mixed", brightness: 30, display: true));
        var r = await rig.ApplyAndKeepAsync(p.Id, keep: false);

        Assert.Equal(ProfileExecutionStatus.NotConfirmed, r.Status);
        Assert.True(r.IsSafe);
        Assert.Equal(RefreshRate.FromHz(144), rig.Display.Aoc.Current.RefreshRate);        // Sprint 5 reverted the display
        Assert.Contains((WritableFeature.Brightness, 90u), rig.Session.Writes);            // and the monitor value was put back
        Assert.Null(rig.State.State.ActiveProfileId);
        Assert.Single(rig.Snapshots.Saved);
    }

    [Fact]
    public async Task Cancelling_mid_way_restores_what_was_changed()
    {
        using var rig = await new ProfileRig().InitAsync();
        using var cts = new CancellationTokenSource();
        rig.Session.Responder = (f, v) => { if (f == WritableFeature.Brightness && v == 30) cts.Cancel(); return Ok(f, v); };
        var p = await AddAsync(rig, Custom("Two", brightness: 30, contrast: 20));
        var r = await rig.Service.ApplyAsync(p.Id, ProfileTrigger.Manual, cts.Token);

        Assert.Equal(ProfileExecutionStatus.Cancelled, r.Status);
        Assert.Contains((WritableFeature.Brightness, 90u), rig.Session.Writes);
        Assert.DoesNotContain(rig.Session.Writes, w => w.Feature == WritableFeature.Contrast);
        Assert.Null(rig.State.State.ActiveProfileId);
    }

    [Fact]
    public async Task A_missing_profile_is_rejected_and_recorded()
    {
        using var rig = await new ProfileRig().InitAsync();
        var r = await rig.Service.ApplyAsync(Guid.NewGuid(), ProfileTrigger.Startup);
        Assert.Equal(ProfileExecutionStatus.Rejected, r.Status);
        Assert.Single(rig.History.Entries);
    }

    [Fact]
    public async Task Unverified_gain_writes_are_allowed_but_carry_a_warning_and_input_and_presets_are_never_touched()
    {
        using var rig = await new ProfileRig().InitAsync();
        var p = await AddAsync(rig, Custom("Gains", brightness: 30, green: 40));
        var r = await rig.Service.ApplyAsync(p.Id, ProfileTrigger.Manual);
        Assert.Equal(ProfileExecutionStatus.Applied, r.Status);
        Assert.Contains(r.Issues, i => i.Code == ProfileIssueCode.FeatureUnverified && !i.IsError);

        foreach (var id in rig.Catalog.Profiles.Select(x => x.Id)) await rig.Service.ApplyAsync(id, ProfileTrigger.Manual);
        Assert.Empty(rig.Session.Switches);
        Assert.Empty(rig.Session.Presets);
        Assert.DoesNotContain(rig.Session.Writes, w => w.Feature is WritableFeature.InputSource or WritableFeature.ColorPreset);
    }

    // ---- restoration ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Restore_last_puts_the_snapshot_values_back_and_clears_the_active_profile()
    {
        using var rig = await new ProfileRig().InitAsync();
        await rig.Service.ApplyAsync(DefaultProfiles.NightId, ProfileTrigger.Manual);
        rig.Session.Writes.Clear();

        var r = await rig.Service.RestoreLastAsync(ProfileTrigger.Restore);
        Assert.Equal(ProfileExecutionStatus.Applied, r.Status);
        Assert.Equal([(WritableFeature.Brightness, 90u)], rig.Session.Writes);
        Assert.Null(rig.State.State.ActiveProfileId);
        Assert.Equal(ProfileTrigger.Restore, rig.History.Entries.Last().Trigger);
    }

    [Fact]
    public async Task A_restore_that_fails_is_incomplete_and_keeps_the_active_profile()
    {
        using var rig = await new ProfileRig().InitAsync();
        await rig.Service.ApplyAsync(DefaultProfiles.NightId, ProfileTrigger.Manual);
        rig.Session.Responder = (f, v) => TestData.Result(f, v, FeatureWriteStatus.WriteFailed);
        var r = await rig.Service.RestoreLastAsync(ProfileTrigger.Restore);
        Assert.Equal(ProfileExecutionStatus.RollbackIncomplete, r.Status);
        Assert.Equal(DefaultProfiles.NightId, rig.State.State.ActiveProfileId);
    }

    [Fact]
    public async Task Restore_last_with_nothing_saved_is_rejected()
    {
        using var rig = await new ProfileRig().InitAsync();
        Assert.Equal(ProfileExecutionStatus.Rejected, (await rig.Service.RestoreLastAsync(ProfileTrigger.Restore)).Status);
    }

    [Fact]
    public async Task Restoring_a_gated_display_snapshot_restores_the_monitor_and_reports_the_display_as_skipped()
    {
        using var rig = await new ProfileRig(gate: true).InitAsync();
        var p = await AddAsync(rig, Custom("Mixed", brightness: 30, display: true));
        await rig.ApplyAndKeepAsync(p.Id);
        rig.Gate.DisplayChangesAllowed = false;
        var r = await rig.Service.RestoreLastAsync(ProfileTrigger.Restore);
        Assert.Equal(ProfileExecutionStatus.AppliedPartially, r.Status);
        Assert.Contains(r.Stages, s => s.Stage == ProfileStage.Display && s.Outcome == StageOutcome.Skipped);
    }
}

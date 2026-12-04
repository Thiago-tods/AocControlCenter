using System.IO;
using AocControlCenter.Core.Display;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Profiles;
using AocControlCenter.Core.Results;
using AocControlCenter.Core.Settings;
using AocControlCenter.Core.Vcp;

namespace AocControlCenter.App.Tests;

/// <summary>Failure injected at every stage of the profile transaction. Fakes only: nothing here can reach a display or a monitor.</summary>
public class ProfileRollbackRegressionTests
{
    private static async Task<Profile> MixedAsync(ProfileRig rig, int? brightness = 30, int? contrast = null)
    {
        var created = await rig.Catalog.CreateAsync("Mixed");
        return await rig.Catalog.UpdateAsync(created with
        {
            Monitor = new ProfileMonitorSettings { Brightness = brightness, Contrast = contrast },
            Display = new ProfileDisplaySettings { Width = 1920, Height = 1080, RefreshRate = RefreshRate.FromHz(120) },
        });
    }

    private static FeatureWriteResult Ok(WritableFeature f, uint v) => TestData.Result(f, v, FeatureWriteStatus.Applied, readBack: v);
    private static FeatureWriteResult Fail(WritableFeature f, uint v) => TestData.Result(f, v, FeatureWriteStatus.WriteFailed);

    /// <summary>Answers the Keep/Revert question for every change that becomes pending while the transaction runs.</summary>
    private static async Task<ProfileExecutionResult> PumpAsync(ProfileRig rig, Task<ProfileExecutionResult> task, Func<PendingDisplayChange, bool> keep)
    {
        var end = DateTime.UtcNow.AddSeconds(10);
        while (!task.IsCompleted)
        {
            Assert.True(DateTime.UtcNow < end, "The transaction did not finish.");
            if (rig.Display.Service.Pending is { } p)
            {
                if (keep(p)) await rig.Display.Service.KeepAsync(); else await rig.Display.Service.RevertAsync();
            }
            else await Task.Delay(5);
        }
        return await task;
    }

    private static bool IsOriginalMode(PendingDisplayChange p) => p.Request.Mode.RefreshRate == RefreshRate.FromHz(144);

    // ---- 1-2: the display was already kept, then a monitor write fails -------------------------------------------------

    [Fact]
    public async Task A_monitor_failure_after_the_display_was_kept_restores_the_original_windows_configuration()
    {
        using var rig = await new ProfileRig(gate: true).InitAsync();
        var p = await MixedAsync(rig);
        rig.Session.Responder = (f, v) =>
        {
            if (v == 30) { rig.Display.Service.KeepAsync().GetAwaiter().GetResult(); return Fail(f, v); }   // the user pressed Keep just before the write failed
            return Ok(f, v);
        };

        var r = await PumpAsync(rig, rig.Service.ApplyAsync(p.Id, ProfileTrigger.Manual), _ => true);   // the user keeps the restoration

        Assert.Equal(ProfileExecutionStatus.FailedRolledBack, r.Status);
        Assert.Equal(RefreshRate.FromHz(144), rig.Display.Aoc.Current.RefreshRate);      // original Windows configuration is back
        Assert.Equal(ProfileResolutionOf(rig), (1920, 1080));
        Assert.Null(rig.Display.Service.Pending);
        Assert.Contains((WritableFeature.Brightness, 90u), rig.Session.Writes);          // and the monitor value
        Assert.Contains(r.Stages, s => s.Stage == ProfileStage.Rollback && s.Subject == "Display" && s.Outcome == StageOutcome.Succeeded);
        Assert.Null(rig.State.State.ActiveProfileId);
        Assert.Single(rig.Snapshots.Saved);
    }

    private static (int, int) ProfileResolutionOf(ProfileRig rig) => (rig.Display.Aoc.Current.Width, rig.Display.Aoc.Current.Height);

    [Fact]
    public async Task If_the_user_does_not_keep_the_restored_mode_the_rollback_is_reported_incomplete_and_the_snapshot_is_preserved()
    {
        using var rig = await new ProfileRig(gate: true).InitAsync();
        var p = await MixedAsync(rig);
        rig.Session.Responder = (f, v) =>
        {
            if (v == 30) { rig.Display.Service.KeepAsync().GetAwaiter().GetResult(); return Fail(f, v); }
            return Ok(f, v);
        };
        var r = await PumpAsync(rig, rig.Service.ApplyAsync(p.Id, ProfileTrigger.Manual), pending => !IsOriginalMode(pending));

        Assert.Equal(ProfileExecutionStatus.RollbackIncomplete, r.Status);
        Assert.False(r.IsSuccess);
        Assert.Contains(r.FailedRollbacks, s => s.Subject == "Display");
        Assert.Contains((WritableFeature.Brightness, 90u), rig.Session.Writes);          // the monitor was still restored on its own
        Assert.Equal(r.SnapshotLocation, rig.State.State.LastSnapshotLocation);          // the way back is remembered
        Assert.True(rig.Snapshots.Saved.ContainsKey(r.SnapshotLocation!));
        Assert.Null(rig.State.State.ActiveProfileId);
    }

    // ---- 3: monitor and display are restored independently -----------------------------------------------------------------

    [Fact]
    public async Task A_failing_monitor_restore_does_not_stop_the_display_restore()
    {
        using var rig = await new ProfileRig(gate: true).InitAsync();
        var p = await MixedAsync(rig);
        rig.Session.Responder = (f, v) => v is 30 or 90 ? Fail(f, v) : Ok(f, v);
        var r = await rig.Service.ApplyAsync(p.Id, ProfileTrigger.Manual);

        Assert.Equal(ProfileExecutionStatus.RollbackIncomplete, r.Status);
        Assert.Equal(RefreshRate.FromHz(144), rig.Display.Aoc.Current.RefreshRate);      // the display was reverted anyway
        Assert.Equal("Brightness", Assert.Single(r.FailedRollbacks).Subject);
        Assert.Contains(r.Stages, s => s.Stage == ProfileStage.Rollback && s.Subject == "Display" && s.Outcome == StageOutcome.Succeeded);
        Assert.Equal(r.SnapshotLocation, rig.State.State.LastSnapshotLocation);
    }

    [Fact]
    public async Task A_failing_display_restore_does_not_stop_the_monitor_restore()
    {
        using var rig = await new ProfileRig(gate: true).InitAsync();
        var p = await MixedAsync(rig, brightness: 30, contrast: 20);
        var temporary = 0;
        rig.Display.Write.Hook = (op, _) => op == "Temporary" && ++temporary > 1 ? HardwareError.FromWin32("ChangeDisplaySettingsEx", 5) : null;   // the revert fails
        rig.Session.Responder = (f, v) => f == WritableFeature.Contrast && v == 20 ? Fail(f, v) : Ok(f, v);
        var r = await rig.Service.ApplyAsync(p.Id, ProfileTrigger.Manual);

        Assert.Equal(ProfileExecutionStatus.RollbackIncomplete, r.Status);
        Assert.Contains(r.FailedRollbacks, s => s.Subject == "Display");
        Assert.Contains((WritableFeature.Contrast, 50u), rig.Session.Writes);            // both monitor values were still put back
        Assert.Contains((WritableFeature.Brightness, 90u), rig.Session.Writes);
        Assert.Equal(r.SnapshotLocation, rig.State.State.LastSnapshotLocation);
        Assert.NotNull(rig.State.State.LastSnapshotLocation);
    }

    // ---- 4: incomplete rollback preserves the snapshot ---------------------------------------------------------------------

    [Fact]
    public async Task A_display_change_that_is_refused_outright_leaves_everything_as_it_was()
    {
        using var rig = await new ProfileRig(gate: true).InitAsync();
        var p = await MixedAsync(rig);
        rig.Display.Write.Hook = (op, _) => op == "Temporary" ? HardwareError.FromWin32("ChangeDisplaySettingsEx", 5) : null;
        var r = await rig.Service.ApplyAsync(p.Id, ProfileTrigger.Manual);
        Assert.Equal(ProfileExecutionStatus.FailedRolledBack, r.Status);   // nothing was changed, so nothing is left to recover
        Assert.Empty(rig.Session.Writes);
        Assert.Equal(RefreshRate.FromHz(144), rig.Display.Aoc.Current.RefreshRate);
        Assert.Single(rig.Snapshots.Saved);
        Assert.Null(rig.State.State.ActiveProfileId);
    }

    // ---- 5: a failure at every stage -----------------------------------------------------------------------------------------

    [Fact]
    public async Task Stage_validate_an_unreadable_feature_is_rejected_before_anything_changes()
    {
        using var rig = await new ProfileRig().InitAsync();
        var features = TestData.StandardFeatures().Where(f => f.Code != 0x10).Append(
            TestData.Continuous(0x10, "Brightness", 0, read: VcpReadStatus.Failed)).ToList();
        rig.Session.State = TestData.StateFor([TestData.Monitor(gdi: DisplayData.AocGdi, features: features)], saved: null);
        var r = await rig.Service.ApplyAsync(DefaultProfiles.NightId, ProfileTrigger.Manual);
        Assert.Equal(ProfileExecutionStatus.Rejected, r.Status);
        Assert.Contains(r.Issues, i => i.Code == ProfileIssueCode.FeatureNotReadable);
        Assert.Empty(rig.Session.Writes);
        Assert.Single(rig.History.Entries);
    }

    [Fact]
    public async Task Stage_resolve_a_display_that_cannot_be_read_is_rejected_without_touching_the_monitor()
    {
        using var rig = await new ProfileRig(gate: true).InitAsync();
        var p = await MixedAsync(rig);
        rig.Display.Api.ReadError = HardwareError.FromWin32("QueryDisplayConfig", 31);
        var r = await rig.Service.ApplyAsync(p.Id, ProfileTrigger.Manual);
        Assert.Equal(ProfileExecutionStatus.Rejected, r.Status);
        Assert.Contains(r.Stages, s => s.Stage == ProfileStage.Resolve && s.Outcome == StageOutcome.Failed);
        Assert.Empty(rig.Session.Writes);
        Assert.Empty(rig.Display.Write.Calls);
        Assert.Empty(rig.Snapshots.Saved);
    }

    [Fact]
    public async Task Stage_snapshot_a_failure_leaves_display_monitor_and_state_untouched()
    {
        using var rig = await new ProfileRig(gate: true).InitAsync();
        var p = await MixedAsync(rig);
        rig.Snapshots.FailSave = true;
        var r = await rig.Service.ApplyAsync(p.Id, ProfileTrigger.Manual);
        Assert.Equal(ProfileExecutionStatus.Rejected, r.Status);
        Assert.Empty(rig.Session.Writes);
        Assert.Empty(rig.Display.Write.Calls);
        Assert.Null(rig.State.State.LastSnapshotLocation);
    }

    [Fact]
    public async Task Stage_display_a_refused_change_rolls_back_cleanly_and_keeps_the_snapshot()
    {
        using var rig = await new ProfileRig(gate: true).InitAsync();
        var p = await MixedAsync(rig);
        rig.Display.Write.Hook = (op, _) => op == "Temporary" && rig.Display.Write.Calls.Count(c => c.Op == "Temporary") == 1 ? HardwareError.FromWin32("ChangeDisplaySettingsEx", 5) : null;
        var r = await rig.Service.ApplyAsync(p.Id, ProfileTrigger.Manual);
        Assert.Equal(ProfileExecutionStatus.FailedRolledBack, r.Status);
        Assert.Empty(rig.Session.Writes);
        Assert.Equal(RefreshRate.FromHz(144), rig.Display.Aoc.Current.RefreshRate);
        Assert.Single(rig.Snapshots.Saved);
    }

    [Fact]
    public async Task Stage_monitor_the_first_write_failing_still_reverts_the_pending_display()
    {
        using var rig = await new ProfileRig(gate: true).InitAsync();
        var p = await MixedAsync(rig);
        rig.Session.Responder = (f, v) => Fail(f, v);
        rig.Session.Responder = (f, v) => v == 30 ? Fail(f, v) : Ok(f, v);
        var r = await rig.Service.ApplyAsync(p.Id, ProfileTrigger.Manual);
        Assert.Equal(ProfileExecutionStatus.FailedRolledBack, r.Status);
        Assert.Equal(RefreshRate.FromHz(144), rig.Display.Aoc.Current.RefreshRate);
        Assert.Null(rig.Display.Service.Pending);
    }

    [Fact]
    public async Task Stage_monitor_an_exception_from_the_session_is_rolled_back()
    {
        using var rig = await new ProfileRig(gate: true).InitAsync();
        var p = await MixedAsync(rig);
        rig.Session.Responder = (f, v) => v == 30 ? throw new InvalidOperationException("monitor vanished") : Ok(f, v);
        var r = await rig.Service.ApplyAsync(p.Id, ProfileTrigger.Manual);
        Assert.Equal(ProfileExecutionStatus.FailedRolledBack, r.Status);
        Assert.Equal(RefreshRate.FromHz(144), rig.Display.Aoc.Current.RefreshRate);
        Assert.Contains(r.Stages, s => s.Detail.Contains("monitor vanished"));
    }

    [Fact]
    public async Task Stage_confirmation_a_timeout_counts_as_not_confirmed_and_restores_the_monitor()
    {
        using var rig = await new ProfileRig(gate: true).InitAsync();
        rig.Display.Service.ConfirmationTimeout = TimeSpan.FromSeconds(1);
        var p = await MixedAsync(rig);
        var task = rig.Service.ApplyAsync(p.Id, ProfileTrigger.Manual);
        await DisplayRig.Until(() => rig.Display.Service.Pending is not null);
        await rig.Display.Clock.TickAsync();
        var r = await task;
        Assert.Equal(ProfileExecutionStatus.NotConfirmed, r.Status);
        Assert.Equal(RefreshRate.FromHz(144), rig.Display.Aoc.Current.RefreshRate);
        Assert.Contains((WritableFeature.Brightness, 90u), rig.Session.Writes);
        Assert.Null(rig.State.State.ActiveProfileId);
    }

    [Fact]
    public async Task Stage_confirmation_cancelling_while_the_display_waits_reverts_everything()
    {
        using var rig = await new ProfileRig(gate: true).InitAsync();
        var p = await MixedAsync(rig);
        using var cts = new CancellationTokenSource();
        var task = rig.Service.ApplyAsync(p.Id, ProfileTrigger.Manual, cts.Token);
        await DisplayRig.Until(() => rig.Display.Service.Pending is not null && rig.Session.Writes.Count > 0);
        cts.Cancel();
        var r = await task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(ProfileExecutionStatus.Cancelled, r.Status);
        Assert.Equal(RefreshRate.FromHz(144), rig.Display.Aoc.Current.RefreshRate);
        Assert.Contains((WritableFeature.Brightness, 90u), rig.Session.Writes);
        Assert.Null(rig.Display.Service.Pending);
        Assert.Null(rig.State.State.ActiveProfileId);
    }

    [Fact]
    public async Task Stage_activate_when_the_state_cannot_be_saved_the_result_says_so()
    {
        using var rig = await new ProfileRig().InitAsync();
        rig.Store.FailSaveState = true;
        var r = await rig.Service.ApplyAsync(DefaultProfiles.NightId, ProfileTrigger.Manual);
        Assert.Contains(r.Stages, s => s.Stage == ProfileStage.Activate && s.Outcome == StageOutcome.Failed);
        Assert.Equal([(WritableFeature.Brightness, 25u)], rig.Session.Writes);
    }

    [Fact]
    public async Task Stage_history_a_failing_history_store_never_changes_the_outcome()
    {
        using var rig = await new ProfileRig().InitAsync();
        rig.History.FailAppend = true;
        var r = await rig.Service.ApplyAsync(DefaultProfiles.NightId, ProfileTrigger.Manual);
        Assert.Equal(ProfileExecutionStatus.Applied, r.Status);
        Assert.Empty(rig.History.Entries);
    }

    [Fact]
    public async Task A_failed_transaction_never_leaves_a_profile_marked_active_and_never_replaces_the_previous_one()
    {
        using var rig = await new ProfileRig().InitAsync();
        await rig.Service.ApplyAsync(DefaultProfiles.WorkId, ProfileTrigger.Manual);   // monitor part of Work is empty: active, nothing written
        var before = rig.State.State;
        rig.Session.Responder = (f, v) => Fail(f, v);
        var r = await rig.Service.ApplyAsync(DefaultProfiles.NightId, ProfileTrigger.Manual);
        Assert.Equal(ProfileExecutionStatus.RollbackIncomplete, r.Status);
        Assert.Equal(before.ActiveProfileId, rig.State.State.ActiveProfileId);
    }
}

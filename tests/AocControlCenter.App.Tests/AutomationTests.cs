using AocControlCenter.App.Services.Profiles;
using AocControlCenter.Core.Profiles;

namespace AocControlCenter.App.Tests;

public class AutomationEngineTests
{
    private static AutomationRule TimeRule(TimeOnly time, Guid? profile = null, bool enabled = true, IReadOnlyList<DayOfWeek>? days = null) => new()
        { Name = "t", Enabled = enabled, Trigger = AutomationTrigger.TimeOfDay, Time = time, ProfileId = profile ?? DefaultProfiles.NightId, Days = days };

    private static AutomationRule AppRule(bool restore = true, Guid? profile = null) => new()
        { Name = "cs2", Enabled = true, Trigger = AutomationTrigger.ApplicationRunning, ExecutableName = "cs2.exe", ProfileId = profile ?? DefaultProfiles.GamingId, RestorePreviousOnClose = restore };

    private static AutomationRule Simple(AutomationTrigger t, Guid? profile = null) => new() { Name = t.ToString(), Enabled = true, Trigger = t, ProfileId = profile ?? DefaultProfiles.NightId };

    private static async Task<(ProfileRig Rig, FakeApplier Applier, AutomationEngine Engine)> NewAsync(bool applierTracksState = true, bool events = false)
    {
        var rig = await new ProfileRig().InitAsync();
        var applier = new FakeApplier { State = applierTracksState ? rig.State : null };
        var engine = rig.Engine(applier, events);
        await engine.LoadAsync();
        return (rig, applier, engine);
    }

    private static void At(ProfileRig rig, int hour, int minute, int day = 4) => rig.Clock.Now = new DateTimeOffset(2026, 12, day, hour, minute, 0, TimeSpan.Zero);

    // ---- defaults ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_example_rules_exist_but_are_disabled_and_nothing_runs_or_polls()
    {
        var (rig, applier, engine) = await NewAsync();
        using var _ = rig; using var __ = engine;
        Assert.Equal(2, engine.Rules.Count);
        Assert.All(engine.Rules, r => Assert.False(r.Enabled));

        await engine.StartAsync();
        At(rig, 22, 0);
        await engine.TickAsync();
        Assert.Empty(applier.Applied);
        Assert.False(engine.IsLoopRunning);        // no background work while no rule needs it
        Assert.Equal(0, rig.Apps.Lists);           // and no process listing either
    }

    [Fact]
    public async Task The_polling_loop_runs_only_while_a_time_or_application_rule_is_enabled()
    {
        var (rig, _, engine) = await NewAsync();
        using var _r = rig; using var _e = engine;
        var night = engine.Rules.First(r => r.Trigger == AutomationTrigger.TimeOfDay);

        await engine.SetEnabledAsync(night.Id, true);
        Assert.True(engine.IsLoopRunning);
        await engine.SetEnabledAsync(night.Id, false);
        Assert.False(engine.IsLoopRunning);

        await engine.SaveRuleAsync(Simple(AutomationTrigger.Startup));          // event-driven rules do not need the loop
        Assert.False(engine.IsLoopRunning);
        Assert.NotNull(rig.AutomationStore.Document);
        Assert.Equal(3, rig.AutomationStore.Document!.Rules.Count);
    }

    // ---- time ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_time_rule_fires_once_at_its_time_not_before_and_not_again_the_same_day()
    {
        var (rig, applier, engine) = await NewAsync(applierTracksState: false);
        using var _r = rig; using var _e = engine;
        await engine.SaveRuleAsync(TimeRule(new TimeOnly(22, 0)));

        At(rig, 21, 59);
        await engine.TickAsync();
        Assert.Empty(applier.Applied);

        At(rig, 22, 0);
        await engine.TickAsync();
        Assert.Equal([(DefaultProfiles.NightId, ProfileTrigger.TimeOfDay)], applier.Applied);

        At(rig, 22, 1);
        await engine.TickAsync();
        await engine.TickAsync();
        Assert.Single(applier.Applied);            // duplicate trigger prevention

        At(rig, 22, 0, day: 5);                    // the next day it fires again
        await engine.TickAsync();
        Assert.Equal(2, applier.Applied.Count);
    }

    [Fact]
    public async Task A_time_rule_missed_by_a_long_time_is_not_run_late_and_the_weekday_filter_applies()
    {
        var (rig, applier, engine) = await NewAsync(applierTracksState: false);
        using var _r = rig; using var _e = engine;
        await engine.SaveRuleAsync(TimeRule(new TimeOnly(22, 0)));
        At(rig, 23, 30);                           // the app was not running at 22:00
        await engine.TickAsync();
        Assert.Empty(applier.Applied);

        await engine.SaveRuleAsync(TimeRule(new TimeOnly(8, 0), days: [DayOfWeek.Monday]));   // 2026-12-04 is a Friday
        At(rig, 8, 0);
        await engine.TickAsync();
        Assert.Empty(applier.Applied);
    }

    [Fact]
    public async Task A_profile_that_is_already_active_is_not_applied_again_and_the_skip_is_recorded()
    {
        var (rig, applier, engine) = await NewAsync();
        using var _r = rig; using var _e = engine;
        await rig.State.UpdateAsync(s => s with { ActiveProfileId = DefaultProfiles.NightId });
        await engine.SaveRuleAsync(TimeRule(new TimeOnly(22, 0)));
        At(rig, 22, 0);
        await engine.TickAsync();
        Assert.Empty(applier.Applied);
        var entry = Assert.Single(rig.History.Entries);
        Assert.Equal(ProfileExecutionStatus.Skipped, entry.Status);
        Assert.Contains("already active", entry.Message);
    }

    // ---- startup / unlock / exit -----------------------------------------------------------------------------------

    [Fact]
    public async Task Only_enabled_startup_rules_run_at_start()
    {
        var (rig, applier, engine) = await NewAsync();
        using var _r = rig; using var _e = engine;
        await engine.SaveRuleAsync(Simple(AutomationTrigger.Startup) with { Enabled = false });
        await engine.StartAsync();
        Assert.Empty(applier.Applied);

        await engine.SaveRuleAsync(Simple(AutomationTrigger.Startup, DefaultProfiles.WorkId));
        await engine.StartAsync();
        Assert.Equal([(DefaultProfiles.WorkId, ProfileTrigger.Startup)], applier.Applied);
    }

    [Fact]
    public async Task Unlocking_windows_runs_the_unlock_rules_and_a_double_event_is_ignored()
    {
        var (rig, applier, engine) = await NewAsync(applierTracksState: false, events: true);
        using var _r = rig; using var _e = engine;
        await engine.SaveRuleAsync(Simple(AutomationTrigger.SessionUnlock));
        await engine.StartAsync();

        rig.Events.Raise();
        await DisplayRig.Until(() => applier.Applied.Count == 1);
        rig.Events.Raise();                         // Windows can raise it twice
        await Task.Delay(100);
        Assert.Equal([(DefaultProfiles.NightId, ProfileTrigger.SessionUnlock)], applier.Applied);

        At(rig, 10, 5);
        await engine.UnlockedAsync();
        Assert.Equal(2, applier.Applied.Count);     // a later unlock is a new event
    }

    [Fact]
    public async Task App_exit_rules_run_when_asked_and_not_otherwise()
    {
        var (rig, applier, engine) = await NewAsync();
        using var _r = rig; using var _e = engine;
        await engine.ExitAsync();
        Assert.Empty(applier.Applied);
        await engine.SaveRuleAsync(Simple(AutomationTrigger.AppExit, DefaultProfiles.WorkId));
        await engine.ExitAsync();
        Assert.Equal([(DefaultProfiles.WorkId, ProfileTrigger.AppExit)], applier.Applied);
    }

    // ---- application detection ------------------------------------------------------------------------------------------

    [Fact]
    public async Task Counter_strike_is_detected_by_process_name_only_and_applied_once_while_it_stays_open()
    {
        var (rig, applier, engine) = await NewAsync();
        using var _r = rig; using var _e = engine;
        await engine.SaveRuleAsync(AppRule());

        await engine.TickAsync();
        Assert.Empty(applier.Applied);

        rig.Apps.Names.Add("cs2");
        await engine.TickAsync();
        Assert.Equal([(DefaultProfiles.GamingId, ProfileTrigger.ApplicationStarted)], applier.Applied);

        await engine.TickAsync();
        await engine.TickAsync();
        Assert.Single(applier.Applied);             // no repeated application while it stays active
    }

    [Fact]
    public async Task Closing_the_game_restores_the_profile_that_was_active_before()
    {
        var (rig, applier, engine) = await NewAsync();
        using var _r = rig; using var _e = engine;
        await rig.State.UpdateAsync(s => s with { ActiveProfileId = DefaultProfiles.WorkId });
        await engine.SaveRuleAsync(AppRule());

        rig.Apps.Names.Add("cs2");
        await engine.TickAsync();
        rig.Apps.Names.Clear();
        await engine.TickAsync();

        Assert.Equal((DefaultProfiles.WorkId, ProfileTrigger.ApplicationClosed), applier.Applied.Last());
        Assert.Equal(DefaultProfiles.WorkId, rig.State.State.ActiveProfileId);
    }

    [Fact]
    public async Task Closing_the_game_with_no_previous_profile_restores_the_saved_settings_and_restoration_is_optional()
    {
        var (rig, applier, engine) = await NewAsync();
        using var _r = rig; using var _e = engine;
        var rule = AppRule();
        await engine.SaveRuleAsync(rule);
        rig.Apps.Names.Add("cs2");
        await engine.TickAsync();
        rig.Apps.Names.Clear();
        await engine.TickAsync();
        Assert.Equal(1, applier.Restores);

        await engine.SaveRuleAsync(rule with { RestorePreviousOnClose = false });
        rig.Apps.Names.Add("cs2");
        await engine.TickAsync();
        rig.Apps.Names.Clear();
        await engine.TickAsync();
        Assert.Equal(1, applier.Restores);          // restoration is only done when the rule asks for it
    }

    [Fact]
    public async Task Closing_the_game_does_not_undo_a_profile_the_user_chose_meanwhile()
    {
        var (rig, applier, engine) = await NewAsync();
        using var _r = rig; using var _e = engine;
        await engine.SaveRuleAsync(AppRule());
        rig.Apps.Names.Add("cs2");
        await engine.TickAsync();
        await rig.State.UpdateAsync(s => s with { ActiveProfileId = DefaultProfiles.NightId });
        rig.Apps.Names.Clear();
        await engine.TickAsync();
        Assert.Equal(0, applier.Restores);
        Assert.Single(applier.Applied);
    }

    [Fact]
    public async Task A_rule_that_names_a_path_or_an_unlisted_process_is_not_matched_by_accident()
    {
        Assert.Equal("cs2", ProcessRunningApplications.Normalize("CS2.EXE"), ignoreCase: true);
        Assert.Equal("cs2", ProcessRunningApplications.Normalize("cs2"), ignoreCase: true);
        var (rig, applier, engine) = await NewAsync();
        using var _r = rig; using var _e = engine;
        await engine.SaveRuleAsync(AppRule());
        rig.Apps.Names.Add("cs2launcher");
        await engine.TickAsync();
        Assert.Empty(applier.Applied);
    }

    // ---- manual override, cancellation, errors -----------------------------------------------------------------------------

    [Fact]
    public async Task A_manual_apply_pauses_automatic_rules_until_it_expires_or_is_cleared()
    {
        var (rig, applier, engine) = await NewAsync(applierTracksState: false);
        using var _r = rig; using var _e = engine;
        await engine.SaveRuleAsync(TimeRule(new TimeOnly(10, 5)));
        At(rig, 10, 0);

        var manual = await engine.ManualApplyAsync(DefaultProfiles.WorkId);
        Assert.Equal(ProfileExecutionStatus.Applied, manual.Status);
        Assert.Equal((DefaultProfiles.WorkId, ProfileTrigger.Manual), applier.Applied.Single());
        Assert.True(engine.IsOverrideActive);

        At(rig, 10, 5);
        await engine.TickAsync();
        Assert.Single(applier.Applied);             // suppressed
        var skipped = Assert.Single(rig.History.Entries);
        Assert.Equal(ProfileExecutionStatus.Skipped, skipped.Status);
        Assert.Contains("manual override", skipped.Message);

        engine.ClearOverride();
        Assert.False(engine.IsOverrideActive);
        await engine.SaveRuleAsync(TimeRule(new TimeOnly(10, 6)));
        At(rig, 10, 6);
        await engine.TickAsync();
        Assert.Equal(2, applier.Applied.Count);

        var again = await engine.ManualApplyAsync(DefaultProfiles.WorkId);
        Assert.True(again.IsSuccess);
        Assert.True(engine.IsOverrideActive);
        At(rig, 11, 0);                             // 30 minutes later
        Assert.False(engine.IsOverrideActive);
    }

    [Fact]
    public async Task A_rejected_or_cancelled_manual_apply_does_not_start_an_override()
    {
        var (rig, applier, engine) = await NewAsync();
        using var _r = rig; using var _e = engine;
        applier.Behavior = (id, t, _) => Task.FromResult(new ProfileExecutionResult { ProfileId = id, Trigger = t, Status = ProfileExecutionStatus.Rejected });
        await engine.ManualApplyAsync(DefaultProfiles.WorkId);
        Assert.False(engine.IsOverrideActive);
    }

    [Fact]
    public async Task Cancelling_stops_the_automatic_execution_in_progress()
    {
        var (rig, applier, engine) = await NewAsync();
        using var _r = rig; using var _e = engine;
        var entered = new TaskCompletionSource();
        applier.Behavior = async (id, t, ct) => { entered.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); throw new InvalidOperationException(); };
        await engine.SaveRuleAsync(TimeRule(new TimeOnly(22, 0)));
        At(rig, 22, 0);

        var tick = engine.TickAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        engine.CancelCurrent();
        await tick.WaitAsync(TimeSpan.FromSeconds(5));   // completes instead of hanging
        Assert.Single(applier.Applied);
    }

    [Fact]
    public async Task A_manual_apply_cancels_a_running_automatic_one_and_goes_next()
    {
        var (rig, applier, engine) = await NewAsync();
        using var _r = rig; using var _e = engine;
        var entered = new TaskCompletionSource();
        applier.Behavior = async (id, t, ct) =>
        {
            if (t != ProfileTrigger.TimeOfDay)
                return new ProfileExecutionResult { ProfileId = id, Trigger = t, Status = ProfileExecutionStatus.Applied };
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException();
        };
        await engine.SaveRuleAsync(TimeRule(new TimeOnly(22, 0)));
        At(rig, 22, 0);
        var tick = engine.TickAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var manual = await engine.ManualApplyAsync(DefaultProfiles.WorkId).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ProfileExecutionStatus.Applied, manual.Status);
        await tick.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_second_trigger_while_one_is_running_is_skipped_and_recorded()
    {
        var (rig, applier, engine) = await NewAsync();
        using var _r = rig; using var _e = engine;
        var gate = new TaskCompletionSource();
        var entered = new TaskCompletionSource();
        applier.Behavior = async (id, t, ct) => { entered.TrySetResult(); await gate.Task; return new ProfileExecutionResult { ProfileId = id, Trigger = t, Status = ProfileExecutionStatus.Applied }; };
        await engine.SaveRuleAsync(Simple(AutomationTrigger.SessionUnlock));
        await engine.SaveRuleAsync(Simple(AutomationTrigger.AppExit, DefaultProfiles.WorkId));

        var first = engine.UnlockedAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await engine.ExitAsync();
        gate.SetResult();
        await first;

        Assert.Single(applier.Applied);
        Assert.Contains(rig.History.Entries, e => e.Status == ProfileExecutionStatus.Skipped && e.Message.Contains("Another profile"));
    }

    [Fact]
    public async Task A_failing_profile_is_reported_as_an_error_and_executions_are_published()
    {
        var (rig, applier, engine) = await NewAsync();
        using var _r = rig; using var _e = engine;
        var errors = new List<string>();
        var results = new List<ProfileExecutionResult>();
        engine.ErrorOccurred += (_, m) => errors.Add(m);
        engine.Executed += (_, r) => results.Add(r);

        applier.Behavior = (id, t, _) => Task.FromResult(new ProfileExecutionResult { ProfileId = id, Trigger = t, Status = ProfileExecutionStatus.RollbackIncomplete, Message = "bad" });
        await engine.SaveRuleAsync(Simple(AutomationTrigger.AppExit));
        await engine.ExitAsync();
        Assert.Single(errors);
        Assert.Contains("bad", errors[0]);
        Assert.Single(results);

        applier.Behavior = (_, _, _) => throw new InvalidOperationException("boom");
        await engine.ExitAsync();
        Assert.Equal(2, errors.Count);
        Assert.Contains("boom", errors[1]);
    }

    [Fact]
    public async Task A_rule_whose_profile_was_deleted_is_skipped()
    {
        var (rig, applier, engine) = await NewAsync();
        using var _r = rig; using var _e = engine;
        await engine.SaveRuleAsync(Simple(AutomationTrigger.AppExit, Guid.NewGuid()));
        await engine.ExitAsync();
        Assert.Empty(applier.Applied);
        Assert.Equal(ProfileExecutionStatus.Skipped, Assert.Single(rig.History.Entries).Status);
    }

    [Fact]
    public async Task Rules_survive_a_restart()
    {
        var (rig, _, engine) = await NewAsync();
        using var _r = rig; using var _e = engine;
        await engine.SaveRuleAsync(AppRule());
        var second = rig.Engine(new FakeApplier());
        await second.LoadAsync();
        Assert.Contains(second.Rules, r => r.Trigger == AutomationTrigger.ApplicationRunning && r.Enabled && r.ExecutableName == "cs2.exe");
        second.Dispose();
    }

    [Fact]
    public async Task The_real_engine_with_the_real_service_applies_a_profile_end_to_end_over_fakes()
    {
        using var rig = await new ProfileRig().InitAsync();
        using var engine = rig.Engine();
        await engine.LoadAsync();
        await engine.SaveRuleAsync(TimeRule(new TimeOnly(22, 0)));
        At(rig, 22, 0);
        await engine.TickAsync();
        Assert.Equal([(AocControlCenter.Core.Settings.WritableFeature.Brightness, 25u)], rig.Session.Writes);
        Assert.Equal(DefaultProfiles.NightId, rig.State.State.ActiveProfileId);
        Assert.Equal(ProfileTrigger.TimeOfDay, rig.History.Entries.Last().Trigger);
    }
}

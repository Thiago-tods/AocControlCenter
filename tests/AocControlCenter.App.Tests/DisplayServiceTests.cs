using System.IO;
using AocControlCenter.Core.Display;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Results;
using AocControlCenter.Infrastructure.Settings;
using AocControlCenter.Windows.Display;
using static AocControlCenter.App.Tests.DisplayData;

namespace AocControlCenter.App.Tests;

/// <summary>Parsing, exact comparison and identity. No Windows involved.</summary>
public class DisplayModelTests
{
    [Theory]
    [InlineData("144", 144u, 1u)]
    [InlineData("144 Hz", 144u, 1u)]
    [InlineData("59.94", 2997u, 50u)]
    [InlineData("59,94 Hz", 2997u, 50u)]
    [InlineData("60000/1001", 60000u, 1001u)]
    public void Refresh_rates_parse_to_exact_fractions(string text, uint n, uint d)
    {
        Assert.True(RefreshRate.TryParse(text, out var rate));
        Assert.True(rate.Equals(new RefreshRate(n, d)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("fast")]
    [InlineData("-5")]
    public void Garbage_refresh_rates_are_rejected(string text) => Assert.False(RefreshRate.TryParse(text, out _));

    [Fact]
    public void Refresh_rates_compare_exactly_not_by_rounding()
    {
        var ntsc = new RefreshRate(60000, 1001);
        Assert.False(ntsc.Equals(RefreshRate.FromHz(60)));          // 59.94 is not 60
        Assert.True(ntsc.Equals(new RefreshRate(120000, 2002)));    // same fraction, different spelling
        Assert.True(ntsc.SameNominal(RefreshRate.FromHz(60)));      // but both are "60 Hz" in a mode list
        Assert.True(RefreshRate.FromHz(144) > RefreshRate.FromHz(120));
        Assert.False(new RefreshRate(5994, 100).Equals(new RefreshRate(5995, 100)));
        Assert.Equal("59.94 Hz", ntsc.ToString());
        Assert.Equal("144 Hz", RefreshRate.FromHz(144).ToString());
    }

    [Theory]
    [InlineData("1280x960", 1280, 960)]
    [InlineData("1280 × 960", 1280, 960)]
    [InlineData("1920*1080", 1920, 1080)]
    public void Resolutions_parse(string text, int w, int h)
    {
        Assert.True(DisplayResolution.TryParse(text, out var r));
        Assert.Equal(new DisplayResolution(w, h), r);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("1280")]
    [InlineData("0x0")]
    public void Garbage_resolutions_are_rejected(string text) => Assert.False(DisplayResolution.TryParse(text, out _));

    [Fact]
    public void Identity_uses_the_device_path_not_the_display_name()
    {
        var a = Aoc();
        var renamed = a.Identity with { GdiDeviceName = @"\\.\DISPLAY7" };
        Assert.True(a.Identity.Matches(renamed));                         // same monitor, Windows renumbered the display
        var twin = a.Identity with { MonitorDevicePath = @"\\?\DISPLAY#AOC2203#other#{x}" };
        Assert.False(a.Identity.Matches(twin));                           // same model, different physical monitor
        var noPath = new DisplayIdentity(a.Identity.GdiDeviceName, null, "AOC2203", null);
        Assert.True(noPath.Matches(noPath with { }));
        Assert.False(noPath.Matches(noPath with { GdiDeviceName = @"\\.\DISPLAY9" }));
        Assert.NotEqual(a.Identity.Key, Other().Identity.Key);
    }

    [Fact]
    public void Scaling_comes_from_the_effective_dpi_of_that_display()
    {
        Assert.Equal(125, Aoc(dpi: 120).ScalingPercent);
        Assert.Equal(100, Other().ScalingPercent);
        Assert.Null((Aoc() with { EffectiveDpi = null }).ScalingPercent);
    }

    [Fact]
    public void The_exact_rational_rate_wins_when_windows_reports_one()
    {
        var d = Aoc(M(1920, 1080, 60)) with { ExactRefreshRate = new RefreshRate(60000, 1001) };
        Assert.Equal("59.94 Hz", d.CurrentRefreshRate.ToString());
        Assert.Equal("60 Hz", Aoc(M(1920, 1080, 60)).CurrentRefreshRate.ToString());
    }

    [Fact]
    public void Portrait_swaps_the_effective_resolution_only()
    {
        var d = Aoc(orientation: DisplayOrientation.Portrait);
        Assert.Equal(new DisplayResolution(1080, 1920), d.EffectiveResolution);
        Assert.Equal(new DisplayResolution(1920, 1080), d.Current.Resolution);
    }
}

public class CS2PlannerTests
{
    [Fact]
    public void The_cs2_candidate_is_the_highest_listed_rate_not_a_constant()
    {
        var plan = GamingModePlanner.Plan(Aoc());
        Assert.NotNull(plan);
        Assert.Equal(new DisplayResolution(1280, 960), plan.Resolution);
        Assert.Equal(RefreshRate.FromHz(144), plan.Rate);

        // A display whose best 1280x960 rate is 75 Hz gets 75 Hz: nothing is assumed.
        var slow = Aoc(modes: [M(1280, 960, 60), M(1280, 960, 75), M(1920, 1080, 144)]);
        Assert.Equal(RefreshRate.FromHz(75), GamingModePlanner.Plan(slow)!.Rate);
    }

    [Fact]
    public void No_candidate_when_the_display_does_not_list_the_resolution_or_only_interlaced()
    {
        Assert.Null(GamingModePlanner.Plan(Aoc(modes: [M(1920, 1080, 60)])));
        Assert.Null(GamingModePlanner.Plan(Aoc(modes: [M(1280, 960, 120, interlaced: true)])));
    }

    [Fact]
    public void Planning_never_writes_anything()
    {
        using var rig = new DisplayRig();
        _ = GamingModePlanner.Plan(rig.Aoc);
        Assert.Empty(rig.Write.Calls);
    }
}

/// <summary>Validation: only modes the display itself lists are acceptable.</summary>
public class DisplayValidationTests
{
    private readonly DisplayRig _rig = new();
    private IReadOnlyList<DisplayDescriptor> Displays => _rig.Api.Displays;

    private DisplayModeValidationResult Check(DisplayMode mode, DisplayOrientation? o = null) =>
        _rig.Service.Validate(Request(_rig.Aoc, mode, o), Displays);

    [Fact]
    public void A_listed_mode_is_valid() => Assert.Equal(DisplayValidationOutcome.Valid, Check(M(1280, 960, 120)).Outcome);

    [Fact]
    public void A_resolution_the_gpu_may_do_but_this_display_does_not_list_is_rejected() =>
        Assert.Equal(DisplayValidationOutcome.UnsupportedResolution, Check(M(2560, 1440, 60)).Outcome);

    [Fact]
    public void A_rate_that_is_not_listed_at_that_resolution_is_rejected_even_if_listed_at_another()
    {
        // 144 Hz exists at 1920x1080 but 100 Hz does not exist at 1280x960.
        Assert.Equal(DisplayValidationOutcome.UnsupportedRefreshRate, Check(M(1280, 960, 100)).Outcome);
        Assert.Equal(DisplayValidationOutcome.UnsupportedRefreshRate, Check(M(1280, 720, 144)).Outcome);
    }

    [Fact]
    public void Exact_rational_rates_are_not_confused_with_whole_numbers()
    {
        var ntsc = new DisplayMode(1920, 1080, new RefreshRate(60000, 1001));
        Assert.Equal(DisplayValidationOutcome.UnsupportedRefreshRate, Check(ntsc).Outcome);
    }

    [Fact]
    public void Scan_type_must_match() => Assert.Equal(DisplayValidationOutcome.UnsupportedMode, Check(M(1280, 960, 60, interlaced: true)).Outcome);

    [Fact]
    public void Same_mode_and_orientation_is_no_change() => Assert.Equal(DisplayValidationOutcome.NoChange, Check(M(1920, 1080, 144)).Outcome);

    [Fact]
    public void A_new_orientation_alone_is_a_valid_change() =>
        Assert.Equal(DisplayValidationOutcome.Valid, Check(M(1920, 1080, 144), DisplayOrientation.PortraitFlipped).Outcome);

    [Fact]
    public void Unknown_orientation_and_empty_sizes_are_invalid()
    {
        Assert.Equal(DisplayValidationOutcome.InvalidRequest, Check(M(1920, 1080, 60), DisplayOrientation.Unknown).Outcome);
        Assert.Equal(DisplayValidationOutcome.InvalidRequest, Check(M(0, 0, 60)).Outcome);
    }

    [Fact]
    public void A_display_that_is_gone_or_inactive_is_reported()
    {
        var ghost = new DisplayModeRequest(new DisplayIdentity(@"\\.\DISPLAY99", @"\\?\gone", "AOC2203", null), M(1920, 1080, 60), DisplayOrientation.Landscape);
        Assert.Equal(DisplayValidationOutcome.DisplayNotFound, _rig.Service.Validate(ghost, Displays).Outcome);
        var inactive = new[] { Aoc(active: false) };
        Assert.Equal(DisplayValidationOutcome.DisplayInactive, _rig.Service.Validate(Request(Aoc(), M(1280, 960, 60)), inactive).Outcome);
    }
}

/// <summary>The transactional workflow, against a fake Windows.</summary>
public class DisplayTransactionTests
{
    private static readonly DisplayMode Cs2 = M(1280, 960, 120);

    [Fact]
    public void The_default_confirmation_window_is_fifteen_seconds()
    {
        using var s = new DisplayConfigurationService(new FakeDisplayApi(), new FakeDisplayWriteApi(new FakeDisplayApi()), new InMemoryDisplayStore());
        Assert.Equal(TimeSpan.FromSeconds(15), s.ConfirmationTimeout);
    }

    [Fact]
    public async Task Discovery_reads_only_and_never_applies()
    {
        using var rig = new DisplayRig();
        var result = await rig.Service.DiscoverAsync();
        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Value!.Count);
        Assert.Empty(rig.Write.Calls);
        Assert.Equal(0, rig.Store.Saves);
        Assert.Null(rig.Service.Pending);
    }

    [Fact]
    public async Task A_valid_change_is_tested_snapshotted_applied_verified_and_then_waits_for_the_user()
    {
        using var rig = new DisplayRig();
        var before = rig.Aoc;
        var storedBeforeApply = -1;
        var markerBeforeApply = false;
        rig.Write.Hook = (op, _) => { if (op == "Temporary") { storedBeforeApply = rig.Store.Snapshots.Count; markerBeforeApply = rig.Store.Marker is not null; } return null; };

        var result = await rig.Service.ApplyAsync(Request(before, Cs2));

        Assert.Equal(DisplayChangeStatus.PendingConfirmation, result.Status);
        Assert.Equal(["Test", "Temporary"], rig.Write.Calls.Select(c => c.Op));        // validated with CDS_TEST first, nothing persisted yet
        Assert.Equal(1, storedBeforeApply);                                              // the snapshot existed before the change
        Assert.True(markerBeforeApply);
        Assert.Equal(Cs2, rig.Aoc.Current);                                              // verified against what Windows now reports
        Assert.NotNull(rig.Service.Pending);
        Assert.Equal(before.Current, rig.Service.Pending!.Before.Find(before.Identity)!.Mode);
        Assert.Equal(Cs2, rig.Service.Pending.After.Find(before.Identity)!.Mode);
        Assert.Equal(rig.Other.Current, M(1920, 1200, 60));                             // the other display was not touched
    }

    [Fact]
    public async Task Keeping_persists_clears_the_marker_and_never_overwrites_the_original_snapshot()
    {
        using var rig = new DisplayRig();
        var original = rig.Aoc.Current;
        await rig.Service.ApplyAsync(Request(rig.Aoc, Cs2));
        var kept = await rig.Service.KeepAsync();

        Assert.Equal(DisplayChangeStatus.Confirmed, kept.Status);
        Assert.False(kept.NotPersisted);
        Assert.Equal(["Test", "Temporary", "Persistent"], rig.Write.Calls.Select(c => c.Op));
        Assert.Null(rig.Service.Pending);
        Assert.Null(rig.Store.Marker);
        Assert.Single(rig.Store.Snapshots);                                              // the original snapshot is still the only one
        Assert.Equal(original, rig.Store.Snapshots.Values.Single().Find(rig.Aoc.Identity)!.Mode);
    }

    [Fact]
    public async Task Keeping_a_change_that_could_not_be_saved_is_reported_as_session_only()
    {
        using var rig = new DisplayRig();
        rig.Write.Hook = (op, _) => op == "Persistent" ? HardwareError.Other("ChangeDisplaySettingsEx", "DISP_CHANGE_RESTART") : null;
        await rig.Service.ApplyAsync(Request(rig.Aoc, Cs2));
        var kept = await rig.Service.KeepAsync();
        Assert.Equal(DisplayChangeStatus.Confirmed, kept.Status);
        Assert.True(kept.NotPersisted);
        Assert.Equal(Cs2, rig.Aoc.Current);
    }

    [Fact]
    public async Task Explicit_revert_restores_the_original_and_never_persists()
    {
        using var rig = new DisplayRig();
        var original = rig.Aoc.Current;
        await rig.Service.ApplyAsync(Request(rig.Aoc, Cs2));
        var result = await rig.Service.RevertAsync();

        Assert.Equal(DisplayChangeStatus.Reverted, result.Status);
        Assert.Equal(original, rig.Aoc.Current);
        Assert.DoesNotContain(rig.Write.Calls, c => c.Op == "Persistent");
        Assert.Null(rig.Service.Pending);
        Assert.Null(rig.Store.Marker);
    }

    [Fact]
    public async Task Timeout_restores_the_original_automatically()
    {
        using var rig = new DisplayRig(TimeSpan.FromSeconds(3));
        var original = rig.Aoc.Current;
        await rig.Service.ApplyAsync(Request(rig.Aoc, Cs2));
        Assert.Equal(TimeSpan.FromSeconds(3), rig.Service.Pending!.Remaining);

        await rig.Clock.TickAsync();
        await DisplayRig.Until(() => rig.Service.Pending?.Remaining == TimeSpan.FromSeconds(2));
        await rig.Clock.TickAsync();
        await rig.Clock.TickAsync();
        await DisplayRig.Until(() => rig.Service.Pending is null);

        Assert.Equal(DisplayChangeStatus.RevertedByTimeout, rig.Service.LastBackgroundResult!.Status);
        Assert.Equal(original, rig.Aoc.Current);
        Assert.Null(rig.Store.Marker);
        Assert.DoesNotContain(rig.Write.Calls, c => c.Op == "Persistent");
    }

    [Fact]
    public async Task Keeping_stops_the_countdown_so_it_cannot_revert_afterwards()
    {
        using var rig = new DisplayRig(TimeSpan.FromSeconds(2));
        await rig.Service.ApplyAsync(Request(rig.Aoc, Cs2));
        await rig.Service.KeepAsync();
        await Task.Delay(50);
        Assert.Equal(Cs2, rig.Aoc.Current);
        Assert.Null(rig.Service.LastBackgroundResult);
    }

    [Fact]
    public async Task Unsupported_requests_are_rejected_before_anything_is_written_or_saved()
    {
        using var rig = new DisplayRig();
        var result = await rig.Service.ApplyAsync(Request(rig.Aoc, M(2560, 1440, 60)));
        Assert.Equal(DisplayChangeStatus.Rejected, result.Status);
        Assert.Equal(DisplayValidationOutcome.UnsupportedResolution, result.Validation!.Outcome);
        Assert.Empty(rig.Write.Calls);                      // not even CDS_TEST
        Assert.Equal(0, rig.Store.Saves);
        Assert.Null(rig.Store.Marker);
    }

    [Fact]
    public async Task Asking_for_the_current_mode_changes_nothing()
    {
        using var rig = new DisplayRig();
        var result = await rig.Service.ApplyAsync(Request(rig.Aoc, rig.Aoc.Current));
        Assert.Equal(DisplayChangeStatus.NoChange, result.Status);
        Assert.Empty(rig.Write.Calls);
    }

    [Fact]
    public async Task When_windows_rejects_the_test_nothing_is_changed_or_saved()
    {
        using var rig = new DisplayRig();
        rig.Write.Hook = (op, _) => op == "Test" ? HardwareError.Other("ChangeDisplaySettingsEx", "DISP_CHANGE_BADMODE (-2)") : null;
        var result = await rig.Service.ApplyAsync(Request(rig.Aoc, Cs2));
        Assert.Equal(DisplayChangeStatus.Rejected, result.Status);
        Assert.Equal(DisplayValidationOutcome.RejectedByWindows, result.Validation!.Outcome);
        Assert.Contains("BADMODE", result.Error!.Message);
        Assert.Equal(["Test"], rig.Write.Calls.Select(c => c.Op));
        Assert.Equal(0, rig.Store.Saves);
    }

    [Fact]
    public async Task A_native_failure_while_applying_leaves_the_original_in_place_and_reports_it()
    {
        using var rig = new DisplayRig();
        var original = rig.Aoc.Current;
        rig.Write.Hook = (op, _) => op == "Temporary" ? HardwareError.Other("ChangeDisplaySettingsEx", "DISP_CHANGE_FAILED (-1)") : null;
        var result = await rig.Service.ApplyAsync(Request(rig.Aoc, Cs2));
        Assert.Equal(DisplayChangeStatus.NativeFailure, result.Status);
        Assert.Contains("FAILED", result.Error!.Message);
        Assert.Equal(original, rig.Aoc.Current);
        Assert.Null(rig.Service.Pending);
        Assert.Null(rig.Store.Marker);
    }

    [Fact]
    public async Task Success_is_never_reported_when_verification_fails()
    {
        using var rig = new DisplayRig();
        var original = rig.Aoc.Current;
        rig.Write.IgnoreApply = true;                       // Windows says OK but the display did not change
        var result = await rig.Service.ApplyAsync(Request(rig.Aoc, Cs2));
        Assert.Equal(DisplayChangeStatus.VerificationFailed, result.Status);
        Assert.NotEqual(DisplayChangeStatus.PendingConfirmation, result.Status);
        Assert.Null(rig.Service.Pending);
        Assert.Equal(original, rig.Aoc.Current);
        Assert.Null(rig.Store.Marker);
    }

    [Fact]
    public async Task A_change_that_leaks_onto_another_display_fails_verification_and_both_are_restored()
    {
        using var rig = new DisplayRig();
        var aocBefore = rig.Aoc.Current;
        var otherBefore = rig.Other.Current;
        rig.Write.Hook = (op, _) =>
        {
            if (op == "Temporary" && rig.Aoc.Current == aocBefore)   // only the first apply misbehaves, not the restore
                rig.Api.Update(DisplayData.OtherGdi, d => d with { Current = M(1280, 800, 60) });
            return null;
        };
        var result = await rig.Service.ApplyAsync(Request(rig.Aoc, Cs2));
        Assert.Equal(DisplayChangeStatus.VerificationFailed, result.Status);
        Assert.Equal(aocBefore, rig.Aoc.Current);
        Assert.Equal(otherBefore, rig.Other.Current);
    }

    [Fact]
    public async Task Only_the_target_display_is_ever_written()
    {
        using var rig = new DisplayRig();
        await rig.Service.ApplyAsync(Request(rig.Aoc, Cs2));
        await rig.Service.RevertAsync();
        Assert.NotEmpty(rig.Write.Calls);
        Assert.All(rig.Write.Calls, c => Assert.Equal(DisplayData.AocGdi, c.Request.GdiDeviceName));

        // And the other direction: changing the other display leaves the AOC alone.
        rig.Write.Calls.Clear();
        await rig.Service.ApplyAsync(Request(rig.Other, M(1280, 800, 60)));
        Assert.All(rig.Write.Calls, c => Assert.Equal(DisplayData.OtherGdi, c.Request.GdiDeviceName));
        Assert.Equal(M(1920, 1080, 144), rig.Aoc.Current);
    }

    [Fact]
    public async Task A_second_change_is_refused_while_one_is_waiting()
    {
        using var rig = new DisplayRig();
        await rig.Service.ApplyAsync(Request(rig.Aoc, Cs2));
        var writes = rig.Write.Calls.Count;
        var second = await rig.Service.ApplyAsync(Request(rig.Aoc, M(1280, 720, 60)));
        Assert.Equal(DisplayChangeStatus.Rejected, second.Status);
        Assert.Equal(writes, rig.Write.Calls.Count);
    }

    [Fact]
    public async Task If_the_snapshot_cannot_be_saved_nothing_is_changed()
    {
        using var rig = new DisplayRig();
        rig.Store.FailSave = true;
        var result = await rig.Service.ApplyAsync(Request(rig.Aoc, Cs2));
        Assert.Equal(DisplayChangeStatus.Rejected, result.Status);
        Assert.DoesNotContain(rig.Write.Calls, c => c.Op == "Temporary");
        Assert.Equal(M(1920, 1080, 144), rig.Aoc.Current);
    }

    [Fact]
    public async Task If_the_display_disappears_before_the_change_nothing_is_applied()
    {
        using var rig = new DisplayRig();
        rig.Api.OnRead = () => { if (rig.Api.Reads == 2) rig.Api.Remove(DisplayData.AocGdi); };   // 1st read validates, 2nd is the identity re-check
        var result = await rig.Service.ApplyAsync(Request(rig.Aoc, Cs2));
        Assert.Equal(DisplayChangeStatus.DisplayDisconnected, result.Status);
        Assert.DoesNotContain(rig.Write.Calls, c => c.Op == "Temporary");
        Assert.Null(rig.Store.Marker);
    }

    [Fact]
    public async Task A_monitor_unplugged_during_the_countdown_ends_the_change_and_touches_nothing_else()
    {
        using var rig = new DisplayRig(TimeSpan.FromSeconds(5));
        await rig.Service.ApplyAsync(Request(rig.Aoc, Cs2));
        var writes = rig.Write.Calls.Count;
        rig.Api.Remove(DisplayData.AocGdi);

        await rig.Clock.TickAsync();
        await DisplayRig.Until(() => rig.Service.Pending is null);

        Assert.Equal(DisplayChangeStatus.DisplayDisconnected, rig.Service.LastBackgroundResult!.Status);
        Assert.Equal(writes, rig.Write.Calls.Count);          // nothing was sent to the missing display, nothing to the other one
        Assert.Equal(M(1920, 1200, 60), rig.Other.Current);
        Assert.Null(rig.Store.Marker);
    }

    [Fact]
    public async Task Cancelling_after_the_change_was_applied_rolls_it_back()
    {
        using var rig = new DisplayRig();
        using var cts = new CancellationTokenSource();
        var original = rig.Aoc.Current;
        rig.Write.Hook = (op, _) => { if (op == "Temporary") cts.Cancel(); return null; };
        var result = await rig.Service.ApplyAsync(Request(rig.Aoc, Cs2), cts.Token);
        Assert.Equal(DisplayChangeStatus.Cancelled, result.Status);
        Assert.Equal(original, rig.Aoc.Current);
        Assert.Null(rig.Service.Pending);
        Assert.Null(rig.Store.Marker);
    }

    [Fact]
    public async Task Cancelling_before_anything_was_applied_writes_nothing_and_leaves_no_marker()
    {
        using var rig = new DisplayRig();
        using var cts = new CancellationTokenSource();
        rig.Write.Hook = (op, _) => { if (op == "Test") cts.Cancel(); return null; };
        var result = await rig.Service.ApplyAsync(Request(rig.Aoc, Cs2), cts.Token);
        Assert.Equal(DisplayChangeStatus.Cancelled, result.Status);
        Assert.DoesNotContain(rig.Write.Calls, c => c.Op == "Temporary");
        Assert.Null(rig.Store.Marker);
    }

    [Fact]
    public async Task Closing_the_application_while_a_change_is_pending_restores_the_original()
    {
        var rig = new DisplayRig();
        var original = rig.Aoc.Current;
        await rig.Service.ApplyAsync(Request(rig.Aoc, Cs2));
        rig.Dispose();
        Assert.Equal(original, rig.Aoc.Current);
        Assert.Null(rig.Store.Marker);
    }

    [Fact]
    public async Task Failed_recovery_is_reported_with_the_snapshot_location_and_the_marker_stays()
    {
        using var rig = new DisplayRig();
        await rig.Service.ApplyAsync(Request(rig.Aoc, Cs2));
        rig.Write.Hook = (op, _) => op == "Temporary" ? HardwareError.Other("ChangeDisplaySettingsEx", "DISP_CHANGE_BADMODE (-2)") : null;

        var result = await rig.Service.RevertAsync();

        Assert.Equal(DisplayChangeStatus.RecoveryFailed, result.Status);
        Assert.False(result.IsSafe);
        Assert.NotNull(result.RecoveryError);
        Assert.StartsWith("memory://", result.SnapshotLocation);
        Assert.NotNull(rig.Store.Marker);                    // the next start can still offer a restore
        Assert.Equal(Cs2, rig.Aoc.Current);                  // we did not pretend it worked
    }

    [Fact]
    public async Task A_restore_continues_past_one_failing_display_and_reports_the_failure()
    {
        using var rig = new DisplayRig();
        var recovery = new DisplayRecoveryService(rig.Api, rig.Write, rig.Store);
        var snap = DisplayConfigurationSnapshot.From(rig.Api.Displays, "test", DateTimeOffset.UtcNow);
        rig.Api.Update(DisplayData.AocGdi, d => d with { Current = M(1280, 720, 60) });
        rig.Api.Update(DisplayData.OtherGdi, d => d with { Current = M(1280, 800, 60) });
        rig.Write.Hook = (_, r) => r.GdiDeviceName == DisplayData.AocGdi ? HardwareError.Other("ChangeDisplaySettingsEx", "DISP_CHANGE_FAILED (-1)") : null;

        var outcome = await recovery.RestoreAsync(snap);

        Assert.False(outcome.Succeeded);
        Assert.Equal(M(1920, 1200, 60), rig.Other.Current);  // the healthy one was still restored
    }

    [Fact]
    public async Task Restoring_skips_displays_that_are_already_right()
    {
        using var rig = new DisplayRig();
        var recovery = new DisplayRecoveryService(rig.Api, rig.Write, rig.Store);
        var snap = DisplayConfigurationSnapshot.From(rig.Api.Displays, "test", DateTimeOffset.UtcNow);
        var outcome = await recovery.RestoreAsync(snap);
        Assert.True(outcome.Succeeded);
        Assert.Equal(0, outcome.Restored);
        Assert.Empty(rig.Write.Calls);
    }

    [Fact]
    public async Task A_read_failure_stops_the_change_before_any_write()
    {
        using var rig = new DisplayRig();
        rig.Api.ReadError = HardwareError.Other("QueryDisplayConfig", "ERROR_ACCESS_DENIED");
        var result = await rig.Service.ApplyAsync(Request(Aoc(), Cs2));
        Assert.Equal(DisplayChangeStatus.NativeFailure, result.Status);
        Assert.Empty(rig.Write.Calls);
    }

    [Fact]
    public async Task An_interrupted_change_is_only_offered_and_restored_on_request()
    {
        using var rig = new DisplayRig();
        var original = rig.Aoc;
        var snap = DisplayConfigurationSnapshot.From(rig.Api.Displays, "before", DateTimeOffset.UtcNow);
        var location = await rig.Store.SaveAsync(snap);
        await rig.Store.SetPendingAsync(new PendingChangeMarker(location, "AOC → 1280 × 960", DateTimeOffset.UtcNow));
        rig.Api.Update(DisplayData.AocGdi, d => d with { Current = Cs2 });      // the state the crash left behind

        var marker = await rig.Service.GetInterruptedChangeAsync();
        Assert.NotNull(marker);
        Assert.Empty(rig.Write.Calls);                          // finding it changes nothing
        Assert.Equal(Cs2, rig.Aoc.Current);

        var result = await rig.Service.RestoreInterruptedChangeAsync();
        Assert.Equal(DisplayChangeStatus.Reverted, result.Status);
        Assert.Equal(original.Current, rig.Aoc.Current);
        Assert.Null(rig.Store.Marker);
    }

    [Fact]
    public async Task An_unreadable_interrupted_snapshot_reports_recovery_failure()
    {
        using var rig = new DisplayRig();
        await rig.Store.SetPendingAsync(new PendingChangeMarker("memory://missing", "x", DateTimeOffset.UtcNow));
        var result = await rig.Service.RestoreInterruptedChangeAsync();
        Assert.Equal(DisplayChangeStatus.RecoveryFailed, result.Status);
        Assert.Empty(rig.Write.Calls);
    }

    [Fact]
    public async Task Portrait_changes_are_validated_and_verified_like_any_other()
    {
        using var rig = new DisplayRig();
        var result = await rig.Service.ApplyAsync(Request(rig.Aoc, rig.Aoc.Current, DisplayOrientation.Portrait));
        Assert.Equal(DisplayChangeStatus.PendingConfirmation, result.Status);
        Assert.Equal(DisplayOrientation.Portrait, rig.Aoc.Orientation);
        await rig.Service.RevertAsync();
        Assert.Equal(DisplayOrientation.Landscape, rig.Aoc.Orientation);
    }
}

/// <summary>Snapshots survive a round trip through the JSON store and are never overwritten.</summary>
public class DisplaySnapshotStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "aoc-dsnap-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    [Fact]
    public async Task A_snapshot_round_trips_with_exact_rates_orientation_and_identity()
    {
        var store = new JsonDisplaySnapshotStore(_dir);
        var displays = new[]
        {
            Aoc(M(1920, 1080, 60), DisplayOrientation.PortraitFlipped, primary: true) with { ExactRefreshRate = new RefreshRate(60000, 1001) },
            Other(),
        };
        var snap = DisplayConfigurationSnapshot.From(displays, "unit test", DateTimeOffset.UtcNow);
        var path = await store.SaveAsync(snap);
        var loaded = await store.LoadAsync(path);

        Assert.Equal(snap.Id, loaded.Id);
        Assert.Equal(snap.Reason, loaded.Reason);
        Assert.Equal(2, loaded.Displays.Count);
        var aoc = loaded.Find(displays[0].Identity)!;
        Assert.Equal(DisplayOrientation.PortraitFlipped, aoc.Orientation);
        Assert.True(aoc.IsPrimary);
        Assert.Equal(displays[0].Identity, aoc.Identity);
        Assert.Equal(1920, aoc.Mode.Width);
        Assert.True(aoc.Mode.RefreshRate.Equals(RefreshRate.FromHz(60)));
        Assert.False(aoc.Mode.Interlaced);
    }

    [Fact]
    public async Task Interlaced_and_fractional_modes_survive()
    {
        var store = new JsonDisplaySnapshotStore(_dir);
        var d = Aoc(new DisplayMode(1920, 1080, new RefreshRate(60000, 1001), 32, true));
        var loaded = await store.LoadAsync(await store.SaveAsync(DisplayConfigurationSnapshot.From([d], "x", DateTimeOffset.UtcNow)));
        var mode = loaded.Displays.Single().Mode;
        Assert.True(mode.Interlaced);
        Assert.True(mode.RefreshRate.Equals(new RefreshRate(60000, 1001)));
    }

    [Fact]
    public async Task Every_snapshot_gets_its_own_file_and_leaves_no_temp_file()
    {
        var store = new JsonDisplaySnapshotStore(_dir);
        var a = await store.SaveAsync(DisplayConfigurationSnapshot.From([Aoc()], "a", DateTimeOffset.UtcNow));
        var b = await store.SaveAsync(DisplayConfigurationSnapshot.From([Aoc()], "b", DateTimeOffset.UtcNow));
        Assert.NotEqual(a, b);
        Assert.Equal(2, Directory.GetFiles(_dir, "display-*.json").Length);
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Fact]
    public async Task The_pending_marker_can_be_set_read_and_cleared()
    {
        var store = new JsonDisplaySnapshotStore(_dir);
        Assert.Null(await store.GetPendingAsync());
        var marker = new PendingChangeMarker("C:\\x.json", "AOC → 1280 × 960", DateTimeOffset.UtcNow);
        await store.SetPendingAsync(marker);
        var read = await store.GetPendingAsync();
        Assert.Equal("C:\\x.json", read!.SnapshotLocation);
        await store.ClearPendingAsync();
        Assert.Null(await store.GetPendingAsync());
    }

    [Fact]
    public async Task A_corrupt_marker_is_treated_as_absent_and_a_corrupt_snapshot_throws()
    {
        var store = new JsonDisplaySnapshotStore(_dir);
        Directory.CreateDirectory(_dir);
        await File.WriteAllTextAsync(Path.Combine(_dir, "pending-change.json"), "{ not json");
        Assert.Null(await store.GetPendingAsync());
        var bad = Path.Combine(_dir, "bad.json");
        await File.WriteAllTextAsync(bad, "null");
        await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync(bad));
    }
}

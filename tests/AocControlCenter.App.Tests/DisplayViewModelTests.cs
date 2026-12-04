using AocControlCenter.App.Localization;
using AocControlCenter.App.Services;
using AocControlCenter.App.ViewModels;
using AocControlCenter.Core.Display;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Preferences;
using AocControlCenter.Core.Results;

namespace AocControlCenter.App.Tests;

public class DisplayViewModelTests
{
    private static LocalizationManager En() { var l = new LocalizationManager(); l.SetLanguage(AppLanguages.English); return l; }

    private static async Task<(DisplayViewModel Vm, DisplayRig Rig)> Create(TimeSpan? timeout = null)
    {
        var rig = new DisplayRig(timeout);
        var session = new FakeSession { State = TestData.StateFor([TestData.Monitor(gdi: DisplayData.AocGdi)], saved: null) };
        var vm = new DisplayViewModel(rig.Service, session, En(), new OperationLog());
        await DisplayRig.Until(() => vm.DisplayItems.Count == 2 && vm.SelectedDisplay is not null && vm.Resolutions.Count > 0);
        return (vm, rig);
    }

    [Fact]
    public async Task The_aoc_display_is_selected_by_identity_and_lists_show_model_connection_and_primary()
    {
        var (vm, rig) = await Create();
        using var _ = rig;
        Assert.Equal(DisplayData.AocGdi, vm.SelectedDisplay!.Identity.GdiDeviceName);
        Assert.Contains("22B30HM23", vm.SelectedDisplay.Title);
        Assert.Contains("AOC2203", vm.SelectedDisplay.Subtitle);
        Assert.Contains("DVI", vm.SelectedDisplay.Subtitle);
        Assert.Contains(vm.DisplayItems, i => i.IsPrimary && i.Identity.GdiDeviceName == DisplayData.OtherGdi);
        Assert.Empty(rig.Write.Calls);                   // opening the page applies nothing
    }

    [Fact]
    public async Task Pickers_list_only_what_the_selected_display_lists()
    {
        var (vm, rig) = await Create();
        using var _ = rig;
        Assert.Equal(["1920 × 1080", "1280 × 960", "1280 × 720"], vm.Resolutions.Select(r => r.Text));
        Assert.Equal("1920 × 1080", vm.SelectedResolution!.Text);
        Assert.Equal(["144 Hz", "120 Hz", "60 Hz"], vm.RefreshRates.Select(r => r.Text).Distinct().Take(3));
        vm.SelectedResolution = vm.Resolutions.First(r => r.Value == new DisplayResolution(1280, 720));
        Assert.Equal(["60 Hz"], vm.RefreshRates.Select(r => r.Text));   // 120 Hz is not assumed at every resolution
        Assert.Equal(4, vm.Orientations.Count);
        Assert.Equal("125 %", vm.ScalingText);
    }

    [Fact]
    public async Task Selecting_another_display_switches_the_pickers_to_that_display()
    {
        var (vm, rig) = await Create();
        using var _ = rig;
        vm.SelectedDisplay = vm.DisplayItems.First(i => i.Identity.GdiDeviceName == DisplayData.OtherGdi);
        Assert.Equal("1920 × 1200", vm.CurrentResolution);
        Assert.Equal("100 %", vm.ScalingText);
        Assert.Equal(["1920 × 1200", "1280 × 800"], vm.Resolutions.Select(r => r.Text));
    }

    [Fact]
    public async Task Apply_resolution_goes_through_the_service_and_waits_for_keep_or_revert()
    {
        var (vm, rig) = await Create();
        using var _ = rig;
        vm.SelectedResolution = vm.Resolutions.First(r => r.Value == new DisplayResolution(1280, 960));
        vm.ApplyResolutionCommand.Execute(null);
        await DisplayRig.Until(() => vm.HasPending);

        Assert.Contains("1280 × 960", vm.PendingNewText);
        Assert.Contains("1920 × 1080", vm.PendingPreviousText);
        Assert.Contains("144 Hz", vm.PendingPreviousText);
        Assert.Contains("3 s", vm.RemainingText);                             // seconds left
        Assert.False(vm.ApplyResolutionCommand.CanExecute(null));          // no second change while one is pending

        vm.KeepCommand.Execute(null);
        await DisplayRig.Until(() => !vm.HasPending && vm.StatusTone == Tone.Good);      // the "pending" status is a warning; wait for the kept result
        Assert.Equal("1280 × 960", vm.CurrentResolution);
    }

    [Fact]
    public async Task Revert_restores_the_display_and_says_so()
    {
        var (vm, rig) = await Create();
        using var _ = rig;
        vm.SelectedResolution = vm.Resolutions.First(r => r.Value == new DisplayResolution(1280, 960));
        vm.ApplyResolutionCommand.Execute(null);
        await DisplayRig.Until(() => vm.HasPending);
        vm.RevertCommand.Execute(null);
        await DisplayRig.Until(() => !vm.HasPending && vm.StatusText.Contains("restored"));
        Assert.Equal("1920 × 1080", vm.CurrentResolution);
    }

    [Fact]
    public async Task Apply_refresh_rate_changes_only_the_rate()
    {
        var (vm, rig) = await Create();
        using var _ = rig;
        vm.SelectedRefreshRate = vm.RefreshRates.First(r => r.Value == RefreshRate.FromHz(120));
        vm.ApplyRefreshRateCommand.Execute(null);
        await DisplayRig.Until(() => vm.HasPending);
        var applied = rig.Write.Calls.Last(c => c.Op == "Temporary").Request;
        Assert.Equal(1920, applied.Mode.Width);
        Assert.Equal(RefreshRate.FromHz(120), applied.Mode.RefreshRate);
        Assert.Equal(DisplayOrientation.Landscape, applied.Orientation);
    }

    [Fact]
    public async Task Apply_orientation_changes_only_the_orientation()
    {
        var (vm, rig) = await Create();
        using var _ = rig;
        vm.SelectedOrientation = vm.Orientations.First(o => o.Value == DisplayOrientation.LandscapeFlipped);
        vm.ApplyOrientationCommand.Execute(null);
        await DisplayRig.Until(() => vm.HasPending);
        var applied = rig.Write.Calls.Last(c => c.Op == "Temporary").Request;
        Assert.Equal(DisplayOrientation.LandscapeFlipped, applied.Orientation);
        Assert.Equal(1920, applied.Mode.Width);
        Assert.Equal(RefreshRate.FromHz(144), applied.Mode.RefreshRate);
    }

    [Fact]
    public async Task Cs2_selection_fills_the_pickers_but_applies_nothing()
    {
        var (vm, rig) = await Create();
        using var _ = rig;
        Assert.Contains("1280 × 960", vm.Cs2Text);
        Assert.Contains("144 Hz", vm.Cs2Text);
        vm.SelectCs2Command.Execute(null);
        Assert.Equal("1280 × 960", vm.SelectedResolution!.Text);
        Assert.Equal(RefreshRate.FromHz(144), vm.SelectedRefreshRate!.Value);
        Assert.Empty(rig.Write.Calls);
        Assert.False(vm.HasPending);
    }

    [Fact]
    public async Task A_rejected_change_shows_a_message_and_nothing_pending()
    {
        var (vm, rig) = await Create();
        using var _ = rig;
        rig.Write.Hook = (op, _) => op == "Test" ? HardwareError.Other("ChangeDisplaySettingsEx", "DISP_CHANGE_BADMODE (-2)") : null;
        vm.SelectedResolution = vm.Resolutions.First(r => r.Value == new DisplayResolution(1280, 960));
        vm.ApplyResolutionCommand.Execute(null);
        await DisplayRig.Until(() => vm.HasStatus);
        Assert.False(vm.HasPending);
        Assert.Equal(Tone.Warning, vm.StatusTone);
        Assert.Contains("BADMODE", vm.StatusText);
    }

    [Fact]
    public async Task The_timeout_outcome_is_shown_without_the_user_doing_anything()
    {
        var (vm, rig) = await Create(TimeSpan.FromSeconds(1));
        using var _ = rig;
        vm.SelectedResolution = vm.Resolutions.First(r => r.Value == new DisplayResolution(1280, 960));
        vm.ApplyResolutionCommand.Execute(null);
        await DisplayRig.Until(() => vm.HasPending);
        await rig.Clock.TickAsync();
        await DisplayRig.Until(() => !vm.HasPending && vm.StatusText.Contains("No confirmation"));
        Assert.Equal("1920 × 1080", vm.CurrentResolution);
    }

    [Fact]
    public async Task A_failed_recovery_is_loud_and_includes_manual_steps_and_the_snapshot_path()
    {
        var (vm, rig) = await Create();
        using var _ = rig;
        vm.SelectedResolution = vm.Resolutions.First(r => r.Value == new DisplayResolution(1280, 960));
        vm.ApplyResolutionCommand.Execute(null);
        await DisplayRig.Until(() => vm.HasPending);
        rig.Write.Hook = (op, _) => op == "Temporary" ? HardwareError.Other("ChangeDisplaySettingsEx", "DISP_CHANGE_FAILED (-1)") : null;
        vm.RevertCommand.Execute(null);
        await DisplayRig.Until(() => vm.RecoveryFailed);
        Assert.Equal(Tone.Bad, vm.StatusTone);
        Assert.Contains("Win+Ctrl+Shift+B", vm.RecoveryText);
        Assert.Contains("memory://", vm.RecoveryText);
    }

    [Fact]
    public async Task An_interrupted_change_is_offered_but_not_restored_by_itself()
    {
        var rig = new DisplayRig();
        using var _ = rig;
        var snap = DisplayConfigurationSnapshot.From(rig.Api.Displays, "before", DateTimeOffset.UtcNow);
        await rig.Store.SetPendingAsync(new PendingChangeMarker(await rig.Store.SaveAsync(snap), "AOC → 1280 × 960", DateTimeOffset.UtcNow));
        var session = new FakeSession { State = TestData.StateFor([TestData.Monitor(gdi: DisplayData.AocGdi)], saved: null) };
        var vm = new DisplayViewModel(rig.Service, session, En(), new OperationLog());
        await DisplayRig.Until(() => vm.HasInterrupted);
        Assert.Contains("1280 × 960", vm.InterruptedText);
        Assert.Empty(rig.Write.Calls);

        vm.RestoreInterruptedCommand.Execute(null);
        await DisplayRig.Until(() => !vm.HasInterrupted);
    }

    [Fact]
    public async Task Portuguese_text_is_used_when_the_language_changes()
    {
        var loc = new LocalizationManager();
        loc.SetLanguage(AppLanguages.PortugueseBrazil);
        try
        {
            using var rig = new DisplayRig();
            var vm = new DisplayViewModel(rig.Service, new FakeSession(), loc, new OperationLog());
            await DisplayRig.Until(() => vm.SelectedDisplay is not null);
            Assert.Equal("Paisagem", vm.CurrentOrientation);
            Assert.Contains("Win+Ctrl+Shift+B", loc.Format("Display.Recovery.Instructions", "x", "y"));
        }
        finally { loc.SetLanguage(AppLanguages.English); }
    }

    [Fact]
    public void Only_the_configuration_services_can_reach_the_write_api()
    {
        var holders = typeof(DisplayViewModel).Assembly.GetTypes()
            .Where(t => t.GetConstructors().Any(c => c.GetParameters().Any(p => p.ParameterType == typeof(IDisplayWriteApi))))
            .ToList();
        Assert.Empty(holders);                         // no view model or app service takes the write API
        Assert.DoesNotContain(typeof(DisplayViewModel).GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic),
            f => f.FieldType == typeof(IDisplayWriteApi));
    }
}

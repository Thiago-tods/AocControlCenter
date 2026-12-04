using AocControlCenter.Core.Monitors;
using System.IO;
using AocControlCenter.App.Localization;
using AocControlCenter.App.Services;
using AocControlCenter.App.Services.Profiles;
using AocControlCenter.App.ViewModels;
using AocControlCenter.Core.Profiles;
using AocControlCenter.Core.Settings;

namespace AocControlCenter.App.Tests;

public class ProfilesViewModelTests
{
    private sealed class Harness : IDisposable
    {
        public ProfileRig Rig { get; } = new();
        public MemorySettings Settings { get; } = new();
        public FakeFilePicker Files { get; } = new();
        public AutomationEngine Engine { get; }
        public ProfilesViewModel Vm { get; private set; } = null!;

        public Harness() => Engine = Rig.Engine(Rig.Service);

        public static async Task<Harness> CreateAsync(string language = "en")
        {
            var h = new Harness();
            var loc = new LocalizationManager();
            loc.SetLanguage(language);
            h.Vm = new ProfilesViewModel(h.Rig.Catalog, h.Rig.State, h.Engine, h.Rig.Service, h.Rig.History, new SettingsProfileGate(h.Settings), h.Settings,
                h.Rig.Session, h.Files, loc, new OperationLog());
            await DisplayRig.Until(() => h.Vm.Cards.Count == 4 && h.Vm.Rules.Count == 2);
            return h;
        }

        public ProfileCardViewModel Card(string name) => Vm.Cards.Single(c => c.Name == name);

        public void Dispose() { Engine.Dispose(); Rig.Dispose(); }
    }

    [Fact]
    public async Task Opening_the_page_loads_profiles_and_rules_and_changes_nothing()
    {
        using var h = await Harness.CreateAsync();
        Assert.Equal(["Gaming", "Work", "Night", "Custom"], h.Vm.Cards.Select(c => c.Name));
        Assert.All(h.Vm.Rules, r => Assert.False(r.Enabled));
        Assert.Equal("None", h.Vm.ActiveText);
        Assert.False(h.Vm.AllowDisplayChanges);
        Assert.Empty(h.Rig.Session.Writes);
        Assert.Empty(h.Rig.Display.Write.Calls);
        Assert.False(h.Engine.IsLoopRunning);
    }

    [Fact]
    public async Task Applying_a_monitor_only_profile_needs_no_display_confirmation_and_marks_it_active()
    {
        using var h = await Harness.CreateAsync();
        await h.Card("Night").ApplyCommand.ExecuteAsync();

        Assert.False(h.Vm.HasPending);
        Assert.Equal([(WritableFeature.Brightness, 25u)], h.Rig.Session.Writes);
        await DisplayRig.Until(() => h.Card("Night").IsActive);
        Assert.Equal("Night", h.Vm.ActiveText);
        Assert.Contains("applied", h.Vm.StatusText);
        await DisplayRig.Until(() => h.Vm.History.Count == 1);
        Assert.True(h.Vm.HasOverride);                       // a manual apply pauses automation
    }

    [Fact]
    public async Task A_profile_that_changes_the_display_asks_first_and_cancel_does_nothing()
    {
        using var h = await Harness.CreateAsync();
        await h.Card("Gaming").ApplyCommand.ExecuteAsync();

        Assert.True(h.Vm.HasPending);
        Assert.Equal(PendingKind.ApplyDisplay, h.Vm.PendingKindValue);
        Assert.Contains("Gaming", h.Vm.PendingTitle);
        Assert.Contains("1280 × 960", h.Vm.PendingBody);
        Assert.Contains("turned off", h.Vm.PendingBody);     // the gate is off, so the dialog says only monitor settings apply
        Assert.Empty(h.Rig.Session.Writes);

        h.Vm.CancelPendingCommand.Execute(null);
        Assert.False(h.Vm.HasPending);
        Assert.Empty(h.Rig.Session.Writes);
        Assert.Empty(h.Rig.Display.Write.Calls);
        Assert.Empty(h.Rig.History.Entries);
    }

    [Fact]
    public async Task Confirming_with_the_gate_off_applies_the_monitor_part_and_reports_it_partial()
    {
        using var h = await Harness.CreateAsync();
        var p = await h.Rig.Catalog.CreateAsync("Mixed");
        await h.Rig.Catalog.UpdateAsync(p with
        {
            Monitor = new ProfileMonitorSettings { Brightness = 30 },
            Display = new ProfileDisplaySettings { Width = 1920, Height = 1080, RefreshRate = AocControlCenter.Core.Display.RefreshRate.FromHz(120) },
        });
        await DisplayRig.Until(() => h.Vm.Cards.Count == 5);

        await h.Card("Mixed").ApplyCommand.ExecuteAsync();
        Assert.True(h.Vm.HasPending);
        await h.Vm.ConfirmCommand.ExecuteAsync();

        Assert.Equal([(WritableFeature.Brightness, 30u)], h.Rig.Session.Writes);
        Assert.Empty(h.Rig.Display.Write.Calls);
        await DisplayRig.Until(() => h.Card("Mixed").IsPartial);
        Assert.Contains("partially", h.Vm.ActiveText);
    }

    [Fact]
    public async Task The_display_switch_is_off_by_default_and_saves_when_turned_on()
    {
        using var h = await Harness.CreateAsync();
        Assert.False(h.Settings.Current.AllowProfileDisplayChanges);
        h.Vm.AllowDisplayChanges = true;
        await DisplayRig.Until(() => h.Settings.Current.AllowProfileDisplayChanges);
        Assert.True(h.Vm.AllowDisplayChanges);
    }

    [Fact]
    public async Task Delete_and_restore_defaults_ask_first()
    {
        using var h = await Harness.CreateAsync();
        var custom = h.Card("Custom");
        custom.DeleteCommand.Execute(null);
        Assert.Equal(PendingKind.Delete, h.Vm.PendingKindValue);
        Assert.Equal(4, h.Rig.Catalog.Profiles.Count);
        await h.Vm.ConfirmCommand.ExecuteAsync();
        Assert.Equal(3, h.Rig.Catalog.Profiles.Count);

        h.Vm.RestoreDefaultsCommand.Execute(null);
        Assert.Equal(PendingKind.RestoreDefaults, h.Vm.PendingKindValue);
        h.Vm.CancelPendingCommand.Execute(null);
        Assert.Equal(3, h.Rig.Catalog.Profiles.Count);
        h.Vm.RestoreDefaultsCommand.Execute(null);
        await h.Vm.ConfirmCommand.ExecuteAsync();
        Assert.Equal(4, h.Rig.Catalog.Profiles.Count);
    }

    [Fact]
    public async Task Duplicate_creates_a_copy_card()
    {
        using var h = await Harness.CreateAsync();
        await h.Card("Night").DuplicateCommand.ExecuteAsync();
        await DisplayRig.Until(() => h.Vm.Cards.Any(c => c.Name == "Night (copy)"));
    }

    [Fact]
    public async Task The_editor_creates_a_profile_leaving_unchecked_settings_unchanged()
    {
        using var h = await Harness.CreateAsync();
        h.Vm.CreateCommand.Execute(null);
        var e = h.Vm.Editor!;
        Assert.True(h.Vm.IsEditing);
        Assert.False(e.ChangeBrightness);
        e.Name = "Movie";
        e.ChangeBrightness = true;
        e.Brightness = 40;
        e.ChangeOrientation = true;
        await h.Vm.SaveEditorCommand.ExecuteAsync();

        await DisplayRig.Until(() => !h.Vm.IsEditing);
        var saved = h.Rig.Catalog.Profiles.Single(p => p.Name == "Movie");
        Assert.Equal(40, saved.Monitor.Brightness);
        Assert.Null(saved.Monitor.Contrast);
        Assert.False(saved.Display.HasResolution);
        Assert.Equal(DisplayOrientation.Landscape, saved.Display.Orientation);
        Assert.Equal(ProfileKind.Custom, saved.Kind);
    }

    [Fact]
    public async Task The_editor_reports_bad_input_and_does_not_save()
    {
        using var h = await Harness.CreateAsync();
        h.Vm.CreateCommand.Execute(null);
        var e = h.Vm.Editor!;
        e.ChangeResolution = true;
        e.ResolutionText = "wide";
        await h.Vm.SaveEditorCommand.ExecuteAsync();
        Assert.True(e.HasError);
        Assert.True(h.Vm.IsEditing);
        Assert.Equal(4, h.Rig.Catalog.Profiles.Count);

        e.ChangeResolution = false;
        e.ChangeRefreshRate = true;
        e.RefreshRateText = "fast";
        await h.Vm.SaveEditorCommand.ExecuteAsync();
        Assert.True(e.HasError);

        e.ChangeRefreshRate = false;
        e.Name = "Gaming";                                    // already used
        await h.Vm.SaveEditorCommand.ExecuteAsync();
        await DisplayRig.Until(() => e.HasError && e.Error.Contains("no other profile"));
        Assert.Equal(4, h.Rig.Catalog.Profiles.Count);
    }

    [Fact]
    public async Task Editing_a_built_in_profile_saves_changes_and_gains_show_only_when_supported()
    {
        using var h = await Harness.CreateAsync();
        h.Card("Night").EditCommand.Execute(null);
        var e = h.Vm.Editor!;
        Assert.True(e.ChangeBrightness);
        Assert.Equal(25, e.Brightness);
        Assert.True(e.RedSupported && e.GreenSupported && e.BlueSupported);
        e.Brightness = 35;
        await h.Vm.SaveEditorCommand.ExecuteAsync();
        await DisplayRig.Until(() => h.Rig.Catalog.Get(DefaultProfiles.NightId)!.Monitor.Brightness == 35);

        h.Rig.Session.State = TestData.Connected(extra: null);
        var limited = TestData.StateFor([TestData.Monitor(gdi: DisplayData.AocGdi, features: TestData.StandardFeatures().Where(f => f.Code is 0x10 or 0x12).ToList())], saved: null);
        h.Rig.Session.State = limited;
        h.Vm.CancelEditorCommand.Execute(null);
        h.Card("Night").EditCommand.Execute(null);
        Assert.False(h.Vm.Editor!.RedSupported);
        Assert.True(h.Vm.Editor.BrightnessSupported);
    }

    [Fact]
    public async Task Rules_can_be_created_enabled_and_validated()
    {
        using var h = await Harness.CreateAsync();
        h.Vm.NewRuleCommand.Execute(null);
        var r = h.Vm.RuleEditor!;
        r.Trigger = r.Triggers.Single(t => t.Value == AutomationTrigger.TimeOfDay);
        r.Time = "25:99";
        await h.Vm.SaveRuleCommand.ExecuteAsync();
        Assert.True(r.HasError);
        Assert.True(h.Vm.IsEditingRule);

        r.Time = "07:30";
        await h.Vm.SaveRuleCommand.ExecuteAsync();
        await DisplayRig.Until(() => h.Vm.Rules.Count == 3 && !h.Vm.IsEditingRule);
        var row = h.Vm.Rules.Last();
        Assert.False(row.Enabled);                            // new rules start disabled
        Assert.Contains("07:30", row.Summary);

        row.Enabled = true;
        await DisplayRig.Until(() => h.Engine.Rules.Last().Enabled && h.Engine.IsLoopRunning);

        h.Vm.NewRuleCommand.Execute(null);
        var app = h.Vm.RuleEditor!;
        app.Trigger = app.Triggers.Single(t => t.Value == AutomationTrigger.ApplicationRunning);
        app.Executable = @"C:\Games\cs2.exe";
        Assert.Null(app.Build(new LocalizationManager()));
        Assert.True(app.HasError);
        app.Executable = "cs2.exe";
        var built = app.Build(new LocalizationManager())!;
        Assert.Equal("cs2.exe", built.ExecutableName);
        Assert.False(built.Enabled);
    }

    [Fact]
    public async Task Export_and_import_go_through_the_file_picker()
    {
        using var h = await Harness.CreateAsync();
        var path = Path.Combine(Path.GetTempPath(), $"aoc-profile-{Guid.NewGuid():N}.json");
        try
        {
            h.Files.SavePath = path;
            h.Card("Gaming").ExportCommand.Execute(null);
            Assert.True(File.Exists(path));
            Assert.Contains("Gaming", await File.ReadAllTextAsync(path));

            h.Files.OpenPath = path;
            await h.Vm.ImportCommand.ExecuteAsync();
            await DisplayRig.Until(() => h.Vm.Cards.Any(c => c.Name == "Gaming (2)"));

            await File.WriteAllTextAsync(path, "not json");
            await h.Vm.ImportCommand.ExecuteAsync();
            await DisplayRig.Until(() => h.Vm.HasErrors);
            Assert.Equal(5, h.Vm.Cards.Count);

            h.Files.OpenPath = null;                          // cancelled dialog: nothing happens
            await h.Vm.ImportCommand.ExecuteAsync();
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public async Task A_failed_apply_shows_the_error_state_and_restore_last_is_offered_after_a_success()
    {
        using var h = await Harness.CreateAsync();
        h.Rig.Session.Responder = (f, v) => TestData.Result(f, v, FeatureWriteStatus.WriteFailed);
        await h.Card("Night").ApplyCommand.ExecuteAsync();
        await DisplayRig.Until(() => h.Vm.StatusTone == Tone.Bad);
        Assert.Contains("Night", h.Vm.StatusText);

        h.Rig.Session.Responder = null;
        h.Rig.Session.Writes.Clear();
        await h.Card("Night").ApplyCommand.ExecuteAsync();
        await DisplayRig.Until(() => h.Vm.RestoreLastAvailable);
        await h.Vm.RestoreLastCommand.ExecuteAsync();
        Assert.Equal([(WritableFeature.Brightness, 25u), (WritableFeature.Brightness, 90u)], h.Rig.Session.Writes);
        await DisplayRig.Until(() => h.Vm.ActiveText == "None");
    }

    [Fact]
    public async Task The_page_works_in_portuguese()
    {
        using var h = await Harness.CreateAsync("pt-BR");
        Assert.Equal("Nenhum", h.Vm.ActiveText);
        Assert.Equal("Perfis", h.Vm.Title);
        h.Card("Jogos").EditCommand.Execute(null);
        Assert.Contains("Paisagem", h.Vm.Editor!.Orientations.Select(o => o.Text));
        await h.Card("Jogos").ApplyCommand.ExecuteAsync();
        Assert.Contains("Aplicar", h.Vm.PendingTitle);
    }
}

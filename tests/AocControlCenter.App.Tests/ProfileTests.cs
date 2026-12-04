using AocControlCenter.App.Services.Profiles;
using AocControlCenter.Core.Monitors;
using System.IO;
using AocControlCenter.Core.Display;
using AocControlCenter.Core.Profiles;
using AocControlCenter.Core.Settings;

namespace AocControlCenter.App.Tests;

public class ProfileCatalogTests
{
    private static async Task<(ProfileCatalog Catalog, InMemoryProfileStore Store)> NewAsync()
    {
        var store = new InMemoryProfileStore();
        var catalog = new ProfileCatalog(store, new ProfileValidator());
        await catalog.LoadAsync();
        return (catalog, store);
    }

    [Fact]
    public async Task First_run_seeds_the_four_built_in_profiles_and_saves_them()
    {
        var (c, store) = await NewAsync();
        Assert.Equal(["Gaming", "Work", "Night", "Custom"], c.Profiles.Select(p => p.Name));
        Assert.Equal(4, store.Document!.Profiles.Count);

        var gaming = c.Get(DefaultProfiles.GamingId)!;
        Assert.Equal(1280, gaming.Display.Width);
        Assert.Equal(960, gaming.Display.Height);
        Assert.Equal(RefreshRate.FromHz(120), gaming.Display.RefreshRate);
        Assert.Equal(DisplayOrientation.Landscape, gaming.Display.Orientation);
        Assert.Equal("cs2.exe", gaming.ExecutableName);

        var work = c.Get(DefaultProfiles.WorkId)!;
        Assert.Equal((1920, 1080), (work.Display.Width, work.Display.Height));
        Assert.Equal(RefreshRate.FromHz(120), work.Display.RefreshRate);

        var night = c.Get(DefaultProfiles.NightId)!;
        Assert.False(night.Display.Any);                 // display mode preserved
        Assert.Equal(25, night.Monitor.Brightness);
        Assert.Null(night.Monitor.Contrast);

        Assert.False(c.Get(DefaultProfiles.CustomId)!.ChangesDisplay || c.Get(DefaultProfiles.CustomId)!.ChangesMonitor);
    }

    [Fact]
    public async Task Profiles_cannot_hold_input_source_or_color_preset_settings()
    {
        var names = typeof(ProfileMonitorSettings).GetProperties().Select(p => p.Name).ToList();
        Assert.DoesNotContain(names, n => n.Contains("Input", StringComparison.OrdinalIgnoreCase) || n.Contains("Preset", StringComparison.OrdinalIgnoreCase));
        var (c, _) = await NewAsync();
        Assert.All(c.Profiles, p => Assert.All(p.Monitor.Requested(), r => Assert.True(r.Feature is not (WritableFeature.InputSource or WritableFeature.ColorPreset))));
    }

    [Fact]
    public async Task Create_edit_rename_duplicate_and_delete_are_saved()
    {
        var (c, store) = await NewAsync();
        var created = await c.CreateAsync("Movies", "Dim");
        Assert.Equal(ProfileKind.Custom, created.Kind);
        Assert.Contains(store.Document!.Profiles, p => p.Name == "Movies");

        var edited = await c.UpdateAsync(created with { Monitor = new ProfileMonitorSettings { Brightness = 40 } });
        Assert.Equal(40, c.Get(created.Id)!.Monitor.Brightness);
        Assert.True(edited.ModifiedUtc >= created.ModifiedUtc);

        await c.RenameAsync(created.Id, "Cinema");
        Assert.Equal("Cinema", c.Get(created.Id)!.Name);

        var copy = await c.DuplicateAsync(created.Id);
        Assert.Equal("Cinema (copy)", copy.Name);
        Assert.NotEqual(created.Id, copy.Id);
        Assert.Equal(40, copy.Monitor.Brightness);
        Assert.Equal("Cinema (copy 2)", (await c.DuplicateAsync(created.Id)).Name);

        Assert.True(await c.DeleteAsync(copy.Id));
        Assert.False(await c.DeleteAsync(copy.Id));
        Assert.DoesNotContain(store.Document.Profiles, p => p.Id == copy.Id);
    }

    [Fact]
    public async Task Names_must_be_unique_and_values_in_range()
    {
        var (c, _) = await NewAsync();
        await Assert.ThrowsAsync<InvalidDataException>(() => c.CreateAsync("gaming"));
        await Assert.ThrowsAsync<InvalidDataException>(() => c.CreateAsync("  "));
        var p = c.Get(DefaultProfiles.NightId)!;
        await Assert.ThrowsAsync<InvalidDataException>(() => c.UpdateAsync(p with { Monitor = new ProfileMonitorSettings { Brightness = 150 } }));
        await Assert.ThrowsAsync<InvalidDataException>(() => c.UpdateAsync(p with { Display = new ProfileDisplaySettings { Width = 1280 } }));
        await Assert.ThrowsAsync<InvalidDataException>(() => c.UpdateAsync(p with { ExecutableName = @"C:\Games\cs2.exe" }));
        Assert.Equal(25, c.Get(DefaultProfiles.NightId)!.Monitor.Brightness);
    }

    [Fact]
    public async Task Profiles_persist_across_a_restart_and_a_failed_save_changes_nothing()
    {
        var (c, store) = await NewAsync();
        var created = await c.CreateAsync("Persisted");
        var reloaded = new ProfileCatalog(store, new ProfileValidator());
        await reloaded.LoadAsync();
        Assert.Equal(c.Profiles.Select(p => p.Name), reloaded.Profiles.Select(p => p.Name));
        Assert.NotNull(reloaded.Get(created.Id));

        store.FailSave = true;
        await Assert.ThrowsAsync<IOException>(() => c.DeleteAsync(created.Id));
        Assert.NotNull(c.Get(created.Id));                 // memory only changes if the disk did
    }

    [Fact]
    public async Task Export_and_import_round_trip_as_new_profiles_with_unique_names()
    {
        var (c, _) = await NewAsync();
        var json = c.Export(DefaultProfiles.GamingId);
        Assert.Contains("\"schemaVersion\": 1", json);

        var added = await c.ImportAsync(json);
        var imported = Assert.Single(added);
        Assert.Equal("Gaming (2)", imported.Name);
        Assert.NotEqual(DefaultProfiles.GamingId, imported.Id);
        Assert.Equal(RefreshRate.FromHz(120), imported.Display.RefreshRate);
        Assert.Equal(1280, imported.Display.Width);
        Assert.Equal(5, c.Profiles.Count);

        var all = c.ExportAll();
        Assert.Equal(5, ProfileJson.Deserialize(all).Profiles.Count);
    }

    [Fact]
    public async Task Import_is_all_or_nothing_and_rejects_damaged_or_newer_files()
    {
        var (c, store) = await NewAsync();
        var bad = ProfileJson.Serialize(new ProfileDocument
        {
            Profiles =
            [
                new Profile { Id = Guid.NewGuid(), Name = "Fine" },
                new Profile { Id = Guid.NewGuid(), Name = "Broken", Monitor = new ProfileMonitorSettings { Contrast = 500 } },
            ],
        });
        var saves = store.Saves;
        await Assert.ThrowsAsync<InvalidDataException>(() => c.ImportAsync(bad));
        Assert.Equal(4, c.Profiles.Count);
        Assert.Equal(saves, store.Saves);

        await Assert.ThrowsAsync<InvalidDataException>(() => c.ImportAsync("{ not json"));
        await Assert.ThrowsAsync<InvalidDataException>(() => c.ImportAsync("{\"schemaVersion\": 99, \"profiles\": []}"));
        await Assert.ThrowsAsync<InvalidDataException>(() => c.ImportAsync("{\"schemaVersion\": 1, \"profiles\": []}"));
    }

    [Fact]
    public void Version_0_files_are_migrated_to_the_current_schema()
    {
        var id = Guid.NewGuid();
        var v0 = $$"""
            { "profiles": [ { "id": "{{id}}", "name": "Old", "resolution": "1280x960", "refreshHz": 120, "orientation": "Landscape", "brightness": 40, "contrast": 55 } ] }
            """;
        var doc = ProfileJson.Deserialize(v0);
        Assert.Equal(ProfileDocument.CurrentVersion, doc.SchemaVersion);
        var p = Assert.Single(doc.Profiles);
        Assert.Equal((1280, 960), (p.Display.Width, p.Display.Height));
        Assert.Equal(RefreshRate.FromHz(120), p.Display.RefreshRate);
        Assert.Equal(DisplayOrientation.Landscape, p.Display.Orientation);
        Assert.Equal((40, 55), (p.Monitor.Brightness, p.Monitor.Contrast));
        Assert.Contains("\"schemaVersion\": 1", ProfileJson.Serialize(doc));
    }

    [Fact]
    public async Task An_unreadable_profile_file_is_reported_and_defaults_are_restored_without_losing_the_file()
    {
        var store = new InMemoryProfileStore { CorruptMessage = "The profile file is not valid JSON." };
        var c = new ProfileCatalog(store, new ProfileValidator());
        await c.LoadAsync();
        Assert.Contains("not valid JSON", c.LoadError);
        Assert.Equal(4, c.Profiles.Count);
    }

    [Fact]
    public async Task Restore_defaults_resets_the_built_in_profiles_and_keeps_the_others()
    {
        var (c, _) = await NewAsync();
        await c.UpdateAsync(c.Get(DefaultProfiles.NightId)! with { Monitor = new ProfileMonitorSettings { Brightness = 70 } });
        var mine = await c.CreateAsync("Mine");
        await c.DeleteAsync(DefaultProfiles.WorkId);
        await c.RestoreDefaultsAsync();
        Assert.Equal(25, c.Get(DefaultProfiles.NightId)!.Monitor.Brightness);
        Assert.NotNull(c.Get(DefaultProfiles.WorkId));
        Assert.NotNull(c.Get(mine.Id));
    }
}

public class ProfileValidatorTests
{
    [Fact]
    public async Task Unsupported_and_unverified_settings_are_flagged_from_what_the_monitor_reports()
    {
        using var rig = await new ProfileRig().InitAsync();
        var validator = rig.Validator;
        var ctx = ProfileContexts.Build(rig.Session.State, [], displayChangesAllowed: false);

        var p = new Profile { Id = Guid.NewGuid(), Name = "x", Monitor = new ProfileMonitorSettings { Brightness = 30, GreenGain = 40 } };
        var result = validator.Validate(p, ctx);
        Assert.True(result.IsValid);
        Assert.Contains(result.Issues, i => i.Code == ProfileIssueCode.FeatureUnverified && i.Setting == ProfileSetting.GreenGain && !i.IsError);
        Assert.DoesNotContain(result.Issues, i => i.Setting == ProfileSetting.Brightness);

        var unsupported = ProfileContexts.Build(TestData.Connected(brightnessSupported: false), [], false);
        Assert.Contains(validator.Validate(p, unsupported).Errors, i => i.Code == ProfileIssueCode.FeatureUnsupported && i.Setting == ProfileSetting.Brightness);

        var none = ProfileContexts.Build(TestData.Disconnected(), [], false);
        Assert.Contains(validator.Validate(p, none).Errors, i => i.Code == ProfileIssueCode.MonitorUnavailable);
    }

    [Fact]
    public async Task Display_modes_must_be_listed_by_windows_and_the_gate_only_warns()
    {
        using var rig = await new ProfileRig().InitAsync();
        var display = rig.Display.Aoc;
        var ctx = ProfileContexts.Build(rig.Session.State, [display], displayChangesAllowed: true);
        Assert.NotNull(ctx.Display);

        Assert.True(rig.Validator.Validate(rig.Catalog.Get(DefaultProfiles.GamingId)!, ctx).IsValid);

        var odd = new Profile { Id = Guid.NewGuid(), Name = "odd", Display = new ProfileDisplaySettings { Width = 1280, Height = 960, RefreshRate = RefreshRate.FromHz(75) } };
        Assert.Contains(rig.Validator.Validate(odd, ctx).Errors, i => i.Code == ProfileIssueCode.ModeUnsupported);

        var gated = ProfileContexts.Build(rig.Session.State, [], displayChangesAllowed: false);
        var r = rig.Validator.Validate(rig.Catalog.Get(DefaultProfiles.GamingId)!, gated);
        Assert.True(r.IsValid);
        Assert.Contains(r.Issues, i => i.Code == ProfileIssueCode.DisplayChangesDisabled && !i.IsError);
    }
}

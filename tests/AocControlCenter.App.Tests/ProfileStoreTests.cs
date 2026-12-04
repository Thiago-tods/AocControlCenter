using System.IO;
using AocControlCenter.Core.Display;
using AocControlCenter.Core.Profiles;
using AocControlCenter.Core.Settings;
using AocControlCenter.Infrastructure.Settings;

namespace AocControlCenter.App.Tests;

/// <summary>The real JSON stores, in a temp folder. They write files, never to a monitor or display.</summary>
public sealed class ProfileStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "aoc-profile-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    [Fact]
    public async Task Profiles_and_state_round_trip_atomically_with_a_version_and_no_temp_files_left()
    {
        var store = new JsonProfileStore(_dir);
        Assert.Null(await store.LoadAsync());
        Assert.Equal(new ProfileState(), await store.LoadStateAsync());

        var doc = new ProfileDocument { Profiles = DefaultProfiles.Create(DateTimeOffset.UtcNow) };
        await store.SaveAsync(doc);
        var back = (await store.LoadAsync())!;
        Assert.Equal(["Gaming", "Work", "Night", "Custom"], back.Profiles.Select(p => p.Name));
        Assert.Equal(RefreshRate.FromHz(120), back.Profiles[0].Display.RefreshRate);
        Assert.Equal(25, back.Profiles[2].Monitor.Brightness);
        Assert.Contains("\"schemaVersion\": 1", await File.ReadAllTextAsync(Path.Combine(_dir, "profiles.json")));

        var state = new ProfileState { ActiveProfileId = DefaultProfiles.NightId, ActiveIsPartial = true, LastSnapshotLocation = "x" };
        await store.SaveStateAsync(state);
        Assert.Equal(state, await store.LoadStateAsync());
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Fact]
    public async Task An_unreadable_profile_file_is_set_aside_not_deleted_and_not_overwritten()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "profiles.json");
        await File.WriteAllTextAsync(path, "{ broken");
        var store = new JsonProfileStore(_dir);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync());
        Assert.False(File.Exists(path));
        var aside = Assert.Single(Directory.GetFiles(_dir, "profiles.unreadable-*.json"));
        Assert.Equal("{ broken", await File.ReadAllTextAsync(aside));

        var catalog = new ProfileCatalog(store, new ProfileValidator());
        await catalog.LoadAsync();                              // seeds defaults; the damaged copy stays
        Assert.Equal(4, catalog.Profiles.Count);
        Assert.True(File.Exists(aside));
    }

    [Fact]
    public async Task A_newer_profile_file_is_refused_and_kept()
    {
        Directory.CreateDirectory(_dir);
        await File.WriteAllTextAsync(Path.Combine(_dir, "profiles.json"), "{ \"schemaVersion\": 7, \"profiles\": [] }");
        await Assert.ThrowsAsync<InvalidDataException>(() => new JsonProfileStore(_dir).LoadAsync());
        Assert.Single(Directory.GetFiles(_dir, "profiles.unreadable-*.json"));
    }

    [Fact]
    public async Task Snapshots_keep_the_monitor_values_and_the_whole_display_configuration_and_are_never_overwritten()
    {
        var store = new JsonProfileSnapshotStore(Path.Combine(_dir, "snaps"));
        var aoc = DisplayData.Aoc();
        var snap = new ProfileRecoverySnapshot
        {
            TakenAtUtc = new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.Zero), ProfileId = DefaultProfiles.GamingId, ProfileName = "Gaming", MonitorKey = "k",
            MonitorValues = [new MonitorValueEntry(WritableFeature.Brightness, 90)],
            Display = DisplayConfigurationSnapshot.From([aoc, DisplayData.Other()], "before Gaming", DateTimeOffset.UtcNow), TargetDisplay = aoc.Identity,
        };
        var location = await store.SaveAsync(snap);
        var back = await store.LoadAsync(location);
        Assert.Equal(snap.MonitorValues, back.MonitorValues);
        Assert.Equal(2, back.Display!.Displays.Count);
        var entry = back.Display.Find(aoc.Identity)!;
        Assert.Equal(aoc.Current.Resolution, entry.Mode.Resolution);
        Assert.Equal(aoc.Current.RefreshRate, entry.Mode.RefreshRate);

        // The same snapshot content gets its own file; nothing already saved is replaced.
        var second = await store.SaveAsync(snap with { Id = Guid.NewGuid() });
        Assert.NotEqual(location, second);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(_dir, "snaps"), "*.json").Length);
    }

    [Fact]
    public async Task History_is_newest_first_capped_and_clearable()
    {
        var store = new JsonProfileHistoryStore(_dir);
        for (var i = 0; i < 230; i++)
            await store.AppendAsync(new ProfileHistoryEntry { TimestampUtc = DateTimeOffset.UtcNow.AddSeconds(i), ProfileName = $"p{i}", Status = ProfileExecutionStatus.Applied });
        var list = await store.ListAsync(500);
        Assert.Equal(200, list.Count);
        Assert.Equal("p229", list[0].ProfileName);
        await store.ClearAsync();
        Assert.Empty(await store.ListAsync());
    }

    [Fact]
    public async Task Automation_rules_round_trip()
    {
        var store = new JsonAutomationStore(_dir);
        Assert.Null(await store.LoadAsync());
        var rule = new AutomationRule { Name = "n", Enabled = true, Trigger = AutomationTrigger.TimeOfDay, Time = new TimeOnly(22, 30), Days = [DayOfWeek.Friday], ProfileId = DefaultProfiles.NightId };
        await store.SaveAsync(new AutomationDocument { Rules = [rule] });
        var back = (await store.LoadAsync())!.Rules.Single();
        Assert.Equal(rule.Time, back.Time);
        Assert.Equal([DayOfWeek.Friday], back.Days);
        Assert.True(back.Enabled);
    }
}

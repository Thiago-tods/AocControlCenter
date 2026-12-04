using System.IO;
using System.Runtime.CompilerServices;
using AocControlCenter.App.Services;
using AocControlCenter.App.Services.Profiles;
using AocControlCenter.Core.Profiles;
using AocControlCenter.Infrastructure.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace AocControlCenter.App.Tests;

/// <summary>
/// Runs before any test. Every store created without an explicit path resolves below a temporary folder, so even a test that
/// forgets to inject a fake can never read or write the real profiles, snapshots or settings of the person running the tests.
/// </summary>
internal static class TestDataFolder
{
    public static string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "aoc-test-data-" + Guid.NewGuid().ToString("N"));
    public static string RealRoot { get; } = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AocControlCenter");

    /// <summary>Last write time of the real data folder when the test run began (null when it does not exist).</summary>
    public static DateTime? RealFolderStamp { get; private set; }

    [ModuleInitializer]
    internal static void Initialize()
    {
        RealFolderStamp = Stamp(RealRoot);
        Environment.SetEnvironmentVariable(AppDataLocation.OverrideVariable, Path);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { if (Directory.Exists(Path)) Directory.Delete(Path, true); } catch (IOException) { }
        };
    }

    public static DateTime? Stamp(string folder) =>
        Directory.Exists(folder)
            ? Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories).Select(f => File.GetLastWriteTimeUtc(f)).DefaultIfEmpty(Directory.GetLastWriteTimeUtc(folder)).Max()
            : null;
}

public class TestIsolationTests
{
    private static string SolutionRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(System.IO.Path.Combine(dir.FullName, "AocControlCenter.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Solution root not found.");
    }

    [Fact]
    public void Production_code_never_sets_SuppressStartup()
    {
        var src = System.IO.Path.Combine(SolutionRoot(), "src");
        var offenders = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{System.IO.Path.DirectorySeparatorChar}obj{System.IO.Path.DirectorySeparatorChar}"))
            .SelectMany(f => File.ReadAllLines(f).Select((line, i) => (f, line, n: i + 1)))
            .Where(x => x.line.Contains("SuppressStartup") && !x.line.Contains("public static bool SuppressStartup") && !x.line.Contains("if (SuppressStartup)"))
            .Select(x => $"{x.f}:{x.n}")
            .ToList();
        Assert.Empty(offenders);                                 // only the declaration and the single guard exist
    }

    [Fact]
    public void The_data_folder_is_redirected_for_the_whole_test_run()
    {
        Assert.Equal(TestDataFolder.Path, AppDataLocation.Root);
        Assert.StartsWith(System.IO.Path.GetTempPath(), AppDataLocation.Root, StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(TestDataFolder.RealRoot, AppDataLocation.Root);
    }

    [Fact]
    public async Task Real_json_stores_created_without_a_path_write_only_below_the_redirected_folder()
    {
        var store = new JsonProfileStore();
        await store.SaveStateAsync(new ProfileState { ActiveProfileId = DefaultProfiles.GamingId });
        Assert.True(File.Exists(System.IO.Path.Combine(TestDataFolder.Path, "profiles", "profile-state.json")));
        Assert.Equal(TestDataFolder.RealFolderStamp, TestDataFolder.Stamp(TestDataFolder.RealRoot));
    }

    [Fact]
    public void The_real_profile_folders_were_not_touched_by_the_test_run()
    {
        Assert.Equal(TestDataFolder.RealFolderStamp, TestDataFolder.Stamp(TestDataFolder.RealRoot));
    }

    [Fact]
    public async Task A_provider_built_with_fake_profiles_contains_no_real_store_or_platform_hook_and_never_starts_automation()
    {
        var services = new ServiceCollection().AddAocControlCenter();
        services.UseFakeDisplays();
        services.UseFakeProfiles();
        using var provider = services.BuildServiceProvider();

        Assert.IsType<InMemoryProfileStore>(provider.GetRequiredService<IProfileStore>());
        Assert.IsType<InMemoryProfileHistory>(provider.GetRequiredService<IProfileHistoryStore>());
        Assert.IsType<InMemoryProfileSnapshots>(provider.GetRequiredService<IProfileSnapshotStore>());
        Assert.IsType<InMemoryAutomationStore>(provider.GetRequiredService<IAutomationStore>());
        Assert.IsType<ManualAutomationClock>(provider.GetRequiredService<IAutomationClock>());
        Assert.IsType<FakeRunningApps>(provider.GetRequiredService<IRunningApplications>());
        Assert.IsType<FakeSessionEvents>(provider.GetRequiredService<ISessionEvents>());

        // Nothing starts the engine except the real App.OnStartup, which the test host suppresses.
        var engine = provider.GetRequiredService<AutomationEngine>();
        Assert.False(engine.IsLoopRunning);
        await Task.CompletedTask;
    }
}

using System.IO;
using AocControlCenter.App.Services;
using AocControlCenter.App.ViewModels;
using AocControlCenter.Core.Diagnostics;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Preferences;
using AocControlCenter.Core.Results;
using AocControlCenter.Core.Settings;
using AocControlCenter.Hardware;
using AocControlCenter.Infrastructure.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace AocControlCenter.App.Tests;

/// <summary>A monitor in memory: answers reads, applies writes, records them. No hardware involved.</summary>
internal sealed class ScriptedMonitor : IMonitorNativeApi, IMonitorWriteNativeApi
{
    public Dictionary<byte, uint> Values { get; } = new() { [0x10] = 90, [0x12] = 50, [0x16] = 54, [0x18] = 46, [0x1A] = 43, [0x14] = 0x0B, [0x60] = 0x11 };
    public List<(byte Code, uint Value)> Writes { get; } = [];
    public int Reads { get; private set; }
    public bool Present { get; set; } = true;
    public string? UnavailableReason => null;
    public const string Caps = "(prot(monitor)type(LCD)model(22B30HM23)vcp(10 12 14(01 05 0B) 16 18 1A 60(01 11))mccs_ver(2.2))";

    public HardwareOperationResult<IReadOnlyList<DisplayMonitorEntry>> EnumerateDisplayMonitors() =>
        HardwareOperationResult.Success<IReadOnlyList<DisplayMonitorEntry>>(
            Present ? [new DisplayMonitorEntry(1, @"\\.\DISPLAY1", new ScreenRect(0, 0, 1920, 1080), new ScreenRect(0, 0, 1920, 1040), true, null)] : []);

    public HardwareOperationResult<IPhysicalMonitorSet> GetPhysicalMonitors(nint hMonitor) =>
        HardwareOperationResult.Success<IPhysicalMonitorSet>(new Set());

    public HardwareOperationResult<string> GetCapabilitiesString(nint h) => HardwareOperationResult.Success(Caps);

    public HardwareOperationResult<RawVcpReply> GetVcpFeature(nint h, byte code)
    {
        Reads++;
        return Values.TryGetValue(code, out var v)
            ? HardwareOperationResult.Success(new RawVcpReply(1, v, code is 0x14 or 0x60 ? 0xFFFFu : 100u))
            : HardwareOperationResult.Failure<RawVcpReply>(HardwareError.Other("GetVCP", "unsupported"));
    }

    public HardwareError? SetVcpFeature(nint h, byte code, uint value)
    {
        Writes.Add((code, value));
        Values[code] = value;
        return null;
    }

    private sealed class Set : IPhysicalMonitorSet
    {
        private bool _disposed;
        public IReadOnlyList<PhysicalMonitorRef> Monitors => _disposed ? throw new ObjectDisposedException("set") : [new PhysicalMonitorRef(0, 77, "Generic PnP Monitor")];
        public HardwareError? DestroyError => null;
        public void Dispose() => _disposed = true;
    }
}

internal sealed class FakeDisplayDevices : IDisplayDeviceProvider
{
    public HardwareOperationResult<IReadOnlyList<DisplayAdapterInfo>> GetDisplays() =>
        HardwareOperationResult.Success<IReadOnlyList<DisplayAdapterInfo>>(
            [new DisplayAdapterInfo(@"\\.\DISPLAY1", "Test GPU", true, [new DisplayMonitorInfo(@"\\.\DISPLAY1\Monitor0", "Generic PnP Monitor", @"MONITOR\AOC2203\{x}\0000", "k")])]);
}

internal sealed class StubTheme : IThemeService
{
    public List<string> Applied { get; } = [];
    public void Apply(string theme) => Applied.Add(theme);
    public void AttachWindow(System.Windows.Window window) { }
}

internal sealed class StubStartup : IStartupRegistration
{
    public List<bool> Sets { get; } = [];
    public bool IsEnabled() => false;
    public void SetEnabled(bool enabled) => Sets.Add(enabled);
}

public sealed class CompositionTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "aoc-ui-" + Guid.NewGuid().ToString("N"));
    private readonly ScriptedMonitor _monitor = new();
    private readonly StubStartup _startup = new();
    private readonly StubTheme _theme = new();
    private readonly ServiceProvider _provider;

    public CompositionTests()
    {
        var services = new ServiceCollection().AddAocControlCenter();
        // Replace everything that would touch the machine; the real session, writer, diagnostics and view models stay.
        services.AddSingleton<IMonitorNativeApi>(_monitor);
        services.AddSingleton<IMonitorWriteNativeApi>(_monitor);
        services.AddSingleton<IDisplayDeviceProvider, FakeDisplayDevices>();
        services.AddSingleton<IDisplayModeProvider, FakeModes>();
        services.AddSingleton<ISnapshotStore>(new JsonFileSnapshotStore(Path.Combine(_dir, "snapshots")));
        services.AddSingleton<IAppSettingsStore>(new JsonAppSettingsStore(Path.Combine(_dir, "settings.json")));
        services.AddSingleton<IDisplayChangeNotifier, FakeNotifier>();
        services.UseFakeDisplays();
        services.UseFakeProfiles();
        services.AddSingleton<IThemeService>(_theme);
        services.AddSingleton<IStartupRegistration>(_startup);
        _provider = services.BuildServiceProvider();
    }

    public void Dispose()
    {
        _provider.Dispose();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private static async Task Until(Func<bool> c, int ms = 5000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (!c() && DateTime.UtcNow < end) await Task.Delay(10);
        Assert.True(c(), "Condition not reached in time.");
    }

    [Fact]
    public void Every_page_and_the_shell_resolve_from_dependency_injection_in_the_documented_order()
    {
        var main = _provider.GetRequiredService<MainViewModel>();
        Assert.Equal(["Dashboard", "Picture", "Color", "Input", "Display", "Profiles", "Diagnostics", "Settings"],
            main.Pages.Select(p => p.GetType().Name.Replace("ViewModel", "")));
        Assert.Same(_provider.GetRequiredService<IMonitorSession>(), _provider.GetRequiredService<IMonitorSession>());
    }

    [Fact]
    public async Task Starting_the_application_reads_the_monitor_but_writes_nothing_and_changes_no_system_setting()
    {
        // Same sequence as App.OnStartup.
        await _provider.GetRequiredService<ISettingsService>().LoadAsync();
        var main = _provider.GetRequiredService<MainViewModel>();
        var session = _provider.GetRequiredService<IMonitorSession>();
        session.StartMonitoring();
        await session.RefreshAsync();
        foreach (var page in main.Pages) main.SelectedPage = page;   // visit every page

        Assert.Equal(ConnectionStatus.Connected, session.State.Status);
        Assert.True(_monitor.Reads > 0);
        Assert.Empty(_monitor.Writes);                      // no DDC/CI write
        Assert.Empty(_startup.Sets);                        // start-with-Windows never touched
        Assert.False(_provider.GetRequiredService<ISettingsService>().Current.StartWithWindows);
        Assert.False(Directory.Exists(Path.Combine(_dir, "snapshots")));   // no snapshot: nothing was changed
    }

    [Fact]
    public async Task Moving_the_brightness_slider_writes_through_the_safety_checked_writer_and_is_verified()
    {
        var picture = _provider.GetRequiredService<PictureViewModel>();
        var session = _provider.GetRequiredService<IMonitorSession>();
        await session.RefreshAsync();
        await Until(() => picture.Brightness.IsAvailable);
        Assert.Empty(_monitor.Writes);

        picture.Brightness.Value = 65;
        await Until(() => picture.Brightness.State == SliderState.Verified);

        Assert.Equal([((byte)0x10, 65u)], _monitor.Writes);          // exactly one write, brightness only
        Assert.Equal(65u, session.State.Reading(0x10)!.Current);
        Assert.Contains("65", picture.Brightness.StatusText);
        Assert.Equal(50u, _monitor.Values[0x12]);                    // contrast untouched
        Assert.True(session.HasRestorePoint);
        Assert.True(Directory.GetFiles(Path.Combine(_dir, "snapshots"), "*.json").Length == 1);   // snapshot before the first change
    }

    [Fact]
    public async Task Restore_puts_the_original_values_back_and_verifies()
    {
        var picture = _provider.GetRequiredService<PictureViewModel>();
        await _provider.GetRequiredService<IMonitorSession>().RefreshAsync();
        await Until(() => picture.Brightness.IsAvailable);
        picture.Brightness.Value = 20;
        await Until(() => picture.Brightness.State == SliderState.Verified);
        Assert.Equal(20u, _monitor.Values[0x10]);

        await picture.RestoreCommand.ExecuteAsync();

        Assert.Equal(90u, _monitor.Values[0x10]);
        Assert.Equal(Tone.Good, picture.RestoreTone);
        Assert.Equal(90.0, picture.Brightness.Value);
    }

    [Fact]
    public async Task Contrast_slider_changes_only_contrast()
    {
        var picture = _provider.GetRequiredService<PictureViewModel>();
        await _provider.GetRequiredService<IMonitorSession>().RefreshAsync();
        await Until(() => picture.Contrast.IsAvailable);
        picture.Contrast.Value = 44;
        await Until(() => picture.Contrast.State == SliderState.Verified);
        Assert.Equal([((byte)0x12, 44u)], _monitor.Writes);
        Assert.Equal(90u, _monitor.Values[0x10]);
    }

    [Fact]
    public async Task Unplugging_disables_controls_and_replugging_restores_them_without_any_write()
    {
        var picture = _provider.GetRequiredService<PictureViewModel>();
        var session = _provider.GetRequiredService<IMonitorSession>();
        await session.RefreshAsync();
        // The session posts StateChanged to the captured UI context, so view models catch up a moment later.
        await Until(() => picture.Brightness.IsAvailable);

        _monitor.Present = false;
        await session.RefreshAsync();
        Assert.Equal(ConnectionStatus.Disconnected, session.State.Status);
        await Until(() => !picture.Brightness.IsAvailable && !picture.IsConnected);

        _monitor.Present = true;
        await session.RefreshAsync();
        Assert.Equal(ConnectionStatus.Connected, session.State.Status);
        await Until(() => picture.Brightness.IsAvailable && picture.Brightness.Value == 90);
        Assert.Empty(_monitor.Writes);
    }

    [Fact]
    public async Task Changing_settings_applies_language_and_theme_and_touches_startup_only_when_asked()
    {
        var settings = _provider.GetRequiredService<ISettingsService>();
        await settings.LoadAsync();
        await settings.UpdateAsync(settings.Current with { Language = AppLanguages.PortugueseBrazil, Theme = AppThemes.Light });
        Assert.Equal(["dark", "light"], _theme.Applied);
        Assert.Empty(_startup.Sets);

        await settings.UpdateAsync(settings.Current with { StartWithWindows = true });
        Assert.Equal([true], _startup.Sets);

        // Persisted: a new store instance reads them back.
        var reloaded = await new JsonAppSettingsStore(Path.Combine(_dir, "settings.json")).LoadAsync();
        Assert.Equal(AppLanguages.PortugueseBrazil, reloaded.Language);
        Assert.True(reloaded.StartWithWindows);
        _provider.GetRequiredService<AocControlCenter.App.Localization.ILocalizer>().SetLanguage(AppLanguages.English);
    }

    [Fact]
    public async Task A_corrupt_settings_file_falls_back_to_defaults_and_is_reported()
    {
        Directory.CreateDirectory(_dir);
        await File.WriteAllTextAsync(Path.Combine(_dir, "settings.json"), "{ not json");
        var settings = _provider.GetRequiredService<ISettingsService>();
        await settings.LoadAsync();
        Assert.Equal(new AppSettings(), settings.Current);
        Assert.Contains(_provider.GetRequiredService<OperationLog>().Entries, e => e.Source == "Settings" && e.Level == OperationLevel.Warning);
    }
}

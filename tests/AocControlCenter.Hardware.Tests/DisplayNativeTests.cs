using AocControlCenter.Core.Display;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Results;
using AocControlCenter.Windows;
using AocControlCenter.Windows.Display;

namespace AocControlCenter.Hardware.Tests;

/// <summary>Pure tests of the native layer's data handling. None of them calls a Windows function that changes anything.</summary>
public class DisplayNativeTests
{
    private static DisplayApplyRequest Req(int w, int h, int hz, DisplayOrientation o, bool interlaced = false, int? x = null, int? y = null) =>
        new(@"\\.\DISPLAY11", new DisplayMode(w, h, RefreshRate.FromHz(hz), 32, interlaced), o, x, y);

    [Fact]
    public void A_landscape_request_fills_size_depth_rate_and_orientation_only()
    {
        var dm = Win32DisplayWriteApi.Build(Req(1280, 960, 120, DisplayOrientation.Landscape));
        Assert.Equal(1280u, dm.dmPelsWidth);
        Assert.Equal(960u, dm.dmPelsHeight);
        Assert.Equal(120u, dm.dmDisplayFrequency);
        Assert.Equal(32u, dm.dmBitsPerPel);
        Assert.Equal(0u, dm.dmDisplayOrientation);
        Assert.Equal(0x80000u | 0x100000u | 0x40000u | 0x200000u | 0x80u | 0x400000u, dm.dmFields);
        Assert.Equal(0u, dm.dmFields & 0x20);                    // no position unless asked
    }

    [Theory]
    [InlineData(DisplayOrientation.Portrait, 1u)]
    [InlineData(DisplayOrientation.LandscapeFlipped, 2u)]
    [InlineData(DisplayOrientation.PortraitFlipped, 3u)]
    public void Orientation_is_encoded_as_dmdo_and_portrait_swaps_the_size(DisplayOrientation o, uint native)
    {
        var dm = Win32DisplayWriteApi.Build(Req(1920, 1080, 60, o));
        Assert.Equal(native, dm.dmDisplayOrientation);
        var portrait = o is DisplayOrientation.Portrait or DisplayOrientation.PortraitFlipped;
        Assert.Equal(portrait ? 1080u : 1920u, dm.dmPelsWidth);
        Assert.Equal(portrait ? 1920u : 1080u, dm.dmPelsHeight);
    }

    [Fact]
    public void Interlaced_default_rate_and_position_are_encoded_correctly()
    {
        var interlaced = Win32DisplayWriteApi.Build(Req(1920, 1080, 60, DisplayOrientation.Landscape, interlaced: true));
        Assert.Equal(2u, interlaced.dmDisplayFlags);
        var progressive = Win32DisplayWriteApi.Build(Req(1920, 1080, 60, DisplayOrientation.Landscape));
        Assert.Equal(0u, progressive.dmDisplayFlags);

        var hwDefault = Win32DisplayWriteApi.Build(new DisplayApplyRequest(@"\\.\DISPLAY11", new DisplayMode(1920, 1080, RefreshRate.Default), DisplayOrientation.Landscape));
        Assert.Equal(0u, hwDefault.dmFields & 0x400000);          // frequency field omitted for "hardware default"

        var placed = Win32DisplayWriteApi.Build(Req(1920, 1080, 60, DisplayOrientation.Landscape, x: -1920, y: 0));
        Assert.NotEqual(0u, placed.dmFields & 0x20);
        Assert.Equal(-1920, placed.dmPositionX);
    }

    [Fact]
    public void The_fractional_ntsc_rate_is_sent_as_its_nominal_whole_hz()
    {
        var dm = Win32DisplayWriteApi.Build(new DisplayApplyRequest(@"\\.\DISPLAY11", new DisplayMode(1920, 1080, new RefreshRate(60000, 1001)), DisplayOrientation.Landscape));
        Assert.Equal(60u, dm.dmDisplayFrequency);
    }

    [Theory]
    [InlineData(0, "SUCCESSFUL")]
    [InlineData(1, "RESTART")]
    [InlineData(-1, "FAILED")]
    [InlineData(-2, "BADMODE")]
    [InlineData(-3, "NOTUPDATED")]
    [InlineData(-4, "BADFLAGS")]
    [InlineData(-5, "BADPARAM")]
    [InlineData(-6, "BADDUALVIEW")]
    public void Native_result_codes_are_named(int code, string name) => Assert.Contains(name, DisplayChangeCodes.Describe(code));

    [Fact]
    public void An_unknown_code_is_still_reported_with_its_number() => Assert.Contains("-99", DisplayChangeCodes.Describe(-99));

    [Theory]
    [InlineData(0u, DisplayOrientation.Landscape)]
    [InlineData(1u, DisplayOrientation.Portrait)]
    [InlineData(2u, DisplayOrientation.LandscapeFlipped)]
    [InlineData(3u, DisplayOrientation.PortraitFlipped)]
    [InlineData(7u, DisplayOrientation.Unknown)]
    public void Orientation_values_are_parsed(uint native, DisplayOrientation expected) =>
        Assert.Equal(expected, Win32DisplayApi.OrientationFromNative(native));

    [Fact]
    public void A_rotated_devmode_is_normalized_back_to_landscape()
    {
        var dm = new WindowsDisplayModeProvider.DEVMODE { dmPelsWidth = 1080, dmPelsHeight = 1920, dmDisplayFrequency = 60, dmBitsPerPel = 32 };
        var mode = Win32DisplayApi.Normalize(dm, DisplayOrientation.Portrait);
        Assert.Equal((1920, 1080), (mode.Width, mode.Height));
        Assert.Equal(RefreshRate.FromHz(60), mode.RefreshRate);
    }

    [Theory]
    [InlineData(@"MONITOR\AOC2203\{4d36e96e-e325-11ce-bfc1-08002be10318}\0000", "AOC2203")]
    [InlineData(@"monitor\DEL4000\x", "DEL4000")]
    [InlineData(@"PCI\VEN_10DE", null)]
    [InlineData(null, null)]
    public void Hardware_ids_come_from_the_pnp_device_id(string? deviceId, string? expected) =>
        Assert.Equal(expected, Win32DisplayApi.HardwareIdOf(deviceId));

    private sealed class NoDisplays : Core.Diagnostics.IDisplayDeviceProvider
    {
        public HardwareOperationResult<IReadOnlyList<DisplayAdapterInfo>> GetDisplays() =>
            HardwareOperationResult.Success<IReadOnlyList<DisplayAdapterInfo>>([]);
    }

    private sealed class NoConnections : IDisplayConnectionProvider
    {
        public HardwareOperationResult<IReadOnlyList<DisplayConnectionInfo>> GetConnections() =>
            HardwareOperationResult.Success<IReadOnlyList<DisplayConnectionInfo>>([]);
    }

    [Fact]
    public void Discovery_with_no_displays_is_an_empty_success()
    {
        var result = new Win32DisplayApi(new NoDisplays(), new NoConnections()).GetDisplays();
        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value!);
    }

    [Fact]
    public void Discovery_failure_is_reported_not_thrown()
    {
        var result = new Win32DisplayApi(new Failing(), new NoConnections()).GetDisplays();
        Assert.False(result.IsSuccess);
    }

    private sealed class Failing : Core.Diagnostics.IDisplayDeviceProvider
    {
        public HardwareOperationResult<IReadOnlyList<DisplayAdapterInfo>> GetDisplays() =>
            HardwareOperationResult.Failure<IReadOnlyList<DisplayAdapterInfo>>(HardwareError.Other("EnumDisplayDevices", "boom"));
    }
}

/// <summary>Opt-in tests against the real machine. Read-only unless the second variable is also set.</summary>
public class DisplayRealMachineTests
{
    [RequiresHardwareFact]
    public void Real_displays_can_be_read_without_changing_anything()
    {
        var api = new Win32DisplayApi(new WindowsDisplayDeviceProvider(), new WindowsDisplayConnectionProvider());
        var result = api.GetDisplays();
        Assert.True(result.IsSuccess, result.IsSuccess ? "" : result.Error.ToString());
        Assert.NotEmpty(result.Value!);
        foreach (var d in result.Value!.Where(d => d.IsActive))
        {
            Assert.StartsWith(@"\\.\DISPLAY", d.Identity.GdiDeviceName);
            Assert.NotEmpty(d.Modes);
            Assert.Contains(d.Modes, m => m.SameAs(d.Current) || m.Resolution == d.Current.Resolution);
        }
        WriteReport(result.Value!);
    }

    /// <summary>Writes what was discovered (read-only) next to the other hardware diagnostics.</summary>
    private static void WriteReport(IReadOnlyList<DisplayDescriptor> displays)
    {
        var dir = Environment.GetEnvironmentVariable("AOC_DIAG_OUTPUT");
        if (string.IsNullOrEmpty(dir))
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d is not null && d.GetFiles("*.slnx").Length == 0) d = d.Parent;
            dir = Path.Combine(d?.FullName ?? AppContext.BaseDirectory, "docs", "hardware-diagnostics");
        }
        Directory.CreateDirectory(dir);
        var lines = new List<string> { "# Windows display discovery (read-only)", "", $"Generated {DateTimeOffset.Now:u}. Nothing was changed.", "" };
        foreach (var d in displays)
        {
            lines.Add($"## {d.Identity.GdiDeviceName} - {d.Identity.FriendlyName ?? d.Identity.HardwareId}");
            lines.Add("");
            lines.Add($"- Hardware ID: {d.Identity.HardwareId}");
            lines.Add($"- Device path: `{d.Identity.MonitorDevicePath}`");
            lines.Add($"- Active: {d.IsActive}; primary: {d.IsPrimary}; position: {d.PositionX},{d.PositionY}");
            lines.Add($"- Current: {d.EffectiveResolution} @ {d.CurrentRefreshRate}{(d.Current.Interlaced ? " interlaced" : "")}, {d.Orientation}, {d.Current.BitsPerPixel}-bit");
            lines.Add($"- Connection: {d.Connection}; adapter: {d.AdapterDescription}; DPI: {d.EffectiveDpi} ({d.ScalingPercent} %)");
            lines.Add($"- Listed modes ({d.Modes.Count}):");
            foreach (var g in d.Modes.GroupBy(m => m.Resolution).OrderByDescending(g => (long)g.Key.Width * g.Key.Height))
                lines.Add($"  - {g.Key}: {string.Join(", ", g.Select(m => m.RefreshRate.ToString() + (m.Interlaced ? " (interlaced)" : "")))}");
            if (GamingModePlanner.Plan(d) is { } plan) lines.Add($"- CS2 candidate (not applied): {plan.Resolution} @ {plan.Rate}");
            lines.Add("");
        }
        File.WriteAllLines(Path.Combine(dir, "display-discovery.md"), lines);
    }
}

/// <summary>
/// Changes a REAL display and immediately reverts. It must never run unless the user has separately authorized real display
/// changes: it needs AOC_HARDWARE_TESTS=1 AND AOC_PHYSICAL_DISPLAY_TESTS=1. It is intentionally skipped by default.
/// </summary>
public sealed class PhysicalDisplayChangeFactAttribute : FactAttribute
{
    public PhysicalDisplayChangeFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("AOC_HARDWARE_TESTS") != "1" || Environment.GetEnvironmentVariable("AOC_PHYSICAL_DISPLAY_TESTS") != "1")
            Skip = "Physical display change test. Needs separate explicit authorization: set AOC_HARDWARE_TESTS=1 and AOC_PHYSICAL_DISPLAY_TESTS=1.";
    }
}

public class PhysicalDisplayChangeTests
{
    [PhysicalDisplayChangeFact]
    public async Task Apply_the_cs2_mode_to_the_aoc_display_then_revert()
    {
        var api = new Win32DisplayApi(new WindowsDisplayDeviceProvider(), new WindowsDisplayConnectionProvider());
        var store = new Infrastructure.Settings.JsonDisplaySnapshotStore();
        using var service = new DisplayConfigurationService(api, new Win32DisplayWriteApi(), store);
        var displays = (await service.DiscoverAsync()).Value!;
        var aoc = displays.First(d => d.Identity.HardwareId == "AOC2203");
        var plan = GamingModePlanner.Plan(aoc);
        Assert.NotNull(plan);

        var applied = await service.ApplyAsync(plan.Request);
        try { Assert.Equal(DisplayChangeStatus.PendingConfirmation, applied.Status); }
        finally { await service.RevertAsync(); }              // always go back; this test never keeps the change
    }
}

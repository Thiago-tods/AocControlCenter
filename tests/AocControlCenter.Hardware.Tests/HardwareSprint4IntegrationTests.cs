using System.Reflection;
using AocControlCenter.Core.Diagnostics;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Results;
using AocControlCenter.Core.Settings;
using AocControlCenter.Core.Vcp;
using AocControlCenter.Hardware.Native;
using AocControlCenter.Infrastructure.Settings;
using AocControlCenter.Windows;
using Microsoft.Extensions.Logging.Abstractions;

namespace AocControlCenter.Hardware.Tests;

// ======================================================================================================================
//  OPT-IN PHYSICAL TESTS — Sprint 4.  They are PREPARED, NOT EXECUTED by `dotnet test`: every one skips unless its own
//  pair of environment variables is set, and each changes the real monitor by the smallest possible amount and restores
//  it in a finally block. Running any of them needs the user's separate, explicit authorization.
//
//    Contrast one step      AOC_HARDWARE_CONTRAST_TEST=1  AOC_HARDWARE_CONTRAST_CONFIRM=AOC2203
//    RGB gain one step      AOC_HARDWARE_RGB_TEST=1       AOC_HARDWARE_RGB_CONFIRM=AOC2203
//    Color preset round trip AOC_HARDWARE_PRESET_TEST=1   AOC_HARDWARE_PRESET_CONFIRM=AOC2203
//    Input switch round trip AOC_HARDWARE_INPUT_TEST=1    AOC_HARDWARE_INPUT_CONFIRM=SWITCH-INPUT-AOC2203
//                            (the display may go black and disconnect for several seconds)
//
//  The brightness test from Sprint 2 keeps its own variables (AOC_HARDWARE_WRITE_TESTS / AOC_HARDWARE_WRITE_CONFIRM).
// ======================================================================================================================

/// <summary>Base for gated physical-write tests: skipped unless both variables match.</summary>
public abstract class GatedHardwareFactAttribute : FactAttribute
{
    /// <summary>Creates the gate.</summary>
    protected GatedHardwareFactAttribute(string variable, string confirmVariable, string expected, string what)
    {
        if (Environment.GetEnvironmentVariable(variable) != "1" || Environment.GetEnvironmentVariable(confirmVariable) != expected)
            Skip = $"WRITES to the real monitor ({what}). Set {variable}=1 and {confirmVariable}={expected} to run.";
    }
}

/// <summary>Contrast, one step.</summary>
public sealed class RequiresContrastWriteFactAttribute() : GatedHardwareFactAttribute(
    "AOC_HARDWARE_CONTRAST_TEST", "AOC_HARDWARE_CONTRAST_CONFIRM", "AOC2203", "contrast +/-1, then restored");

/// <summary>One RGB gain, one step.</summary>
public sealed class RequiresRgbWriteFactAttribute() : GatedHardwareFactAttribute(
    "AOC_HARDWARE_RGB_TEST", "AOC_HARDWARE_RGB_CONFIRM", "AOC2203", "one RGB gain +/-1, then restored");

/// <summary>Color preset, to another listed preset and back.</summary>
public sealed class RequiresPresetWriteFactAttribute() : GatedHardwareFactAttribute(
    "AOC_HARDWARE_PRESET_TEST", "AOC_HARDWARE_PRESET_CONFIRM", "AOC2203", "color preset changed, then restored");

/// <summary>Input source, to another listed input and back. The display may disconnect.</summary>
public sealed class RequiresInputSwitchFactAttribute() : GatedHardwareFactAttribute(
    "AOC_HARDWARE_INPUT_TEST", "AOC_HARDWARE_INPUT_CONFIRM", "SWITCH-INPUT-AOC2203", "input source switched, then restored; the display may go black");

public class HardwareSprint4IntegrationTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private const string HardwareId = "AOC2203";
    private const string Model = "22B30HM23";

    private sealed record Target(
        MonitorDiagnosticResult Monitor, MonitorSelector Selector, MonitorSettingsWriter Writer, RecordingWriteApi Recorder,
        JsonFileSnapshotStore Store, MonitorDiagnosticService Diagnostics);

    /// <summary>Steps 1–2: identify by identity (never by index) and require exactly one match. Read-only.</summary>
    private static async Task<Target> IdentifyAsync()
    {
        var native = new Win32MonitorNativeApi();
        var displays = new WindowsDisplayDeviceProvider();
        var store = new JsonFileSnapshotStore(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AocControlCenter", "snapshots"));
        var recorder = new RecordingWriteApi(new Win32MonitorWriteApi());
        var writer = new MonitorSettingsWriter(native, recorder, displays, store, NullLogger<MonitorSettingsWriter>.Instance);
        var diagnostics = new MonitorDiagnosticService(native, displays, NullLogger<MonitorDiagnosticService>.Instance);

        var report = await diagnostics.RunAsync();
        var matches = report.Monitors
            .Where(m => string.Equals(m.Device.Identity.HardwareId, HardwareId, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(m.CapabilitiesQuery.Capabilities?.Model, Model, StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.True(matches.Count == 1,
            $"Expected exactly one monitor with hardware ID {HardwareId} and model {Model}, found {matches.Count}. Aborting before any write.");
        var m0 = matches[0];
        var selector = new MonitorSelector(HardwareId: m0.Device.Identity.HardwareId, GdiDeviceName: m0.Device.Display.GdiDeviceName, DeviceId: m0.Device.Identity.DeviceId);
        return new Target(m0, selector, writer, recorder, store, diagnostics);
    }

    private static MonitorDiagnosticResult Find(DiscoveryReport report, Target t) =>
        report.Monitors.Single(m => string.Equals(m.Device.Identity.HardwareId, HardwareId, StringComparison.OrdinalIgnoreCase)
                                    && string.Equals(m.Device.Identity.DeviceId, t.Monitor.Device.Identity.DeviceId, StringComparison.OrdinalIgnoreCase));

    private static uint Current(MonitorDiagnosticResult m, byte code) => m.Features.Single(f => f.Code == code).Value!.Current & (code is 0x14 or 0x60 ? 0xFFu : uint.MaxValue);

    /// <summary>Step 4: persist every readable writable feature and reload it before the first write.</summary>
    private static async Task SaveSnapshotAsync(Target t)
    {
        var values = new List<SnapshotValue>();
        foreach (var f in WritableFeatures.All)
        {
            var code = WritableFeatures.GetCode(f);
            var feature = t.Monitor.Features.FirstOrDefault(x => x.Code == code);
            if (feature is not { ReadStatus: VcpReadStatus.Readable, Value: { } v }) continue;
            values.Add(new SnapshotValue(f, code, code is 0x14 or 0x60 ? v.Current & 0xFF : v.Current, v.Maximum ?? 0));
        }
        var snapshot = new MonitorSnapshot
        {
            Id = Guid.NewGuid(), TakenAtUtc = DateTimeOffset.UtcNow, HardwareId = t.Monitor.Device.Identity.HardwareId,
            DeviceId = t.Monitor.Device.Identity.DeviceId, GdiDeviceName = t.Monitor.Device.Display.GdiDeviceName,
            Description = t.Monitor.Device.Identity.PhysicalDescription, Values = values,
        };
        var location = await t.Store.SaveAsync(snapshot);
        var reloaded = await t.Store.LoadAsync(location);
        Assert.Equal(snapshot.Values, reloaded.Values);
        Assert.Empty(t.Recorder.Writes);   // nothing written yet
    }

    /// <summary>
    /// Steps 3–9 for any feature: read, snapshot, change to <paramref name="newValue"/>, read back, restore in finally,
    /// verify restoration with a fresh, independent discovery, and confirm that the features in <paramref name="mustNotChange"/> were untouched.
    /// </summary>
    private static async Task RoundTripAsync(
        Target t, WritableFeature feature, Func<VcpFeature, uint> newValue, bool confirmInput = false, params byte[] mustNotChange)
    {
        var code = WritableFeatures.GetCode(feature);
        var target = t.Monitor.Features.Single(f => f.Code == code);
        Assert.Equal(VcpReadStatus.Readable, target.ReadStatus);
        var original = Current(t.Monitor, code);
        var originals = mustNotChange.ToDictionary(c => c, c => Current(t.Monitor, c));

        await SaveSnapshotAsync(t);

        var changed = newValue(target);
        Assert.NotEqual(original, changed);
        var options = new WriteRequestOptions(ConfirmInputSwitch: confirmInput, ConfirmPresetChange: feature == WritableFeature.ColorPreset);
        var wrote = false;
        try
        {
            wrote = true;   // set first: if the call throws midway we still restore
            var applied = await t.Writer.SetFeatureAsync(t.Selector, feature, changed, options);
            Assert.True(applied.Status == FeatureWriteStatus.Applied || (confirmInput && applied.Status == FeatureWriteStatus.AppliedUnverified),
                $"{feature}: {applied.Status} {applied.Message}");
            Assert.Equal(original, applied.Previous);
            if (applied.Status == FeatureWriteStatus.Applied) Assert.Equal(changed, applied.ReadBack);
        }
        finally
        {
            if (wrote)
            {
                if (confirmInput) await WaitForMonitorAsync(t, TimeSpan.FromSeconds(40));
                var restored = await t.Writer.SetFeatureAsync(t.Selector, feature, original, options with { TakeSnapshot = false });
                Assert.True(restored.Status is FeatureWriteStatus.Applied or FeatureWriteStatus.NoChange, $"RESTORE FAILED: {restored.Status} {restored.Message}");
            }
        }

        // Independent verification: a brand-new discovery, not the writer's own read-back.
        var after = Find(await t.Diagnostics.RunAsync(), t);
        Assert.Equal(original, Current(after, code));
        foreach (var (c, value) in originals) Assert.Equal(value, Current(after, c));
        Assert.All(t.Recorder.Writes, w => Assert.Equal(code, w.Code));
        Assert.Equal([changed, original], t.Recorder.Writes.Select(w => w.Value));
    }

    private static async Task WaitForMonitorAsync(Target t, TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until)
        {
            await Task.Delay(TimeSpan.FromSeconds(2));
            try
            {
                var report = await t.Diagnostics.RunAsync();
                if (report.Monitors.Any(m => string.Equals(m.Device.Identity.DeviceId, t.Monitor.Device.Identity.DeviceId, StringComparison.OrdinalIgnoreCase)
                                             && m.CapabilitiesQuery.Status == StepStatus.Succeeded)) return;
            }
            catch (Exception) { /* the display is re-syncing */ }
        }
    }

    /// <summary>
    /// S4.2. 1 identify AOC2203; 2 exactly one match; 3 read brightness and contrast; 4 save and verify a persistent snapshot;
    /// 5 change contrast by exactly one step; 6 read back; 7 restore in finally; 8 verify restoration independently;
    /// 9 confirm brightness was not modified.
    /// </summary>
    [RequiresContrastWriteFact]
    public async Task Contrast_one_step_change_is_verified_and_restored()
    {
        var t = await IdentifyAsync();                                                     // 1, 2
        Assert.Equal(VcpReadStatus.Readable, t.Monitor.Features.Single(f => f.Code == 0x10).ReadStatus);   // 3
        await RoundTripAsync(t, WritableFeature.Contrast, f =>                              // 4–8 inside
        {
            var current = f.Value!.Current;
            var step = current > 0 ? current - 1 : current + 1;                             // exactly one step
            Assert.True(step <= f.Value.Maximum!.Value);
            return step;
        }, confirmInput: false, mustNotChange: 0x10);                                       // 9
    }

    /// <summary>One RGB gain, one step. The other two gains, brightness and contrast must not move.</summary>
    [RequiresRgbWriteFact]
    public async Task One_rgb_gain_one_step_is_verified_and_restored()
    {
        var t = await IdentifyAsync();
        var feature = t.Monitor.Features.Single(f => f.Code == 0x16);
        Assert.Equal(VcpReadStatus.Readable, feature.ReadStatus);
        await RoundTripAsync(t, WritableFeature.RedGain, f =>
        {
            var current = f.Value!.Current;
            return current > 0 ? current - 1 : current + 1;
        }, mustNotChange: [0x18, 0x1A, 0x10, 0x12]);
    }

    /// <remarks>
    /// KNOWN HARDWARE LIMITATION: on 2026-12-04 this monitor (AOC2203 / 22B30HM23) answered the very first preset write (sRGB, 0x14=0x01)
    /// with I2C transmit error 0xC0262582 and left the preset unchanged. Do NOT re-run it without a new authorization and a reason to expect a different result.
    /// </remarks>
    /// <summary>Switches to another preset the monitor lists, then back. A preset may move the gains, so they are not asserted unchanged mid-way, only after restoration.</summary>
    [RequiresPresetWriteFact]
    public async Task Color_preset_change_is_verified_and_restored()
    {
        var t = await IdentifyAsync();
        await RoundTripAsync(t, WritableFeature.ColorPreset, f =>
        {
            var current = (byte)(f.Value!.Current & 0xFF);
            var other = f.SupportedValues.Select(v => v.Value).FirstOrDefault(v => v != current);
            Assert.True(f.SupportedValues.Any(v => v.Value != current), "The monitor lists no other preset to switch to.");
            return other;
        }, mustNotChange: [0x10, 0x12, 0x16, 0x18, 0x1A]);   // after the restore, everything is back where it was
    }

    /// <summary>
    /// HEAVIEST GATE. Switches to another listed input and back. The display may go black or disconnect; the test waits
    /// for the monitor to answer again before restoring. Make sure the original input still has a signal.
    /// </summary>
    [RequiresInputSwitchFact]
    public async Task Input_source_switch_is_verified_and_restored()
    {
        var t = await IdentifyAsync();
        await RoundTripAsync(t, WritableFeature.InputSource, f =>
        {
            var current = (byte)(f.Value!.Current & 0xFF);
            Assert.True(f.SupportedValues.Any(v => v.Value != current), "The monitor lists no other input.");
            return f.SupportedValues.Select(v => v.Value).First(v => v != current);
        }, confirmInput: true, mustNotChange: [0x10, 0x12]);
    }

    /// <summary>Read-only: asks Windows (QueryDisplayConfig / DisplayConfigGetDeviceInfo) how the displays are connected. Writes nothing.</summary>
    [RequiresHardwareFact]
    public void Real_connection_info_is_readable_and_plausible()
    {
        var result = new WindowsDisplayConnectionProvider().GetConnections();
        Assert.True(result.TryGetValue(out var list, out var error), error?.ToString());
        Assert.NotEmpty(list!);
        Assert.All(list!, c => Assert.StartsWith(@"\\.\DISPLAY", c.GdiDeviceName, StringComparison.OrdinalIgnoreCase));
        foreach (var c in list!) output.WriteLine($"{c.GdiDeviceName}: {c.Output} \"{c.FriendlyName}\" {c.MonitorDevicePath}");
    }

    // ---- ungated safety checks about the gating itself (these run in ordinary `dotnet test`) -----------------------

    [Fact]
    public void Every_physical_write_test_in_this_class_is_behind_its_own_gate()
    {
        var tests = typeof(HardwareSprint4IntegrationTests).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttributes<FactAttribute>().Any()).ToList();
        var readOnly = tests.Where(m => m.Name == nameof(Real_connection_info_is_readable_and_plausible)).ToList();
        tests = tests.Except(readOnly).ToList();
        var gated = tests.Where(m => m.GetCustomAttributes<GatedHardwareFactAttribute>().Any()).ToList();
        Assert.Equal(4, gated.Count);
        // The only ungated tests are the three read-only safety checks; none of them can reach the writer.
        Assert.Equal(["Every_physical_write_test_in_this_class_is_behind_its_own_gate", "The_gates_use_distinct_variables_and_the_input_gate_has_a_phrase_not_just_the_hardware_id", "Windows_connection_provider_buffer_layout_matches_the_SDK_structures"],
            tests.Except(gated).Select(m => m.Name).Order());
    }

    [Fact]
    public void The_gates_use_distinct_variables_and_the_input_gate_has_a_phrase_not_just_the_hardware_id()
    {
        var gates = typeof(HardwareSprint4IntegrationTests).Assembly.GetTypes()
            .Where(t => typeof(GatedHardwareFactAttribute).IsAssignableFrom(t) && !t.IsAbstract).ToList();
        Assert.Equal(4, gates.Count);
        var skips = gates.Select(g => ((GatedHardwareFactAttribute)Activator.CreateInstance(g)!).Skip ?? "").ToList();
        // With no variables set (the normal case) every gate is closed.
        if (Environment.GetEnvironmentVariable("AOC_HARDWARE_CONTRAST_TEST") != "1") Assert.All(skips, s => Assert.NotEmpty(s));
        Assert.Contains(skips, s => s.Contains("SWITCH-INPUT-AOC2203"));
    }

    [Fact]
    public void Windows_connection_provider_buffer_layout_matches_the_SDK_structures()
    {
        // DISPLAYCONFIG_PATH_INFO = 20 (source) + 48 (target) + 4 (flags); DISPLAYCONFIG_MODE_INFO = 4 + 4 + 8 + 48.
        Assert.Equal(72, WindowsDisplayConnectionProvider.PathInfoSize);
        Assert.Equal(64, WindowsDisplayConnectionProvider.ModeInfoSize);
        // Source name: 20-byte header + WCHAR[32]. Target name: 20-byte header + flags + connector + manufacture + product + WCHAR[64] + WCHAR[128].
        Assert.Equal(20 + 64, WindowsDisplayConnectionProvider.SourceNameSize);
        Assert.Equal(20 + 4 + 4 + 2 + 2 + 4 + 128 + 256, WindowsDisplayConnectionProvider.TargetNameSize);
        Assert.Equal(20 + 4 + 4 + 2 + 2 + 4, WindowsDisplayConnectionProvider.TargetFriendlyNameOffset);
        Assert.Equal(WindowsDisplayConnectionProvider.TargetFriendlyNameOffset + 128, WindowsDisplayConnectionProvider.TargetDevicePathOffset);
        // In the path, the target info follows the 20-byte source info: LUID (8) + id (4) + mode index (4), then the output technology.
        Assert.Equal(36, WindowsDisplayConnectionProvider.OutputTechnologyOffset);
    }
}

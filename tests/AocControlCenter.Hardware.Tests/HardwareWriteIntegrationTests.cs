using AocControlCenter.Core.Diagnostics;
using AocControlCenter.Core.Results;
using AocControlCenter.Core.Settings;
using AocControlCenter.Core.Vcp;
using AocControlCenter.Hardware.Native;
using AocControlCenter.Infrastructure.Settings;
using AocControlCenter.Windows;
using Microsoft.Extensions.Logging.Abstractions;

namespace AocControlCenter.Hardware.Tests;

/// <summary>
/// Skipped unless BOTH <c>AOC_HARDWARE_WRITE_TESTS=1</c> and <c>AOC_HARDWARE_WRITE_CONFIRM=AOC2203</c> are set.
/// This test really changes the monitor's brightness by one step, then restores it.
/// </summary>
public sealed class RequiresHardwareWriteFactAttribute : FactAttribute
{
    public const string Variable = "AOC_HARDWARE_WRITE_TESTS";
    public const string ConfirmVariable = "AOC_HARDWARE_WRITE_CONFIRM";
    public const string ExpectedConfirmation = HardwareWriteIntegrationTests.ExpectedHardwareId;

    public RequiresHardwareWriteFactAttribute()
    {
        if (Environment.GetEnvironmentVariable(Variable) != "1" ||
            Environment.GetEnvironmentVariable(ConfirmVariable) != ExpectedConfirmation)
            Skip = $"WRITES to the real monitor (brightness +/-1, then restored). Set {Variable}=1 and {ConfirmVariable}={ExpectedConfirmation} to run.";
    }
}

/// <summary>Records every native write so the test can prove only brightness was touched.</summary>
internal sealed class RecordingWriteApi(IMonitorWriteNativeApi inner) : IMonitorWriteNativeApi
{
    public List<(byte Code, uint Value)> Writes { get; } = [];

    public HardwareError? SetVcpFeature(nint physicalMonitor, byte code, uint value)
    {
        Writes.Add((code, value));
        return inner.SetVcpFeature(physicalMonitor, code, value);
    }
}

public class HardwareWriteIntegrationTests
{
    internal const string ExpectedHardwareId = "AOC2203";
    internal const string ExpectedModel = "22B30HM23";

    /// <summary>
    /// 1. Finds the monitor by hardware identity (not by index) and requires exactly one match.
    /// 2. Persists and reloads a snapshot of brightness and contrast before any write.
    /// 3. Changes brightness by exactly one step and verifies by read-back.
    /// 4. Restores the original brightness in a finally block and verifies by independent read-back.
    /// Contrast is never written. Any ambiguity or snapshot failure aborts before the first write.
    /// </summary>
    [RequiresHardwareWriteFact]
    public async Task Brightness_one_step_change_is_verified_and_restored()
    {
        var native = new Win32MonitorNativeApi();
        var displays = new WindowsDisplayDeviceProvider();
        var snapshotDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AocControlCenter", "snapshots");
        var store = new JsonFileSnapshotStore(snapshotDir);
        var recorder = new RecordingWriteApi(new Win32MonitorWriteApi());
        var writer = new MonitorSettingsWriter(native, recorder, displays, store, NullLogger<MonitorSettingsWriter>.Instance);
        var diagnostics = new MonitorDiagnosticService(native, displays, NullLogger<MonitorDiagnosticService>.Instance);

        // ---- Identify (read-only). Abort unless exactly one monitor has the expected identity. ----
        var before = await diagnostics.RunAsync();
        var matches = before.Monitors
            .Where(m => string.Equals(m.Device.Identity.HardwareId, ExpectedHardwareId, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(m.CapabilitiesQuery.Capabilities?.Model, ExpectedModel, StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.True(matches.Count == 1,
            $"Expected exactly one monitor with hardware ID {ExpectedHardwareId} and model {ExpectedModel}, found {matches.Count}. Aborting before any write.");
        var target = matches[0];
        var selector = new MonitorSelector(
            HardwareId: target.Device.Identity.HardwareId, GdiDeviceName: target.Device.Display.GdiDeviceName);

        // ---- Capture originals (read-only). ----
        var brightness = target.Features.Single(f => f.Code == 0x10);
        var contrast = target.Features.Single(f => f.Code == 0x12);
        Assert.Equal(VcpReadStatus.Readable, brightness.ReadStatus);
        Assert.Equal(VcpReadStatus.Readable, contrast.ReadStatus);
        var originalBrightness = brightness.Value!.Current;
        var maxBrightness = brightness.Value.Maximum!.Value;
        var originalContrast = contrast.Value!.Current;
        Assert.True(maxBrightness > 0);

        // ---- Persist and reload the snapshot BEFORE any write. Abort if it cannot be persisted. ----
        var snapshot = new MonitorSnapshot
        {
            Id = Guid.NewGuid(), TakenAtUtc = DateTimeOffset.UtcNow,
            HardwareId = target.Device.Identity.HardwareId, GdiDeviceName = target.Device.Display.GdiDeviceName,
            Description = target.Device.Identity.PhysicalDescription,
            Values =
            [
                new SnapshotValue(WritableFeature.Brightness, 0x10, originalBrightness, maxBrightness),
                new SnapshotValue(WritableFeature.Contrast, 0x12, originalContrast, contrast.Value.Maximum!.Value),
            ],
        };
        var snapshotPath = await store.SaveAsync(snapshot);
        var reloaded = await store.LoadAsync(snapshotPath);
        Assert.Equal(snapshot.Values, reloaded.Values);
        Assert.Empty(recorder.Writes);

        // ---- Exactly one step. ----
        var stepped = originalBrightness > 0 ? originalBrightness - 1 : originalBrightness + 1;
        Assert.True(stepped <= maxBrightness);
        Assert.Equal(1u, stepped > originalBrightness ? stepped - originalBrightness : originalBrightness - stepped);

        var mayHaveWritten = false;
        try
        {
            mayHaveWritten = true; // set before the call: if it throws midway we still restore
            var applied = await writer.SetFeatureAsync(selector, WritableFeature.Brightness, stepped);
            Assert.Equal(FeatureWriteStatus.Applied, applied.Status);
            Assert.Equal(stepped, applied.ReadBack);
            Assert.Equal(originalBrightness, applied.Previous);
        }
        finally
        {
            if (mayHaveWritten)
            {
                var restored = await writer.SetFeatureAsync(
                    selector, WritableFeature.Brightness, originalBrightness, new WriteRequestOptions(TakeSnapshot: false));
                Assert.True(restored.Status is FeatureWriteStatus.Applied or FeatureWriteStatus.NoChange, restored.Message);
                Assert.Equal(originalBrightness, restored.ReadBack);
            }
        }

        // ---- Independent read-back after restoration; contrast must be untouched. ----
        var after = await diagnostics.RunAsync();
        var afterMonitor = after.Monitors.Single(m =>
            string.Equals(m.Device.Identity.HardwareId, ExpectedHardwareId, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(originalBrightness, afterMonitor.Features.Single(f => f.Code == 0x10).Value!.Current);
        Assert.Equal(originalContrast, afterMonitor.Features.Single(f => f.Code == 0x12).Value!.Current);
        Assert.All(recorder.Writes, w => Assert.Equal((byte)0x10, w.Code));
        Assert.Equal([stepped, originalBrightness], recorder.Writes.Select(w => w.Value));
    }
}

using AocControlCenter.Core.Diagnostics;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Results;
using AocControlCenter.Core.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace AocControlCenter.Hardware.Tests;

internal sealed class FakeWriteApi(List<string> journal) : IMonitorWriteNativeApi
{
    public List<(nint Handle, byte Code, uint Value)> Writes { get; } = [];
    public HardwareError? Error { get; set; }
    /// <summary>When set, the fake monitor applies the write by updating its scripted value.</summary>
    public Action<byte, uint>? Apply { get; set; }

    public HardwareError? SetVcpFeature(nint h, byte code, uint value)
    {
        journal.Add($"write:{code:X2}={value}");
        Writes.Add((h, code, value));
        if (Error is null) Apply?.Invoke(code, value);
        return Error;
    }
}

internal sealed class MemorySnapshotStore(List<string> journal) : ISnapshotStore
{
    public List<MonitorSnapshot> Saved { get; } = [];
    public bool Fail { get; set; }

    public Task<string> SaveAsync(MonitorSnapshot s, CancellationToken ct = default)
    {
        journal.Add("snapshot");
        if (Fail) throw new IOException("disk full");
        Saved.Add(s);
        return Task.FromResult($"mem://{s.Id}");
    }

    public Task<MonitorSnapshot> LoadAsync(string location, CancellationToken ct = default) =>
        Task.FromResult(Saved.Single(s => $"mem://{s.Id}" == location));
}

public class MonitorSettingsWriterTests
{
    private const string Caps = "(prot(monitor)vcp(10 12 60(01 11))mccs_ver(2.2))";
    private static readonly MonitorSelector First = new(HardwareId: "AOC2203");

    private sealed class Rig
    {
        public List<string> Journal { get; } = [];
        public FakeNativeApi Api { get; } = new();
        public FakeNativeApi.FakeSet Set { get; }
        public FakeWriteApi Write { get; }
        public MemorySnapshotStore Store { get; }
        public Dictionary<byte, uint> Values { get; } = new() { [0x10] = 40, [0x12] = 50 };
        public MonitorSettingsWriter Writer { get; }

        public Rig(string caps = Caps, bool applyWrites = true, uint max = 100)
        {
            Write = new FakeWriteApi(Journal);
            Store = new MemorySnapshotStore(Journal);
            Api.Displays.Add(FakeNativeApi.Display(100));
            Set = new FakeNativeApi.FakeSet(new PhysicalMonitorRef(0, 500, "Generic PnP Monitor"));
            Api.Sets[100] = Set;
            Api.Capabilities[500] = _ => HardwareOperationResult.Success(caps);
            foreach (var code in new byte[] { 0x10, 0x12 })
            {
                var c = code;
                Api.Vcp[(500, c)] = _ => HardwareOperationResult.Success(new RawVcpReply(1, Values[c], max));
            }
            if (applyWrites) Write.Apply = (c, v) => Values[c] = v;

            var provider = new FakeDisplayProvider([
                new DisplayAdapterInfo(@"\\.\DISPLAY1", "Adapter", true,
                    [new DisplayMonitorInfo(@"\\.\DISPLAY1\Monitor0", "Generic PnP Monitor", @"MONITOR\AOC2203\{g}\0000", "k")]),
            ]);
            Writer = new MonitorSettingsWriter(
                Api, Write, provider, Store, NullLogger<MonitorSettingsWriter>.Instance,
                new DiagnosticOptions { RetryDelay = TimeSpan.Zero }, new WriteOptions { VerifyDelay = TimeSpan.Zero });
        }
    }

    [Fact]
    public async Task Successful_write_snapshots_first_writes_once_and_verifies()
    {
        var rig = new Rig();
        var r = await rig.Writer.SetFeatureAsync(First, WritableFeature.Brightness, 60);

        Assert.Equal(FeatureWriteStatus.Applied, r.Status);
        Assert.Equal(40u, r.Previous);
        Assert.Equal(60u, r.ReadBack);
        Assert.Equal(100u, r.Maximum);
        Assert.Equal("AOC2203", r.MonitorHardwareId);
        Assert.Equal(new[] { "snapshot", "write:10=60" }, rig.Journal);
        Assert.Equal((500, (byte)0x10, 60u), rig.Write.Writes.Single());
        Assert.Equal(rig.Set.OpenCount, rig.Set.DisposeCount);

        var snap = rig.Store.Saved.Single();
        Assert.Equal(40u, snap.Values.Single(v => v.Feature == WritableFeature.Brightness).Current);
        Assert.Equal(50u, snap.Values.Single(v => v.Feature == WritableFeature.Contrast).Current);
        Assert.Equal(r.SnapshotLocation, $"mem://{snap.Id}");
    }

    [Fact]
    public async Task Only_the_requested_code_is_ever_written()
    {
        var rig = new Rig();
        await rig.Writer.SetFeatureAsync(First, WritableFeature.Contrast, 55);
        Assert.Equal((byte)0x12, rig.Write.Writes.Single().Code);
    }

    [Fact]
    public async Task Dry_run_writes_nothing_and_saves_no_snapshot()
    {
        var rig = new Rig();
        var r = await rig.Writer.SetFeatureAsync(First, WritableFeature.Brightness, 60, new WriteRequestOptions(DryRun: true));
        Assert.Equal(FeatureWriteStatus.DryRun, r.Status);
        Assert.Empty(rig.Write.Writes);
        Assert.Empty(rig.Store.Saved);
    }

    [Fact]
    public async Task Same_value_is_NoChange_and_not_written()
    {
        var rig = new Rig();
        var r = await rig.Writer.SetFeatureAsync(First, WritableFeature.Brightness, 40);
        Assert.Equal(FeatureWriteStatus.NoChange, r.Status);
        Assert.Empty(rig.Write.Writes);
    }

    [Fact]
    public async Task Value_above_maximum_is_rejected_without_writing()
    {
        var rig = new Rig();
        var r = await rig.Writer.SetFeatureAsync(First, WritableFeature.Brightness, 101);
        Assert.Equal(FeatureWriteStatus.Rejected, r.Status);
        Assert.Equal(WriteRejection.ValueOutOfRange, r.Rejection);
        Assert.Empty(rig.Write.Writes);
        Assert.Empty(rig.Store.Saved);
    }

    [Fact]
    public async Task Feature_not_in_capabilities_is_rejected()
    {
        var rig = new Rig("(vcp(12))");
        var r = await rig.Writer.SetFeatureAsync(First, WritableFeature.Brightness, 60);
        Assert.Equal(WriteRejection.FeatureNotSupported, r.Rejection);
        Assert.Empty(rig.Write.Writes);
    }

    [Fact]
    public async Task Unavailable_capabilities_reject_instead_of_assuming_support()
    {
        var rig = new Rig();
        rig.Api.Capabilities[500] = _ => HardwareOperationResult.Failure<string>(HardwareError.FromWin32("GetCapabilitiesStringLength", 1784));
        var r = await rig.Writer.SetFeatureAsync(First, WritableFeature.Brightness, 60);
        Assert.Equal(WriteRejection.CapabilitiesUnavailable, r.Rejection);
        Assert.Equal(1784, r.Error!.Win32Code);
        Assert.Empty(rig.Write.Writes);
    }

    [Fact]
    public async Task Empty_capabilities_reject()
    {
        var rig = new Rig("");
        var r = await rig.Writer.SetFeatureAsync(First, WritableFeature.Brightness, 60);
        Assert.Equal(WriteRejection.CapabilitiesUnavailable, r.Rejection);
        Assert.Empty(rig.Write.Writes);
    }

    [Fact]
    public async Task Discrete_value_list_on_a_range_feature_is_rejected()
    {
        var rig = new Rig("(vcp(10(01 02)))");
        var r = await rig.Writer.SetFeatureAsync(First, WritableFeature.Brightness, 1);
        Assert.Equal(WriteRejection.FeatureShapeUnexpected, r.Rejection);
        Assert.Empty(rig.Write.Writes);
    }

    [Fact]
    public async Task Unreadable_current_value_rejects()
    {
        var rig = new Rig();
        rig.Api.Vcp[(500, 0x10)] = _ => HardwareOperationResult.Failure<RawVcpReply>(HardwareError.FromWin32("GetVCPFeatureAndVCPFeatureReply", 7));
        var r = await rig.Writer.SetFeatureAsync(First, WritableFeature.Brightness, 60);
        Assert.Equal(WriteRejection.CurrentValueUnreadable, r.Rejection);
        Assert.Equal(7, r.Error!.Win32Code);
        Assert.Empty(rig.Write.Writes);
    }

    [Fact]
    public async Task Snapshot_failure_aborts_before_any_write()
    {
        var rig = new Rig();
        rig.Store.Fail = true;
        var r = await rig.Writer.SetFeatureAsync(First, WritableFeature.Brightness, 60);
        Assert.Equal(WriteRejection.SnapshotFailed, r.Rejection);
        Assert.Contains("disk full", r.Message);
        Assert.Empty(rig.Write.Writes);
    }

    [Fact]
    public async Task Native_write_failure_is_reported_with_code_and_no_verification_claim()
    {
        var rig = new Rig();
        rig.Write.Error = HardwareError.FromWin32("SetVCPFeature", unchecked((int)0xC0262582));
        var r = await rig.Writer.SetFeatureAsync(First, WritableFeature.Brightness, 60);
        Assert.Equal(FeatureWriteStatus.WriteFailed, r.Status);
        Assert.Equal("0xC0262582", r.Error!.Win32CodeHex);
        Assert.Null(r.ReadBack);
        Assert.Equal(40u, rig.Values[0x10]);
    }

    [Fact]
    public async Task Readback_mismatch_is_AppliedUnverified()
    {
        var rig = new Rig(applyWrites: false);
        var r = await rig.Writer.SetFeatureAsync(First, WritableFeature.Brightness, 60);
        Assert.Equal(FeatureWriteStatus.AppliedUnverified, r.Status);
        Assert.Equal(40u, r.ReadBack);
    }

    [Fact]
    public async Task Readback_failure_is_AppliedUnverified()
    {
        var rig = new Rig();
        var reads = 0;
        rig.Api.Vcp[(500, 0x10)] = _ => ++reads <= 1   // only the pre-write read succeeds; every read-back attempt fails
            ? HardwareOperationResult.Success(new RawVcpReply(1, 40, 100))
            : HardwareOperationResult.Failure<RawVcpReply>(HardwareError.Other("read", "gone"));
        rig.Write.Apply = null;
        var r = await rig.Writer.SetFeatureAsync(First, WritableFeature.Brightness, 60);
        Assert.Equal(FeatureWriteStatus.AppliedUnverified, r.Status);
        Assert.NotNull(r.Error);
    }

    [Fact]
    public async Task Missing_selector_unknown_and_ambiguous_monitors_are_rejected()
    {
        var rig = new Rig();
        Assert.Equal(WriteRejection.SelectorMissing, (await rig.Writer.SetFeatureAsync(new MonitorSelector(), WritableFeature.Brightness, 60)).Rejection);
        Assert.Equal(WriteRejection.MonitorNotFound, (await rig.Writer.SetFeatureAsync(new MonitorSelector(HardwareId: "ZZZ0000"), WritableFeature.Brightness, 60)).Rejection);

        // Second display with the same hardware ID.
        rig.Api.Displays.Add(FakeNativeApi.Display(200, @"\\.\DISPLAY2"));
        rig.Api.Sets[200] = new FakeNativeApi.FakeSet(new PhysicalMonitorRef(0, 600, "Other"));
        var provider = new FakeDisplayProvider([
            new DisplayAdapterInfo(@"\\.\DISPLAY1", "A", true, [new DisplayMonitorInfo("m0", "G", @"MONITOR\AOC2203\{g}\0001", "k")]),
            new DisplayAdapterInfo(@"\\.\DISPLAY2", "A", false, [new DisplayMonitorInfo("m1", "G", @"MONITOR\AOC2203\{g}\0002", "k")]),
        ]);
        var writer = new MonitorSettingsWriter(rig.Api, rig.Write, provider, rig.Store, NullLogger<MonitorSettingsWriter>.Instance,
            new DiagnosticOptions { RetryDelay = TimeSpan.Zero }, new WriteOptions { VerifyDelay = TimeSpan.Zero });

        var amb = await writer.SetFeatureAsync(First, WritableFeature.Brightness, 60);
        Assert.Equal(WriteRejection.AmbiguousMonitor, amb.Rejection);
        Assert.Empty(rig.Write.Writes);

        // Disambiguated by display name, it proceeds.
        rig.Api.Capabilities[600] = _ => HardwareOperationResult.Success(Caps);
        var ok = await writer.SetFeatureAsync(new MonitorSelector(HardwareId: "AOC2203", GdiDeviceName: @"\\.\DISPLAY1"), WritableFeature.Brightness, 60, new WriteRequestOptions(DryRun: true));
        Assert.Equal(FeatureWriteStatus.DryRun, ok.Status);
    }

    [Fact]
    public async Task Handles_are_released_on_every_path()
    {
        var rig = new Rig();
        await rig.Writer.SetFeatureAsync(First, WritableFeature.Brightness, 60);
        Assert.True(rig.Set.DisposeCount >= 1);
        // Each walk disposes its set exactly once: 2 walks per successful request.
        Assert.Equal(2, rig.Set.DisposeCount);
    }

    [Fact]
    public async Task Unavailable_hardware_is_rejected()
    {
        var rig = new Rig();
        rig.Api.UnavailableReason = "not windows";
        var r = await rig.Writer.SetFeatureAsync(First, WritableFeature.Brightness, 60);
        Assert.Equal(WriteRejection.HardwareUnavailable, r.Rejection);
        Assert.Empty(rig.Write.Writes);
    }

    [Fact]
    public async Task Concurrent_requests_are_serialized()
    {
        var rig = new Rig();
        var results = await Task.WhenAll(
            rig.Writer.SetFeatureAsync(First, WritableFeature.Brightness, 60),
            rig.Writer.SetFeatureAsync(First, WritableFeature.Brightness, 70));
        Assert.All(results, r => Assert.Equal(FeatureWriteStatus.Applied, r.Status));
        // Second request must have seen the first one's result as its "previous" value (or the reverse), never 40 for both.
        Assert.Equal(1, results.Count(r => r.Previous == 40));
    }

    [Fact]
    public async Task Restore_writes_snapshot_values_without_taking_a_new_snapshot()
    {
        var rig = new Rig();
        await rig.Writer.SetFeatureAsync(First, WritableFeature.Brightness, 80);
        await rig.Writer.SetFeatureAsync(First, WritableFeature.Contrast, 20);
        var snap = rig.Store.Saved[0]; // taken before the first change: brightness 40, contrast 50
        var before = rig.Store.Saved.Count;

        var results = await rig.Writer.RestoreAsync(snap);

        Assert.All(results, r => Assert.Equal(FeatureWriteStatus.Applied, r.Status));
        Assert.Equal(40u, rig.Values[0x10]);
        Assert.Equal(50u, rig.Values[0x12]);
        Assert.Equal(before, rig.Store.Saved.Count);
    }

    [Fact]
    public void Writable_features_are_a_closed_set_mapped_to_expected_codes()
    {
        Assert.Equal(new[]
        {
            WritableFeature.Brightness, WritableFeature.Contrast, WritableFeature.RedGain, WritableFeature.GreenGain,
            WritableFeature.BlueGain, WritableFeature.ColorPreset, WritableFeature.InputSource,
        }, WritableFeatures.All);
        Assert.Equal((byte)0x10, WritableFeatures.GetCode(WritableFeature.Brightness));
        Assert.Equal((byte)0x12, WritableFeatures.GetCode(WritableFeature.Contrast));
        Assert.Equal((byte)0x16, WritableFeatures.GetCode(WritableFeature.RedGain));
        Assert.Equal((byte)0x18, WritableFeatures.GetCode(WritableFeature.GreenGain));
        Assert.Equal((byte)0x1A, WritableFeatures.GetCode(WritableFeature.BlueGain));
        Assert.Equal((byte)0x14, WritableFeatures.GetCode(WritableFeature.ColorPreset));
        Assert.Equal((byte)0x60, WritableFeatures.GetCode(WritableFeature.InputSource));
        Assert.Throws<ArgumentOutOfRangeException>(() => WritableFeatures.GetCode((WritableFeature)99));
    }
}

using AocControlCenter.Core.Diagnostics;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Results;
using AocControlCenter.Core.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace AocControlCenter.Hardware.Tests;

/// <summary>RGB gains, color preset and input source through the writer, against a fake native layer only.</summary>
public class Sprint4WriterTests
{
    private const string Caps = "(prot(monitor)vcp(10 12 14(01 05 0B) 16 18 1A 60(01 11))mccs_ver(2.2))";
    private static readonly MonitorSelector Aoc = new(HardwareId: "AOC2203");
    private static readonly WriteRequestOptions Confirm = new(ConfirmPresetChange: true);

    private sealed class Rig
    {
        public List<string> Journal { get; } = [];
        public FakeNativeApi Api { get; } = new();
        public FakeWriteApi Write { get; }
        public MemorySnapshotStore Store { get; }
        public Dictionary<byte, uint> Values { get; } = new()
        {
            [0x10] = 40, [0x12] = 50, [0x14] = 0x0B, [0x16] = 54, [0x18] = 46, [0x1A] = 43, [0x60] = 0x11,
        };
        public MonitorSettingsWriter Writer { get; }

        public Rig(string caps = Caps, bool applyWrites = true)
        {
            Write = new FakeWriteApi(Journal);
            Store = new MemorySnapshotStore(Journal);
            Api.Displays.Add(FakeNativeApi.Display(100));
            Api.Sets[100] = new FakeNativeApi.FakeSet(new PhysicalMonitorRef(0, 500, "Generic PnP Monitor"));
            Api.Capabilities[500] = _ => HardwareOperationResult.Success(caps);
            foreach (var code in Values.Keys.ToArray())
            {
                var c = code;
                Api.Vcp[(500, c)] = _ => HardwareOperationResult.Success(new RawVcpReply(1, Values[c], c is 0x14 or 0x60 ? 0u : 100u));
            }
            if (applyWrites) Write.Apply = (c, v) => Values[c] = v;
            var provider = new FakeDisplayProvider([
                new DisplayAdapterInfo(@"\\.\DISPLAY1", "Adapter", true,
                    [new DisplayMonitorInfo(@"\\.\DISPLAY1\Monitor0", "Generic PnP Monitor", @"MONITOR\AOC2203\{g}\0000", "k")]),
            ]);
            Writer = new MonitorSettingsWriter(Api, Write, provider, Store, NullLogger<MonitorSettingsWriter>.Instance,
                new DiagnosticOptions { RetryDelay = TimeSpan.Zero }, new WriteOptions { VerifyDelay = TimeSpan.Zero, InputVerifyDelay = TimeSpan.Zero });
        }
    }

    [Theory]
    [InlineData(WritableFeature.RedGain, 0x16)]
    [InlineData(WritableFeature.GreenGain, 0x18)]
    [InlineData(WritableFeature.BlueGain, 0x1A)]
    public async Task Rgb_gain_write_is_verified_by_readback_and_uses_only_its_code(WritableFeature feature, int code)
    {
        var rig = new Rig();
        var r = await rig.Writer.SetFeatureAsync(Aoc, feature, 60);
        Assert.Equal(FeatureWriteStatus.Applied, r.Status);
        Assert.Equal(60u, r.ReadBack);
        Assert.Equal(100u, r.Maximum);
        Assert.Equal(((byte)code, 60u), (rig.Write.Writes.Single().Code, rig.Write.Writes.Single().Value));
        Assert.Equal(new[] { "snapshot", $"write:{code:X2}=60" }, rig.Journal);
    }

    [Fact]
    public async Task Rgb_gain_above_the_reported_maximum_is_rejected_without_a_write()
    {
        var rig = new Rig();
        var r = await rig.Writer.SetFeatureAsync(Aoc, WritableFeature.RedGain, 101);
        Assert.Equal(WriteRejection.ValueOutOfRange, r.Rejection);
        Assert.Empty(rig.Write.Writes);
        Assert.Empty(rig.Store.Saved);
    }

    [Fact]
    public async Task Rgb_gain_not_listed_by_the_monitor_is_rejected_as_unsupported()
    {
        var rig = new Rig("(prot(monitor)vcp(10 12 16 18)mccs_ver(2.2))");
        var r = await rig.Writer.SetFeatureAsync(Aoc, WritableFeature.BlueGain, 50);
        Assert.Equal(WriteRejection.FeatureNotSupported, r.Rejection);
        Assert.Empty(rig.Write.Writes);
    }

    [Fact]
    public async Task Rgb_gain_that_does_not_read_back_is_unverified_not_applied()
    {
        var rig = new Rig(applyWrites: false);
        var r = await rig.Writer.SetFeatureAsync(Aoc, WritableFeature.GreenGain, 60);
        Assert.Equal(FeatureWriteStatus.AppliedUnverified, r.Status);
        Assert.Equal(46u, r.ReadBack);
    }

    [Fact]
    public async Task Preset_not_listed_in_capabilities_is_rejected_even_if_it_is_a_valid_mccs_value()
    {
        var rig = new Rig();
        var r = await rig.Writer.SetFeatureAsync(Aoc, WritableFeature.ColorPreset, 0x08, Confirm);   // 7500K exists in MCCS but is not listed
        Assert.Equal(FeatureWriteStatus.Rejected, r.Status);
        Assert.Equal(WriteRejection.ValueNotAllowed, r.Rejection);
        Assert.Empty(rig.Write.Writes);
    }

    [Fact]
    public async Task Preset_listed_in_capabilities_is_written_and_verified()
    {
        var rig = new Rig();
        var r = await rig.Writer.SetFeatureAsync(Aoc, WritableFeature.ColorPreset, 0x05, Confirm);
        Assert.Equal(FeatureWriteStatus.Applied, r.Status);
        Assert.Equal(0x0Bu, r.Previous);
        Assert.Equal(0x05u, r.ReadBack);
        Assert.Equal(((byte)0x14, 5u), (rig.Write.Writes.Single().Code, rig.Write.Writes.Single().Value));
        Assert.Null(r.Maximum);   // a discrete feature has no range
    }

    [Fact]
    public async Task Preset_without_a_value_list_is_refused_because_nothing_confirms_it()
    {
        var rig = new Rig("(prot(monitor)vcp(10 12 14)mccs_ver(2.2))");
        var r = await rig.Writer.SetFeatureAsync(Aoc, WritableFeature.ColorPreset, 0x05, Confirm);
        Assert.Equal(WriteRejection.FeatureShapeUnexpected, r.Rejection);
        Assert.Empty(rig.Write.Writes);
    }

    [Fact]
    public async Task Preset_current_value_uses_the_low_byte_only()
    {
        var rig = new Rig();
        rig.Values[0x14] = 0xFF05;   // some monitors fill the high byte
        var r = await rig.Writer.SetFeatureAsync(Aoc, WritableFeature.ColorPreset, 0x05, Confirm);
        Assert.Equal(FeatureWriteStatus.NoChange, r.Status);
        Assert.Empty(rig.Write.Writes);
    }

    [Fact]
    public async Task Preset_readback_mismatch_is_unverified()
    {
        var rig = new Rig(applyWrites: false);
        var r = await rig.Writer.SetFeatureAsync(Aoc, WritableFeature.ColorPreset, 0x05, Confirm);
        Assert.Equal(FeatureWriteStatus.AppliedUnverified, r.Status);
    }

    [Fact]
    public async Task Input_switch_without_confirmation_is_refused_and_never_reaches_the_native_layer()
    {
        var rig = new Rig();
        var r = await rig.Writer.SetFeatureAsync(Aoc, WritableFeature.InputSource, 0x01);
        Assert.Equal(WriteRejection.ConfirmationRequired, r.Rejection);
        Assert.Empty(rig.Write.Writes);
        Assert.Empty(rig.Store.Saved);
    }

    [Fact]
    public async Task Input_switch_to_an_unlisted_source_is_refused_even_when_confirmed()
    {
        var rig = new Rig();
        var r = await rig.Writer.SetFeatureAsync(Aoc, WritableFeature.InputSource, 0x0F, new WriteRequestOptions(ConfirmInputSwitch: true));
        Assert.Equal(WriteRejection.ValueNotAllowed, r.Rejection);
        Assert.Empty(rig.Write.Writes);
    }

    [Fact]
    public async Task Input_switch_to_the_active_source_changes_nothing()
    {
        var rig = new Rig();
        var r = await rig.Writer.SetFeatureAsync(Aoc, WritableFeature.InputSource, 0x11, new WriteRequestOptions(ConfirmInputSwitch: true));
        Assert.Equal(FeatureWriteStatus.NoChange, r.Status);
        Assert.Empty(rig.Write.Writes);
    }

    [Fact]
    public async Task Confirmed_input_switch_is_written_once_and_verified_by_readback()
    {
        var rig = new Rig();
        var r = await rig.Writer.SetFeatureAsync(Aoc, WritableFeature.InputSource, 0x01, new WriteRequestOptions(ConfirmInputSwitch: true));
        Assert.Equal(FeatureWriteStatus.Applied, r.Status);
        Assert.Equal(((byte)0x60, 1u), (rig.Write.Writes.Single().Code, rig.Write.Writes.Single().Value));
    }

    [Fact]
    public async Task Input_switch_whose_readback_fails_because_the_monitor_vanished_is_not_called_verified()
    {
        var rig = new Rig();
        rig.Write.Apply = (c, v) =>
        {
            rig.Values[c] = v;
            rig.Api.Vcp[(500, 0x60)] = _ => HardwareOperationResult.Failure<RawVcpReply>(HardwareError.FromWin32("GetVCPFeatureAndVCPFeatureReply", unchecked((int)0xC0262582)));
        };
        var r = await rig.Writer.SetFeatureAsync(Aoc, WritableFeature.InputSource, 0x01, new WriteRequestOptions(ConfirmInputSwitch: true));
        Assert.Equal(FeatureWriteStatus.AppliedUnverified, r.Status);
        Assert.Null(r.ReadBack);
    }

    [Fact]
    public async Task Dry_run_of_an_input_switch_writes_nothing()
    {
        var rig = new Rig();
        var r = await rig.Writer.SetFeatureAsync(Aoc, WritableFeature.InputSource, 0x01, new WriteRequestOptions(DryRun: true));
        Assert.Equal(FeatureWriteStatus.DryRun, r.Status);
        Assert.Empty(rig.Write.Writes);
    }

    [Fact]
    public async Task Native_write_error_is_reported_for_every_new_feature_and_nothing_is_claimed_verified()
    {
        foreach (var (feature, value) in new[] { (WritableFeature.RedGain, 60u), (WritableFeature.ColorPreset, 5u), (WritableFeature.InputSource, 1u) })
        {
            var rig = new Rig();
            rig.Write.Error = HardwareError.FromWin32("SetVCPFeature", unchecked((int)0xC0262582));
            var r = await rig.Writer.SetFeatureAsync(Aoc, feature, value, new WriteRequestOptions(ConfirmInputSwitch: true, ConfirmPresetChange: true));
            Assert.Equal(FeatureWriteStatus.WriteFailed, r.Status);
            Assert.NotNull(r.Error);
            Assert.Null(r.ReadBack);
        }
    }

    [Fact]
    public async Task Snapshot_covers_every_listed_readable_feature()
    {
        var rig = new Rig();
        await rig.Writer.SetFeatureAsync(Aoc, WritableFeature.RedGain, 60);
        var snap = rig.Store.Saved.Single();
        Assert.Equal(WritableFeatures.All.OrderBy(f => f), snap.Values.Select(v => v.Feature).OrderBy(f => f));
        Assert.Equal(54u, snap.Values.Single(v => v.Feature == WritableFeature.RedGain).Current);
        Assert.Equal(0x0Bu, snap.Values.Single(v => v.Feature == WritableFeature.ColorPreset).Current);
        Assert.Equal(0x11u, snap.Values.Single(v => v.Feature == WritableFeature.InputSource).Current);
        Assert.Equal("MONITOR\\AOC2203\\{g}\\0000", snap.DeviceId);
    }

    [Fact]
    public async Task Restore_follows_the_documented_order_and_never_switches_the_input()
    {
        var rig = new Rig();
        await rig.Writer.SetFeatureAsync(Aoc, WritableFeature.RedGain, 60);
        var snap = rig.Store.Saved.Single();
        // The user changed things afterwards.
        rig.Values[0x14] = 0x05; rig.Values[0x10] = 70; rig.Values[0x18] = 10; rig.Values[0x60] = 0x01;
        rig.Journal.Clear(); rig.Write.Writes.Clear();

        var results = await rig.Writer.RestoreAsync(snap);

        Assert.DoesNotContain(rig.Write.Writes, w => w.Code == 0x60);
        Assert.Equal(0x01u, rig.Values[0x60]);   // input untouched
        var codes = rig.Write.Writes.Select(w => w.Code).ToList();
        Assert.True(codes.IndexOf(0x14) < codes.IndexOf(0x16), "preset must be restored before the gains it can move");
        Assert.True(codes.IndexOf(0x18) < codes.IndexOf(0x10), "gains before brightness");
        Assert.Equal(0x0Bu, rig.Values[0x14]);
        Assert.Equal(54u, rig.Values[0x16]);
        Assert.Equal(46u, rig.Values[0x18]);
        Assert.Equal(40u, rig.Values[0x10]);
        Assert.DoesNotContain(results, r => r.Feature == WritableFeature.InputSource && r.Status is FeatureWriteStatus.Applied);
        Assert.DoesNotContain("snapshot", rig.Journal);
    }

    [Fact]
    public void Only_the_writer_may_hold_the_native_write_api_and_it_exposes_a_single_method()
    {
        var holders = typeof(MonitorSettingsWriter).Assembly.GetTypes()
            .Where(t => t.GetConstructors().Any(c => c.GetParameters().Any(p => p.ParameterType == typeof(IMonitorWriteNativeApi))))
            .Select(t => t.Name).ToList();
        Assert.Equal(["MonitorSettingsWriter"], holders);
        Assert.Single(typeof(IMonitorWriteNativeApi).GetMethods());
    }

    // ---- Regression: the monitor rejected an sRGB preset write with I2C transmit error 0xC0262582 ----------------------

    private const string RealCaps = "(vcp(02 04 05 08 10 12 14(01 05 06 08 0B) 16 18 1A 52 60(01 11) 86(02 05) C8 C9 CC(01 02 03 04 05 06 07 09 0A 0B 0C 0D 0E 12 14 16 1E 24) B6 DF C6 DC(00 0B 0C 0D 0E 0F 10) D6(01 04) ED F8)prot(monitor)type(LCD)cmds(01 02 03 07 0C F3)mccs_ver(2.2)asset_eep(64)mpu_ver(1.00)model(22B30HM23)mswhql(1))";

    private static HardwareError I2c() => HardwareError.FromWin32("SetVCPFeature", unchecked((int)0xC0262582));

    [Fact]
    public async Task I2c_transmit_error_on_a_preset_write_is_a_device_bus_failure_and_is_never_retried()
    {
        var rig = new Rig(RealCaps);
        rig.Write.Error = I2c();

        var r = await rig.Writer.SetFeatureAsync(Aoc, WritableFeature.ColorPreset, 0x01, Confirm);   // the exact request that failed

        Assert.Equal(FeatureWriteStatus.WriteFailed, r.Status);
        Assert.Equal(WriteFailureKind.DeviceBus, r.FailureKind);
        Assert.Equal(unchecked((int)0xC0262582), r.Error!.Win32Code);
        Assert.Null(r.ReadBack);                              // nothing is claimed as verified
        Assert.Single(rig.Write.Writes);              // exactly one attempt: no retry against a NACKing monitor
        Assert.Equal(((byte)0x14, 1u), (rig.Write.Writes[0].Code, rig.Write.Writes[0].Value));   // sRGB is encoded as the plain value 0x01
        Assert.Equal(new[] { "snapshot", "write:14=1" }, rig.Journal);   // the snapshot was saved before the attempt
        Assert.Equal(0x0Bu, rig.Store.Saved.Single().Values.Single(v => v.Feature == WritableFeature.ColorPreset).Current);
    }

    [Fact]
    public async Task After_a_device_bus_failure_the_writer_reports_that_the_value_is_unchanged()
    {
        var rig = new Rig(RealCaps);
        rig.Write.Error = I2c();
        var r = await rig.Writer.SetFeatureAsync(Aoc, WritableFeature.ColorPreset, 0x01, Confirm);
        Assert.Equal(0x0Bu, r.Previous);
        Assert.Equal(0x0Bu, r.ValueAfterFailure);
        Assert.Equal(0x0Bu, rig.Values[0x14]);                // the monitor still holds User 1
    }

    [Fact]
    public async Task If_the_value_cannot_be_read_after_the_failure_the_result_says_unknown_not_unchanged()
    {
        var rig = new Rig(RealCaps);
        rig.Write.Error = I2c();
        rig.Write.Apply = null;
        // Reads before the write succeed; once the write was attempted the monitor no longer answers.
        rig.Api.Vcp[(500, 0x14)] = _ => rig.Journal.Contains("write:14=1")
            ? HardwareOperationResult.Failure<RawVcpReply>(HardwareError.FromWin32("GetVCPFeatureAndVCPFeatureReply", unchecked((int)0xC0262583)))
            : HardwareOperationResult.Success(new RawVcpReply(1, 0x0B, 0));
        var r = await rig.Writer.SetFeatureAsync(Aoc, WritableFeature.ColorPreset, 0x01, Confirm);
        Assert.Equal(FeatureWriteStatus.WriteFailed, r.Status);
        Assert.Null(r.ValueAfterFailure);
    }

    [Fact]
    public async Task A_non_bus_native_failure_is_classified_as_other()
    {
        var rig = new Rig(RealCaps);
        rig.Write.Error = HardwareError.FromWin32("SetVCPFeature", 5);
        var r = await rig.Writer.SetFeatureAsync(Aoc, WritableFeature.RedGain, 60);
        Assert.Equal(WriteFailureKind.Other, r.FailureKind);
    }

    [Fact]
    public async Task A_preset_write_without_user_confirmation_never_reaches_the_native_layer()
    {
        var rig = new Rig(RealCaps);
        var r = await rig.Writer.SetFeatureAsync(Aoc, WritableFeature.ColorPreset, 0x01);
        Assert.Equal(FeatureWriteStatus.Rejected, r.Status);
        Assert.Equal(WriteRejection.ConfirmationRequired, r.Rejection);
        Assert.Empty(rig.Write.Writes);
        Assert.Empty(rig.Store.Saved);
    }

    [Fact]
    public async Task A_preset_dry_run_works_without_confirmation_and_writes_nothing()
    {
        var rig = new Rig(RealCaps);
        var r = await rig.Writer.SetFeatureAsync(Aoc, WritableFeature.ColorPreset, 0x01, new WriteRequestOptions(DryRun: true));
        Assert.Equal(FeatureWriteStatus.DryRun, r.Status);
        Assert.Empty(rig.Write.Writes);
    }

    [Fact]
    public void The_real_capabilities_string_lists_exactly_the_presets_the_monitor_reported()
    {
        var caps = AocControlCenter.Core.Capabilities.CapabilitiesParser.Parse(RealCaps);
        var preset = caps.VcpFeatures.Single(f => f.Code == 0x14);
        Assert.Equal(new byte[] { 0x01, 0x05, 0x06, 0x08, 0x0B }, preset.Values!.Select(v => v.Value));
        Assert.Equal("22B30HM23", caps.Model);
        Assert.Empty(caps.Issues);
        Assert.Equal("sRGB", AocControlCenter.Core.Vcp.VcpInterpreter.DescribeValue(0x14, 0x01));
    }

    [Fact]
    public void The_device_bus_error_range_is_recognised()
    {
        foreach (var code in new uint[] { 0xC0262580, 0xC0262581, 0xC0262582, 0xC0262583 })
            Assert.True(HardwareError.FromWin32("x", unchecked((int)code)).IsDeviceBusFailure);
        Assert.False(HardwareError.FromWin32("x", unchecked((int)0xC026257F)).IsDeviceBusFailure);
        Assert.False(HardwareError.FromWin32("x", unchecked((int)0xC0262584)).IsDeviceBusFailure);
        Assert.False(HardwareError.FromWin32("x", 5).IsDeviceBusFailure);
        Assert.False(HardwareError.Other("x", "y").IsDeviceBusFailure);
    }

    [Fact]
    public async Task Restore_sets_the_preset_confirmation_because_restoring_is_an_explicit_user_action()
    {
        var rig = new Rig(RealCaps);
        await rig.Writer.SetFeatureAsync(Aoc, WritableFeature.RedGain, 60);
        var snap = rig.Store.Saved.Single();
        rig.Values[0x14] = 0x05;
        var results = await rig.Writer.RestoreAsync(snap);
        Assert.Equal(0x0Bu, rig.Values[0x14]);
        Assert.DoesNotContain(results, r => r.Rejection == WriteRejection.ConfirmationRequired);
    }
}

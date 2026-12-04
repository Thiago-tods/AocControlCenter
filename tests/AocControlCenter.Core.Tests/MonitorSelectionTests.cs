using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Results;
using AocControlCenter.Core.Vcp;
using AocControlCenter.Infrastructure.Settings;

namespace AocControlCenter.Core.Tests;

public class MonitorSelectionTests
{
    private static MonitorChoice Choice(int index, string hw = "AOC2203", string? device = null, string gdi = "", string? model = "22B30HM23", bool dup = false, bool indist = false) =>
        new()
        {
            Index = index, HardwareId = hw, DeviceId = device ?? $@"MONITOR\{hw}\{{x}}\000{index}", GdiDeviceName = gdi.Length > 0 ? gdi : $@"\\.\DISPLAY{index + 1}",
            Model = model, DuplicateHardwareId = dup, Indistinguishable = indist, DdcWorking = true,
        };

    private static SavedMonitor SavedOf(MonitorChoice c) => c.ToSaved();

    [Fact]
    public void A_lone_monitor_is_auto_selected_only_when_nothing_was_remembered()
    {
        var r = MonitorMatcher.Resolve([Choice(0)], saved: null);
        Assert.Equal(SelectionOutcome.AutoSelected, r.Outcome);
        Assert.Equal(0, r.Choice!.Index);
    }

    [Fact]
    public void Several_monitors_and_nothing_remembered_requires_the_user_to_choose_and_never_picks_the_first()
    {
        var r = MonitorMatcher.Resolve([Choice(0, "DEL4000"), Choice(1)], saved: null);
        Assert.Equal(SelectionOutcome.SelectionRequired, r.Outcome);
        Assert.Null(r.Choice);
    }

    [Fact]
    public void No_monitors_is_reported_as_such()
    {
        Assert.Equal(SelectionOutcome.NoMonitors, MonitorMatcher.Resolve([], null).Outcome);
        Assert.Equal(SelectionOutcome.NoMonitors, MonitorMatcher.Resolve([], SavedOf(Choice(0))).Outcome);
    }

    [Fact]
    public void A_remembered_monitor_is_found_by_identity_not_by_position()
    {
        var aoc = Choice(0);
        var saved = SavedOf(aoc);
        // After a reconnect the order changed and the AOC is now second.
        var r = MonitorMatcher.Resolve([Choice(0, "DEL4000"), aoc with { Index = 1 }], saved);
        Assert.Equal(SelectionOutcome.Matched, r.Outcome);
        Assert.Equal("AOC2203", r.Choice!.HardwareId);
        Assert.Equal(1, r.Choice.Index);
    }

    [Fact]
    public void Identity_survives_a_change_of_display_name()
    {
        var aoc = Choice(0, gdi: @"\\.\DISPLAY11");
        var r = MonitorMatcher.Resolve([aoc with { GdiDeviceName = @"\\.\DISPLAY3" }], SavedOf(aoc));
        Assert.Equal(SelectionOutcome.Matched, r.Outcome);
    }

    [Fact]
    public void A_missing_remembered_monitor_is_never_replaced_by_another_one()
    {
        var saved = SavedOf(Choice(0));
        var r = MonitorMatcher.Resolve([Choice(0, "DEL4000")], saved);
        Assert.Equal(SelectionOutcome.NotFound, r.Outcome);
        Assert.Null(r.Choice);
    }

    [Fact]
    public void The_same_hardware_id_with_another_device_instance_is_not_the_remembered_monitor()
    {
        var saved = SavedOf(Choice(0));
        var other = Choice(0, device: @"MONITOR\AOC2203\{y}\0009");
        Assert.Equal(SelectionOutcome.NotFound, MonitorMatcher.Resolve([other with { DuplicateHardwareId = false }], saved).Outcome);
    }

    [Fact]
    public void A_different_model_behind_the_same_hardware_id_is_a_mismatch()
    {
        var aoc = Choice(0);
        var r = MonitorMatcher.Resolve([aoc with { Model = "24B1" }], SavedOf(aoc));
        Assert.Equal(SelectionOutcome.ModelMismatch, r.Outcome);
        Assert.Null(r.Choice);
    }

    [Fact]
    public void Two_identical_monitors_with_one_identity_are_ambiguous_and_not_controllable()
    {
        var a = Choice(0, device: "SAME", indist: true, dup: true);
        var b = Choice(1, device: "SAME", indist: true, dup: true);
        Assert.Equal(SelectionOutcome.Ambiguous, MonitorMatcher.Resolve([a, b], SavedOf(a)).Outcome);
        Assert.Equal(SelectionOutcome.SelectionRequired, MonitorMatcher.Resolve([a, b], null).Outcome);
        Assert.False(a.IsSelectable);
    }

    [Fact]
    public void Two_monitors_with_the_same_hardware_id_but_different_instances_are_both_selectable_and_resolved_exactly()
    {
        var a = Choice(0, dup: true);
        var b = Choice(1, dup: true);
        Assert.True(a.IsSelectable && b.IsSelectable);
        Assert.NotEqual(a.Key, b.Key);
        var r = MonitorMatcher.Resolve([a, b], SavedOf(b));
        Assert.Equal(SelectionOutcome.Matched, r.Outcome);
        Assert.Equal(1, r.Choice!.Index);
    }

    [Fact]
    public void The_selector_carries_every_identity_field_so_the_writer_can_refuse_ambiguity()
    {
        var s = Choice(2, gdi: @"\\.\DISPLAY11").ToSelector();
        Assert.Equal("AOC2203", s.HardwareId);
        Assert.Equal(@"\\.\DISPLAY11", s.GdiDeviceName);
        Assert.NotNull(s.DeviceId);
        Assert.Null(s.Index);
    }

    [Theory]
    [InlineData("AOC2203", "AOC")]
    [InlineData("DEL4000", "Dell")]
    [InlineData("zzz1234", "ZZZ")]
    [InlineData("A", null)]
    [InlineData(null, null)]
    public void Manufacturer_comes_from_the_pnp_prefix(string? id, string? expected) =>
        Assert.Equal(expected, ManufacturerNames.FromHardwareId(id));

    [Theory]
    [InlineData(0L, DisplayOutputTechnology.VGA)]
    [InlineData(4L, DisplayOutputTechnology.DVI)]
    [InlineData(5L, DisplayOutputTechnology.HDMI)]
    [InlineData(10L, DisplayOutputTechnology.DisplayPort)]
    [InlineData(11L, DisplayOutputTechnology.DisplayPort)]
    [InlineData(-2147483648L, DisplayOutputTechnology.Internal)]
    [InlineData(-1L, DisplayOutputTechnology.Unknown)]
    [InlineData(99L, DisplayOutputTechnology.Other)]
    public void Connector_types_map_from_the_native_value(long native, DisplayOutputTechnology expected) =>
        Assert.Equal(expected, DisplayOutputTechnologies.FromNative(native));

    [Fact]
    public async Task Selected_monitor_round_trips_and_clearing_removes_the_file()
    {
        var path = Path.Combine(Path.GetTempPath(), "aoc-sel-" + Guid.NewGuid().ToString("N"), "selected-monitor.json");
        try
        {
            var store = new JsonSelectedMonitorStore(path);
            Assert.Null(await store.LoadAsync());
            var saved = new SavedMonitor("AOC2203", @"MONITOR\AOC2203\{x}\0000", "22B30HM23", @"\\.\DISPLAY11", "22B30HM23");
            await store.SaveAsync(saved);
            Assert.Equal(saved, await store.LoadAsync());
            Assert.False(File.Exists(path + ".tmp"));
            await store.SaveAsync(null);
            Assert.Null(await store.LoadAsync());
        }
        finally { try { Directory.Delete(Path.GetDirectoryName(path)!, true); } catch (DirectoryNotFoundException) { } }
    }

    [Fact]
    public async Task A_corrupt_selection_file_is_reported_not_silently_replaced()
    {
        var dir = Path.Combine(Path.GetTempPath(), "aoc-sel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "selected-monitor.json");
        try
        {
            await File.WriteAllTextAsync(path, "{ not json");
            await Assert.ThrowsAsync<InvalidDataException>(() => new JsonSelectedMonitorStore(path).LoadAsync());
            Assert.Equal("{ not json", await File.ReadAllTextAsync(path));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData(0x01, "sRGB")]
    [InlineData(0x05, "6500 K")]
    [InlineData(0x06, "7500 K")]
    [InlineData(0x0B, "User 1")]
    public void Known_preset_values_are_described_and_unknown_ones_are_not_invented(int value, string expected) =>
        Assert.Equal(expected, VcpInterpreter.DescribeValue(0x14, (byte)value));

    [Fact]
    public void Unknown_preset_and_input_codes_have_no_description()
    {
        Assert.Null(VcpInterpreter.DescribeValue(0x14, 0xEE));
        Assert.Null(VcpInterpreter.DescribeValue(0x60, 0xEE));
    }

    [Theory]
    [InlineData(0x0F, "DisplayPort-1")]
    [InlineData(0x11, "HDMI-1")]
    [InlineData(0x01, "VGA-1")]
    public void Input_values_are_described(int value, string expected) =>
        Assert.Equal(expected, VcpInterpreter.DescribeValue(0x60, (byte)value));

    [Fact]
    public void Discrete_features_report_the_low_byte_as_the_current_value()
    {
        var v = VcpInterpreter.Interpret(0x60, VcpFeatureKind.NonContinuous, 0x0100 | 0x11, 0, 0, out _);
        Assert.Equal("HDMI-1", v.Description);
    }
}

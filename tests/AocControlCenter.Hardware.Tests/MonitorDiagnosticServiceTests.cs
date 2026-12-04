using AocControlCenter.Core.Diagnostics;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Results;
using AocControlCenter.Core.Vcp;
using Microsoft.Extensions.Logging.Abstractions;

namespace AocControlCenter.Hardware.Tests;

public class MonitorDiagnosticServiceTests
{
    private static readonly DiagnosticOptions Fast = new() { RetryDelay = TimeSpan.Zero };
    private const string Caps = "(prot(monitor)type(LCD)vcp(10 12 60(0F 11) 62 DC)mccs_ver(2.2))";

    private static MonitorDiagnosticService Service(FakeNativeApi api, IDisplayDeviceProvider? d = null, DiagnosticOptions? o = null) =>
        new(api, d, NullLogger<MonitorDiagnosticService>.Instance, o ?? Fast);

    private static FakeNativeApi OneMonitor(string caps, out FakeNativeApi.FakeSet set)
    {
        var api = new FakeNativeApi();
        api.Displays.Add(FakeNativeApi.Display(100));
        set = new FakeNativeApi.FakeSet(new PhysicalMonitorRef(0, 500, "AOC 22B30HM2"));
        api.Sets[100] = set;
        api.Capabilities[500] = _ => HardwareOperationResult.Success(caps);
        return api;
    }

    private static HardwareOperationResult<RawVcpReply> Reply(uint cur, uint max, int type = 1) =>
        HardwareOperationResult.Success(new RawVcpReply(type, cur, max));

    [Fact]
    public async Task Happy_path_reads_only_supported_targets_and_disposes_once()
    {
        var api = OneMonitor(Caps, out var set);
        api.Vcp[(500, 0x10)] = _ => Reply(40, 100);
        api.Vcp[(500, 0x12)] = _ => Reply(50, 100);
        api.Vcp[(500, 0x60)] = _ => Reply(0x11, 0xFFFF);
        api.Vcp[(500, 0x62)] = _ => Reply(10, 100);

        var report = await Service(api).RunAsync();

        Assert.Equal(DiscoveryStatus.Completed, report.Status);
        Assert.Equal(1, set.DisposeCount);
        // 0x14, 0x16, 0x18, 0x1A are not in the capabilities string: must never be read.
        Assert.DoesNotContain(api.VcpReads, r => r.Code is 0x14 or 0x16 or 0x18 or 0x1A);
        Assert.Equal(new byte[] { 0x10, 0x12, 0x60, 0x62 }, api.VcpReads.Select(r => r.Code).Order());

        var f = report.Monitors[0].Features;
        var input = f.Single(x => x.Code == 0x60);
        Assert.Equal(VcpReadStatus.Readable, input.ReadStatus);
        Assert.Equal(VcpFeatureKind.NonContinuous, input.Kind);
        Assert.Equal("HDMI-1", input.Value!.Description);
        Assert.Equal(new byte[] { 0x0F, 0x11 }, input.SupportedValues.Select(v => v.Value));
        Assert.Equal(40.0, f.Single(x => x.Code == 0x10).Value!.Percent);
        Assert.Equal(FeatureSupport.Unsupported, f.Single(x => x.Code == 0x16).Support);
        Assert.Equal(VcpReadStatus.NotAttempted, f.Single(x => x.Code == 0x16).ReadStatus);
    }

    [Fact]
    public async Task Unknown_codes_in_capabilities_are_preserved_but_not_read()
    {
        var api = OneMonitor(Caps, out _);
        var report = await Service(api).RunAsync();
        var dc = report.Monitors[0].Features.Single(x => x.Code == 0xDC);
        Assert.False(dc.IsCataloged);
        Assert.Equal(FeatureSupport.Supported, dc.Support);
        Assert.Equal(VcpReadStatus.NotAttempted, dc.ReadStatus);
        Assert.DoesNotContain(api.VcpReads, r => r.Code == 0xDC);
    }

    [Fact]
    public async Task Read_failure_is_Failed_not_Unsupported_and_keeps_native_code()
    {
        var api = OneMonitor("(vcp(10))", out _);
        api.Vcp[(500, 0x10)] = _ => HardwareOperationResult.Failure<RawVcpReply>(HardwareError.FromWin32("GetVCPFeatureAndVCPFeatureReply", unchecked((int)0xC0262582)));

        var report = await Service(api).RunAsync();
        var f = report.Monitors[0].Features.Single(x => x.Code == 0x10);

        Assert.Equal(FeatureSupport.Supported, f.Support);
        Assert.Equal(VcpReadStatus.Failed, f.ReadStatus);
        Assert.Equal("0xC0262582", f.Error!.Win32CodeHex);
        Assert.Equal(3, f.ReadAttempts);
        Assert.Equal(DiscoveryStatus.Partial, report.Status);
    }

    [Fact]
    public async Task Read_is_retried_and_can_succeed()
    {
        var api = OneMonitor("(vcp(10))", out _);
        api.Vcp[(500, 0x10)] = n => n < 3
            ? HardwareOperationResult.Failure<RawVcpReply>(HardwareError.Other("x", "flaky"))
            : Reply(7, 100);
        var f = (await Service(api).RunAsync()).Monitors[0].Features.Single(x => x.Code == 0x10);
        Assert.Equal(VcpReadStatus.Readable, f.ReadStatus);
        Assert.Equal(3, f.ReadAttempts);
    }

    [Fact]
    public async Task Inconsistent_reply_is_Unreadable()
    {
        var api = OneMonitor("(vcp(10))", out _);
        api.Vcp[(500, 0x10)] = _ => Reply(500, 100);
        var f = (await Service(api).RunAsync()).Monitors[0].Features.Single(x => x.Code == 0x10);
        Assert.Equal(VcpReadStatus.Unreadable, f.ReadStatus);
    }

    [Fact]
    public async Task Capabilities_failure_leaves_support_Unknown_and_reads_nothing()
    {
        var api = OneMonitor(Caps, out var set);
        api.Capabilities[500] = _ => HardwareOperationResult.Failure<string>(HardwareError.FromWin32("GetCapabilitiesStringLength", 1784));

        var report = await Service(api).RunAsync();
        var m = report.Monitors[0];

        Assert.Equal(StepStatus.Failed, m.CapabilitiesQuery.Status);
        Assert.Equal(3, m.CapabilitiesQuery.Attempts);
        Assert.Equal(1784, m.CapabilitiesQuery.Error!.Win32Code);
        Assert.All(m.Features, f => Assert.Equal(FeatureSupport.Unknown, f.Support));
        Assert.Empty(api.VcpReads);
        Assert.Equal(1, set.DisposeCount);
        Assert.Equal(DiscoveryStatus.Partial, report.Status);
    }

    [Fact]
    public async Task Empty_capabilities_string_means_Unknown_not_Unsupported()
    {
        var api = OneMonitor("", out _);
        var m = (await Service(api).RunAsync()).Monitors[0];
        Assert.Equal(StepStatus.Succeeded, m.CapabilitiesQuery.Status);
        Assert.All(m.Features, f => Assert.Equal(FeatureSupport.Unknown, f.Support));
        Assert.Empty(api.VcpReads);
    }

    [Fact]
    public async Task Unavailable_native_api_reports_NotCompleted_without_fabricating_monitors()
    {
        var api = new FakeNativeApi { UnavailableReason = "not windows" };
        var report = await Service(api).RunAsync();
        Assert.Equal(DiscoveryStatus.NotCompleted, report.Status);
        Assert.Empty(report.Monitors);
        Assert.Contains("not windows", report.StatusMessage);
    }

    [Fact]
    public async Task Enumeration_failure_is_reported()
    {
        var api = new FakeNativeApi { EnumerationError = HardwareError.FromWin32("EnumDisplayMonitors", 5) };
        var report = await Service(api).RunAsync();
        Assert.Equal(DiscoveryStatus.NotCompleted, report.Status);
        Assert.Equal(5, report.Errors.Single().Win32Code);
    }

    [Fact]
    public async Task No_physical_monitors_is_NotCompleted()
    {
        var api = new FakeNativeApi();
        api.Displays.Add(FakeNativeApi.Display(100));
        var empty = new FakeNativeApi.FakeSet();
        api.Sets[100] = empty;
        var report = await Service(api).RunAsync();
        Assert.Equal(DiscoveryStatus.NotCompleted, report.Status);
        Assert.Equal(1, empty.DisposeCount);
    }

    [Fact]
    public async Task Partial_failure_one_display_fails_other_succeeds_and_all_sets_are_disposed()
    {
        var api = OneMonitor("(vcp(10))", out var good);
        api.Vcp[(500, 0x10)] = _ => Reply(1, 100);
        api.Displays.Add(FakeNativeApi.Display(200, @"\\.\DISPLAY2"));
        api.Sets[200] = new FakeNativeApi.FakeSet { Error = HardwareError.FromWin32("GetPhysicalMonitorsFromHMONITOR", 6) };
        api.Displays.Add(FakeNativeApi.Display(300, @"\\.\DISPLAY3"));
        var second = new FakeNativeApi.FakeSet(new PhysicalMonitorRef(0, 600, "Second"), new PhysicalMonitorRef(1, 601, "Third"));
        api.Sets[300] = second;
        api.Capabilities[600] = _ => HardwareOperationResult.Success("(vcp(10))");
        api.Capabilities[601] = _ => HardwareOperationResult.Failure<string>(HardwareError.Other("x", "dead"));
        api.Vcp[(600, 0x10)] = _ => Reply(2, 100);

        var report = await Service(api).RunAsync();

        Assert.Equal(DiscoveryStatus.Partial, report.Status);
        Assert.Equal(3, report.PhysicalMonitorCount);
        Assert.Equal(new[] { 0, 1, 2 }, report.Monitors.Select(m => m.Device.Index));
        Assert.Contains(report.Errors, e => e.Win32Code == 6);
        Assert.Equal(1, good.DisposeCount);
        Assert.Equal(1, second.DisposeCount);
    }

    [Fact]
    public async Task Destroy_error_is_reported()
    {
        var api = OneMonitor("(vcp(10))", out var set);
        api.Vcp[(500, 0x10)] = _ => Reply(1, 100);
        set.DestroyError = HardwareError.FromWin32("DestroyPhysicalMonitors", 6);
        var report = await Service(api).RunAsync();
        Assert.Contains(report.Errors, e => e.Operation == "DestroyPhysicalMonitors");
        Assert.Equal(DiscoveryStatus.Partial, report.Status);
    }

    [Fact]
    public async Task Cancellation_still_disposes_handles()
    {
        var api = OneMonitor(Caps, out var set);
        using var cts = new CancellationTokenSource();
        api.Capabilities[500] = _ => { cts.Cancel(); return HardwareOperationResult.Success(Caps); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service(api).RunAsync(cts.Token));
        Assert.Equal(1, set.DisposeCount);
    }

    [Fact]
    public async Task Display_association_is_exact_for_single_monitor_and_uses_pnp_hardware_id()
    {
        var api = OneMonitor("(vcp(10))", out _);
        var provider = new FakeDisplayProvider([
            new DisplayAdapterInfo(@"\\.\DISPLAY1", "Adapter X", true,
                [new DisplayMonitorInfo(@"\\.\DISPLAY1\Monitor0", "Generic PnP Monitor", @"MONITOR\ABC1234\{guid}\0001", "key")]),
        ]);
        api.Vcp[(500, 0x10)] = _ => Reply(1, 100);

        var d = (await Service(api, provider).RunAsync()).Monitors[0].Device;

        Assert.Equal(AssociationMethod.Exact, d.Display.Method);
        Assert.Equal("ABC1234", d.Identity.HardwareId);
        Assert.Equal("Adapter X", d.Display.AdapterDescription);
        Assert.Equal("AOC 22B30HM2", d.Identity.PhysicalDescription);
    }

    [Fact]
    public async Task Display_provider_failure_does_not_stop_discovery()
    {
        var api = OneMonitor("(vcp(10))", out _);
        api.Vcp[(500, 0x10)] = _ => Reply(1, 100);
        var report = await Service(api, new FakeDisplayProvider(error: HardwareError.Other("EnumDisplayDevices", "boom"))).RunAsync();
        Assert.Single(report.Monitors);
        Assert.Equal(AssociationMethod.None, report.Monitors[0].Device.Display.Method);
        Assert.Contains(report.Errors, e => e.Operation == "EnumDisplayDevices");
    }

    [Theory]
    [InlineData(@"MONITOR\AOC2230\{4d36}\0001", "AOC2230")]
    [InlineData("nobackslash", null)]
    [InlineData(null, null)]
    public void Hardware_id_extraction(string? id, string? expected) =>
        Assert.Equal(expected, MonitorDiagnosticService.ExtractHardwareId(id));
}

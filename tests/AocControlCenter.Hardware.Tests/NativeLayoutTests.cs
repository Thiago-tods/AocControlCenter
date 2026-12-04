using System.Reflection;
using System.Runtime.InteropServices;
using AocControlCenter.Hardware;
using AocControlCenter.Hardware.Native;

namespace AocControlCenter.Hardware.Tests;

public class NativeLayoutTests
{
    [Fact]
    public void Physical_monitor_struct_matches_sdk_packed_layout()
    {
        // HANDLE + WCHAR[128] with 1-byte packing.
        Assert.Equal(nint.Size + 256, Marshal.SizeOf<NativeMethods.PHYSICAL_MONITOR>());
    }

    [Fact]
    public void Monitor_info_struct_matches_sdk_layout()
    {
        // cbSize + 2*RECT + dwFlags + WCHAR[32] = 4 + 32 + 4 + 64
        Assert.Equal(104, Marshal.SizeOf<NativeMethods.MONITORINFOEX>());
    }

    [Fact]
    public void Native_surface_has_no_write_entry_points()
    {
        var names = typeof(NativeMethods).GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            .Select(m => m.Name).ToArray();
        string[] forbidden = ["SetVCPFeature", "SaveCurrentSettings", "SetMonitorBrightness", "SetMonitorContrast",
            "SetMonitorColorTemperature", "SetMonitorRedGreenOrBlueGain", "RestoreMonitorFactoryDefaults",
            "ChangeDisplaySettings", "ChangeDisplaySettingsEx", "SetDisplayConfig"];
        Assert.Empty(names.Intersect(forbidden, StringComparer.OrdinalIgnoreCase));
        Assert.Contains("GetVCPFeatureAndVCPFeatureReply", names);
    }

    [Fact]
    public void Native_api_interface_exposes_no_write_methods()
    {
        var names = typeof(IMonitorNativeApi).GetMethods().Select(m => m.Name);
        Assert.DoesNotContain(names, n => n.StartsWith("Set", StringComparison.OrdinalIgnoreCase) || n.Contains("Write", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Empty_physical_monitor_set_disposes_without_native_call_and_guards_access()
    {
        var set = new PhysicalMonitorSet([]);
        Assert.Empty(set.Monitors);
        set.Dispose();
        set.Dispose(); // idempotent
        Assert.Null(set.DestroyError);
        Assert.Throws<ObjectDisposedException>(() => set.Monitors);
    }

    [Fact]
    public void Real_api_reports_availability_consistently_with_os()
    {
        var api = new Win32MonitorNativeApi();
        Assert.Equal(OperatingSystem.IsWindows(), api.UnavailableReason is null);
    }
}

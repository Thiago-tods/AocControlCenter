using System.Reflection;
using System.Runtime.InteropServices;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Windows;

namespace AocControlCenter.Hardware.Tests;

/// <summary>Sprint 3 reads Windows display modes but must never change them.</summary>
public class DisplayModeSafetyTests
{
    private sealed class OneDisplay : Core.Diagnostics.IDisplayDeviceProvider
    {
        public Core.Results.HardwareOperationResult<IReadOnlyList<DisplayAdapterInfo>> GetDisplays() =>
            Core.Results.HardwareOperationResult.Success<IReadOnlyList<DisplayAdapterInfo>>([]);
    }

    [Fact]
    public void Devmode_layout_matches_the_windows_x64_size()
    {
        // DEVMODEW is 220 bytes; a wrong layout would make EnumDisplaySettings return garbage or fail.
        Assert.Equal(220, WindowsDisplayModeProvider.NativeStructSize);
    }

    [Fact]
    public void Windows_assembly_has_exactly_one_display_write_import_and_it_is_isolated()
    {
        string[] neverAllowed = ["SetDisplayConfig", "SetDisplayAutoRotationPreferences", "DisplayConfigSetDeviceInfo"];
        var flags = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        var types = typeof(WindowsDisplayModeProvider).Assembly.GetTypes();
        var imports = types.SelectMany(t => t.GetMethods(flags).Select(m => (Type: t, Attr: m.GetCustomAttribute<DllImportAttribute>())))
            .Where(x => x.Attr is not null).Select(x => (x.Type, Entry: x.Attr!.EntryPoint ?? "")).ToList();
        Assert.Contains(imports, x => x.Entry.StartsWith("EnumDisplaySettings", StringComparison.Ordinal));
        foreach (var name in neverAllowed)
            Assert.DoesNotContain(imports, x => x.Entry.Contains(name, StringComparison.OrdinalIgnoreCase));

        // ChangeDisplaySettingsEx is the only display-changing function: one import, in the dedicated write class.
        var writers = imports.Where(x => x.Entry.Contains("ChangeDisplaySettings", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.Single(writers);
        Assert.Equal("NativeDisplayWriteMethods", writers[0].Type.Name);

        // No other type declares a method with a write-like name.
        var names = types.Where(t => t.Name != "NativeDisplayWriteMethods")
            .SelectMany(t => t.GetMethods(flags)).Select(m => m.Name);
        foreach (var name in neverAllowed.Append("ChangeDisplaySettings"))
            Assert.DoesNotContain(names, n => n.Contains(name, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Provider_with_no_displays_returns_an_empty_success_and_does_not_throw()
    {
        var result = new WindowsDisplayModeProvider(new OneDisplay()).GetCurrentModes();
        Assert.True(result.IsSuccess);
    }

    [RequiresHardwareFact]
    public void Real_display_modes_are_readable_and_plausible()
    {
        var provider = new WindowsDisplayModeProvider(new WindowsDisplayDeviceProvider());
        var result = provider.GetCurrentModes();
        Assert.True(result.IsSuccess, result.IsSuccess ? "" : result.Error.ToString());
        Assert.NotEmpty(result.Value!);
        foreach (var m in result.Value!)
        {
            Assert.True(m.Width >= 640 && m.Height >= 480);
            Assert.InRange(m.RefreshRateHz, 0, 1000);
            Assert.StartsWith(@"\\.\DISPLAY", m.GdiDeviceName);
        }
    }
}

using System.Reflection;
using AocControlCenter.Hardware;
using AocControlCenter.Hardware.Native;

namespace AocControlCenter.Hardware.Tests;

/// <summary>Structural guarantees about where writes can happen.</summary>
public class WriteSafetyTests
{
    [Fact]
    public void Exactly_one_native_write_entry_point_exists()
    {
        var methods = typeof(NativeWriteMethods).GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly);
        Assert.Equal(["SetVCPFeature"], methods.Select(m => m.Name));
    }

    [Fact]
    public void Write_interface_has_a_single_method()
    {
        Assert.Equal(["SetVcpFeature"], typeof(IMonitorWriteNativeApi).GetMethods().Select(m => m.Name));
    }

    [Fact]
    public void Read_only_diagnostic_service_cannot_receive_a_write_api()
    {
        var ctor = typeof(MonitorDiagnosticService).GetConstructors().Single();
        Assert.DoesNotContain(ctor.GetParameters(), p => p.ParameterType == typeof(IMonitorWriteNativeApi));
        Assert.DoesNotContain(typeof(MonitorDiagnosticService).GetFields(BindingFlags.Instance | BindingFlags.NonPublic),
            f => f.FieldType == typeof(IMonitorWriteNativeApi));
    }

    [Fact]
    public void Only_the_settings_writer_depends_on_the_write_api()
    {
        var users = typeof(IMonitorWriteNativeApi).Assembly.GetTypes()
            .Where(t => t != typeof(Win32MonitorWriteApi) && t != typeof(IMonitorWriteNativeApi))
            .Where(t => t.GetFields(BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
                .Any(f => f.FieldType == typeof(IMonitorWriteNativeApi)))
            .Select(t => t.Name);
        Assert.Equal([nameof(MonitorSettingsWriter)], users);
    }
}

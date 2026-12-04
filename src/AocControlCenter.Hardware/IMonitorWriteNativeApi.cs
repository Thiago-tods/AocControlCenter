using System.Runtime.InteropServices;
using AocControlCenter.Core.Results;
using AocControlCenter.Hardware.Native;

namespace AocControlCenter.Hardware;

/// <summary>The single native write operation. Used only by <see cref="MonitorSettingsWriter"/>.</summary>
public interface IMonitorWriteNativeApi
{
    /// <summary>Writes one VCP value. Returns null on success, otherwise the error.</summary>
    HardwareError? SetVcpFeature(nint physicalMonitor, byte code, uint value);
}

/// <summary>Real implementation over <c>SetVCPFeature</c>.</summary>
public sealed class Win32MonitorWriteApi : IMonitorWriteNativeApi
{
    /// <inheritdoc />
    public HardwareError? SetVcpFeature(nint physicalMonitor, byte code, uint value) =>
        NativeWriteMethods.SetVCPFeature(physicalMonitor, code, value)
            ? null
            : HardwareError.FromWin32("SetVCPFeature", Marshal.GetLastWin32Error());
}

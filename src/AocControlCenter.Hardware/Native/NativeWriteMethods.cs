using System.Runtime.InteropServices;

namespace AocControlCenter.Hardware.Native;

/// <summary>
/// The only native write entry point: <c>SetVCPFeature</c>. Kept apart from the read-only
/// <see cref="NativeMethods"/> so the read path can be proven free of writes. A test pins this class to exactly one method.
/// </summary>
internal static class NativeWriteMethods
{
    [DllImport("dxva2.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetVCPFeature(nint hMonitor, byte bVCPCode, uint dwNewValue);
}

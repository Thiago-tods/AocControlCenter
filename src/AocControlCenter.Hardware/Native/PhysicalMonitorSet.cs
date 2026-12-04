using AocControlCenter.Core.Results;

namespace AocControlCenter.Hardware.Native;

/// <summary>
/// Owns a <c>PHYSICAL_MONITOR[]</c> obtained from <c>GetPhysicalMonitorsFromHMONITOR</c>.
/// <see cref="Dispose"/> calls <c>DestroyPhysicalMonitors</c> exactly once; later calls (including the finalizer) do nothing.
/// </summary>
internal sealed class PhysicalMonitorSet : IPhysicalMonitorSet
{
    private readonly NativeMethods.PHYSICAL_MONITOR[] _native;
    private readonly PhysicalMonitorRef[] _refs;
    private int _disposed;

    public PhysicalMonitorSet(NativeMethods.PHYSICAL_MONITOR[] native)
    {
        _native = native;
        _refs = native.Select((m, i) => new PhysicalMonitorRef(i, m.hPhysicalMonitor, m.szPhysicalMonitorDescription ?? "")).ToArray();
    }

    public IReadOnlyList<PhysicalMonitorRef> Monitors =>
        Volatile.Read(ref _disposed) == 0 ? _refs : throw new ObjectDisposedException(nameof(PhysicalMonitorSet));

    public HardwareError? DestroyError { get; private set; }

    public void Dispose()
    {
        Release();
        GC.SuppressFinalize(this);
    }

    ~PhysicalMonitorSet() => Release();

    private void Release()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (_native.Length == 0) return;

        if (!NativeMethods.DestroyPhysicalMonitors((uint)_native.Length, _native))
            DestroyError = HardwareError.FromWin32("DestroyPhysicalMonitors", System.Runtime.InteropServices.Marshal.GetLastWin32Error());
    }
}

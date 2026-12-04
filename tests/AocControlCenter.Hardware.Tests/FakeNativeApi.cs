using AocControlCenter.Core.Diagnostics;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Results;
using AocControlCenter.Hardware;

namespace AocControlCenter.Hardware.Tests;

/// <summary>Scriptable fake of the read-only native API. Records every call.</summary>
internal sealed class FakeNativeApi : IMonitorNativeApi
{
    public string? UnavailableReason { get; set; }
    public HardwareError? EnumerationError { get; set; }
    public List<DisplayMonitorEntry> Displays { get; } = [];
    public Dictionary<nint, FakeSet> Sets { get; } = [];
    public Dictionary<nint, Func<int, HardwareOperationResult<string>>> Capabilities { get; } = [];
    public Dictionary<(nint, byte), Func<int, HardwareOperationResult<RawVcpReply>>> Vcp { get; } = [];

    public List<(nint Handle, byte Code)> VcpReads { get; } = [];
    public Dictionary<nint, int> CapabilityCalls { get; } = [];

    public HardwareOperationResult<IReadOnlyList<DisplayMonitorEntry>> EnumerateDisplayMonitors() =>
        EnumerationError is { } e
            ? HardwareOperationResult.Failure<IReadOnlyList<DisplayMonitorEntry>>(e)
            : HardwareOperationResult.Success<IReadOnlyList<DisplayMonitorEntry>>(Displays);

    public HardwareOperationResult<IPhysicalMonitorSet> GetPhysicalMonitors(nint hMonitor) =>
        Sets.TryGetValue(hMonitor, out var s) && s.Reopen()
            ? s.Error is { } e ? HardwareOperationResult.Failure<IPhysicalMonitorSet>(e) : HardwareOperationResult.Success<IPhysicalMonitorSet>(s)
            : HardwareOperationResult.Failure<IPhysicalMonitorSet>(HardwareError.Other("GetPhysicalMonitors", "unknown handle"));

    public HardwareOperationResult<string> GetCapabilitiesString(nint h)
    {
        CapabilityCalls[h] = CapabilityCalls.GetValueOrDefault(h) + 1;
        return Capabilities[h](CapabilityCalls[h]);
    }

    public HardwareOperationResult<RawVcpReply> GetVcpFeature(nint h, byte code)
    {
        VcpReads.Add((h, code));
        var attempt = VcpReads.Count(r => r == (h, code));
        return Vcp.TryGetValue((h, code), out var f)
            ? f(attempt)
            : HardwareOperationResult.Failure<RawVcpReply>(HardwareError.Other("GetVCPFeatureAndVCPFeatureReply", "no script"));
    }

    public sealed class FakeSet(params PhysicalMonitorRef[] monitors) : IPhysicalMonitorSet
    {
        private bool _disposed;
        /// <summary>Total disposals across all opens. Each open must be disposed exactly once.</summary>
        public int DisposeCount { get; private set; }
        public int OpenCount { get; private set; }
        public HardwareError? Error { get; set; }
        public IReadOnlyList<PhysicalMonitorRef> Monitors => _disposed ? throw new ObjectDisposedException("fake") : monitors;
        public HardwareError? DestroyError { get; set; }
        /// <summary>Models the real API returning a fresh handle set per call.</summary>
        public bool Reopen() { _disposed = false; OpenCount++; return true; }
        public void Dispose()
        {
            if (_disposed) throw new InvalidOperationException("Double dispose of a physical monitor set.");
            _disposed = true;
            DisposeCount++;
        }
    }

    public static DisplayMonitorEntry Display(nint h, string name = @"\\.\DISPLAY1") =>
        new(h, name, new ScreenRect(0, 0, 1920, 1080), new ScreenRect(0, 0, 1920, 1040), true, null);
}

internal sealed class FakeDisplayProvider(IReadOnlyList<DisplayAdapterInfo>? list = null, HardwareError? error = null) : IDisplayDeviceProvider
{
    public HardwareOperationResult<IReadOnlyList<DisplayAdapterInfo>> GetDisplays() =>
        error is not null ? HardwareOperationResult.Failure<IReadOnlyList<DisplayAdapterInfo>>(error)
        : HardwareOperationResult.Success(list ?? []);
}


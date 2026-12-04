using System.Runtime.InteropServices;
using AocControlCenter.Core.Capabilities;
using AocControlCenter.Core.Diagnostics;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Results;
using AocControlCenter.Core.Vcp;
using Microsoft.Extensions.Logging;

namespace AocControlCenter.Hardware;

/// <summary>
/// Read-only monitor discovery: enumerates physical monitors, fetches DDC/CI capabilities, and reads the
/// diagnostic target features that the capabilities string reports as supported.
/// Uses only <see cref="IMonitorNativeApi"/>, which has no write operations.
/// </summary>
public sealed class MonitorDiagnosticService : IMonitorDiagnosticService
{
    private readonly IMonitorNativeApi _native;
    private readonly IDisplayDeviceProvider? _displays;
    private readonly ILogger<MonitorDiagnosticService> _log;
    private readonly DiagnosticOptions _options;
    private readonly TimeProvider _time;

    /// <summary>Creates the service.</summary>
    /// <param name="native">Native API (real or fake).</param>
    /// <param name="displays">Optional provider of Windows display-device records for association.</param>
    /// <param name="log">Logger.</param>
    /// <param name="options">Options; defaults are used when null.</param>
    /// <param name="timeProvider">Clock; the system clock is used when null.</param>
    public MonitorDiagnosticService(
        IMonitorNativeApi native,
        IDisplayDeviceProvider? displays,
        ILogger<MonitorDiagnosticService> log,
        DiagnosticOptions? options = null,
        TimeProvider? timeProvider = null)
    {
        _native = native ?? throw new ArgumentNullException(nameof(native));
        _displays = displays;
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _options = options ?? new DiagnosticOptions();
        _time = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public Task<DiscoveryReport> RunAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => Run(cancellationToken), cancellationToken);

    private DiscoveryReport Run(CancellationToken ct)
    {
        var started = _time.GetUtcNow();
        var machine = new MachineInfo(
            RuntimeInformation.OSDescription, RuntimeInformation.ProcessArchitecture.ToString(), RuntimeInformation.FrameworkDescription);
        var errors = new List<HardwareError>();
        var monitors = new List<MonitorDiagnosticResult>();
        IReadOnlyList<DisplayAdapterInfo> windowsDisplays = [];
        var hmonitorCount = 0;

        DiscoveryReport Finish(DiscoveryStatus status, string message) => new()
        {
            StartedAtUtc = started,
            CompletedAtUtc = _time.GetUtcNow(),
            Status = status,
            StatusMessage = message,
            Machine = machine,
            DisplayMonitorCount = hmonitorCount,
            PhysicalMonitorCount = monitors.Count,
            WindowsDisplays = windowsDisplays,
            Monitors = monitors,
            Errors = errors,
        };

        _log.LogInformation("Discovery started (read-only) on {OS} {Arch}", machine.OperatingSystem, machine.ProcessArchitecture);

        if (_native.UnavailableReason is { } reason)
        {
            _log.LogError("Hardware access unavailable: {Reason}", reason);
            errors.Add(HardwareError.Other("Initialization", reason));
            return Finish(DiscoveryStatus.NotCompleted, $"Hardware access unavailable: {reason}");
        }

        if (_displays is not null)
        {
            var d = _displays.GetDisplays();
            if (d.TryGetValue(out var list, out var derr))
            {
                windowsDisplays = list;
                _log.LogInformation("Windows reports {Count} display device(s)", list.Count);
            }
            else
            {
                errors.Add(derr!);
                _log.LogWarning("Display device enumeration failed: {Error}", derr);
            }
        }

        var enumeration = _native.EnumerateDisplayMonitors();
        if (!enumeration.TryGetValue(out var entries, out var enumError))
        {
            errors.Add(enumError!);
            _log.LogError("EnumDisplayMonitors failed: {Error}", enumError);
            return Finish(DiscoveryStatus.NotCompleted, $"Display monitor enumeration failed: {enumError}");
        }

        hmonitorCount = entries.Count;
        _log.LogInformation("Enumerated {Count} display monitor(s) (HMONITOR)", entries.Count);
        var anyPartial = false;

        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.InfoError is not null)
            {
                errors.Add(entry.InfoError);
                anyPartial = true;
                _log.LogWarning("GetMonitorInfo failed for HMONITOR 0x{Handle:X}: {Error}", entry.Handle, entry.InfoError);
            }

            var setResult = _native.GetPhysicalMonitors(entry.Handle);
            if (!setResult.TryGetValue(out var set, out var setError))
            {
                errors.Add(setError!);
                anyPartial = true;
                _log.LogWarning("Physical monitors unavailable for {Display}: {Error}", entry.GdiDeviceName, setError);
                continue;
            }

            // The set owns the native handles; it is disposed exactly once, on every path, right here.
            try
            {
                var physical = set.Monitors;
                _log.LogInformation("{Display}: {Count} physical monitor(s)", entry.GdiDeviceName ?? "<unknown display>", physical.Count);
                foreach (var pm in physical)
                {
                    var result = Inspect(entry, pm, physical.Count, monitors.Count, windowsDisplays, ct);
                    monitors.Add(result);
                    if (result.CapabilitiesQuery.Status != StepStatus.Succeeded ||
                        result.Features.Any(f => f.ReadStatus is VcpReadStatus.Failed or VcpReadStatus.Unreadable))
                        anyPartial = true;
                }
            }
            finally
            {
                set.Dispose();
                if (set.DestroyError is { } destroyError)
                {
                    errors.Add(destroyError);
                    anyPartial = true;
                    _log.LogError("Releasing physical monitor handles failed: {Error}", destroyError);
                }
            }
        }

        if (monitors.Count == 0)
        {
            const string msg = "No physical monitors were exposed through the Monitor Configuration API.";
            _log.LogWarning(msg);
            return Finish(DiscoveryStatus.NotCompleted, msg);
        }

        var status = anyPartial || errors.Count > 0 ? DiscoveryStatus.Partial : DiscoveryStatus.Completed;
        _log.LogInformation("Discovery finished: {Status}, {Count} physical monitor(s)", status, monitors.Count);
        return Finish(status, status == DiscoveryStatus.Completed
            ? "All steps succeeded for every monitor."
            : "Discovery finished with failures; see per-monitor results and errors.");
    }

    private MonitorDiagnosticResult Inspect(
        DisplayMonitorEntry display, PhysicalMonitorRef pm, int physicalCountOnDisplay, int index,
        IReadOnlyList<DisplayAdapterInfo> windowsDisplays, CancellationToken ct)
    {
        var started = _time.GetUtcNow();
        var device = BuildDevice(display, pm, physicalCountOnDisplay, index, windowsDisplays);
        _log.LogInformation("Inspecting monitor #{Index} '{Description}' on {Display}", index, pm.Description, display.GdiDeviceName);

        var query = QueryCapabilities(pm.Handle, index, ct);
        var features = BuildFeatures(pm.Handle, index, query.Capabilities, ct);

        return new MonitorDiagnosticResult
        {
            Device = device,
            StartedAtUtc = started,
            CompletedAtUtc = _time.GetUtcNow(),
            CapabilitiesQuery = query,
            Features = features,
        };
    }

    internal static MonitorDevice BuildDevice(
        DisplayMonitorEntry display, PhysicalMonitorRef pm, int countOnDisplay, int index,
        IReadOnlyList<DisplayAdapterInfo> windowsDisplays)
    {
        var adapter = display.GdiDeviceName is null ? null
            : windowsDisplays.FirstOrDefault(a => string.Equals(a.DeviceName, display.GdiDeviceName, StringComparison.OrdinalIgnoreCase));

        DisplayMonitorInfo? record = null;
        var method = AssociationMethod.None;
        if (adapter is not null && pm.Index < adapter.Monitors.Count)
        {
            record = adapter.Monitors[pm.Index];
            method = adapter.Monitors.Count == 1 && countOnDisplay == 1 ? AssociationMethod.Exact : AssociationMethod.IndexBestEffort;
        }

        return new MonitorDevice
        {
            Index = index,
            Identity = new MonitorIdentity
            {
                PhysicalDescription = pm.Description,
                DeviceString = record?.DeviceString,
                DeviceId = record?.DeviceId,
                DeviceKey = record?.DeviceKey,
                HardwareId = ExtractHardwareId(record?.DeviceId),
            },
            Display = new DisplayAssociation
            {
                GdiDeviceName = display.GdiDeviceName,
                Bounds = display.Bounds,
                WorkArea = display.WorkArea,
                IsPrimary = display.IsPrimary,
                AdapterDescription = adapter?.AdapterDescription,
                PhysicalIndexOnDisplay = pm.Index,
                PhysicalCountOnDisplay = countOnDisplay,
                Method = method,
            },
        };
    }

    /// <summary>Extracts <c>XXX1234</c> from <c>MONITOR\XXX1234\{guid}\0001</c>.</summary>
    internal static string? ExtractHardwareId(string? deviceId)
    {
        var parts = deviceId?.Split('\\');
        return parts is { Length: >= 2 } && parts[1].Length > 0 ? parts[1] : null;
    }

    private CapabilitiesQuery QueryCapabilities(nint handle, int index, CancellationToken ct)
    {
        HardwareError? lastError = null;
        var attempts = Math.Max(1, _options.CapabilitiesAttempts);
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            var r = _native.GetCapabilitiesString(handle);
            if (r.TryGetValue(out var raw, out var error))
            {
                var caps = CapabilitiesParser.Parse(raw);
                _log.LogInformation("Monitor #{Index}: capabilities fetched on attempt {Attempt}, {Length} chars, {Count} VCP code(s), {Issues} parse issue(s)",
                    index, attempt, raw.Length, caps.VcpFeatures.Count, caps.Issues.Count);
                foreach (var issue in caps.Issues)
                    _log.LogWarning("Monitor #{Index}: capabilities parse issue: {Issue}", index, issue);
                return new CapabilitiesQuery { Status = StepStatus.Succeeded, Attempts = attempt, Capabilities = caps };
            }

            lastError = error;
            _log.LogWarning("Monitor #{Index}: capabilities attempt {Attempt}/{Max} failed: {Error}", index, attempt, attempts, error);
            if (attempt < attempts) Delay(ct);
        }
        return new CapabilitiesQuery { Status = StepStatus.Failed, Attempts = attempts, Error = lastError };
    }

    private List<VcpFeature> BuildFeatures(nint handle, int index, MonitorCapabilities? caps, CancellationToken ct)
    {
        var features = new List<VcpFeature>();

        foreach (var target in VcpCatalog.DiagnosticTargets)
        {
            ct.ThrowIfCancellationRequested();
            var support = caps?.GetSupport(target.Code) ?? FeatureSupport.Unknown;
            var listed = caps?.FindFeature(target.Code);
            var supported = DescribeValues(target.Code, listed);
            var kind = supported.Count > 0 ? VcpFeatureKind.NonContinuous : target.Kind;

            if (support != FeatureSupport.Supported)
            {
                features.Add(new VcpFeature
                {
                    Code = target.Code, Name = target.Name, IsCataloged = true, Support = support,
                    ReadStatus = VcpReadStatus.NotAttempted, Kind = kind,
                    Note = support == FeatureSupport.Unsupported
                        ? "Not listed in the monitor's capabilities string; not read."
                        : "Support unknown because no usable capabilities string was obtained; not read.",
                });
                continue;
            }

            features.Add(ReadFeature(handle, index, target, kind, supported, ct));
        }

        if (caps is not null)
        {
            foreach (var f in caps.VcpFeatures.Where(f => VcpCatalog.Find(f.Code) is null))
            {
                var values = DescribeValues(f.Code, f);
                features.Add(new VcpFeature
                {
                    Code = f.Code, Name = "Unknown", IsCataloged = false, Support = FeatureSupport.Supported,
                    ReadStatus = VcpReadStatus.NotAttempted,
                    Kind = values.Count > 0 ? VcpFeatureKind.NonContinuous : VcpFeatureKind.Unknown,
                    SupportedValues = values,
                    Note = "Listed by the monitor but not a diagnostic target; preserved, not read.",
                });
            }
        }

        features.Sort((a, b) => a.Code.CompareTo(b.Code));
        return features;
    }

    private static List<VcpSupportedValue> DescribeValues(byte code, CapabilityFeature? listed) =>
        listed?.Values?.Select(v => new VcpSupportedValue(v.Value, VcpInterpreter.DescribeValue(code, v.Value))).ToList() ?? [];

    private VcpFeature ReadFeature(
        nint handle, int index, VcpCatalogEntry target, VcpFeatureKind kind,
        List<VcpSupportedValue> supportedValues, CancellationToken ct)
    {
        HardwareError? lastError = null;
        var attempts = Math.Max(1, _options.ReadAttempts);
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            var r = _native.GetVcpFeature(handle, target.Code);
            if (r.TryGetValue(out var reply, out var error))
            {
                var value = VcpInterpreter.Interpret(target.Code, kind, reply.Current, reply.Maximum, reply.NativeType, out var inconsistency);
                if (inconsistency is not null)
                {
                    _log.LogWarning("Monitor #{Index}: VCP 0x{Code:X2} returned inconsistent data: {Detail}", index, target.Code, inconsistency);
                    return Feature(VcpReadStatus.Unreadable, value, null, attempt, $"Inconsistent data not trusted: {inconsistency}.");
                }
                _log.LogInformation("Monitor #{Index}: VCP 0x{Code:X2} ({Name}) = {Current} (max {Max}) on attempt {Attempt}",
                    index, target.Code, target.Name, value.Current, value.Maximum, attempt);
                return Feature(VcpReadStatus.Readable, value, null, attempt, null);
            }

            lastError = error;
            _log.LogWarning("Monitor #{Index}: VCP 0x{Code:X2} read attempt {Attempt}/{Max} failed: {Error}", index, target.Code, attempt, attempts, error);
            if (attempt < attempts) Delay(ct);
        }
        return Feature(VcpReadStatus.Failed, null, lastError, attempts,
            "The monitor lists this feature but the read call failed. This does not mean the feature is unsupported.");

        VcpFeature Feature(VcpReadStatus status, VcpFeatureValue? value, HardwareError? error, int attempts, string? note) => new()
        {
            Code = target.Code, Name = target.Name, IsCataloged = true, Support = FeatureSupport.Supported,
            ReadStatus = status, Kind = kind, SupportedValues = supportedValues,
            Value = value, Error = error, ReadAttempts = attempts, Note = note,
        };
    }

    private void Delay(CancellationToken ct)
    {
        if (_options.RetryDelay > TimeSpan.Zero)
            ct.WaitHandle.WaitOne(_options.RetryDelay);
    }
}

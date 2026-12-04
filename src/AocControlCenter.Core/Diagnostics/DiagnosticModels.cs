using AocControlCenter.Core.Capabilities;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Results;
using AocControlCenter.Core.Vcp;

namespace AocControlCenter.Core.Diagnostics;

/// <summary>Tuning for the read-only diagnostic run.</summary>
public sealed record DiagnosticOptions
{
    /// <summary>Attempts to fetch the capabilities string (DDC/CI is flaky; reads are safe to retry).</summary>
    public int CapabilitiesAttempts { get; init; } = 3;
    /// <summary>Attempts per feature read.</summary>
    public int ReadAttempts { get; init; } = 3;
    /// <summary>Delay between attempts.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromMilliseconds(250);
}

/// <summary>Whether a step ran.</summary>
public enum StepStatus
{
    /// <summary>Not attempted.</summary>
    NotAttempted,
    /// <summary>Succeeded.</summary>
    Succeeded,
    /// <summary>Failed.</summary>
    Failed,
}

/// <summary>Outcome of fetching and parsing the capabilities string for one monitor.</summary>
public sealed record CapabilitiesQuery
{
    /// <summary>Fetch status.</summary>
    public required StepStatus Status { get; init; }
    /// <summary>Attempts made.</summary>
    public int Attempts { get; init; }
    /// <summary>Last error when <see cref="Status"/> is failed.</summary>
    public HardwareError? Error { get; init; }
    /// <summary>Parsed capabilities when a string was fetched.</summary>
    public MonitorCapabilities? Capabilities { get; init; }
}

/// <summary>Everything learned about one physical monitor.</summary>
public sealed record MonitorDiagnosticResult
{
    /// <summary>The monitor.</summary>
    public required MonitorDevice Device { get; init; }
    /// <summary>When inspection of this monitor started (UTC).</summary>
    public required DateTimeOffset StartedAtUtc { get; init; }
    /// <summary>When inspection finished (UTC).</summary>
    public required DateTimeOffset CompletedAtUtc { get; init; }
    /// <summary>Capabilities result.</summary>
    public required CapabilitiesQuery CapabilitiesQuery { get; init; }
    /// <summary>All features: diagnostic targets plus every other code the monitor listed.</summary>
    public required IReadOnlyList<VcpFeature> Features { get; init; }
}

/// <summary>Overall discovery state.</summary>
public enum DiscoveryStatus
{
    /// <summary>Hardware access was unavailable or nothing could be discovered.</summary>
    NotCompleted,
    /// <summary>Some parts failed.</summary>
    Partial,
    /// <summary>Every step succeeded for every monitor.</summary>
    Completed,
}

/// <summary>Environment the report was produced in.</summary>
public sealed record MachineInfo(string OperatingSystem, string ProcessArchitecture, string Runtime);

/// <summary>A complete read-only discovery report.</summary>
public sealed record DiscoveryReport
{
    /// <summary>Report schema version.</summary>
    public int SchemaVersion { get; init; } = 1;
    /// <summary>Always true in this sprint; documents that no write API is used.</summary>
    public bool ReadOnly { get; init; } = true;
    /// <summary>Start time (UTC).</summary>
    public required DateTimeOffset StartedAtUtc { get; init; }
    /// <summary>End time (UTC).</summary>
    public required DateTimeOffset CompletedAtUtc { get; init; }
    /// <summary>Overall status.</summary>
    public required DiscoveryStatus Status { get; init; }
    /// <summary>Explanation of the status.</summary>
    public required string StatusMessage { get; init; }
    /// <summary>Environment.</summary>
    public required MachineInfo Machine { get; init; }
    /// <summary>Number of HMONITOR displays enumerated.</summary>
    public int DisplayMonitorCount { get; init; }
    /// <summary>Number of physical monitors found.</summary>
    public int PhysicalMonitorCount { get; init; }
    /// <summary>Displays as reported by Windows display-device enumeration.</summary>
    public IReadOnlyList<DisplayAdapterInfo> WindowsDisplays { get; init; } = [];
    /// <summary>Per-monitor results.</summary>
    public IReadOnlyList<MonitorDiagnosticResult> Monitors { get; init; } = [];
    /// <summary>Errors not tied to one monitor feature (enumeration, association, disposal).</summary>
    public IReadOnlyList<HardwareError> Errors { get; init; } = [];
}

/// <summary>Runs read-only discovery.</summary>
public interface IMonitorDiagnosticService
{
    /// <summary>Discovers monitors and reads capabilities and selected features. Never writes to hardware.</summary>
    Task<DiscoveryReport> RunAsync(CancellationToken cancellationToken = default);
}

/// <summary>Reads Windows display-device records used to associate monitors with displays. Read-only.</summary>
public interface IDisplayDeviceProvider
{
    /// <summary>Lists displays and their monitors.</summary>
    HardwareOperationResult<IReadOnlyList<DisplayAdapterInfo>> GetDisplays();
}

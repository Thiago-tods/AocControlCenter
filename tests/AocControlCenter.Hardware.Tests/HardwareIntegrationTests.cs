using AocControlCenter.Core.Diagnostics;
using AocControlCenter.Hardware.Native;
using AocControlCenter.Infrastructure.Logging;
using AocControlCenter.Infrastructure.Reporting;
using AocControlCenter.Windows;

namespace AocControlCenter.Hardware.Tests;

/// <summary>Skipped unless the environment variable <c>AOC_HARDWARE_TESTS=1</c> is set.</summary>
public sealed class RequiresHardwareFactAttribute : FactAttribute
{
    public const string Variable = "AOC_HARDWARE_TESTS";

    public RequiresHardwareFactAttribute()
    {
        if (Environment.GetEnvironmentVariable(Variable) != "1")
            Skip = $"Hardware integration test. Set {Variable}=1 to run (read-only; writes reports to docs/hardware-diagnostics).";
    }
}

public class HardwareIntegrationTests
{
    /// <summary>
    /// Runs real, read-only discovery against attached monitors and writes the diagnostic files.
    /// Never writes to the monitor: the service can only reach read-only native calls.
    /// </summary>
    [RequiresHardwareFact]
    public async Task Discover_connected_monitors_and_export_reports()
    {
        var outDir = Environment.GetEnvironmentVariable("AOC_DIAG_OUTPUT") ?? Path.Combine(FindRepoRoot(), "docs", "hardware-diagnostics");
        Directory.CreateDirectory(outDir);

        using var log = new DiscoveryFileLogger(Path.Combine(outDir, "discovery-log.txt"));
        var service = new MonitorDiagnosticService(
            new Win32MonitorNativeApi(), new WindowsDisplayDeviceProvider(), log.CreateLogger<MonitorDiagnosticService>());

        var report = await service.RunAsync();
        await DiagnosticReportExporter.ExportAsync(report, outDir);

        Assert.True(report.ReadOnly);
        Assert.True(File.Exists(Path.Combine(outDir, "monitor-report.json")));
        Assert.Equal(report.Monitors.Count, report.PhysicalMonitorCount);
        // A NotCompleted result is a valid, honest outcome (no DDC/CI-capable monitor); it must not contain monitors.
        if (report.Status == DiscoveryStatus.NotCompleted) Assert.Empty(report.Monitors);
    }

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (dir.GetFiles("*.slnx").Length > 0 || dir.GetFiles("*.sln").Length > 0) return dir.FullName;
        throw new DirectoryNotFoundException("Solution root not found; set AOC_DIAG_OUTPUT.");
    }
}

using System.Text.Json;
using AocControlCenter.Core.Capabilities;
using AocControlCenter.Core.Diagnostics;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Results;
using AocControlCenter.Core.Vcp;
using AocControlCenter.Infrastructure.Reporting;

namespace AocControlCenter.Core.Tests;

public class ReportExporterTests
{
    private static DiscoveryReport Sample(bool capsFailed)
    {
        var caps = capsFailed ? null : CapabilitiesParser.Parse("(prot(monitor)vcp(10 60(11))mccs_ver(2.2))");
        return new DiscoveryReport
        {
            StartedAtUtc = DateTimeOffset.UnixEpoch,
            CompletedAtUtc = DateTimeOffset.UnixEpoch.AddSeconds(1),
            Status = capsFailed ? DiscoveryStatus.Partial : DiscoveryStatus.Completed,
            StatusMessage = "test",
            Machine = new MachineInfo("OS", "X64", ".NET"),
            PhysicalMonitorCount = 1,
            Monitors =
            [
                new MonitorDiagnosticResult
                {
                    Device = new MonitorDevice
                    {
                        Index = 0,
                        Identity = new MonitorIdentity { PhysicalDescription = "Test | Monitor" },
                        Display = new DisplayAssociation { GdiDeviceName = @"\\.\DISPLAY1" },
                    },
                    StartedAtUtc = DateTimeOffset.UnixEpoch,
                    CompletedAtUtc = DateTimeOffset.UnixEpoch,
                    CapabilitiesQuery = capsFailed
                        ? new CapabilitiesQuery { Status = StepStatus.Failed, Attempts = 3, Error = HardwareError.FromWin32("CapabilitiesRequestAndCapabilitiesReply", 5) }
                        : new CapabilitiesQuery { Status = StepStatus.Succeeded, Attempts = 1, Capabilities = caps },
                    Features = capsFailed ? [] :
                    [
                        new VcpFeature
                        {
                            Code = 0x10, Name = "Brightness", IsCataloged = true, Support = FeatureSupport.Supported,
                            ReadStatus = VcpReadStatus.Readable, Kind = VcpFeatureKind.Continuous,
                            Value = new VcpFeatureValue(30, 100, VcpCodeType.SetParameter, 30, null),
                        },
                    ],
                },
            ],
        };
    }

    [Fact]
    public void Json_contains_status_values_and_enums_as_strings()
    {
        var json = DiagnosticReportExporter.ToJson(Sample(false));
        using var doc = JsonDocument.Parse(json);
        var feature = doc.RootElement.GetProperty("Monitors")[0].GetProperty("Features")[0];
        Assert.Equal("Readable", feature.GetProperty("ReadStatus").GetString());
        Assert.Equal("0x10", feature.GetProperty("CodeHex").GetString());
        Assert.Equal(30, feature.GetProperty("Value").GetProperty("Current").GetInt32());
        Assert.True(doc.RootElement.GetProperty("ReadOnly").GetBoolean());
    }

    [Fact]
    public void Supported_codes_json_marks_unavailable_capabilities_as_unknown_not_empty()
    {
        using var doc = JsonDocument.Parse(DiagnosticReportExporter.ToSupportedCodesJson(Sample(true)));
        var m = doc.RootElement.GetProperty("Monitors")[0];
        Assert.Equal("Failed", m.GetProperty("CapabilitiesStatus").GetString());
        Assert.Contains("unknown", m.GetProperty("Note").GetString());
        Assert.Equal(0, m.GetProperty("SupportedCodes").GetArrayLength());
    }

    [Fact]
    public void Markdown_escapes_pipes_and_shows_error_codes()
    {
        var md = MarkdownReportWriter.Write(Sample(true));
        Assert.Contains("Test \\| Monitor", md);
        Assert.Contains("0x00000005", md);
        Assert.Contains("No monitor setting was written", md);
    }

    [Fact]
    public async Task Export_writes_three_files()
    {
        var dir = Path.Combine(Path.GetTempPath(), "aoc-export-" + Guid.NewGuid().ToString("N"));
        try
        {
            await DiagnosticReportExporter.ExportAsync(Sample(false), dir);
            Assert.True(File.Exists(Path.Combine(dir, "monitor-report.json")));
            Assert.True(File.Exists(Path.Combine(dir, "monitor-report.md")));
            Assert.True(File.Exists(Path.Combine(dir, "supported-vcp-codes.json")));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}

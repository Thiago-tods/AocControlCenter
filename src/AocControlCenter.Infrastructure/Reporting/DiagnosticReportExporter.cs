using System.Text.Json;
using System.Text.Json.Serialization;
using AocControlCenter.Core.Diagnostics;
using AocControlCenter.Core.Vcp;

namespace AocControlCenter.Infrastructure.Reporting;

/// <summary>Writes a <see cref="DiscoveryReport"/> as JSON, Markdown and a supported-VCP-codes summary.</summary>
public static class DiagnosticReportExporter
{
    /// <summary>File name of the full JSON report.</summary>
    public const string JsonFileName = "monitor-report.json";
    /// <summary>File name of the Markdown report.</summary>
    public const string MarkdownFileName = "monitor-report.md";
    /// <summary>File name of the supported VCP codes summary.</summary>
    public const string SupportedCodesFileName = "supported-vcp-codes.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Serializes the full report to JSON.</summary>
    public static string ToJson(DiscoveryReport report) => JsonSerializer.Serialize(report, JsonOptions);

    /// <summary>
    /// Builds the supported-codes summary: for each monitor, the codes listed by its capabilities string.
    /// Monitors whose capabilities could not be obtained list no codes and say so.
    /// </summary>
    public static string ToSupportedCodesJson(DiscoveryReport report)
    {
        var summary = new
        {
            report.SchemaVersion,
            GeneratedAtUtc = report.CompletedAtUtc,
            report.Status,
            Monitors = report.Monitors.Select(m => new
            {
                m.Device.Index,
                Description = m.Device.Identity.PhysicalDescription,
                m.Device.Identity.HardwareId,
                Display = m.Device.Display.GdiDeviceName,
                CapabilitiesStatus = m.CapabilitiesQuery.Status,
                MccsVersion = m.CapabilitiesQuery.Capabilities?.MccsVersion,
                Note = m.CapabilitiesQuery.Status == StepStatus.Succeeded
                    ? null
                    : "Capabilities string unavailable; supported codes are unknown, not empty.",
                SupportedCodes = m.Features
                    .Where(f => f.Support == FeatureSupport.Supported)
                    .Select(f => new
                    {
                        f.Code, f.CodeHex, f.Name, f.IsCataloged, f.Kind, f.ReadStatus,
                        Values = f.SupportedValues,
                        CurrentValue = f.Value,
                    }),
            }),
        };
        return JsonSerializer.Serialize(summary, JsonOptions);
    }

    /// <summary>Writes the three report files into <paramref name="directory"/> (created if needed).</summary>
    public static async Task ExportAsync(DiscoveryReport report, string directory, CancellationToken ct = default)
    {
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, JsonFileName), ToJson(report), ct);
        await File.WriteAllTextAsync(Path.Combine(directory, MarkdownFileName), MarkdownReportWriter.Write(report), ct);
        await File.WriteAllTextAsync(Path.Combine(directory, SupportedCodesFileName), ToSupportedCodesJson(report), ct);
    }
}

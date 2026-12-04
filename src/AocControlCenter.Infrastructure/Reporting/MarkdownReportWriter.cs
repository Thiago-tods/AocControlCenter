using System.Text;
using AocControlCenter.Core.Diagnostics;
using AocControlCenter.Core.Vcp;

namespace AocControlCenter.Infrastructure.Reporting;

/// <summary>Renders a <see cref="DiscoveryReport"/> as Markdown.</summary>
public static class MarkdownReportWriter
{
    /// <summary>Renders the report.</summary>
    public static string Write(DiscoveryReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Monitor hardware diagnostic report").AppendLine();
        sb.AppendLine("Read-only discovery. No monitor setting was written.").AppendLine();
        sb.AppendLine($"- **Status:** {r.Status} — {r.StatusMessage}");
        sb.AppendLine($"- **Started (UTC):** {r.StartedAtUtc:O}");
        sb.AppendLine($"- **Completed (UTC):** {r.CompletedAtUtc:O}");
        sb.AppendLine($"- **OS:** {r.Machine.OperatingSystem} ({r.Machine.ProcessArchitecture})");
        sb.AppendLine($"- **Runtime:** {r.Machine.Runtime}");
        sb.AppendLine($"- **Display monitors (HMONITOR):** {r.DisplayMonitorCount}");
        sb.AppendLine($"- **Physical monitors:** {r.PhysicalMonitorCount}").AppendLine();

        if (r.Errors.Count > 0)
        {
            sb.AppendLine("## Errors").AppendLine();
            foreach (var e in r.Errors) sb.AppendLine($"- {Esc(e.ToString())}");
            sb.AppendLine();
        }

        foreach (var m in r.Monitors)
        {
            var id = m.Device.Identity;
            var d = m.Device.Display;
            sb.AppendLine($"## Monitor {m.Device.Index}: {Esc(id.PhysicalDescription ?? "(no description)")}").AppendLine();
            sb.AppendLine($"- **Device string:** {Esc(id.DeviceString ?? "n/a")}");
            sb.AppendLine($"- **Hardware ID:** {Esc(id.HardwareId ?? "n/a")}");
            sb.AppendLine($"- **Device ID:** {Esc(id.DeviceId ?? "n/a")}");
            sb.AppendLine($"- **Display:** {Esc(d.GdiDeviceName ?? "n/a")}" +
                          (d.Bounds is { } b ? $" ({b.Width}x{b.Height} at {b.Left},{b.Top})" : "") +
                          (d.IsPrimary == true ? ", primary" : ""));
            sb.AppendLine($"- **Adapter:** {Esc(d.AdapterDescription ?? "n/a")}");
            sb.AppendLine($"- **Association:** {d.Method} (monitor {d.PhysicalIndexOnDisplay + 1} of {d.PhysicalCountOnDisplay} on this display)");
            sb.AppendLine($"- **Inspected (UTC):** {m.StartedAtUtc:O} → {m.CompletedAtUtc:O}").AppendLine();

            var q = m.CapabilitiesQuery;
            sb.AppendLine("### Capabilities").AppendLine();
            sb.AppendLine($"- **Fetch:** {q.Status} after {q.Attempts} attempt(s)");
            if (q.Error is not null) sb.AppendLine($"- **Error:** {Esc(q.Error.ToString())}");
            if (q.Capabilities is { } c)
            {
                sb.AppendLine($"- **Protocol:** {Esc(c.Protocol ?? "not reported")}");
                sb.AppendLine($"- **Type:** {Esc(c.DisplayType ?? "not reported")}");
                sb.AppendLine($"- **Model:** {Esc(c.Model ?? "not reported")}");
                sb.AppendLine($"- **MCCS version:** {Esc(c.MccsVersion ?? "not reported")}");
                sb.AppendLine($"- **Commands:** {(c.Commands.Count == 0 ? "not reported" : string.Join(' ', c.Commands.Select(x => $"{x:X2}")))}");
                if (c.UnrecognizedGroups.Count > 0) sb.AppendLine($"- **Other groups:** {Esc(string.Join(", ", c.UnrecognizedGroups))}");
                foreach (var issue in c.Issues) sb.AppendLine($"- **Parse issue:** {Esc(issue)}");
                sb.AppendLine().AppendLine("Raw string:").AppendLine().AppendLine("```").AppendLine(c.RawString).AppendLine("```");
            }
            sb.AppendLine();

            sb.AppendLine("### Features").AppendLine();
            sb.AppendLine("| VCP | Name | Support | Read | Kind | Current | Max | Supported values | Note / error |");
            sb.AppendLine("|---|---|---|---|---|---|---|---|---|");
            foreach (var f in m.Features)
            {
                var values = f.SupportedValues.Count == 0 ? "" :
                    string.Join(", ", f.SupportedValues.Select(v => v.Description is null ? v.ValueHex : $"{v.ValueHex} ({v.Description})"));
                var current = f.Value is null ? "" : f.Value.Description is null ? f.Value.Current.ToString() : $"{f.Value.Current} ({f.Value.Description})";
                var note = f.Error is not null ? f.Error.ToString() : f.Note ?? "";
                sb.AppendLine($"| {f.CodeHex} | {Esc(f.Name)} | {f.Support} | {f.ReadStatus} | {f.Kind} | {Esc(current)} | {f.Value?.Maximum} | {Esc(values)} | {Esc(note)} |");
            }
            sb.AppendLine();
        }

        if (r.WindowsDisplays.Count > 0)
        {
            sb.AppendLine("## Windows display devices").AppendLine();
            foreach (var a in r.WindowsDisplays)
            {
                sb.AppendLine($"- `{a.DeviceName}` — {Esc(a.AdapterDescription)}{(a.IsPrimary ? " (primary)" : "")}");
                foreach (var mon in a.Monitors)
                    sb.AppendLine($"  - `{mon.DeviceName}` {Esc(mon.DeviceString)} — `{mon.DeviceId}`");
            }
        }
        return sb.ToString();
    }

    private static string Esc(string s) => s.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
}

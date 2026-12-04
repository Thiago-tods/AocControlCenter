using System.Runtime.InteropServices;
using System.Text;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Results;

namespace AocControlCenter.Windows;

/// <summary>
/// Reads which connector each active display uses (VGA, HDMI, DisplayPort, ...) with the display-configuration query APIs.
/// Read-only: only <c>GetDisplayConfigBufferSizes</c>, <c>QueryDisplayConfig</c> and <c>DisplayConfigGetDeviceInfo</c> with
/// the two "get name" request types are used. Buffers are raw bytes with the documented layouts, so no structure
/// marshaling can go wrong; the sizes and offsets are asserted by tests.
/// </summary>
public sealed class WindowsDisplayConnectionProvider : IDisplayConnectionProvider
{
    private const uint QdcOnlyActivePaths = 0x2;
    private const int ErrorInsufficientBuffer = 122;

    // DISPLAYCONFIG_PATH_INFO: source info (20 bytes) + target info (48 bytes) + flags (4 bytes).
    internal const int PathInfoSize = 72;
    internal const int ModeInfoSize = 64;
    internal const int SourceNameSize = 84;      // header (20) + WCHAR[32]
    internal const int TargetNameSize = 420;     // header (20) + 4 + 4 + 2 + 2 + 4 + WCHAR[64] + WCHAR[128]

    // Offsets inside a path element.
    internal const int SourceAdapterOffset = 0, SourceIdOffset = 8, TargetAdapterOffset = 20, TargetIdOffset = 28, OutputTechnologyOffset = 36;
    // Target info continues: rotation (40), scaling (44), refresh rate as numerator/denominator (48, 52), scan-line ordering (56).
    internal const int RefreshRateOffset = 48, ScanLineOrderingOffset = 56;
    // Offsets inside a name response.
    internal const int SourceNameOffset = 20, TargetFriendlyNameOffset = 36, TargetDevicePathOffset = 164;

    private const int GetSourceName = 1, GetTargetName = 2;

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathElements, out uint numModeElements);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref uint numPathElements, byte[] paths, ref uint numModeElements, byte[] modes, nint topology);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(byte[] request);

    /// <inheritdoc />
    public HardwareOperationResult<IReadOnlyList<DisplayConnectionInfo>> GetConnections()
    {
        try
        {
            byte[] paths = [];
            uint pathCount = 0, modeCount = 0;
            for (var attempt = 0; attempt < 4; attempt++)
            {
                var sizeResult = GetDisplayConfigBufferSizes(QdcOnlyActivePaths, out pathCount, out modeCount);
                if (sizeResult != 0) return Fail("GetDisplayConfigBufferSizes", sizeResult);
                paths = new byte[pathCount * PathInfoSize];
                var modes = new byte[modeCount * ModeInfoSize];
                var query = QueryDisplayConfig(QdcOnlyActivePaths, ref pathCount, paths, ref modeCount, modes, 0);
                if (query == 0) break;
                if (query != ErrorInsufficientBuffer || attempt == 3) return Fail("QueryDisplayConfig", query);
            }

            var list = new List<DisplayConnectionInfo>();
            for (var i = 0; i < pathCount; i++)
            {
                var path = paths.AsSpan(i * PathInfoSize, PathInfoSize).ToArray();
                var source = Request(GetSourceName, SourceNameSize, path, SourceAdapterOffset, SourceIdOffset);
                if (source is null) continue;
                var gdi = ReadString(source, SourceNameOffset, 32);
                if (string.IsNullOrEmpty(gdi)) continue;

                var target = Request(GetTargetName, TargetNameSize, path, TargetAdapterOffset, TargetIdOffset);
                var friendly = target is null ? null : NullIfEmpty(ReadString(target, TargetFriendlyNameOffset, 64));
                var devicePath = target is null ? null : NullIfEmpty(ReadString(target, TargetDevicePathOffset, 128));
                var output = DisplayOutputTechnologies.FromNative(BitConverter.ToUInt32(path, OutputTechnologyOffset));
                var num = BitConverter.ToUInt32(path, RefreshRateOffset);
                var den = BitConverter.ToUInt32(path, RefreshRateOffset + 4);
                var ordering = BitConverter.ToUInt32(path, ScanLineOrderingOffset);   // 0 unspecified, 1 progressive, 2-4 interlaced
                list.Add(new DisplayConnectionInfo(gdi, output, friendly, devicePath,
                    num > 0 && den > 0 ? num : null, num > 0 && den > 0 ? den : null,
                    ordering == 1 ? false : ordering is >= 2 and <= 4 ? true : null));
            }
            return HardwareOperationResult.Success<IReadOnlyList<DisplayConnectionInfo>>(list);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or ArgumentException)
        {
            return HardwareOperationResult.Failure<IReadOnlyList<DisplayConnectionInfo>>(HardwareError.Other("QueryDisplayConfig", ex.Message));
        }
    }

    private static HardwareOperationResult<IReadOnlyList<DisplayConnectionInfo>> Fail(string op, int code) =>
        HardwareOperationResult.Failure<IReadOnlyList<DisplayConnectionInfo>>(HardwareError.FromWin32(op, code));

    /// <summary>Builds a DISPLAYCONFIG_DEVICE_INFO_HEADER request (type, size, adapter LUID, id) and runs it.</summary>
    private static byte[]? Request(int type, int size, byte[] path, int adapterOffset, int idOffset)
    {
        var packet = new byte[size];
        BitConverter.TryWriteBytes(packet.AsSpan(0, 4), type);
        BitConverter.TryWriteBytes(packet.AsSpan(4, 4), size);
        Array.Copy(path, adapterOffset, packet, 8, 8);     // adapter LUID
        Array.Copy(path, idOffset, packet, 16, 4);         // source or target id
        return DisplayConfigGetDeviceInfo(packet) == 0 ? packet : null;
    }

    private static string ReadString(byte[] buffer, int offset, int maxChars)
    {
        var text = Encoding.Unicode.GetString(buffer, offset, maxChars * 2);
        var end = text.IndexOf('\0');
        return end >= 0 ? text[..end] : text;
    }

    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s;
}

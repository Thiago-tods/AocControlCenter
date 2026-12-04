namespace AocControlCenter.Core.Vcp;

/// <summary>Interprets raw VCP read results. Names are provisional (MCCS 2.x tables).</summary>
public static class VcpInterpreter
{
    private static readonly Dictionary<byte, string> InputSources = new()
    {
        [0x01] = "VGA-1", [0x02] = "VGA-2", [0x03] = "DVI-1", [0x04] = "DVI-2",
        [0x05] = "Composite-1", [0x06] = "Composite-2", [0x07] = "S-Video-1", [0x08] = "S-Video-2",
        [0x09] = "Tuner-1", [0x0A] = "Tuner-2", [0x0B] = "Tuner-3",
        [0x0C] = "Component-1", [0x0D] = "Component-2", [0x0E] = "Component-3",
        [0x0F] = "DisplayPort-1", [0x10] = "DisplayPort-2", [0x11] = "HDMI-1", [0x12] = "HDMI-2",
    };

    private static readonly Dictionary<byte, string> ColorPresets = new()
    {
        [0x01] = "sRGB", [0x02] = "Display native", [0x03] = "4000 K", [0x04] = "5000 K",
        [0x05] = "6500 K", [0x06] = "7500 K", [0x07] = "8200 K", [0x08] = "9300 K",
        [0x09] = "10000 K", [0x0A] = "11500 K", [0x0B] = "User 1", [0x0C] = "User 2", [0x0D] = "User 3",
    };

    /// <summary>Converts the native type value to <see cref="VcpCodeType"/>.</summary>
    public static VcpCodeType ToCodeType(int native) => native switch
    {
        0 => VcpCodeType.Momentary,
        1 => VcpCodeType.SetParameter,
        _ => VcpCodeType.Unknown,
    };

    /// <summary>Describes a non-continuous value for a code, or <see langword="null"/> when unknown.</summary>
    public static string? DescribeValue(byte code, byte value) => code switch
    {
        0x60 => InputSources.GetValueOrDefault(value),
        0x14 => ColorPresets.GetValueOrDefault(value),
        _ => null,
    };

    /// <summary>
    /// Builds a <see cref="VcpFeatureValue"/> from a successful native read.
    /// </summary>
    /// <param name="code">VCP code read.</param>
    /// <param name="kind">Value shape (continuous or non-continuous).</param>
    /// <param name="current">Current value returned.</param>
    /// <param name="maximum">Maximum value returned.</param>
    /// <param name="nativeType">Raw <c>MC_VCP_CODE_TYPE</c> value.</param>
    /// <param name="inconsistency">Set when the data is not trustworthy; the caller should mark the read unreadable.</param>
    public static VcpFeatureValue Interpret(
        byte code, VcpFeatureKind kind, uint current, uint maximum, int nativeType, out string? inconsistency)
    {
        inconsistency = null;
        var type = ToCodeType(nativeType);

        if (kind == VcpFeatureKind.NonContinuous)
        {
            // For non-continuous features the value lives in the low byte (SL).
            var desc = DescribeValue(code, unchecked((byte)(current & 0xFF)));
            return new VcpFeatureValue(current, null, type, null, desc);
        }

        if (maximum == 0 && current != 0)
            inconsistency = $"current value {current} reported with maximum 0";
        else if (maximum != 0 && current > maximum)
            inconsistency = $"current value {current} exceeds maximum {maximum}";

        double? percent = maximum > 0 && inconsistency is null ? Math.Round(current * 100.0 / maximum, 1) : null;
        return new VcpFeatureValue(current, maximum, type, percent, null);
    }
}

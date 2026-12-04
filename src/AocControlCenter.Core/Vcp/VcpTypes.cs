using AocControlCenter.Core.Results;

namespace AocControlCenter.Core.Vcp;

/// <summary>Whether a feature is supported, as determined from the monitor's capabilities string.</summary>
public enum FeatureSupport
{
    /// <summary>Capabilities could not be obtained or parsed, so support cannot be determined.</summary>
    Unknown,
    /// <summary>The capabilities string lists the feature.</summary>
    Supported,
    /// <summary>A valid capabilities string was obtained and does not list the feature.</summary>
    Unsupported,
}

/// <summary>Outcome of attempting to read a feature's current value.</summary>
public enum VcpReadStatus
{
    /// <summary>No read was attempted (not a diagnostic target, or support was not confirmed).</summary>
    NotAttempted,
    /// <summary>The monitor returned a plausible value.</summary>
    Readable,
    /// <summary>The call succeeded but the returned data is inconsistent and was not trusted.</summary>
    Unreadable,
    /// <summary>The native call failed. This says nothing about whether the feature is supported.</summary>
    Failed,
}

/// <summary>How a feature's value is shaped.</summary>
public enum VcpFeatureKind
{
    /// <summary>Not known.</summary>
    Unknown,
    /// <summary>A range from zero to a maximum.</summary>
    Continuous,
    /// <summary>A fixed set of discrete values.</summary>
    NonContinuous,
}

/// <summary>Value returned by the monitor for <c>MC_VCP_CODE_TYPE</c>.</summary>
public enum VcpCodeType
{
    /// <summary>Type was not recognised.</summary>
    Unknown = -1,
    /// <summary><c>MC_MOMENTARY</c>.</summary>
    Momentary = 0,
    /// <summary><c>MC_SET_PARAMETER</c>.</summary>
    SetParameter = 1,
}

/// <summary>A value listed for a non-continuous feature in the capabilities string.</summary>
/// <param name="Value">The value code.</param>
/// <param name="SubValues">Nested values, when the capabilities string nests a group under this value.</param>
public sealed record CapabilityValue(byte Value, IReadOnlyList<byte> SubValues)
{
    /// <summary>Hex form, for example <c>0x11</c>.</summary>
    public string ValueHex => $"0x{Value:X2}";
}

/// <summary>A VCP feature as listed by the capabilities string.</summary>
/// <param name="Code">VCP code.</param>
/// <param name="Values">Listed values, or <see langword="null"/> when the feature has no value list.</param>
public sealed record CapabilityFeature(byte Code, IReadOnlyList<CapabilityValue>? Values);

/// <summary>A raw value returned by a feature read.</summary>
/// <param name="Current">Current value.</param>
/// <param name="Maximum">Maximum value; <see langword="null"/> for non-continuous features where it is not meaningful.</param>
/// <param name="TypeCode">Type reported by the monitor.</param>
/// <param name="Percent">Current as a percentage of maximum for continuous features.</param>
/// <param name="Description">Provisional interpretation of the value, if one is known.</param>
public sealed record VcpFeatureValue(
    uint Current, uint? Maximum, VcpCodeType TypeCode, double? Percent, string? Description);

/// <summary>A supported value of a non-continuous feature.</summary>
/// <param name="Value">Value code.</param>
/// <param name="Description">Provisional description, if known.</param>
public sealed record VcpSupportedValue(byte Value, string? Description)
{
    /// <summary>Hex form, for example <c>0x11</c>.</summary>
    public string ValueHex => $"0x{Value:X2}";
}

/// <summary>Everything the diagnostic learned about one VCP feature of one monitor.</summary>
public sealed record VcpFeature
{
    /// <summary>VCP code.</summary>
    public required byte Code { get; init; }
    /// <summary>Hex form, for example <c>0x10</c>.</summary>
    public string CodeHex => $"0x{Code:X2}";
    /// <summary>Provisional name, or <c>Unknown</c>.</summary>
    public required string Name { get; init; }
    /// <summary>True when the code is in the provisional catalog.</summary>
    public required bool IsCataloged { get; init; }
    /// <summary>Support, from the capabilities string.</summary>
    public required FeatureSupport Support { get; init; }
    /// <summary>Whether and how the read succeeded.</summary>
    public required VcpReadStatus ReadStatus { get; init; }
    /// <summary>Value shape.</summary>
    public required VcpFeatureKind Kind { get; init; }
    /// <summary>Values listed by the capabilities string (non-continuous features).</summary>
    public IReadOnlyList<VcpSupportedValue> SupportedValues { get; init; } = [];
    /// <summary>The value read, when <see cref="ReadStatus"/> is <see cref="VcpReadStatus.Readable"/>.</summary>
    public VcpFeatureValue? Value { get; init; }
    /// <summary>The native error, when <see cref="ReadStatus"/> is <see cref="VcpReadStatus.Failed"/>.</summary>
    public HardwareError? Error { get; init; }
    /// <summary>Number of native read attempts made.</summary>
    public int ReadAttempts { get; init; }
    /// <summary>Notes, such as why a value was not trusted.</summary>
    public string? Note { get; init; }
}

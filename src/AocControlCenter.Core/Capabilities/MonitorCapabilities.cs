using AocControlCenter.Core.Vcp;

namespace AocControlCenter.Core.Capabilities;

/// <summary>Result of parsing an MCCS capabilities string. Contains only what the string actually said.</summary>
public sealed record MonitorCapabilities
{
    /// <summary>The string as received (trimmed at the first NUL).</summary>
    public string RawString { get; init; } = "";
    /// <summary>True when the string contained any parseable content.</summary>
    public bool HasContent { get; init; }
    /// <summary>Protocol class from <c>prot(...)</c>, for example <c>monitor</c>.</summary>
    public string? Protocol { get; init; }
    /// <summary>Display type from <c>type(...)</c>, for example <c>LCD</c>.</summary>
    public string? DisplayType { get; init; }
    /// <summary>Model from <c>model(...)</c>.</summary>
    public string? Model { get; init; }
    /// <summary>MCCS version from <c>mccs_ver(...)</c>, when present.</summary>
    public string? MccsVersion { get; init; }
    /// <summary>Supported command codes from <c>cmds(...)</c>.</summary>
    public IReadOnlyList<byte> Commands { get; init; } = [];
    /// <summary>True when a <c>vcp(...)</c> group was present. Only then can unlisted codes be called unsupported.</summary>
    public bool HasVcpGroup { get; init; }
    /// <summary>Features listed in the <c>vcp(...)</c> group.</summary>
    public IReadOnlyList<CapabilityFeature> VcpFeatures { get; init; } = [];
    /// <summary>Names of top-level groups the parser does not interpret (preserved, not discarded).</summary>
    public IReadOnlyList<string> UnrecognizedGroups { get; init; } = [];
    /// <summary>Problems found while parsing (malformed or unexpected input).</summary>
    public IReadOnlyList<string> Issues { get; init; } = [];

    /// <summary>True when parsing found no problems and a VCP group was present.</summary>
    public bool IsWellFormed => Issues.Count == 0 && HasVcpGroup;

    /// <summary>Finds a listed feature.</summary>
    public CapabilityFeature? FindFeature(byte code) => VcpFeatures.FirstOrDefault(f => f.Code == code);

    /// <summary>
    /// Support for a code. <see cref="FeatureSupport.Unknown"/> when the string has no VCP group;
    /// never inferred from the code being standardized.
    /// </summary>
    public FeatureSupport GetSupport(byte code) =>
        !HasVcpGroup ? FeatureSupport.Unknown
        : FindFeature(code) is null ? FeatureSupport.Unsupported
        : FeatureSupport.Supported;
}

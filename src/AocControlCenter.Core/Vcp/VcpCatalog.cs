namespace AocControlCenter.Core.Vcp;

/// <summary>A provisional catalog entry for a standardized VCP code.</summary>
/// <param name="Code">VCP code.</param>
/// <param name="Name">Feature name per MCCS.</param>
/// <param name="Kind">Expected value shape.</param>
public sealed record VcpCatalogEntry(byte Code, string Name, VcpFeatureKind Kind);

/// <summary>
/// Provisional catalog of the standardized VCP codes this sprint inspects. Entries describe what the
/// MCCS standard says; they never imply that a given monitor supports the feature.
/// </summary>
public static class VcpCatalog
{
    private static readonly VcpCatalogEntry[] Targets =
    [
        new(0x10, "Brightness", VcpFeatureKind.Continuous),
        new(0x12, "Contrast", VcpFeatureKind.Continuous),
        new(0x14, "Color preset", VcpFeatureKind.NonContinuous),
        new(0x16, "Red gain", VcpFeatureKind.Continuous),
        new(0x18, "Green gain", VcpFeatureKind.Continuous),
        new(0x1A, "Blue gain", VcpFeatureKind.Continuous),
        new(0x60, "Input source", VcpFeatureKind.NonContinuous),
        new(0x62, "Audio volume", VcpFeatureKind.Continuous),
    ];

    /// <summary>The codes inspected when the capabilities string reports them.</summary>
    public static IReadOnlyList<VcpCatalogEntry> DiagnosticTargets => Targets;

    /// <summary>Looks up a code. Returns <see langword="null"/> for codes not in the catalog.</summary>
    public static VcpCatalogEntry? Find(byte code) => Array.Find(Targets, e => e.Code == code);
}

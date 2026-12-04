using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace AocControlCenter.Core.Releases;

/// <summary>One file in a release.</summary>
/// <param name="Name">File name only (never a path).</param>
/// <param name="Sha256">Lower-case hexadecimal SHA-256 of the file.</param>
/// <param name="Size">Size in bytes.</param>
/// <param name="Kind"><c>installer</c> or <c>portable</c>.</param>
public sealed record ReleaseArtifact(string Name, string Sha256, long Size, string Kind);

/// <summary>What was and was not verified on physical hardware, stated in every release.</summary>
public sealed record HardwareStatement
{
    /// <summary>The monitor the statements are about.</summary>
    public string Monitor { get; init; } = "AOC 22B30HM23";

    /// <summary>Features exercised on the physical monitor.</summary>
    public IReadOnlyList<string> Verified { get; init; } = [];

    /// <summary>Features that are implemented and unit-tested but were never exercised on the physical monitor.</summary>
    public IReadOnlyList<string> ImplementedNotVerified { get; init; } = [];

    /// <summary>Known hardware limitations.</summary>
    public IReadOnlyList<string> Limitations { get; init; } = [];
}

/// <summary>
/// The machine-readable description of one release (<c>release-manifest.json</c>). It is for people and scripts to check a download;
/// the app never downloads or executes anything based on it.
/// </summary>
public sealed partial record ReleaseManifest
{
    /// <summary>The manifest format version.</summary>
    public const int CurrentSchema = 1;

    /// <summary>Manifest format.</summary>
    public int SchemaVersion { get; init; } = CurrentSchema;

    /// <summary>Product name.</summary>
    public string Product { get; init; } = "AOC Control Center";

    /// <summary>Semantic version of the release.</summary>
    public string Version { get; init; } = "";

    /// <summary>When the build was produced (UTC).</summary>
    public DateTimeOffset BuiltUtc { get; init; }

    /// <summary>Runtime identifier, for example win-x64.</summary>
    public string RuntimeIdentifier { get; init; } = "win-x64";

    /// <summary>Target framework of the bundled runtime, for example net10.0.</summary>
    public string Framework { get; init; } = "";

    /// <summary>Files of the release with their checksums.</summary>
    public IReadOnlyList<ReleaseArtifact> Artifacts { get; init; } = [];

    /// <summary>Highest data schema versions this release reads and writes.</summary>
    public IReadOnlyDictionary<string, int> DataSchemas { get; init; } = new Dictionary<string, int>();

    /// <summary>Hardware verification status.</summary>
    public HardwareStatement Hardware { get; init; } = new();

    /// <summary>True only when the artifacts are Authenticode-signed. No certificate exists for v1.0.0, so this is false.</summary>
    public bool CodeSigned { get; init; }

    /// <summary>Serialization options (camelCase, indented).</summary>
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    /// <summary>Serializes the manifest.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, Options);

    /// <summary>Reads a manifest; throws <see cref="InvalidDataException"/> for anything malformed or newer than this reader.</summary>
    public static ReleaseManifest Parse(string json)
    {
        if (json.Length > 1_000_000) throw new InvalidDataException("The manifest is too large.");
        ReleaseManifest? manifest;
        try { manifest = JsonSerializer.Deserialize<ReleaseManifest>(json, Options); }
        catch (JsonException ex) { throw new InvalidDataException("The manifest is not valid JSON.", ex); }
        if (manifest is null) throw new InvalidDataException("The manifest is empty.");
        var problems = manifest.Validate();
        if (problems.Count > 0) throw new InvalidDataException(string.Join(" ", problems));
        return manifest;
    }

    /// <summary>Everything wrong with the manifest (empty when it is valid).</summary>
    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        if (SchemaVersion is < 1 or > CurrentSchema) problems.Add($"Unsupported manifest schema {SchemaVersion}.");
        if (!SemanticVersion.TryParse(Version, out _)) problems.Add($"'{Version}' is not a semantic version.");
        if (Artifacts.Count == 0) problems.Add("The release lists no artifacts.");
        foreach (var a in Artifacts)
        {
            if (a.Name.Length == 0 || a.Name.IndexOfAny(['/', '\\', ':']) >= 0 || a.Name.Contains("..", StringComparison.Ordinal)) problems.Add($"'{a.Name}' must be a plain file name.");
            if (!Sha256Pattern().IsMatch(a.Sha256)) problems.Add($"'{a.Name}' has no valid SHA-256.");
            if (a.Size <= 0) problems.Add($"'{a.Name}' has no size.");
            if (a.Kind is not ("installer" or "portable")) problems.Add($"'{a.Name}' has an unknown kind '{a.Kind}'.");
        }
        return problems;
    }

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex Sha256Pattern();
}

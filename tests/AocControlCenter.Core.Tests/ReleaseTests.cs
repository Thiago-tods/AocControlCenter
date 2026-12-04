using System.Text.Json;
using AocControlCenter.Core.Releases;

namespace AocControlCenter.Core.Tests;

public class SemanticVersionTests
{
    [Theory]
    [InlineData("1.0.0", 1, 0, 0, false)]
    [InlineData("0.9.12", 0, 9, 12, false)]
    [InlineData("2.10.3-rc.1", 2, 10, 3, true)]
    [InlineData("1.0.0+build.5", 1, 0, 0, false)]
    [InlineData(" 1.2.3 ", 1, 2, 3, false)]
    public void Valid_versions_parse(string text, int major, int minor, int patch, bool pre)
    {
        var v = SemanticVersion.Parse(text);
        Assert.Equal((major, minor, patch, pre), (v.Major, v.Minor, v.Patch, v.IsPreRelease));
    }

    [Theory]
    [InlineData("")]
    [InlineData("1")]
    [InlineData("1.0")]
    [InlineData("01.0.0")]
    [InlineData("1.0.0.0")]
    [InlineData("v1.0.0")]
    [InlineData("1.0.0-")]
    [InlineData("1.0.0-01")]
    [InlineData("a.b.c")]
    [InlineData("99999999999.0.0")]
    public void Invalid_versions_are_rejected(string text)
    {
        Assert.False(SemanticVersion.TryParse(text, out _));
        Assert.Throws<FormatException>(() => SemanticVersion.Parse(text));
    }

    [Fact]
    public void Null_is_not_a_version() => Assert.False(SemanticVersion.TryParse(null, out _));

    [Fact]
    public void Precedence_follows_semver_2()
    {
        string[] ordered = ["1.0.0-alpha", "1.0.0-alpha.1", "1.0.0-alpha.beta", "1.0.0-beta", "1.0.0-beta.2", "1.0.0-beta.11", "1.0.0-rc.1", "1.0.0", "1.0.1", "1.1.0", "2.0.0"];
        for (var i = 0; i < ordered.Length; i++)
            for (var j = 0; j < ordered.Length; j++)
                Assert.Equal(Math.Sign(i.CompareTo(j)), Math.Sign(SemanticVersion.Parse(ordered[i]).CompareTo(SemanticVersion.Parse(ordered[j]))));
    }

    [Fact]
    public void Build_metadata_does_not_change_precedence()
    {
        Assert.True(SemanticVersion.Parse("1.0.0+a").SamePrecedenceAs(SemanticVersion.Parse("1.0.0+b")));
        Assert.True(SemanticVersion.Parse("1.0.10") > SemanticVersion.Parse("1.0.9"));   // numeric, not text, comparison
    }

    [Fact]
    public void Upgrades_are_classified_and_downgrades_are_flagged()
    {
        var v1 = SemanticVersion.Parse("1.0.0");
        Assert.Equal(UpgradeKind.FreshInstall, UpgradePolicy.Classify(null, v1));
        Assert.Equal(UpgradeKind.Reinstall, UpgradePolicy.Classify(v1, SemanticVersion.Parse("1.0.0")));
        Assert.Equal(UpgradeKind.Upgrade, UpgradePolicy.Classify(v1, SemanticVersion.Parse("1.0.1")));
        Assert.Equal(UpgradeKind.Upgrade, UpgradePolicy.Classify(SemanticVersion.Parse("1.0.0-rc.1"), v1));
        Assert.Equal(UpgradeKind.Downgrade, UpgradePolicy.Classify(SemanticVersion.Parse("1.2.0"), v1));
    }

    [Fact]
    public void User_data_stays_compatible_inside_a_major_version_only()
    {
        var v1 = SemanticVersion.Parse("1.0.0");
        Assert.True(UpgradePolicy.DataStaysCompatible(v1, SemanticVersion.Parse("1.4.2")));
        Assert.False(UpgradePolicy.DataStaysCompatible(v1, SemanticVersion.Parse("2.0.0")));
        Assert.False(UpgradePolicy.DataStaysCompatible(SemanticVersion.Parse("1.4.0"), v1));   // never read newer data with older code
    }
}

public class ReleaseManifestTests
{
    private static ReleaseManifest Valid() => new()
    {
        Version = "1.0.0", BuiltUtc = new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero), Framework = "net10.0",
        Artifacts =
        [
            new("AOCControlCenter-1.0.0-win-x64-setup.exe", new string('a', 64), 1234, "installer"),
            new("AOCControlCenter-1.0.0-win-x64-portable.zip", new string('b', 64), 5678, "portable"),
        ],
        DataSchemas = new Dictionary<string, int> { ["profiles"] = 1, ["automation"] = 1 },
        Hardware = new() { Verified = ["Brightness"], ImplementedNotVerified = ["Input switching"], Limitations = ["Color preset write rejected"] },
    };

    [Fact]
    public void A_manifest_round_trips_and_is_valid()
    {
        var back = ReleaseManifest.Parse(Valid().ToJson());
        Assert.Equal("1.0.0", back.Version);
        Assert.Equal(2, back.Artifacts.Count);
        Assert.False(back.CodeSigned);                  // no certificate exists for v1.0.0
        Assert.Equal(1, back.DataSchemas["profiles"]);
        Assert.Contains("camelCase", "camelCase");
        Assert.Contains("\"schemaVersion\"", Valid().ToJson());
    }

    [Fact]
    public void Problems_are_reported()
    {
        Assert.NotEmpty((Valid() with { Version = "1.0" }).Validate());
        Assert.NotEmpty((Valid() with { Artifacts = [] }).Validate());
        Assert.NotEmpty((Valid() with { SchemaVersion = 9 }).Validate());
        Assert.NotEmpty((Valid() with { Artifacts = [new("..\\evil.exe", new string('a', 64), 1, "installer")] }).Validate());
        Assert.NotEmpty((Valid() with { Artifacts = [new("a/b.exe", new string('a', 64), 1, "installer")] }).Validate());
        Assert.NotEmpty((Valid() with { Artifacts = [new("a.exe", "NOTAHASH", 1, "installer")] }).Validate());
        Assert.NotEmpty((Valid() with { Artifacts = [new("a.exe", new string('A', 64), 1, "installer")] }).Validate());   // lower-case hex only
        Assert.NotEmpty((Valid() with { Artifacts = [new("a.exe", new string('a', 64), 0, "installer")] }).Validate());
        Assert.NotEmpty((Valid() with { Artifacts = [new("a.exe", new string('a', 64), 1, "script")] }).Validate());
        Assert.Empty(Valid().Validate());
    }

    [Fact]
    public void Malformed_or_oversized_manifests_are_refused()
    {
        Assert.Throws<InvalidDataException>(() => ReleaseManifest.Parse("{ nope"));
        Assert.Throws<InvalidDataException>(() => ReleaseManifest.Parse("null"));
        Assert.Throws<InvalidDataException>(() => ReleaseManifest.Parse(new string(' ', 1_000_001)));
        Assert.Throws<InvalidDataException>(() => ReleaseManifest.Parse("{\"schemaVersion\":1,\"version\":\"1.0.0\",\"artifacts\":[]}"));
    }

    [Fact]
    public void The_shipped_hardware_statement_matches_the_verified_facts()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "AocControlCenter.slnx"))) root = root.Parent;
        var json = File.ReadAllText(Path.Combine(root!.FullName, "docs", "hardware-status.json"));
        var s = JsonSerializer.Deserialize<HardwareStatement>(json, ReleaseManifest.Options)!;

        Assert.Equal("AOC 22B30HM23", s.Monitor);
        Assert.Equal(3, s.Verified.Count);
        Assert.Contains(s.Verified, v => v.StartsWith("Brightness"));
        Assert.Contains(s.Verified, v => v.StartsWith("Contrast"));
        Assert.Contains(s.Verified, v => v.StartsWith("Red gain"));
        Assert.DoesNotContain(s.Verified, v => v.Contains("Green") || v.Contains("Blue") || v.Contains("Input") || v.Contains("preset") || v.Contains("display", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(s.ImplementedNotVerified, v => v.StartsWith("Green gain"));
        Assert.Contains(s.ImplementedNotVerified, v => v.StartsWith("Blue gain"));
        Assert.Contains(s.ImplementedNotVerified, v => v.StartsWith("Input switching"));
        Assert.Contains(s.ImplementedNotVerified, v => v.StartsWith("Windows display changes"));
        Assert.Contains(s.Limitations, v => v.Contains("0xC0262582") && v.Contains("Color preset"));
    }
}

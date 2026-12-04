using System.Globalization;
using System.Text.RegularExpressions;

namespace AocControlCenter.Core.Releases;

/// <summary>A Semantic Versioning 2.0.0 version: <c>major.minor.patch[-prerelease][+build]</c>. Build metadata is kept but never compared.</summary>
public sealed partial record SemanticVersion : IComparable<SemanticVersion>
{
    /// <summary>Major number: incompatible changes (including data that older versions cannot read).</summary>
    public int Major { get; }

    /// <summary>Minor number: backward-compatible features.</summary>
    public int Minor { get; }

    /// <summary>Patch number: backward-compatible fixes.</summary>
    public int Patch { get; }

    /// <summary>Dot-separated pre-release identifiers (empty for a final release).</summary>
    public IReadOnlyList<string> PreRelease { get; }

    /// <summary>Build metadata after the plus sign, or empty.</summary>
    public string Build { get; }

    private SemanticVersion(int major, int minor, int patch, IReadOnlyList<string> pre, string build)
    {
        (Major, Minor, Patch, PreRelease, Build) = (major, minor, patch, pre, build);
    }

    /// <summary>True for a pre-release such as 1.1.0-rc.1.</summary>
    public bool IsPreRelease => PreRelease.Count > 0;

    /// <summary>Parses a version; throws <see cref="FormatException"/> when the text is not a valid semantic version.</summary>
    public static SemanticVersion Parse(string text) =>
        TryParse(text, out var v) ? v : throw new FormatException($"'{text}' is not a semantic version (expected major.minor.patch).");

    /// <summary>Parses a version without throwing.</summary>
    public static bool TryParse(string? text, out SemanticVersion version)
    {
        version = null!;
        if (text is null) return false;
        var m = Pattern().Match(text.Trim());
        if (!m.Success) return false;
        if (!int.TryParse(m.Groups["major"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            || !int.TryParse(m.Groups["minor"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var minor)
            || !int.TryParse(m.Groups["patch"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var patch)) return false;
        var pre = m.Groups["pre"].Success ? m.Groups["pre"].Value.Split('.') : [];
        version = new SemanticVersion(major, minor, patch, pre, m.Groups["build"].Success ? m.Groups["build"].Value : "");
        return true;
    }

    /// <inheritdoc />
    public int CompareTo(SemanticVersion? other)
    {
        if (other is null) return 1;
        var c = Major.CompareTo(other.Major);
        if (c != 0) return c;
        c = Minor.CompareTo(other.Minor);
        if (c != 0) return c;
        c = Patch.CompareTo(other.Patch);
        if (c != 0) return c;
        if (PreRelease.Count == 0 || other.PreRelease.Count == 0) return other.PreRelease.Count.CompareTo(PreRelease.Count);   // a final release beats its pre-releases
        for (var i = 0; i < Math.Min(PreRelease.Count, other.PreRelease.Count); i++)
        {
            var a = PreRelease[i];
            var b = other.PreRelease[i];
            var aNum = a.All(char.IsAsciiDigit);
            var bNum = b.All(char.IsAsciiDigit);
            c = aNum && bNum ? BigCompare(a, b) : aNum ? -1 : bNum ? 1 : string.CompareOrdinal(a, b);
            if (c != 0) return c;
        }
        return PreRelease.Count.CompareTo(other.PreRelease.Count);
    }

    private static int BigCompare(string a, string b)
    {
        a = a.TrimStart('0'); b = b.TrimStart('0');
        return a.Length != b.Length ? a.Length.CompareTo(b.Length) : string.CompareOrdinal(a, b);
    }

    /// <summary>Equal in precedence (build metadata ignored).</summary>
    public bool SamePrecedenceAs(SemanticVersion other) => CompareTo(other) == 0;

    /// <summary>Greater-than operator.</summary>
    public static bool operator >(SemanticVersion a, SemanticVersion b) => a.CompareTo(b) > 0;

    /// <summary>Less-than operator.</summary>
    public static bool operator <(SemanticVersion a, SemanticVersion b) => a.CompareTo(b) < 0;

    /// <summary>Greater-or-equal operator.</summary>
    public static bool operator >=(SemanticVersion a, SemanticVersion b) => a.CompareTo(b) >= 0;

    /// <summary>Less-or-equal operator.</summary>
    public static bool operator <=(SemanticVersion a, SemanticVersion b) => a.CompareTo(b) <= 0;

    /// <inheritdoc />
    public override string ToString() => $"{Major}.{Minor}.{Patch}" + (IsPreRelease ? "-" + string.Join('.', PreRelease) : "") + (Build.Length > 0 ? "+" + Build : "");

    /// <summary>Records compare every member, so equality is value-based on the printed form (build metadata included).</summary>
    public bool Equals(SemanticVersion? other) => other is not null && ToString() == other.ToString();

    /// <inheritdoc />
    public override int GetHashCode() => ToString().GetHashCode(StringComparison.Ordinal);

    [GeneratedRegex(@"^(?<major>0|[1-9]\d*)\.(?<minor>0|[1-9]\d*)\.(?<patch>0|[1-9]\d*)(?:-(?<pre>(?:0|[1-9]\d*|\d*[A-Za-z-][0-9A-Za-z-]*)(?:\.(?:0|[1-9]\d*|\d*[A-Za-z-][0-9A-Za-z-]*))*))?(?:\+(?<build>[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?$")]
    private static partial Regex Pattern();
}

/// <summary>What installing <c>candidate</c> over <c>installed</c> means.</summary>
public enum UpgradeKind
{
    /// <summary>Nothing is installed.</summary>
    FreshInstall,
    /// <summary>The candidate is newer.</summary>
    Upgrade,
    /// <summary>The same version (a repair or reinstall).</summary>
    Reinstall,
    /// <summary>The candidate is older than what is installed; the installer refuses this.</summary>
    Downgrade,
}

/// <summary>The upgrade rules shared by the installer script, the release manifest and the documentation.</summary>
public static class UpgradePolicy
{
    /// <summary>Classifies an installation.</summary>
    public static UpgradeKind Classify(SemanticVersion? installed, SemanticVersion candidate) =>
        installed is null ? UpgradeKind.FreshInstall
        : candidate > installed ? UpgradeKind.Upgrade
        : candidate < installed ? UpgradeKind.Downgrade
        : UpgradeKind.Reinstall;

    /// <summary>
    /// True when user data written by <paramref name="installed"/> stays readable after installing <paramref name="candidate"/>.
    /// Within one major version the data schema only grows (older files are migrated on load); a new major version may change it,
    /// and then the release notes say so and the previous files are kept aside before migration.
    /// </summary>
    public static bool DataStaysCompatible(SemanticVersion installed, SemanticVersion candidate) => candidate.Major == installed.Major && candidate >= installed;
}

using System.Globalization;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Results;

namespace AocControlCenter.Core.Display;

/// <summary>
/// A refresh rate as an exact fraction (<c>60000/1001</c> is 59.94 Hz, not 60). Comparison uses integer cross-multiplication,
/// never floating point. A numerator of 0 means "hardware default" (Windows reports 0 or 1 for it).
/// </summary>
public readonly struct RefreshRate : IEquatable<RefreshRate>, IComparable<RefreshRate>
{
    /// <summary>Creates a rate. A zero denominator is treated as 1.</summary>
    public RefreshRate(uint numerator, uint denominator)
    {
        Numerator = numerator;
        Denominator = denominator == 0 ? 1u : denominator;
    }

    /// <summary>Hz numerator.</summary>
    public uint Numerator { get; }

    /// <summary>Hz denominator (never 0).</summary>
    public uint Denominator { get; }

    /// <summary>The "hardware default" marker.</summary>
    public static RefreshRate Default => new(0, 1);

    /// <summary>A whole-number rate. Windows' 0 and 1 mean "hardware default".</summary>
    public static RefreshRate FromHz(int hz) => hz <= 1 ? Default : new((uint)hz, 1);

    /// <summary>True for the "hardware default" marker.</summary>
    public bool IsDefault => Numerator == 0;

    /// <summary>The rate rounded to a whole number of Hz using integer arithmetic (59.94 → 60, 143.981 → 144).</summary>
    public int NominalHz => (int)((2UL * Numerator + Denominator) / (2UL * Denominator));

    /// <summary>Exact comparison of two rates as fractions.</summary>
    public bool Equals(RefreshRate other) => (ulong)Numerator * other.Denominator == (ulong)other.Numerator * Denominator;

    /// <summary>True when both rates round to the same whole number of Hz. This is how a rational rate from the display path is matched to a listed integer mode.</summary>
    public bool SameNominal(RefreshRate other) => NominalHz == other.NominalHz;

    /// <inheritdoc />
    public int CompareTo(RefreshRate other) => ((ulong)Numerator * other.Denominator).CompareTo((ulong)other.Numerator * Denominator);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is RefreshRate r && Equals(r);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var g = Gcd(Numerator, Denominator);
        return g == 0 ? 0 : HashCode.Combine(Numerator / g, Denominator / g);
    }

    /// <summary>Equality operator (exact).</summary>
    public static bool operator ==(RefreshRate a, RefreshRate b) => a.Equals(b);

    /// <summary>Inequality operator (exact).</summary>
    public static bool operator !=(RefreshRate a, RefreshRate b) => !a.Equals(b);

    /// <summary>Greater-than (exact).</summary>
    public static bool operator >(RefreshRate a, RefreshRate b) => a.CompareTo(b) > 0;

    /// <summary>Less-than (exact).</summary>
    public static bool operator <(RefreshRate a, RefreshRate b) => a.CompareTo(b) < 0;

    private static uint Gcd(uint a, uint b)
    {
        while (b != 0) (a, b) = (b, a % b);
        return a;
    }

    /// <summary>
    /// Formats the rate with up to three decimals using integer arithmetic: <c>144 Hz</c>, <c>59.94 Hz</c>, or
    /// "hardware default" as <c>0 Hz</c> (the UI substitutes its own text).
    /// </summary>
    public override string ToString()
    {
        if (IsDefault) return "0 Hz";
        var whole = Numerator / Denominator;
        var thousandths = (uint)(((ulong)(Numerator % Denominator) * 1000 + Denominator / 2) / Denominator);
        if (thousandths >= 1000) { whole++; thousandths = 0; }
        if (thousandths == 0) return $"{whole} Hz";
        return $"{whole}.{thousandths:000}".TrimEnd('0') + " Hz";
    }

    /// <summary>
    /// Parses <c>144</c>, <c>144 Hz</c>, <c>59.94</c>, <c>59,94 Hz</c> or <c>60000/1001</c> exactly (decimals become
    /// fractions over a power of ten; nothing is converted to floating point).
    /// </summary>
    public static bool TryParse(string? text, out RefreshRate rate)
    {
        rate = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var t = text.Trim();
        if (t.EndsWith("Hz", StringComparison.OrdinalIgnoreCase)) t = t[..^2].Trim();
        if (t.Length == 0) return false;

        var slash = t.IndexOf('/');
        if (slash >= 0)
        {
            if (!uint.TryParse(t[..slash].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ||
                !uint.TryParse(t[(slash + 1)..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var d) || d == 0) return false;
            rate = new RefreshRate(n, d);
            return true;
        }

        t = t.Replace(',', '.');
        var dot = t.IndexOf('.');
        var intPart = dot < 0 ? t : t[..dot];
        var fracPart = dot < 0 ? "" : t[(dot + 1)..];
        if (fracPart.Length > 6 || intPart.Length == 0 && fracPart.Length == 0) return false;
        if (!ulong.TryParse(intPart.Length == 0 ? "0" : intPart, NumberStyles.None, CultureInfo.InvariantCulture, out var whole) ||
            fracPart.Length > 0 && !ulong.TryParse(fracPart, NumberStyles.None, CultureInfo.InvariantCulture, out _)) return false;
        ulong scale = 1;
        for (var i = 0; i < fracPart.Length; i++) scale *= 10;
        var frac = fracPart.Length == 0 ? 0UL : ulong.Parse(fracPart, CultureInfo.InvariantCulture);
        var num = whole * scale + frac;
        if (num > uint.MaxValue || scale > uint.MaxValue) return false;
        rate = new RefreshRate((uint)num, (uint)scale);
        return true;
    }
}

/// <summary>A width × height pair in pixels.</summary>
/// <param name="Width">Width in pixels.</param>
/// <param name="Height">Height in pixels.</param>
public readonly record struct DisplayResolution(int Width, int Height) : IComparable<DisplayResolution>
{
    /// <inheritdoc />
    public int CompareTo(DisplayResolution other) => ((long)Width * Height).CompareTo((long)other.Width * other.Height) is var c and not 0 ? c : Width.CompareTo(other.Width);

    /// <summary>Formats as <c>1280 × 960</c>.</summary>
    public override string ToString() => $"{Width} × {Height}";

    /// <summary>Parses <c>1280x960</c>, <c>1280 × 960</c> or <c>1280*960</c>.</summary>
    public static bool TryParse(string? text, out DisplayResolution resolution)
    {
        resolution = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Split(['x', 'X', '×', '*'], StringSplitOptions.TrimEntries);
        if (parts.Length != 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var w) ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var h) || w <= 0 || h <= 0) return false;
        resolution = new DisplayResolution(w, h);
        return true;
    }
}

/// <summary>
/// One display mode. <see cref="Width"/> and <see cref="Height"/> are always the unrotated (landscape) size of the panel mode;
/// the orientation is held separately, so the same list is valid in every orientation.
/// </summary>
/// <param name="Width">Landscape width in pixels.</param>
/// <param name="Height">Landscape height in pixels.</param>
/// <param name="RefreshRate">Exact refresh rate.</param>
/// <param name="BitsPerPixel">Color depth.</param>
/// <param name="Interlaced">True for interlaced scan-out, false for progressive.</param>
public sealed record DisplayMode(int Width, int Height, RefreshRate RefreshRate, int BitsPerPixel = 32, bool Interlaced = false)
{
    /// <summary>The resolution.</summary>
    public DisplayResolution Resolution => new(Width, Height);

    /// <summary>True when width, height, whole-Hz rate, scan type and depth are identical (a listed integer mode vs a mode read from the display path).</summary>
    public bool SameAs(DisplayMode other) =>
        Width == other.Width && Height == other.Height && RefreshRate.SameNominal(other.RefreshRate) &&
        Interlaced == other.Interlaced && BitsPerPixel == other.BitsPerPixel;
}

/// <summary>
/// Identifies one display. The monitor device path (which includes the instance) is the primary key; the GDI name
/// (<c>\\.\DISPLAY11</c>) can change between sessions and is only a fallback. An enumeration index is never an identity.
/// </summary>
/// <param name="GdiDeviceName">Windows display name, for example <c>\\.\DISPLAY11</c>.</param>
/// <param name="MonitorDevicePath">Windows monitor device interface path, unique per monitor instance.</param>
/// <param name="HardwareId">PnP hardware ID such as <c>AOC2203</c>.</param>
/// <param name="FriendlyName">Name from the monitor's EDID, such as <c>22B30HM23</c>.</param>
public sealed record DisplayIdentity(string GdiDeviceName, string? MonitorDevicePath, string? HardwareId, string? FriendlyName)
{
    /// <summary>Stable key: the device path, otherwise hardware ID plus display name.</summary>
    public string Key => !string.IsNullOrEmpty(MonitorDevicePath) ? MonitorDevicePath.ToUpperInvariant() : $"{HardwareId}|{GdiDeviceName}".ToUpperInvariant();

    /// <summary>True when both identities describe the same display. Device paths decide when both have one; otherwise hardware ID and display name must both match.</summary>
    public bool Matches(DisplayIdentity other)
    {
        if (!string.IsNullOrEmpty(MonitorDevicePath) && !string.IsNullOrEmpty(other.MonitorDevicePath))
            return string.Equals(MonitorDevicePath, other.MonitorDevicePath, StringComparison.OrdinalIgnoreCase);
        return HardwareId is not null && string.Equals(HardwareId, other.HardwareId, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(GdiDeviceName, other.GdiDeviceName, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>A display as Windows reports it right now.</summary>
public sealed record DisplayDescriptor
{
    /// <summary>Identity.</summary>
    public required DisplayIdentity Identity { get; init; }
    /// <summary>True for the primary display.</summary>
    public bool IsPrimary { get; init; }
    /// <summary>True when the display is attached to the desktop (connection status).</summary>
    public bool IsActive { get; init; } = true;
    /// <summary>Left edge in virtual-screen coordinates.</summary>
    public int PositionX { get; init; }
    /// <summary>Top edge in virtual-screen coordinates.</summary>
    public int PositionY { get; init; }
    /// <summary>Current mode (landscape-normalized).</summary>
    public required DisplayMode Current { get; init; }
    /// <summary>Current orientation.</summary>
    public DisplayOrientation Orientation { get; init; } = DisplayOrientation.Landscape;
    /// <summary>The exact rate from the display path when Windows reports one (for example 60000/1001), else null.</summary>
    public RefreshRate? ExactRefreshRate { get; init; }
    /// <summary>Connector type.</summary>
    public DisplayOutputTechnology Connection { get; init; }
    /// <summary>Graphics adapter description.</summary>
    public string? AdapterDescription { get; init; }
    /// <summary>Effective DPI of this display for a per-monitor aware process, or null when it could not be read.</summary>
    public uint? EffectiveDpi { get; init; }
    /// <summary>Modes Windows lists for this display (landscape-normalized, de-duplicated).</summary>
    public IReadOnlyList<DisplayMode> Modes { get; init; } = [];

    /// <summary>Windows scaling in percent (96 DPI = 100 %), or null.</summary>
    public int? ScalingPercent => EffectiveDpi is { } d ? (int)((d * 100UL + 48) / 96) : null;

    /// <summary>The current rate: the exact one when the display path gave it, otherwise the listed rate.</summary>
    public RefreshRate CurrentRefreshRate => ExactRefreshRate ?? Current.RefreshRate;

    /// <summary>The size as the user sees it (swapped when the display is rotated to portrait).</summary>
    public DisplayResolution EffectiveResolution => Orientation is DisplayOrientation.Portrait or DisplayOrientation.PortraitFlipped
        ? new DisplayResolution(Current.Height, Current.Width) : Current.Resolution;
}

/// <summary>The state of one display inside a snapshot.</summary>
/// <param name="Identity">Which display.</param>
/// <param name="IsPrimary">Primary flag.</param>
/// <param name="PositionX">Left edge.</param>
/// <param name="PositionY">Top edge.</param>
/// <param name="Mode">Mode (landscape-normalized).</param>
/// <param name="Orientation">Orientation.</param>
public sealed record DisplaySnapshotEntry(
    DisplayIdentity Identity, bool IsPrimary, int PositionX, int PositionY, DisplayMode Mode, DisplayOrientation Orientation);

/// <summary>The complete display configuration at one moment: every active display, so a rollback can restore all of it.</summary>
public sealed record DisplayConfigurationSnapshot
{
    /// <summary>Unique id.</summary>
    public required Guid Id { get; init; }
    /// <summary>When it was taken.</summary>
    public required DateTimeOffset TakenAtUtc { get; init; }
    /// <summary>Why it was taken, for people reading the file.</summary>
    public string Reason { get; init; } = "";
    /// <summary>One entry per active display.</summary>
    public IReadOnlyList<DisplaySnapshotEntry> Displays { get; init; } = [];

    /// <summary>Builds a snapshot from what Windows reports now.</summary>
    public static DisplayConfigurationSnapshot From(IEnumerable<DisplayDescriptor> displays, string reason, DateTimeOffset now) => new()
    {
        Id = Guid.NewGuid(), TakenAtUtc = now, Reason = reason,
        Displays = displays.Where(d => d.IsActive)
            .Select(d => new DisplaySnapshotEntry(d.Identity, d.IsPrimary, d.PositionX, d.PositionY, d.Current, d.Orientation)).ToList(),
    };

    /// <summary>The entry for <paramref name="identity"/>, or null.</summary>
    public DisplaySnapshotEntry? Find(DisplayIdentity identity) => Displays.FirstOrDefault(e => e.Identity.Matches(identity));
}

/// <summary>A request to put one display into a mode.</summary>
/// <param name="Target">The display, by identity.</param>
/// <param name="Mode">The wanted mode (landscape-normalized).</param>
/// <param name="Orientation">The wanted orientation.</param>
public sealed record DisplayModeRequest(DisplayIdentity Target, DisplayMode Mode, DisplayOrientation Orientation);

/// <summary>Why a request was or was not acceptable.</summary>
public enum DisplayValidationOutcome
{
    /// <summary>The request can be applied.</summary>
    Valid,
    /// <summary>The display is already in exactly this mode; nothing to do.</summary>
    NoChange,
    /// <summary>The request is malformed (zero size, unknown orientation).</summary>
    InvalidRequest,
    /// <summary>No connected display matches the identity.</summary>
    DisplayNotFound,
    /// <summary>The display is known but not attached to the desktop.</summary>
    DisplayInactive,
    /// <summary>The display does not list this resolution.</summary>
    UnsupportedResolution,
    /// <summary>The display lists the resolution, but not at this refresh rate.</summary>
    UnsupportedRefreshRate,
    /// <summary>The display lists the resolution and rate, but not with this scan type or depth.</summary>
    UnsupportedMode,
    /// <summary>The display or driver rejected the orientation.</summary>
    UnsupportedOrientation,
    /// <summary>Windows itself rejected the mode when asked to test it (no change is made by the test).</summary>
    RejectedByWindows,
}

/// <summary>Result of validating a request.</summary>
/// <param name="Outcome">The verdict.</param>
/// <param name="Message">Plain-language explanation.</param>
/// <param name="Display">The display the request resolved to, when it was found.</param>
/// <param name="Error">Native error, for <see cref="DisplayValidationOutcome.RejectedByWindows"/>.</param>
public sealed record DisplayModeValidationResult(DisplayValidationOutcome Outcome, string Message, DisplayDescriptor? Display = null, HardwareError? Error = null)
{
    /// <summary>True when the request may be applied.</summary>
    public bool IsValid => Outcome == DisplayValidationOutcome.Valid;
}

/// <summary>How a display change ended.</summary>
public enum DisplayChangeStatus
{
    /// <summary>Applied and verified; waiting for the user to keep or revert it.</summary>
    PendingConfirmation,
    /// <summary>The user kept the change.</summary>
    Confirmed,
    /// <summary>Nothing was applied: the request was not valid, or another change is waiting for confirmation.</summary>
    Rejected,
    /// <summary>The display was already in that mode.</summary>
    NoChange,
    /// <summary>Windows refused the change; the configuration was not changed (or was restored).</summary>
    NativeFailure,
    /// <summary>Windows accepted the change but the resulting configuration is not what was requested; it was rolled back.</summary>
    VerificationFailed,
    /// <summary>The user chose Revert and the original configuration was restored and verified.</summary>
    Reverted,
    /// <summary>The confirmation time ran out and the original configuration was restored and verified.</summary>
    RevertedByTimeout,
    /// <summary>The display disappeared while a change was pending or being applied.</summary>
    DisplayDisconnected,
    /// <summary>The operation was cancelled; the original configuration was restored if anything had changed.</summary>
    Cancelled,
    /// <summary>The original configuration could NOT be restored. See the manual recovery instructions.</summary>
    RecoveryFailed,
}

/// <summary>Result of a display change step.</summary>
public sealed record DisplayChangeResult
{
    /// <summary>How it ended.</summary>
    public required DisplayChangeStatus Status { get; init; }
    /// <summary>Plain-language summary (English; the UI localizes from <see cref="Status"/>).</summary>
    public string Message { get; init; } = "";
    /// <summary>Validation outcome when the request was rejected.</summary>
    public DisplayModeValidationResult? Validation { get; init; }
    /// <summary>The configuration before the change.</summary>
    public DisplayConfigurationSnapshot? Before { get; init; }
    /// <summary>The configuration read back after the change (or after rollback).</summary>
    public DisplayConfigurationSnapshot? After { get; init; }
    /// <summary>Where the recovery snapshot was saved.</summary>
    public string? SnapshotLocation { get; init; }
    /// <summary>Native error, when Windows failed.</summary>
    public HardwareError? Error { get; init; }
    /// <summary>When recovery failed: why.</summary>
    public HardwareError? RecoveryError { get; init; }
    /// <summary>True when the change is kept for this session only because it could not be written to the registry.</summary>
    public bool NotPersisted { get; init; }

    /// <summary>True when the display configuration is back to (or was never moved from) the original.</summary>
    public bool IsSafe => Status is not (DisplayChangeStatus.PendingConfirmation or DisplayChangeStatus.RecoveryFailed);
}

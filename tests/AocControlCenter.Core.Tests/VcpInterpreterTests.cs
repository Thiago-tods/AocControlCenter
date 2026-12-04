using AocControlCenter.Core.Results;
using AocControlCenter.Core.Vcp;

namespace AocControlCenter.Core.Tests;

public class VcpInterpreterTests
{
    [Fact]
    public void Continuous_value_reports_current_maximum_and_percent()
    {
        var v = VcpInterpreter.Interpret(0x10, VcpFeatureKind.Continuous, 25, 100, 1, out var bad);
        Assert.Null(bad);
        Assert.Equal(25u, v.Current);
        Assert.Equal(100u, v.Maximum);
        Assert.Equal(25.0, v.Percent);
        Assert.Equal(VcpCodeType.SetParameter, v.TypeCode);
    }

    [Fact]
    public void Continuous_current_above_maximum_is_flagged()
    {
        VcpInterpreter.Interpret(0x10, VcpFeatureKind.Continuous, 200, 100, 1, out var bad);
        Assert.NotNull(bad);
    }

    [Fact]
    public void Continuous_zero_maximum_with_nonzero_current_is_flagged()
    {
        VcpInterpreter.Interpret(0x10, VcpFeatureKind.Continuous, 5, 0, 1, out var bad);
        Assert.NotNull(bad);
    }

    [Fact]
    public void Continuous_all_zero_is_valid_without_percent()
    {
        var v = VcpInterpreter.Interpret(0x10, VcpFeatureKind.Continuous, 0, 0, 1, out var bad);
        Assert.Null(bad);
        Assert.Null(v.Percent);
    }

    [Theory]
    [InlineData(0x60, 0x11, "HDMI-1")]
    [InlineData(0x60, 0x0F, "DisplayPort-1")]
    [InlineData(0x60, 0x01, "VGA-1")]
    [InlineData(0x14, 0x05, "6500 K")]
    [InlineData(0x14, 0x01, "sRGB")]
    public void Non_continuous_values_are_described(int code, int value, string expected)
    {
        var v = VcpInterpreter.Interpret((byte)code, VcpFeatureKind.NonContinuous, (uint)value, 0xFFFF, 1, out var bad);
        Assert.Null(bad);
        Assert.Equal(expected, v.Description);
        Assert.Null(v.Maximum);
    }

    [Fact]
    public void Non_continuous_uses_low_byte_only()
    {
        var v = VcpInterpreter.Interpret(0x60, VcpFeatureKind.NonContinuous, 0x0F11, 0, 1, out _);
        Assert.Equal("HDMI-1", v.Description);
        Assert.Equal(0x0F11u, v.Current);
    }

    [Fact]
    public void Unknown_non_continuous_value_has_no_description()
    {
        var v = VcpInterpreter.Interpret(0x60, VcpFeatureKind.NonContinuous, 0xEE, 0, 1, out _);
        Assert.Null(v.Description);
    }

    [Theory]
    [InlineData(0, VcpCodeType.Momentary)]
    [InlineData(1, VcpCodeType.SetParameter)]
    [InlineData(7, VcpCodeType.Unknown)]
    public void Native_type_maps(int native, VcpCodeType expected) =>
        Assert.Equal(expected, VcpInterpreter.ToCodeType(native));

    [Fact]
    public void Catalog_contains_exactly_the_provisional_targets_and_unknown_codes_are_absent()
    {
        Assert.Equal(
            new byte[] { 0x10, 0x12, 0x14, 0x16, 0x18, 0x1A, 0x60, 0x62 },
            VcpCatalog.DiagnosticTargets.Select(t => t.Code));
        Assert.Null(VcpCatalog.Find(0xDC));
        Assert.Equal("Brightness", VcpCatalog.Find(0x10)!.Name);
    }

    [Fact]
    public void Error_formats_win32_code_as_hex_and_distinguishes_from_value()
    {
        var e = HardwareError.FromWin32("Op", unchecked((int)0xC0262582));
        Assert.Equal("0xC0262582", e.Win32CodeHex);
        var fail = HardwareOperationResult.Failure<int>(e);
        Assert.False(fail.IsSuccess);
        Assert.Throws<InvalidOperationException>(() => fail.Value);
        var ok = HardwareOperationResult.Success(3);
        Assert.Equal(3, ok.Value);
        Assert.Throws<InvalidOperationException>(() => ok.Error);
    }
}

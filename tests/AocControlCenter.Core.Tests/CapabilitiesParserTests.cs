using AocControlCenter.Core.Capabilities;
using AocControlCenter.Core.Vcp;

namespace AocControlCenter.Core.Tests;

public class CapabilitiesParserTests
{
    private const string Typical =
        "(prot(monitor)type(LCD)model(TEST)cmds(01 02 03 07 0C E3 F3)" +
        "vcp(02 04 05 08 10 12 14(01 05 0B) 16 18 1A 60(01 03 0F 11) 62 DC(00 03) DF)" +
        "mccs_ver(2.2)asset_eep(40)mpu(01)mswhql(1))";

    [Fact]
    public void Parses_header_fields()
    {
        var c = CapabilitiesParser.Parse(Typical);
        Assert.True(c.IsWellFormed);
        Assert.Equal("monitor", c.Protocol);
        Assert.Equal("LCD", c.DisplayType);
        Assert.Equal("TEST", c.Model);
        Assert.Equal("2.2", c.MccsVersion);
        Assert.Equal(new byte[] { 0x01, 0x02, 0x03, 0x07, 0x0C, 0xE3, 0xF3 }, c.Commands);
    }

    [Fact]
    public void Preserves_unrecognized_groups()
    {
        var c = CapabilitiesParser.Parse(Typical);
        Assert.Contains("asset_eep", c.UnrecognizedGroups);
        Assert.Contains("mswhql", c.UnrecognizedGroups);
    }

    [Fact]
    public void Extracts_vcp_codes_sorted_with_and_without_values()
    {
        var c = CapabilitiesParser.Parse(Typical);
        Assert.Equal(
            new byte[] { 0x02, 0x04, 0x05, 0x08, 0x10, 0x12, 0x14, 0x16, 0x18, 0x1A, 0x60, 0x62, 0xDC, 0xDF },
            c.VcpFeatures.Select(f => f.Code));
        Assert.Null(c.FindFeature(0x10)!.Values);
        Assert.Equal(new byte[] { 0x01, 0x03, 0x0F, 0x11 }, c.FindFeature(0x60)!.Values!.Select(v => v.Value));
    }

    [Fact]
    public void Nested_value_groups_are_captured()
    {
        var c = CapabilitiesParser.Parse("(vcp(14(01 0B(01 02) 05) 60(11)))");
        var values = c.FindFeature(0x14)!.Values!;
        Assert.Equal(new byte[] { 0x01, 0x0B, 0x05 }, values.Select(v => v.Value));
        Assert.Equal(new byte[] { 0x01, 0x02 }, values.Single(v => v.Value == 0x0B).SubValues);
        Assert.True(c.IsWellFormed);
    }

    [Fact]
    public void Deeply_nested_groups_do_not_crash()
    {
        var s = "(vcp(14(" + string.Concat(Enumerable.Repeat("01(", 200)) + new string(')', 205) + "))";
        var c = CapabilitiesParser.Parse(s);
        Assert.NotEmpty(c.Issues);
    }

    [Fact]
    public void Tolerates_whitespace_before_value_group_and_missing_outer_parens()
    {
        var c = CapabilitiesParser.Parse("prot(monitor) vcp(10 60 (01 11)) mccs_ver(3.0)");
        Assert.Equal("3.0", c.MccsVersion);
        Assert.Equal(new byte[] { 0x01, 0x11 }, c.FindFeature(0x60)!.Values!.Select(v => v.Value));
    }

    [Fact]
    public void Is_case_insensitive_for_group_names_and_hex()
    {
        var c = CapabilitiesParser.Parse("(PROT(monitor)VCP(1a e3))");
        Assert.Equal(new byte[] { 0x1A, 0xE3 }, c.VcpFeatures.Select(f => f.Code));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\0\0\0")]
    public void Empty_input_yields_no_capabilities_and_unknown_support(string? input)
    {
        var c = CapabilitiesParser.Parse(input);
        Assert.False(c.HasContent);
        Assert.False(c.HasVcpGroup);
        Assert.Empty(c.VcpFeatures);
        Assert.NotEmpty(c.Issues);
        Assert.Equal(FeatureSupport.Unknown, c.GetSupport(0x10));
    }

    [Fact]
    public void Missing_vcp_group_means_support_is_unknown_not_unsupported()
    {
        var c = CapabilitiesParser.Parse("(prot(monitor)type(LCD))");
        Assert.False(c.HasVcpGroup);
        Assert.Equal(FeatureSupport.Unknown, c.GetSupport(0x10));
        Assert.Contains(c.Issues, i => i.Contains("vcp"));
    }

    [Fact]
    public void Listed_and_unlisted_codes_report_support_correctly()
    {
        var c = CapabilitiesParser.Parse("(vcp(10 12))");
        Assert.Equal(FeatureSupport.Supported, c.GetSupport(0x10));
        Assert.Equal(FeatureSupport.Unsupported, c.GetSupport(0x62));
    }

    [Theory]
    [InlineData("(vcp(10 12")]                     // truncated
    [InlineData("(vcp(10 12))))")]                 // extra closers
    [InlineData("(vcp(ZZ 10 123 GG(01)))")]        // bad codes
    [InlineData("((((")]
    [InlineData("))))")]
    [InlineData("(vcp(10(01 XX 02)))")]            // bad value
    [InlineData("garbage without structure")]
    public void Malformed_input_never_throws_and_reports_issues(string input)
    {
        var c = CapabilitiesParser.Parse(input);
        Assert.NotEmpty(c.Issues);
        Assert.False(c.IsWellFormed);
    }

    [Fact]
    public void Truncated_string_keeps_what_was_parsed()
    {
        var c = CapabilitiesParser.Parse("(prot(monitor)vcp(10 12 60(01 11");
        Assert.Equal("monitor", c.Protocol);
        Assert.Equal(new byte[] { 0x10, 0x12, 0x60 }, c.VcpFeatures.Select(f => f.Code));
        Assert.Contains(c.Issues, i => i.Contains("Unterminated"));
    }

    [Fact]
    public void Invalid_codes_are_skipped_not_fabricated()
    {
        var c = CapabilitiesParser.Parse("(vcp(10 ZZ 12))");
        Assert.Equal(new byte[] { 0x10, 0x12 }, c.VcpFeatures.Select(f => f.Code));
    }

    [Fact]
    public void Duplicate_codes_keep_first_and_report()
    {
        var c = CapabilitiesParser.Parse("(vcp(60(01) 60(11)))");
        Assert.Single(c.VcpFeatures);
        Assert.Equal((byte)0x01, c.FindFeature(0x60)!.Values![0].Value);
        Assert.Contains(c.Issues, i => i.Contains("Duplicate"));
    }

    [Fact]
    public void Trailing_nul_garbage_is_ignored()
    {
        var c = CapabilitiesParser.Parse("(vcp(10))\0junk(that(is)ignored");
        Assert.True(c.IsWellFormed);
        Assert.Equal("(vcp(10))", c.RawString);
    }

    [Fact]
    public void Random_input_never_throws()
    {
        var rng = new Random(12345);
        const string alphabet = "()  0123456789ABCDEFabcdefxyz_\r\n\0";
        for (var i = 0; i < 3000; i++)
        {
            var s = new string(Enumerable.Range(0, rng.Next(0, 80)).Select(_ => alphabet[rng.Next(alphabet.Length)]).ToArray());
            var ex = Record.Exception(() => CapabilitiesParser.Parse(s));
            Assert.Null(ex);
        }
    }
}

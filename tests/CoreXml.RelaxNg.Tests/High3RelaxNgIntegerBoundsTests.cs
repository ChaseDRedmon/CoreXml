using System.Diagnostics;
using CoreXml.RelaxNg;
using Xunit;

namespace CoreXml.RelaxNg.Tests;

public sealed class High3RelaxNgIntegerBoundsTests
{
    [Fact]
    public void MultiMegabyteIntegerPayloads_FailClosedQuicklyWithoutBigIntegerCpuBlowup()
    {
        RelaxNgSchema intSchema = RelaxNgSchema.CompileCompact("element v { xsd:int }");
        RelaxNgSchema integerSchema = RelaxNgSchema.CompileCompact("element v { xsd:integer }");

        string twoMbLeadingZeros = new string('0', 2_000_000) + "42";
        string twoMbNines = new('9', 2_000_000);

        var sw = Stopwatch.StartNew();
        Assert.False(intSchema.Validate($"<v>{twoMbLeadingZeros}</v>").IsValid);
        Assert.False(intSchema.Validate($"<v>{twoMbNines}</v>").IsValid);
        Assert.False(integerSchema.Validate($"<v>{twoMbLeadingZeros}</v>").IsValid);
        Assert.False(integerSchema.Validate($"<v>{twoMbNines}</v>").IsValid);
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"Multi-MB integer validation took too long: {sw.Elapsed}");
    }

    [Fact]
    public void BoundedLeadingZeros_AndSignificantDigitCaps_AreEnforced()
    {
        RelaxNgSchema intSchema = RelaxNgSchema.CompileCompact("element v { xsd:int }");
        RelaxNgSchema integerSchema = RelaxNgSchema.CompileCompact("element v { xsd:integer }");

        // Leading zeros within 65,536 lexical length validate cleanly.
        string fiftyKLeadingZeros = new string('0', 50_000) + "42";
        Assert.True(intSchema.Validate($"<v>{fiftyKLeadingZeros}</v>").IsValid);
        Assert.True(integerSchema.Validate($"<v>{fiftyKLeadingZeros}</v>").IsValid);
        Assert.True(integerSchema.Validate($"<v>-{fiftyKLeadingZeros}</v>").IsValid);

        // Exceeding 65,536 lexical length fails closed.
        string overLexicalCap = new string('0', 65_536) + "1";
        Assert.False(intSchema.Validate($"<v>{overLexicalCap}</v>").IsValid);
        Assert.False(integerSchema.Validate($"<v>{overLexicalCap}</v>").IsValid);

        // Significant digit cap (1024) for arbitrary-precision xsd:integer.
        string maxDigits = new('9', 1024);
        string overDigits = new('9', 1025);
        Assert.True(integerSchema.Validate($"<v>{maxDigits}</v>").IsValid);
        Assert.True(integerSchema.Validate($"<v>-{maxDigits}</v>").IsValid);
        Assert.False(integerSchema.Validate($"<v>{overDigits}</v>").IsValid);
        Assert.False(integerSchema.Validate($"<v>-{overDigits}</v>").IsValid);
    }

    [Theory]
    [InlineData("xsd:long", "-9223372036854775808", true)]
    [InlineData("xsd:long", "9223372036854775807", true)]
    [InlineData("xsd:long", "-000000000000000000000009223372036854775808", true)]
    [InlineData("xsd:long", "-9223372036854775809", false)]
    [InlineData("xsd:long", "9223372036854775808", false)]
    [InlineData("xsd:unsignedLong", "0", true)]
    [InlineData("xsd:unsignedLong", "-0", true)]
    [InlineData("xsd:unsignedLong", "18446744073709551615", true)]
    [InlineData("xsd:unsignedLong", "+000018446744073709551615", true)]
    [InlineData("xsd:unsignedLong", "18446744073709551616", false)]
    [InlineData("xsd:unsignedLong", "-1", false)]
    [InlineData("xsd:int", "-2147483648", true)]
    [InlineData("xsd:int", "2147483647", true)]
    [InlineData("xsd:int", "2147483648", false)]
    [InlineData("xsd:short", "-32768", true)]
    [InlineData("xsd:short", "32767", true)]
    [InlineData("xsd:short", "32768", false)]
    [InlineData("xsd:byte", "-128", true)]
    [InlineData("xsd:byte", "127", true)]
    [InlineData("xsd:byte", "128", false)]
    [InlineData("xsd:unsignedInt", "4294967295", true)]
    [InlineData("xsd:unsignedInt", "4294967296", false)]
    [InlineData("xsd:unsignedShort", "65535", true)]
    [InlineData("xsd:unsignedShort", "65536", false)]
    [InlineData("xsd:unsignedByte", "255", true)]
    [InlineData("xsd:unsignedByte", "256", false)]
    [InlineData("xsd:positiveInteger", "0", false)]
    [InlineData("xsd:positiveInteger", "1", true)]
    [InlineData("xsd:negativeInteger", "0", false)]
    [InlineData("xsd:negativeInteger", "-1", true)]
    [InlineData("xsd:nonNegativeInteger", "-0", true)]
    [InlineData("xsd:nonNegativeInteger", "-1", false)]
    [InlineData("xsd:nonPositiveInteger", "0", true)]
    [InlineData("xsd:nonPositiveInteger", "1", false)]
    public void FixedWidthAndSignedIntegerBoundaries_ValidateAccurately(string xsdType, string lexical, bool expectedValid)
    {
        RelaxNgSchema schema = RelaxNgSchema.CompileCompact($"element v {{ {xsdType} }}");
        Assert.Equal(expectedValid, schema.Validate($"<v>{lexical}</v>").IsValid);
    }

    [Fact]
    public void ExactDecimal_TrailingFractionalZerosValid_Over1024SignificantDigitsFailClosed()
    {
        RelaxNgSchema decSchema = RelaxNgSchema.CompileCompact("element v { xsd:decimal }");

        // > 1024 trailing fractional zeros must validate once trimmed.
        string trailingZeros = "1." + new string('0', 5000);
        Assert.True(decSchema.Validate($"<v>{trailingZeros}</v>").IsValid);

        // Leading integer zeros + trailing fractional zeros within 65,536 lexical bound validate cleanly.
        string padded = new string('0', 5000) + "123.456" + new string('0', 5000);
        Assert.True(decSchema.Validate($"<v>{padded}</v>").IsValid);
        Assert.True(decSchema.Validate($"<v>-{new string('0', 5000)}.{new string('0', 5000)}</v>").IsValid);

        // Exactly 1024 significant digits succeeds; 1025 fails closed.
        string sig1024 = "1." + new string('1', 1023);
        string sig1025 = "1." + new string('1', 1024);
        Assert.True(decSchema.Validate($"<v>{sig1024}</v>").IsValid);
        Assert.False(decSchema.Validate($"<v>{sig1025}</v>").IsValid);
        Assert.False(decSchema.Validate($"<v>{new string('9', 1025)}</v>").IsValid);

        // Exceeding 65,536 lexical length fails closed even if all zeros.
        string overLexical = "1." + new string('0', 65_536);
        Assert.False(decSchema.Validate($"<v>{overLexical}</v>").IsValid);
    }
}

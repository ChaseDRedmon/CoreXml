using System.Diagnostics;
using CoreXml.RelaxNg;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.RelaxNg.Tests;

public sealed class High3RelaxNgIntegerBoundsTests
{
    [Test]
    public void MultiMegabyteIntegerPayloads_FailClosedQuicklyWithoutBigIntegerCpuBlowup()
    {
        RelaxNgSchema intSchema = RelaxNgSchema.CompileCompact("element v { xsd:int }");
        RelaxNgSchema integerSchema = RelaxNgSchema.CompileCompact("element v { xsd:integer }");

        string twoMbLeadingZeros = new string('0', 2_000_000) + "42";
        string twoMbNines = new('9', 2_000_000);

        var sw = Stopwatch.StartNew();
        intSchema.Validate($"<v>{twoMbLeadingZeros}</v>").IsValid.ShouldBeFalse();
        intSchema.Validate($"<v>{twoMbNines}</v>").IsValid.ShouldBeFalse();
        integerSchema.Validate($"<v>{twoMbLeadingZeros}</v>").IsValid.ShouldBeFalse();
        integerSchema.Validate($"<v>{twoMbNines}</v>").IsValid.ShouldBeFalse();
        sw.Stop();

        (sw.Elapsed < TimeSpan.FromSeconds(3)).ShouldBeTrue($"Multi-MB integer validation took too long: {sw.Elapsed}");
    }

    [Test]
    public void BoundedLeadingZeros_AndSignificantDigitCaps_AreEnforced()
    {
        RelaxNgSchema intSchema = RelaxNgSchema.CompileCompact("element v { xsd:int }");
        RelaxNgSchema integerSchema = RelaxNgSchema.CompileCompact("element v { xsd:integer }");

        // Leading zeros within 65,536 lexical length validate cleanly.
        string fiftyKLeadingZeros = new string('0', 50_000) + "42";
        intSchema.Validate($"<v>{fiftyKLeadingZeros}</v>").IsValid.ShouldBeTrue();
        integerSchema.Validate($"<v>{fiftyKLeadingZeros}</v>").IsValid.ShouldBeTrue();
        integerSchema.Validate($"<v>-{fiftyKLeadingZeros}</v>").IsValid.ShouldBeTrue();

        // Exceeding 65,536 lexical length fails closed.
        string overLexicalCap = new string('0', 65_536) + "1";
        intSchema.Validate($"<v>{overLexicalCap}</v>").IsValid.ShouldBeFalse();
        integerSchema.Validate($"<v>{overLexicalCap}</v>").IsValid.ShouldBeFalse();

        // Significant digit cap (1024) for arbitrary-precision xsd:integer.
        string maxDigits = new('9', 1024);
        string overDigits = new('9', 1025);
        integerSchema.Validate($"<v>{maxDigits}</v>").IsValid.ShouldBeTrue();
        integerSchema.Validate($"<v>-{maxDigits}</v>").IsValid.ShouldBeTrue();
        integerSchema.Validate($"<v>{overDigits}</v>").IsValid.ShouldBeFalse();
        integerSchema.Validate($"<v>-{overDigits}</v>").IsValid.ShouldBeFalse();
    }
    [TestCase("xsd:long","-9223372036854775808",true)]
    [TestCase("xsd:long","9223372036854775807",true)]
    [TestCase("xsd:long","-000000000000000000000009223372036854775808",true)]
    [TestCase("xsd:long","-9223372036854775809",false)]
    [TestCase("xsd:long","9223372036854775808",false)]
    [TestCase("xsd:unsignedLong","0",true)]
    [TestCase("xsd:unsignedLong","-0",true)]
    [TestCase("xsd:unsignedLong","18446744073709551615",true)]
    [TestCase("xsd:unsignedLong","+000018446744073709551615",true)]
    [TestCase("xsd:unsignedLong","18446744073709551616",false)]
    [TestCase("xsd:unsignedLong","-1",false)]
    [TestCase("xsd:int","-2147483648",true)]
    [TestCase("xsd:int","2147483647",true)]
    [TestCase("xsd:int","2147483648",false)]
    [TestCase("xsd:short","-32768",true)]
    [TestCase("xsd:short","32767",true)]
    [TestCase("xsd:short","32768",false)]
    [TestCase("xsd:byte","-128",true)]
    [TestCase("xsd:byte","127",true)]
    [TestCase("xsd:byte","128",false)]
    [TestCase("xsd:unsignedInt","4294967295",true)]
    [TestCase("xsd:unsignedInt","4294967296",false)]
    [TestCase("xsd:unsignedShort","65535",true)]
    [TestCase("xsd:unsignedShort","65536",false)]
    [TestCase("xsd:unsignedByte","255",true)]
    [TestCase("xsd:unsignedByte","256",false)]
    [TestCase("xsd:positiveInteger","0",false)]
    [TestCase("xsd:positiveInteger","1",true)]
    [TestCase("xsd:negativeInteger","0",false)]
    [TestCase("xsd:negativeInteger","-1",true)]
    [TestCase("xsd:nonNegativeInteger","-0",true)]
    [TestCase("xsd:nonNegativeInteger","-1",false)]
    [TestCase("xsd:nonPositiveInteger","0",true)]
    [TestCase("xsd:nonPositiveInteger","1",false)]
    public void FixedWidthAndSignedIntegerBoundaries_ValidateAccurately(string xsdType, string lexical, bool expectedValid)
    {
        RelaxNgSchema schema = RelaxNgSchema.CompileCompact($"element v {{ {xsdType} }}");
        schema.Validate($"<v>{lexical}</v>").IsValid.ShouldBe(expectedValid);
    }

    [Test]
    public void ExactDecimal_TrailingFractionalZerosValid_Over1024SignificantDigitsFailClosed()
    {
        RelaxNgSchema decSchema = RelaxNgSchema.CompileCompact("element v { xsd:decimal }");

        // > 1024 trailing fractional zeros must validate once trimmed.
        string trailingZeros = "1." + new string('0', 5000);
        decSchema.Validate($"<v>{trailingZeros}</v>").IsValid.ShouldBeTrue();

        // Leading integer zeros + trailing fractional zeros within 65,536 lexical bound validate cleanly.
        string padded = new string('0', 5000) + "123.456" + new string('0', 5000);
        decSchema.Validate($"<v>{padded}</v>").IsValid.ShouldBeTrue();
        decSchema.Validate($"<v>-{new string('0', 5000)}.{new string('0', 5000)}</v>").IsValid.ShouldBeTrue();

        // Exactly 1024 significant digits succeeds; 1025 fails closed.
        string sig1024 = "1." + new string('1', 1023);
        string sig1025 = "1." + new string('1', 1024);
        decSchema.Validate($"<v>{sig1024}</v>").IsValid.ShouldBeTrue();
        decSchema.Validate($"<v>{sig1025}</v>").IsValid.ShouldBeFalse();
        decSchema.Validate($"<v>{new string('9', 1025)}</v>").IsValid.ShouldBeFalse();

        // Exceeding 65,536 lexical length fails closed even if all zeros.
        string overLexical = "1." + new string('0', 65_536);
        decSchema.Validate($"<v>{overLexical}</v>").IsValid.ShouldBeFalse();
    }
}

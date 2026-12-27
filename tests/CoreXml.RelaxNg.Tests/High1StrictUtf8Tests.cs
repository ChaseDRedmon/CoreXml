using CoreXml.RelaxNg;
using CoreXml.RelaxNg.Nvdl;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.RelaxNg.Tests;

public sealed class High1StrictUtf8Tests
{
    private const string ValidRng = "<element name='r' xmlns='http://relaxng.org/ns/structure/1.0'><text/></element>";
    private const string ValidRnc = "element r { text }";
    private const string ValidNvdl = "<rules xmlns='http://purl.oclc.org/dsdl/nvdl/ns/structure/1.0'><namespace ns=''><allow/></namespace></rules>";

    [Test]
    public void RelaxNgAndNvdl_ValidateStringWithUnpairedSurrogate_ReturnsInvalidResult()
    {
        RelaxNgSchema rng = RelaxNgSchema.CompileXml(ValidRng);
        RelaxNgValidationResult rngBytes = rng.Validate([.. "<r>"u8, 0xFF, .. "</r>"u8]);
        rngBytes.IsValid.ShouldBeFalse();

        RelaxNgValidationResult rngStr = rng.Validate("<r>bad\uD800</r>");
        rngStr.IsValid.ShouldBeFalse();
        rngStr.Diagnostics.Any(d => d.ErrorCode == RelaxNgErrorCode.XmlSyntaxError).ShouldBeTrue();

        NvdlSchema nvdl = NvdlSchema.Compile(ValidNvdl);
        NvdlValidationResult nvdlBytes = nvdl.Validate([.. "<r>"u8, 0xFF, .. "</r>"u8]);
        nvdlBytes.IsValid.ShouldBeFalse();

        NvdlValidationResult nvdlStr = nvdl.Validate("<r>bad\uDC00</r>");
        nvdlStr.IsValid.ShouldBeFalse();
        nvdlStr.Diagnostics.Any(d => string.Equals(d.Code, "xml-well-formed", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public void RelaxNgAndNvdl_CompileAndResolverWithUnpairedSurrogateOrInvalidUtf8_ThrowRelaxNgException()
    {
        ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() => RelaxNgSchema.Compile(ValidRng + "\uD800"));
        ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() => RelaxNgSchema.CompileXml(ValidRng + "\uD800"));
        ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() => RelaxNgSchema.CompileCompact(ValidRnc + " # \uDC00"));
        ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() => RelaxNgSchema.CompileCompact([.. "element r { text } # "u8, 0xFF]));

        var resolver = new DictionaryRelaxNgResourceResolver();
        ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() => resolver.Add("bad.rng", ValidRng + "\uD800"));

        ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() => NvdlSchema.Compile(ValidNvdl + "\uD800"));
    }
}

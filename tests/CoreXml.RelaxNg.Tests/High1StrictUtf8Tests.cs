using CoreXml.RelaxNg;
using CoreXml.RelaxNg.Nvdl;
using Xunit;

namespace CoreXml.RelaxNg.Tests;

public sealed class High1StrictUtf8Tests
{
    private const string ValidRng = "<element name='r' xmlns='http://relaxng.org/ns/structure/1.0'><text/></element>";
    private const string ValidRnc = "element r { text }";
    private const string ValidNvdl = "<rules xmlns='http://purl.oclc.org/dsdl/nvdl/ns/structure/1.0'><namespace ns=''><allow/></namespace></rules>";

    [Fact]
    public void RelaxNgAndNvdl_ValidateStringWithUnpairedSurrogate_ReturnsInvalidResult()
    {
        RelaxNgSchema rng = RelaxNgSchema.CompileXml(ValidRng);
        RelaxNgValidationResult rngBytes = rng.Validate([.. "<r>"u8, 0xFF, .. "</r>"u8]);
        Assert.False(rngBytes.IsValid);

        RelaxNgValidationResult rngStr = rng.Validate("<r>bad\uD800</r>");
        Assert.False(rngStr.IsValid);
        Assert.Contains(rngStr.Diagnostics, d => d.ErrorCode == RelaxNgErrorCode.XmlSyntaxError);

        NvdlSchema nvdl = NvdlSchema.Compile(ValidNvdl);
        NvdlValidationResult nvdlBytes = nvdl.Validate([.. "<r>"u8, 0xFF, .. "</r>"u8]);
        Assert.False(nvdlBytes.IsValid);

        NvdlValidationResult nvdlStr = nvdl.Validate("<r>bad\uDC00</r>");
        Assert.False(nvdlStr.IsValid);
        Assert.Contains(nvdlStr.Diagnostics, d => string.Equals(d.Code, "xml-well-formed", StringComparison.Ordinal));
    }

    [Fact]
    public void RelaxNgAndNvdl_CompileAndResolverWithUnpairedSurrogateOrInvalidUtf8_ThrowRelaxNgException()
    {
        Assert.Throws<RelaxNgException>(() => RelaxNgSchema.Compile(ValidRng + "\uD800"));
        Assert.Throws<RelaxNgException>(() => RelaxNgSchema.CompileXml(ValidRng + "\uD800"));
        Assert.Throws<RelaxNgException>(() => RelaxNgSchema.CompileCompact(ValidRnc + " # \uDC00"));
        Assert.Throws<RelaxNgException>(() => RelaxNgSchema.CompileCompact([.. "element r { text } # "u8, 0xFF]));

        var resolver = new DictionaryRelaxNgResourceResolver();
        Assert.Throws<RelaxNgException>(() => resolver.Add("bad.rng", ValidRng + "\uD800"));

        Assert.Throws<RelaxNgException>(() => NvdlSchema.Compile(ValidNvdl + "\uD800"));
    }
}

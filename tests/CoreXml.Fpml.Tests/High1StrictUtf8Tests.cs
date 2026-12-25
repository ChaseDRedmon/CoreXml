using CoreXml.Fpml;
using Xunit;

namespace CoreXml.Fpml.Tests;

public sealed class High1StrictUtf8Tests
{
    [Fact]
    public void FpmlEnvelopeReader_ParseStringWithUnpairedSurrogate_ThrowsFpmlInvalidXml()
    {
        FpmlException ex = Assert.Throws<FpmlException>(() => FpmlEnvelopeReader.Parse("<dataDocument>bad\uD800</dataDocument>"));
        Assert.Equal(FpmlFailureKind.InvalidEnvelope, ex.FailureKind);
        Assert.Equal("CXML_FPML_INVALID_XML", ex.Code);
    }
}

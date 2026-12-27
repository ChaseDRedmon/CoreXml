using CoreXml.Fpml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Fpml.Tests;

public sealed class High1StrictUtf8Tests
{
    [Test]
    public void FpmlEnvelopeReader_ParseStringWithUnpairedSurrogate_ThrowsFpmlInvalidXml()
    {
        FpmlException ex = ShouldlyTestExtensions.ShouldThrowExact<FpmlException>(() => FpmlEnvelopeReader.Parse("<dataDocument>bad\uD800</dataDocument>"));
        ex.FailureKind.ShouldBe(FpmlFailureKind.InvalidEnvelope);
        ex.Code.ShouldBe("CXML_FPML_INVALID_XML");
    }
}

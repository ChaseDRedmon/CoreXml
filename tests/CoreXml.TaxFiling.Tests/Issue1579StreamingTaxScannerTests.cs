using System.Text;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.TaxFiling.Tests;

[TestFixture]
public sealed class Issue1579StreamingTaxScannerTests
{
    private sealed class TinyChunkStream(byte[] data, int maxChunkBytes) : Stream
    {
        private int _pos;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            int remaining = data.Length - _pos;
            if (remaining <= 0)
                return 0;
            int toRead = Math.Min(Math.Min(count, maxChunkBytes), remaining);
            Buffer.BlockCopy(data, _pos, buffer, offset, toRead);
            _pos += toRead;
            return toRead;
        }
    }

    [TestCase(7)]
    [TestCase(16)]
    [TestCase(31)]
    public void StreamingTaxScanner_MultiChunkStartTagsEscapedValuesAndSkipSubtree_ProducesValidResult(int chunkBytes)
    {
        byte[] xml = Encoding.UTF8.GetBytes("""
            <CRS_OECD xmlns="urn:oecd:ties:crs:v3" xmlns:ext="urn:example:ext" version="3.0" ext:note="a&amp;b">
              <MessageSpec>
                <TransmittingCountry>US</TransmittingCountry>
                <ReceivingCountry>DE</ReceivingCountry>
                <MessageType>CRS</MessageType>
                <MessageRefId>MSG&amp;1579</MessageRefId>
                <MessageTypeIndic>CRS701</MessageTypeIndic>
                <ReportingPeriod>2026-12-31</ReportingPeriod>
              </MessageSpec>
              <IgnoredExtension attr="1&lt;2"><Nested><Deep>skip-me</Deep></Nested></IgnoredExtension>
              <CrsBody>
                <ReportingGroup>
                  <AccountReport>
                    <DocSpec>
                      <DocTypeIndic>OECD1</DocTypeIndic>
                      <DocRefId>DOC-1</DocRefId>
                    </DocSpec>
                    <AccountBalance currCode="USD"> 100.50 </AccountBalance>
                  </AccountReport>
                </ReportingGroup>
              </CrsBody>
            </CRS_OECD>
            """);

        using var stream = new TinyChunkStream(xml, chunkBytes);
        TaxFilingValidationResult result = CrsV3Validator.Validate(stream, new TaxFilingValidationOptions { BufferSize = 4096 });
        result.IsValid.ShouldBeTrue();
        result.SchemaVersion.ShouldBe("3.0");
        result.RecordCount.ShouldBe(1);
        result.ControlTotal.ShouldBe(100.50m);
    }

    [Test]
    public void StreamingTaxScanner_DiagnosticFidelity_UnboundDupAttrNsLimitAttrLimitTextLimitDepthLimit()
    {
        // 1. XML-NS-UNBOUND on element
        TaxFilingValidationResult unboundElem = CrsV3Validator.Validate(
            "<p:CRS_OECD version=\"3.0\"/>"u8);
        unboundElem.IsValid.ShouldBeFalse();
        unboundElem.Diagnostics.ShouldContain(d => d.Code == "XML-NS-UNBOUND");

        // 2. XML-NS-UNBOUND on attribute
        TaxFilingValidationResult unboundAttr = CrsV3Validator.Validate(
            "<CRS_OECD xmlns=\"urn:oecd:ties:crs:v3\" version=\"3.0\" u:x=\"1\"/>"u8);
        unboundAttr.IsValid.ShouldBeFalse();
        unboundAttr.Diagnostics.ShouldContain(d => d.Code == "XML-NS-UNBOUND");

        // 3. XML-DUP-ATTR (same expanded namespace + local name via two prefixes)
        TaxFilingValidationResult dupAttr = CrsV3Validator.Validate(
            "<CRS_OECD xmlns=\"urn:oecd:ties:crs:v3\" xmlns:a=\"urn:dup\" xmlns:b=\"urn:dup\" version=\"3.0\" a:id=\"1\" b:id=\"2\"/>"u8);
        dupAttr.IsValid.ShouldBeFalse();
        dupAttr.Diagnostics.ShouldContain(d => d.Code == "XML-DUP-ATTR");

        // 4. XML-NS-LIMIT (invalid reserved/empty prefixed xmlns declaration)
        TaxFilingValidationResult nsInvalid = CrsV3Validator.Validate(
            "<CRS_OECD xmlns=\"urn:oecd:ties:crs:v3\" xmlns:a=\"\" version=\"3.0\"/>"u8);
        nsInvalid.IsValid.ShouldBeFalse();
        nsInvalid.Diagnostics.ShouldContain(d => d.Code == "XML-NS-LIMIT");

        // 5. TAX-ATTR-LIMIT
        TaxFilingValidationResult attrLimit = CrsV3Validator.Validate(
            "<CRS_OECD xmlns=\"urn:oecd:ties:crs:v3\" version=\"3.0\" a=\"1\" b=\"2\" c=\"3\"/>"u8,
            new TaxFilingValidationOptions { MaxAttributes = 2 });
        attrLimit.IsValid.ShouldBeFalse();
        attrLimit.Diagnostics.ShouldContain(d => d.Code == "TAX-ATTR-LIMIT" || d.Code == "XML-SYNTAX");

        // 6. TAX-TEXT-LIMIT (escaped text exceeding MaxTextBytes)
        string longEscaped = string.Concat(Enumerable.Repeat("&amp;", 30));
        TaxFilingValidationResult textLimit = CrsV3Validator.Validate(
            Encoding.UTF8.GetBytes($"<CRS_OECD xmlns=\"urn:oecd:ties:crs:v3\" version=\"3.0\"><MessageSpec><MessageRefId>{longEscaped}</MessageRefId></MessageSpec></CRS_OECD>"),
            new TaxFilingValidationOptions { MaxTextBytes = 16 });
        textLimit.IsValid.ShouldBeFalse();
        textLimit.Diagnostics.ShouldContain(d => d.Code == "TAX-TEXT-LIMIT");

        // 7. TAX-DEPTH-LIMIT
        TaxFilingValidationResult depthLimit = CrsV3Validator.Validate(
            "<CRS_OECD xmlns=\"urn:oecd:ties:crs:v3\" version=\"3.0\"><CrsBody><ReportingGroup><AccountReport><DocSpec/></AccountReport></ReportingGroup></CrsBody></CRS_OECD>"u8,
            new TaxFilingValidationOptions { MaxDepth = 3 });
        depthLimit.IsValid.ShouldBeFalse();
        depthLimit.Diagnostics.ShouldContain(d => d.Code == "TAX-DEPTH-LIMIT" || d.Code == "XML-SYNTAX");
    }
}

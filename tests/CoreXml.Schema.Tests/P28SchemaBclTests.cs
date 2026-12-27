using System.Text;
using CoreXml.Schema;
using StxSchemaSet = CoreXml.Schema.XmlSchemaSet;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Schema.Tests;

public sealed class P28SchemaBclTests
{
    [Test]
    public void XsdValueParser_Base64CanonicalTrailingBits_BigDecimal_And_Language_Boundaries()
    {
        const string xsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                       targetNamespace="urn:p28:schema"
                       xmlns:t="urn:p28:schema"
                       elementFormDefault="qualified"
                       blockDefault="extension  restriction"
                       finalDefault="list&#x9;union">
              <xs:simpleType name="UnionType">
                <xs:union memberTypes="  xs:integer&#x9;xs:boolean  "/>
              </xs:simpleType>
              <xs:element name="Doc">
                <xs:complexType>
                  <xs:sequence>
                    <xs:element name="B64" type="xs:base64Binary"/>
                    <xs:element name="Dec" type="xs:decimal"/>
                    <xs:element name="Lang" type="xs:language"/>
                    <xs:element name="U" type="t:UnionType"/>
                  </xs:sequence>
                </xs:complexType>
              </xs:element>
            </xs:schema>
            """;

        var set = new StxSchemaSet();
        set.Add(targetNamespace: null, xsd);
        XmlCompiledSchema compiled = set.Compile();

        // Valid canonical padded Base64 ("AQ==" -> 1 byte, "AQE=" -> 2 bytes), >256-digit pooled decimal, valid language, union
        string hugeDecimal = new string('9', 260) + "." + new string('1', 20);
        string validXml = $"""
            <Doc xmlns="urn:p28:schema">
              <B64> AQ== </B64>
              <Dec>{hugeDecimal}</Dec>
              <Lang>en-US-1999</Lang>
              <U>true</U>
            </Doc>
            """;
        compiled.Validate(validXml).IsValid.ShouldBeTrue();
        compiled.Validate(validXml.Replace("AQ==", "AQE=", StringComparison.Ordinal)).IsValid.ShouldBeTrue();
        compiled.Validate(validXml.Replace("true", "42", StringComparison.Ordinal)).IsValid.ShouldBeTrue();

        // XSD 1.0 §3.2.16 non-canonical trailing zero bits MUST remain rejected
        compiled.Validate(validXml.Replace("AQ==", "AB==", StringComparison.Ordinal)).IsValid.ShouldBeFalse();
        compiled.Validate(validXml.Replace("AQ==", "AAB=", StringComparison.Ordinal)).IsValid.ShouldBeFalse();
        compiled.Validate(validXml.Replace("AQ==", "====", StringComparison.Ordinal)).IsValid.ShouldBeFalse();

        // Invalid language tag
        compiled.Validate(validXml.Replace("en-US-1999", "1en-US", StringComparison.Ordinal)).IsValid.ShouldBeFalse();
        compiled.Validate(validXml.Replace("en-US-1999", "abcdefghi", StringComparison.Ordinal)).IsValid.ShouldBeFalse();

        // Multi-line validation diagnostic reports exact line/column from Utf8LineTracker across streamed chunks
        const string badLineXml = "<Doc xmlns=\"urn:p28:schema\">\n\n  <B64>AQ==</B64>\n  <Dec>not-a-num</Dec>\n  <Lang>en</Lang>\n  <U>1</U>\n</Doc>\n";
        XmlSchemaValidationResult spanResult = compiled.Validate(badLineXml);
        spanResult.IsValid.ShouldBeFalse();
        spanResult.Diagnostics.ShouldNotBeEmpty();
        spanResult.Diagnostics[0].Line.ShouldBe(4);

        using var chunked = new ChunkedMemoryStream(Encoding.UTF8.GetBytes(badLineXml), maxChunkBytes: 7);
        XmlSchemaValidationResult streamResult = compiled.Validate(chunked);
        streamResult.IsValid.ShouldBeFalse();
        streamResult.Diagnostics.ShouldNotBeEmpty();
        streamResult.Diagnostics[0].Line.ShouldBe(spanResult.Diagnostics[0].Line);
        streamResult.Diagnostics[0].Column.ShouldBe(spanResult.Diagnostics[0].Column);
    }

    private sealed class ChunkedMemoryStream(byte[] data, int maxChunkBytes) : Stream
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

        public override int Read(byte[] buffer, int offset, int count) =>
            Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (_pos >= data.Length || buffer.IsEmpty)
                return 0;
            int n = Math.Min(Math.Min(buffer.Length, maxChunkBytes), data.Length - _pos);
            data.AsSpan(_pos, n).CopyTo(buffer);
            _pos += n;
            return n;
        }
    }
}

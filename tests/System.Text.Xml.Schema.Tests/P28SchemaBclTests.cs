using System.Text;
using System.Text.Xml.Schema;
using Xunit;
using StxSchemaSet = System.Text.Xml.Schema.XmlSchemaSet;

namespace SystemTextXml.Schema.Tests;

public sealed class P28SchemaBclTests
{
    [Fact]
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
        Assert.True(compiled.Validate(validXml).IsValid);
        Assert.True(compiled.Validate(validXml.Replace("AQ==", "AQE=", StringComparison.Ordinal)).IsValid);
        Assert.True(compiled.Validate(validXml.Replace("true", "42", StringComparison.Ordinal)).IsValid);

        // XSD 1.0 §3.2.16 non-canonical trailing zero bits MUST remain rejected
        Assert.False(compiled.Validate(validXml.Replace("AQ==", "AB==", StringComparison.Ordinal)).IsValid);
        Assert.False(compiled.Validate(validXml.Replace("AQ==", "AAB=", StringComparison.Ordinal)).IsValid);
        Assert.False(compiled.Validate(validXml.Replace("AQ==", "====", StringComparison.Ordinal)).IsValid);

        // Invalid language tag
        Assert.False(compiled.Validate(validXml.Replace("en-US-1999", "1en-US", StringComparison.Ordinal)).IsValid);
        Assert.False(compiled.Validate(validXml.Replace("en-US-1999", "abcdefghi", StringComparison.Ordinal)).IsValid);

        // Multi-line validation diagnostic reports exact line/column from Utf8LineTracker across streamed chunks
        const string badLineXml = "<Doc xmlns=\"urn:p28:schema\">\n\n  <B64>AQ==</B64>\n  <Dec>not-a-num</Dec>\n  <Lang>en</Lang>\n  <U>1</U>\n</Doc>\n";
        XmlSchemaValidationResult spanResult = compiled.Validate(badLineXml);
        Assert.False(spanResult.IsValid);
        Assert.NotEmpty(spanResult.Diagnostics);
        Assert.Equal(4, spanResult.Diagnostics[0].Line);

        using var chunked = new ChunkedMemoryStream(Encoding.UTF8.GetBytes(badLineXml), maxChunkBytes: 7);
        XmlSchemaValidationResult streamResult = compiled.Validate(chunked);
        Assert.False(streamResult.IsValid);
        Assert.NotEmpty(streamResult.Diagnostics);
        Assert.Equal(spanResult.Diagnostics[0].Line, streamResult.Diagnostics[0].Line);
        Assert.Equal(spanResult.Diagnostics[0].Column, streamResult.Diagnostics[0].Column);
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

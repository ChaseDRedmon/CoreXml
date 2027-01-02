using System.IO.Pipelines;
using System.Text;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Schema.Tests;

[TestFixture]
public sealed class SchemaFailurePathTests
{
    private const string SimpleXsd = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
          <xs:element name="root">
            <xs:complexType>
              <xs:sequence>
                <xs:element name="item" type="xs:string" minOccurs="0" maxOccurs="unbounded"/>
              </xs:sequence>
            </xs:complexType>
          </xs:element>
        </xs:schema>
        """;

    private sealed class CancelAfterFirstReadStream(byte[] payload, CancellationTokenSource cts) : Stream
    {
        private bool _served;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_served)
                return ValueTask.FromResult(0);
            _served = true;
            payload.AsMemory().CopyTo(buffer);
            // Cancel right as the chunk finishes reading so synchronous ProcessChunk must observe it.
            cts.Cancel();
            return ValueTask.FromResult(payload.Length);
        }
    }

    [Test]
    public async Task ValidateStreamAsync_CancellationDuringChunkValidation_ThrowsOperationCanceled()
    {
        XmlCompiledSchema schema = XmlCompiledSchema.Compile(SimpleXsd);
        byte[] doc = Encoding.UTF8.GetBytes("<root><item>a</item><item>b</item></root>");
        using var cts = new CancellationTokenSource();
        await using var stream = new CancelAfterFirstReadStream(doc, cts);

        await Should.ThrowAsync<OperationCanceledException>(() =>
            schema.ValidateAsync(stream, cancellationToken: cts.Token).AsTask());
    }

    [Test]
    public void XmlSchemaSet_Compile_EnforcesMaxSchemaDocumentsBeforePreScan()
    {
        var set = new XmlSchemaSet();
        byte[] xsd = Encoding.UTF8.GetBytes(SimpleXsd);
        set.Add(null, xsd, "a.xsd");
        set.Add(null, xsd, "b.xsd");
        set.Add(null, xsd, "c.xsd");

        XmlSchemaException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSchemaException>(() =>
            set.Compile(new XmlSchemaCompilationOptions { MaxSchemaDocuments = 2 }));

        ex.ErrorCode.ShouldBe(XmlSchemaErrorCode.LimitExceeded);
    }

    [Test]
    public void XmlSchemaSet_Compile_EnforcesCumulativeMaxSchemaBytesBeforePreScan()
    {
        var set = new XmlSchemaSet();
        byte[] xsd = Encoding.UTF8.GetBytes(SimpleXsd);
        set.Add(null, xsd, "a.xsd");
        set.Add(null, xsd, "b.xsd");

        XmlSchemaException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSchemaException>(() =>
            set.Compile(new XmlSchemaCompilationOptions { MaxSchemaBytes = xsd.Length + 10 }));

        ex.ErrorCode.ShouldBe(XmlSchemaErrorCode.LimitExceeded);
    }
}

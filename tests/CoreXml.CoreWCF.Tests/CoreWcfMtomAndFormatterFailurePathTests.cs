#nullable enable
using System.Runtime.Serialization;
using System.Text;
using System.Xml;
using CoreWCF;
using CoreWCF.Channels;
using CoreXml.Mtom;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.CoreWCF.Tests;

[TestFixture]
public sealed class CoreWcfMtomAndFormatterFailurePathTests
{
    [Test]
    public void MtomXmlDictionaryReader_InnerDisposeThrows_StillDisposesRootStreamAndSpilledPackage()
    {
        string dir = Path.Combine(Path.GetTempPath(), "stx-1526-wcf-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            const string boundary = "wcf-1526-dispose-b1";
            byte[] att = new byte[4096];
            Array.Fill(att, (byte)0x42);

            using var wire = new MemoryStream();
            wire.Write(Encoding.ASCII.GetBytes(
                $"--{boundary}\r\nContent-ID: <root@test>\r\nContent-Transfer-Encoding: 8bit\r\nContent-Type: application/xop+xml;charset=utf-8;type=\"application/soap+xml\"\r\n\r\n" +
                "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Body/></s:Envelope>\r\n" +
                $"--{boundary}\r\nContent-ID: <a1@test>\r\nContent-Transfer-Encoding: binary\r\nContent-Type: application/octet-stream\r\n\r\n"));
            wire.Write(att);
            wire.Write(Encoding.ASCII.GetBytes($"\r\n--{boundary}--\r\n"));
            wire.Position = 0;

            var limits = new XmlXopLimits { StagingDirectory = dir, MaxInMemoryPartBytes = 256 };
            string ct = $"multipart/related; type=\"application/xop+xml\"; start=\"<root@test>\"; boundary=\"{boundary}\"; start-info=\"application/soap+xml\"";
            XmlMtomPackageReader package = XmlMtomPackageReader.Read(wire, ct, limits);
            Directory.GetFiles(dir).ShouldNotBeEmpty();

            var rootStream = new TrackingStream(package.CreateRootXmlStream());
            var throwingInner = new ThrowingDisposeXmlDictionaryReader();
            var mtomReader = new CoreXmlMtomXmlDictionaryReader(throwingInner, package, rootStream);

            Should.Throw<InvalidOperationException>(() => mtomReader.Dispose());
            rootStream.Disposed.ShouldBeTrue();
            Directory.GetFiles(dir).ShouldBeEmpty();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task MtomEncoder_WriteMessageAsync_ExceedingMaxRootXmlBytes_ThrowsQuotaExceededWithoutMasking()
    {
        var bindingElement = new CoreXmlMtomMessageEncodingBindingElement
        {
            MessageVersion = MessageVersion.Soap12WSAddressing10,
            Limits = new XmlXopLimits { MaxRootXmlBytes = 256 }
        };
        MessageEncoder encoder = bindingElement.CreateMessageEncoderFactory().Encoder;

        using var ms = new MemoryStream();
        using Message msg = Message.CreateMessage(
            MessageVersion.Soap12WSAddressing10,
            "urn:test",
            new LargeBodyWriter(new string('A', 4096)));

        // Start WriteMessageAsync directly in this method's ExecutionContext (not inside an async lambda)
        // so we genuinely verify the caller's AsyncLocal PendingBoundary is invalidated on failure.
        Task writeTask = encoder.WriteMessageAsync(msg, ms);
        await Should.ThrowAsync<QuotaExceededException>(() => writeTask);

        // If the failed write's PendingBoundary (fromWrite: true) were still live, ct1 would consume it
        // and ct2 would generate a DIFFERENT boundary; invalidating it makes ct1 and ct2 share a fresh non-write boundary.
        string ct1 = encoder.ContentType;
        string ct2 = encoder.ContentType;
        ct1.ShouldBe(ct2);
    }

    [Test]
    public async Task MtomEncoder_WriteMessageAsync_NonOverflowBodyWriterThrowNearLimit_IsNotMaskedByQuotaExceeded()
    {
        // SOAP 1.2 + WS-Addressing envelope + 120 'Z' chars (~370 bytes total) stays inside XmlDictionaryWriter's
        // 512-byte internal buffer during WriteString so it only overflows MaxRootXmlBytes (320) if Dispose() flushes.
        var bindingElement = new CoreXmlMtomMessageEncodingBindingElement
        {
            MessageVersion = MessageVersion.Soap12WSAddressing10,
            Limits = new XmlXopLimits { MaxRootXmlBytes = 320 }
        };
        MessageEncoder encoder = bindingElement.CreateMessageEncoderFactory().Encoder;

        using var ms = new MemoryStream();
        using Message msg = Message.CreateMessage(
            MessageVersion.Soap12WSAddressing10,
            "urn:test",
            new ThrowingNearLimitBodyWriter());

        InvalidOperationException ex = await Should.ThrowAsync<InvalidOperationException>(() => encoder.WriteMessageAsync(msg, ms));
        ex.Message.ShouldBe("primary-body-writer-failure");
    }

    [Test]
    public void MtomEncoder_WriteMessage_NegativeMessageOffset_ThrowsArgumentOutOfRange()
    {
        var bindingElement = new CoreXmlMtomMessageEncodingBindingElement
        {
            MessageVersion = MessageVersion.Soap12WSAddressing10
        };
        MessageEncoder encoder = bindingElement.CreateMessageEncoderFactory().Encoder;
        var bufferManager = BufferManager.CreateBufferManager(1024 * 1024, 64 * 1024);
        using Message msg = Message.CreateMessage(MessageVersion.Soap12WSAddressing10, "urn:test", "ok");

        Should.Throw<ArgumentOutOfRangeException>(() =>
            encoder.WriteMessage(msg, maxMessageSize: 64 * 1024, bufferManager, messageOffset: -1));
    }

    [Test]
    public void ApplyWsAddressingHeaders_InvalidLaterField_DoesNotPartiallyMutateHeaders()
    {
        var headers = new MessageHeaders(MessageVersion.Soap12WSAddressing10);
        var invalid = new WsAddressingHeaders
        {
            Action = "urn:test:action",
            To = "not a valid absolute uri:::///"
        };

        Should.Throw<UriFormatException>(() => headers.ApplyWsAddressingHeaders(invalid));
        headers.Action.ShouldBeNull();
        headers.To.ShouldBeNull();
        headers.Count.ShouldBe(0);
    }

    [Test]
    public void FaultDetailSerializer_MismatchedElement_DoesNotEchoWireElementName()
    {
        var serializer = new CoreXmlObjectSerializer(typeof(SimpleFaultDetail), "ExpectedDetail", "urn:expected");
        const string wireSentinel = "WireSecretTag999";
        byte[] xml = Encoding.UTF8.GetBytes($"<{wireSentinel} xmlns=\"urn:wire-secret\"/>");
        using XmlDictionaryReader reader = XmlDictionaryReader.CreateTextReader(xml, XmlDictionaryReaderQuotas.Max);

        SerializationException ex = Should.Throw<SerializationException>(() => serializer.ReadObject(reader, verifyObjectName: true));
        ex.Message.ShouldNotContain(wireSentinel);
        ex.Message.ShouldNotContain("urn:wire-secret");
    }

    public sealed class SimpleFaultDetail
    {
        public string? Code { get; set; }
    }

    private sealed class LargeBodyWriter(string text) : BodyWriter(isBuffered: true)
    {
        protected override void OnWriteBodyContents(XmlDictionaryWriter writer)
        {
            writer.WriteStartElement("Payload", "urn:test");
            writer.WriteString(text);
            writer.WriteEndElement();
        }
    }

    private sealed class ThrowingNearLimitBodyWriter : BodyWriter
    {
        public ThrowingNearLimitBodyWriter() : base(isBuffered: true) { }

        protected override void OnWriteBodyContents(XmlDictionaryWriter writer)
        {
            writer.WriteStartElement("Payload", "urn:test");
            // Buffer enough bytes inside XmlDictionaryWriter (~370 total < 512 internal buffer) that a
            // flush-on-dispose would exceed MaxRootXmlBytes (320) if OverflowTrackingStream were not aborted.
            writer.WriteString(new string('Z', 120));
            throw new InvalidOperationException("primary-body-writer-failure");
        }
    }

    private sealed class TrackingStream(Stream inner) : Stream
    {
        public bool Disposed { get; private set; }
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => inner.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }

    private sealed class ThrowingDisposeXmlDictionaryReader : XmlDictionaryReader
    {
        public override int AttributeCount => 0;
        public override string BaseURI => string.Empty;
        public override int Depth => 0;
        public override bool EOF => true;
        public override bool IsEmptyElement => false;
        public override string LocalName => string.Empty;
        public override XmlNameTable NameTable => new NameTable();
        public override string NamespaceURI => string.Empty;
        public override XmlNodeType NodeType => XmlNodeType.None;
        public override string Prefix => string.Empty;
        public override ReadState ReadState => ReadState.Initial;
        public override string Value => string.Empty;
        public override string GetAttribute(int i) => throw new NotSupportedException();
        public override string? GetAttribute(string name) => null;
        public override string? GetAttribute(string name, string? namespaceURI) => null;
        public override string? LookupNamespace(string prefix) => null;
        public override bool MoveToAttribute(string name) => false;
        public override bool MoveToAttribute(string name, string? ns) => false;
        public override bool MoveToElement() => false;
        public override bool MoveToFirstAttribute() => false;
        public override bool MoveToNextAttribute() => false;
        public override bool Read() => false;
        public override bool ReadAttributeValue() => false;
        public override void ResolveEntity() { }
        public override void Close() => throw new InvalidOperationException("inner close failed");
        protected override void Dispose(bool disposing)
        {
            if (disposing) throw new InvalidOperationException("inner dispose failed");
            base.Dispose(disposing);
        }
    }
}

#nullable enable
using System.Text;
using CoreWCF.Channels;
using CoreXml.Mtom;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.CoreWCF.Tests;

[TestFixture]
public sealed class Issue1579MtomMemoryTests
{
    private sealed class PoisoningBufferManager : BufferManager
    {
        public int ReturnCount { get; private set; }
        public byte[]? LastReturnedBuffer { get; private set; }

        public override byte[] TakeBuffer(int bufferSize) => new byte[bufferSize];

        public override void ReturnBuffer(byte[] buffer)
        {
            ReturnCount++;
            LastReturnedBuffer = buffer;
            Array.Fill(buffer, (byte)0xEE);
        }

        public override void Clear() { }
    }

    [Test]
    public void MtomEncoder_ReadMessage_ArraySegment_ReturnsAndPoisonsBufferWithoutCorruptingMessage()
    {
        const string boundary = "wcf-1579-mem-b1";
        byte[] binaryPayload = new byte[1024];
        for (int i = 0; i < binaryPayload.Length; i++)
            binaryPayload[i] = (byte)(i * 31 + 7);

        string rootXml =
            "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\">" +
            "<s:Header><a:Action s:mustUnderstand=\"1\">urn:test:echo</a:Action></s:Header>" +
            "<s:Body><Echo xmlns=\"urn:test\"><Data><xop:Include xmlns:xop=\"http://www.w3.org/2004/08/xop/include\" href=\"cid:att1%40test\"/></Data></Echo></s:Body>" +
            "</s:Envelope>";

        using var wireStream = new MemoryStream();
        wireStream.Write(Encoding.ASCII.GetBytes(
            $"--{boundary}\r\n" +
            "Content-ID: <root@test>\r\n" +
            "Content-Transfer-Encoding: 8bit\r\n" +
            "Content-Type: application/xop+xml;charset=utf-8;type=\"application/soap+xml\"\r\n\r\n" +
            rootXml + "\r\n" +
            $"--{boundary}\r\n" +
            "Content-ID: <att1@test>\r\n" +
            "Content-Transfer-Encoding: binary\r\n" +
            "Content-Type: application/octet-stream\r\n\r\n"));
        wireStream.Write(binaryPayload);
        wireStream.Write(Encoding.ASCII.GetBytes($"\r\n--{boundary}--\r\n"));

        byte[] rawWire = wireStream.ToArray();
        // Place wire bytes at a non-zero offset inside a larger ArraySegment to test offset slicing.
        const int prefixPad = 17;
        byte[] backing = new byte[prefixPad + rawWire.Length + 19];
        Array.Fill(backing, (byte)0xAA);
        Buffer.BlockCopy(rawWire, 0, backing, prefixPad, rawWire.Length);

        var bindingElement = new CoreXmlMtomMessageEncodingBindingElement
        {
            MessageVersion = MessageVersion.Soap12WSAddressing10,
        };
        MessageEncoder encoder = bindingElement.CreateMessageEncoderFactory().Encoder;
        var bufferManager = new PoisoningBufferManager();
        string contentType = $"multipart/related; type=\"application/xop+xml\"; start=\"<root@test>\"; boundary=\"{boundary}\"; start-info=\"application/soap+xml\"";

        using Message message = encoder.ReadMessage(
            new ArraySegment<byte>(backing, prefixPad, rawWire.Length),
            bufferManager,
            contentType);

        // BufferManager.ReturnBuffer must have been invoked and poisoned the caller buffer immediately.
        bufferManager.ReturnCount.ShouldBe(1);
        ReferenceEquals(bufferManager.LastReturnedBuffer, backing).ShouldBeTrue();
        backing[prefixPad].ShouldBe((byte)0xEE);

        // The returned MTOM Message must still contain the intact XML envelope and binary payload.
        message.Headers.Action.ShouldBe("urn:test:echo");
        using var bodyReader = message.GetReaderAtBodyContents();
        bodyReader.ReadStartElement("Echo", "urn:test");
        bodyReader.ReadStartElement("Data", "urn:test");
        bodyReader.LocalName.ShouldBe("Include");
        bodyReader.NamespaceURI.ShouldBe(XmlXopConstants.XopNamespace);
        bodyReader.GetAttribute("href").ShouldBe("cid:att1%40test");

        IXmlXopResolverProvider xopProvider = bodyReader.ShouldBeAssignableTo<IXmlXopResolverProvider>();
        xopProvider.XopResolver.ShouldNotBeNull();
        xopProvider.XopResolver!.TryReadAttachmentBytes("att1@test", out ReadOnlyMemory<byte> resolvedBytes).ShouldBeTrue();
        resolvedBytes.Span.SequenceEqual(binaryPayload).ShouldBeTrue();
        xopProvider.XopResolver.TryOpenAttachment("att1@test", out Stream? attStream).ShouldBeTrue();
        using (attStream!)
        {
            using var decodedMs = new MemoryStream();
            attStream.CopyTo(decodedMs);
            decodedMs.ToArray().ShouldBe(binaryPayload);
        }
    }
}

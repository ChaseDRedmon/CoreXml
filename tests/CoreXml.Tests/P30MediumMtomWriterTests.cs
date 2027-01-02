using System.Text;
using CoreXml.Mtom;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class P30MediumMtomWriterTests
{
    [Test]
    public void DefaultBoundary_IsUniqueCsprngValue()
    {
        using var ms1 = new MemoryStream();
        using var ms2 = new MemoryStream();
        using var w1 = new XmlMtomPackageWriter(ms1);
        using var w2 = new XmlMtomPackageWriter(ms2);

        string.Equals(w1.Boundary, w2.Boundary, StringComparison.Ordinal).ShouldBeFalse();
        w1.Boundary.ShouldStartWith("stx-mtom-",Shouldly.Case.Sensitive);
        w2.Boundary.ShouldStartWith("stx-mtom-",Shouldly.Case.Sensitive);
        (w1.Boundary.Length <= 70).ShouldBeTrue();
        (w2.Boundary.Length <= 70).ShouldBeTrue();
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task InMemoryPayloadContainingBoundary_Base64EncodesAndRoundTripsWithoutSplitting(bool asyncWrite)
    {
        const string boundary = "p30-fixed-boundary-1234";
        byte[] payload = Encoding.UTF8.GetBytes(
            $"prefix\r\n--{boundary}\r\nContent-ID: <forged@evil>\r\n\r\nFORGED\r\n--{boundary}--\r\nsuffix");

        using var wire = new MemoryStream();
        string contentType;
        byte[] rootXml;
        using (var writer = new XmlMtomPackageWriter(wire, startInfo: "application/soap+xml", boundary: boundary, leaveOpen: true))
        {
            string cid = writer.RegisterAttachment(payload, "application/octet-stream");
            rootXml = BuildRootSoapXml(cid);
            if (asyncWrite)
            {
                await using Stream root = await writer.OpenRootXmlStreamAsync();
                await root.WriteAsync(rootXml);
                await writer.CompleteAsync();
            }
            else
            {
                using (Stream root = writer.OpenRootXmlStream())
                    root.Write(rootXml);
                writer.Complete();
            }
            contentType = writer.ContentTypeHeader;
        }

        string wireText = Encoding.UTF8.GetString(wire.ToArray());
        wireText.ShouldContain("Content-Transfer-Encoding: base64",Shouldly.Case.Insensitive);
        wireText.ShouldNotContain("forged@evil",Shouldly.Case.Sensitive);

        wire.Position = 0;
        using XmlMtomPackageReader reader = XmlMtomPackageReader.Read(wire, contentType);
        reader.RootXmlBytes.ToArray().ShouldBe(rootXml);
        string readCid = reader.AttachmentContentIds.ShouldHaveSingleItem();
        reader.Resolver.TryOpenAttachment(readCid, out Stream? attStream).ShouldBeTrue();
        using (attStream!)
        using (var decoded = new MemoryStream())
        {
            await attStream!.CopyToAsync(decoded);
            decoded.ToArray().ShouldBe(payload);
        }
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task SeekableStreamWithBoundarySplitAcross64KiBChunk_Base64EncodesAndRoundTrips(bool asyncWrite)
    {
        const string boundary = "p30-split-boundary-5678";
        byte[] delimiter = Encoding.ASCII.GetBytes($"--{boundary}--");
        byte[] payload = new byte[(64 * 1024) + 128];
        Array.Fill(payload, (byte)'A');
        // Place delimiter so it straddles the 65536-byte read buffer boundary.
        delimiter.CopyTo(payload.AsSpan((64 * 1024) - 5));

        using var source = new MemoryStream(payload, writable: false);
        using var wire = new MemoryStream();
        string contentType;
        byte[] rootXml;
        using (var writer = new XmlMtomPackageWriter(wire, startInfo: "application/soap+xml", boundary: boundary, leaveOpen: true))
        {
            string cid = writer.RegisterAttachment(source, "application/octet-stream");
            rootXml = BuildRootSoapXml(cid);
            if (asyncWrite)
            {
                await using Stream root = await writer.OpenRootXmlStreamAsync();
                await root.WriteAsync(rootXml);
                await writer.CompleteAsync();
            }
            else
            {
                using (Stream root = writer.OpenRootXmlStream())
                    root.Write(rootXml);
                writer.Complete();
            }
            contentType = writer.ContentTypeHeader;
        }

        string wireText = Encoding.UTF8.GetString(wire.ToArray());
        wireText.ShouldContain("Content-Transfer-Encoding: base64",Shouldly.Case.Insensitive);

        wire.Position = 0;
        using XmlMtomPackageReader reader = XmlMtomPackageReader.Read(wire, contentType);
        reader.RootXmlBytes.ToArray().ShouldBe(rootXml);
        string readCid = reader.AttachmentContentIds.ShouldHaveSingleItem();
        reader.Resolver.TryOpenAttachment(readCid, out Stream? attStream).ShouldBeTrue();
        using (attStream!)
        using (var decoded = new MemoryStream())
        {
            await attStream!.CopyToAsync(decoded);
            decoded.ToArray().ShouldBe(payload);
        }
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task NonSeekableStreamContainingBoundary_Base64EncodesAndRoundTripsWithoutSplitting(bool asyncWrite)
    {
        const string boundary = "p30-nonseek-boundary-9999";
        byte[] payload = Encoding.UTF8.GetBytes($"abc--{boundary}\r\nforged");

        using var wire = new MemoryStream();
        string contentType;
        byte[] rootXml;
        using (var writer = new XmlMtomPackageWriter(wire, startInfo: "application/soap+xml", boundary: boundary, leaveOpen: true))
        {
            string cid = writer.RegisterAttachment(new NonSeekableStream(payload, maxChunk: 4), "application/octet-stream");
            rootXml = BuildRootSoapXml(cid);

            if (asyncWrite)
            {
                await using Stream root = await writer.OpenRootXmlStreamAsync();
                await root.WriteAsync(rootXml);
                await writer.CompleteAsync();
            }
            else
            {
                using (Stream root = writer.OpenRootXmlStream())
                    root.Write(rootXml);
                writer.Complete();
            }
            contentType = writer.ContentTypeHeader;
        }

        string wireText = Encoding.UTF8.GetString(wire.ToArray());
        wireText.ShouldContain("Content-Transfer-Encoding: base64", Shouldly.Case.Insensitive);
        wireText.ShouldNotContain("forged", Shouldly.Case.Sensitive);

        wire.Position = 0;
        using XmlMtomPackageReader reader = XmlMtomPackageReader.Read(wire, contentType);
        reader.RootXmlBytes.ToArray().ShouldBe(rootXml);
        string readCid = reader.AttachmentContentIds.ShouldHaveSingleItem();
        reader.Resolver.TryOpenAttachment(readCid, out Stream? attStream).ShouldBeTrue();
        using (attStream!)
        using (var decoded = new MemoryStream())
        {
            await attStream!.CopyToAsync(decoded);
            decoded.ToArray().ShouldBe(payload);
        }
    }

    private static byte[] BuildRootSoapXml(string cid) =>
        Encoding.UTF8.GetBytes(
            "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Body>" +
            $"<Doc xmlns=\"urn:test\"><xop:Include xmlns:xop=\"http://www.w3.org/2004/08/xop/include\" href=\"cid:{cid}\"/></Doc>" +
            "</s:Body></s:Envelope>");

    private sealed class NonSeekableStream(byte[] data, int maxChunk) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int rem = data.Length - _pos;
            if (rem <= 0) return 0;
            int n = Math.Min(Math.Min(rem, count), maxChunk);
            data.AsSpan(_pos, n).CopyTo(buffer.AsSpan(offset));
            _pos += n;
            return n;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int rem = data.Length - _pos;
            if (rem <= 0) return ValueTask.FromResult(0);
            int n = Math.Min(Math.Min(rem, buffer.Length), maxChunk);
            data.AsSpan(_pos, n).CopyTo(buffer.Span);
            _pos += n;
            return ValueTask.FromResult(n);
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

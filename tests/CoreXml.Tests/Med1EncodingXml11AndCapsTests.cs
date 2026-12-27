using System.Buffers;
using System.Text;
using CoreXml;
using CoreXml.Dom;
using CoreXml.Mtom;
using CoreXml.Nodes;
using CoreXml.XInclude;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class Med1EncodingXml11AndCapsTests
{
    // ---- #1304: XmlMultipartReader strict UTF-8 MIME header decoding ----

    [Test]
    public async Task MultipartReader_MalformedUtf8InHeaderNameOrValue_ThrowsXmlProcessingException()
    {
        byte[] badHeaderName =
        [
            .. "--bnd\r\n"u8,
            .. "X-Bad-"u8, 0xFF, .. ": value\r\n\r\n"u8,
            .. "body\r\n--bnd--\r\n"u8,
        ];

        byte[] badHeaderValue =
        [
            .. "--bnd\r\n"u8,
            .. "Content-ID: <part-"u8, 0xC0, 0xAF, .. ">\r\n\r\n"u8,
            .. "body\r\n--bnd--\r\n"u8,
        ];

        foreach (byte[] payload in new[] { badHeaderName, badHeaderValue })
        {
            using (var syncReader = new XmlMultipartReader(new MemoryStream(payload), "bnd"))
            {
                XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => syncReader.ReadNextSection());
                ex.InnerException.ShouldBeOfType<DecoderFallbackException>();
            }

            await using (var asyncReader = new XmlMultipartReader(new MemoryStream(payload), "bnd"))
            {
                XmlProcessingException ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => asyncReader.ReadNextSectionAsync().AsTask());
                ex.InnerException.ShouldBeOfType<DecoderFallbackException>();
            }
        }

        // Valid UTF-8 header value continues to decode cleanly.
        byte[] validUtf8 = Encoding.UTF8.GetBytes("--bnd\r\nX-Note: café\r\n\r\nok\r\n--bnd--\r\n");
        using var okReader = new XmlMultipartReader(new MemoryStream(validUtf8), "bnd");
        XmlMultipartSection? section = okReader.ReadNextSection();
        section.ShouldNotBeNull();
        section!.Headers["X-Note"].ShouldBe("café");
    }

    // ---- #1305: Leading U+FEFF rejected on string XML entry points ----

    [Test]
    public void XmlDocument_ParseString_RejectsLeadingUfeff_WhileByteBomRemainsValid()
    {
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => XmlDocument.Parse("\uFEFF<r/>"));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => XmlDocument.Parse("\uFEFF<?xml version=\"1.0\"?><r/>"));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => XmlDocument.Parse("\uFEFF<r/>", new XmlDocumentOptions()));

        byte[] utf8WithBom = [0xEF, 0xBB, 0xBF, .. "<r>ok</r>"u8];
        using XmlDocument doc = XmlDocument.Parse(utf8WithBom);
        doc.RootElement.GetInnerText().ShouldBe("ok");
    }

    [Test]
    public async Task XmlIncludeProcessor_ProcessStringAndXmlStringInclude_RejectLeadingUfeff()
    {
        var opts = new XmlIncludeOptions();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlIncludeProcessor.Process("\uFEFF<r/>", opts));
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => XmlIncludeProcessor.ProcessAsync("\uFEFF<r/>", opts).AsTask());

        var xmlResolver = new StringIncludeResolver("inc.xml", "\uFEFF<inc/>");
        var includeOpts = new XmlIncludeOptions { Resolver = xmlResolver };
        const string host = "<root xmlns:xi=\"http://www.w3.org/2001/XInclude\"><xi:include href=\"inc.xml\"/></root>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlIncludeProcessor.Process(host, includeOpts));
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => XmlIncludeProcessor.ProcessAsync(host, includeOpts).AsTask());

        // parse="text" may still include text starting with U+FEFF.
        var textResolver = new StringIncludeResolver("note.txt", "\uFEFFhello");
        var textOpts = new XmlIncludeOptions { Resolver = textResolver };
        const string textHost = "<root xmlns:xi=\"http://www.w3.org/2001/XInclude\"><xi:include href=\"note.txt\" parse=\"text\"/></root>";
        string resolved = XmlIncludeProcessor.Process(textHost, textOpts);
        resolved.ShouldContain("\uFEFFhello",Shouldly.Case.Sensitive);
    }

    // ---- #1308: CoreXmlWriter.WriteRaw(string) honors active XmlVersion ----

    [Test]
    public void CoreXmlWriter_WriteRaw_Xml11_AllowsXml11NcrsAndPrefixUnbinding_RejectsRawC1AndC0()
    {
        var xml11Opts = new XmlSerializerOptions { XmlVersion = XmlVersion.Xml11 };
        using (var sw = new StringWriter())
        {
            using (CoreXmlWriter writer = xml11Opts.CreateCandidateWriter(sw))
            {
                writer.WriteStartDocument();
                writer.WriteStartElement("p", "root", "urn:one");
                writer.WriteRaw("<c>&#x1;&#x1F;&#x7F;&#x85;&#x9F;</c>");
                writer.WriteRaw("<unbind xmlns:p=\"\"/>");
                char[] buf = "<ls>a\u2028b</ls>".ToCharArray();
                writer.WriteRaw(buf, 0, buf.Length);
                writer.WriteEndElement();
                writer.Flush();
            }

            string output = sw.ToString();
            output.ShouldContain("<?xml version=\"1.1\"",Shouldly.Case.Sensitive);
            output.ShouldContain("<c>&#x1;&#x1F;&#x7F;&#x85;&#x9F;</c>",Shouldly.Case.Sensitive);
            output.ShouldContain("<unbind xmlns:p=\"\"/>",Shouldly.Case.Sensitive);
        }

        // Raw C1 control characters U+007F..U+009F (including U+0085) and raw C0 control chars must be rejected in XML 1.1 WriteRaw.
        string[] rejectedXml11Raw =
        [
            "<c>\u0001</c>",
            "<c>\u001F</c>",
            "<c>\u007F</c>",
            "<c>\u0084</c>",
            "<c>\u0085</c>",
            "<c>\u0086</c>",
            "<c>\u009F</c>",
            "<c>&#x0;</c>",
        ];

        foreach (string raw in rejectedXml11Raw)
        {
            using var sw = new StringWriter();
            using CoreXmlWriter writer = xml11Opts.CreateCandidateWriter(sw);
            writer.WriteStartDocument();
            writer.WriteStartElement("root");
            Should.Throw<XmlProcessingException>(() => writer.WriteRaw(raw));
        }
    }

    [Test]
    public void CoreXmlWriter_WriteRaw_Xml10_ContinuesRejectingControlNcrsAndPrefixUnbinding()
    {
        var xml10Opts = new XmlSerializerOptions { XmlVersion = XmlVersion.Xml10 };
        string[] rejectedXml10Raw =
        [
            "<c>&#x1;</c>",
            "<c>&#x1F;</c>",
            "<unbind xmlns:p=\"\"/>",
        ];

        foreach (string raw in rejectedXml10Raw)
        {
            using var sw = new StringWriter();
            using CoreXmlWriter writer = xml10Opts.CreateCandidateWriter(sw);
            writer.WriteStartElement("p", "root", "urn:one");
            Should.Throw<XmlProcessingException>(() => writer.WriteRaw(raw));
        }
    }
    [TestCase("<?xml version=\"1.1\"?><r>&#x1;</r>")]
    [TestCase("<?xml version=\"1.1\"?><r><c>&#x1F;</c></r>")]
    [TestCase("<?xml version=\"1.1\"?><r><c a=\"&#x1;\"/></r>")]
    [TestCase("<?xml version=\"1.1\"?><r><c x=\"ok\" a=\"&#x1F;\"/></r>")]
    [TestCase("<?xml version=\"1.1\"?><r a=\"&#x1;\"><c>ok</c></r>")]
    public void XmlElementNode_ParsedFromXml11ControlChars_RejectedUnderXml10_EmitsNcrsUnderXml11(string xml11)
    {
        var xml11Opts = new XmlSerializerOptions { XmlVersion = XmlVersion.Xml11 };
        var xml10Opts = new XmlSerializerOptions { XmlVersion = XmlVersion.Xml10 };

        XmlElementNode node = XmlElementNode.Parse(xml11, xml11Opts);

        // Must NEVER emit raw unvalidated control bytes into XML 1.0 output.
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => node.ToXmlString(xml10Opts));
        var envelope = new NodeEnvelope { Payload = node };
        Should.Throw<Exception>(() => S.Serialize(envelope, xml10Opts));

        // Verify the XML 1.0 failure is specifically character validation, not a root-name mismatch:
        ArgumentException directEx = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => node.ToXmlString(xml10Opts));
        directEx.Message.ShouldContain("invalid XML",Shouldly.Case.Insensitive);

        // Under XML 1.1, emits valid NCRs and round-trips cleanly.
        string serialized11 = node.ToXmlString(xml11Opts);
        serialized11.ShouldNotContain('\u0001');
        serialized11.ShouldNotContain('\u001F');
        XmlElementNode roundTripped = XmlElementNode.Parse("<?xml version=\"1.1\"?>" + serialized11, xml11Opts);
        XmlNode.DeepEquals(node, roundTripped).ShouldBeTrue();

        string serializedDoc11 = S.Serialize(envelope, xml11Opts);
        serializedDoc11.ShouldStartWith("<?xml version=\"1.1\"",Shouldly.Case.Sensitive);
        NodeEnvelope? serializerRoundTripped = S.Deserialize<NodeEnvelope>(serializedDoc11, xml11Opts);
        (serializerRoundTripped?.Payload).ShouldNotBeNull();
        XmlNode.DeepEquals(node, serializerRoundTripped!.Payload).ShouldBeTrue();
    }

    [Test]
    public void XmlElementNode_ParsedFromXml11C1Controls_EmitsValidNcrsUnderXml11()
    {
        var xml11Opts = new XmlSerializerOptions { XmlVersion = XmlVersion.Xml11 };
        const string xml11 = "<?xml version=\"1.1\"?><r><c a=\"&#x7F;&#x85;&#x9F;\">&#x7F;&#x85;&#x9F;</c></r>";

        XmlElementNode node = XmlElementNode.Parse(xml11, xml11Opts);
        string serialized11 = node.ToXmlString(xml11Opts);
        serialized11.ShouldContain("&#x7F;",Shouldly.Case.Sensitive);
        serialized11.ShouldContain("&#x85;",Shouldly.Case.Sensitive);
        serialized11.ShouldContain("&#x9F;",Shouldly.Case.Sensitive);
        serialized11.ShouldNotContain('\u007F');
        serialized11.ShouldNotContain('\u0085');
        serialized11.ShouldNotContain('\u009F');

        XmlElementNode roundTripped = XmlElementNode.Parse("<?xml version=\"1.1\"?>" + serialized11, xml11Opts);
        XmlNode.DeepEquals(node, roundTripped).ShouldBeTrue();
    }

    // ---- #1315: Bounded node/row counts against dense <a/><a/>... amplification ----

    [Test]
    public void DenseEmptyElements_Within16MiB_HitBoundedNodeAndRowCaps()
    {
        // 524,289 empty <a/> elements = ~2.1 MiB (well below 16 MiB byte cap),
        // producing > 524,288 XmlElementNode instances and > 1,048,576 XmlDocument preorder rows.
        const int count = 524_290;
        var sb = new StringBuilder(count * 4 + 16);
        sb.Append("<r>");
        for (int i = 0; i < count; i++)
            sb.Append("<a/>");
        sb.Append("</r>");
        byte[] denseUtf8 = Encoding.UTF8.GetBytes(sb.ToString());

        XmlProcessingException domEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlDocument.Parse(denseUtf8));
        domEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);

        XmlProcessingException nodeEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlElementNode.Parse(denseUtf8));
        nodeEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);

        // Normal document well within the cap still parses cleanly.
        var okSb = new StringBuilder(10_000 * 4 + 16);
        okSb.Append("<r>");
        for (int i = 0; i < 10_000; i++)
            okSb.Append("<a/>");
        okSb.Append("</r>");
        byte[] okUtf8 = Encoding.UTF8.GetBytes(okSb.ToString());
        using XmlDocument okDoc = XmlDocument.Parse(okUtf8);
        okDoc.RootElement.EnumerateElements().Count().ShouldBe(10_000);
        XmlElementNode okNode = XmlElementNode.Parse(okUtf8);
        okNode.ChildNodes.Count.ShouldBe(10_000);
    }

    private sealed class StringIncludeResolver(string href, string content) : IXmlIncludeResolver
    {
        public XmlIncludeResource? Resolve(XmlIncludeRequest request) =>
            string.Equals(request.Href, href, StringComparison.Ordinal)
                ? XmlIncludeResource.FromString(content, request.Href)
                : null;

        public ValueTask<XmlIncludeResource?> ResolveAsync(XmlIncludeRequest request, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Resolve(request));
    }

    [CoreXml.Serialization.XmlRoot("Envelope")]
    public sealed class NodeEnvelope
    {
        [CoreXml.Serialization.XmlElement("r")]
        public XmlElementNode? Payload { get; set; }
    }
}

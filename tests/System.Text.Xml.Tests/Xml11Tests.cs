using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Dom;
using System.Text.Xml.Serialization;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class Xml11Payload
{
    [XmlAttribute("tag")]
    public string? Tag { get; set; }

    public string? Body { get; set; }
}

[XmlSourceGenerationOptions(XmlVersion = XmlVersion.Xml11)]
[XmlSerializable(typeof(Xml11Payload))]
public sealed partial class Xml11GeneratedContext : XmlSerializerContext
{
}

public sealed class Xml11Tests
{

    [Fact]
    public void Options_DefaultToXml10_CopyVersion_AndRejectFourthEditionCombination()
    {
        var opts = new XmlSerializerOptions();
        Assert.Equal(XmlVersion.Xml10, opts.XmlVersion);
        Assert.Equal(Xml10Edition.Fifth, opts.XmlEdition);

        opts.XmlVersion = XmlVersion.Xml11;
        Assert.Equal(XmlVersion.Xml11, opts.XmlVersion);
        Assert.Throws<InvalidOperationException>(() => opts.XmlEdition = Xml10Edition.Fourth);

        var copy = new XmlSerializerOptions(opts);
        Assert.Equal(XmlVersion.Xml11, copy.XmlVersion);

        var fourth = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth };
        Assert.Throws<InvalidOperationException>(() => fourth.XmlVersion = XmlVersion.Xml11);

        Assert.Throws<ArgumentOutOfRangeException>(() => opts.XmlVersion = (XmlVersion)99);
        Assert.Throws<ArgumentOutOfRangeException>(() => new Utf8XmlReaderOptions { Version = (XmlVersion)99 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new XmlWriterOptions { XmlVersion = (XmlVersion)99 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new Utf8XmlNamespaceResolver(16, (XmlVersion)99));

        Assert.Throws<ArgumentException>(() =>
        {
            var reader = new Utf8XmlReader("<r/>"u8, state: new Utf8XmlReaderState(new Utf8XmlReaderOptions
            {
                Edition = Xml10Edition.Fourth,
                Version = XmlVersion.Xml11,
            }));
            _ = reader.Read();
        });

        Assert.Throws<ArgumentException>(() =>
        {
            using var _ = new Utf8XmlWriter(new ArrayBufferWriter<byte>(), new XmlWriterOptions
            {
                XmlEdition = Xml10Edition.Fourth,
                XmlVersion = XmlVersion.Xml11,
            });
        });
    }

    [Fact]
    public void CoreXmlReader_EnforcesMandatoryXml11Declaration()
    {
        var xml11 = new XmlSerializerOptions { XmlVersion = XmlVersion.Xml11 };
        xml11.MakeReadOnly();

        // Missing XML declaration fails under XML 1.1.
        Assert.Throws<XmlProcessingException>(() => ReadAllCore("<root/>", xml11));
        // Version 1.0 fails under XML 1.1.
        Assert.Throws<XmlProcessingException>(() => ReadAllCore("<?xml version=\"1.0\"?><root/>", xml11));
        // Leading whitespace before XML declaration fails.
        Assert.Throws<XmlProcessingException>(() => ReadAllCore(" <?xml version=\"1.1\"?><root/>", xml11));
        // NEL inside XML declaration fails.
        Assert.Throws<XmlProcessingException>(() => ReadAllCore("<?xml\u0085version=\"1.1\"?><root/>", xml11));

        // Valid XML 1.1 declaration succeeds (both Stream and TextReader).
        using (var sr = new StringReader("<?xml version=\"1.1\"?><root>ok</root>"))
        using (var r = xml11.CreateReader(sr))
        {
            Assert.Equal(XmlVersion.Xml11, r.Settings!.XmlVersion);
            Assert.Equal(CoreXmlNodeType.Element, r.MoveToContent());
            Assert.Equal("ok", r.ReadElementContentAsString());
        }

        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes("<?xml version=\"1.1\"?><root>ok</root>")))
        using (var r = xml11.CreateReader(ms))
        {
            Assert.Equal(XmlVersion.Xml11, r.Settings!.XmlVersion);
            Assert.Equal(CoreXmlNodeType.Element, r.MoveToContent());
            Assert.Equal("ok", r.ReadElementContentAsString());
        }
    }

    [Fact]
    public void CoreXmlReader_Xml11ControlCharRefs_LineEndings_AndNamespaces11()
    {
        var xml11 = new XmlSerializerOptions { XmlVersion = XmlVersion.Xml11 };
        xml11.MakeReadOnly();

        // Literal RestrictedChar is rejected; character reference is accepted.
        Assert.Throws<XmlProcessingException>(() => ReadAllCore("<?xml version=\"1.1\"?><r>\u0001</r>", xml11));
        Assert.Throws<XmlProcessingException>(() => ReadAllCore("<?xml version=\"1.1\"?><r>\u007F</r>", xml11));
        Assert.Throws<XmlProcessingException>(() => ReadAllCore("<?xml version=\"1.1\"?><r>\u0084</r>", xml11));
        Assert.Throws<XmlProcessingException>(() => ReadAllCore("<?xml version=\"1.1\"?><r>&#x0;</r>", xml11));

        const string doc = "<?xml version=\"1.1\"?><r a=\"&#x1;&#x1F;&#x7F;&#x85;&#x9F;\">&#x1;a\r\u0085b\u0085c\u2028d\r\u2028e</r>";
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(doc)))
        using (var r = xml11.CreateReader(ms))
        {
            Assert.Equal(CoreXmlNodeType.Element, r.MoveToContent());
            Assert.Equal("\u0001\u001F\u007F\u0085\u009F", r.GetAttribute("a"));
            // CR+NEL -> LF, NEL -> LF, LS -> LF, CR+LS -> LF+LF.
            Assert.Equal("\u0001a\nb\nc\nd\n\ne", r.ReadElementContentAsString());
        }

        // Namespaces 1.1: xmlns:p="" unbinds outer p, and grandchild can rebind p.
        const string ns11Ok = "<?xml version=\"1.1\"?><p:root xmlns:p=\"urn:one\"><child xmlns:p=\"\"><p:grand xmlns:p=\"urn:two\"/></child><p:after/></p:root>";
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(ns11Ok)))
        using (var r = xml11.CreateReader(ms))
        {
            Assert.Equal(CoreXmlNodeType.Element, r.MoveToContent());
            Assert.Equal("urn:one", r.NamespaceURI);
            Assert.True(r.Read()); // <child>
            Assert.Equal("child", r.LocalName);
            Assert.Null(r.LookupNamespace("p"));
            Assert.True(r.Read()); // <p:grand>
            Assert.Equal("urn:two", r.NamespaceURI);
            Assert.True(r.Read()); // </child>
            Assert.True(r.Read()); // <p:after/>
            Assert.Equal("urn:one", r.NamespaceURI);
        }

        // Using unbound prefix fails under Namespaces 1.1.
        const string ns11UnboundUse = "<?xml version=\"1.1\"?><p:root xmlns:p=\"urn:one\"><child xmlns:p=\"\"><p:bad/></child></p:root>";
        Assert.Throws<XmlProcessingException>(() => ReadAllCore(ns11UnboundUse, xml11));

        // Reserved xml/xmlns prefixes still cannot be unbound.
        Assert.Throws<XmlProcessingException>(() => ReadAllCore("<?xml version=\"1.1\"?><r xmlns:xml=\"\"/>", xml11));
        Assert.Throws<XmlProcessingException>(() => ReadAllCore("<?xml version=\"1.1\"?><r xmlns:xmlns=\"\"/>", xml11));
    }

    [Fact]
    public async Task CoreXmlReader_Xml11WithBoundedDtd_ExpandsControlCharEntity_SyncAndAsync()
    {
        var opts = new XmlSerializerOptions { XmlVersion = XmlVersion.Xml11, AllowDtd = true };
        opts.MakeReadOnly();
        const string xml = "<?xml version=\"1.1\"?><!DOCTYPE r [<!ENTITY ctrl \"&#x1;\">]><r>&ctrl;ok</r>";

        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml)))
        using (var r = opts.CreateReader(ms))
        {
            Assert.Equal(CoreXmlNodeType.Element, r.MoveToContent());
            Assert.Equal("\u0001ok", r.ReadElementContentAsString());
        }

        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml)))
        using (var r = opts.CreateReader(ms))
        {
            Assert.Equal(CoreXmlNodeType.Element, await r.MoveToContentAsync());
            Assert.True(await r.ReadAsync());
            Assert.Equal(CoreXmlNodeType.Text, r.NodeType);
            Assert.Equal("\u0001ok", await r.GetValueAsync());
        }
    }

    [Fact]
    public void CoreXmlFragmentRenderer_EscapesXml11RestrictedChars_AndSupportsNs11Unbinding()
    {
        var opts = new XmlSerializerOptions { XmlVersion = XmlVersion.Xml11 };
        opts.MakeReadOnly();
        const string xml = "<?xml version=\"1.1\"?><p:root xmlns:p=\"urn:one\"><c xmlns:p=\"\">&#x1;&#x85;&#x2028;</c></p:root>";
        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        using var r = opts.CreateReader(ms);
        Assert.Equal(CoreXmlNodeType.Element, r.MoveToContent());
        string outer = r.ReadOuterXml();
        Assert.Contains("&#x1;", outer, StringComparison.Ordinal);
        Assert.Contains("&#x85;", outer, StringComparison.Ordinal);
        Assert.Contains("&#x2028;", outer, StringComparison.Ordinal);
        Assert.Contains("xmlns:p=\"\"", outer, StringComparison.Ordinal);
    }

    [Fact]
    public void Utf8XmlReader_Xml11_SpanAndSingleByteMultiSegmentParity()
    {
        string xml = "<?xml version=\"1.1\"?>\u0085<r\u0085a=\"&#x1;&#x7F;&#x85;\" b\u2028=\u0085\"x\r\u0085y\u2028z\">&#x1;t\r\u0085u\u0085v\u2028w\r\u2028q<?pi\u0085data\u0085?></r\u2028>\u2028";
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        var opts = new Utf8XmlReaderOptions { Version = XmlVersion.Xml11 };

        static List<(XmlTokenType Type, string Name, string Value)> ReadTokens(ReadOnlySequence<byte> seq, Utf8XmlReaderOptions options)
        {
            var result = new List<(XmlTokenType, string, string)>();
            var reader = new Utf8XmlReader(seq, isFinalBlock: true, new Utf8XmlReaderState(options));
            while (reader.Read())
            {
                string name = reader.TokenType is XmlTokenType.StartElement or XmlTokenType.EndElement or XmlTokenType.Attribute or XmlTokenType.ProcessingInstruction or XmlTokenType.XmlDeclaration
                    ? reader.GetName()
                    : "";
                string value = reader.TokenType is XmlTokenType.Attribute or XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Comment or XmlTokenType.ProcessingInstruction or XmlTokenType.Whitespace
                    ? reader.GetString()
                    : "";
                result.Add((reader.TokenType, name, value));
            }
            return result;
        }

        // Single-segment span read
        var single = ReadTokens(new ReadOnlySequence<byte>(bytes), opts);
        // 1-byte chunked multi-segment read (forces every multi-byte NEL/LS and CR+NEL boundary split!)
        var chunked = ReadTokens(BuildSingleByteSequence(bytes), opts);

        Assert.Equal(single, chunked);
        Assert.Contains(single, t => t.Type == XmlTokenType.XmlDeclaration);
        Assert.Contains(single, t => t.Type == XmlTokenType.Attribute && string.Equals(t.Name, "a", StringComparison.Ordinal) && string.Equals(t.Value, "\u0001\u007F\u0085", StringComparison.Ordinal));
        Assert.Contains(single, t => t.Type == XmlTokenType.Attribute && string.Equals(t.Name, "b", StringComparison.Ordinal) && string.Equals(t.Value, "x y z", StringComparison.Ordinal));
        Assert.Contains(single, t => t.Type == XmlTokenType.Text && string.Equals(t.Value, "\u0001t\nu\nv\nw\n\nq", StringComparison.Ordinal));
        Assert.Contains(single, t => t.Type == XmlTokenType.ProcessingInstruction && string.Equals(t.Name, "pi", StringComparison.Ordinal) && string.Equals(t.Value, "data\n", StringComparison.Ordinal));

        // Verify TryCopyValueTo on single-segment XML 1.1 escaped attribute & text tokens.
        var copyReader = new Utf8XmlReader(bytes, state: new Utf8XmlReaderState(opts));
        Span<byte> copyBuf = stackalloc byte[128];
        bool sawAttrA = false, sawText = false;
        while (copyReader.Read())
        {
            if (copyReader.TokenType == XmlTokenType.Attribute && copyReader.NameSpan.SequenceEqual("a"u8))
            {
                Assert.True(copyReader.TryCopyValueTo(copyBuf, out int written));
                Assert.Equal("\u0001\u007F\u0085", Encoding.UTF8.GetString(copyBuf[..written]));
                sawAttrA = true;
            }
            else if (copyReader.TokenType == XmlTokenType.Text)
            {
                Assert.True(copyReader.TryCopyValueTo(copyBuf, out int written));
                Assert.Equal("\u0001t\nu\nv\nw\n\nq", Encoding.UTF8.GetString(copyBuf[..written]));
                sawText = true;
            }
        }
        Assert.True(sawAttrA && sawText);

        // Reject literal control / DEL / C1 and missing decl under XML 1.1.
        Assert.Throws<FormatException>(() => ReadTokens(new ReadOnlySequence<byte>("<r/>"u8.ToArray()), opts));
        Assert.Throws<FormatException>(() => ReadTokens(new ReadOnlySequence<byte>("<?xml version=\"1.0\"?><r/>"u8.ToArray()), opts));
        Assert.Throws<FormatException>(() => ReadTokens(new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes("<?xml version=\"1.1\"?><r>\u0001</r>")), opts));
        Assert.Throws<FormatException>(() => ReadTokens(new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes("<?xml version=\"1.1\"?><r>\u007F</r>")), opts));
        Assert.Throws<FormatException>(() => ReadTokens(new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes("<?xml version=\"1.1\"?><r>\u009F</r>")), opts));
    }

    [Fact]
    public void Utf8XmlNamespaceResolver_SupportsNamespaces11PrefixUndeclaration()
    {
        using var ns10 = new Utf8XmlNamespaceResolver(16, XmlVersion.Xml10);
        Assert.Equal(XmlVersion.Xml10, ns10.XmlVersion);
        ns10.PushScope();
        Assert.Throws<FormatException>(() => ns10.Declare("p"u8, ""u8));

        using var ns11 = new Utf8XmlNamespaceResolver(16, XmlVersion.Xml11);
        Assert.Equal(XmlVersion.Xml11, ns11.XmlVersion);
        ns11.PushScope();
        ns11.Declare("p"u8, "urn:outer"u8);
        Assert.True(ns11.TryLookupNamespace("p"u8, isAttribute: false, out var outerUri));
        Assert.Equal("urn:outer", Encoding.UTF8.GetString(outerUri));

        ns11.PushScope();
        ns11.Declare("p"u8, ""u8);
        Assert.False(ns11.TryLookupNamespace("p"u8, isAttribute: false, out _));
        Assert.Throws<FormatException>(() => ns11.LookupNamespace("p"u8, isAttribute: false));

        ns11.PopScope();
        Assert.True(ns11.TryLookupNamespace("p"u8, isAttribute: false, out var restoredUri));
        Assert.Equal("urn:outer", Encoding.UTF8.GetString(restoredUri));
    }

    [Fact]
    public void Utf8XmlWriter_And_CoreXmlWriter_EmitXml11Declaration_EscapeRestrictedAndLineEnds_AndSupportNs11()
    {
        // Utf8XmlWriter
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8XmlWriter(buffer, new XmlWriterOptions { XmlVersion = XmlVersion.Xml11, NamespaceMode = true, LexicalMode = true }))
        {
            writer.XmlDeclaration(includeEncoding: true, standalone: null);
            writer.StartElement("p:root");
            writer.Attribute("xmlns:p", "urn:one");
            writer.StartElement("child");
            writer.Attribute("xmlns:p", "");
            writer.Attribute("a", "\u0001\u001F\u007F\u0085\u009F\u2028");
            writer.Text("\u0001hi\u0085there\u2028");
            writer.EndElement();
            writer.EndElement();
            writer.Complete();
        }

        string written = Encoding.UTF8.GetString(buffer.WrittenSpan);
        Assert.StartsWith("<?xml version=\"1.1\" encoding=\"UTF-8\"?>", written, StringComparison.Ordinal);
        Assert.Contains("xmlns:p=\"\"", written, StringComparison.Ordinal);
        Assert.Contains("&#x1;", written, StringComparison.Ordinal);
        Assert.Contains("&#x1F;", written, StringComparison.Ordinal);
        Assert.Contains("&#x7F;", written, StringComparison.Ordinal);
        Assert.Contains("&#x85;", written, StringComparison.Ordinal);
        Assert.Contains("&#x9F;", written, StringComparison.Ordinal);
        Assert.Contains("&#x2028;", written, StringComparison.Ordinal);

        // Literal restricted chars in Comment / CDATA / PI are rejected under XML 1.1 (fresh writer per fault).
        var xml11Lexical = new XmlWriterOptions { XmlVersion = XmlVersion.Xml11, LexicalMode = true };
        using (var w = new Utf8XmlWriter(new ArrayBufferWriter<byte>(), xml11Lexical))
        {
            w.XmlDeclaration(includeEncoding: false, standalone: null);
            w.StartElement("r");
            Assert.Throws<ArgumentException>(() => w.Comment("\u0001"));
        }
        using (var w = new Utf8XmlWriter(new ArrayBufferWriter<byte>(), xml11Lexical))
        {
            w.XmlDeclaration(includeEncoding: false, standalone: null);
            w.StartElement("r");
            Assert.Throws<ArgumentException>(() => w.CData("\u007F"));
        }
        using (var w = new Utf8XmlWriter(new ArrayBufferWriter<byte>(), xml11Lexical))
        {
            w.XmlDeclaration(includeEncoding: false, standalone: null);
            w.StartElement("r");
            Assert.Throws<ArgumentException>(() => w.ProcessingInstruction("pi", "\u009F"));
        }

        // CoreXmlWriter
        var coreOpts = new XmlSerializerOptions { XmlVersion = XmlVersion.Xml11 };
        coreOpts.MakeReadOnly();
        using var ms = new MemoryStream();
        using (var coreWriter = coreOpts.CreateCandidateWriter(ms))
        {
            Assert.Equal(XmlVersion.Xml11, coreWriter.Settings!.XmlVersion);
            coreWriter.WriteStartDocument();
            coreWriter.WriteStartElement("p", "root", "urn:one");
            coreWriter.WriteStartElement("child");
            coreWriter.WriteAttributeString("xmlns", "p", "http://www.w3.org/2000/xmlns/", "");
            Assert.Null(coreWriter.LookupPrefix("urn:one"));
            coreWriter.WriteString("\u0001\u0085\u2028");
            coreWriter.WriteEndElement();
            coreWriter.WriteEndElement();
            coreWriter.WriteEndDocument();
        }
        string coreXml = Encoding.UTF8.GetString(ms.ToArray());
        Assert.StartsWith("<?xml version=\"1.1\"?>", coreXml, StringComparison.Ordinal);
        Assert.Contains("xmlns:p=\"\"", coreXml, StringComparison.Ordinal);
        Assert.Contains("&#x1;&#x85;&#x2028;", coreXml, StringComparison.Ordinal);
    }

    [Fact]
    public void XmlDocument_ParsesXml11_UnescapesControls_AndEnforcesNamespaces11()
    {
        var readerOpts = new Utf8XmlReaderOptions { Version = XmlVersion.Xml11 };
        byte[] valid = Encoding.UTF8.GetBytes("<?xml version=\"1.1\"?><p:root xmlns:p=\"urn:a\"><c xmlns:p=\"\" a=\"&#x1;&#x85;\">&#x1;x\u0085y\u2028z</c></p:root>");
        using (var doc = XmlDocument.Parse(valid, readerOpts))
        {
            Assert.Equal("urn:a", doc.RootElement.NamespaceUri);
            Assert.True(doc.RootElement.TryGetElement("c", out var child, ""));
            Assert.Equal("\u0001\u0085", child.GetAttribute("a"));
            Assert.Equal("\u0001x\ny\nz", child.GetInnerText());
        }

        // XmlElementView deserialization under XML 1.1
        var xml11Opts = new XmlSerializerOptions { XmlVersion = XmlVersion.Xml11 };
        byte[] payloadDoc = Encoding.UTF8.GetBytes("<?xml version=\"1.1\"?><Xml11Payload tag=\"&#x1;\"><Body>&#x7F;hi\u0085</Body></Xml11Payload>");
        using (var doc = XmlDocument.Parse(payloadDoc, readerOpts))
        {
            var deserialized = doc.RootElement.Deserialize<Xml11Payload>(xml11Opts)!;
            Assert.Equal("\u0001", deserialized.Tag);
            Assert.Equal("\u007Fhi\n", deserialized.Body);
        }

        byte[] unbound = Encoding.UTF8.GetBytes("<?xml version=\"1.1\"?><p:root xmlns:p=\"urn:a\"><c xmlns:p=\"\"><p:bad/></c></p:root>");
        Assert.Throws<FormatException>(() => XmlDocument.Parse(unbound, readerOpts));
    }

    [Fact]
    public async Task XmlSerializer_SyncAsyncAndSourceGenerated_RoundTripsXml11ControlsAndLineEndings()
    {
        var payload = new Xml11Payload
        {
            Tag = "t\u0001\u001F\u007F\u0085\u009F\u2028",
            Body = "b\u0001\u0008\u000B\u000C\u001F\u007F\u0085\u009F\u2028end",
        };
        var opts = new XmlSerializerOptions { XmlVersion = XmlVersion.Xml11 };

        // 1. Sync string + bytes + stream (reflection)
        string xml = XmlSerializer.Serialize(payload, opts);
        Assert.StartsWith("<?xml version=\"1.1\"", xml, StringComparison.Ordinal);
        var fromString = XmlSerializer.Deserialize<Xml11Payload>(xml, opts)!;
        Assert.Equal(payload.Tag, fromString.Tag);
        Assert.Equal(payload.Body, fromString.Body);

        byte[] bytes = XmlSerializer.SerializeToUtf8Bytes(payload, opts);
        var fromBytes = XmlSerializer.Deserialize<Xml11Payload>(bytes.AsSpan(), opts)!;
        Assert.Equal(payload.Tag, fromBytes.Tag);
        Assert.Equal(payload.Body, fromBytes.Body);

        // 2. Async Stream
        using (var ms = new MemoryStream())
        {
            await XmlSerializer.SerializeAsync(ms, payload, opts);
            ms.Position = 0;
            Assert.StartsWith("<?xml version=\"1.1\"", Encoding.UTF8.GetString(ms.ToArray()), StringComparison.Ordinal);
            var fromAsyncStream = await XmlSerializer.DeserializeAsync<Xml11Payload>(ms, opts);
            Assert.NotNull(fromAsyncStream);
            Assert.Equal(payload.Tag, fromAsyncStream!.Tag);
            Assert.Equal(payload.Body, fromAsyncStream.Body);
        }

        // 3. Async Pipe
        var pipe = new Pipe();
        await XmlSerializer.SerializeAsync(pipe.Writer, payload, opts);
        await pipe.Writer.CompleteAsync();
        var fromPipe = await XmlSerializer.DeserializeAsync<Xml11Payload>(pipe.Reader, opts);
        await pipe.Reader.CompleteAsync();
        Assert.NotNull(fromPipe);
        Assert.Equal(payload.Tag, fromPipe!.Tag);
        Assert.Equal(payload.Body, fromPipe.Body);

        // 4. Source-generated context with [XmlSourceGenerationOptions(XmlVersion = XmlVersion.Xml11)]
        var ctx = Xml11GeneratedContext.Default;
        Assert.Equal(XmlVersion.Xml11, ctx.Options.XmlVersion);
        string sgXml = XmlSerializer.Serialize(payload, ctx);
        Assert.StartsWith("<?xml version=\"1.1\"", sgXml, StringComparison.Ordinal);
        var sgRoundTrip = XmlSerializer.Deserialize<Xml11Payload>(sgXml, ctx)!;
        Assert.Equal(payload.Tag, sgRoundTrip.Tag);
        Assert.Equal(payload.Body, sgRoundTrip.Body);

        byte[] sgBytes = XmlSerializer.SerializeToUtf8Bytes(payload, ctx);
        var sgFromSpan = XmlSerializer.Deserialize<Xml11Payload>(sgBytes.AsSpan(), ctx)!;
        Assert.Equal(payload.Tag, sgFromSpan.Tag);
        Assert.Equal(payload.Body, sgFromSpan.Body);

        // 5. Async stream deserialization with >2 KiB XML 1.1 text containing literal NEL/LS & CR+NEL at 2048-byte block boundary.
        string boundaryBody = new string('x', 2046) + "\r\u0085" + new string('y', 100) + "\u0085" + "\u2028";
        byte[] boundaryDoc = Encoding.UTF8.GetBytes("<?xml version=\"1.1\"?><Xml11Payload><Body>" + boundaryBody + "</Body></Xml11Payload>");
        using (var boundaryStream = new MemoryStream(boundaryDoc))
        {
            var parsed = await XmlSerializer.DeserializeAsync<Xml11Payload>(boundaryStream, opts);
            Assert.NotNull(parsed);
            Assert.Equal(new string('x', 2046) + "\n" + new string('y', 100) + "\n\n", parsed!.Body);
        }

        // 6. Async sequence round-trip (WrappedDocument) under XML 1.1.
        static async IAsyncEnumerable<Xml11Payload> YieldTwo()
        {
            await Task.Yield();
            yield return new Xml11Payload { Tag = "a\u0001", Body = "one\u0085" };
            yield return new Xml11Payload { Tag = "b\u007F", Body = "two\u2028" };
        }
        using (var seqStream = new MemoryStream())
        {
            await XmlSerializer.SerializeAsyncEnumerable(seqStream, YieldTwo(), XmlAsyncSequenceMode.WrappedDocument, opts);
            seqStream.Position = 0;
            Assert.StartsWith("<?xml version=\"1.1\"", Encoding.UTF8.GetString(seqStream.ToArray()), StringComparison.Ordinal);
            var items = new List<Xml11Payload?>();
            await foreach (var item in XmlSerializer.DeserializeAsyncEnumerable<Xml11Payload>(seqStream, opts))
                items.Add(item);
            Assert.Equal(2, items.Count);
            Assert.Equal("a\u0001", items[0]!.Tag);
            Assert.Equal("one\u0085", items[0]!.Body);
            Assert.Equal("b\u007F", items[1]!.Tag);
            Assert.Equal("two\u2028", items[1]!.Body);
        }
    }

    [Fact]
    public void W3cCorpus_Xml11AndNamespaces11_SelectedRepresentativeFiles()
    {
        string? corpusRoot = ResolveCorpusRoot();
        if (corpusRoot is null)
            return;

        var xml11Opts = new XmlSerializerOptions { XmlVersion = XmlVersion.Xml11, AllowDtd = true, AllowLatin1AndWindows1252 = true };
        xml11Opts.MakeReadOnly();

        // All 5 valid cases in W3C eduni/namespaces/1.1 (rmt-ns11-001..004, 006).
        string[] ns11Valid =
        [
            "eduni/namespaces/1.1/001.xml",
            "eduni/namespaces/1.1/002.xml",
            "eduni/namespaces/1.1/003.xml",
            "eduni/namespaces/1.1/004.xml",
            "eduni/namespaces/1.1/006.xml",
        ];
        foreach (string rel in ns11Valid)
        {
            string full = Path.Combine(corpusRoot, rel);
            if (!File.Exists(full)) continue;
            using var fs = File.OpenRead(full);
            using var reader = xml11Opts.CreateReader(fs);
            while (reader.Read()) { }
        }

        // All 3 not-wf cases in W3C eduni/namespaces/1.1 (rmt-ns11-005, ht-bh-ns11-007, 008).
        string[] ns11NotWf =
        [
            "eduni/namespaces/1.1/005.xml",
            "eduni/namespaces/1.1/007.xml",
            "eduni/namespaces/1.1/008.xml",
        ];
        foreach (string rel in ns11NotWf)
        {
            string full = Path.Combine(corpusRoot, rel);
            if (!File.Exists(full)) continue;
            using var fs = File.OpenRead(full);
            Assert.Throws<XmlProcessingException>(() =>
            {
                using var reader = xml11Opts.CreateReader(fs);
                while (reader.Read()) { }
            });
        }

        // Representative standalone XML 1.1 valid files in W3C eduni/xml-1.1
        // (vanilla 1.1, NEL/LSEP/CR-NEL/CR-LSEP, NMTOKENS, C0/C1 char refs, element whitespace, C0 in entity).
        string[] xml11Valid =
        [
            "eduni/xml-1.1/007.xml",
            "eduni/xml-1.1/023.xml",
            "eduni/xml-1.1/025.xml",
            "eduni/xml-1.1/027.xml",
            "eduni/xml-1.1/029.xml",
            "eduni/xml-1.1/031.xml",
            "eduni/xml-1.1/033.xml",
            "eduni/xml-1.1/035.xml",
            "eduni/xml-1.1/043.xml",
            "eduni/xml-1.1/045.xml",
            "eduni/xml-1.1/047.xml",
            "eduni/xml-1.1/049.xml",
            "eduni/xml-1.1/051.xml",
            "eduni/xml-1.1/054.xml",
        ];
        foreach (string rel in xml11Valid)
        {
            string full = Path.Combine(corpusRoot, rel);
            if (!File.Exists(full)) continue;
            using var fs = File.OpenRead(full);
            using var reader = xml11Opts.CreateReader(fs);
            while (reader.Read()) { }
        }

        // Representative standalone XML 1.1 not-wf / error files in W3C eduni/xml-1.1
        // (implausible version, literal C1/DEL/C0 controls, illegal namechar, NEL/LSEP in XML declaration).
        string[] xml11NotWf =
        [
            "eduni/xml-1.1/008.xml",
            "eduni/xml-1.1/011.xml",
            "eduni/xml-1.1/013.xml",
            "eduni/xml-1.1/020.xml",
            "eduni/xml-1.1/021.xml",
            "eduni/xml-1.1/039.xml",
            "eduni/xml-1.1/041.xml",
            "eduni/xml-1.1/056.xml",
            "eduni/xml-1.1/057.xml",
        ];
        foreach (string rel in xml11NotWf)
        {
            string full = Path.Combine(corpusRoot, rel);
            if (!File.Exists(full)) continue;
            using var fs = File.OpenRead(full);
            Assert.Throws<XmlProcessingException>(() =>
            {
                using var reader = xml11Opts.CreateReader(fs);
                while (reader.Read()) { }
            });
        }
    }

    private static void ReadAllCore(string xml, XmlSerializerOptions options)
    {
        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        using var r = options.CreateReader(ms);
        while (r.Read()) { }
    }

    private static ReadOnlySequence<byte> BuildSingleByteSequence(byte[] data)
    {
        if (data.Length == 0) return ReadOnlySequence<byte>.Empty;
        ByteSegment first = new(data.AsMemory(0, 1));
        ByteSegment current = first;
        for (int i = 1; i < data.Length; i++)
            current = current.Append(data.AsMemory(i, 1));
        return new ReadOnlySequence<byte>(first, 0, current, 1);
    }

    private sealed class ByteSegment : ReadOnlySequenceSegment<byte>
    {
        public ByteSegment(ReadOnlyMemory<byte> memory) => Memory = memory;

        public ByteSegment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new ByteSegment(memory) { RunningIndex = RunningIndex + Memory.Length };
            Next = next;
            return next;
        }
    }

    private static string? ResolveCorpusRoot()
    {
        string? env = Environment.GetEnvironmentVariable("STX_XML5_CORPUS_ROOT");
        if (!string.IsNullOrWhiteSpace(env) && Directory.Exists(env))
            return env;

        string dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8; i++)
        {
            string candidate = Path.Combine(dir, "corpus", "w3c-20130923", "xmlconf");
            if (Directory.Exists(candidate))
                return candidate;
            string? parent = Path.GetDirectoryName(dir);
            if (parent is null || string.Equals(parent, dir, StringComparison.Ordinal)) break;
            dir = parent;
        }
        return null;
    }
}

using System.Text;
using System.Text.Xml;
using System.Text.Xml.Dom;
using System.Text.Xml.XInclude;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class XIncludeTests
{
    private sealed class DictionaryIncludeResolver(Dictionary<string, Func<XmlIncludeRequest, XmlIncludeResource?>> entries) : IXmlIncludeResolver
    {
        public List<XmlIncludeRequest> Requests { get; } = [];

        public XmlIncludeResource? Resolve(XmlIncludeRequest request)
        {
            Requests.Add(request);
            return entries.TryGetValue(request.ResolvedUri, out var factory) ? factory(request) : null;
        }

        public async ValueTask<XmlIncludeResource?> ResolveAsync(XmlIncludeRequest request, CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            return Resolve(request);
        }
    }

    [Fact]
    public async Task ExternalInclude_WithoutResolver_FailsClosed_AndNeverInvokesFallback()
    {
        const string xml = """
            <doc xmlns:xi="http://www.w3.org/2001/XInclude">
              <xi:include href="file:///etc/passwd">
                <xi:fallback><safe/></xi:fallback>
              </xi:include>
            </doc>
            """;

        var opts = new XmlIncludeOptions { BaseUri = "http://example.org/main.xml" };
        Assert.Null(opts.Resolver);

        Assert.Throws<XmlProcessingException>(() => XmlIncludeProcessor.Process(xml, opts));
        await Assert.ThrowsAsync<XmlProcessingException>(async () => await XmlIncludeProcessor.ProcessAsync(xml, opts));
    }

    [Fact]
    public async Task XmlInclude_ResolvesExternalXml_NestedIncludes_BaseAndLangFixup_SyncAndAsync()
    {
        var resolver = new DictionaryIncludeResolver(new(StringComparer.Ordinal)
        {
            ["http://example.org/chapters/ch1.xml"] = _ => XmlIncludeResource.FromString(
                """<chapter xmlns:xi="http://www.w3.org/2001/XInclude" xml:lang="fr"><title>Bonjour</title><xi:include href="sub/part.xml"/></chapter>""",
                resolvedUri: "http://example.org/chapters/ch1.xml"),
            ["http://example.org/chapters/sub/part.xml"] = _ => XmlIncludeResource.FromString(
                """<part><note>Deep</note></part>""",
                resolvedUri: "http://example.org/chapters/sub/part.xml"),
        });

        const string root = """
            <book xmlns:xi="http://www.w3.org/2001/XInclude" xml:lang="en">
              <xi:include href="chapters/ch1.xml"/>
            </book>
            """;

        var opts = new XmlIncludeOptions
        {
            Resolver = resolver,
            BaseUri = "http://example.org/book.xml",
        };

        string syncResult = XmlIncludeProcessor.Process(root, opts);
        string asyncResult = await XmlIncludeProcessor.ProcessAsync(root, opts);
        Assert.Equal(syncResult, asyncResult);

        using var doc = XmlIncludeProcessor.ProcessToDocument(Encoding.UTF8.GetBytes(root), opts);
        Assert.True(doc.RootElement.TryGetElement("chapter", out var chapter));
        Assert.Equal("http://example.org/chapters/ch1.xml", chapter.ResolveBaseUri());
        Assert.Equal("fr", chapter.GetAttribute("lang", "http://www.w3.org/XML/1998/namespace"));

        Assert.True(chapter.TryGetElement("part", out var part));
        Assert.Equal("http://example.org/chapters/sub/part.xml", part.ResolveBaseUri());
        // Included <part> had no xml:lang while parent <chapter> had xml:lang="fr" -> fixup emits xml:lang="".
        Assert.Equal("", part.GetAttribute("lang", "http://www.w3.org/XML/1998/namespace"));
        Assert.True(part.TryGetElement("note", out var note));
        Assert.Equal("Deep", note.GetInnerText());
    }

    [Fact]
    public async Task TextInclude_SupportsEncoding_Bom_Rfc5147FragId_AndRejectsIllegalXmlChars()
    {
        var resolver = new DictionaryIncludeResolver(new(StringComparer.Ordinal)
        {
            ["http://example.org/code.txt"] = _ => XmlIncludeResource.FromString("line0\nline1 <tag> & ok\nline2\n"),
            ["http://example.org/utf16.txt"] = _ => XmlIncludeResource.FromBytes(
                Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("café")).ToArray()),
            ["http://example.org/latin1.txt"] = _ => XmlIncludeResource.FromBytes(
                Encoding.Latin1.GetBytes("naïve")),
            ["http://example.org/nul.txt"] = _ => XmlIncludeResource.FromBytes("bad\0text"u8.ToArray()),
        });

        var opts = new XmlIncludeOptions { Resolver = resolver, BaseUri = "http://example.org/doc.xml" };

        const string doc1 = """
            <doc xmlns:xi="http://www.w3.org/2001/XInclude">
              <all><xi:include href="code.txt" parse="text"/></all>
              <lines><xi:include href="code.txt" parse="text/plain" fragid="line=1,2"/></lines>
              <chars><xi:include href="code.txt" parse="text" fragid="char=0,5"/></chars>
              <u16><xi:include href="utf16.txt" parse="text"/></u16>
              <l1><xi:include href="latin1.txt" parse="text" encoding="ISO-8859-1"/></l1>
            </doc>
            """;

        using var result = await XmlIncludeProcessor.ProcessToDocumentAsync(Encoding.UTF8.GetBytes(doc1), opts);
        Assert.True(result.RootElement.TryGetElement("all", out var all));
        Assert.Equal("line0\nline1 <tag> & ok\nline2\n", all.GetInnerText());

        Assert.True(result.RootElement.TryGetElement("lines", out var lines));
        Assert.Equal("line1 <tag> & ok\n", lines.GetInnerText());

        Assert.True(result.RootElement.TryGetElement("chars", out var chars));
        Assert.Equal("line0", chars.GetInnerText());

        Assert.True(result.RootElement.TryGetElement("u16", out var u16));
        Assert.Equal("café", u16.GetInnerText());

        Assert.True(result.RootElement.TryGetElement("l1", out var l1));
        Assert.Equal("naïve", l1.GetInnerText());

        // Illegal NUL in parse="text" is a fatal error (does NOT invoke fallback).
        const string nulDoc = """
            <doc xmlns:xi="http://www.w3.org/2001/XInclude">
              <xi:include href="nul.txt" parse="text"><xi:fallback>never</xi:fallback></xi:include>
            </doc>
            """;
        Assert.Throws<XmlProcessingException>(() => XmlIncludeProcessor.Process(nulDoc, opts));
    }

    [Fact]
    public async Task Fallback_ActivatesOnlyOnResourceErrors_NotOnFatalErrors_AndSupportsNestedInclude()
    {
        var resolver = new DictionaryIncludeResolver(new(StringComparer.Ordinal)
        {
            ["http://example.org/iofail.xml"] = _ => throw new IOException("simulated offline"),
            ["http://example.org/backup.xml"] = _ => XmlIncludeResource.FromString("<ok>from-backup</ok>"),
            ["http://example.org/malformed.xml"] = _ => XmlIncludeResource.FromString("<broken>"),
        });

        var opts = new XmlIncludeOptions { Resolver = resolver, BaseUri = "http://example.org/main.xml" };

        // Resource missing (null) -> fallback with nested <xi:include> succeeds.
        const string missingWithFallback = """
            <doc xmlns:xi="http://www.w3.org/2001/XInclude">
              <xi:include href="missing.xml">
                <xi:fallback><xi:include href="backup.xml"/></xi:fallback>
              </xi:include>
            </doc>
            """;
        using (var doc = XmlIncludeProcessor.ProcessToDocument(Encoding.UTF8.GetBytes(missingWithFallback), opts))
        {
            Assert.True(doc.RootElement.TryGetElement("ok", out var ok));
            Assert.Equal("from-backup", ok.GetInnerText());
        }

        // IOException -> fallback succeeds.
        const string ioWithFallback = """
            <doc xmlns:xi="http://www.w3.org/2001/XInclude">
              <xi:include href="iofail.xml"><xi:fallback><offline/></xi:fallback></xi:include>
            </doc>
            """;
        using (var doc = await XmlIncludeProcessor.ProcessToDocumentAsync(Encoding.UTF8.GetBytes(ioWithFallback), opts))
        {
            Assert.True(doc.RootElement.TryGetElement("offline", out _));
        }

        // Resource missing without fallback -> throws XmlProcessingException.
        const string missingNoFallback = """<doc xmlns:xi="http://www.w3.org/2001/XInclude"><xi:include href="missing.xml"/></doc>""";
        Assert.Throws<XmlProcessingException>(() => XmlIncludeProcessor.Process(missingNoFallback, opts));

        // Malformed XML in included resource is a FATAL error -> must NOT activate fallback.
        const string malformedWithFallback = """
            <doc xmlns:xi="http://www.w3.org/2001/XInclude">
              <xi:include href="malformed.xml"><xi:fallback><should-not-run/></xi:fallback></xi:include>
            </doc>
            """;
        Assert.Throws<XmlProcessingException>(() => XmlIncludeProcessor.Process(malformedWithFallback, opts));

        // Cancellation is NOT swallowed by fallback.
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await XmlIncludeProcessor.ProcessAsync(ioWithFallback, opts, cts.Token));
    }

    [Fact]
    public void CircularInclusion_And_BudgetBombs_AreRejectedAsFatalErrors()
    {
        var resolver = new DictionaryIncludeResolver(new(StringComparer.Ordinal)
        {
            ["http://example.org/a.xml"] = _ => XmlIncludeResource.FromString(
                """<a xmlns:xi="http://www.w3.org/2001/XInclude"><xi:include href="b.xml"/></a>"""),
            ["http://example.org/b.xml"] = _ => XmlIncludeResource.FromString(
                """<b xmlns:xi="http://www.w3.org/2001/XInclude"><xi:include href="a.xml"/></b>"""),
            ["http://example.org/big.txt"] = _ => XmlIncludeResource.FromString(new string('A', 200)),
            ["http://example.org/leaf.xml"] = _ => XmlIncludeResource.FromString("<leaf/>"),
        });

        // Indirect cycle A -> B -> A fails even with fallback.
        const string cycleDoc = """
            <root xmlns:xi="http://www.w3.org/2001/XInclude">
              <xi:include href="a.xml"><xi:fallback><nope/></xi:fallback></xi:include>
            </root>
            """;
        Assert.Throws<XmlProcessingException>(() => XmlIncludeProcessor.Process(cycleDoc, new XmlIncludeOptions
        {
            Resolver = resolver,
            BaseUri = "http://example.org/root.xml",
        }));

        // Same-document ancestor self-include fails.
        const string selfCycle = """
            <root xmlns:xi="http://www.w3.org/2001/XInclude" xml:id="r1">
              <xi:include xpointer="r1"/>
            </root>
            """;
        Assert.Throws<XmlProcessingException>(() => XmlIncludeProcessor.Process(selfCycle, new XmlIncludeOptions()));

        // MaxResourceBytes bomb rejected.
        const string bigDoc = """<root xmlns:xi="http://www.w3.org/2001/XInclude"><xi:include href="big.txt" parse="text"/></root>""";
        Assert.Throws<XmlProcessingException>(() => XmlIncludeProcessor.Process(bigDoc, new XmlIncludeOptions
        {
            Resolver = resolver,
            BaseUri = "http://example.org/root.xml",
            MaxResourceBytes = 50,
        }));

        // MaxIncludedDocuments rejected.
        const string manyDoc = """
            <root xmlns:xi="http://www.w3.org/2001/XInclude">
              <xi:include href="leaf.xml"/><xi:include href="leaf.xml"/><xi:include href="leaf.xml"/>
            </root>
            """;
        Assert.Throws<XmlProcessingException>(() => XmlIncludeProcessor.Process(manyDoc, new XmlIncludeOptions
        {
            Resolver = resolver,
            BaseUri = "http://example.org/root.xml",
            MaxIncludedDocuments = 2,
        }));

        // MaxOutputBytes rejected.
        Assert.Throws<XmlProcessingException>(() => XmlIncludeProcessor.Process(bigDoc, new XmlIncludeOptions
        {
            Resolver = resolver,
            BaseUri = "http://example.org/root.xml",
            MaxOutputBytes = 100,
        }));
    }

    [Fact]
    public void SameDocumentXPointer_And_XInclude11_SetXmlId_And_AttributeCopying()
    {
        const string doc = """
            <doc xmlns:xi="http://www.w3.org/2001/XInclude"
                 xmlns:xila="http://www.w3.org/2001/XInclude/local-attributes"
                 xmlns:ext="urn:ext">
              <defs>
                <widget xml:id="w1" color="red" ext:tier="old"><label>Alpha</label></widget>
                <widget xml:id="w2"><label>Beta</label></widget>
              </defs>
              <uses>
                <xi:include xpointer="w1" set-xml-id="w1-copy" xila:color="blue" ext:tier="new" ext:extra="yes"/>
                <xi:include fragid="element(/1/1/2)" set-xml-id=""/>
                <xi:include xpointer="xpointer(id('w2'))" set-xml-id="w2-copy"/>
                <xi:include xpointer="nonexistent"><xi:fallback><missing-target/></xi:fallback></xi:include>
              </uses>
            </doc>
            """;

        using var result = XmlIncludeProcessor.ProcessToDocument(Encoding.UTF8.GetBytes(doc), new XmlIncludeOptions(), new XmlDocumentOptions { XmlIdMode = XmlIdProcessingMode.Strict });
        Assert.True(result.ValidateXmlIds().IsValid);

        Assert.True(result.TryGetElementById("w1-copy", out var copy1));
        Assert.Equal("blue", copy1.GetAttribute("color"));
        Assert.Equal("new", copy1.GetAttribute("tier", "urn:ext"));
        Assert.Equal("yes", copy1.GetAttribute("extra", "urn:ext"));

        Assert.True(result.RootElement.TryGetElement("uses", out var uses));
        var widgets = uses.EnumerateElements("widget").ToArray();
        Assert.Equal(3, widgets.Length);
        Assert.Null(widgets[1].GetXmlId()); // set-xml-id="" stripped xml:id!
        Assert.Equal("w2-copy", widgets[2].GetXmlId());

        Assert.True(uses.TryGetElement("missing-target", out _));
    }

    [Fact]
    public void InvalidSyntax_ThrowsFatalXmlProcessingException()
    {
        var opts = new XmlIncludeOptions();
        // Fragment in href is forbidden per XInclude §3.1.
        Assert.Throws<XmlProcessingException>(() => XmlIncludeProcessor.Process(
            """<r xmlns:xi="http://www.w3.org/2001/XInclude"><xi:include href="a.xml#frag"/></r>""", opts));
        // Neither href nor xpointer.
        Assert.Throws<XmlProcessingException>(() => XmlIncludeProcessor.Process(
            """<r xmlns:xi="http://www.w3.org/2001/XInclude"><xi:include/></r>""", opts));
        // Nested xi:include directly inside xi:include.
        Assert.Throws<XmlProcessingException>(() => XmlIncludeProcessor.Process(
            """<r xmlns:xi="http://www.w3.org/2001/XInclude"><xi:include xpointer="x"><xi:include xpointer="y"/></xi:include></r>""", opts));
        // Multiple xi:fallback children.
        Assert.Throws<XmlProcessingException>(() => XmlIncludeProcessor.Process(
            """<r xmlns:xi="http://www.w3.org/2001/XInclude"><xi:include xpointer="x"><xi:fallback/><xi:fallback/></xi:include></r>""", opts));
        // Stray xi:fallback outside xi:include.
        Assert.Throws<XmlProcessingException>(() => XmlIncludeProcessor.Process(
            """<r xmlns:xi="http://www.w3.org/2001/XInclude"><xi:fallback/></r>""", opts));
        // Invalid parse attribute.
        Assert.Throws<XmlProcessingException>(() => XmlIncludeProcessor.Process(
            """<r xmlns:xi="http://www.w3.org/2001/XInclude"><xi:include href="a.xml" parse="binary"/></r>""", opts));
    }

    [Fact]
    public void Xml11_XInclude_EmitsXml11DeclarationAndPreservesControlCharRefs()
    {
        var resolver = new DictionaryIncludeResolver(new(StringComparer.Ordinal)
        {
            ["http://example.org/ctrl.xml"] = _ => XmlIncludeResource.FromString("<?xml version=\"1.1\"?><item>&#x1;&#x7F;</item>"),
        });

        const string root = "<?xml version=\"1.1\"?><doc xmlns:xi=\"http://www.w3.org/2001/XInclude\"><xi:include href=\"ctrl.xml\"/></doc>";
        var opts = new XmlIncludeOptions
        {
            Resolver = resolver,
            BaseUri = "http://example.org/root.xml",
            XmlVersion = XmlVersion.Xml11,
        };

        string xml = XmlIncludeProcessor.Process(root, opts);
        Assert.StartsWith("<?xml version=\"1.1\"?>", xml, StringComparison.Ordinal);
        Assert.Contains("&#x1;&#x7F;", xml, StringComparison.Ordinal);

        using var doc = XmlIncludeProcessor.ProcessToDocument(Encoding.UTF8.GetBytes(root), opts);
        Assert.True(doc.RootElement.TryGetElement("item", out var item));
        Assert.Equal("\u0001\u007F", item.GetInnerText());
    }

    [Fact]
    public async Task Regression_RelativeXmlBase_DefaultNsReset_CopiedPrefixCollision_Rfc5147_StreamIo_And_TopLevelComments()
    {
        // 1. Relative xml:base on included root must NOT be resolved twice; top-level comment/PI preserved.
        var resolver = new DictionaryIncludeResolver(new(StringComparer.Ordinal)
        {
            ["http://example.org/chapters/ch1.xml"] = _ => XmlIncludeResource.FromString(
                """<?xml version="1.0" encoding="ISO-8859-1"?><!--top-comment--><chapter xml:base="sub/" xmlns:xi="http://www.w3.org/2001/XInclude"><xi:include href="leaf.xml"/></chapter>""",
                resolvedUri: "http://example.org/chapters/ch1.xml"),
            ["http://example.org/chapters/sub/leaf.xml"] = _ => XmlIncludeResource.FromString("<leaf>ok-café</leaf>"),
            ["http://example.org/stream-fail.xml"] = _ => XmlIncludeResource.FromStream(new ThrowingReadStream()),
            ["http://example.org/emoji.txt"] = _ => XmlIncludeResource.FromString("A😀B\nsecond\n"),
            ["http://example.org/p-elem.xml"] = _ => XmlIncludeResource.FromString("""<p:box xmlns:p="urn:included"><p:inner/></p:box>"""),
        });

        var opts = new XmlIncludeOptions { Resolver = resolver, BaseUri = "http://example.org/root.xml" };

        const string baseAndNsDoc = """
            <root xmlns="urn:outer" xmlns:xi="http://www.w3.org/2001/XInclude">
              <unqualified xmlns=""/>
              <xi:include href="chapters/ch1.xml"/>
              <xi:include href="stream-fail.xml"><xi:fallback><stream-recovered xmlns=""/></xi:fallback></xi:include>
              <empty-line xmlns=""><xi:include href="emoji.txt" parse="text" fragid="line=0,0"/></empty-line>
              <rune-slice xmlns=""><xi:include href="emoji.txt" parse="text" fragid="char=1,2"/></rune-slice>
              <xi:include href="p-elem.xml" xmlns:p="urn:copied" p:attr="v"/>
            </root>
            """;

        string processed = await XmlIncludeProcessor.ProcessAsync(baseAndNsDoc, opts);
        Assert.Contains("<!--top-comment-->", processed, StringComparison.Ordinal);

        using var doc = XmlDocument.Parse(processed);
        Assert.Equal("urn:outer", doc.RootElement.NamespaceUri);

        // Non-included <unqualified xmlns=""/> kept empty namespace.
        Assert.True(doc.RootElement.TryGetElement("unqualified", out var unqual, ""));
        Assert.Equal("", unqual.NamespaceUri);

        // Relative xml:base="sub/" resolved once to http://example.org/chapters/sub/ -> leaf.xml resolved cleanly!
        Assert.True(doc.RootElement.TryGetElement("chapter", out var chapter, ""));
        Assert.Equal("http://example.org/chapters/sub/", chapter.ResolveBaseUri());
        Assert.True(chapter.TryGetElement("leaf", out var leaf, ""));
        Assert.Equal("ok-café", leaf.GetInnerText());

        // IOException during FromStream.Read triggered <xi:fallback>.
        Assert.True(doc.RootElement.TryGetElement("stream-recovered", out _, ""));

        // RFC 5147 line=0,0 returns empty string, and char=1,2 selects the full surrogate-pair emoji rune.
        Assert.True(doc.RootElement.TryGetElement("empty-line", out var emptyLine, ""));
        Assert.Equal("", emptyLine.GetInnerText());
        Assert.True(doc.RootElement.TryGetElement("rune-slice", out var runeSlice, ""));
        Assert.Equal("😀", runeSlice.GetInnerText());

        // Copied attribute p:attr (urn:copied) did NOT hijack <p:box> / <p:inner> (urn:included)!
        Assert.True(doc.RootElement.TryGetElement("box", out var box, "urn:included"));
        Assert.Equal("v", box.GetAttribute("attr", "urn:copied"));
        Assert.True(box.TryGetElement("inner", out var inner, "urn:included"));
        Assert.Equal("urn:included", inner.NamespaceUri);

        // AllowAttributeCopying = false disables set-xml-id as well.
        const string noCopyDoc = """
            <doc xmlns:xi="http://www.w3.org/2001/XInclude">
              <defs><item xml:id="orig"/></defs>
              <uses><xi:include xpointer="orig" set-xml-id="renamed"/></uses>
            </doc>
            """;
        using var noCopyResult = XmlIncludeProcessor.ProcessToDocument(
            Encoding.UTF8.GetBytes(noCopyDoc),
            new XmlIncludeOptions { AllowAttributeCopying = false });
        Assert.True(noCopyResult.RootElement.TryGetElement("uses", out var uses));
        Assert.True(uses.TryGetElement("item", out var copiedItem));
        Assert.Equal("orig", copiedItem.GetXmlId());
    }

    [Fact]
    public void L05_XInclude_RejectsUtf16IncludedDocumentWithMismatchedEncodingDeclaration()
    {
        byte[] utf16BadDecl = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"iso-8859-1\"?><part/>")];
        const string doc = "<doc xmlns:xi=\"http://www.w3.org/2001/XInclude\"><xi:include href=\"bad.xml\"/></doc>";
        var resolver = new DictionaryIncludeResolver(new Dictionary<string, Func<XmlIncludeRequest, XmlIncludeResource?>>(StringComparer.Ordinal)
        {
            ["bad.xml"] = req => XmlIncludeResource.FromBytes(utf16BadDecl, req.Href),
        });
        Assert.Throws<XmlProcessingException>(() =>
            XmlIncludeProcessor.Process(doc, new XmlIncludeOptions { Resolver = resolver }));
    }

    private sealed class ThrowingReadStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("simulated read failure");
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException<int>(new IOException("simulated async read failure"));
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

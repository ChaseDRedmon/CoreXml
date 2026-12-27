using System.Text;
using CoreXml;
using CoreXml.Dom;
using CoreXml.XInclude;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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

    [Test]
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
        opts.Resolver.ShouldBeNull();

        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlIncludeProcessor.Process(xml, opts));
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () => await XmlIncludeProcessor.ProcessAsync(xml, opts));
    }

    [Test]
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
        asyncResult.ShouldBe(syncResult);

        using var doc = XmlIncludeProcessor.ProcessToDocument(Encoding.UTF8.GetBytes(root), opts);
        doc.RootElement.TryGetElement("chapter", out var chapter).ShouldBeTrue();
        chapter.ResolveBaseUri().ShouldBe("http://example.org/chapters/ch1.xml");
        chapter.GetAttribute("lang", "http://www.w3.org/XML/1998/namespace").ShouldBe("fr");

        chapter.TryGetElement("part", out var part).ShouldBeTrue();
        part.ResolveBaseUri().ShouldBe("http://example.org/chapters/sub/part.xml");
        // Included <part> had no xml:lang while parent <chapter> had xml:lang="fr" -> fixup emits xml:lang="".
        part.GetAttribute("lang", "http://www.w3.org/XML/1998/namespace").ShouldBe("");
        part.TryGetElement("note", out var note).ShouldBeTrue();
        note.GetInnerText().ShouldBe("Deep");
    }

    [Test]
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
        result.RootElement.TryGetElement("all", out var all).ShouldBeTrue();
        all.GetInnerText().ShouldBe("line0\nline1 <tag> & ok\nline2\n");

        result.RootElement.TryGetElement("lines", out var lines).ShouldBeTrue();
        lines.GetInnerText().ShouldBe("line1 <tag> & ok\n");

        result.RootElement.TryGetElement("chars", out var chars).ShouldBeTrue();
        chars.GetInnerText().ShouldBe("line0");

        result.RootElement.TryGetElement("u16", out var u16).ShouldBeTrue();
        u16.GetInnerText().ShouldBe("café");

        result.RootElement.TryGetElement("l1", out var l1).ShouldBeTrue();
        l1.GetInnerText().ShouldBe("naïve");

        // Illegal NUL in parse="text" is a fatal error (does NOT invoke fallback).
        const string nulDoc = """
            <doc xmlns:xi="http://www.w3.org/2001/XInclude">
              <xi:include href="nul.txt" parse="text"><xi:fallback>never</xi:fallback></xi:include>
            </doc>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlIncludeProcessor.Process(nulDoc, opts));
    }

    [Test]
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
            doc.RootElement.TryGetElement("ok", out var ok).ShouldBeTrue();
            ok.GetInnerText().ShouldBe("from-backup");
        }

        // IOException -> fallback succeeds.
        const string ioWithFallback = """
            <doc xmlns:xi="http://www.w3.org/2001/XInclude">
              <xi:include href="iofail.xml"><xi:fallback><offline/></xi:fallback></xi:include>
            </doc>
            """;
        using (var doc = await XmlIncludeProcessor.ProcessToDocumentAsync(Encoding.UTF8.GetBytes(ioWithFallback), opts))
        {
            doc.RootElement.TryGetElement("offline", out _).ShouldBeTrue();
        }

        // Resource missing without fallback -> throws XmlProcessingException.
        const string missingNoFallback = """<doc xmlns:xi="http://www.w3.org/2001/XInclude"><xi:include href="missing.xml"/></doc>""";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlIncludeProcessor.Process(missingNoFallback, opts));

        // Malformed XML in included resource is a FATAL error -> must NOT activate fallback.
        const string malformedWithFallback = """
            <doc xmlns:xi="http://www.w3.org/2001/XInclude">
              <xi:include href="malformed.xml"><xi:fallback><should-not-run/></xi:fallback></xi:include>
            </doc>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlIncludeProcessor.Process(malformedWithFallback, opts));

        // Cancellation is NOT swallowed by fallback.
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(async () =>
            await XmlIncludeProcessor.ProcessAsync(ioWithFallback, opts, cts.Token));
    }

    [Test]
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
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlIncludeProcessor.Process(cycleDoc, new XmlIncludeOptions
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
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlIncludeProcessor.Process(selfCycle, new XmlIncludeOptions()));

        // MaxResourceBytes bomb rejected.
        const string bigDoc = """<root xmlns:xi="http://www.w3.org/2001/XInclude"><xi:include href="big.txt" parse="text"/></root>""";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlIncludeProcessor.Process(bigDoc, new XmlIncludeOptions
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
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlIncludeProcessor.Process(manyDoc, new XmlIncludeOptions
        {
            Resolver = resolver,
            BaseUri = "http://example.org/root.xml",
            MaxIncludedDocuments = 2,
        }));

        // MaxOutputBytes rejected.
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlIncludeProcessor.Process(bigDoc, new XmlIncludeOptions
        {
            Resolver = resolver,
            BaseUri = "http://example.org/root.xml",
            MaxOutputBytes = 100,
        }));
    }

    [Test]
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
        result.ValidateXmlIds().IsValid.ShouldBeTrue();

        result.TryGetElementById("w1-copy", out var copy1).ShouldBeTrue();
        copy1.GetAttribute("color").ShouldBe("blue");
        copy1.GetAttribute("tier", "urn:ext").ShouldBe("new");
        copy1.GetAttribute("extra", "urn:ext").ShouldBe("yes");

        result.RootElement.TryGetElement("uses", out var uses).ShouldBeTrue();
        var widgets = uses.EnumerateElements("widget").ToArray();
        widgets.Length.ShouldBe(3);
        widgets[1].GetXmlId().ShouldBeNull(); // set-xml-id="" stripped xml:id!
        widgets[2].GetXmlId().ShouldBe("w2-copy");

        uses.TryGetElement("missing-target", out _).ShouldBeTrue();
    }

    [Test]
    public void InvalidSyntax_ThrowsFatalXmlProcessingException()
    {
        var opts = new XmlIncludeOptions();
        // Fragment in href is forbidden per XInclude §3.1.
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlIncludeProcessor.Process(
            """<r xmlns:xi="http://www.w3.org/2001/XInclude"><xi:include href="a.xml#frag"/></r>""", opts));
        // Neither href nor xpointer.
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlIncludeProcessor.Process(
            """<r xmlns:xi="http://www.w3.org/2001/XInclude"><xi:include/></r>""", opts));
        // Nested xi:include directly inside xi:include.
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlIncludeProcessor.Process(
            """<r xmlns:xi="http://www.w3.org/2001/XInclude"><xi:include xpointer="x"><xi:include xpointer="y"/></xi:include></r>""", opts));
        // Multiple xi:fallback children.
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlIncludeProcessor.Process(
            """<r xmlns:xi="http://www.w3.org/2001/XInclude"><xi:include xpointer="x"><xi:fallback/><xi:fallback/></xi:include></r>""", opts));
        // Stray xi:fallback outside xi:include.
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlIncludeProcessor.Process(
            """<r xmlns:xi="http://www.w3.org/2001/XInclude"><xi:fallback/></r>""", opts));
        // Invalid parse attribute.
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlIncludeProcessor.Process(
            """<r xmlns:xi="http://www.w3.org/2001/XInclude"><xi:include href="a.xml" parse="binary"/></r>""", opts));
    }

    [Test]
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
        xml.ShouldStartWith("<?xml version=\"1.1\"?>",Shouldly.Case.Sensitive);
        xml.ShouldContain("&#x1;&#x7F;",Shouldly.Case.Sensitive);

        using var doc = XmlIncludeProcessor.ProcessToDocument(Encoding.UTF8.GetBytes(root), opts);
        doc.RootElement.TryGetElement("item", out var item).ShouldBeTrue();
        item.GetInnerText().ShouldBe("\u0001\u007F");
    }

    [Test]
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
        processed.ShouldContain("<!--top-comment-->",Shouldly.Case.Sensitive);

        using var doc = XmlDocument.Parse(processed);
        doc.RootElement.NamespaceUri.ShouldBe("urn:outer");

        // Non-included <unqualified xmlns=""/> kept empty namespace.
        doc.RootElement.TryGetElement("unqualified", out var unqual, "").ShouldBeTrue();
        unqual.NamespaceUri.ShouldBe("");

        // Relative xml:base="sub/" resolved once to http://example.org/chapters/sub/ -> leaf.xml resolved cleanly!
        doc.RootElement.TryGetElement("chapter", out var chapter, "").ShouldBeTrue();
        chapter.ResolveBaseUri().ShouldBe("http://example.org/chapters/sub/");
        chapter.TryGetElement("leaf", out var leaf, "").ShouldBeTrue();
        leaf.GetInnerText().ShouldBe("ok-café");

        // IOException during FromStream.Read triggered <xi:fallback>.
        doc.RootElement.TryGetElement("stream-recovered", out _, "").ShouldBeTrue();

        // RFC 5147 line=0,0 returns empty string, and char=1,2 selects the full surrogate-pair emoji rune.
        doc.RootElement.TryGetElement("empty-line", out var emptyLine, "").ShouldBeTrue();
        emptyLine.GetInnerText().ShouldBe("");
        doc.RootElement.TryGetElement("rune-slice", out var runeSlice, "").ShouldBeTrue();
        runeSlice.GetInnerText().ShouldBe("😀");

        // Copied attribute p:attr (urn:copied) did NOT hijack <p:box> / <p:inner> (urn:included)!
        doc.RootElement.TryGetElement("box", out var box, "urn:included").ShouldBeTrue();
        box.GetAttribute("attr", "urn:copied").ShouldBe("v");
        box.TryGetElement("inner", out var inner, "urn:included").ShouldBeTrue();
        inner.NamespaceUri.ShouldBe("urn:included");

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
        noCopyResult.RootElement.TryGetElement("uses", out var uses).ShouldBeTrue();
        uses.TryGetElement("item", out var copiedItem).ShouldBeTrue();
        copiedItem.GetXmlId().ShouldBe("orig");
    }

    [Test]
    public void L05_XInclude_RejectsUtf16IncludedDocumentWithMismatchedEncodingDeclaration()
    {
        byte[] utf16BadDecl = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"iso-8859-1\"?><part/>")];
        const string doc = "<doc xmlns:xi=\"http://www.w3.org/2001/XInclude\"><xi:include href=\"bad.xml\"/></doc>";
        var resolver = new DictionaryIncludeResolver(new Dictionary<string, Func<XmlIncludeRequest, XmlIncludeResource?>>(StringComparer.Ordinal)
        {
            ["bad.xml"] = req => XmlIncludeResource.FromBytes(utf16BadDecl, req.Href),
        });
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlIncludeProcessor.Process(doc, new XmlIncludeOptions { Resolver = resolver }));
    }

    [Test]
    public async Task Issue1255_And_1257_AcceptHeaderAscii_CycleVariants_RootByteAccounting_And_UsAsciiStrictness()
    {
        // 1. W3C §3.1: accept and accept-language outside #x20..#x7E (including &#xD;/&#xA;/&#x9; surviving XML §3.3.3 normalization, 0x7F, and non-ASCII) are fatal errors (never trigger xi:fallback)
        string[] invalidRawAttributeFragments = ["text/xml&#xD;&#xA;X-Injected: 1", "text/xml&#xA;", "en-US&#x9;", "text/&#x7F;xml", "fr-CA-\u00E9"];
        foreach (string badFragment in invalidRawAttributeFragments)
        {
            string badAcceptXml = $"<doc xmlns:xi=\"http://www.w3.org/2001/XInclude\"><xi:include href=\"a.xml\" accept=\"{badFragment}\"><xi:fallback><ok/></xi:fallback></xi:include></doc>";
            string badLangXml = $"<doc xmlns:xi=\"http://www.w3.org/2001/XInclude\"><xi:include href=\"a.xml\" accept-language=\"{badFragment}\"><xi:fallback><ok/></xi:fallback></xi:include></doc>";

            var resolverNeverCalled = new DictionaryIncludeResolver(new(StringComparer.Ordinal)
            {
                ["http://example.org/a.xml"] = _ => XmlIncludeResource.FromString("<a/>"),
            });
            var opts = new XmlIncludeOptions { Resolver = resolverNeverCalled, BaseUri = "http://example.org/root.xml" };
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlIncludeProcessor.Process(badAcceptXml, opts));
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () => await XmlIncludeProcessor.ProcessAsync(badLangXml, opts));
            resolverNeverCalled.Requests.ShouldBeEmpty();
        }

        // 2. Whole-doc-to-fragment cycle (root.xml -> b.xml -> root.xml#part) and fragment-to-whole-doc cycle
        const string rootWithPart = """
            <root xmlns:xi="http://www.w3.org/2001/XInclude">
              <section xml:id="part"><p>hi</p></section>
              <xi:include href="b.xml"/>
            </root>
            """;
        var cycleResolver = new DictionaryIncludeResolver(new(StringComparer.Ordinal)
        {
            ["http://example.org/root.xml"] = _ => XmlIncludeResource.FromString(rootWithPart),
            ["http://example.org/b.xml"] = _ => XmlIncludeResource.FromString(
                """<b xmlns:xi="http://www.w3.org/2001/XInclude"><xi:include href="root.xml" xpointer="part"/></b>"""),
        });
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlIncludeProcessor.Process(rootWithPart, new XmlIncludeOptions
        {
            Resolver = cycleResolver,
            BaseUri = "http://example.org/root.xml",
        }));

        // 3. Same-document XPointer alias loop (#s1 -> #s2 -> element(/1/1) which aliases #s1)
        const string aliasCycleDoc = """
            <root xmlns:xi="http://www.w3.org/2001/XInclude">
              <sec xml:id="s1"><xi:include xpointer="s2"/></sec>
              <sec xml:id="s2"><xi:include fragid="element(/1/1)"/></sec>
            </root>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlIncludeProcessor.Process(aliasCycleDoc, new XmlIncludeOptions()));
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () => await XmlIncludeProcessor.ProcessAsync(aliasCycleDoc, new XmlIncludeOptions()));

        // 4. Root document bytes count toward MaxTotalInputBytes
        string rootPad = $"<root xmlns:xi=\"http://www.w3.org/2001/XInclude\" pad=\"{new string('x', 120)}\"><xi:include href=\"inc.xml\"/></root>";
        var sizeResolver = new DictionaryIncludeResolver(new(StringComparer.Ordinal)
        {
            ["http://example.org/inc.xml"] = _ => XmlIncludeResource.FromBytes("<inc>012345678901234567890123456789</inc>"u8.ToArray()),
        });
        var tightTotalOpts = new XmlIncludeOptions
        {
            Resolver = sizeResolver,
            BaseUri = "http://example.org/root.xml",
            MaxResourceBytes = 500,
            MaxTotalInputBytes = Encoding.UTF8.GetByteCount(rootPad) + 10, // root fits, but root + inc exceeds MaxTotalInputBytes
        };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlIncludeProcessor.Process(rootPad, tightTotalOpts));
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () => await XmlIncludeProcessor.ProcessAsync(rootPad, tightTotalOpts));

        // Root alone exceeding MaxTotalInputBytes (even when < MaxResourceBytes) fails fast before DOM parsing
        var rootOverTotalOpts = new XmlIncludeOptions { MaxTotalInputBytes = 32, MaxResourceBytes = 4 * 1024 * 1024 };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlIncludeProcessor.Process(rootPad, rootOverTotalOpts)).FailureKind.ShouldBe(            XmlProcessingFailureKind.MaxSizeExceeded);
        (await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () => await XmlIncludeProcessor.ProcessAsync(rootPad, rootOverTotalOpts))).FailureKind.ShouldBe(            XmlProcessingFailureKind.MaxSizeExceeded);

        // 5. #1257: US-ASCII declared encoding allows pure 7-bit ASCII and rejects >= 0x80 bytes fail-closed
        byte[] validAsciiXml = "<?xml version=\"1.0\" encoding=\"US-ASCII\"?><part>plain-ascii</part>"u8.ToArray();
        byte[] smuggledNonAsciiXml = [.. "<?xml version=\"1.0\" encoding=\"US-ASCII\"?><part>"u8, 0xC3, 0xA9, .. "</part>"u8];
        var asciiResolver = new DictionaryIncludeResolver(new(StringComparer.Ordinal)
        {
            ["http://example.org/ok.xml"] = _ => XmlIncludeResource.FromBytes(validAsciiXml),
            ["http://example.org/bad.xml"] = _ => XmlIncludeResource.FromBytes(smuggledNonAsciiXml),
        });
        var asciiOpts = new XmlIncludeOptions { Resolver = asciiResolver, BaseUri = "http://example.org/root.xml" };
        string okOut = XmlIncludeProcessor.Process("<doc xmlns:xi=\"http://www.w3.org/2001/XInclude\"><xi:include href=\"ok.xml\"/></doc>", asciiOpts);
        okOut.ShouldContain("plain-ascii",Shouldly.Case.Sensitive);

        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlIncludeProcessor.Process("<doc xmlns:xi=\"http://www.w3.org/2001/XInclude\"><xi:include href=\"bad.xml\"/></doc>", asciiOpts));
    }

    [Test]
    public async Task Issue1278_NestedFallbackIncludes_EnforceMaxIncludeDepth_AndCoreReaderWriterClampMaxDepth()
    {
        var emptyResolver = new DictionaryIncludeResolver(new(StringComparer.Ordinal));
        var optsDepth2 = new XmlIncludeOptions
        {
            Resolver = emptyResolver,
            BaseUri = "http://example.org/root.xml",
            MaxIncludeDepth = 2,
            MaxElementDepth = 64,
        };

        // 2 nested failing includes (depth 1 -> fallback -> depth 2 -> fallback -> leaf) succeed at MaxIncludeDepth = 2.
        const string depth2FallbackXml =
            "<doc xmlns:xi=\"http://www.w3.org/2001/XInclude\">" +
            "<xi:include href=\"missing1.xml\"><xi:fallback>" +
            "<xi:include href=\"missing2.xml\"><xi:fallback><ok/></xi:fallback></xi:include>" +
            "</xi:fallback></xi:include></doc>";

        string okSync = XmlIncludeProcessor.Process(depth2FallbackXml, optsDepth2);
        string okAsync = await XmlIncludeProcessor.ProcessAsync(depth2FallbackXml, optsDepth2);
        okSync.ShouldContain("<ok",Shouldly.Case.Sensitive);
        okAsync.ShouldBe(okSync);

        // 3 nested failing includes exceed MaxIncludeDepth = 2 (both sync and async).
        const string depth3FallbackXml =
            "<doc xmlns:xi=\"http://www.w3.org/2001/XInclude\">" +
            "<xi:include href=\"m1.xml\"><xi:fallback>" +
            "<xi:include href=\"m2.xml\"><xi:fallback>" +
            "<xi:include href=\"m3.xml\"><xi:fallback><ok/></xi:fallback></xi:include>" +
            "</xi:fallback></xi:include></xi:fallback></xi:include></doc>";

        XmlProcessingException syncEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlIncludeProcessor.Process(depth3FallbackXml, optsDepth2));
        syncEx.Message.ShouldContain("nesting depth",Shouldly.Case.Insensitive);

        XmlProcessingException asyncEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
            await XmlIncludeProcessor.ProcessAsync(depth3FallbackXml, optsDepth2));
        asyncEx.Message.ShouldContain("nesting depth",Shouldly.Case.Insensitive);

        // Core iterative reader/writer MaxDepth upper clamp (1..4096).
        new Utf8XmlReaderOptions { MaxDepth = 4096 }.MaxDepth.ShouldBe(4096);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new Utf8XmlReaderOptions { MaxDepth = 4097 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new Utf8XmlReaderOptions { MaxDepth = int.MaxValue });

        new XmlWriterOptions { MaxDepth = 4096 }.MaxDepth.ShouldBe(4096);
        new XmlWriterOptions { MaxDepth = 0 }.MaxDepth.ShouldBe(64);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlWriterOptions { MaxDepth = 4097 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlWriterOptions { MaxDepth = int.MaxValue });

        var sink = new System.Buffers.ArrayBufferWriter<byte>();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new Utf8XmlWriter(sink, maxDepth: 4097, maxNameLength: 64, maxAttributes: 16, maxDocumentBytes: 4096));
        using var okWriter = new Utf8XmlWriter(sink, maxDepth: 4096, maxNameLength: 64, maxAttributes: 16, maxDocumentBytes: 4096);
        okWriter.StartElement("r");
        okWriter.EndElement();
        okWriter.Complete();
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

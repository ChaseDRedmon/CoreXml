using System.Text;
using CoreXml.Dom;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.DtdInfoset.Tests;

public sealed class DtdInfosetReaderTests
{
    [Test]
    public void CoreDefaults_RemainStrictlyDtdDisabled()
    {
        new XmlSerializerOptions().AllowDtd.ShouldBeFalse();
        new XmlSerializerOptions().ExternalDtdResolver.ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlDocument.Parse("<!DOCTYPE root><root/>"));
    }

    [Test]
    public void DitaDefaultAndFixedAttributes_MaterializedAndRecorded_ExplicitOverrides()
    {
        byte[] catalog = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <public publicId="-//OASIS//DTD DITA Topic//EN" uri="topic.dtd"/>
            </catalog>
            """u8.ToArray();
        byte[] dtd = """
            <!ATTLIST topic
              class CDATA "- topic/topic "
              domains CDATA "(topic hi-d)"
              status CDATA #FIXED "approved">
            <!ATTLIST p
              class CDATA "- topic/p ">
            """u8.ToArray();

        CatalogJailedDtdResolver resolver = CatalogJailedDtdResolver.FromInMemoryCatalog(
            catalog,
            new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { ["topic.dtd"] = dtd });

        const string xml = """
            <!DOCTYPE topic PUBLIC "-//OASIS//DTD DITA Topic//EN" "http://oasis.invalid/topic.dtd">
            <topic id="t1" domains="(custom)">
              <p>First</p>
              <p class="override">Second</p>
            </topic>
            """;

        var options = new DtdInfosetOptions { ExternalDtdResolver = resolver };

        // CoreXmlReader.IsDefault verification.
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml)))
        using (CoreXmlReader reader = DtdInfosetReader.CreateReader(ms, options))
        {
            while (reader.Read() && reader.NodeType != CoreXmlNodeType.Element)
            {
            }

            reader.MoveToAttribute("class").ShouldBeTrue();
            reader.IsDefault.ShouldBeTrue();
            reader.MoveToAttribute("domains").ShouldBeTrue();
            reader.IsDefault.ShouldBeFalse();
            reader.MoveToAttribute("status").ShouldBeTrue();
            reader.IsDefault.ShouldBeTrue();
            ms.CanRead.ShouldBeTrue();
        }

        // Materialized DtdInfosetDocument verification.
        using DtdInfosetDocument infoset = DtdInfosetReader.Parse(xml, options);
        XmlElementView root = infoset.Document.RootElement;
        root.GetAttribute("class").ShouldBe("- topic/topic ");
        root.GetAttribute("domains").ShouldBe("(custom)");
        root.GetAttribute("status").ShouldBe("approved");
        infoset.DefaultedAttributes.Count.ShouldBe(3);
        infoset.DefaultedAttributes[0].ElementPath.ShouldBe("/topic[1]");
        infoset.DefaultedAttributes[0].AttributeLocalName.ShouldBe("class");
        infoset.DefaultedAttributes[1].ElementPath.ShouldBe("/topic[1]");
        infoset.DefaultedAttributes[1].AttributeLocalName.ShouldBe("status");
        infoset.DefaultedAttributes[2].ElementPath.ShouldBe("/topic[1]/p[1]");
        Encoding.UTF8.GetString(infoset.Utf8Bytes.Span).ShouldNotContain("<!DOCTYPE",Shouldly.Case.Sensitive);

        // IncludeDefaultAttributes = false omits defaults from both DOM and DefaultedAttributes.
        using DtdInfosetDocument noDefaults = DtdInfosetReader.Parse(
            xml,
            new DtdInfosetOptions { ExternalDtdResolver = resolver, IncludeDefaultAttributes = false });
        noDefaults.DefaultedAttributes.ShouldBeEmpty();
        noDefaults.Document.RootElement.GetAttribute("class").ShouldBeNull();
        noDefaults.Document.RootElement.GetAttribute("domains").ShouldBe("(custom)");
    }

    [Test]
    public void UnparsedEntitiesAndNotations_ExtractedWithoutLoadingGraphics()
    {
        var requested = new List<XmlExternalResourceRequest>();
        var trackingResolver = new TrackingResolver(
            requested,
            CatalogJailedDtdResolver.FromInMemoryCatalog(
                "<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"><system systemId=\"urn:ata:2200\" uri=\"ata.dtd\"/></catalog>"u8,
                new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
                {
                    ["ata.dtd"] = """
                        <!NOTATION cgm PUBLIC "-//USA-DOD//NOTATION Computer Graphics Metafile//EN">
                        <!NOTATION tif SYSTEM "urn:notation:tiff">
                        <!ENTITY fig_wing SYSTEM "graphics/wing.cgm" NDATA cgm>
                        <!ENTITY fig_gear PUBLIC "-//ATA//GRAPHIC GEAR//EN" "graphics/gear.tif" NDATA tif>
                        """u8.ToArray(),
                }));

        const string xml = """
            <!DOCTYPE amm SYSTEM "urn:ata:2200">
            <amm>
              <graphic boardno="fig_wing"/>
              <graphic boardno="fig_gear"/>
            </amm>
            """;

        using DtdInfosetDocument infoset = DtdInfosetReader.Parse(
            xml,
            new DtdInfosetOptions { ExternalDtdResolver = trackingResolver });

        infoset.UnparsedEntities.Count.ShouldBe(2);
        infoset.Notations.Count.ShouldBe(2);
        infoset.TryGetUnparsedEntity("fig_wing", out XmlDtdUnparsedEntity? wing).ShouldBeTrue();
        wing.NotationName.ShouldBe("cgm");
        wing.SystemId.ShouldBe("graphics/wing.cgm");
        infoset.TryGetNotation("tif", out XmlDtdNotation? tif).ShouldBeTrue();
        tif.SystemId.ShouldBe("urn:notation:tiff");

        // Exactly one external request (the DTD subset); unparsed binary graphics are never requested.
        XmlExternalResourceRequest single = requested.ShouldHaveSingleItem();
        single.Kind.ShouldBe(XmlExternalResourceKind.ExternalDtdSubset);
        requested.Any(r => r.SystemId.Contains("graphics/", StringComparison.Ordinal)).ShouldBeFalse();
    }

    [Test]
    public void SecurityLimits_BlockBillionLaughsExternalNullInternalSubsetOutputAndDefaultCaps()
    {
        // General entity billion-laughs bounded by MaxCharactersFromEntities.
        const string billionLaughs = """
            <!DOCTYPE lolz [
              <!ENTITY lol "lol">
              <!ENTITY lol2 "&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;">
              <!ENTITY lol3 "&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;">
              <!ENTITY lol4 "&lol3;&lol3;&lol3;&lol3;&lol3;&lol3;&lol3;&lol3;&lol3;&lol3;">
              <!ENTITY lol5 "&lol4;&lol4;&lol4;&lol4;&lol4;&lol4;&lol4;&lol4;&lol4;&lol4;">
            ]>
            <lolz>&lol5;</lolz>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            DtdInfosetReader.Parse(billionLaughs, new DtdInfosetOptions { MaxCharactersFromEntities = 1024 }));

        // Parameter entity recursive bomb bounded by MaxCharactersFromEntities / MaxExternalEntityDepth.
        const string peBomb = """
            <!DOCTYPE root [
              <!ENTITY % p1 "<!ENTITY a 'aaaaaaaaaa'>">
              <!ENTITY % p2 "%p1;%p1;%p1;">
              <!ENTITY % p3 "%p2;%p2;%p2;">
              %p3;
            ]>
            <root/>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            DtdInfosetReader.Parse(peBomb, new DtdInfosetOptions { MaxCharactersFromEntities = 200 }));

        // External parameter entity nesting bomb bounded by MaxExternalEntityDepth.
        CatalogJailedDtdResolver recursivePeResolver = CatalogJailedDtdResolver.FromInMemoryCatalog(
            "<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"><system systemId=\"urn:loop\" uri=\"loop.dtd\"/></catalog>"u8,
            new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
            {
                ["loop.dtd"] = "<!ENTITY % self SYSTEM \"urn:loop\">%self;"u8.ToArray(),
            });
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            DtdInfosetReader.Parse(
                "<!DOCTYPE root SYSTEM \"urn:loop\"><root/>",
                new DtdInfosetOptions
                {
                    ExternalDtdResolver = recursivePeResolver,
                    ExternalDtdLimits = new XmlExternalDtdLimits { MaxExternalEntityDepth = 4, MaxExternalResources = 16 },
                }));

        // ExternalDtdResolver = null rejects external DTD subsets.
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            DtdInfosetReader.Parse("<!DOCTYPE root SYSTEM \"external.dtd\"><root/>", new DtdInfosetOptions()));

        // AllowInternalSubset = false rejects internal subset on Parse, ParseAsync, and CreateReader.
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            DtdInfosetReader.Parse("<!DOCTYPE root [<!ENTITY x \"1\">]><root/>", new DtdInfosetOptions { AllowInternalSubset = false }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            DtdInfosetReader.Parse("<!DOCTYPE root []><root/>", new DtdInfosetOptions { AllowInternalSubset = false }));
        using (var msInternal = new MemoryStream("<!DOCTYPE root [<!ENTITY x \"1\">]><root/>"u8.ToArray()))
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                DtdInfosetReader.Parse(msInternal, new DtdInfosetOptions { AllowInternalSubset = false }));
        }
        using (var sr = new StringReader("<!DOCTYPE root [<!ENTITY x \"1\">]><root/>"))
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                DtdInfosetReader.CreateReader(sr, new DtdInfosetOptions { AllowInternalSubset = false }));
        }

        // AllowInternalSubset = false fails closed past prolog scan cap (even for empty internal subset) and for UTF-32.
        string paddedEmptySubset = "<!--" + new string('a', 300 * 1024) + "--><!DOCTYPE root []><root/>";
        var padStrEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            DtdInfosetReader.Parse(paddedEmptySubset, new DtdInfosetOptions { AllowInternalSubset = false }));
        padStrEx.FailureKind.ShouldBe(XmlProcessingFailureKind.DtdProhibited);

        byte[] paddedBytes = Encoding.UTF8.GetBytes(paddedEmptySubset);
        var padByteEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            DtdInfosetReader.Parse(paddedBytes, new DtdInfosetOptions { AllowInternalSubset = false }));
        padByteEx.FailureKind.ShouldBe(XmlProcessingFailureKind.DtdProhibited);

        using (var paddedStream = new MemoryStream(paddedBytes))
        {
            var padStreamEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                DtdInfosetReader.Parse(paddedStream, new DtdInfosetOptions { AllowInternalSubset = false }));
            padStreamEx.FailureKind.ShouldBe(XmlProcessingFailureKind.DtdProhibited);
        }

        byte[] utf32EmptySubset = [.. Encoding.UTF32.GetPreamble(), .. Encoding.UTF32.GetBytes("<?xml version=\"1.0\" encoding=\"utf-32\"?><!DOCTYPE root []><root/>")];
        var utf32Ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            DtdInfosetReader.Parse(utf32EmptySubset, new DtdInfosetOptions { AllowInternalSubset = false }));
        utf32Ex.FailureKind.ShouldBe(XmlProcessingFailureKind.DtdProhibited);

        // Multi-byte UTF-8 document within small MaxCharactersInDocument (100 chars, 278 UTF-8 bytes) succeeds with AllowInternalSubset = false.
        byte[] cjkXml = Encoding.UTF8.GetBytes("<!--" + new string('\u4E2D', 89) + "--><r/>");
        using (DtdInfosetDocument cjkDoc = DtdInfosetReader.Parse(
            cjkXml,
            new DtdInfosetOptions { AllowInternalSubset = false, MaxCharactersInDocument = 100 }))
        {
            cjkDoc.Document.RootElement.LocalName.ShouldBe("r");
        }

        // MaxOutputBytes enforced cleanly with DtdInfoset limit semantics (text and attribute value overflow).
        var outEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            DtdInfosetReader.Parse("<root>01234567890123456789</root>", new DtdInfosetOptions { MaxOutputBytes = 12 }));
        outEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);

        var attrOutEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            DtdInfosetReader.Parse("<r a=\"012345678901234567890123456789\"/>", new DtdInfosetOptions { MaxOutputBytes = 24 }));
        attrOutEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);

        // MaxRecordedDefaultAttributes enforced cleanly.
        const string manyDefaults = """
            <!DOCTYPE r [<!ATTLIST item a CDATA "1" b CDATA "2">]>
            <r><item/><item/></r>
            """;
        var capEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            DtdInfosetReader.Parse(manyDefaults, new DtdInfosetOptions { MaxRecordedDefaultAttributes = 3 }));
        capEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
    }

    [Test]
    public async Task SyncAndAsyncParse_MatchAndDisposeCleanly()
    {
        byte[] xml = """
            <!DOCTYPE topic [
              <!ATTLIST topic class CDATA "- topic/topic ">
              <!NOTATION svg SYSTEM "urn:svg">
              <!ENTITY img1 SYSTEM "img/one.svg" NDATA svg>
            ]>
            <topic><p>Hello &amp; world</p></topic>
            """u8.ToArray();

        var options = new DtdInfosetOptions();
        using DtdInfosetDocument syncDoc = DtdInfosetReader.Parse(xml, options);
        using var ms = new MemoryStream(xml);
        using DtdInfosetDocument asyncDoc = await DtdInfosetReader.ParseAsync(ms, options);

        ms.CanRead.ShouldBeTrue();
        syncDoc.Utf8Bytes.Span.SequenceEqual(asyncDoc.Utf8Bytes.Span).ShouldBeTrue();
        asyncDoc.DefaultedAttributes.ShouldBe(syncDoc.DefaultedAttributes);
        NUnit.Framework.Assert.That(asyncDoc.UnparsedEntities.Keys, Is.EqualTo(syncDoc.UnparsedEntities.Keys).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        NUnit.Framework.Assert.That(asyncDoc.Notations.Keys, Is.EqualTo(syncDoc.Notations.Keys).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));

        using var msInternalAsync = new MemoryStream("<!DOCTYPE root [<!ENTITY x \"1\">]><root/>"u8.ToArray());
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
            await DtdInfosetReader.ParseAsync(msInternalAsync, new DtdInfosetOptions { AllowInternalSubset = false }));

        syncDoc.Dispose();
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = syncDoc.Document);
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = syncDoc.Utf8Bytes);
    }

    [Test]
    public async Task ParseAsync_CancelsInFlightStreamRead()
    {
        using var stream = new BlockingReadStream("<topic><p>"u8.ToArray());
        var options = new DtdInfosetOptions { AllowInternalSubset = true };
        using var cts = new CancellationTokenSource();

        ValueTask<DtdInfosetDocument> pending = DtdInfosetReader.ParseAsync(stream, options, cts.Token);
        await stream.EnteredBlockedRead.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await cts.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(async () => await pending.AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
    }

    private sealed class BlockingReadStream(byte[] initialBytes) : Stream
    {
        private int _offset;
        public TaskCompletionSource EnteredBlockedRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_offset < initialBytes.Length)
            {
                int copy = Math.Min(count, initialBytes.Length - _offset);
                initialBytes.AsSpan(_offset, copy).CopyTo(buffer.AsSpan(offset));
                _offset += copy;
                return copy;
            }

            throw new NotSupportedException("Unexpected synchronous Read after initialBytes priming.");
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_offset < initialBytes.Length)
            {
                int copy = Math.Min(buffer.Length, initialBytes.Length - _offset);
                initialBytes.AsSpan(_offset, copy).CopyTo(buffer.Span);
                _offset += copy;
                return ValueTask.FromResult(copy);
            }

            return ReadBlockedAsync(cancellationToken);
        }

        private async ValueTask<int> ReadBlockedAsync(CancellationToken cancellationToken)
        {
            var tcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            using CancellationTokenRegistration reg = cancellationToken.Register(static state =>
            {
                var (source, token) = ((TaskCompletionSource<int>, CancellationToken))state!;
                source.TrySetCanceled(token);
            }, (tcs, cancellationToken));
            EnteredBlockedRead.TrySetResult();
            return await tcs.Task.ConfigureAwait(false);
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class TrackingResolver(List<XmlExternalResourceRequest> log, IXmlExternalResourceResolver inner) : IXmlExternalResourceResolver
    {
        public XmlExternalResource? Resolve(XmlExternalResourceRequest request)
        {
            log.Add(request);
            return inner.Resolve(request);
        }
    }

    [Test]
    public void CreateReader_TextReader_PrologRewriter_ZeroesGrownAndPrefixCharBuffersOnDispose()
    {
        // Leading comment > 2048 chars forces PrologRewriter.Rewrite(TextReader) to grow its pooled char[] buffer.
        // Using an isolated CanaryCharArrayPool deterministically proves both grown and prefix buffers are zeroed
        // before Return(..., clearArray: false) with zero contention against process-global ArrayPool<char>.Shared.
        string longComment = new('S', 3000);
        string xml = $"<?xml version=\"1.0\"?><!--{longComment}--><root>secret-phi-dtd-text</root>";
        var pool = new CanaryCharArrayPool();
        using var capturing = new CapturingTextReader(xml);

        PrologRewriter.RewriteResult<TextReader> rewritten = PrologRewriter.Rewrite(
            capturing,
            allowInternalSubset: false,
            hasNamedEntities: false,
            wrapCustomExternalDoctype: false,
            maxCharactersInDocument: 100_000,
            charPool: pool);

        try
        {
            rewritten.OwnsInput.ShouldBeTrue();
            using CoreXmlReader reader = new XmlSerializerOptions { AllowDtd = false }.CreateReader(rewritten.Input);
            reader.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
            reader.LocalName.ShouldBe("root");
            reader.ReadElementContentAsString().ShouldBe("secret-phi-dtd-text");
        }
        finally
        {
            if (rewritten.OwnsInput)
                rewritten.Input.Dispose();
        }

        capturing.WasDisposed.ShouldBeFalse();
        capturing.CapturedBuffers.Count.ShouldBeGreaterThanOrEqualTo(2);
        pool.TotalRents.ShouldBeGreaterThanOrEqualTo(2);
        pool.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);
    }

    private sealed class CapturingTextReader(string data) : TextReader
    {
        private int _pos;

        public List<char[]> CapturedBuffers { get; } = [];
        public bool WasDisposed { get; private set; }

        public override int Read(char[] buffer, int index, int count)
        {
            if (!CapturedBuffers.Contains(buffer))
                CapturedBuffers.Add(buffer);
            int remaining = data.Length - _pos;
            if (remaining <= 0)
                return 0;
            int toCopy = Math.Min(remaining, Math.Min(count, 1024));
            data.AsSpan(_pos, toCopy).CopyTo(buffer.AsSpan(index, toCopy));
            _pos += toCopy;
            return toCopy;
        }

        protected override void Dispose(bool disposing)
        {
            WasDisposed = true;
            base.Dispose(disposing);
        }
    }
}

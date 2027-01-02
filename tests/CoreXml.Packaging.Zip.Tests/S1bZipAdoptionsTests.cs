using System.IO.Compression;
using System.Text;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Packaging.Zip.Tests;

public sealed class S1bZipAdoptionsTests
{
    [Test]
    public void PartReader_GetString_UnescapesViaUtf8XmlReader_IncludingLargeAndAstral()
    {
        string longPrefix = new('x', 300);
        string xml = $"<root a=\"hello &amp; &lt;world&gt; &#x1F600;\">{longPrefix}&amp;lt;&quot;&apos;&#65;&#x1F680;</root>";
        byte[] zipBytes = BuildSingleEntryZip("doc.xml", Encoding.UTF8.GetBytes(xml));

        using var ms = new MemoryStream(zipBytes);
        using var reader = XmlZipPackageReader.Open(ms);
        using var partReader = reader.OpenXmlReader("doc.xml");

        string? attrValue = null;
        string? textValue = null;
        while (partReader.Read())
        {
            if (partReader.TokenType == XmlTokenType.Attribute && partReader.LocalNameEquals("a"u8))
                attrValue = partReader.GetString();
            else if (partReader.TokenType == XmlTokenType.Text)
                textValue = partReader.GetString();
        }

        attrValue.ShouldBe("hello & <world> \U0001F600");
        textValue.ShouldBe($"{longPrefix}&lt;\"'A\U0001F680");
    }

    [Test]
    public void PartReader_GetString_InvalidEntity_ThrowsXmlZipPackageException()
    {
        byte[] zipBytes = BuildSingleEntryZip("bad.xml", "<root>&unknown;</root>"u8.ToArray());

        using var ms = new MemoryStream(zipBytes);
        using var reader = XmlZipPackageReader.Open(ms);
        using var partReader = reader.OpenXmlReader("bad.xml");

        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() =>
        {
            while (partReader.Read())
            {
                if (partReader.TokenType == XmlTokenType.Text)
                    _ = partReader.GetString();
            }
        });
        ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidXml);
    }

    [Test]
    public void PackageReader_NonSeekableStream_UsesPooledBufferAndEnforcesMaxTotalBytes()
    {
        byte[] payload = new byte[20_000];
        new Random(42).NextBytes(payload);
        byte[] zipBytes = BuildSingleEntryZip("data.bin", payload, CompressionLevel.NoCompression);

        // Exact limit succeeds.
        using (var nonSeek = new NonSeekableReadStream(new MemoryStream(zipBytes)))
        using (var reader = XmlZipPackageReader.Open(nonSeek, new XmlZipPackageLimits { MaxTotalBytes = zipBytes.Length }))
        {
            reader.ReadEntryBytes("data.bin").ShouldBe(payload);
        }

        // One byte over limit fails closed.
        using (var nonSeek = new NonSeekableReadStream(new MemoryStream(zipBytes)))
        {
            var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() =>
                XmlZipPackageReader.Open(nonSeek, new XmlZipPackageLimits { MaxTotalBytes = zipBytes.Length - 1 }));
            ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.MaxTotalBytesExceeded);
        }

        // Corrupt non-seekable archive fails closed and disposes its pooled buffer cleanly.
        using (var corrupt = new NonSeekableReadStream(new MemoryStream("not-a-zip-archive-payload"u8.ToArray())))
        {
            var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => XmlZipPackageReader.Open(corrupt));
            ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidArchive);
        }
    }

    [Test]
    public void OpcPackageReader_ResolveInternalTarget_HandlesNormalizationDeepAndLongPaths()
    {
        var limits = XmlZipPackageLimits.Default.CloneValidated();
        OpcPackageReader.ResolveInternalTarget("xl/worksheets/sheet1.xml", "../sharedStrings.xml", "xl/worksheets/_rels/sheet1.xml.rels", limits).ShouldBe("xl/sharedStrings.xml");
        OpcPackageReader.ResolveInternalTarget("xl/worksheets/sheet1.xml", "./sheet2.xml#A1", "r.rels", limits).ShouldBe("xl/worksheets/sheet2.xml");
        OpcPackageReader.ResolveInternalTarget(null, "/a//b/./x/../c.xml", "_rels/.rels", limits).ShouldBe("a/b/c.xml");

        // Escaping root fails.
        ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() =>
            OpcPackageReader.ResolveInternalTarget("xl/sheet1.xml", "../../escape.xml", "r.rels", limits));

        // Deep path (>32 segments triggers segmentStarts growth).
        string deepTarget = string.Join('/', Enumerable.Range(0, 40).Select(i => $"d{i}")) + "/leaf.xml";
        OpcPackageReader.ResolveInternalTarget(null, deepTarget, "_rels/.rels", limits).ShouldBe(deepTarget);

        // Long path (>256 chars triggers ArrayPool<char> rent).
        string longTarget = string.Join('/', Enumerable.Range(0, 20).Select(i => $"segment_{i:D2}_abcdefgh")) + "/file.xml";
        (longTarget.Length > 256).ShouldBeTrue();
        OpcPackageReader.ResolveInternalTarget(null, longTarget, "_rels/.rels", limits).ShouldBe(longTarget);
    }

    [Test]
    public void PartWriter_ZeroAllocUtf8AndScalarOverloads_RoundTripCleanly()
    {
        using var ms = new MemoryStream();
        using (var writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            using (XmlZipXmlPartWriter xml = writer.OpenXmlWriter("part.xml"))
            {
                xml.XmlDeclaration();
                xml.StartElementUtf8("root"u8);
                xml.AttributeUtf8("a"u8, "val&1"u8);
                xml.AttributeUtf8("b", "val2"u8);

                xml.StartElementUtf8("i"u8); xml.TextValue(-42); xml.EndElement();
                xml.StartElementUtf8("l"u8); xml.TextValue(9_000_000_000L); xml.EndElement();
                xml.StartElementUtf8("bt"u8); xml.TextValue(true); xml.EndElement();
                xml.StartElementUtf8("bf"u8); xml.TextValue(false); xml.EndElement();
                xml.StartElementUtf8("d"u8); xml.TextValue(3.25); xml.EndElement();
                xml.StartElementUtf8("dn"u8); xml.TextValue(-0.0); xml.EndElement();
                xml.StartElementUtf8("di"u8); xml.TextValue(double.PositiveInfinity); xml.EndElement();
                xml.StartElementUtf8("m"u8); xml.TextValue(123.45m); xml.EndElement();
                xml.StartElementUtf8("t"u8); xml.TextUtf8("hello <world>"u8); xml.EndElement();

                xml.EndElement();
                xml.Complete();
                (xml.BytesWritten > 0).ShouldBeTrue();
            }
            writer.Finish();
        }

        ms.Position = 0;
        using var reader = XmlZipPackageReader.Open(ms);
        string text = Encoding.UTF8.GetString(reader.ReadEntryBytes("part.xml"));
        text.ShouldContain("a=\"val&amp;1\"",Shouldly.Case.Sensitive);
        text.ShouldContain("b=\"val2\"",Shouldly.Case.Sensitive);
        text.ShouldContain("<i>-42</i>",Shouldly.Case.Sensitive);
        text.ShouldContain("<l>9000000000</l>",Shouldly.Case.Sensitive);
        text.ShouldContain("<bt>true</bt>",Shouldly.Case.Sensitive);
        text.ShouldContain("<bf>false</bf>",Shouldly.Case.Sensitive);
        text.ShouldContain("<d>3.25</d>",Shouldly.Case.Sensitive);
        text.ShouldContain("<dn>-0</dn>",Shouldly.Case.Sensitive);
        text.ShouldContain("<di>INF</di>",Shouldly.Case.Sensitive);
        text.ShouldContain("<m>123.45</m>",Shouldly.Case.Sensitive);
        text.ShouldContain("<t>hello &lt;world&gt;</t>",Shouldly.Case.Sensitive);
    }

    [Test]
    public void PartWriter_AttributeUtf8_XmlEncodedText_HandlesValuesNamespacesAndErrors()
    {
        XmlEncodedText rootName = XmlEncodedText.EncodeName("root");
        XmlEncodedText xmlnsName = XmlEncodedText.EncodeName("xmlns");
        XmlEncodedText plainName = XmlEncodedText.EncodeName("plain");
        XmlEncodedText escapedName = XmlEncodedText.EncodeName("esc");
        XmlEncodedText emptyName = XmlEncodedText.EncodeName("empty");
        XmlEncodedText utf8Name = XmlEncodedText.EncodeName("unicode");

        // NamespaceMode = true (default): normal, escaping, empty, non-ASCII, xmlns declaration.
        using (var ms = new MemoryStream())
        {
            using (var writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
            {
                using (XmlZipXmlPartWriter xml = writer.OpenXmlWriter("ns-true.xml", new XmlWriterOptions { NamespaceMode = true }))
                {
                    xml.StartElement(rootName);
                    xml.AttributeUtf8(xmlnsName, "urn:example:ns"u8);
                    xml.AttributeUtf8(plainName, "abc"u8);
                    xml.AttributeUtf8(escapedName, "a&b<c>\"d'"u8);
                    xml.AttributeUtf8(emptyName, ReadOnlySpan<byte>.Empty);
                    xml.AttributeUtf8(utf8Name, "café \U0001F600"u8);
                    xml.EndElement();
                    xml.Complete();
                }
                writer.Finish();
            }

            ms.Position = 0;
            using var reader = XmlZipPackageReader.Open(ms);
            string text = Encoding.UTF8.GetString(reader.ReadEntryBytes("ns-true.xml"));
            text.ShouldContain("xmlns=\"urn:example:ns\"",Shouldly.Case.Sensitive);
            text.ShouldContain("plain=\"abc\"",Shouldly.Case.Sensitive);
            text.ShouldContain("esc=\"a&amp;b&lt;c&gt;&quot;d'\"",Shouldly.Case.Sensitive);
            text.ShouldContain("empty=\"\"",Shouldly.Case.Sensitive);
            text.ShouldContain("unicode=\"café \U0001F600\"",Shouldly.Case.Sensitive);
        }

        // NamespaceMode = false: normal, escaping, empty, non-ASCII; xmlns is rejected.
        using (var ms = new MemoryStream())
        {
            using (var writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
            {
                using (XmlZipXmlPartWriter xml = writer.OpenXmlWriter("ns-false.xml", new XmlWriterOptions { NamespaceMode = false }))
                {
                    xml.StartElement(rootName);
                    xml.AttributeUtf8(plainName, "xyz"u8);
                    xml.AttributeUtf8(escapedName, "x&y<z>\"w'"u8);
                    xml.AttributeUtf8(emptyName, ReadOnlySpan<byte>.Empty);
                    xml.AttributeUtf8(utf8Name, "naïve \U0001F680"u8);
                    xml.EndElement();
                    xml.Complete();
                }
                writer.Finish();
            }

            ms.Position = 0;
            using var reader = XmlZipPackageReader.Open(ms);
            string text = Encoding.UTF8.GetString(reader.ReadEntryBytes("ns-false.xml"));
            text.ShouldContain("plain=\"xyz\"",Shouldly.Case.Sensitive);
            text.ShouldContain("esc=\"x&amp;y&lt;z&gt;&quot;w'\"",Shouldly.Case.Sensitive);
            text.ShouldContain("empty=\"\"",Shouldly.Case.Sensitive);
            text.ShouldContain("unicode=\"naïve \U0001F680\"",Shouldly.Case.Sensitive);
        }

        using (var ms = new MemoryStream())
        using (var writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            XmlZipXmlPartWriter xml = writer.OpenXmlWriter("ns-false-xmlns.xml", new XmlWriterOptions { NamespaceMode = false });
            xml.StartElement(rootName);
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => xml.AttributeUtf8(xmlnsName, "urn:bad"u8));
            // Faulted underlying Utf8XmlWriter throws on explicit Complete(), while Dispose() aborts cleanly.
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(xml.Complete);
            xml.Dispose();
        }

        // Duplicate attribute rejection (ns=true and ns=false).
        foreach (bool nsMode in new[] { true, false })
        {
            using var ms = new MemoryStream();
            using var writer = XmlZipPackageWriter.Create(ms, leaveOpen: true);
            XmlZipXmlPartWriter xml = writer.OpenXmlWriter($"dup-{nsMode}.xml", new XmlWriterOptions { NamespaceMode = nsMode });
            xml.StartElement(rootName);
            xml.AttributeUtf8(plainName, "first"u8);
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => xml.AttributeUtf8(plainName, "second"u8));
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(xml.Complete);
            xml.Dispose();
        }

        // Default XmlEncodedText rejected.
        using (var ms = new MemoryStream())
        using (var writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            XmlZipXmlPartWriter xml = writer.OpenXmlWriter("default-name.xml");
            xml.StartElement(rootName);
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => xml.AttributeUtf8(default(XmlEncodedText), "val"u8));
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(xml.Complete);
            xml.Dispose();
        }

        // Disposed writer guard.
        using (var ms = new MemoryStream())
        using (var writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            XmlZipXmlPartWriter xml = writer.OpenXmlWriter("disposed.xml");
            xml.StartElement(rootName);
            xml.EndElement();
            xml.Dispose();
            ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => xml.AttributeUtf8(plainName, "val"u8));
        }
    }

    [Test]
    public void PartWriter_FinishStartAttributeUtf8_And_WriteScalarElement_RoundTripAndGuard()
    {
        XmlEncodedText rootName = XmlEncodedText.EncodeName("root");
        XmlEncodedText itemName = XmlEncodedText.EncodeName("item");
        XmlEncodedText idAttr = XmlEncodedText.EncodeName("id");
        XmlEncodedText escAttr = XmlEncodedText.EncodeName("esc");
        XmlEncodedText emptyAttr = XmlEncodedText.EncodeName("empty");
        XmlEncodedText uniAttr = XmlEncodedText.EncodeName("uni");
        var scalarElem = new XmlScalarElement("v");

        using (var ms = new MemoryStream())
        {
            using (var writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
            {
                using (XmlZipXmlPartWriter xml = writer.OpenXmlWriter("fused.xml"))
                {
                    xml.XmlDeclaration();
                    xml.StartElement(rootName);

                    xml.StartElement(itemName);
                    xml.FinishStartAttributeUtf8(idAttr, "42"u8);
                    xml.WriteScalarElement(scalarElem, "123.45"u8);
                    xml.EndElement();

                    xml.StartElement(itemName);
                    xml.FinishStartAttributeUtf8(escAttr, "a&b<c>\"d'"u8);
                    xml.WriteScalarElement(scalarElem, "x<y&z>w"u8);
                    xml.EndElement();

                    xml.StartElement(itemName);
                    xml.FinishStartAttributeUtf8(emptyAttr, ReadOnlySpan<byte>.Empty);
                    xml.WriteScalarElement(scalarElem, ReadOnlySpan<byte>.Empty);
                    xml.EndElement();

                    xml.StartElement(itemName);
                    xml.FinishStartAttributeUtf8(uniAttr, "café \U0001F600"u8);
                    xml.WriteScalarElement(scalarElem, "naïve \U0001F680"u8);
                    xml.EndElement();

                    xml.EndElement();
                    xml.Complete();
                }
                writer.Finish();
            }

            ms.Position = 0;
            using var reader = XmlZipPackageReader.Open(ms);
            string xmlText = Encoding.UTF8.GetString(reader.ReadEntryBytes("fused.xml"));
            xmlText.ShouldContain("<item id=\"42\"><v>123.45</v></item>",Shouldly.Case.Sensitive);
            xmlText.ShouldContain("<item esc=\"a&amp;b&lt;c&gt;&quot;d'\"><v>x&lt;y&amp;z&gt;w</v></item>",Shouldly.Case.Sensitive);
            xmlText.ShouldContain("<item empty=\"\"><v></v></item>",Shouldly.Case.Sensitive);
            xmlText.ShouldContain("<item uni=\"café \U0001F600\"><v>naïve \U0001F680</v></item>",Shouldly.Case.Sensitive);

            // Round-trip read back via XmlZipXmlPartReader confirms well-formedness and decoded values.
            using var partReader = reader.OpenXmlReader("fused.xml");
            var attrs = new List<string>();
            var values = new List<string>();
            while (partReader.Read())
            {
                if (partReader.TokenType == XmlTokenType.Attribute)
                    attrs.Add(partReader.GetString());
                else if (partReader.TokenType == XmlTokenType.Text)
                    values.Add(partReader.GetString());
            }
            attrs.ShouldBe(["42", "a&b<c>\"d'", "", "café \U0001F600"]);
            values.ShouldBe(["123.45", "x<y&z>w", "naïve \U0001F680"]);
        }

        // Null element guard.
        using (var ms = new MemoryStream())
        using (var writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            using XmlZipXmlPartWriter xml = writer.OpenXmlWriter("null-scalar.xml");
            xml.StartElement(rootName);
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => xml.WriteScalarElement(null!, "v"u8));
            xml.EndElement();
            xml.Complete();
        }

        // Disposed writer guards.
        using (var ms = new MemoryStream())
        using (var writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            XmlZipXmlPartWriter xml = writer.OpenXmlWriter("disposed-fused.xml");
            xml.StartElement(rootName);
            xml.EndElement();
            xml.Dispose();
            ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => xml.FinishStartAttributeUtf8(idAttr, "1"u8));
            ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => xml.WriteScalarElement(scalarElem, "1"u8));
        }
    }

    [Test]
    public void BufferedEntryWriteStream_LargeDirectPassThrough_And_MixedWrites_PreserveBytesAndCrc32()
    {
        var rng = new Random(12345);
        byte[] large64k = new byte[65536];
        byte[] large96k = new byte[98304];
        byte[] small1 = new byte[123];
        byte[] small2 = new byte[4096];
        byte[] trailing = new byte[77];
        rng.NextBytes(large64k);
        rng.NextBytes(large96k);
        rng.NextBytes(small1);
        rng.NextBytes(small2);
        rng.NextBytes(trailing);

        var expectedStream = new MemoryStream();
        expectedStream.Write(large64k);
        expectedStream.Write(large96k);
        expectedStream.Write(small1);
        expectedStream.Write(large64k);
        expectedStream.Write(small2);
        expectedStream.Write(large96k);
        expectedStream.Write(trailing);
        byte[] expected = expectedStream.ToArray();
        uint expectedCrc = CoreXml.Internal.XmlCrc32.Update(0, expected);

        using var dest = new MemoryStream();
        using var counting = new CountingWriteStream(dest, leaveOpen: true);
        long reportedLen = -1;
        uint reportedCrc = 0;
        using (var stream = new BufferedEntryWriteStream(
            counting,
            useDeflate: false,
            CompressionLevel.NoCompression,
            onClose: (len, crc) =>
            {
                reportedLen = len;
                reportedCrc = crc;
            },
            onAbort: () => { }))
        {
            // Direct pass-through when _buffered == 0 and length >= 64 KiB.
            stream.Write(large64k);
            dest.Length.ShouldBe(large64k.Length);
            stream.Write(large96k);
            dest.Length.ShouldBe(large64k.Length + large96k.Length);

            // Mixed small + large writes (partial buffer flush then large write).
            stream.Write(small1);
            stream.Write(large64k);
            stream.Write(small2);
            stream.Write(large96k);
            stream.Write(trailing);
        }

        reportedLen.ShouldBe(expected.LongLength);
        reportedCrc.ShouldBe(expectedCrc);
        dest.ToArray().ShouldBe(expected);
    }

    [Test]
    public async Task PartWriter_SyncAsyncMixing_IsRejected_AndLazyUnderlyingWriterWorks()
    {
        using var ms1 = new MemoryStream();
        using (var writer = XmlZipPackageWriter.Create(ms1, leaveOpen: true))
        {
            using XmlZipXmlPartWriter xml = writer.OpenXmlWriter("sync.xml");
            xml.StartElementUtf8("root"u8);
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => _ = xml.UnderlyingWriter);
            await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(async () => await xml.EndElementAsync());
            xml.EndElement();
        }

        using var ms2 = new MemoryStream();
        using (var writer = XmlZipPackageWriter.Create(ms2, leaveOpen: true))
        {
            await using XmlZipXmlPartWriter xml = writer.OpenXmlWriter("async.xml");
            xml.UnderlyingWriter.ShouldNotBeNull();
            await xml.StartElementAsync("root");
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => xml.StartElement("child"));
            await xml.EndElementAsync();
            await xml.CompleteAsync();
        }
    }

    [Test]
    public async Task PartWriter_SyncAndAsyncDispose_CompleteWithoutSyncOverAsync()
    {
        // 1. Sync writes + sync Flush + explicit Complete + sync Dispose
        using var msSync = new MemoryStream();
        using (var pkg = XmlZipPackageWriter.Create(msSync, leaveOpen: true))
        {
            using (XmlZipXmlPartWriter xml = pkg.OpenXmlWriter("sync-dispose.xml"))
            {
                xml.StartElement("root");
                xml.Attribute("mode", "sync");
                xml.Flush();
                xml.Text("hello");
                xml.EndElement();
                xml.Complete();
            }

            // 2. Sync writes + explicit CompleteAsync + async DisposeAsync
            await using (XmlZipXmlPartWriter xml = pkg.OpenXmlWriter("sync-dispose-async.xml"))
            {
                xml.StartElement("root");
                xml.Attribute("mode", "sync-async-dispose");
                xml.EndElement();
                await xml.CompleteAsync();
            }

            // 3. Async writes + async FlushAsync + explicit CompleteAsync + async DisposeAsync
            await using (XmlZipXmlPartWriter xml = pkg.OpenXmlWriter("async-dispose-async.xml"))
            {
                await xml.StartElementAsync("root");
                await xml.AttributeAsync("mode", "async");
                await xml.FlushAsync();
                await xml.TextAsync("world");
                await xml.EndElementAsync();
                await xml.CompleteAsync();
            }

            pkg.Finish();
        }

        msSync.Position = 0;
        using (var reader = XmlZipPackageReader.Open(msSync, leaveOpen: true))
        {
            Encoding.UTF8.GetString(reader.ReadEntryBytes("sync-dispose.xml")).ShouldBe("<root mode=\"sync\">hello</root>");
            Encoding.UTF8.GetString(reader.ReadEntryBytes("sync-dispose-async.xml")).ShouldBe("<root mode=\"sync-async-dispose\"/>");
            Encoding.UTF8.GetString(reader.ReadEntryBytes("async-dispose-async.xml")).ShouldBe("<root mode=\"async\">world</root>");
        }

        // 4. Async writes + sync Flush() + sync Complete() + sync Dispose() on a stream that forbids FlushAsync
        // during synchronous calls — proving zero sync-over-async on Flush/Complete/Dispose.
        using var backing = new MemoryStream();
        using var noAsyncFlush = new RejectFlushAsyncStream(backing);
        using (var pkg = XmlZipPackageWriter.Create(noAsyncFlush, leaveOpen: true))
        {
            using (XmlZipXmlPartWriter xml = pkg.OpenXmlWriter("async-sync-complete-dispose.xml"))
            {
                await xml.StartElementAsync("doc");
                await xml.TextAsync("explicit-complete");
                await xml.EndElementAsync();
                noAsyncFlush.RejectFlushAsync = true;
                xml.Flush();
                xml.Complete();
                noAsyncFlush.RejectFlushAsync = false;
            }

            pkg.Finish();
        }

        backing.Position = 0;
        using (var reader = XmlZipPackageReader.Open(backing, leaveOpen: true))
        {
            Encoding.UTF8.GetString(reader.ReadEntryBytes("async-sync-complete-dispose.xml")).ShouldBe("<doc>explicit-complete</doc>");
        }

        // 5. Uncompleted sync Dispose() aborts without sync-over-async and without committing.
        using var abortedBacking = new MemoryStream();
        using var abortedNoAsyncFlush = new RejectFlushAsyncStream(abortedBacking);
        using (var pkg = XmlZipPackageWriter.Create(abortedNoAsyncFlush, leaveOpen: true))
        {
            using (XmlZipXmlPartWriter xml = pkg.OpenXmlWriter("aborted.xml"))
            {
                await xml.StartElementAsync("doc");
                await xml.TextAsync("uncommitted");
                await xml.EndElementAsync();
                abortedNoAsyncFlush.RejectFlushAsync = true;
            }
            abortedNoAsyncFlush.RejectFlushAsync = false;
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => pkg.Finish());
        }
    }

    [Test]
    public async Task PartWriter_UnclosedAsyncElement_CompleteThrows_AndUncompletedDisposeAbortsCleanly()
    {
        // Sync Complete throws on unclosed element; Dispose aborts cleanly without masking and faults package.
        using (var ms = new MemoryStream())
        using (var pkg = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            XmlZipXmlPartWriter syncDisposed = pkg.OpenXmlWriter("unclosed-sync.xml");
            await syncDisposed.StartElementAsync("unclosed");
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => syncDisposed.Complete());
            syncDisposed.Dispose();
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => pkg.Finish());
        }

        // Async CompleteAsync throws on unclosed element; DisposeAsync aborts cleanly without masking and faults package.
        using (var ms = new MemoryStream())
        using (var pkg = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            XmlZipXmlPartWriter asyncDisposed = pkg.OpenXmlWriter("unclosed-async.xml");
            await asyncDisposed.StartElementAsync("unclosed");
            await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(async () => await asyncDisposed.CompleteAsync());
            await asyncDisposed.DisposeAsync();
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => pkg.Finish());
        }
    }

    private sealed class RejectFlushAsyncStream(Stream inner) : Stream
    {
        public bool RejectFlushAsync { get; set; }
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) =>
            RejectFlushAsync
                ? throw new InvalidOperationException("Sync-over-async detected: FlushAsync was called during a synchronous operation.")
                : inner.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => inner.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => inner.Write(buffer);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            inner.WriteAsync(buffer, cancellationToken);
    }

    private static byte[] BuildSingleEntryZip(string name, byte[] content, CompressionLevel level = CompressionLevel.Fastest)
    {
        using var ms = new MemoryStream();
        using (var writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.AddEntry(name, content, level);
            writer.Finish();
        }
        return ms.ToArray();
    }

    private sealed class NonSeekableReadStream(Stream inner) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override int Read(Span<byte> buffer) => inner.Read(buffer);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing)
                inner.Dispose();
            base.Dispose(disposing);
        }
    }
}

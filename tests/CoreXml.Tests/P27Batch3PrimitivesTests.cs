using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class P27Batch3PrimitivesTests
{
    private sealed class ChunkSegment : ReadOnlySequenceSegment<byte>
    {
        public ChunkSegment(ReadOnlyMemory<byte> memory) => Memory = memory;

        public ChunkSegment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new ChunkSegment(memory) { RunningIndex = RunningIndex + Memory.Length };
            Next = next;
            return next;
        }
    }

    [Test]
    public void XmlPooledBufferWriter_GrowthResetScratchZeroingAndDispose()
    {
        var writer = new XmlPooledBufferWriter(initialCapacity: 256, zeroBuffersOnDispose: true);
        writer.ZeroBuffersOnDispose.ShouldBeTrue();
        writer.WrittenCount.ShouldBe(0);
        writer.ToArray().ShouldBeEmpty();

        Span<byte> first = writer.GetSpan(128);
        "hello"u8.CopyTo(first);
        first.Slice(5, 16).Fill(0xAA); // scratch beyond WrittenCount
        writer.RecordScratchExtent(16 + 5);
        writer.Advance(5);
        writer.WrittenCount.ShouldBe(5);
        writer.WrittenSpan.ToArray().ShouldBe("hello"u8.ToArray());
        ReadOnlyMemory<byte> snapshot = writer.WrittenMemory;
        snapshot.ToArray().ShouldBe("hello"u8.ToArray());

        byte[] backingArray = writer.GetBackingArrayForTests();
        backingArray[0].ShouldBe((byte)'h');
        backingArray[10].ShouldBe((byte)0xAA);

        // Reset zeroes both written and scratch extents in-place without mutating the owned WrittenMemory snapshot
        writer.Reset();
        writer.WrittenCount.ShouldBe(0);
        writer.WrittenSpan.IsEmpty.ShouldBeTrue();
        for (int i = 0; i < 21; i++)
            backingArray[i].ShouldBe((byte)0);
        snapshot.ToArray().ShouldBe("hello"u8.ToArray());

        // Force growth beyond initial rented buffer
        Span<byte> big = writer.GetSpan(8192);
        big[..4096].Fill((byte)'x');
        writer.Advance(4096);
        writer.WrittenCount.ShouldBe(4096);

        writer.Reset();
        Span<byte> again = writer.GetSpan(16);
        "ok"u8.CopyTo(again);
        writer.Advance(2);
        writer.ToArray().ShouldBe("ok"u8.ToArray());

        writer.Dispose();
        writer.Dispose(); // idempotent
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => writer.GetSpan(1));
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => writer.Advance(0));
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => writer.Reset());
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = writer.WrittenCount);
    }

    [Test]
    public void XmlEncoding_TranscodeUtf16ToUtf8_RewritesDeclAndStraddles512CharChunkBoundary()
    {
        const string astral = "\U0001F600"; // surrogate pair (2 UTF-16 chars, 4 UTF-8 bytes)

        // Case 1: No rewritten declaration (reuseFirstChunk == true), surrogate pair straddles char 511/512
        string noDecl = "<r>" + new string('a', 511 - 3) + astral + new string('b', 300) + "</r>";
        byte[] noDeclLe = Encoding.Unicode.GetBytes(noDecl);
        using (var dst = new XmlPooledBufferWriter(256, zeroBuffersOnDispose: true))
        {
            int written = XmlEncoding.TranscodeUtf16ToUtf8(
                noDeclLe,
                XmlDetectedEncoding.Utf16LittleEndian,
                dst,
                maxDecodedChars: 4096,
                maxUtf8Bytes: 4096,
                out string? original);
            original.ShouldBeNull();
            dst.WrittenCount.ShouldBe(written);
            Encoding.UTF8.GetString(dst.WrittenSpan).ShouldBe(noDecl);
        }

        // Case 2: Rewritten declaration (reuseFirstChunk == false), surrogate pair straddles (declEnd + 2) + 511/512
        const string decl = "<?xml version=\"1.0\" encoding=\"utf-16le\"?>"; // 41 chars
        string withDecl = decl + "<r>" + new string('a', 511 - 3) + astral + new string('b', 300) + "</r>";
        byte[] utf16LeBom = new UnicodeEncoding(bigEndian: false, byteOrderMark: true).GetPreamble()
            .Concat(Encoding.Unicode.GetBytes(withDecl))
            .ToArray();
        byte[] utf16BeBom = new UnicodeEncoding(bigEndian: true, byteOrderMark: true).GetPreamble()
            .Concat(Encoding.BigEndianUnicode.GetBytes(withDecl))
            .ToArray();

        string expected = withDecl.Replace("encoding=\"utf-16le\"", "encoding=\"utf-8\"", StringComparison.Ordinal);

        using (var dst = new XmlPooledBufferWriter(256, zeroBuffersOnDispose: true))
        {
            int written = XmlEncoding.TranscodeUtf16ToUtf8(
                utf16LeBom,
                XmlDetectedEncoding.Utf16LittleEndianWithBom,
                dst,
                maxDecodedChars: 4096,
                maxUtf8Bytes: 4096,
                out string? original);
            original.ShouldBe("utf-16le");
            dst.WrittenCount.ShouldBe(written);
            Encoding.UTF8.GetString(dst.WrittenSpan).ShouldBe(expected);
        }

        using (var dstBe = new XmlPooledBufferWriter(256, zeroBuffersOnDispose: true))
        {
            int written = XmlEncoding.TranscodeUtf16ToUtf8(
                utf16BeBom,
                XmlDetectedEncoding.Utf16BigEndianWithBom,
                dstBe,
                maxDecodedChars: 4096,
                maxUtf8Bytes: 4096,
                out string? original);
            original.ShouldBe("utf-16le");
            dstBe.WrittenCount.ShouldBe(written);
            Encoding.UTF8.GetString(dstBe.WrittenSpan).ShouldBe(expected);
        }

        // Case 3: Lone high surrogate at exact chunk boundary (index 511) followed by ASCII 'x' at 512 -> DecoderFallbackException
        byte[] loneHighAt511 = new byte[(513) * 2];
        for (int i = 0; i < 511; i++) loneHighAt511[i * 2] = (byte)'a';
        loneHighAt511[511 * 2] = 0x00;
        loneHighAt511[511 * 2 + 1] = 0xD8; // \uD800
        loneHighAt511[512 * 2] = (byte)'x';
        using (var dst = new XmlPooledBufferWriter(256))
        {
            ShouldlyTestExtensions.ShouldThrowExact<DecoderFallbackException>(() =>
                XmlEncoding.TranscodeUtf16ToUtf8(loneHighAt511, XmlDetectedEncoding.Utf16LittleEndian, dst, 4096, 4096, out _));
        }

        // Case 4: Trailing lone high surrogate at index 511/EOF -> DecoderFallbackException
        byte[] loneHighAtEof = loneHighAt511[..(512 * 2)];
        using (var dst = new XmlPooledBufferWriter(256))
        {
            ShouldlyTestExtensions.ShouldThrowExact<DecoderFallbackException>(() =>
                XmlEncoding.TranscodeUtf16ToUtf8(loneHighAtEof, XmlDetectedEncoding.Utf16LittleEndian, dst, 4096, 4096, out _));
        }
    }

    [Test]
    public void XmlEncoding_TranscodeUtf16ToUtf8_ExactBucketBudgetBoundaryDoesNotLoop()
    {
        // Regression test: when dest.Length == budget and budget < 4 (256-byte ArrayPool bucket with maxUtf8Bytes = 256),
        // a 2-, 3-, or 4-byte UTF-8 character at the boundary must throw MaxSizeExceeded rather than looping.
        string[] boundaryInputs =
        [
            new string('a', 255) + "\u00E9",     // budget=1, needs 2 UTF-8 bytes
            new string('a', 254) + "\u4E2D",     // budget=2, needs 3 UTF-8 bytes
            new string('a', 253) + "\U0001F600", // budget=3, needs 4 UTF-8 bytes
        ];

        foreach (string input in boundaryInputs)
        {
            byte[] utf16 = Encoding.Unicode.GetBytes(input);
            using var dst = new XmlPooledBufferWriter(initialCapacity: 256);
            var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                XmlEncoding.TranscodeUtf16ToUtf8(utf16, XmlDetectedEncoding.Utf16LittleEndian, dst, maxDecodedChars: 1024, maxUtf8Bytes: 256, out _));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
        }
    }

    [Test]
    public void XmlEncoding_TranscodeUtf16ToUtf8_DeclarationModesLongDeclBomAndLimits()
    {
        // Mismatched non-UTF-16 declaration is preserved when rewriteOnlyUtf16Declaration is true, rewritten when false
        string mismatch = "<?xml version=\"1.0\" encoding=\"iso-8859-1\"?><a/>";
        byte[] mismatchUtf16 = Encoding.Unicode.GetBytes(mismatch);
        using (var dst = new XmlPooledBufferWriter(256))
        {
            XmlEncoding.TranscodeUtf16ToUtf8(
                mismatchUtf16,
                XmlDetectedEncoding.Utf16LittleEndian,
                dst,
                maxDecodedChars: 1024,
                maxUtf8Bytes: 1024,
                out string? orig,
                rewriteOnlyUtf16Declaration: true);
            orig.ShouldBeNull();
            Encoding.UTF8.GetString(dst.WrittenSpan).ShouldBe(mismatch);
        }

        using (var dst = new XmlPooledBufferWriter(256))
        {
            XmlEncoding.TranscodeUtf16ToUtf8(
                mismatchUtf16,
                XmlDetectedEncoding.Utf16LittleEndian,
                dst,
                maxDecodedChars: 1024,
                maxUtf8Bytes: 1024,
                out string? orig,
                replacementDeclaredEncoding: "UTF-8",
                rewriteOnlyUtf16Declaration: false);
            orig.ShouldBe("iso-8859-1");
            Encoding.UTF8.GetString(dst.WrittenSpan).ShouldBe("<?xml version=\"1.0\" encoding=\"UTF-8\"?><a/>");
        }

        // Long whitespace-padded XML declaration (> 512 chars)
        string longDecl = "<?xml version=\"1.0\"" + new string(' ', 600) + "encoding=\"utf-16\"?><ok/>";
        using (var dst = new XmlPooledBufferWriter(256))
        {
            XmlEncoding.TranscodeUtf16ToUtf8(
                Encoding.Unicode.GetBytes(longDecl),
                XmlDetectedEncoding.Utf16LittleEndian,
                dst,
                maxDecodedChars: 2048,
                maxUtf8Bytes: 2048,
                out string? orig);
            orig.ShouldBe("utf-16");
            Encoding.UTF8.GetString(dst.WrittenSpan).ShouldContain("encoding=\"utf-8\"?><ok/>",Shouldly.Case.Sensitive);
        }

        // Invalid lone surrogate inside replaced encoding value when rewriteOnlyUtf16Declaration is false
        byte[] badDeclUtf16 = Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"ab\"?><a/>");
        // Overwrite 'b' with lone high surrogate 0xD800
        int bIdx = "<?xml version=\"1.0\" encoding=\"a".Length;
        badDeclUtf16[bIdx * 2] = 0x00;
        badDeclUtf16[bIdx * 2 + 1] = 0xD8;
        using (var dst = new XmlPooledBufferWriter(256))
        {
            ShouldlyTestExtensions.ShouldThrowExact<DecoderFallbackException>(() =>
                XmlEncoding.TranscodeUtf16ToUtf8(badDeclUtf16, XmlDetectedEncoding.Utf16LittleEndian, dst, 1024, 1024, out _, rewriteOnlyUtf16Declaration: false));
        }

        // BOM-only -> 0 bytes; incomplete BOM -> DecoderFallbackException
        using (var dst = new XmlPooledBufferWriter(256))
        {
            XmlEncoding.TranscodeUtf16ToUtf8([0xFF, 0xFE], XmlDetectedEncoding.Utf16LittleEndianWithBom, dst, 64, 64, out string? orig).ShouldBe(0);
            orig.ShouldBeNull();
            ShouldlyTestExtensions.ShouldThrowExact<DecoderFallbackException>(() =>
                XmlEncoding.TranscodeUtf16ToUtf8([0xFF], XmlDetectedEncoding.Utf16LittleEndianWithBom, dst, 64, 64, out _));
        }

        // Odd byte count -> DecoderFallbackException
        using (var dst = new XmlPooledBufferWriter(256))
        {
            ShouldlyTestExtensions.ShouldThrowExact<DecoderFallbackException>(() =>
                XmlEncoding.TranscodeUtf16ToUtf8([0x3C, 0x00, 0x61], XmlDetectedEncoding.Utf16LittleEndian, dst, 64, 64, out _));
        }

        // MaxDecodedChars exceeded -> XmlProcessingException(MaxSizeExceeded)
        using (var dst = new XmlPooledBufferWriter(256))
        {
            var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                XmlEncoding.TranscodeUtf16ToUtf8(mismatchUtf16, XmlDetectedEncoding.Utf16LittleEndian, dst, maxDecodedChars: 5, maxUtf8Bytes: 1024, out _));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
        }

        // MaxUtf8Bytes exceeded -> XmlProcessingException(MaxSizeExceeded)
        using (var dst = new XmlPooledBufferWriter(256))
        {
            var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                XmlEncoding.TranscodeUtf16ToUtf8(mismatchUtf16, XmlDetectedEncoding.Utf16LittleEndian, dst, maxDecodedChars: 1024, maxUtf8Bytes: 8, out _));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
        }
    }

    [Test]
    public void Utf8XmlNamespaceResolver_DeclareAttributeValue_MultiSegmentEscapedAndLookupOrEmpty()
    {
        string longSeg = new string('x', 300);
        // Split explicitly inside BOTH the escaped (>256B) xmlns:p value and the unescaped xmlns value
        // while keeping attribute names contiguous so PrefixSpan/LocalNameSpan are populated and HasValueSequence is true.
        var first = new ChunkSegment(Encoding.UTF8.GetBytes("<p:root xmlns:p=\"urn:"));
        ChunkSegment last = first
            .Append(Encoding.UTF8.GetBytes(longSeg[..150]))
            .Append(Encoding.UTF8.GetBytes(longSeg[150..] + "&am"))
            .Append(Encoding.UTF8.GetBytes("p;two\" xmlns=\"urn:def"))
            .Append(Encoding.UTF8.GetBytes("ault\" a=\"1\"/>"));
        var sequence = new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);

        var reader = new Utf8XmlReader(sequence, isFinalBlock: true);
        using var resolver = new Utf8XmlNamespaceResolver();

        reader.Read().ShouldBeTrue();
        reader.TokenType.ShouldBe(XmlTokenType.StartElement);
        resolver.PushScope();

        bool threwOnStartElement = false;
        try
        {
            _ = resolver.DeclareAttributeValue("p"u8, ref reader);
        }
        catch (InvalidOperationException)
        {
            threwOnStartElement = true;
        }
        threwOnStartElement.ShouldBeTrue();

        string expectedP = $"urn:{longSeg}&two";
        int declaredCount = 0;
        while (reader.Read() && reader.TokenType == XmlTokenType.Attribute)
        {
            if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(reader.PrefixSpan, reader.LocalNameSpan, out ReadOnlySpan<byte> declPrefix))
            {
                reader.HasValueSequence.ShouldBeTrue();
                declaredCount++;
                ReadOnlySpan<byte> stored = resolver.DeclareAttributeValue(declPrefix, ref reader);
                if (declPrefix.SequenceEqual("p"u8))
                    Encoding.UTF8.GetString(stored).ShouldBe(expectedP);
                else
                    Encoding.UTF8.GetString(stored).ShouldBe("urn:default");
            }
        }
        declaredCount.ShouldBe(2);

        Encoding.UTF8.GetString(resolver.LookupNamespaceOrEmpty("p"u8, isAttribute: false)).ShouldBe(expectedP);
        Encoding.UTF8.GetString(resolver.LookupNamespaceOrEmpty(ReadOnlySpan<byte>.Empty, isAttribute: false)).ShouldBe("urn:default");
        resolver.LookupNamespaceOrEmpty(ReadOnlySpan<byte>.Empty, isAttribute: true).IsEmpty.ShouldBeTrue();
        resolver.LookupNamespaceOrEmpty("missing"u8, isAttribute: false).IsEmpty.ShouldBeTrue();

        resolver.LookupNamespaceOrEmpty("p", isAttribute: false).ShouldBe(expectedP);
        resolver.LookupNamespaceOrEmpty(ReadOnlySpan<char>.Empty, isAttribute: false).ShouldBe("urn:default");
        resolver.LookupNamespaceOrEmpty(ReadOnlySpan<char>.Empty, isAttribute: true).ShouldBe(string.Empty);
        resolver.LookupNamespaceOrEmpty("missing", isAttribute: false).ShouldBe(string.Empty);

        resolver.Dispose();
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => resolver.LookupNamespaceOrEmpty("p", isAttribute: false));
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => resolver.LookupNamespaceOrEmpty(ReadOnlySpan<char>.Empty, isAttribute: true));
    }

    [Test]
    public async Task XmlWriterOptions_MaxNamespaceDeclarations_EnforcesIndependentBudgetsIncludingRawUtf8()
    {
        // Legacy shared mode (MaxNamespaceDeclarations == 0): 2 xmlns + 1 attr exceeds MaxAttributes = 2
        using (var sink = new XmlPooledBufferWriter())
        using (var writer = new Utf8XmlWriter(sink, new XmlWriterOptions
        {
            NamespaceMode = true,
            MaxAttributes = 2,
        }))
        {
            writer.StartElement("a:root");
            writer.Attribute("xmlns:a", "urn:a");
            writer.Attribute("xmlns:b", "urn:b");
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => writer.Attribute("id", "1"));
        }

        // Independent budgets: MaxAttributes = 2, MaxNamespaceDeclarations = 3 allows 3 xmlns + 2 regular attributes
        using (var sink = new XmlPooledBufferWriter())
        using (var writer = new Utf8XmlWriter(sink, new XmlWriterOptions
        {
            NamespaceMode = true,
            LexicalMode = true,
            MaxAttributes = 2,
            MaxNamespaceDeclarations = 3,
        }))
        {
            writer.StartElement("a:root");
            writer.Attribute("xmlns:a", "urn:a");
            writer.Attribute("xmlns:b", "urn:b");
            writer.Attribute("xmlns:c", "urn:c");
            writer.Attribute("x", "1");
            writer.Attribute("y", "2");

            // WriteRawUtf8 also respects independent MaxAttributes (2) and MaxNamespaceDeclarations (3)
            writer.WriteRawUtf8("<a:child xmlns:d=\"urn:d\" xmlns:e=\"urn:e\" xmlns:f=\"urn:f\" p=\"1\" q=\"2\"/>"u8);
            writer.EndElement();
            writer.Complete();
            string xml = Encoding.UTF8.GetString(sink.WrittenSpan);
            xml.ShouldContain("xmlns:c=\"urn:c\"",Shouldly.Case.Sensitive);
            xml.ShouldContain("xmlns:f=\"urn:f\"",Shouldly.Case.Sensitive);

            // WriteRawUtf8 rejects 4th namespace declaration on child element
            sink.Reset();
            writer.Reset(sink);
            writer.StartElement("a:root");
            writer.Attribute("xmlns:a", "urn:a");
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                writer.WriteRawUtf8("<a:child xmlns:d=\"urn:d\" xmlns:e=\"urn:e\" xmlns:f=\"urn:f\" xmlns:g=\"urn:g\"/>"u8));

            // Reset retains independent budgets and rejects 4th namespace declaration
            sink.Reset();
            writer.Reset(sink);
            writer.StartElement("a:root");
            writer.Attribute("xmlns:a", "urn:a");
            writer.Attribute("xmlns:b", "urn:b");
            writer.Attribute("xmlns:c", "urn:c");
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => writer.Attribute("xmlns:d", "urn:d"));

            // Reset also rejects 3rd regular attribute while namespace budget has room
            sink.Reset();
            writer.Reset(sink);
            writer.StartElement("a:root");
            writer.Attribute("xmlns:a", "urn:a");
            writer.Attribute("x", "1");
            writer.Attribute("y", "2");
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => writer.Attribute("z", "3"));
        }

        // Verify Utf8XmlStreamWriter propagates MaxNamespaceDeclarations too
        using (var ms = new MemoryStream())
        using (var streamWriter = new Utf8XmlStreamWriter(ms, new XmlWriterOptions
        {
            NamespaceMode = true,
            MaxAttributes = 1,
            MaxNamespaceDeclarations = 2,
        }))
        {
            await streamWriter.StartElementAsync("a:root");
            await streamWriter.AttributeAsync("xmlns:a", "urn:a");
            await streamWriter.AttributeAsync("xmlns:b", "urn:b");
            await streamWriter.AttributeAsync("id", "1");
            await streamWriter.EndElementAsync();
            await streamWriter.CompleteAsync();
            Encoding.UTF8.GetString(ms.ToArray()).ShouldContain("id=\"1\"",Shouldly.Case.Sensitive);
        }
    }
}

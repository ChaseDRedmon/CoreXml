using System.Buffers;
using System.Text;
using System.Text.Xml;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed partial class MemoryBackedStreamsTests
{
    [Theory]
    [InlineData(false, 4)]
    [InlineData(true, 4)]
    [InlineData(false, 250)]
    [InlineData(true, 250)]
    public async Task Net11_ReadOnlyMemoryStream_round_trips_sync_async_with_slices_and_preserves_borrowed_buffer(bool useSourceGen, int itemCount)
    {
        P7BOrder expected = CreateSampleOrder(itemCount);
        byte[] payload = Serializer.SerializeToUtf8Bytes(expected, P7BOrderContext.Default);

        // Embed payload inside a larger borrowed buffer with sentinel bytes before & after.
        byte[] backing = new byte[payload.Length + 32];
        Array.Fill(backing, (byte)0x5A);
        Buffer.BlockCopy(payload, 0, backing, 16, payload.Length);
        ReadOnlyMemory<byte> slice = backing.AsMemory(16, payload.Length);

        using var stream = new ReadOnlyMemoryStream(slice);

        // Sync
        P7BOrder? syncActual = useSourceGen
            ? Serializer.Deserialize<P7BOrder>(stream, P7BOrderContext.Default)
            : Serializer.Deserialize<P7BOrder>(stream);
        AssertOrderEqual(expected, syncActual);
        Assert.True(stream.CanRead);
        Assert.Equal(payload.Length, stream.Position);

        // Async (reuse same stream from Position = 0)
        stream.Position = 0;
        P7BOrder? asyncActual = useSourceGen
            ? await Serializer.DeserializeAsync<P7BOrder>(stream, P7BOrderContext.Default)
            : await Serializer.DeserializeAsync<P7BOrder>(stream);
        AssertOrderEqual(expected, asyncActual);
        Assert.True(stream.CanRead);
        Assert.Equal(payload.Length, stream.Position);

        // Mutate caller's backing buffer after deserialization to prove no retained references.
        Array.Fill(backing, (byte)'!');
        AssertOrderEqual(expected, syncActual);
        AssertOrderEqual(expected, asyncActual);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Net11_ReadOnlyMemoryStream_honors_nonzero_position_and_rejects_position_past_length(bool useSourceGen)
    {
        P7BOrder expected = CreateSampleOrder(3);
        byte[] payload = Serializer.SerializeToUtf8Bytes(expected, P7BOrderContext.Default);
        byte[] prefixed = new byte[12 + payload.Length];
        Array.Fill(prefixed, (byte)'#', 0, 12);
        Buffer.BlockCopy(payload, 0, prefixed, 12, payload.Length);

        using var stream = new ReadOnlyMemoryStream(prefixed);
        stream.Position = 12;

        P7BOrder? syncActual = useSourceGen
            ? Serializer.Deserialize<P7BOrder>(stream, P7BOrderContext.Default)
            : Serializer.Deserialize<P7BOrder>(stream);
        AssertOrderEqual(expected, syncActual);
        Assert.Equal(prefixed.Length, stream.Position);

        stream.Position = 12;
        P7BOrder? asyncActual = useSourceGen
            ? await Serializer.DeserializeAsync<P7BOrder>(stream, P7BOrderContext.Default)
            : await Serializer.DeserializeAsync<P7BOrder>(stream);
        AssertOrderEqual(expected, asyncActual);
        Assert.Equal(prefixed.Length, stream.Position);

        // Setting Position past Length is permitted by ReadOnlyMemoryStream; both sync & async must report EOF error.
        stream.Position = prefixed.Length + 10;
        Assert.Throws<XmlProcessingException>(() =>
            _ = useSourceGen
                ? Serializer.Deserialize<P7BOrder>(stream, P7BOrderContext.Default)
                : Serializer.Deserialize<P7BOrder>(stream));
        stream.Position = prefixed.Length + 10;
        await Assert.ThrowsAsync<XmlProcessingException>(async () =>
            _ = useSourceGen
                ? await Serializer.DeserializeAsync<P7BOrder>(stream, P7BOrderContext.Default)
                : await Serializer.DeserializeAsync<P7BOrder>(stream));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Net11_ReadOnlyMemoryStream_utf16_bom_and_bomless_xml_decl_work_sync_and_async(bool bigEndian)
    {
        P7BOrder expected = CreateSampleOrder(3);
        string body = Serializer.Serialize(expected, P7BOrderContext.Default);
        string explicitDecl = $"<?xml version=\"1.0\" encoding=\"{(bigEndian ? "utf-16be" : "utf-16le")}\"?>" + body;
        string genericDecl = "<?xml version=\"1.0\" encoding=\"utf-16\"?>" + body;
        var encNoBom = new UnicodeEncoding(bigEndian: bigEndian, byteOrderMark: false, throwOnInvalidBytes: true);
        byte[] bomless = encNoBom.GetBytes(explicitDecl);

        using var s1 = new ReadOnlyMemoryStream(bomless);
        AssertOrderEqual(expected, Serializer.Deserialize<P7BOrder>(s1, P7BOrderContext.Default));
        s1.Position = 0;
        AssertOrderEqual(expected, await Serializer.DeserializeAsync<P7BOrder>(s1, P7BOrderContext.Default));

        byte[] preamble = encNoBom.GetPreamble();
        Assert.Empty(preamble);
        var encBom = new UnicodeEncoding(bigEndian: bigEndian, byteOrderMark: true, throwOnInvalidBytes: true);
        byte[] bom = encBom.GetPreamble();
        byte[] genericBytes = encNoBom.GetBytes(genericDecl);
        byte[] withBom = new byte[bom.Length + genericBytes.Length];
        Buffer.BlockCopy(bom, 0, withBom, 0, bom.Length);
        Buffer.BlockCopy(genericBytes, 0, withBom, bom.Length, genericBytes.Length);

        using var s2 = new ReadOnlyMemoryStream(withBom);
        AssertOrderEqual(expected, Serializer.Deserialize<P7BOrder>(s2, P7BOrderContext.Default));
        s2.Position = 0;
        AssertOrderEqual(expected, await Serializer.DeserializeAsync<P7BOrder>(s2, P7BOrderContext.Default));
    }

    [Fact]
    public async Task Net11_ReadOnlyMemoryStream_supports_scalar_async_enumerable_and_reader_apis()
    {
        byte[] listBytes = Serializer.SerializeToUtf8Bytes(new List<int> { 10, 20, 30 });
        using var listStream = new ReadOnlyMemoryStream(listBytes);
        var items = new List<int>();
        await foreach (int v in Serializer.DeserializeAsyncEnumerable<int>(listStream))
        {
            items.Add(v);
        }

        Assert.Equal([10, 20, 30], items);

        byte[] dtdXml = Encoding.UTF8.GetBytes("<!DOCTYPE root [<!ELEMENT root (#PCDATA)>]><root>ok</root>");
        using var dtdStream = new ReadOnlyMemoryStream(dtdXml);
        var dtdOptions = new XmlSerializerOptions { AllowDtd = true };
        XmlDtdValidationResult dtdResult = dtdOptions.ValidateInternalDtd(dtdStream);
        Assert.Equal(XmlDtdValidity.Valid, dtdResult.Validity);

        using var readerStream = new ReadOnlyMemoryStream(listBytes);
        using CoreXmlReader reader = XmlSerializerOptions.Default.CreateReader(readerStream);
        Assert.True(reader.Read());
        Assert.Equal(CoreXmlNodeType.Element, reader.NodeType);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Net11_ReadOnlyMemoryStream_enforces_unsupported_write_cancellation_and_disposal(bool useSourceGen)
    {
        P7BOrder order = CreateSampleOrder(2);
        byte[] payload = Serializer.SerializeToUtf8Bytes(order, P7BOrderContext.Default);
        byte[] originalCopy = (byte[])payload.Clone();

        using var ro = new ReadOnlyMemoryStream(payload);
        Assert.Throws<NotSupportedException>(() =>
        {
            if (useSourceGen)
            {
                Serializer.Serialize(ro, order, P7BOrderContext.Default);
            }
            else
            {
                Serializer.Serialize(ro, order);
            }
        });
        await Assert.ThrowsAsync<NotSupportedException>(async () =>
        {
            if (useSourceGen)
            {
                await Serializer.SerializeAsync(ro, order, P7BOrderContext.Default);
            }
            else
            {
                await Serializer.SerializeAsync(ro, order);
            }
        });
        Assert.Equal(originalCopy, payload);

        // Pre-canceled token leaves Position untouched.
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            _ = useSourceGen
                ? await Serializer.DeserializeAsync<P7BOrder>(ro, P7BOrderContext.Default, cts.Token)
                : await Serializer.DeserializeAsync<P7BOrder>(ro, cancellationToken: cts.Token);
        });
        Assert.Equal(0, ro.Position);

        // Disposed stream throws ObjectDisposedException on sync & async read.
        ro.Dispose();
        Assert.Throws<ObjectDisposedException>(() =>
            _ = useSourceGen
                ? Serializer.Deserialize<P7BOrder>(ro, P7BOrderContext.Default)
                : Serializer.Deserialize<P7BOrder>(ro));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () =>
            _ = useSourceGen
                ? await Serializer.DeserializeAsync<P7BOrder>(ro, P7BOrderContext.Default)
                : await Serializer.DeserializeAsync<P7BOrder>(ro));
    }

    [Theory]
    [InlineData(false, 4)]
    [InlineData(true, 4)]
    [InlineData(false, 250)]
    [InlineData(true, 250)]
    public async Task Net11_WritableMemoryStream_round_trips_sync_async_with_slices_and_exact_capacity(bool useSourceGen, int itemCount)
    {
        P7BOrder expected = CreateSampleOrder(itemCount);
        byte[] expectedBytes = Serializer.SerializeToUtf8Bytes(expected, P7BOrderContext.Default);

        // Exact-fit slice inside a larger buffer with sentinel guard bytes.
        byte[] backing = new byte[expectedBytes.Length + 32];
        Array.Fill(backing, (byte)0xA5);

        // Sync serialize into exact-fit slice
        using (var wms = new WritableMemoryStream(backing.AsMemory(16, expectedBytes.Length)))
        {
            if (useSourceGen)
            {
                Serializer.Serialize(wms, expected, P7BOrderContext.Default);
            }
            else
            {
                Serializer.Serialize(wms, expected);
            }

            Assert.True(wms.CanWrite);
            Assert.Equal(expectedBytes.Length, wms.Position);
            wms.Position = 0;
            AssertOrderEqual(expected, useSourceGen
                ? Serializer.Deserialize<P7BOrder>(wms, P7BOrderContext.Default)
                : Serializer.Deserialize<P7BOrder>(wms));
        }

        // Guard bytes untouched
        for (int i = 0; i < 16; i++)
        {
            Assert.Equal((byte)0xA5, backing[i]);
            Assert.Equal((byte)0xA5, backing[backing.Length - 1 - i]);
        }

        // Async serialize into larger slice, then SetLength + seek back to 0 to round-trip
        byte[] larger = new byte[expectedBytes.Length + 128];
        using (var wms = new WritableMemoryStream(larger))
        {
            if (useSourceGen)
            {
                await Serializer.SerializeAsync(wms, expected, P7BOrderContext.Default);
            }
            else
            {
                await Serializer.SerializeAsync(wms, expected);
            }

            Assert.Equal(expectedBytes.Length, wms.Position);

            // Explicit XML 1.0 contract: WritableMemoryStream initializes Length == buffer.Length,
            // so reading back without SetLength(written) sees trailing NUL (0x00) bytes which XML 1.0 rejects.
            wms.Position = 0;
            await Assert.ThrowsAsync<XmlProcessingException>(async () =>
                _ = await Serializer.DeserializeAsync<P7BOrder>(wms, P7BOrderContext.Default));

            // Truncating to written byte count makes the buffer a clean XML document.
            wms.SetLength(expectedBytes.Length);
            wms.Position = 0;
            P7BOrder? roundTripped = useSourceGen
                ? await Serializer.DeserializeAsync<P7BOrder>(wms, P7BOrderContext.Default)
                : await Serializer.DeserializeAsync<P7BOrder>(wms);
            AssertOrderEqual(expected, roundTripped);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Net11_WritableMemoryStream_enforces_atomic_overflow_cancellation_and_disposal(bool useSourceGen)
    {
        P7BOrder order = CreateSampleOrder(4);
        byte[] expectedBytes = Serializer.SerializeToUtf8Bytes(order, P7BOrderContext.Default);
        byte[] tooSmall = new byte[expectedBytes.Length - 1];
        Array.Fill(tooSmall, (byte)0xCC);

        // Sync overflow: NotSupportedException without corrupting buffer or advancing Position.
        using (var wms = new WritableMemoryStream(tooSmall))
        {
            Assert.Throws<NotSupportedException>(() =>
            {
                if (useSourceGen)
                {
                    Serializer.Serialize(wms, order, P7BOrderContext.Default);
                }
                else
                {
                    Serializer.Serialize(wms, order);
                }
            });
            Assert.Equal(0, wms.Position);
            Assert.All(tooSmall, b => Assert.Equal((byte)0xCC, b));
        }

        // Async overflow: NotSupportedException without corrupting buffer or advancing Position.
        using (var wms = new WritableMemoryStream(tooSmall))
        {
            await Assert.ThrowsAsync<NotSupportedException>(async () =>
            {
                if (useSourceGen)
                {
                    await Serializer.SerializeAsync(wms, order, P7BOrderContext.Default);
                }
                else
                {
                    await Serializer.SerializeAsync(wms, order);
                }
            });
            Assert.Equal(0, wms.Position);
            Assert.All(tooSmall, b => Assert.Equal((byte)0xCC, b));
        }

        // Pre-canceled token leaves buffer untouched.
        byte[] enough = new byte[expectedBytes.Length + 32];
        Array.Fill(enough, (byte)0xDD);
        using (var wms = new WritableMemoryStream(enough))
        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                if (useSourceGen)
                {
                    await Serializer.SerializeAsync(wms, order, P7BOrderContext.Default, cts.Token);
                }
                else
                {
                    await Serializer.SerializeAsync(wms, order, cancellationToken: cts.Token);
                }
            });
            Assert.Equal(0, wms.Position);
            Assert.All(enough, b => Assert.Equal((byte)0xDD, b));
        }

        // Disposed WritableMemoryStream throws ObjectDisposedException on sync & async write and read.
        var disposed = new WritableMemoryStream(enough);
        disposed.Dispose();
        Assert.Throws<ObjectDisposedException>(() =>
        {
            if (useSourceGen)
            {
                Serializer.Serialize(disposed, order, P7BOrderContext.Default);
            }
            else
            {
                Serializer.Serialize(disposed, order);
            }
        });
        await Assert.ThrowsAsync<ObjectDisposedException>(async () =>
        {
            if (useSourceGen)
            {
                await Serializer.SerializeAsync(disposed, order, P7BOrderContext.Default);
            }
            else
            {
                await Serializer.SerializeAsync(disposed, order);
            }
        });
        Assert.Throws<ObjectDisposedException>(() => Serializer.Deserialize<P7BOrder>(disposed, P7BOrderContext.Default));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await Serializer.DeserializeAsync<P7BOrder>(disposed, P7BOrderContext.Default));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Net11_ReadOnlySequenceStream_handles_segmented_multibyte_sliced_and_large_inputs(bool useSourceGen)
    {
        P7BOrder expected = CreateSampleOrder(12);
        byte[] payload = Serializer.SerializeToUtf8Bytes(expected, P7BOrderContext.Default);
        ReadOnlySequence<byte> segmented = BuildSegmentedSequence(payload, [1, 2, 3, 1, 7], includeEmptySegments: true, slicePrefix: 5, sliceSuffix: 6);
        Assert.False(segmented.IsSingleSegment);

        // Sync
        using (var s = new ReadOnlySequenceStream(segmented))
        {
            Assert.False(s.CanSeek);
            P7BOrder? actual = useSourceGen
                ? Serializer.Deserialize<P7BOrder>(s, P7BOrderContext.Default)
                : Serializer.Deserialize<P7BOrder>(s);
            AssertOrderEqual(expected, actual);
            Assert.True(s.CanRead);
        }

        // Async
        using (var s = new ReadOnlySequenceStream(segmented))
        {
            P7BOrder? actual = useSourceGen
                ? await Serializer.DeserializeAsync<P7BOrder>(s, P7BOrderContext.Default)
                : await Serializer.DeserializeAsync<P7BOrder>(s);
            AssertOrderEqual(expected, actual);
            Assert.True(s.CanRead);
        }

        // Unsupported write, cancellation, and disposal
        using (var s = new ReadOnlySequenceStream(segmented))
        {
            Assert.Throws<NotSupportedException>(() => Serializer.Serialize(s, expected, P7BOrderContext.Default));
            await Assert.ThrowsAsync<NotSupportedException>(async () => await Serializer.SerializeAsync(s, expected, P7BOrderContext.Default));

            using var cts = new CancellationTokenSource();
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                await Serializer.DeserializeAsync<P7BOrder>(s, P7BOrderContext.Default, cts.Token));

            s.Dispose();
            Assert.Throws<ObjectDisposedException>(() => Serializer.Deserialize<P7BOrder>(s, P7BOrderContext.Default));
            await Assert.ThrowsAsync<ObjectDisposedException>(async () => await Serializer.DeserializeAsync<P7BOrder>(s, P7BOrderContext.Default));
        }

        // Large segmented sequence (>150 KiB across 3 KiB segments) streams cleanly without flattening.
        P7BOrder largeExpected = CreateSampleOrder(4000);
        byte[] largePayload = Serializer.SerializeToUtf8Bytes(largeExpected, P7BOrderContext.Default);
        ReadOnlySequence<byte> largeSeq = BuildSegmentedSequence(largePayload, [3000, 4096, 2048]);
        using (var largeStream = new ReadOnlySequenceStream(largeSeq))
        {
            P7BOrder? actual = useSourceGen
                ? await Serializer.DeserializeAsync<P7BOrder>(largeStream, P7BOrderContext.Default)
                : await Serializer.DeserializeAsync<P7BOrder>(largeStream);
            AssertOrderEqual(largeExpected, actual);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Net11_StringStream_utf8_ascii_and_memory_slice_work_sync_and_async(bool useSourceGen)
    {
        P7BOrder expected = CreateSampleOrder(5);
        string xml = Serializer.Serialize(expected, P7BOrderContext.Default);

        // UTF-8 from string (includes multibyte é/€/漢/🚀)
        using (var s = new StringStream(xml, Encoding.UTF8))
        {
            Assert.Equal(Encoding.UTF8, s.Encoding);
            Assert.False(s.CanSeek);
            AssertOrderEqual(expected, useSourceGen
                ? Serializer.Deserialize<P7BOrder>(s, P7BOrderContext.Default)
                : Serializer.Deserialize<P7BOrder>(s));
            Assert.True(s.CanRead);
        }

        using (var s = new StringStream(xml, Encoding.UTF8))
        {
            AssertOrderEqual(expected, useSourceGen
                ? await Serializer.DeserializeAsync<P7BOrder>(s, P7BOrderContext.Default)
                : await Serializer.DeserializeAsync<P7BOrder>(s));
        }

        // UTF-8 from ReadOnlyMemory<char> slice with surrounding noise
        string padded = "<<<NOISE>>>" + xml + "<<<END>>>";
        ReadOnlyMemory<char> slice = padded.AsMemory(11, xml.Length);
        using (var s = new StringStream(slice, Encoding.UTF8))
        {
            AssertOrderEqual(expected, useSourceGen
                ? await Serializer.DeserializeAsync<P7BOrder>(s, P7BOrderContext.Default)
                : await Serializer.DeserializeAsync<P7BOrder>(s));
        }

        // ASCII encoding for pure ASCII XML
        var asciiOrder = new P7BOrder { Id = 99, Customer = "Alice", Items = ["one", "two"] };
        string asciiXml = Serializer.Serialize(asciiOrder, P7BOrderContext.Default);
        using (var s = new StringStream(asciiXml, Encoding.ASCII))
        {
            AssertOrderEqual(asciiOrder, useSourceGen
                ? Serializer.Deserialize<P7BOrder>(s, P7BOrderContext.Default)
                : Serializer.Deserialize<P7BOrder>(s));
        }

        using (var s = new StringStream(asciiXml, Encoding.ASCII))
        {
            AssertOrderEqual(asciiOrder, useSourceGen
                ? await Serializer.DeserializeAsync<P7BOrder>(s, P7BOrderContext.Default)
                : await Serializer.DeserializeAsync<P7BOrder>(s));
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Net11_StringStream_utf16_encoding_follows_xml10_bom_and_appendix_f1_contract(bool bigEndian, bool useSourceGen)
    {
        P7BOrder expected = CreateSampleOrder(4);
        string body = Serializer.Serialize(expected, P7BOrderContext.Default);
        Encoding encoding = bigEndian ? Encoding.BigEndianUnicode : Encoding.Unicode;

        // 1. Explicit leading U+FEFF (BOM) succeeds on both sync & async.
        using (var s = new StringStream("\uFEFF" + body, encoding))
        {
            AssertOrderEqual(expected, useSourceGen
                ? Serializer.Deserialize<P7BOrder>(s, P7BOrderContext.Default)
                : Serializer.Deserialize<P7BOrder>(s));
        }

        using (var s = new StringStream("\uFEFF" + body, encoding))
        {
            AssertOrderEqual(expected, useSourceGen
                ? await Serializer.DeserializeAsync<P7BOrder>(s, P7BOrderContext.Default)
                : await Serializer.DeserializeAsync<P7BOrder>(s));
        }

        // 2. BOM-less with explicit endian XML declaration (Appendix F.1: utf-16le / utf-16be) succeeds on sync & async.
        string explicitEncoding = bigEndian ? "utf-16be" : "utf-16le";
        string withExplicitDecl = $"<?xml version=\"1.0\" encoding=\"{explicitEncoding}\"?>" + body;
        using (var s = new StringStream(withExplicitDecl, encoding))
        {
            AssertOrderEqual(expected, useSourceGen
                ? Serializer.Deserialize<P7BOrder>(s, P7BOrderContext.Default)
                : Serializer.Deserialize<P7BOrder>(s));
        }

        using (var s = new StringStream(withExplicitDecl, encoding))
        {
            AssertOrderEqual(expected, useSourceGen
                ? await Serializer.DeserializeAsync<P7BOrder>(s, P7BOrderContext.Default)
                : await Serializer.DeserializeAsync<P7BOrder>(s));
        }

        // 3. BOM-less generic encoding="utf-16" is rejected on BOTH sync & async per XML 1.0 §4.3.3.
        string withGenericDecl = "<?xml version=\"1.0\" encoding=\"utf-16\"?>" + body;
        using (var s = new StringStream(withGenericDecl, encoding))
        {
            Assert.Throws<XmlProcessingException>(() =>
                _ = useSourceGen
                    ? Serializer.Deserialize<P7BOrder>(s, P7BOrderContext.Default)
                    : Serializer.Deserialize<P7BOrder>(s));
        }

        using (var s = new StringStream(withGenericDecl, encoding))
        {
            await Assert.ThrowsAsync<XmlProcessingException>(async () =>
                _ = useSourceGen
                    ? await Serializer.DeserializeAsync<P7BOrder>(s, P7BOrderContext.Default)
                    : await Serializer.DeserializeAsync<P7BOrder>(s));
        }

        // 4. Bare UTF-16 without BOM or <?xml declaration is rejected per XML 1.0 §4.3.3.
        using (var s = new StringStream(body, encoding))
        {
            Assert.Throws<XmlProcessingException>(() =>
                _ = useSourceGen
                    ? Serializer.Deserialize<P7BOrder>(s, P7BOrderContext.Default)
                    : Serializer.Deserialize<P7BOrder>(s));
        }

        using (var s = new StringStream(body, encoding))
        {
            await Assert.ThrowsAsync<XmlProcessingException>(async () =>
                _ = useSourceGen
                    ? await Serializer.DeserializeAsync<P7BOrder>(s, P7BOrderContext.Default)
                    : await Serializer.DeserializeAsync<P7BOrder>(s));
        }
    }

    [Fact]
    public async Task Net11_StringStream_latin1_utf32_write_cancellation_and_disposal_enforce_contract()
    {
        var latin1Order = new P7BOrder { Id = 7, Customer = "Café", Items = ["naïve"] };
        string latin1Xml = "<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?>" + Serializer.Serialize(latin1Order, P7BOrderContext.Default);

        // Opt-in Latin-1 on sync route succeeds.
        var latin1Options = new XmlSerializerOptions { AllowLatin1AndWindows1252 = true };
        using (var s = new StringStream(latin1Xml, Encoding.Latin1))
        {
            AssertOrderEqual(latin1Order, Serializer.Deserialize<P7BOrder>(s, latin1Options));
        }

        // Default strict UTF-8/UTF-16 profile rejects Latin-1.
        using (var s = new StringStream(latin1Xml, Encoding.Latin1))
        {
            Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<P7BOrder>(s));
        }

        // UTF-32 is rejected under the strict UTF-8/UTF-16 profile on both sync & async.
        string utf32Xml = "<?xml version=\"1.0\" encoding=\"utf-32\"?><p7b-order xmlns=\"urn:p7b\" id=\"1\"><customer>a</customer></p7b-order>";
        using (var s = new StringStream(utf32Xml, Encoding.UTF32))
        {
            Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<P7BOrder>(s, P7BOrderContext.Default));
        }

        using (var s = new StringStream(utf32Xml, Encoding.UTF32))
        {
            await Assert.ThrowsAsync<XmlProcessingException>(async () =>
                await Serializer.DeserializeAsync<P7BOrder>(s, P7BOrderContext.Default));
        }

        // Unsupported write, cancellation, and disposal.
        using var ss = new StringStream(Serializer.Serialize(latin1Order, P7BOrderContext.Default), Encoding.UTF8);
        Assert.Throws<NotSupportedException>(() => Serializer.Serialize(ss, latin1Order, P7BOrderContext.Default));
        await Assert.ThrowsAsync<NotSupportedException>(async () => await Serializer.SerializeAsync(ss, latin1Order, P7BOrderContext.Default));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await Serializer.DeserializeAsync<P7BOrder>(ss, P7BOrderContext.Default, cts.Token));

        ss.Dispose();
        Assert.Throws<ObjectDisposedException>(() => Serializer.Deserialize<P7BOrder>(ss, P7BOrderContext.Default));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await Serializer.DeserializeAsync<P7BOrder>(ss, P7BOrderContext.Default));
    }
}

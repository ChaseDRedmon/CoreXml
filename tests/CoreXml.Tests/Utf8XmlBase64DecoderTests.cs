using System.Buffers;
using System.Text;
using CoreXml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class Utf8XmlBase64DecoderTests
{
    [Test]
    public void Decode_SplitQuartetsAcross1ByteChunks_AndEmbeddedXmlWhitespace()
    {
        byte[] payload = new byte[5000];
        for (int i = 0; i < payload.Length; i++)
            payload[i] = (byte)((i * 31 + 7) & 0xFF);

        string rawB64 = Convert.ToBase64String(payload);
        var formatted = new StringBuilder(rawB64.Length + 256);
        for (int i = 0; i < rawB64.Length; i++)
        {
            if (i > 0 && i % 64 == 0) formatted.Append("\r\n\t ");
            formatted.Append(rawB64[i]);
        }
        formatted.Append(" \t\r\n");
        byte[] utf8 = Encoding.UTF8.GetBytes(formatted.ToString());

        // 1-byte chunk sync IBufferWriter path
        var writer = new ArrayBufferWriter<byte>(payload.Length);
        using (var decoder = new Utf8XmlBase64Decoder(maxDecodedBytes: payload.Length, zeroBuffersOnDispose: true))
        {
            for (int i = 0; i < utf8.Length; i++)
                decoder.Decode(utf8.AsSpan(i, 1), writer);
            decoder.Complete(requireNonEmpty: true);
            decoder.IsCompleted.ShouldBeTrue();
            decoder.DecodedByteCount.ShouldBe(payload.Length);
        }
        writer.WrittenSpan.ToArray().ShouldBe(payload);

        // Callback path with multi-byte chunks
        using var ms = new MemoryStream();
        using (var decoder = new Utf8XmlBase64Decoder(maxDecodedBytes: payload.Length))
        {
            for (int i = 0; i < utf8.Length; i += 7)
            {
                int take = Math.Min(7, utf8.Length - i);
                decoder.Decode(utf8.AsSpan(i, take), chunk => ms.Write(chunk));
            }
            decoder.Complete(requireNonEmpty: true);
            decoder.DecodedByteCount.ShouldBe(payload.Length);
        }
        ms.ToArray().ShouldBe(payload);
    }

    [Test]
    public async Task DecodeAsync_SplitChunks_AndBoundaryPaddingAt4096()
    {
        // 3071 raw bytes -> exactly 4096 Base64 chars ending in '='
        byte[] raw = new byte[3071];
        for (int i = 0; i < raw.Length; i++) raw[i] = (byte)(i & 0xFF);
        byte[] utf8WithTrailingWs = Encoding.UTF8.GetBytes(Convert.ToBase64String(raw) + " \r\n\t ");

        using var ms = new MemoryStream();
        using (var decoder = new Utf8XmlBase64Decoder(maxDecodedBytes: raw.Length, zeroBuffersOnDispose: true))
        {
            for (int i = 0; i < utf8WithTrailingWs.Length; i += 513)
            {
                int take = Math.Min(513, utf8WithTrailingWs.Length - i);
                await decoder.DecodeAsync(
                    utf8WithTrailingWs.AsMemory(i, take),
                    async chunk => await ms.WriteAsync(chunk));
            }
            decoder.Complete(requireNonEmpty: true);
            decoder.DecodedByteCount.ShouldBe(raw.Length);
        }
        ms.ToArray().ShouldBe(raw);

        // Trailing non-whitespace after 4096-byte boundary padding must fail
        byte[] utf8WithTrailingGarbage = Encoding.UTF8.GetBytes(Convert.ToBase64String(raw) + "AAAA");
        using (var decoder = new Utf8XmlBase64Decoder(maxDecodedBytes: 4096, zeroBuffersOnDispose: true))
        {
            await ShouldlyTestExtensions.ShouldThrowExactAsync<FormatException>(() =>
                decoder.DecodeAsync(utf8WithTrailingGarbage, _ => ValueTask.CompletedTask).AsTask());
        }
    }

    [Test]
    public void StrictPadding_LimitPrecedence_Reset_AndDisposeContracts()
    {
        // Empty / whitespace-only: allowed when requireNonEmpty=false, rejected when requireNonEmpty=true
        using (var dec = new Utf8XmlBase64Decoder())
        {
            dec.Decode(" \t\r\n"u8);
            dec.Complete(requireNonEmpty: false);
            dec.DecodedByteCount.ShouldBe(0);

            dec.Reset(maxDecodedBytes: 10);
            dec.IsCompleted.ShouldBeFalse();
            dec.MaxDecodedBytes.ShouldBe(10);
            dec.Decode(" \t\r\n"u8);
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => dec.Complete(requireNonEmpty: true));
        }

        // Dangling incomplete quartet, mid-stream '=', trailing char after '=', non-XML whitespace '\f'
        foreach (string bad in new[] { "A", "AB", "ABC", "AA=A", "AA==A", "AA==AAAA", "====", "AA\f==" })
        {
            using var dec = new Utf8XmlBase64Decoder();
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() =>
            {
                dec.Decode(Encoding.UTF8.GetBytes(bad));
                dec.Complete();
            });
        }

        // Exact maxDecodedBytes passes; boundary + 1 throws MaxSizeExceeded; invalid chars precede limit error
        using (var dec = new Utf8XmlBase64Decoder(maxDecodedBytes: 3, zeroBuffersOnDispose: true))
        {
            dec.Decode("AAAA"u8);
            dec.Complete(requireNonEmpty: true);
            dec.DecodedByteCount.ShouldBe(3);

            dec.Reset(maxDecodedBytes: 3);
            var limitEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => dec.Decode("AAAAAAAA"u8));
            limitEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);

            dec.Reset(maxDecodedBytes: 3);
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => dec.Decode("AAéAAAAAAAAA"u8));
        }

        // Post-Complete decode and post-Dispose access throw cleanly
        var disposed = new Utf8XmlBase64Decoder();
        disposed.Complete();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => disposed.Decode("AAAA"u8));
        disposed.Dispose();
        disposed.Dispose();
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => disposed.Decode("AAAA"u8));
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = disposed.DecodedByteCount);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new Utf8XmlBase64Decoder(maxDecodedBytes: -1));
    }
}

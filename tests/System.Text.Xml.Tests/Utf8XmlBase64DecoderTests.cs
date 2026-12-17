using System.Buffers;
using System.Text;
using System.Text.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class Utf8XmlBase64DecoderTests
{
    [Fact]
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
            Assert.True(decoder.IsCompleted);
            Assert.Equal(payload.Length, decoder.DecodedByteCount);
        }
        Assert.Equal(payload, writer.WrittenSpan.ToArray());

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
            Assert.Equal(payload.Length, decoder.DecodedByteCount);
        }
        Assert.Equal(payload, ms.ToArray());
    }

    [Fact]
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
            Assert.Equal(raw.Length, decoder.DecodedByteCount);
        }
        Assert.Equal(raw, ms.ToArray());

        // Trailing non-whitespace after 4096-byte boundary padding must fail
        byte[] utf8WithTrailingGarbage = Encoding.UTF8.GetBytes(Convert.ToBase64String(raw) + "AAAA");
        using (var decoder = new Utf8XmlBase64Decoder(maxDecodedBytes: 4096, zeroBuffersOnDispose: true))
        {
            await Assert.ThrowsAsync<FormatException>(() =>
                decoder.DecodeAsync(utf8WithTrailingGarbage, _ => ValueTask.CompletedTask).AsTask());
        }
    }

    [Fact]
    public void StrictPadding_LimitPrecedence_Reset_AndDisposeContracts()
    {
        // Empty / whitespace-only: allowed when requireNonEmpty=false, rejected when requireNonEmpty=true
        using (var dec = new Utf8XmlBase64Decoder())
        {
            dec.Decode(" \t\r\n"u8);
            dec.Complete(requireNonEmpty: false);
            Assert.Equal(0, dec.DecodedByteCount);

            dec.Reset(maxDecodedBytes: 10);
            Assert.False(dec.IsCompleted);
            Assert.Equal(10, dec.MaxDecodedBytes);
            dec.Decode(" \t\r\n"u8);
            Assert.Throws<FormatException>(() => dec.Complete(requireNonEmpty: true));
        }

        // Dangling incomplete quartet, mid-stream '=', trailing char after '=', non-XML whitespace '\f'
        foreach (string bad in new[] { "A", "AB", "ABC", "AA=A", "AA==A", "AA==AAAA", "====", "AA\f==" })
        {
            using var dec = new Utf8XmlBase64Decoder();
            Assert.Throws<FormatException>(() =>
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
            Assert.Equal(3, dec.DecodedByteCount);

            dec.Reset(maxDecodedBytes: 3);
            var limitEx = Assert.Throws<XmlProcessingException>(() => dec.Decode("AAAAAAAA"u8));
            Assert.Equal(XmlProcessingFailureKind.MaxSizeExceeded, limitEx.FailureKind);

            dec.Reset(maxDecodedBytes: 3);
            Assert.Throws<FormatException>(() => dec.Decode("AAéAAAAAAAAA"u8));
        }

        // Post-Complete decode and post-Dispose access throw cleanly
        var disposed = new Utf8XmlBase64Decoder();
        disposed.Complete();
        Assert.Throws<InvalidOperationException>(() => disposed.Decode("AAAA"u8));
        disposed.Dispose();
        disposed.Dispose();
        Assert.Throws<ObjectDisposedException>(() => disposed.Decode("AAAA"u8));
        Assert.Throws<ObjectDisposedException>(() => _ = disposed.DecodedByteCount);
        Assert.Throws<ArgumentOutOfRangeException>(() => new Utf8XmlBase64Decoder(maxDecodedBytes: -1));
    }
}

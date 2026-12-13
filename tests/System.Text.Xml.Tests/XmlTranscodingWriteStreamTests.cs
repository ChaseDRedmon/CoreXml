using System.Text;
using System.Text.Xml.Internal.Writer;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class XmlTranscodingWriteStreamTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4095)]
    [InlineData(4096)]
    [InlineData(65536)]
    public async Task Strict_utf8_decoder_carries_state_across_writes_and_flushes(int chunk)
    {
        string text = "<r>" + new string('x', 4092) + "🏥é&lt;€" + new string('y', 20000) + "</r>";
        byte[] input = Encoding.UTF8.GetBytes(text);
        var encoding = new UnicodeEncoding(true, true, true);
        foreach (bool synchronous in new[] { true, false })
        {
            using var destination = new MemoryStream();
            using (var sink = new XmlTranscodingWriteStream(destination, encoding, true, synchronous, CancellationToken.None))
            {
                for (int i = 0; i < input.Length; i += chunk)
                {
                    var part = input.AsMemory(i, Math.Min(chunk, input.Length - i));
                    if (synchronous)
                    {
                        sink.Write(part.Span);
                        sink.Flush();
                    }
                    else
                    {
                        await sink.WriteAsync(part);
                        await sink.FlushAsync();
                    }
                }
                if (synchronous) sink.Finish();
                else await sink.FinishAsync();
                Assert.False(sink.CanWrite);
                Assert.Throws<ObjectDisposedException>(() => sink.WriteByte(0));
            }
            Assert.True(destination.CanWrite);
            Assert.Equal(new byte[] { 0xFE, 0xFF }.Concat(encoding.GetBytes(text)), destination.ToArray());
        }
    }

    [Fact]
    public async Task Ascii_fast_path_cannot_hide_incomplete_utf8()
    {
        var encoding = Encoding.GetEncoding(28591, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        foreach (bool finish in new[] { true, false })
        {
            using var destination = new MemoryStream();
            using (var sink = new XmlTranscodingWriteStream(destination, encoding, false, false, CancellationToken.None))
            {
                await sink.WriteAsync("ascii"u8.ToArray());
                await sink.WriteAsync(new byte[] { 0xc3 });
                await sink.FlushAsync();
                if (finish)
                    await Assert.ThrowsAsync<DecoderFallbackException>(() => sink.FinishAsync().AsTask());
                else
                    await Assert.ThrowsAsync<DecoderFallbackException>(() => sink.WriteAsync("a"u8.ToArray()).AsTask());
            }
            Assert.Equal("ascii"u8.ToArray(), destination.ToArray());
        }
    }

    [Fact]
    public void State_clears_after_a_complete_split_code_point_and_late_encoding_failure_does_not_flush()
    {
        var encoding = Encoding.GetEncoding(28591, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        using var destination = new MemoryStream();
        using (var sink = new XmlTranscodingWriteStream(destination, encoding, false, true, CancellationToken.None))
        {
            sink.Write(new byte[] { 0xc3 });
            sink.Write(new byte[] { 0xa9 });
            sink.Write("ASCII"u8);
            sink.Write("again"u8);
            Assert.Throws<EncoderFallbackException>(() => sink.Write("€"u8));
        }
        Assert.Equal("éASCIIagain", Encoding.Latin1.GetString(destination.ToArray()));
    }
}

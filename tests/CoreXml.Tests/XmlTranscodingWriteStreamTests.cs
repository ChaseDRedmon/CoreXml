using System.Text;
using CoreXml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class XmlTranscodingWriteStreamTests
{
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(4095)]
    [TestCase(4096)]
    [TestCase(65536)]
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
                sink.CanWrite.ShouldBeFalse();
                ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => sink.WriteByte(0));
            }
            destination.CanWrite.ShouldBeTrue();
            destination.ToArray().ShouldBe(new byte[] { 0xFE, 0xFF }.Concat(encoding.GetBytes(text)));
        }
    }

    [Test]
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
                    await ShouldlyTestExtensions.ShouldThrowExactAsync<DecoderFallbackException>(() => sink.FinishAsync().AsTask());
                else
                    await ShouldlyTestExtensions.ShouldThrowExactAsync<DecoderFallbackException>(() => sink.WriteAsync("a"u8.ToArray()).AsTask());
            }
            destination.ToArray().ShouldBe("ascii"u8.ToArray());
        }
    }

    [Test]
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
            ShouldlyTestExtensions.ShouldThrowExact<EncoderFallbackException>(() => sink.Write("€"u8));
        }
        Encoding.Latin1.GetString(destination.ToArray()).ShouldBe("éASCIIagain");
    }
}

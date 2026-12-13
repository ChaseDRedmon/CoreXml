using System.Net.Http.Headers;
using System.Text;
using System.Text.Xml.Serialization;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace System.Net.Http.Xml.Tests;

[XmlSerializable(typeof(HttpOrderLineDto))]
public partial class ExtensibleOrderContext : XmlSerializerContext;

public sealed partial class XmlContentEncodingTests
{
    private sealed class DerivedStringContext : ExtensibleOrderContext
    {
        public override bool TrySerializeToString(Type type, object? value, out string? xml)
        {
            if (type != typeof(int)) return base.TrySerializeToString(type, value, out xml);
            xml = "<custom>café</custom>";
            return true;
        }
    }

    [Fact]
    public async Task Inherited_registrations_do_not_hide_a_handwritten_override()
    {
        using var content = XmlContent.Create(42, new DerivedStringContext(),
            new MediaTypeHeaderValue("application/xml") { CharSet = "iso-8859-1" });
        foreach (bool asyncCopy in new[] { false, true })
        {
            using var sink = new ProbeStream(asyncCopy);
            await Copy(content, sink, asyncCopy, CancellationToken.None);
            Assert.Equal(Encoding.Latin1.GetBytes("<custom>café</custom>"), sink.ToArray());
        }
    }

    private static HttpOrderDto LargeOrder(string item)
    {
        var order = new HttpOrderDto { Id = "document-007", Customer = "Clinic " + item + " & Co", Total = 220.12m };
        for (int i = 0; i < 600; i++)
            order.Lines.Add(new HttpOrderLineDto { Sequence = i + 1, Sku = item + " - " + new string('a', 153), Price = 0.42m });
        return order;
    }

    private static XmlContent EncodedOrder(HttpOrderDto model, string charset, bool generated)
    {
        var header = new MediaTypeHeaderValue("application/xml") { CharSet = charset };
        return generated ? XmlContent.Create(model, HttpXmlTestContext.Default, header) : XmlContent.Create(model, header);
    }

    [Theory]
    [InlineData("utf-16", 1200, "🚀é")]
    [InlineData("utf-16le", 1200, "🚀é")]
    [InlineData("utf-16be", 1201, "🚀é")]
    [InlineData("us-ascii", 20127, "America")]
    [InlineData("iso-8859-1", 28591, "José")]
    [InlineData("windows-1252", 1252, "–€")]
    [InlineData("iso-2022-jp", 50220, "漢字")]
    public async Task Both_producers_preserve_exact_bytes_through_suspension(string charset, int codePage, string item)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Encoding encoding = Encoding.GetEncoding(codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        var model = LargeOrder(item);
        byte[] body = encoding.GetBytes(Serializer.Serialize(model));
        byte[] expected = string.Equals(charset, "utf-16", StringComparison.Ordinal) ? [0xFF, 0xFE, .. body] : body;
        foreach (bool generated in new[] { false, true })
        foreach (bool asynchronous in new[] { false, true })
        {
            using var content = EncodedOrder(model, charset, generated);
            using var sink = new ProbeStream(asynchronous);
            await Copy(content, sink, asynchronous, CancellationToken.None);
            Assert.True(sink.Writes > 2);
            Assert.True(sink.CanWrite);
            Assert.Equal(expected, sink.ToArray());
        }
    }

    [Theory]
    [InlineData("utf-16")]
    [InlineData("utf-16be")]
    [InlineData("iso-8859-1")]
    public async Task Incremental_failure_and_cancellation_leave_only_a_valid_prefix(string charset)
    {
        var model = LargeOrder("é");
        byte[] expected = ExpectedWire(charset, Serializer.Serialize(model));
        foreach (bool generated in new[] { false, true })
        foreach (bool asynchronous in new[] { false, true })
        {
            using var content = EncodedOrder(model, charset, generated);
            using var stop = new CancellationTokenSource();
            using var canceled = new ProbeStream(asynchronous, cancelAfterWrite: stop);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Copy(content, canceled, asynchronous, stop.Token));
            Assert.Equal(1, canceled.Writes);
            Check(canceled);

            using var failed = new ProbeStream(asynchronous, rejectWrite: 3);
            var error = await Assert.ThrowsAsync<HttpRequestException>(() => Copy(content, failed, asynchronous, CancellationToken.None));
            Assert.IsType<IOException>(error.InnerException);
            Assert.Equal(3, failed.Writes);
            Check(failed);
        }

        void Check(ProbeStream sink)
        {
            Assert.True(sink.CanWrite);
            Assert.InRange(sink.Length, 1, expected.Length - 1);
            Assert.Equal(expected[..(int)sink.Length], sink.ToArray());
        }
    }

    [Theory]
    [InlineData("iso-8859-1", "€")]
    [InlineData("windows-1252", "💊")]
    [InlineData("us-ascii", "é")]
    public async Task Late_unrepresentable_text_fails_after_committed_chunks(string charset, string invalid)
    {
        var model = LargeOrder("Test");
        model.Lines[^1].Sku = invalid;
        byte[] prefix = Encoding.ASCII.GetBytes(Serializer.Serialize(model).Split(invalid, StringSplitOptions.None)[0]);
        foreach (bool generated in new[] { true, false })
        foreach (bool asynchronous in new[] { true, false })
        {
            using var content = EncodedOrder(model, charset, generated);
            using var sink = new ProbeStream(asynchronous);
            await Assert.ThrowsAsync<EncoderFallbackException>(() => Copy(content, sink, asynchronous, CancellationToken.None));
            Assert.True(sink.CanWrite);
            Assert.InRange(sink.Length, 1, prefix.Length);
            Assert.Equal(prefix[..(int)sink.Length], sink.ToArray());
        }
    }

    [Fact]
    public async Task Canceled_pending_async_write_releases_the_encoder_and_content_can_be_reused()
    {
        var model = LargeOrder("Dvořák");
        using var content = EncodedOrder(model, "utf-16be", true);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var pending = new ProbeStream(true, resume.Task);
        using var stop = new CancellationTokenSource();
        Task task = content.CopyToAsync(pending, stop.Token);
        Assert.False(task.IsCompleted);
        stop.Cancel();
        resume.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Empty(pending.ToArray());
        using var retry = new ProbeStream(true);
        await content.CopyToAsync(retry);
        Assert.Equal(Encoding.BigEndianUnicode.GetBytes(Serializer.Serialize(model)), retry.ToArray());
    }
}

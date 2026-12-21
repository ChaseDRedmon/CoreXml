using System.IO;
using System.Text.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class Utf8StreamWriterBoundaryTests
{
    // Independent wire arithmetic: é/中/😀 cost 2/3/4 bytes, not UTF-16 lengths.
    private const string Value = "&<>\"\r\n\té中😀";
    private const string AttributeWire = " a=\"&amp;&lt;&gt;&quot;&#xD;&#xA;&#x9;é中😀\"";
    // space + a + equals + quotes = 5; escapes = 5+4+4+6+5+5+5;
    // multibyte suffix = 2+3+4. Total attribute operation = 48.
    private const int AttributeBytes = 48;
    private const string TextWire = ">&amp;&lt;&gt;&#xD;é中😀";
    // Closing '>' + escapes (5+4+4+5) + multibyte (2+3+4) = 28.
    private const int TextBytes = 28;
    // <é plus /> = 1+2+2; the retained attribute adds 48 = 53.
    private const int PendingBytes = 53;
    private const string EmptyTagWire = "<é" + AttributeWire + "/>";

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task Ordinary_operation_exact_fit_or_one_byte_short(
        bool attribute, bool documentQuota, bool oneByteShort)
    {
        using var stream = Buffer();
        int cost = attribute ? AttributeBytes : TextBytes;
        int limit = cost - (oneByteShort ? 1 : 0);
        var writer = Writer(stream, documentQuota ? 128 : limit,
            documentQuota ? 2 + limit : 4096);
        await writer.StartElementAsync("r");
        Assert.Equal("<r"u8.ToArray(), stream.ToArray());

        Task Operation() => attribute
            ? writer.AttributeAsync("a", Value).AsTask()
            : writer.TextAsync("&<>\ré中😀").AsTask();

        if (oneByteShort)
        {
            if (documentQuota)
                await Assert.ThrowsAsync<XmlProcessingException>(Operation);
            else
                await Assert.ThrowsAsync<InvalidOperationException>(Operation);
            Assert.Equal("<r"u8.ToArray(), stream.ToArray());
        }
        else
        {
            await Operation();
            byte[] expected = System.Text.Encoding.UTF8.GetBytes("<r" + (attribute ? AttributeWire : TextWire));
            Assert.Equal(2 + cost, expected.Length);
            Assert.Equal(expected, stream.ToArray());
            Assert.Equal((long)expected.Length, writer.BytesWritten);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Retained_namespace_tag_exact_fit_or_one_byte_short(
        bool documentQuota, bool oneByteShort)
    {
        using var stream = Buffer();
        int limit = PendingBytes - (oneByteShort ? 1 : 0);
        var writer = Writer(stream, documentQuota ? 128 : limit,
            documentQuota ? 3 + limit : 4096, namespaceMode: true);
        await writer.StartElementAsync("r");
        await writer.TextAsync("");
        await writer.StartElementAsync("é");
        Assert.Equal("<r>"u8.ToArray(), stream.ToArray());
        Assert.Equal(3L, writer.BytesWritten); // Retained bytes are not emitted bytes.

        if (oneByteShort)
        {
            await Assert.ThrowsAsync<XmlProcessingException>(() => writer.AttributeAsync("a", Value).AsTask());
            Assert.Equal("<r>"u8.ToArray(), stream.ToArray());
            Assert.Equal(3L, writer.BytesWritten);
        }
        else
        {
            await writer.AttributeAsync("a", Value);
            Assert.Equal("<r>"u8.ToArray(), stream.ToArray());
            Assert.Equal(3L, writer.BytesWritten);
            await writer.EndElementAsync();
            byte[] expected = System.Text.Encoding.UTF8.GetBytes("<r>" + EmptyTagWire);
            Assert.Equal(3 + PendingBytes, expected.Length);
            Assert.Equal(expected, stream.ToArray());
            Assert.Equal((long)expected.Length, writer.BytesWritten);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Pending_tag_and_next_operation_share_stage_and_document_remaining(
        bool documentQuota, bool oneByteShort)
    {
        // Retained reservation is 53, but committing with '>' instead of '/>' costs
        // 52; Text("é") adds 2. Both individually fit a 53-byte stage, together do not.
        const int combinedBytes = 54;
        using var stream = Buffer();
        int limit = combinedBytes - (oneByteShort ? 1 : 0);
        var writer = Writer(stream, documentQuota ? 128 : limit,
            documentQuota ? 3 + limit : 4096, namespaceMode: true);
        await writer.StartElementAsync("r");
        await writer.TextAsync("");
        await writer.StartElementAsync("é");
        await writer.AttributeAsync("a", Value);
        Assert.Equal("<r>"u8.ToArray(), stream.ToArray());
        Assert.Equal(3L, writer.BytesWritten);

        if (oneByteShort)
        {
            if (documentQuota)
                await Assert.ThrowsAsync<XmlProcessingException>(() => writer.TextAsync("é").AsTask());
            else
                await Assert.ThrowsAsync<InvalidOperationException>(() => writer.TextAsync("é").AsTask());
            Assert.Equal("<r>"u8.ToArray(), stream.ToArray());
        }
        else
        {
            await writer.TextAsync("é");
            byte[] expected = System.Text.Encoding.UTF8.GetBytes("<r><é" + AttributeWire + ">é");
            Assert.Equal(3 + combinedBytes, expected.Length);
            Assert.Equal(expected, stream.ToArray());
            Assert.Equal((long)expected.Length, writer.BytesWritten);
        }
    }

    private static Utf8XmlStreamWriter Writer(Stream stream, int stagingBudget,
        long documentBytes, bool namespaceMode = false) =>
        new(stream, 8, 64, 8, documentBytes, stagingBudget, namespaceMode);

    private static MemoryStream Buffer()
    {
        // Fixed backing storage: an unexpected oversized write cannot grow the oracle buffer.
        var stream = new MemoryStream(new byte[256], writable: true);
        stream.SetLength(0);
        return stream;
    }
}

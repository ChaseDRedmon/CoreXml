using System.IO;
using CoreXml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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
    [TestCase(false,false,false)]
    [TestCase(false,false,true)]
    [TestCase(false,true,false)]
    [TestCase(false,true,true)]
    [TestCase(true,false,false)]
    [TestCase(true,false,true)]
    [TestCase(true,true,false)]
    [TestCase(true,true,true)]
    public async Task Ordinary_operation_exact_fit_or_one_byte_short(
        bool attribute, bool documentQuota, bool oneByteShort)
    {
        using var stream = Buffer();
        int cost = attribute ? AttributeBytes : TextBytes;
        int limit = cost - (oneByteShort ? 1 : 0);
        var writer = Writer(stream, documentQuota ? 128 : limit,
            documentQuota ? 2 + limit : 4096);
        await writer.StartElementAsync("r");
        stream.ToArray().ShouldBe("<r"u8.ToArray());

        Task Operation() => attribute
            ? writer.AttributeAsync("a", Value).AsTask()
            : writer.TextAsync("&<>\ré中😀").AsTask();

        if (oneByteShort)
        {
            if (documentQuota)
                await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(Operation);
            else
                await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(Operation);
            stream.ToArray().ShouldBe("<r"u8.ToArray());
        }
        else
        {
            await Operation();
            byte[] expected = System.Text.Encoding.UTF8.GetBytes("<r" + (attribute ? AttributeWire : TextWire));
            expected.Length.ShouldBe(2 + cost);
            stream.ToArray().ShouldBe(expected);
            writer.BytesWritten.ShouldBe((long)expected.Length);
        }
    }
    [TestCase(false,false)]
    [TestCase(false,true)]
    [TestCase(true,false)]
    [TestCase(true,true)]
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
        stream.ToArray().ShouldBe("<r>"u8.ToArray());
        writer.BytesWritten.ShouldBe(3L); // Retained bytes are not emitted bytes.

        if (oneByteShort)
        {
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => writer.AttributeAsync("a", Value).AsTask());
            stream.ToArray().ShouldBe("<r>"u8.ToArray());
            writer.BytesWritten.ShouldBe(3L);
        }
        else
        {
            await writer.AttributeAsync("a", Value);
            stream.ToArray().ShouldBe("<r>"u8.ToArray());
            writer.BytesWritten.ShouldBe(3L);
            await writer.EndElementAsync();
            byte[] expected = System.Text.Encoding.UTF8.GetBytes("<r>" + EmptyTagWire);
            expected.Length.ShouldBe(3 + PendingBytes);
            stream.ToArray().ShouldBe(expected);
            writer.BytesWritten.ShouldBe((long)expected.Length);
        }
    }
    [TestCase(false,false)]
    [TestCase(false,true)]
    [TestCase(true,false)]
    [TestCase(true,true)]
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
        stream.ToArray().ShouldBe("<r>"u8.ToArray());
        writer.BytesWritten.ShouldBe(3L);

        if (oneByteShort)
        {
            if (documentQuota)
                await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => writer.TextAsync("é").AsTask());
            else
                await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => writer.TextAsync("é").AsTask());
            stream.ToArray().ShouldBe("<r>"u8.ToArray());
        }
        else
        {
            await writer.TextAsync("é");
            byte[] expected = System.Text.Encoding.UTF8.GetBytes("<r><é" + AttributeWire + ">é");
            expected.Length.ShouldBe(3 + combinedBytes);
            stream.ToArray().ShouldBe(expected);
            writer.BytesWritten.ShouldBe((long)expected.Length);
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

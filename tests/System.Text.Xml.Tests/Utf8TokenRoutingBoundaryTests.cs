using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization.Metadata;
using XmlTools.Shared.HistoricalNativeReader;
using Code = System.Text.Xml.Internal.Reader.ParserErrorCode;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class Utf8TokenRoutingBoundaryTests
{
    [Theory]
    [InlineData("utf16le")]
    [InlineData("utf16be")]
    [InlineData("latin1")]
    public async Task Serializer_streams_decode_non_utf8_while_explicit_tokens_reject_same_bytes(string profile)
    {
        Encoding encoding = profile switch
        {
            "utf16le" => new UnicodeEncoding(false, true, true),
            "utf16be" => new UnicodeEncoding(true, true, true),
            _ => Encoding.Latin1
        };
        string declaration = string.Equals(profile, "latin1", StringComparison.Ordinal) ? "iso-8859-1" : "utf-16";
        string expected = string.Equals(profile, "latin1", StringComparison.Ordinal) ? "café" : "café Ω😀";
        // Independently authored wire input, never serializer-produced or pre-decoded.
        byte[] bytes = encoding.GetPreamble().Concat(encoding.GetBytes(
            $"<?xml version='1.0' encoding='{declaration}'?><String>{expected}</String>")).ToArray();

        // A real manual object contract, not a surrogate serializer or token adapter.
        var info = new XmlTypeInfo<Message>("String", () => new(), new[]
        {
            new XmlPropertyInfo("text", typeof(string), o => ((Message)o).Text,
                (o, v) => ((Message)o).Text = (string?)v, XmlMemberKind.Text)
        });
        using var sync = new MemoryStream(bytes, writable: false);
        // Retired native selection is not a shipping serializer route.
        if (string.Equals(profile, "latin1", StringComparison.Ordinal))
            OwnedReaderFailureAssertions.AssertOwnedFailure(Assert.Throws<XmlProcessingException>(() =>
                S.Deserialize(sync, new XmlSerializerOptions(), info)), Code.UnsupportedEncoding);
        else
            Assert.Equal(expected, S.Deserialize(sync, new XmlSerializerOptions(), info)!.Text);
        Assert.True(sync.CanRead);

        // Async input currently admits built-in scalars, not object metadata.
        using var asyncInput = new MemoryStream(bytes, writable: false);
        if (string.Equals(profile, "latin1", StringComparison.Ordinal))
            OwnedReaderFailureAssertions.AssertOwnedFailure(await Assert.ThrowsAsync<XmlProcessingException>(() =>
                S.DeserializeAsync<string>(asyncInput).AsTask()), Code.UnsupportedEncoding);
        else
            Assert.Equal(expected, await S.DeserializeAsync<string>(asyncInput));
        Assert.True(asyncInput.CanRead);
        if (string.Equals(profile, "latin1", StringComparison.Ordinal))
        {
            // Separate nonshipping direct decoder positive on the original bytes, not binding.
            using var historicalInput = new MemoryStream(bytes, writable: false);
            using (var reader = HistoricalNativeReaderFactory.CreateReader(historicalInput, new XmlSerializerOptions()))
            {
                Assert.Equal(CoreXmlNodeType.Element, reader.MoveToContent());
                Assert.Equal("String", reader.LocalName); Assert.Equal("", reader.NamespaceURI);
                Assert.Equal(expected, reader.ReadElementContentAsString());
                Assert.False(reader.Read()); Assert.True(reader.EOF);
            }
            Assert.True(historicalInput.CanRead);
        }
        RejectTokens(bytes);
    }

    [Theory]
    [InlineData("utf-8")][InlineData("utf-16")][InlineData("utf-16BE")]
    public async Task Default_streams_accept_supported_encoding_declarations(string declaration)
    {
        Encoding encoding = declaration switch { "utf-16" => Encoding.Unicode, "utf-16BE" => Encoding.BigEndianUnicode, _ => Encoding.UTF8 };
        byte[] bytes = encoding.GetPreamble().Concat(encoding.GetBytes($"<?xml version='1.0' encoding='{declaration}'?><String>éΩ😀</String>")).ToArray();
        using var sync = new MemoryStream(bytes, writable: false);
        Assert.Equal("éΩ😀", S.Deserialize<string>(sync));
        Assert.True(sync.CanRead);
        using var asyncInput = new MemoryStream(bytes, writable: false);
        Assert.Equal("éΩ😀", await S.DeserializeAsync<string>(asyncInput));
        Assert.True(asyncInput.CanRead);
    }

    [Fact]
    public async Task Default_streams_reject_unsupported_Latin1_declaration()
    {
        byte[] bytes = Encoding.Latin1.GetBytes("<?xml version='1.0' encoding='iso-8859-1'?><String>café</String>");
        using var sync = new MemoryStream(bytes, writable: false);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(sync));
        Assert.True(sync.CanRead);
        using var asyncInput = new MemoryStream(bytes, writable: false);
        await Assert.ThrowsAsync<XmlProcessingException>(() => S.DeserializeAsync<string>(asyncInput).AsTask());
        Assert.True(asyncInput.CanRead);
    }

    [Fact]
    public async Task Malformed_transport_is_not_repaired_by_either_serializer_route()
    {
        byte[] bytes = "<String>"u8.ToArray().Concat(new byte[] { 0xC0 })
            .Concat("</String>"u8.ToArray()).ToArray();
        using var sync = new MemoryStream(bytes, writable: false);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(sync));
        Assert.True(sync.CanRead);
        using var asyncInput = new MemoryStream(bytes, writable: false);
        await Assert.ThrowsAsync<XmlProcessingException>(() => S.DeserializeAsync<string>(asyncInput).AsTask());
        Assert.True(asyncInput.CanRead);
        RejectTokens(bytes);
    }

    private static void RejectTokens(byte[] bytes)
    {
        var reader = new Utf8XmlReader(lexicalMode: true);
        Assert.ThrowsAny<FormatException>(() => reader.Feed(bytes, true, out _));
    }

    public sealed class Message
    {
        public string? Text { get; set; }
    }
}

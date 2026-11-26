using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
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
        string declaration = profile == "latin1" ? "iso-8859-1" : "utf-16";
        string expected = profile == "latin1" ? "café" : "café Ω😀";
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
        Assert.Equal(expected, S.Deserialize(sync, new XmlSerializerOptions(), info)!.Text);
        Assert.True(sync.CanRead);

        // Async input currently admits built-in scalars, not object metadata.
        using var asyncInput = new MemoryStream(bytes, writable: false);
        Assert.Equal(expected, await S.DeserializeAsync<string>(asyncInput));
        Assert.True(asyncInput.CanRead);
        RejectTokens(bytes);
    }

    [Fact]
    public async Task Malformed_transport_is_not_repaired_by_either_serializer_route()
    {
        byte[] bytes = "<String>"u8.ToArray().Concat(new byte[] { 0xC0 })
            .Concat("</String>"u8.ToArray()).ToArray();
        using var sync = new MemoryStream(bytes, writable: false);
        Assert.Throws<XmlException>(() => S.Deserialize<string>(sync));
        Assert.True(sync.CanRead);
        using var asyncInput = new MemoryStream(bytes, writable: false);
        await Assert.ThrowsAsync<XmlException>(() => S.DeserializeAsync<string>(asyncInput).AsTask());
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

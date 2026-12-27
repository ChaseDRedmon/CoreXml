using System.Text;
using CoreXml;
using CoreXml.Serialization.Metadata;
using XmlTools.Shared.HistoricalNativeReader;
using Code = CoreXml.Internal.Reader.ParserErrorCode;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class Utf8TokenRoutingBoundaryTests
{
    [TestCase("utf16le")]
    [TestCase("utf16be")]
    [TestCase("latin1")]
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
            OwnedReaderFailureAssertions.AssertOwnedFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                S.Deserialize(sync, new XmlSerializerOptions(), info)), Code.UnsupportedEncoding);
        else
            S.Deserialize(sync, new XmlSerializerOptions(), info)!.Text.ShouldBe(expected);
        sync.CanRead.ShouldBeTrue();

        // Async input currently admits built-in scalars, not object metadata.
        using var asyncInput = new MemoryStream(bytes, writable: false);
        if (string.Equals(profile, "latin1", StringComparison.Ordinal))
            OwnedReaderFailureAssertions.AssertOwnedFailure(await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() =>
                S.DeserializeAsync<string>(asyncInput).AsTask()), Code.UnsupportedEncoding);
        else
            (await S.DeserializeAsync<string>(asyncInput)).ShouldBe(expected);
        asyncInput.CanRead.ShouldBeTrue();
        if (string.Equals(profile, "latin1", StringComparison.Ordinal))
        {
            // Separate nonshipping direct decoder positive on the original bytes, not binding.
            using var historicalInput = new MemoryStream(bytes, writable: false);
            using (var reader = HistoricalNativeReaderFactory.CreateReader(historicalInput, new XmlSerializerOptions()))
            {
                reader.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
                reader.LocalName.ShouldBe("String"); reader.NamespaceURI.ShouldBe("");
                reader.ReadElementContentAsString().ShouldBe(expected);
                reader.Read().ShouldBeFalse(); reader.EOF.ShouldBeTrue();
            }
            historicalInput.CanRead.ShouldBeTrue();
        }
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => PullTokenTestHelper.ReadAll(bytes));
    }
    [TestCase("utf-8")][TestCase("utf-16")][TestCase("utf-16BE")]
    public async Task Default_streams_accept_supported_encoding_declarations(string declaration)
    {
        Encoding encoding = declaration switch { "utf-16" => Encoding.Unicode, "utf-16BE" => Encoding.BigEndianUnicode, _ => Encoding.UTF8 };
        byte[] bytes = encoding.GetPreamble().Concat(encoding.GetBytes($"<?xml version='1.0' encoding='{declaration}'?><String>éΩ😀</String>")).ToArray();
        using var sync = new MemoryStream(bytes, writable: false);
        S.Deserialize<string>(sync).ShouldBe("éΩ😀");
        sync.CanRead.ShouldBeTrue();
        using var asyncInput = new MemoryStream(bytes, writable: false);
        (await S.DeserializeAsync<string>(asyncInput)).ShouldBe("éΩ😀");
        asyncInput.CanRead.ShouldBeTrue();
    }

    [Test]
    public async Task Default_streams_reject_unsupported_Latin1_declaration()
    {
        byte[] bytes = Encoding.Latin1.GetBytes("<?xml version='1.0' encoding='iso-8859-1'?><String>café</String>");
        using var sync = new MemoryStream(bytes, writable: false);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(sync));
        sync.CanRead.ShouldBeTrue();
        using var asyncInput = new MemoryStream(bytes, writable: false);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => S.DeserializeAsync<string>(asyncInput).AsTask());
        asyncInput.CanRead.ShouldBeTrue();
    }

    [Test]
    public async Task Malformed_transport_is_not_repaired_by_either_serializer_route()
    {
        byte[] bytes = "<String>"u8.ToArray().Concat(new byte[] { 0xC0 })
            .Concat("</String>"u8.ToArray()).ToArray();
        using var sync = new MemoryStream(bytes, writable: false);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(sync));
        sync.CanRead.ShouldBeTrue();
        using var asyncInput = new MemoryStream(bytes, writable: false);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => S.DeserializeAsync<string>(asyncInput).AsTask());
        asyncInput.CanRead.ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => PullTokenTestHelper.ReadAll(bytes));
    }

    public sealed class Message
    {
        public string? Text { get; set; }
    }
}

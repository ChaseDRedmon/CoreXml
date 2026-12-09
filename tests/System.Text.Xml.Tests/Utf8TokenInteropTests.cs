using System.Buffers;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using Xunit;
using S = System.Text.Xml.XmlSerializer;
using R = System.Text.Xml.Utf8XmlReader;

namespace SystemTextXml.Tests;

// Finite wire interop only: the serializer still owns its native reader/writer.
public sealed class Utf8TokenInteropTests
{
    [Fact]
    public void Native_reader_independently_observes_token_lexical_output()
    {
        var sink = new ArrayBufferWriter<byte>();
        var writer = Writer(sink);
        writer.XmlDeclaration(true, false);
        writer.StartElement("p:r");
        writer.Attribute("xmlns:p", "urn:wire");
        writer.Attribute("a", "\t\n\r<&\"");
        writer.Text("é😀\r<&>");
        writer.CData("x<y");
        writer.Comment("ok");
        writer.ProcessingInstruction("probe", "data");
        writer.EndElement();
        writer.Complete();

        Assert.Equal(new[]
        {
            "E|urn:wire|r", "A||a|\t\n\r<&\"", "Text|é😀\r<&>",
            "CDATA|x<y", "Comment|ok", "ProcessingInstruction|probe|data", "X|urn:wire|r"
        }, Observe(sink.WrittenSpan.ToArray(), requireDeclaration: true));
    }

    [Theory]
    [InlineData("reflection")]
    [InlineData("generated-default")]
    [InlineData("generated-metadata")]
    public void Token_bytes_and_real_serializer_stream_routes_have_literal_values_and_events(string route)
    {
        var converter = new OffsetConverter();
        var options = new XmlSerializerOptions();
        options.Converters.Add(converter);
        XmlTypeInfo? info = route switch
        {
            "generated-default" => new TokenInteropDefaultContext(options).GetTypeInfo(typeof(TokenInteropMessage)),
            "generated-metadata" => new TokenInteropMetadataContext(options).GetTypeInfo(typeof(TokenInteropMessage)),
            _ => null
        };
        if (!string.Equals(route, "reflection", StringComparison.Ordinal)) Assert.NotNull(info);

        var sink = new ArrayBufferWriter<byte>();
        var writer = Writer(sink);
        writer.StartElement("w:message");
        writer.Attribute("xmlns:w", "urn:wire");
        writer.Attribute("id", "A\t<&\"");
        writer.StartElement("w:count"); writer.Text("142"); writer.EndElement();
        writer.StartElement("w:text"); writer.Text("café Ω😀\r<&>"); writer.EndElement();
        writer.EndElement(); writer.Complete();
        byte[] bytes = sink.WrittenSpan.ToArray();
        // Neither expected events nor expected values are obtained from a token reader,
        // another serializer, or a same-library round trip.
        string[] expected =
        {
            "E|urn:wire|message", "A||id|A\t<&\"", "E|urn:wire|count",
            "Text|142", "X|urn:wire|count", "E|urn:wire|text",
            "Text|café Ω😀\r<&>", "X|urn:wire|text", "X|urn:wire|message"
        };
        Assert.Equal(expected, Observe(bytes));

        using var input = new MemoryStream(bytes, writable: false);
        var value = info is null ? S.Deserialize<TokenInteropMessage>(input, options)
            : (TokenInteropMessage?)S.Deserialize(input, options, info);
        Assert.NotNull(value);
        Assert.Equal("A\t<&\"", value.Id);
        Assert.Equal("café Ω😀\r<&>", value.Text);
        Assert.Equal(42, value.Count);
        Assert.True(input.CanRead);
        Assert.Equal(1, converter.Reads);
        Assert.Equal(0, converter.Writes);

        // Write a fresh literal model, not the deserialized object.
        using var output = new MemoryStream();
        var fresh = new TokenInteropMessage { Id = "A\t<&\"", Text = "café Ω😀\r<&>", Count = 42 };
        if (info is null) S.Serialize(output, fresh, options);
        else S.Serialize(output, fresh, options, info);
        Assert.True(output.CanWrite);
        Assert.Equal(1, converter.Reads);
        Assert.Equal(1, converter.Writes);
        byte[] serialized = output.ToArray();
        Assert.Equal(expected, Observe(serialized));
        // Public push-reader observation of serializer-produced bytes, not a serializer
        // backend, direct generated handler, or caller-supplied XmlReader route.
        AssertSegmentedObservation(serialized, expected);
    }

    private static Utf8XmlWriter Writer(IBufferWriter<byte> sink) =>
        new(sink, 8, 64, 8, 4096, namespaceMode: true, lexicalMode: true);

    private static void AssertSegmentedObservation(byte[] bytes, string[] expected)
    {
        // Every byte boundary includes splits inside UTF-8 scalars, references and tags.
        for (int split = 0; split <= bytes.Length; split++)
        {
            var reader = new R(namespaceAware: true, lexicalMode: true);
            var tokens = new List<R.Token>(reader.Feed(bytes.AsSpan(0, split), false, out int first));
            Assert.Equal(split, first);
            tokens.AddRange(reader.Feed(bytes.AsSpan(split), true, out int second));
            Assert.Equal(bytes.Length - split, second);
            Assert.Equal(bytes.Length, first + second);
            var events = new List<string>();
            foreach (var token in tokens)
            {
                string localName = token.Name[(token.Name.IndexOf(':') + 1)..];
                switch (token.Kind)
                {
                    case R.TokenKind.StartElement:
                        events.Add($"E|{token.NamespaceUri}|{localName}"); break;
                    case R.TokenKind.Attribute:
                        events.Add($"A|{token.NamespaceUri}|{localName}|{token.Value}"); break;
                    case R.TokenKind.Text:
                        events.Add($"Text|{token.Value}"); break;
                    case R.TokenKind.EndElement:
                        events.Add($"X|{token.NamespaceUri}|{localName}"); break;
                    case R.TokenKind.NamespaceDeclaration:
                    case R.TokenKind.XmlDeclaration:
                        break; // Namespace semantics are checked above; declaration is optional here.
                    default:
                        Assert.Fail($"Unexpected token event: {token.Kind}"); break;
                }
            }
            // Literal oracle shared with the independent System.Xml observation,
            // never derived from a token-reader run or serializer round trip.
            Assert.Equal(expected, events.ToArray());
            Assert.Throws<InvalidOperationException>(() => reader.Feed(ReadOnlySpan<byte>.Empty, true, out _));
        }
    }

    private static string[] Observe(byte[] bytes, bool requireDeclaration = false)
    {
        using var input = new MemoryStream(bytes, writable: false);
        using var reader = XmlReader.Create(input, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
            IgnoreComments = false, IgnoreProcessingInstructions = false, CloseInput = false
        });
        var events = new List<string>();
        bool declarationSeen = false;
        while (reader.Read())
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
                    string end = $"X|{reader.NamespaceURI}|{reader.LocalName}";
                    bool empty = reader.IsEmptyElement;
                    events.Add($"E|{reader.NamespaceURI}|{reader.LocalName}");
                    var attributes = new List<string>();
                    if (reader.MoveToFirstAttribute())
                    {
                        do
                        {
                            if (!string.Equals(reader.NamespaceURI, "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal))
                                attributes.Add($"A|{reader.NamespaceURI}|{reader.LocalName}|{reader.Value}");
                        } while (reader.MoveToNextAttribute());
                        reader.MoveToElement();
                    }
                    attributes.Sort(StringComparer.Ordinal);
                    events.AddRange(attributes);
                    if (empty) events.Add(end);
                    break;
                case XmlNodeType.EndElement:
                    events.Add($"X|{reader.NamespaceURI}|{reader.LocalName}"); break;
                case XmlNodeType.Text:
                case XmlNodeType.CDATA:
                case XmlNodeType.Comment:
                    events.Add($"{reader.NodeType}|{reader.Value}"); break;
                case XmlNodeType.ProcessingInstruction:
                    events.Add($"ProcessingInstruction|{reader.Name}|{reader.Value}"); break;
                case XmlNodeType.XmlDeclaration:
                    declarationSeen = true;
                    Assert.Equal("1.0", reader.GetAttribute("version"));
                    Assert.Equal("UTF-8", reader.GetAttribute("encoding"), ignoreCase: true);
                    if (requireDeclaration) Assert.Equal("no", reader.GetAttribute("standalone"));
                    break;
                default:
                    Assert.Fail($"Unexpected native event: {reader.NodeType}"); break;
            }
        }
        Assert.True(reader.EOF);
        if (requireDeclaration) Assert.True(declarationSeen, "Requested XML declaration was not observed.");
        return events.ToArray();
    }

    private sealed class OffsetConverter : XmlConverter<int>
    {
        public int Reads, Writes;
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options)
        { Reads++; return reader.ReadElementContentAsInt() - 100; }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options)
        { Writes++; writer.WriteValue(value + 100); }
    }
}

[XmlRoot("message", Namespace = "urn:wire")]
public sealed class TokenInteropMessage
{
    [XmlAttribute("id")] public string? Id { get; set; }
    [XmlElement("text", Namespace = "urn:wire"), XmlPropertyOrder(1)] public string? Text { get; set; }
    [XmlElement("count", Namespace = "urn:wire"), XmlPropertyOrder(0)] public int Count { get; set; }
}

[XmlSerializable(typeof(TokenInteropMessage))]
public partial class TokenInteropDefaultContext : XmlSerializerContext;
[XmlSerializable(typeof(TokenInteropMessage), GenerationMode = XmlSourceGenerationMode.Metadata)]
public partial class TokenInteropMetadataContext : XmlSerializerContext;

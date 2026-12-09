using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Xunit;
using S = System.Text.Xml.XmlSerializer;
using FrameworkReader = System.Xml.XmlReader;
using FrameworkReaderSettings = System.Xml.XmlReaderSettings;

namespace SystemTextXml.Tests;

public sealed class LegalXmlCharacterEmissionTests
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    internal const int DocumentLimit = 128 * 1024;

    public static IEnumerable<object[]> Routes()
    {
        foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
        foreach (string route in new[] { "reflection-string", "reflection-bytes", "metadata-string", "metadata-bytes", "handler-bytes" })
            yield return [edition, route];
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public void Every_legal_scalar_is_emitted_with_exact_wire_and_independent_value_readback(Xml10Edition edition, string route)
    {
        var options = new XmlSerializerOptions { XmlEdition = edition, MaxDepth = 2 };
        bool handler = string.Equals(route, "handler-bytes", StringComparison.Ordinal);
        bool useString = route.EndsWith("-string", StringComparison.Ordinal);
        XmlSerializerContext? context = null;
        XmlTypeInfo<LegalCharElementModel>? observed = null;
        int calls = 0;
        if (handler)
        {
            var generated = new LegalCharDefaultContext(options).LegalCharElementModel;
            Assert.NotNull(generated.SerializeHandler);
            // Count the actual generated handler, rather than inferring dispatch from context presence.
            observed = new XmlTypeInfo<LegalCharElementModel>(generated.RootName.Name, () => new(),
                generated.Properties, generated.RootName.Namespace, (writer, payload) =>
                {
                    calls++;
                    generated.SerializeHandler!(writer, payload);
                });
        }
        else if (route.StartsWith("metadata-", StringComparison.Ordinal))
        {
            context = new LegalCharMetadataContext(options);
            Assert.Same(options, context.Options);
            var metadata = Assert.IsType<XmlTypeInfo<LegalCharTextModel>>(context.GetTypeInfo(typeof(LegalCharTextModel)));
            Assert.Null(metadata.SerializeHandler);
        }

        int blocks = 0, scalars = 0, units = 0;
        foreach (string value in LegalXmlCharacterCoverageTests.Blocks())
        {
            int count = 0;
            foreach (Rune rune in value.EnumerateRunes()) count++;
            Assert.InRange(count, 1, 4096);
            scalars += count;
            units += value.Length;
            Check(value);
            blocks++;
        }
        Assert.Equal(272, blocks);
        Assert.Equal(1_112_033, scalars);
        Assert.Equal(2_160_609, units);
        // Ascending distinct scalars do not exercise adjacent CRLF or repeated CR.
        Check("\r\n\r\t\n&<>\"'");
        Assert.Equal(handler ? blocks + 1 : 0, calls);
        Assert.True(options.IsReadOnly);
        Assert.Equal(edition, options.XmlEdition);

        void Check(string value)
        {
            string text = EscapeText(value);
            string expected = handler
                ? "<scalar><value>" + text + "</value></scalar>"
                : "<scalar a=\"" + EscapeAttribute(value) + "\">" + text + "</scalar>";
            var settings = new FrameworkReaderSettings
            {
                DtdProcessing = System.Xml.DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = DocumentLimit,
                CloseInput = true
            };
            int before = calls;
            if (useString)
            {
                var model = new LegalCharTextModel { Attribute = value, Text = value };
                string actual = context is null ? S.Serialize(model, options) : S.Serialize(model, context);
                Assert.Equal(expected, actual);
                Assert.True(Utf8.GetByteCount(actual) <= DocumentLimit);
                using var peer = FrameworkReader.Create(new StringReader(actual), settings);
                CheckPeer(peer, value, false);
            }
            else
            {
                byte[] actual;
                if (handler)
                    actual = S.SerializeToUtf8Bytes(new LegalCharElementModel { Value = value }, options, observed!);
                else
                {
                    var model = new LegalCharTextModel { Attribute = value, Text = value };
                    actual = context is null ? S.SerializeToUtf8Bytes(model, options) : S.SerializeToUtf8Bytes(model, context);
                }
                Assert.Equal(Utf8.GetBytes(expected), actual);
                Assert.True(actual.Length <= DocumentLimit);
                using var peer = FrameworkReader.Create(new MemoryStream(actual, writable: false), settings);
                CheckPeer(peer, value, handler);
            }
            Assert.Equal(before + (handler ? 1 : 0), calls);
        }
    }

    // Independently authored ordinary compact XML wire projection. Unlike literal input,
    // the serializer must preserve the caller's logical CR, LF and tab values.
    internal static string EscapeText(string value) => value.Replace("&", "&amp;", StringComparison.Ordinal)
        .Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal)
        .Replace("\r", "&#xD;", StringComparison.Ordinal);

    internal static string EscapeAttribute(string value) => EscapeText(value)
        .Replace("\n", "&#xA;", StringComparison.Ordinal).Replace("\t", "&#x9;", StringComparison.Ordinal)
        .Replace("\"", "&quot;", StringComparison.Ordinal);

    internal static void CheckPeer(FrameworkReader reader, string value, bool element)
    {
        Assert.Equal(System.Xml.XmlNodeType.Element, reader.MoveToContent());
        Assert.Equal("scalar", reader.Name);
        if (element)
        {
            Assert.Equal(0, reader.AttributeCount);
            reader.ReadStartElement("scalar", "");
            Assert.Equal(value, reader.ReadElementContentAsString("value", ""));
            reader.ReadEndElement();
        }
        else
        {
            Assert.Equal(1, reader.AttributeCount);
            Assert.Equal(value, reader.GetAttribute("a"));
            Assert.Equal(value, reader.ReadElementContentAsString("scalar", ""));
        }
        Assert.False(reader.Read());
        Assert.True(reader.EOF);
    }
}

[XmlRoot("scalar")]
public sealed class LegalCharTextModel
{
    [XmlAttribute("a")] public string Attribute { get; set; } = "";
    [XmlText] public string Text { get; set; } = "";
}

[XmlRoot("scalar")]
public sealed class LegalCharElementModel
{
    [XmlElement("value")] public string Value { get; set; } = "";
}

[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(LegalCharTextModel))]
public partial class LegalCharMetadataContext : XmlSerializerContext;

[XmlSerializable(typeof(LegalCharElementModel))]
public partial class LegalCharDefaultContext : XmlSerializerContext;

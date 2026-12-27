using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using S = CoreXml.XmlSerializer;
using FrameworkReader = System.Xml.XmlReader;
using FrameworkReaderSettings = System.Xml.XmlReaderSettings;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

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
    [TestCaseSource(nameof(Routes))]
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
            generated.SerializeHandler.ShouldNotBeNull();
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
            context.Options.ShouldBeSameAs(options);
            var metadata = context.GetTypeInfo(typeof(LegalCharTextModel)).ShouldBeOfType<XmlTypeInfo<LegalCharTextModel>>();
            metadata.SerializeHandler.ShouldBeNull();
        }

        int blocks = 0, scalars = 0, units = 0;
        foreach (string value in LegalXmlCharacterCoverageTests.Blocks())
        {
            int count = 0;
            foreach (Rune rune in value.EnumerateRunes()) count++;
            count.ShouldBeInRange(1,4096);
            scalars += count;
            units += value.Length;
            Check(value);
            blocks++;
        }
        blocks.ShouldBe(272);
        scalars.ShouldBe(1_112_033);
        units.ShouldBe(2_160_609);
        // Ascending distinct scalars do not exercise adjacent CRLF or repeated CR.
        Check("\r\n\r\t\n&<>\"'");
        calls.ShouldBe(handler ? blocks + 1 : 0);
        options.IsReadOnly.ShouldBeTrue();
        options.XmlEdition.ShouldBe(edition);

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
                actual.ShouldBe(expected);
                (Utf8.GetByteCount(actual) <= DocumentLimit).ShouldBeTrue();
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
                actual.ShouldBe(Utf8.GetBytes(expected));
                (actual.Length <= DocumentLimit).ShouldBeTrue();
                using var peer = FrameworkReader.Create(new MemoryStream(actual, writable: false), settings);
                CheckPeer(peer, value, handler);
            }
            calls.ShouldBe(before + (handler ? 1 : 0));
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
        reader.MoveToContent().ShouldBe(System.Xml.XmlNodeType.Element);
        reader.Name.ShouldBe("scalar");
        if (element)
        {
            reader.AttributeCount.ShouldBe(0);
            reader.ReadStartElement("scalar", "");
            reader.ReadElementContentAsString("value", "").ShouldBe(value);
            reader.ReadEndElement();
        }
        else
        {
            reader.AttributeCount.ShouldBe(1);
            reader.GetAttribute("a").ShouldBe(value);
            reader.ReadElementContentAsString("scalar", "").ShouldBe(value);
        }
        reader.Read().ShouldBeFalse();
        reader.EOF.ShouldBeTrue();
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

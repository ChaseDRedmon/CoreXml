using System.Text.Xml;
using XmlConformance;
using Xunit;
using static SystemTextXml.Tests.P3InternalDtdValidationTests;

namespace SystemTextXml.Tests;

public sealed class PositiveOriginalAttributeTests
{
    [CorpusFact, Trait("Category", "Corpus")]
    public void Original_fixed_default_and_equal_explicit_attribute_preserve_provenance()
    {
        byte[] original = ReadOriginal(new DtdCasePin("o-p60pass1", "valid", "XML 1.0 §3.3.2",
            new DtdFilePin("xmlconf/oasis/p60pass1.xml",
                "26067e90012a0cea6b5c84fdeda1bb3617b37c14652e61a4d1b28ae3dee055e2", 302), []));

        // Both c elements receive the same logical value, but only the omitted one is a default.
        AssertDelivery(original,
            new("doc", false, []),
            new("c", true, [new("att", "value", true)]),
            new("c", true, [new("att", "value", false)]));
    }

    [CorpusFact, Trait("Category", "Corpus")]
    public void Original_explicit_tokenized_attribute_delivers_normalized_value()
    {
        byte[] original = ReadOriginal(new DtdCasePin("valid-sa-058", "valid", "XML 1.0 §3.3.3",
            new DtdFilePin("xmlconf/xmltest/valid/sa/058.xml",
                "39bbe31e5a853122a02f4913b87e636c92b26427b953d195b4311def1f615cfe", 111), []));

        // XML 1.0 non-CDATA attribute normalization: collapse and trim literal whitespace.
        AssertDelivery(original, new Element("doc", false, [new("a1", "1 2", false)]));
    }

    private static void AssertDelivery(byte[] original, params Element[] expected)
    {
        foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
        foreach (bool eventReader in new[] { false, true })
        foreach (int chunk in new[] { int.MaxValue, 1 })
        {
            using var stream = new BorrowedStream(original, chunk);
            var options = new XmlSerializerOptions { XmlEdition = edition, AllowDtd = true };
            using (var reader = eventReader ? options.CreateEventReader(stream) : options.CreateReader(stream))
            {
                Assert.True(options.IsReadOnly);
                var settings = Assert.IsType<CoreXmlReaderSettings>(reader.Settings);
                Assert.Equal(edition, settings.XmlEdition);
                Assert.Equal(eventReader, settings.EventObservation);
                Assert.True(settings.AllowDtd);
                Assert.False(settings.CloseInput);
                int elements = 0;
                var ends = new List<string>();
                while (reader.Read())
                {
                    if (reader.NodeType == CoreXmlNodeType.EndElement)
                        ends.Add(reader.Name);
                    if (reader.NodeType != CoreXmlNodeType.Element)
                        continue;

                    Assert.True(elements < expected.Length, $"Unexpected element on {edition}/{eventReader}/{chunk}");
                    Element element = expected[elements++];
                    Assert.Equal(element.Name, reader.Name);
                    Assert.Equal(element.Name, reader.LocalName);
                    Assert.Equal("", reader.Prefix);
                    Assert.Equal("", reader.NamespaceURI);
                    Assert.Equal(element.Empty, reader.IsEmptyElement);
                    Assert.Equal(element.Attributes.Length, reader.AttributeCount);
                    if (element.Attributes.Length == 0)
                        Assert.False(reader.MoveToFirstAttribute());
                    for (int i = 0; i < element.Attributes.Length; i++)
                    {
                        Attribute attribute = element.Attributes[i];
                        Assert.Equal(attribute.Value, reader.GetAttribute(i));
                        Assert.Equal(attribute.Value, reader.GetAttribute(attribute.Name));
                        Assert.True(reader.MoveToAttribute(attribute.Name));
                        Assert.Equal(CoreXmlNodeType.Attribute, reader.NodeType);
                        Assert.Equal(attribute.Name, reader.Name);
                        Assert.Equal(attribute.Name, reader.LocalName);
                        Assert.Equal("", reader.Prefix);
                        Assert.Equal("", reader.NamespaceURI);
                        Assert.Equal(attribute.Value, reader.Value);
                        Assert.Equal(attribute.IsDefault, reader.IsDefault);
                        Assert.True(reader.ReadAttributeValue());
                        Assert.Equal(CoreXmlNodeType.Text, reader.NodeType);
                        Assert.Equal(attribute.Value, reader.Value);
                        Assert.False(reader.ReadAttributeValue());
                        Assert.True(reader.MoveToElement());
                        Assert.Equal(CoreXmlNodeType.Element, reader.NodeType);
                        Assert.Equal(element.Name, reader.Name);
                    }
                }
                Assert.Equal(expected.Length, elements);
                Assert.Equal(new[] { "doc" }, ends, StringComparer.Ordinal);
                Assert.True(reader.EOF);
                Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
                Assert.False(reader.Read());
                Assert.False(reader.Read());
                reader.Close();
                Assert.Equal(CoreXmlReadState.Closed, reader.ReadState);
            }
            Assert.Equal(0, stream.Disposals);
            Assert.True(stream.CanRead);
            Assert.True(stream.Reads > 0);
            if (chunk == 1) Assert.True(stream.Reads > 1);
            Assert.Equal(-1, stream.ReadByte());
        }
    }

    private sealed record Element(string Name, bool Empty, Attribute[] Attributes);
    private sealed record Attribute(string Name, string Value, bool IsDefault);
}

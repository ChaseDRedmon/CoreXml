using CoreXml;
using XmlConformance;
using static CoreXml.Tests.P3InternalDtdValidationTests;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class PositiveOriginalAttributeTests
{
    [CorpusFact, Category("Corpus")]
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

    [CorpusFact, Category("Corpus")]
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
                options.IsReadOnly.ShouldBeTrue();
                var settings = reader.Settings.ShouldBeOfType<CoreXmlReaderSettings>();
                settings.XmlEdition.ShouldBe(edition);
                settings.EventObservation.ShouldBe(eventReader);
                settings.AllowDtd.ShouldBeTrue();
                settings.CloseInput.ShouldBeFalse();
                int elements = 0;
                var ends = new List<string>();
                while (reader.Read())
                {
                    if (reader.NodeType == CoreXmlNodeType.EndElement)
                        ends.Add(reader.Name);
                    if (reader.NodeType != CoreXmlNodeType.Element)
                        continue;

                    (elements < expected.Length).ShouldBeTrue($"Unexpected element on {edition}/{eventReader}/{chunk}");
                    Element element = expected[elements++];
                    reader.Name.ShouldBe(element.Name);
                    reader.LocalName.ShouldBe(element.Name);
                    reader.Prefix.ShouldBe("");
                    reader.NamespaceURI.ShouldBe("");
                    reader.IsEmptyElement.ShouldBe(element.Empty);
                    reader.AttributeCount.ShouldBe(element.Attributes.Length);
                    if (element.Attributes.Length == 0)
                        reader.MoveToFirstAttribute().ShouldBeFalse();
                    for (int i = 0; i < element.Attributes.Length; i++)
                    {
                        Attribute attribute = element.Attributes[i];
                        reader.GetAttribute(i).ShouldBe(attribute.Value);
                        reader.GetAttribute(attribute.Name).ShouldBe(attribute.Value);
                        reader.MoveToAttribute(attribute.Name).ShouldBeTrue();
                        reader.NodeType.ShouldBe(CoreXmlNodeType.Attribute);
                        reader.Name.ShouldBe(attribute.Name);
                        reader.LocalName.ShouldBe(attribute.Name);
                        reader.Prefix.ShouldBe("");
                        reader.NamespaceURI.ShouldBe("");
                        reader.Value.ShouldBe(attribute.Value);
                        reader.IsDefault.ShouldBe(attribute.IsDefault);
                        reader.ReadAttributeValue().ShouldBeTrue();
                        reader.NodeType.ShouldBe(CoreXmlNodeType.Text);
                        reader.Value.ShouldBe(attribute.Value);
                        reader.ReadAttributeValue().ShouldBeFalse();
                        reader.MoveToElement().ShouldBeTrue();
                        reader.NodeType.ShouldBe(CoreXmlNodeType.Element);
                        reader.Name.ShouldBe(element.Name);
                    }
                }
                elements.ShouldBe(expected.Length);
                (ends).ToArray().ShouldBe((new[] { "doc" }).ToArray());
                reader.EOF.ShouldBeTrue();
                reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
                reader.Read().ShouldBeFalse();
                reader.Read().ShouldBeFalse();
                reader.Close();
                reader.ReadState.ShouldBe(CoreXmlReadState.Closed);
            }
            stream.Disposals.ShouldBe(0);
            stream.CanRead.ShouldBeTrue();
            (stream.Reads > 0).ShouldBeTrue();
            if (chunk == 1) (stream.Reads > 1).ShouldBeTrue();
            stream.ReadByte().ShouldBe(-1);
        }
    }

    private sealed record Element(string Name, bool Empty, Attribute[] Attributes);
    private sealed record Attribute(string Name, string Value, bool IsDefault);
}

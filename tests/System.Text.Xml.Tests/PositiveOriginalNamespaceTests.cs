using System.Text;
using System.Text.Xml;
using XmlConformance;
using Xunit;
using static SystemTextXml.Tests.P3InternalDtdValidationTests;

namespace SystemTextXml.Tests;

public sealed class PositiveOriginalNamespaceTests
{
    private const string XmlNamespace = "http://www.w3.org/XML/1998/namespace";
    private const string XmlnsNamespace = "http://www.w3.org/2000/xmlns/";
    private static readonly (string Prefix, string Uri)[] Bindings =
    [
        ("a", "http://example.org/wine"),
        ("b", "http://Example.org/wine"),
        ("c", "http://example.org/Wine")
    ];

    [CorpusFact, Trait("Category", "Corpus")]
    public void Original_case_distinct_namespace_uris_preserve_expanded_attribute_identity()
    {
        byte[] original = ReadOriginal(new DtdCasePin("rmt-ns10-007", "valid", "Namespaces in XML 1.0 Third Edition §2.3",
            new DtdFilePin("xmlconf/eduni/namespaces/1.0/007.xml",
                "f3541e84b6a28dc9f22ab5fbe784699f37b55e16789893017011078db357deb6", 529), []));
        string decoded = new UTF8Encoding(false, true).GetString(original);
        // URI equality is string equality, not URI normalization. All three attributes have local name attr.
        Attribute[] declarations =
        [
            new("xmlns:a", "a", "xmlns", XmlnsNamespace, Bindings[0].Uri),
            new("xmlns:b", "b", "xmlns", XmlnsNamespace, Bindings[1].Uri),
            new("xmlns:c", "c", "xmlns", XmlnsNamespace, Bindings[2].Uri)
        ];
        Attribute[] attributes =
        [
            new("a:attr", "attr", "a", Bindings[0].Uri, "1"),
            new("b:attr", "attr", "b", Bindings[1].Uri, "2"),
            new("c:attr", "attr", "c", Bindings[2].Uri, "3")
        ];
        Node[] expected =
        [
            new(CoreXmlNodeType.Element, 0, "foo", "foo", "", "", "", false),
            new(CoreXmlNodeType.Whitespace, 1, "", "", "", "", "\n\n", false),
            new(CoreXmlNodeType.Element, 1, "bar", "bar", "", "", "", true),
            new(CoreXmlNodeType.Whitespace, 1, "", "", "", "", "\n\n", false),
            new(CoreXmlNodeType.EndElement, 0, "foo", "foo", "", "", "", false)
        ];

        foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
        foreach (bool eventReader in new[] { false, true })
        foreach (int route in new[] { 0, 1, 2 })
        {
            bool useText = route == 2;
            using var stream = new BorrowedStream(original, route == 1 ? 3 : int.MaxValue, seekable: route != 1);
            using var text = new BorrowedText(decoded);
            var options = new XmlSerializerOptions { XmlEdition = edition, AllowDtd = true };
            using (var reader = useText
                ? (eventReader ? options.CreateEventReader(text) : options.CreateReader(text))
                : (eventReader ? options.CreateEventReader(stream) : options.CreateReader(stream)))
            {
                Assert.True(options.IsReadOnly);
                var settings = Assert.IsType<CoreXmlReaderSettings>(reader.Settings);
                Assert.Equal(edition, settings.XmlEdition);
                Assert.Equal(eventReader, settings.EventObservation);
                Assert.True(settings.AllowDtd);
                Assert.False(settings.CloseInput);
                var actual = new List<Node>();
                int documentTypes = 0;
                bool insideRoot = false;
                while (reader.Read())
                {
                    if (reader.NodeType == CoreXmlNodeType.DocumentType)
                    {
                        Assert.Equal("foo", reader.Name);
                        documentTypes++;
                    }
                    if (reader.NodeType == CoreXmlNodeType.Element)
                        insideRoot = true;
                    if (!insideRoot)
                        continue;

                    actual.Add(Snapshot(reader));
                    AssertBindings(reader);
                    if (reader.NodeType == CoreXmlNodeType.Element)
                        AssertAttributes(reader, string.Equals(reader.Name, "foo", StringComparison.Ordinal) ? declarations : attributes);
                    if (reader.NodeType == CoreXmlNodeType.EndElement && reader.Depth == 0)
                        insideRoot = false;
                }
                Assert.Equal(1, documentTypes);
                Assert.Equal(expected, actual);
                Assert.False(insideRoot);
                Assert.True(reader.EOF);
                Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
                Assert.False(reader.Read());
                Assert.False(reader.Read());
                reader.Close();
                Assert.Equal(CoreXmlReadState.Closed, reader.ReadState);
            }
            Assert.Equal(0, stream.Disposals);
            Assert.Equal(0, text.Disposals);
            Assert.True(stream.CanRead);
            if (useText)
            {
                Assert.True(text.Reads > 0);
                Assert.Equal(0, stream.Reads);
                Assert.Equal(-1, text.Peek());
            }
            else
            {
                Assert.True(stream.Reads > 0);
                Assert.Equal(0, text.Reads);
                Assert.Equal(route != 1, stream.CanSeek);
                if (route == 1) Assert.True(stream.Reads > 1);
                Assert.Equal(-1, stream.ReadByte());
            }
        }
    }

    private static void AssertAttributes(CoreXmlReader reader, Attribute[] expected)
    {
        Node owner = Snapshot(reader);
        Assert.Equal(expected.Length, reader.AttributeCount);
        for (int i = 0; i < expected.Length; i++)
        {
            Attribute attribute = expected[i];
            Assert.Equal(attribute.Value, reader.GetAttribute(i));
            Assert.Equal(attribute.Value, reader.GetAttribute(attribute.Name));
            Assert.Equal(attribute.Value, reader.GetAttribute(attribute.Local, attribute.Namespace));
            Assert.Equal(owner, Snapshot(reader));
            Node cursor = new(CoreXmlNodeType.Attribute, owner.Depth + 1, attribute.Name,
                attribute.Local, attribute.Prefix, attribute.Namespace, attribute.Value, false);
            reader.MoveToAttribute(i);
            Assert.Equal(cursor, Snapshot(reader));
            Assert.True(reader.MoveToAttribute(attribute.Name));
            Assert.Equal(cursor, Snapshot(reader));
            Assert.True(reader.MoveToAttribute(attribute.Local, attribute.Namespace));
            Assert.Equal(cursor, Snapshot(reader));
            Assert.False(reader.IsDefault);
            AssertBindings(reader);
            Assert.True(reader.ReadAttributeValue());
            Assert.Equal(CoreXmlNodeType.Text, reader.NodeType);
            Assert.Equal(attribute.Value, reader.Value);
            AssertBindings(reader);
            Assert.False(reader.ReadAttributeValue());
            Assert.True(reader.MoveToElement());
            Assert.Equal(owner, Snapshot(reader));
            AssertBindings(reader);
        }
    }

    private static void AssertBindings(CoreXmlReader reader)
    {
        Node before = Snapshot(reader);
        foreach (var (prefix, uri) in Bindings)
        {
            Assert.Equal(uri, reader.LookupNamespace(prefix));
            Assert.Equal(prefix, reader.LookupPrefix(uri));
        }
        Assert.Equal("", reader.LookupNamespace(""));
        Assert.Equal(XmlNamespace, reader.LookupNamespace("xml"));
        Assert.Equal(XmlnsNamespace, reader.LookupNamespace("xmlns"));
        Assert.Equal(before, Snapshot(reader));
    }

    private static Node Snapshot(CoreXmlReader reader) => new(reader.NodeType, reader.Depth, reader.Name,
        reader.LocalName, reader.Prefix, reader.NamespaceURI, reader.Value, reader.IsEmptyElement);

    private sealed record Attribute(string Name, string Local, string Prefix, string Namespace, string Value);
    private sealed record Node(CoreXmlNodeType Type, int Depth, string Name, string Local, string Prefix,
        string Namespace, string Value, bool Empty);
}

using System.Text;
using CoreXml;
using XmlConformance;
using static CoreXml.Tests.P3InternalDtdValidationTests;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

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

    [CorpusFact, Category("Corpus")]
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
                options.IsReadOnly.ShouldBeTrue();
                var settings = reader.Settings.ShouldBeOfType<CoreXmlReaderSettings>();
                settings.XmlEdition.ShouldBe(edition);
                settings.EventObservation.ShouldBe(eventReader);
                settings.AllowDtd.ShouldBeTrue();
                settings.CloseInput.ShouldBeFalse();
                var actual = new List<Node>();
                int documentTypes = 0;
                bool insideRoot = false;
                while (reader.Read())
                {
                    if (reader.NodeType == CoreXmlNodeType.DocumentType)
                    {
                        reader.Name.ShouldBe("foo");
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
                documentTypes.ShouldBe(1);
                actual.ShouldBe(expected);
                insideRoot.ShouldBeFalse();
                reader.EOF.ShouldBeTrue();
                reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
                reader.Read().ShouldBeFalse();
                reader.Read().ShouldBeFalse();
                reader.Close();
                reader.ReadState.ShouldBe(CoreXmlReadState.Closed);
            }
            stream.Disposals.ShouldBe(0);
            text.Disposals.ShouldBe(0);
            stream.CanRead.ShouldBeTrue();
            if (useText)
            {
                (text.Reads > 0).ShouldBeTrue();
                stream.Reads.ShouldBe(0);
                text.Peek().ShouldBe(-1);
            }
            else
            {
                (stream.Reads > 0).ShouldBeTrue();
                text.Reads.ShouldBe(0);
                stream.CanSeek.ShouldBe(route != 1);
                if (route == 1) (stream.Reads > 1).ShouldBeTrue();
                stream.ReadByte().ShouldBe(-1);
            }
        }
    }

    private static void AssertAttributes(CoreXmlReader reader, Attribute[] expected)
    {
        Node owner = Snapshot(reader);
        reader.AttributeCount.ShouldBe(expected.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            Attribute attribute = expected[i];
            reader.GetAttribute(i).ShouldBe(attribute.Value);
            reader.GetAttribute(attribute.Name).ShouldBe(attribute.Value);
            reader.GetAttribute(attribute.Local, attribute.Namespace).ShouldBe(attribute.Value);
            Snapshot(reader).ShouldBe(owner);
            Node cursor = new(CoreXmlNodeType.Attribute, owner.Depth + 1, attribute.Name,
                attribute.Local, attribute.Prefix, attribute.Namespace, attribute.Value, false);
            reader.MoveToAttribute(i);
            Snapshot(reader).ShouldBe(cursor);
            reader.MoveToAttribute(attribute.Name).ShouldBeTrue();
            Snapshot(reader).ShouldBe(cursor);
            reader.MoveToAttribute(attribute.Local, attribute.Namespace).ShouldBeTrue();
            Snapshot(reader).ShouldBe(cursor);
            reader.IsDefault.ShouldBeFalse();
            AssertBindings(reader);
            reader.ReadAttributeValue().ShouldBeTrue();
            reader.NodeType.ShouldBe(CoreXmlNodeType.Text);
            reader.Value.ShouldBe(attribute.Value);
            AssertBindings(reader);
            reader.ReadAttributeValue().ShouldBeFalse();
            reader.MoveToElement().ShouldBeTrue();
            Snapshot(reader).ShouldBe(owner);
            AssertBindings(reader);
        }
    }

    private static void AssertBindings(CoreXmlReader reader)
    {
        Node before = Snapshot(reader);
        foreach (var (prefix, uri) in Bindings)
        {
            reader.LookupNamespace(prefix).ShouldBe(uri);
            reader.LookupPrefix(uri).ShouldBe(prefix);
        }
        reader.LookupNamespace("").ShouldBe("");
        reader.LookupNamespace("xml").ShouldBe(XmlNamespace);
        reader.LookupNamespace("xmlns").ShouldBe(XmlnsNamespace);
        Snapshot(reader).ShouldBe(before);
    }

    private static Node Snapshot(CoreXmlReader reader) => new(reader.NodeType, reader.Depth, reader.Name,
        reader.LocalName, reader.Prefix, reader.NamespaceURI, reader.Value, reader.IsEmptyElement);

    private sealed record Attribute(string Name, string Local, string Prefix, string Namespace, string Value);
    private sealed record Node(CoreXmlNodeType Type, int Depth, string Name, string Local, string Prefix,
        string Namespace, string Value, bool Empty);
}

using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Xunit;
using static SystemTextXml.Tests.P3InternalDtdValidationTests;
using CoreWriter = System.Text.Xml.Internal.Writer.FifthEditionXmlWriter;

namespace SystemTextXml.Tests;

public sealed class PositiveQNameRoleTests
{
    private const string Uri = "urn:name";
    private const string XmlnsUri = "http://www.w3.org/2000/xmlns/";
    private const int CharacterLimit = 524288;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static IEnumerable<object[]> ReaderRoutes() => PositiveNCNameDeliveryTests.Routes();

    [Theory]
    [MemberData(nameof(ReaderRoutes))]
    public void Every_admitted_name_scalar_is_delivered_in_positive_QName_roles(
        Xml10Edition edition, bool eventReader, bool decoded)
    {
        var options = new XmlSerializerOptions { XmlEdition = edition, MaxDepth = 2, MaxCharactersInDocument = CharacterLimit };
        int documents = 0, children = 0;
        foreach (string[] names in PositiveNCNameDeliveryTests.NameBlocks(edition))
        {
            string document = Wire(names, writer: false);
            byte[] bytes = Utf8.GetBytes(document);
            Assert.True(bytes.Length <= 552967);
            using var stream = new BorrowedStream(bytes);
            using var text = new BorrowedText(document);
            using (var reader = decoded
                ? (eventReader ? options.CreateEventReader(text) : options.CreateReader(text))
                : (eventReader ? options.CreateEventReader(stream) : options.CreateReader(stream)))
            {
                var settings = Assert.IsType<CoreXmlReaderSettings>(reader.Settings);
                Assert.True(options.IsReadOnly);
                Assert.Equal(edition, settings.XmlEdition);
                Assert.Equal(eventReader, settings.EventObservation);
                Assert.False(settings.AllowDtd);
                Assert.False(settings.CloseInput);
                CheckNode(reader, CoreXmlNodeType.Element, 0, "r", "", "r", "", 0);
                Assert.Null(reader.LookupPrefix(Uri));
                foreach (string name in names)
                {
                    // First vary only the prefix; second vary only the local name.
                    CheckChild(reader, name, "root", "value", "p");
                    CheckChild(reader, "p", name, name, name);
                }
                CheckNode(reader, CoreXmlNodeType.EndElement, 0, "r", "", "r", "", 0);
                Assert.Null(reader.LookupNamespace("p"));
                Assert.Null(reader.LookupNamespace(names[^1]));
                Assert.Null(reader.LookupPrefix(Uri));
                Assert.False(reader.Read());
                Assert.True(reader.EOF);
                Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
                Assert.False(reader.Read());
            }
            Assert.Equal(0, stream.Disposals);
            Assert.Equal(0, text.Disposals);
            if (decoded)
            {
                Assert.True(text.Reads > 0);
                Assert.Equal(0, stream.Reads);
                Assert.Equal(-1, text.Peek());
            }
            else
            {
                Assert.True(stream.CanRead);
                Assert.True(stream.Reads > 0);
                Assert.Equal(0, text.Reads);
                Assert.Equal(-1, stream.ReadByte());
            }
            children += names.Length * 2;
            documents++;
        }
        AssertCounts(edition, documents, children);
    }

    [Theory]
    [InlineData(Xml10Edition.Fourth, false)]
    [InlineData(Xml10Edition.Fourth, true)]
    [InlineData(Xml10Edition.Fifth, false)]
    [InlineData(Xml10Edition.Fifth, true)]
    public void Every_admitted_name_scalar_is_emitted_in_positive_QName_roles(Xml10Edition edition, bool bytes)
    {
        var options = new XmlSerializerOptions { XmlEdition = edition, MaxDepth = 2 };
        var converter = new QNameBlockConverter(options, edition);
        options.Converters.Add(converter);
        var info = new XmlTypeInfo<string[]>("r", null, []);
        int documents = 0, children = 0;
        foreach (string[] names in PositiveNCNameDeliveryTests.NameBlocks(edition))
        {
            string expected = Wire(names, writer: true);
            Assert.True(Utf8.GetByteCount(expected) <= 552967);
            if (bytes)
                Assert.Equal(Utf8.GetBytes(expected), XmlSerializer.SerializeToUtf8Bytes(names, options, info));
            else
                Assert.Equal(expected, XmlSerializer.Serialize(names, options, info));
            documents++;
            children += names.Length * 2;
            Assert.Equal(documents, converter.Calls);
            Assert.Equal(children, converter.Children);
        }
        AssertCounts(edition, documents, children);
        Assert.True(options.IsReadOnly);
        Assert.Same(converter, Assert.Single(options.Converters));
    }

    // Independent literal templates. Explicit declarations retain call order;
    // the writer's pending automatic declaration follows the ordinary attribute.
    private static string Wire(string[] names, bool writer)
    {
        Assert.InRange(names.Length, 1, 4096);
        var xml = new StringBuilder(438279).Append("<r>");
        foreach (string name in names)
        {
            xml.Append(System.Globalization.CultureInfo.InvariantCulture, $"<{name}:root xmlns:{name}=\"urn:name\" {name}:value=\"7\"></{name}:root>");
            if (writer)
                xml.Append(System.Globalization.CultureInfo.InvariantCulture, $"<p:{name} p:{name}=\"7\" xmlns:p=\"urn:name\"></p:{name}>");
            else
                xml.Append(System.Globalization.CultureInfo.InvariantCulture, $"<p:{name} xmlns:p=\"urn:name\" p:{name}=\"7\"></p:{name}>");
        }
        xml.Append("</r>");
        Assert.True(xml.Length <= 438279);
        return xml.ToString();
    }

    private static void AssertCounts(Xml10Edition edition, int documents, int children)
    {
        bool fourth = edition == Xml10Edition.Fourth;
        Assert.Equal(fourth ? 9 : 238, documents);
        Assert.Equal(fourth ? 70242 : 1943264, children);
    }

    private static void CheckChild(CoreXmlReader reader, string prefix, string local, string attributeLocal, string absentPrefix)
    {
        string qualified = prefix + ":" + local;
        CheckNode(reader, CoreXmlNodeType.Element, 1, qualified, prefix, local, Uri, 2);
        AssertBindings(reader, prefix, absentPrefix);
        CheckAttribute(reader, 0, "xmlns:" + prefix, "xmlns", prefix, XmlnsUri, Uri);
        CheckAttribute(reader, 1, prefix + ":" + attributeLocal, prefix, attributeLocal, Uri, "7");
        AssertBindings(reader, prefix, absentPrefix);
        CheckNode(reader, CoreXmlNodeType.EndElement, 1, qualified, prefix, local, Uri, 0);
        AssertBindings(reader, prefix, absentPrefix);
    }

    private static void AssertBindings(CoreXmlReader reader, string prefix, string absentPrefix)
    {
        Assert.Equal(Uri, reader.LookupNamespace(prefix));
        Assert.Equal(prefix, reader.LookupPrefix(Uri));
        Assert.Null(reader.LookupNamespace(absentPrefix));
        Assert.Equal("", reader.LookupNamespace(""));
    }

    private static void CheckAttribute(CoreXmlReader reader, int index, string name, string prefix, string local, string ns, string value)
    {
        var owner = Snapshot(reader);
        Assert.Equal(value, reader.GetAttribute(index));
        Assert.Equal(value, reader.GetAttribute(name));
        Assert.Equal(value, reader.GetAttribute(local, ns));
        Assert.Equal(owner, Snapshot(reader));
        reader.MoveToAttribute(index);
        Assert.Equal((CoreXmlNodeType.Attribute, 2, name, prefix, local, ns, value, false), Snapshot(reader));
        Assert.False(reader.IsDefault);
        Assert.True(reader.MoveToElement());
        Assert.Equal(owner, Snapshot(reader));
    }

    private static void CheckNode(CoreXmlReader reader, CoreXmlNodeType type, int depth, string name,
        string prefix, string local, string ns, int attributes)
    {
        Assert.True(reader.Read());
        Assert.Equal((type, depth, name, prefix, local, ns, "", false), Snapshot(reader));
        Assert.Equal(attributes, reader.AttributeCount);
    }

    private static (CoreXmlNodeType Type, int Depth, string Name, string Prefix, string Local, string Namespace, string Value, bool Empty)
        Snapshot(CoreXmlReader reader) => (reader.NodeType, reader.Depth, reader.Name, reader.Prefix,
            reader.LocalName, reader.NamespaceURI, reader.Value, reader.IsEmptyElement);

    private sealed class QNameBlockConverter(XmlSerializerOptions expected, Xml10Edition edition) : XmlConverter<string[]>
    {
        internal int Calls { get; private set; }
        internal int Children { get; private set; }
        public override string[] Read(CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();

        public override void Write(CoreXmlWriter writer, string[] value, XmlSerializerOptions options)
        {
            Calls++;
            Assert.Same(expected, options);
            Assert.True(options.IsReadOnly);
            Assert.Equal(edition, options.XmlEdition);
            Assert.IsType<CoreWriter>(writer);
            Assert.Equal(CoreXmlWriteState.Element, writer.WriteState);
            var settings = Assert.IsType<CoreXmlWriterSettings>(writer.Settings);
            Assert.Equal(edition, settings.XmlEdition);
            Assert.False(settings.CloseOutput);
            Assert.Null(writer.LookupPrefix(Uri));
            foreach (string name in value)
            {
                writer.WriteStartElement(name, "root", Uri);
                writer.WriteAttributeString("xmlns", name, XmlnsUri, Uri);
                writer.WriteAttributeString(name, "value", Uri, "7");
                Assert.Equal(name, writer.LookupPrefix(Uri));
                writer.WriteFullEndElement();
                Assert.Null(writer.LookupPrefix(Uri));
                Children++;

                writer.WriteStartElement("p", name, Uri);
                writer.WriteAttributeString("p", name, Uri, "7");
                Assert.Equal("p", writer.LookupPrefix(Uri));
                writer.WriteFullEndElement();
                Assert.Null(writer.LookupPrefix(Uri));
                Children++;
            }
        }
    }
}

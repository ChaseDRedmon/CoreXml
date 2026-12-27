using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using CoreWriter = CoreXml.Internal.Writer.CoreUtf8XmlWriter;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class PositiveQNameRoleTests
{
    private const string Uri = "urn:name";
    private const string XmlnsUri = "http://www.w3.org/2000/xmlns/";
    private const int CharacterLimit = 524288;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static IEnumerable<object[]> ReaderRoutes() => PositiveNCNameDeliveryTests.Routes();
    [TestCaseSource(nameof(ReaderRoutes))]
    public void Every_admitted_name_scalar_is_delivered_in_positive_QName_roles(
        Xml10Edition edition, bool eventReader, bool decoded)
    {
        var options = new XmlSerializerOptions { XmlEdition = edition, MaxDepth = 2, MaxCharactersInDocument = CharacterLimit };
        int documents = 0, children = 0;
        foreach (string[] names in PositiveNCNameDeliveryTests.NameBlocks(edition))
        {
            string document = Wire(names, writer: false);
            byte[] bytes = Utf8.GetBytes(document);
            (bytes.Length <= 552967).ShouldBeTrue();
            using var stream = new BorrowedStream(bytes);
            using var text = new BorrowedText(document);
            using (var reader = decoded
                ? (eventReader ? options.CreateEventReader(text) : options.CreateReader(text))
                : (eventReader ? options.CreateEventReader(stream) : options.CreateReader(stream)))
            {
                var settings = reader.Settings.ShouldBeOfType<CoreXmlReaderSettings>();
                options.IsReadOnly.ShouldBeTrue();
                settings.XmlEdition.ShouldBe(edition);
                settings.EventObservation.ShouldBe(eventReader);
                settings.AllowDtd.ShouldBeFalse();
                settings.CloseInput.ShouldBeFalse();
                CheckNode(reader, CoreXmlNodeType.Element, 0, "r", "", "r", "", 0);
                reader.LookupPrefix(Uri).ShouldBeNull();
                foreach (string name in names)
                {
                    // First vary only the prefix; second vary only the local name.
                    CheckChild(reader, name, "root", "value", "p");
                    CheckChild(reader, "p", name, name, name);
                }
                CheckNode(reader, CoreXmlNodeType.EndElement, 0, "r", "", "r", "", 0);
                reader.LookupNamespace("p").ShouldBeNull();
                reader.LookupNamespace(names[^1]).ShouldBeNull();
                reader.LookupPrefix(Uri).ShouldBeNull();
                reader.Read().ShouldBeFalse();
                reader.EOF.ShouldBeTrue();
                reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
                reader.Read().ShouldBeFalse();
            }
            stream.Disposals.ShouldBe(0);
            text.Disposals.ShouldBe(0);
            if (decoded)
            {
                (text.Reads > 0).ShouldBeTrue();
                stream.Reads.ShouldBe(0);
                text.Peek().ShouldBe(-1);
            }
            else
            {
                stream.CanRead.ShouldBeTrue();
                (stream.Reads > 0).ShouldBeTrue();
                text.Reads.ShouldBe(0);
                stream.ReadByte().ShouldBe(-1);
            }
            children += names.Length * 2;
            documents++;
        }
        AssertCounts(edition, documents, children);
    }
    [TestCase(Xml10Edition.Fourth,false)]
    [TestCase(Xml10Edition.Fourth,true)]
    [TestCase(Xml10Edition.Fifth,false)]
    [TestCase(Xml10Edition.Fifth,true)]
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
            (Utf8.GetByteCount(expected) <= 552967).ShouldBeTrue();
            if (bytes)
                XmlSerializer.SerializeToUtf8Bytes(names, options, info).ShouldBe(Utf8.GetBytes(expected));
            else
                XmlSerializer.Serialize(names, options, info).ShouldBe(expected);
            documents++;
            children += names.Length * 2;
            converter.Calls.ShouldBe(documents);
            converter.Children.ShouldBe(children);
        }
        AssertCounts(edition, documents, children);
        options.IsReadOnly.ShouldBeTrue();
        options.Converters.ShouldHaveSingleItem().ShouldBeSameAs(converter);
    }

    // Independent literal templates. Explicit declarations retain call order;
    // the writer's pending automatic declaration follows the ordinary attribute.
    private static string Wire(string[] names, bool writer)
    {
        names.Length.ShouldBeInRange(1,4096);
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
        (xml.Length <= 438279).ShouldBeTrue();
        return xml.ToString();
    }

    private static void AssertCounts(Xml10Edition edition, int documents, int children)
    {
        bool fourth = edition == Xml10Edition.Fourth;
        documents.ShouldBe(fourth ? 9 : 238);
        children.ShouldBe(fourth ? 70242 : 1943264);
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
        reader.LookupNamespace(prefix).ShouldBe(Uri);
        reader.LookupPrefix(Uri).ShouldBe(prefix);
        reader.LookupNamespace(absentPrefix).ShouldBeNull();
        reader.LookupNamespace("").ShouldBe("");
    }

    private static void CheckAttribute(CoreXmlReader reader, int index, string name, string prefix, string local, string ns, string value)
    {
        var owner = Snapshot(reader);
        reader.GetAttribute(index).ShouldBe(value);
        reader.GetAttribute(name).ShouldBe(value);
        reader.GetAttribute(local, ns).ShouldBe(value);
        Snapshot(reader).ShouldBe(owner);
        reader.MoveToAttribute(index);
        Snapshot(reader).ShouldBe((CoreXmlNodeType.Attribute, 2, name, prefix, local, ns, value, false));
        reader.IsDefault.ShouldBeFalse();
        reader.MoveToElement().ShouldBeTrue();
        Snapshot(reader).ShouldBe(owner);
    }

    private static void CheckNode(CoreXmlReader reader, CoreXmlNodeType type, int depth, string name,
        string prefix, string local, string ns, int attributes)
    {
        reader.Read().ShouldBeTrue();
        Snapshot(reader).ShouldBe((type, depth, name, prefix, local, ns, "", false));
        reader.AttributeCount.ShouldBe(attributes);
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
            options.ShouldBeSameAs(expected);
            options.IsReadOnly.ShouldBeTrue();
            options.XmlEdition.ShouldBe(edition);
            writer.ShouldBeOfType<CoreWriter>();
            writer.WriteState.ShouldBe(CoreXmlWriteState.Element);
            var settings = writer.Settings.ShouldBeOfType<CoreXmlWriterSettings>();
            settings.XmlEdition.ShouldBe(edition);
            settings.CloseOutput.ShouldBeFalse();
            writer.LookupPrefix(Uri).ShouldBeNull();
            foreach (string name in value)
            {
                writer.WriteStartElement(name, "root", Uri);
                writer.WriteAttributeString("xmlns", name, XmlnsUri, Uri);
                writer.WriteAttributeString(name, "value", Uri, "7");
                writer.LookupPrefix(Uri).ShouldBe(name);
                writer.WriteFullEndElement();
                writer.LookupPrefix(Uri).ShouldBeNull();
                Children++;

                writer.WriteStartElement("p", name, Uri);
                writer.WriteAttributeString("p", name, Uri, "7");
                writer.LookupPrefix(Uri).ShouldBe("p");
                writer.WriteFullEndElement();
                writer.LookupPrefix(Uri).ShouldBeNull();
                Children++;
            }
        }
    }
}

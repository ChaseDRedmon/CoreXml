using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using CoreWriter = CoreXml.Internal.Writer.CoreUtf8XmlWriter;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class PositiveNCNameEmissionTests
{
    [TestCase(Xml10Edition.Fourth,false)]
    [TestCase(Xml10Edition.Fourth,true)]
    [TestCase(Xml10Edition.Fifth,false)]
    [TestCase(Xml10Edition.Fifth,true)]
    public void Every_admitted_NCName_scalar_is_emitted_through_the_public_converter_writer(
        Xml10Edition edition, bool bytes)
    {
        bool fourth = edition == Xml10Edition.Fourth;
        var options = new XmlSerializerOptions { XmlEdition = edition, MaxDepth = 2 };
        var converter = new NameBlockConverter(options, edition);
        options.Converters.Add(converter);
        var info = new XmlTypeInfo<string[]>("r", null, []);
        var utf8 = new UTF8Encoding(false, true);
        int documents = 0, children = 0;
        foreach (string[] names in PositiveNCNameDeliveryTests.NameBlocks(edition))
        {
            // Independent lexical oracle: the ordinary compact writer emits a space
            // before the empty close. No native parser assumption for Fifth-only names.
            var xml = new StringBuilder(32775).Append("<r>");
            foreach (string name in names) xml.Append('<').Append(name).Append(" />");
            xml.Append("</r>");
            names.Length.ShouldBeInRange(1,4096);
            (xml.Length <= 32775).ShouldBeTrue();
            string expected = xml.ToString();
            int expectedBytes = utf8.GetByteCount(expected);
            (expectedBytes <= 49159).ShouldBeTrue();
            if (bytes)
            {
                byte[] actual = XmlSerializer.SerializeToUtf8Bytes(names, options, info);
                actual.ShouldBe(utf8.GetBytes(expected));
            }
            else
                XmlSerializer.Serialize(names, options, info).ShouldBe(expected);
            documents++;
            children += names.Length;
            converter.Calls.ShouldBe(documents);
            converter.Children.ShouldBe(children);
        }
        documents.ShouldBe(fourth ? 9 : 238);
        children.ShouldBe(fourth ? 35121 : 971632);
        options.Converters.ShouldHaveSingleItem().ShouldBeSameAs(converter);
        options.IsReadOnly.ShouldBeTrue();
    }

    private sealed class NameBlockConverter(XmlSerializerOptions expected, Xml10Edition edition) : XmlConverter<string[]>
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
            // The serializer owns the root and writer lifecycle. Emit only its children.
            foreach (string name in value)
            {
                writer.WriteStartElement(name);
                writer.WriteEndElement();
                Children++;
            }
        }
    }
}

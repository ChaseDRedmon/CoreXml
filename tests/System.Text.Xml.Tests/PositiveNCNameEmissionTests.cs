using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Xunit;
using CoreWriter = System.Text.Xml.Internal.Writer.FifthEditionXmlWriter;

namespace SystemTextXml.Tests;

public sealed class PositiveNCNameEmissionTests
{
    [Theory]
    [InlineData(Xml10Edition.Fourth, false)]
    [InlineData(Xml10Edition.Fourth, true)]
    [InlineData(Xml10Edition.Fifth, false)]
    [InlineData(Xml10Edition.Fifth, true)]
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
            Assert.InRange(names.Length, 1, 4096);
            Assert.True(xml.Length <= 32775);
            string expected = xml.ToString();
            int expectedBytes = utf8.GetByteCount(expected);
            Assert.True(expectedBytes <= 49159);
            if (bytes)
            {
                byte[] actual = XmlSerializer.SerializeToUtf8Bytes(names, options, info);
                Assert.Equal(utf8.GetBytes(expected), actual);
            }
            else
                Assert.Equal(expected, XmlSerializer.Serialize(names, options, info));
            documents++;
            children += names.Length;
            Assert.Equal(documents, converter.Calls);
            Assert.Equal(children, converter.Children);
        }
        Assert.Equal(fourth ? 9 : 238, documents);
        Assert.Equal(fourth ? 35121 : 971632, children);
        Assert.Same(converter, Assert.Single(options.Converters));
        Assert.True(options.IsReadOnly);
    }

    private sealed class NameBlockConverter(XmlSerializerOptions expected, Xml10Edition edition) : XmlConverter<string[]>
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

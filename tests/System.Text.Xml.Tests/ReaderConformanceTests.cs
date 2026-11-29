using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Xml;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class ReaderConformanceTests
{
    [Theory]
    [InlineData("1.0 ")]
    [InlineData("1.0?")]
    [InlineData("1.0^")]
    [InlineData("1.0junk")]
    [InlineData("1.0١")]
    public void Complete_version_token_is_checked_for_text_stream_and_serializer(string version)
    {
        string xml = $"<?xml version='{version}'?><String>value</String>";
        using var text = new StringReader(xml);
        using var reader = new XmlSerializerOptions { UseNativeReader = true }.CreateReader(text);
        var error = Assert.Throws<XmlException>(() => reader.Read());
        Assert.Contains("version", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(error.LineNumber > 0);
        AssertFaulted(reader);

        using var input = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        using var streamReader = new XmlSerializerOptions { UseNativeReader = true }.CreateReader(input);
        Assert.Throws<XmlException>(() => streamReader.Read());
        AssertFaulted(streamReader);
        Assert.True(input.CanRead);
        Assert.Throws<XmlException>(() => Serializer.Deserialize<string>(xml, new XmlSerializerOptions { UseNativeReader = true }));
        using var serializedInput = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        Assert.Throws<XmlException>(() => Serializer.Deserialize<string>(serializedInput, new XmlSerializerOptions { UseNativeReader = true }));
    }

    [Theory]
    [InlineData("1.0")]
    [InlineData("1.00")]
    [InlineData("1.0123")]
    public void Ascii_version_tokens_already_supported_by_native_reader_remain_valid(string version)
    {
        Assert.Equal("ok", Serializer.Deserialize<string>($"<?xml version = \"{version}\" ?><String>ok</String>", new XmlSerializerOptions { UseNativeReader = true }));
    }

    [Theory]
    [InlineData("<xmlns:x/>")]
    [InlineData("<r><xmlns:x/></r>")]
    public void Reserved_element_prefix_faults_both_reader_overloads(string xml)
    {
        using var text = new StringReader(xml);
        using var reader = new XmlSerializerOptions { UseNativeReader = true }.CreateReader(text);
        var error = Assert.Throws<XmlException>(() => { while (reader.Read()) { } });
        Assert.Contains("reserved 'xmlns' prefix", error.Message);
        Assert.True(error.LineNumber > 0);
        AssertFaulted(reader);
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        using var bytesReader = new XmlSerializerOptions { UseNativeReader = true }.CreateReader(input);
        Assert.Throws<XmlException>(() => { while (bytesReader.Read()) { } });
        AssertFaulted(bytesReader);
    }

    [Theory]
    [InlineData("<xmlns/>")]
    [InlineData("<r xmlns='urn:default' xmlns:p='urn:p'><p:x/></r>")]
    [InlineData("<xmlNs:x xmlns:xmlNs='urn:reserved-but-not-fatal'/>")]
    public void Namespace_declarations_legal_local_names_and_other_xml_prefixes_are_not_overrejected(string xml)
    {
        using var text = new StringReader(xml);
        using var reader = new XmlSerializerOptions().CreateReader(text);
        while (reader.Read()) { }
        Assert.True(reader.EOF);
    }

    [Fact]
    public void Unknown_skip_and_converter_subtrees_cannot_bypass_prefix_guard()
    {
        var error = Assert.Throws<XmlException>(() => Serializer.Deserialize<Holder>("<Holder><skip><xmlns:x/></skip></Holder>", new XmlSerializerOptions { UseNativeReader = true }));
        Assert.Contains("reserved 'xmlns' prefix", error.Message);
        using var text = new StringReader("<r><skip><xmlns:x/></skip></r>");
        using var reader = new XmlSerializerOptions { UseNativeReader = true }.CreateReader(text);
        reader.ReadStartElement("r");
        Assert.Throws<XmlException>(() => reader.Skip());
        AssertFaulted(reader);

        var options = new XmlSerializerOptions { UseNativeReader = true };
        options.Converters.Add(new ReadingConverter());
        var converterError = Assert.Throws<XmlException>(() => Serializer.Deserialize<int>("<Int32><xmlns:x/></Int32>", options));
        Assert.Contains("reserved 'xmlns' prefix", converterError.Message);
    }

    [Theory]
    [InlineData("<r></mismatch>")]
    [InlineData("<r><child/></r>")]
    public void Native_and_quota_errors_leave_reader_failed_closed(string xml)
    {
        using var text = new StringReader(xml);
        using var reader = new XmlSerializerOptions { UseNativeReader = true, MaxDepth = 1 }.CreateReader(text);
        Assert.Throws<XmlException>(() => { while (reader.Read()) { } });
        AssertFaulted(reader);
    }

    private static void AssertFaulted(CoreXmlReader reader)
    {
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        Assert.False(reader.Read());
        Assert.False(reader.Read());
        reader.Close();
        Assert.Equal(CoreXmlReadState.Closed, reader.ReadState);
    }

    public class Holder { public int Value { get; set; } }

    private sealed class ReadingConverter : XmlConverter<int>
    {
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) { while (reader.Read()) { } return 0; }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value);
    }
}

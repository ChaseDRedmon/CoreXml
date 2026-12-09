using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Internal.Reader;
using System.Xml;
using Xunit;
using XmlTools.Shared.HistoricalNativeReader;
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
        using var reader = HistoricalNativeReaderFactory.CreateReader(text, new XmlSerializerOptions());
        var error = Assert.Throws<XmlException>(() => reader.Read());
        Assert.Contains("version", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(error.LineNumber > 0);
        AssertFaulted(reader);

        using var input = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        using var streamReader = HistoricalNativeReaderFactory.CreateReader(input, new XmlSerializerOptions());
        Assert.Throws<XmlException>(() => streamReader.Read());
        AssertFaulted(streamReader);
        Assert.True(input.CanRead);
        // Non-ASCII declaration values fail the lexical field check before VersionNum validation.
        string message = string.Equals(version, "1.0١", StringComparison.Ordinal) ? "Invalid XML declaration value." : "Invalid XML version.";
        AssertMalformed(Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<string>(xml, new XmlSerializerOptions())), message);
        using var serializedInput = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        AssertMalformed(Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<string>(serializedInput, new XmlSerializerOptions())), message);
    }

    [Theory]
    [InlineData("1.0")]
    [InlineData("1.00")]
    [InlineData("1.0123")]
    public void Ascii_version_tokens_already_supported_by_native_reader_remain_valid(string version)
    {
        // Retired native binder identity: owned binding and direct historical scalar reading, without a binder clone.
        string xml = $"<?xml version = \"{version}\" ?><String>ok</String>";
        Assert.Equal("ok", Serializer.Deserialize<string>(xml, new XmlSerializerOptions()));
        using var text = new StringReader(xml);
        using var reader = HistoricalNativeReaderFactory.CreateReader(text, new XmlSerializerOptions());
        Assert.Equal(CoreXmlNodeType.Element, reader.MoveToContent());
        Assert.Equal("ok", reader.ReadElementContentAsString());
        Assert.True(reader.EOF);
    }

    [Theory]
    [InlineData("<xmlns:x/>")]
    [InlineData("<r><xmlns:x/></r>")]
    public void Reserved_element_prefix_faults_both_reader_overloads(string xml)
    {
        using var text = new StringReader(xml);
        using var reader = HistoricalNativeReaderFactory.CreateReader(text, new XmlSerializerOptions());
        var error = Assert.Throws<XmlException>(() => { while (reader.Read()) { } });
        Assert.Contains("reserved 'xmlns' prefix", error.Message);
        Assert.True(error.LineNumber > 0);
        AssertFaulted(reader);
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        using var bytesReader = HistoricalNativeReaderFactory.CreateReader(input, new XmlSerializerOptions());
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
        // Retired native binder refusals: owned traversal retains the actual malformed-document cause.
        var error = Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Holder>("<Holder><skip><xmlns:x/></skip></Holder>", new XmlSerializerOptions()));
        AssertMalformed(error, "The xmlns prefix cannot name an element.");
        using var text = new StringReader("<r><skip><xmlns:x/></skip></r>");
        using var reader = HistoricalNativeReaderFactory.CreateReader(text, new XmlSerializerOptions());
        reader.ReadStartElement("r");
        Assert.Throws<XmlException>(() => reader.Skip());
        AssertFaulted(reader);

        var options = new XmlSerializerOptions();
        options.Converters.Add(new ReadingConverter());
        var converterError = Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<int>("<Int32><xmlns:x/></Int32>", options));
        AssertMalformed(converterError, "The xmlns prefix cannot name an element.");
    }

    [Theory]
    [InlineData("<r></mismatch>")]
    [InlineData("<r><child/></r>")]
    public void Native_and_quota_errors_leave_reader_failed_closed(string xml)
    {
        using var text = new StringReader(xml);
        using var reader = HistoricalNativeReaderFactory.CreateReader(text, new XmlSerializerOptions { MaxDepth = 1 });
        Assert.Throws<XmlException>(() => { while (reader.Read()) { } });
        AssertFaulted(reader);
    }

    private static void AssertMalformed(XmlProcessingException error, string message)
    {
        var cause = Assert.IsType<ParserFailure>(error.InnerException);
        Assert.Equal(ParserErrorCode.MalformedDocument, cause.Code);
        Assert.Equal(message, cause.RawMessage);
        Assert.Equal(cause.LineNumber, error.LineNumber);
        Assert.Equal(cause.LinePosition, error.LinePosition);
        Assert.Equal(new XmlProcessingException(message, cause, cause.LineNumber, cause.LinePosition).Message, error.Message);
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

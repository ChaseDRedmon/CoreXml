using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Internal.Reader;
using System.Xml;
using XmlTools.Shared.HistoricalNativeReader;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class ReaderConformanceTests
{
    [TestCase("1.0 ")]
    [TestCase("1.0?")]
    [TestCase("1.0^")]
    [TestCase("1.0junk")]
    [TestCase("1.0١")]
    public void Complete_version_token_is_checked_for_text_stream_and_serializer(string version)
    {
        string xml = $"<?xml version='{version}'?><String>value</String>";
        using var text = new StringReader(xml);
        using var reader = HistoricalNativeReaderFactory.CreateReader(text, new XmlSerializerOptions());
        var error = ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => reader.Read());
        error.Message.ShouldContain("version",Shouldly.Case.Insensitive);
        (error.LineNumber > 0).ShouldBeTrue();
        AssertFaulted(reader);

        using var input = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        using var streamReader = HistoricalNativeReaderFactory.CreateReader(input, new XmlSerializerOptions());
        ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => streamReader.Read());
        AssertFaulted(streamReader);
        input.CanRead.ShouldBeTrue();
        // Non-ASCII declaration values fail the lexical field check before VersionNum validation.
        string message = string.Equals(version, "1.0١", StringComparison.Ordinal) ? "Invalid XML declaration value." : "Invalid XML version.";
        AssertMalformed(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<string>(xml, new XmlSerializerOptions())), message);
        using var serializedInput = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        AssertMalformed(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<string>(serializedInput, new XmlSerializerOptions())), message);
    }
    [TestCase("1.0")]
    [TestCase("1.00")]
    [TestCase("1.0123")]
    public void Ascii_version_tokens_already_supported_by_native_reader_remain_valid(string version)
    {
        // Retired native binder identity: owned binding and direct historical scalar reading, without a binder clone.
        string xml = $"<?xml version = \"{version}\" ?><String>ok</String>";
        Serializer.Deserialize<string>(xml, new XmlSerializerOptions()).ShouldBe("ok");
        using var text = new StringReader(xml);
        using var reader = HistoricalNativeReaderFactory.CreateReader(text, new XmlSerializerOptions());
        reader.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
        reader.ReadElementContentAsString().ShouldBe("ok");
        reader.EOF.ShouldBeTrue();
    }
    [TestCase("<xmlns:x/>")]
    [TestCase("<r><xmlns:x/></r>")]
    public void Reserved_element_prefix_faults_both_reader_overloads(string xml)
    {
        using var text = new StringReader(xml);
        using var reader = HistoricalNativeReaderFactory.CreateReader(text, new XmlSerializerOptions());
        var error = ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => { while (reader.Read()) { } });
        error.Message.ShouldContain("reserved 'xmlns' prefix",Shouldly.Case.Sensitive);
        (error.LineNumber > 0).ShouldBeTrue();
        AssertFaulted(reader);
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        using var bytesReader = HistoricalNativeReaderFactory.CreateReader(input, new XmlSerializerOptions());
        ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => { while (bytesReader.Read()) { } });
        AssertFaulted(bytesReader);
    }
    [TestCase("<xmlns/>")]
    [TestCase("<r xmlns='urn:default' xmlns:p='urn:p'><p:x/></r>")]
    [TestCase("<xmlNs:x xmlns:xmlNs='urn:reserved-but-not-fatal'/>")]
    public void Namespace_declarations_legal_local_names_and_other_xml_prefixes_are_not_overrejected(string xml)
    {
        using var text = new StringReader(xml);
        using var reader = new XmlSerializerOptions().CreateReader(text);
        while (reader.Read()) { }
        reader.EOF.ShouldBeTrue();
    }

    [Test]
    public void Unknown_skip_and_converter_subtrees_cannot_bypass_prefix_guard()
    {
        // Retired native binder refusals: owned traversal retains the actual malformed-document cause.
        var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Holder>("<Holder><skip><xmlns:x/></skip></Holder>", new XmlSerializerOptions()));
        AssertMalformed(error, "The xmlns prefix cannot name an element.");
        using var text = new StringReader("<r><skip><xmlns:x/></skip></r>");
        using var reader = HistoricalNativeReaderFactory.CreateReader(text, new XmlSerializerOptions());
        reader.ReadStartElement("r");
        ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => reader.Skip());
        AssertFaulted(reader);

        var options = new XmlSerializerOptions();
        options.Converters.Add(new ReadingConverter());
        var converterError = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<int>("<Int32><xmlns:x/></Int32>", options));
        AssertMalformed(converterError, "The xmlns prefix cannot name an element.");
    }
    [TestCase("<r></mismatch>")]
    [TestCase("<r><child/></r>")]
    public void Native_and_quota_errors_leave_reader_failed_closed(string xml)
    {
        using var text = new StringReader(xml);
        using var reader = HistoricalNativeReaderFactory.CreateReader(text, new XmlSerializerOptions { MaxDepth = 1 });
        ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => { while (reader.Read()) { } });
        AssertFaulted(reader);
    }

    private static void AssertMalformed(XmlProcessingException error, string message)
    {
        var cause = error.InnerException.ShouldBeOfType<ParserFailure>();
        cause.Code.ShouldBe(ParserErrorCode.MalformedDocument);
        cause.RawMessage.ShouldBe(message);
        error.LineNumber.ShouldBe(cause.LineNumber);
        error.LinePosition.ShouldBe(cause.LinePosition);
        error.Message.ShouldBe(new XmlProcessingException(message, cause, cause.LineNumber, cause.LinePosition).Message);
    }

    private static void AssertFaulted(CoreXmlReader reader)
    {
        reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        reader.Read().ShouldBeFalse();
        reader.Read().ShouldBeFalse();
        reader.Close();
        reader.ReadState.ShouldBe(CoreXmlReadState.Closed);
    }

    public class Holder { public int Value { get; set; } }

    private sealed class ReadingConverter : XmlConverter<int>
    {
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) { while (reader.Read()) { } return 0; }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value);
    }
}

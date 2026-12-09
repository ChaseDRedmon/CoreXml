using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using Xunit;
using XmlTools.Shared.HistoricalNativeReader;
using System.Text.Xml.Internal.Reader;
using static SystemTextXml.Tests.OwnedReaderFailureAssertions;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public class ConverterTerminalFailureTests
{
    [Fact]
    public void Converter_subtree_terminal_failures_survive_close_and_root_completion()
    {
        foreach (string mode in new[] { "close", "dispose", "consume" })
        foreach (string route in new[] { "string", "chars", "bytes", "stream", "metadata-string", "metadata-stream", "context-string", "context-stream" })
        {
            foreach (string xml in new[] { "<Int32/>", "<Int32></Int32>", "<Int32>text<child/></Int32>" })
                Assert.Equal(42, Read(xml, Options(mode), route));
            foreach (string xml in new[] { "<Int32>", "<Int32>text", "<Int32><child>", "<Int32><child></wrong></Int32>",
                "<Int32>text<child></Int32>", "<Int32/><tail", "<Int32>text</Int32>junk" })
            {
                var options = Options(mode);
                Assert.Throws<XmlProcessingException>(() => Read(xml, options, route));
                if (string.Equals(xml, "<Int32>", StringComparison.Ordinal)) AssertCallback(options, mode);
            }
            Assert.Throws<XmlProcessingException>(() => Read("<Int32/><tail/>", Options(mode), route));
        }

        foreach (string mode in new[] { "close", "dispose", "consume" })
        {
            var options = Options(mode);
            var envelope = Serializer.Deserialize<ConverterFailureEnvelope>("<ConverterFailureEnvelope><Value><child/></Value><Tail>after</Tail></ConverterFailureEnvelope>", options)!;
            Assert.Equal(42, envelope.Value); Assert.Equal("after", envelope.Tail);
            var generated = Serializer.Deserialize<ConverterFailureEnvelope>("<ConverterFailureEnvelope><Value/><Tail>after</Tail></ConverterFailureEnvelope>", new ConverterFailureContext(Options(mode)))!;
            Assert.Equal(42, generated.Value); Assert.Equal("after", generated.Tail);
            Assert.Equal(new[] { 42, 42 }, Serializer.Deserialize<List<int>>("<List><Item/><Item><child/></Item></List>", Options(mode)));
            var map = Serializer.Deserialize<Dictionary<string, int>>("<Dictionary><Entry key='a'><Value/></Entry><Entry key='b'><Value><child/></Value></Entry></Dictionary>", Options(mode))!;
            Assert.Equal(42, map["a"]); Assert.Equal(42, map["b"]);
            Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ConverterFailureEnvelope>("<ConverterFailureEnvelope><Value>", Options(mode)));
            Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<List<int>>("<List><Item>", Options(mode)));
            Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Dictionary<string, int>>("<Dictionary><Entry key='a'><Value>", Options(mode)));

            var depth = Options(mode); depth.MaxDepth = 1;
            AssertOwnedFailure(Assert.Throws<XmlProcessingException>(() => Read("<Int32><child/></Int32>", depth, "string")), ParserErrorCode.ElementNestingLimit);
            AssertParserFailure(Assert.Throws<XmlProcessingException>(() => Read("<Int32><xmlns:x/></Int32>", Options(mode), "string")),
                ParserErrorCode.MalformedDocument, "The xmlns prefix cannot name an element.");
            var document = Options(mode); document.MaxCharactersInDocument = 8;
            AssertOwnedFailure(Assert.Throws<XmlProcessingException>(() => Read("<Int32>too much text</Int32>", document, "stream")), ParserErrorCode.DocumentLimit);
            AssertCallback(document, mode);
            var entity = Options(mode); entity.AllowDtd = true; entity.MaxCharactersFromEntities = 3;
            AssertOwnedFailure(Assert.Throws<XmlProcessingException>(() => Read("<!DOCTYPE Int32 [<!ENTITY e 'long replacement'>]><Int32>&e;</Int32>", entity, "string")), ParserErrorCode.EntityLimit);
            AssertCallback(entity, mode);
            var external = Options(mode); external.AllowDtd = true;
            AssertOwnedFailure(Assert.Throws<XmlProcessingException>(() => Read("<!DOCTYPE Int32 [<!ENTITY e SYSTEM 'file:///stx-no-external-resource'>]><Int32>&e;</Int32>", external, "stream")), ParserErrorCode.ExternalResource);
            AssertOwnedFailure(Assert.Throws<XmlProcessingException>(() => Read("<!DOCTYPE Int32><Int32/>", Options(mode), "string")), ParserErrorCode.DtdProhibited);
        }

        var underread = new XmlSerializerOptions(); underread.Converters.Add(new ReadConverter(_ => { }));
        Assert.Contains("consume exactly one", Assert.Throws<XmlProcessingException>(() => Read("<Int32><child/></Int32>", underread, "string")).Message);
        var malformedUnderread = new XmlSerializerOptions(); malformedUnderread.Converters.Add(new ReadConverter(_ => { }));
        Assert.Contains("consume exactly one", Assert.Throws<XmlProcessingException>(() => Read("<Int32>", malformedUnderread, "string")).Message);

        XmlProcessingException? first = null;
        var swallowed = new XmlSerializerOptions(); swallowed.Converters.Add(new ReadConverter(reader =>
        {
            first = Assert.Throws<XmlProcessingException>(() => { while (reader.Read()) { } });
            reader.Close();
        }));
        var reported = Assert.Throws<XmlProcessingException>(() => Read("<Int32><child></wrong></Int32>", swallowed, "string"));
        Assert.Same(first, reported); Assert.True(reported.LineNumber > 0); Assert.True(reported.LinePosition > 0);
        var nestedOptions = new XmlSerializerOptions(); nestedOptions.Converters.Add(new ReadConverter(reader =>
        {
            using (var nested = reader.ReadSubtree()) { Assert.True(nested.Read()); nested.Close(); }
            reader.Close();
        }));
        Assert.Throws<XmlProcessingException>(() => Read("<Int32>", nestedOptions, "string"));
        AssertCallback(nestedOptions, "close");

        foreach (string xml in new[] { "<Int32/>", "<Int32>" })
        foreach (bool closeFirst in new[] { false, true })
        {
            var primary = new InvalidOperationException("converter primary");
            var converter = new ReadConverter(reader => { if (closeFirst) reader.Close(); throw primary; });
            var options = new XmlSerializerOptions(); options.Converters.Add(converter);
            Assert.Same(primary, Assert.Throws<InvalidOperationException>(() => Read(xml, options, "stream")));
            Assert.Equal(1, converter.Calls); Assert.Equal(0, converter.Returns);
        }
        var io = new IOException("source read failure");
        using (var input = new ObservedStream("<Int32>", failAt: 7, failure: io))
        {
            var options = Options("close");
            Assert.Same(io, Assert.Throws<IOException>(() => Serializer.Deserialize<int>(input, options)));
            AssertCallback(options, "close"); Assert.Equal(1, input.Failures);
            Assert.Equal(7, input.Position); Assert.True(input.CanRead); Assert.Equal(0, input.Disposals);
        }

        foreach (string xml in new[] { "<Int32>", "<Int32><xmlns:x/></Int32>", "<Int32><child/></Int32>" })
        {
            using var input = new ObservedStream(xml);
            using var reader = HistoricalNativeReaderFactory.CreateReader(input, new XmlSerializerOptions { MaxDepth = 1 });
            Assert.True(reader.Read());
            using (var subtree = reader.ReadSubtree()) { Assert.True(subtree.Read()); subtree.Close(); }
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
            int reads = input.Reads;
            Assert.False(reader.Read()); Assert.False(reader.Read()); Assert.Equal(reads, input.Reads);
            reader.Close(); Assert.Equal(CoreXmlReadState.Closed, reader.ReadState);
            Assert.False(reader.Read()); Assert.Equal(reads, input.Reads);
            Assert.True(input.CanRead); Assert.Equal(0, input.Disposals);
        }
        using (var input = new ObservedStream("<Int32><child></wrong></Int32>"))
        using (var reader = HistoricalNativeReaderFactory.CreateReader(input, new XmlSerializerOptions()))
        {
            Assert.Throws<XmlException>(() => { while (reader.Read()) { } });
            int reads = input.Reads; Assert.False(reader.Read()); Assert.Equal(reads, input.Reads);
        }
    }

    private static void AssertCallback(XmlSerializerOptions options, string mode)
    {
        var converter = Assert.IsType<ReadConverter>(Assert.Single(options.Converters));
        Assert.Equal(1, converter.Calls); Assert.Equal(string.Equals(mode, "consume", StringComparison.Ordinal) ? 0 : 1, converter.Returns);
    }

    private static XmlSerializerOptions Options(string mode)
    {
        var options = new XmlSerializerOptions();
        options.Converters.Add(new ReadConverter(reader =>
        {
            if (string.Equals(mode, "close", StringComparison.Ordinal)) reader.Close();
            else if (string.Equals(mode, "dispose", StringComparison.Ordinal)) reader.Dispose();
            else { while (reader.Read()) { } }
        }));
        return options;
    }

    private static int Read(string xml, XmlSerializerOptions options, string route)
    {
        var metadata = new XmlTypeInfo<int>("Int32", static () => 0, []);
        if (string.Equals(route, "string", StringComparison.Ordinal)) return Serializer.Deserialize<int>(xml, options);
        if (string.Equals(route, "chars", StringComparison.Ordinal)) return Serializer.Deserialize<int>(xml.AsSpan(), options);
        if (string.Equals(route, "bytes", StringComparison.Ordinal)) return Serializer.Deserialize<int>(Encoding.UTF8.GetBytes(xml).AsSpan(), options);
        if (string.Equals(route, "metadata-string", StringComparison.Ordinal)) return Serializer.Deserialize(xml, options, metadata);
        if (string.Equals(route, "context-string", StringComparison.Ordinal)) return Serializer.Deserialize<int>(xml, new ConverterFailureContext(options));
        using var input = new ObservedStream(xml);
        try
        {
            return route switch
            {
                "stream" => Serializer.Deserialize<int>(input, options),
                "metadata-stream" => Serializer.Deserialize(input, options, metadata),
                "context-stream" => Serializer.Deserialize<int>(input, new ConverterFailureContext(options)),
                _ => throw new ArgumentOutOfRangeException(nameof(route))
            };
        }
        finally { Assert.True(input.CanRead); Assert.Equal(0, input.Disposals); }
    }

    private sealed class ReadConverter(Action<CoreXmlReader> read) : XmlConverter<int>
    {
        public int Calls { get; private set; }
        public int Returns { get; private set; }
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) { Calls++; read(reader); Returns++; return 42; }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value);
    }

    private sealed class ObservedStream(string xml, long failAt = long.MaxValue, Exception? failure = null)
        : MemoryStream(Encoding.UTF8.GetBytes(xml), writable: false)
    {
        public int Reads { get; private set; }
        public int Disposals { get; private set; }
        public int Failures { get; private set; }
        private void CheckFailure() { if (Position >= failAt) { Failures++; throw failure!; } }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (count == 0) return 0;
            Reads++;
            CheckFailure();
            return base.Read(buffer, offset, Math.Min(count, 1));
        }
        public override int Read(Span<byte> buffer)
        {
            if (buffer.Length == 0) return 0;
            Reads++;
            CheckFailure();
            return base.Read(buffer[..Math.Min(buffer.Length, 1)]);
        }
        public override int ReadByte()
        {
            Reads++;
            CheckFailure();
            return base.ReadByte();
        }
        protected override void Dispose(bool disposing) { Disposals++; base.Dispose(disposing); }
    }
}

public class ConverterFailureEnvelope
{
    public int Value { get; set; }
    public string? Tail { get; set; }
}
[XmlSerializable(typeof(ConverterFailureEnvelope))]
public partial class ConverterFailureContext : XmlSerializerContext { }

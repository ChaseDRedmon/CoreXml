using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using XmlTools.Shared.HistoricalNativeReader;
using CoreXml.Internal.Reader;
using static CoreXml.Tests.OwnedReaderFailureAssertions;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public class ConverterTerminalFailureTests
{
    [Test]
    public void Converter_subtree_terminal_failures_survive_close_and_root_completion()
    {
        foreach (string mode in new[] { "close", "dispose", "consume" })
        foreach (string route in new[] { "string", "chars", "bytes", "stream", "metadata-string", "metadata-stream", "context-string", "context-stream" })
        {
            foreach (string xml in new[] { "<Int32/>", "<Int32></Int32>", "<Int32>text<child/></Int32>" })
                Read(xml, Options(mode), route).ShouldBe(42);
            foreach (string xml in new[] { "<Int32>", "<Int32>text", "<Int32><child>", "<Int32><child></wrong></Int32>",
                "<Int32>text<child></Int32>", "<Int32/><tail", "<Int32>text</Int32>junk" })
            {
                var options = Options(mode);
                ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read(xml, options, route));
                if (string.Equals(xml, "<Int32>", StringComparison.Ordinal)) AssertCallback(options, mode);
            }
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read("<Int32/><tail/>", Options(mode), route));
        }

        foreach (string mode in new[] { "close", "dispose", "consume" })
        {
            var options = Options(mode);
            var envelope = Serializer.Deserialize<ConverterFailureEnvelope>("<ConverterFailureEnvelope><Value><child/></Value><Tail>after</Tail></ConverterFailureEnvelope>", options)!;
            envelope.Value.ShouldBe(42); envelope.Tail.ShouldBe("after");
            var generated = Serializer.Deserialize<ConverterFailureEnvelope>("<ConverterFailureEnvelope><Value/><Tail>after</Tail></ConverterFailureEnvelope>", new ConverterFailureContext(Options(mode)))!;
            generated.Value.ShouldBe(42); generated.Tail.ShouldBe("after");
            Serializer.Deserialize<List<int>>("<List><Item/><Item><child/></Item></List>", Options(mode)).ShouldBe(new[] { 42, 42 });
            var map = Serializer.Deserialize<Dictionary<string, int>>("<Dictionary><Entry key='a'><Value/></Entry><Entry key='b'><Value><child/></Value></Entry></Dictionary>", Options(mode))!;
            map["a"].ShouldBe(42); map["b"].ShouldBe(42);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ConverterFailureEnvelope>("<ConverterFailureEnvelope><Value>", Options(mode)));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<List<int>>("<List><Item>", Options(mode)));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Dictionary<string, int>>("<Dictionary><Entry key='a'><Value>", Options(mode)));

            var depth = Options(mode); depth.MaxDepth = 1;
            AssertOwnedFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read("<Int32><child/></Int32>", depth, "string")), ParserErrorCode.ElementNestingLimit);
            AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read("<Int32><xmlns:x/></Int32>", Options(mode), "string")),
                ParserErrorCode.MalformedDocument, "The xmlns prefix cannot name an element.");
            var document = Options(mode); document.MaxCharactersInDocument = 8;
            AssertOwnedFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read("<Int32>too much text</Int32>", document, "stream")), ParserErrorCode.DocumentLimit);
            AssertCallback(document, mode);
            var entity = Options(mode); entity.AllowDtd = true; entity.MaxCharactersFromEntities = 3;
            AssertOwnedFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read("<!DOCTYPE Int32 [<!ENTITY e 'long replacement'>]><Int32>&e;</Int32>", entity, "string")), ParserErrorCode.EntityLimit);
            AssertCallback(entity, mode);
            var external = Options(mode); external.AllowDtd = true;
            AssertOwnedFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read("<!DOCTYPE Int32 [<!ENTITY e SYSTEM 'file:///stx-no-external-resource'>]><Int32>&e;</Int32>", external, "stream")), ParserErrorCode.ExternalResource);
            AssertOwnedFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read("<!DOCTYPE Int32><Int32/>", Options(mode), "string")), ParserErrorCode.DtdProhibited);
        }

        var underread = new XmlSerializerOptions(); underread.Converters.Add(new ReadConverter(_ => { }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read("<Int32><child/></Int32>", underread, "string")).Message.ShouldContain("consume exactly one",Shouldly.Case.Sensitive);
        var malformedUnderread = new XmlSerializerOptions(); malformedUnderread.Converters.Add(new ReadConverter(_ => { }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read("<Int32>", malformedUnderread, "string")).Message.ShouldContain("consume exactly one",Shouldly.Case.Sensitive);

        XmlProcessingException? first = null;
        var swallowed = new XmlSerializerOptions(); swallowed.Converters.Add(new ReadConverter(reader =>
        {
            first = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { while (reader.Read()) { } });
            reader.Close();
        }));
        var reported = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read("<Int32><child></wrong></Int32>", swallowed, "string"));
        reported.ShouldBeSameAs(first); (reported.LineNumber > 0).ShouldBeTrue(); (reported.LinePosition > 0).ShouldBeTrue();
        var nestedOptions = new XmlSerializerOptions(); nestedOptions.Converters.Add(new ReadConverter(reader =>
        {
            using (var nested = reader.ReadSubtree()) { nested.Read().ShouldBeTrue(); nested.Close(); }
            reader.Close();
        }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read("<Int32>", nestedOptions, "string"));
        AssertCallback(nestedOptions, "close");

        foreach (string xml in new[] { "<Int32/>", "<Int32>" })
        foreach (bool closeFirst in new[] { false, true })
        {
            var primary = new InvalidOperationException("converter primary");
            var converter = new ReadConverter(reader => { if (closeFirst) reader.Close(); throw primary; });
            var options = new XmlSerializerOptions(); options.Converters.Add(converter);
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Read(xml, options, "stream")).ShouldBeSameAs(primary);
            converter.Calls.ShouldBe(1); converter.Returns.ShouldBe(0);
        }
        var io = new IOException("source read failure");
        using (var input = new ObservedStream("<Int32>", failAt: 7, failure: io))
        {
            var options = Options("close");
            ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => Serializer.Deserialize<int>(input, options)).ShouldBeSameAs(io);
            AssertCallback(options, "close"); input.Failures.ShouldBe(1);
            input.Position.ShouldBe(7); input.CanRead.ShouldBeTrue(); input.Disposals.ShouldBe(0);
        }

        foreach (string xml in new[] { "<Int32>", "<Int32><xmlns:x/></Int32>", "<Int32><child/></Int32>" })
        {
            using var input = new ObservedStream(xml);
            using var reader = HistoricalNativeReaderFactory.CreateReader(input, new XmlSerializerOptions { MaxDepth = 1 });
            reader.Read().ShouldBeTrue();
            using (var subtree = reader.ReadSubtree()) { subtree.Read().ShouldBeTrue(); subtree.Close(); }
            reader.ReadState.ShouldBe(CoreXmlReadState.Error);
            int reads = input.Reads;
            reader.Read().ShouldBeFalse(); reader.Read().ShouldBeFalse(); input.Reads.ShouldBe(reads);
            reader.Close(); reader.ReadState.ShouldBe(CoreXmlReadState.Closed);
            reader.Read().ShouldBeFalse(); input.Reads.ShouldBe(reads);
            input.CanRead.ShouldBeTrue(); input.Disposals.ShouldBe(0);
        }
        using (var input = new ObservedStream("<Int32><child></wrong></Int32>"))
        using (var reader = HistoricalNativeReaderFactory.CreateReader(input, new XmlSerializerOptions()))
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => { while (reader.Read()) { } });
            int reads = input.Reads; reader.Read().ShouldBeFalse(); input.Reads.ShouldBe(reads);
        }
    }

    private static void AssertCallback(XmlSerializerOptions options, string mode)
    {
        var converter = options.Converters.ShouldHaveSingleItem().ShouldBeOfType<ReadConverter>();
        converter.Calls.ShouldBe(1); converter.Returns.ShouldBe(string.Equals(mode, "consume", StringComparison.Ordinal) ? 0 : 1);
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
        finally { input.CanRead.ShouldBeTrue(); input.Disposals.ShouldBe(0); }
    }

    private sealed class ReadConverter(Action<CoreXmlReader> read) : XmlConverter<int>
    {
        public int Calls { get; private set; }
        public int Returns { get; private set; }
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) { Calls++; read(reader); Returns++; return 42; }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value);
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

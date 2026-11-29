using System.Globalization;
using System.Text;
using System.Text.Xml;
using Xunit;
using WriteState = System.Text.Xml.CoreXmlWriteState;
using CoreWriter = System.Text.Xml.Internal.Writer.FifthEditionXmlWriter;

namespace SystemTextXml.Tests;

// Ordinary qualification of the actual Core factories, not the experimental constructor
// or public serializer selection. Literal expectations are independent of native output.
public sealed class P3CoreWriterContractTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Factory_freezes_options_and_exposes_detached_settings(bool text)
    {
        using var sink = new Destination(text);
        var options = new XmlSerializerOptions();
        using var writer = sink.Create(options);
        Assert.IsType<CoreWriter>(writer);
        Assert.Equal(typeof(XmlSerializerOptions).Assembly, writer.GetType().Assembly);
        Assert.True(options.IsReadOnly);
        Assert.Throws<InvalidOperationException>(() => options.MaxDepth = 8);
        var settings = Assert.IsType<CoreXmlWriterSettings>(writer.Settings);
        var next = Assert.IsType<CoreXmlWriterSettings>(writer.Settings);
        // Historical mutable OmitXmlDeclaration and distinct Settings identity contracts
        // are replaced by immutable owned observations; Encoding remains a detached clone.
        foreach (string property in new[]
        {
            nameof(CoreXmlWriterSettings.Encoding), nameof(CoreXmlWriterSettings.XmlEdition),
            nameof(CoreXmlWriterSettings.OmitXmlDeclaration), nameof(CoreXmlWriterSettings.CloseOutput),
            nameof(CoreXmlWriterSettings.Indent), nameof(CoreXmlWriterSettings.CheckCharacters),
            nameof(CoreXmlWriterSettings.ConformanceLevel), nameof(CoreXmlWriterSettings.NewLineHandling),
            nameof(CoreXmlWriterSettings.Async)
        })
        {
            var member = typeof(CoreXmlWriterSettings).GetProperty(property)!;
            Assert.NotNull(member.GetMethod);
            Assert.Null(member.SetMethod);
        }
        Assert.NotSame(settings.Encoding, next.Encoding);
        foreach (var observation in new[] { settings, next, Assert.IsType<CoreXmlWriterSettings>(writer.Settings) })
        {
            Assert.Equal(text ? Encoding.Unicode.CodePage : Encoding.UTF8.CodePage, observation.Encoding.CodePage);
            Assert.Equal(Xml10Edition.Fifth, observation.XmlEdition);
            Assert.Equal(options.XmlEdition, observation.XmlEdition);
            Assert.True(observation.OmitXmlDeclaration);
            Assert.False(observation.CloseOutput);
            Assert.False(observation.Indent);
            Assert.True(observation.CheckCharacters);
            Assert.Equal(CoreXmlConformanceLevel.Document, observation.ConformanceLevel);
            Assert.Equal(CoreXmlNewLineHandling.Entitize, observation.NewLineHandling);
            Assert.False(observation.Async);
        }
        writer.WriteStartDocument();
        writer.WriteStartElement("r");
        writer.WriteEndElement();
        sink.AssertOutput("<r />");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Encoding_observation_is_detached_and_destination_remains_borrowed(bool text)
    {
        using var sink = new Destination(text);
        var writer = sink.Create();
        var encoding = Assert.IsType<CoreXmlWriterSettings>(writer.Settings).Encoding;
        encoding.EncoderFallback = new EncoderReplacementFallback("?");
        Assert.NotSame(encoding, writer.Settings!.Encoding);
        writer.WriteStartDocument(false);
        writer.WriteStartElement("r");
        writer.WriteString("é 😀");
        writer.WriteEndDocument();
        sink.AssertOutput("<r>é 😀</r>");
        Assert.Equal(0, sink.Flushes);
        writer.Flush();
        Assert.Equal(1, sink.Flushes);
        writer.Close();
        writer.Close();
        Assert.Equal(2, sink.Flushes);
        Assert.Equal(0, sink.Disposals);
        Assert.Equal(WriteState.Closed, writer.WriteState);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Omitted_declaration_empty_XML_S_and_epilog_keep_document_state(bool text)
    {
        using var sink = new Destination(text);
        using var writer = sink.Create();
        Assert.Equal(WriteState.Start, writer.WriteState);
        writer.WriteStartDocument(true);
        Assert.Equal(WriteState.Prolog, writer.WriteState);
        sink.AssertOutput("");
        writer.WriteWhitespace(null);
        writer.WriteWhitespace("");
        sink.AssertOutput("");
        writer.WriteWhitespace(" \t\r\n");
        writer.WriteStartElement("r");
        Assert.Equal(WriteState.Element, writer.WriteState);
        writer.WriteEndElement();
        Assert.Equal(WriteState.Content, writer.WriteState);
        writer.WriteComment("after");
        Assert.Equal(WriteState.Content, writer.WriteState);
        writer.WriteProcessingInstruction("done", "ok");
        Assert.Equal(WriteState.Content, writer.WriteState);
        writer.WriteWhitespace("");
        writer.WriteWhitespace("\r\n");
        Assert.Equal(WriteState.Content, writer.WriteState);
        writer.WriteEndDocument();
        sink.AssertOutput(" \t\r\n<r /><!--after--><?done ok?>\r\n");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Empty_prolog_whitespace_consumes_the_declaration_position(bool text)
    {
        using var sink = new Destination(text);
        using var writer = sink.Create();
        writer.WriteWhitespace("");
        Assert.Equal(WriteState.Prolog, writer.WriteState);
        Assert.Throws<InvalidOperationException>(() => writer.WriteStartDocument());
        Assert.Equal(WriteState.Error, writer.WriteState);
        sink.AssertOutput("");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Namespace_history_restores_aliases_and_binds_QName_values(bool text)
    {
        using var sink = new Destination(text);
        using var writer = sink.Create();
        writer.WriteStartElement("p", "r", "urn:outer");
        writer.WriteAttributeString("xmlns", "q", null, "urn:outer");
        Assert.Equal("q", writer.LookupPrefix("urn:outer"));
        writer.WriteStartAttribute("value");
        writer.WriteQualifiedName("item", "urn:outer");
        writer.WriteEndAttribute();
        writer.WriteStartElement("p", "child", "urn:inner");
        Assert.Equal("q", writer.LookupPrefix("urn:outer"));
        Assert.Equal("p", writer.LookupPrefix("urn:inner"));
        writer.WriteQualifiedName("item", "urn:outer");
        writer.WriteEndElement();
        Assert.Equal("q", writer.LookupPrefix("urn:outer"));
        Assert.Null(writer.LookupPrefix("urn:inner"));
        writer.WriteStartElement("p", "sibling", null);
        Assert.Equal("p", writer.LookupPrefix("urn:outer"));
        writer.WriteQualifiedName("plain", "");
        writer.WriteEndElement();
        Assert.Equal("q", writer.LookupPrefix("urn:outer"));
        writer.WriteEndDocument();
        sink.AssertOutput("<p:r xmlns:q=\"urn:outer\" value=\"q:item\" xmlns:p=\"urn:outer\"><p:child xmlns:p=\"urn:inner\">q:item</p:child><p:sibling>plain</p:sibling></p:r>");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Automatic_declarations_are_newest_first_and_explicit_confirmation_is_promoted(bool text)
    {
        using var sink = new Destination(text);
        using var writer = sink.Create();
        writer.WriteStartElement("p", "r", "urn:r");
        writer.WriteAttributeString("a", "first", "urn:a", "1");
        writer.WriteAttributeString("b", "second", "urn:b", "2");
        writer.WriteAttributeString("xmlns", "a", null, "urn:a");
        writer.WriteEndDocument();
        sink.AssertOutput("<p:r a:first=\"1\" b:second=\"2\" xmlns:a=\"urn:a\" xmlns:b=\"urn:b\" xmlns:p=\"urn:r\" />");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Ordinary_attribute_prefix_generation_counts_inherited_element_uses(bool text)
    {
        using var sink = new Destination(text);
        using var writer = sink.Create();
        writer.WriteStartElement("p", "r", "urn:r");
        writer.WriteAttributeString(null, "first", "urn:a", "1");
        Assert.Equal("p1", writer.LookupPrefix("urn:a"));
        writer.WriteStartElement("p", "child", "urn:r");
        writer.WriteAttributeString(null, "second", "urn:b", "2");
        Assert.Equal("p3", writer.LookupPrefix("urn:b"));
        writer.WriteEndElement();
        Assert.Null(writer.LookupPrefix("urn:b"));
        writer.WriteEndDocument();
        sink.AssertOutput("<p:r p1:first=\"1\" xmlns:p1=\"urn:a\" xmlns:p=\"urn:r\"><p:child p3:second=\"2\" xmlns:p3=\"urn:b\" /></p:r>");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Lexical_names_tokens_predefined_entities_and_split_CData_have_literal_output(bool text)
    {
        using var sink = new Destination(text);
        using var writer = sink.Create();
        writer.WriteStartElement("r");
        writer.WriteStartAttribute("names");
        writer.WriteName("p:名");
        writer.WriteString(" ");
        writer.WriteNmToken("9:a-b");
        writer.WriteEndAttribute();
        writer.WriteName("local");
        writer.WriteString(" ");
        writer.WriteNmToken("9:a-b");
        foreach (string name in new[] { "lt", "gt", "amp", "apos", "quot" }) writer.WriteEntityRef(name);
        writer.WriteCData("left]]>middle]]>right");
        writer.WriteEndDocument();
        sink.AssertOutput("<r names=\"p:名 9:a-b\">local 9:a-b&lt;&gt;&amp;&apos;&quot;<![CDATA[left]]]]><![CDATA[>middle]]]]><![CDATA[>right]]></r>");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Literal_layout_and_empty_versus_full_element_ends_are_preserved(bool text)
    {
        using var sink = new Destination(text);
        using var writer = sink.Create();
        writer.WriteStartElement("r");
        writer.WriteRaw("\r\n");
        writer.WriteRaw(new[] { 'x', '\t', ' ', 'y' }, 1, 2);
        writer.WriteStartElement("short");
        writer.WriteEndElement();
        writer.WriteStartElement("full");
        writer.WriteFullEndElement();
        writer.WriteStartElement("text");
        writer.WriteString("");
        writer.WriteEndElement();
        writer.WriteEndDocument();
        sink.AssertOutput("<r>\r\n\t <short /><full></full><text></text></r>");
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 4)]
    [InlineData(true, 4)]
    public void Ordinary_binhex_slices_and_empty_values_have_literal_output(bool text, int count)
    {
        using var sink = new Destination(text);
        using var writer = sink.Create();
        byte[] bytes = [99, 0, 1, 254, 255, 99];
        writer.WriteStartElement("r");
        writer.WriteBinHex(bytes, 1, count);
        Assert.Equal(WriteState.Content, writer.WriteState);
        writer.WriteEndDocument();
        sink.AssertOutput(count == 0 ? "<r />" : "<r>0001FEFF</r>");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Modal_base64_remains_outside_the_core_factory_profile(bool text)
    {
        using var sink = new Destination(text);
        using var writer = sink.Create();
        writer.WriteStartElement("r");
        Assert.Throws<NotSupportedException>(() => writer.WriteBase64([1, 2, 3], 0, 3));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Healthy_close_or_end_document_finishes_pending_attribute_and_elements_once(bool text, bool close)
    {
        using var sink = new Destination(text);
        var writer = sink.Create();
        writer.WriteStartElement("p", "r", "urn:r");
        writer.WriteStartElement("child");
        writer.WriteStartAttribute("a");
        writer.WriteString("é &");
        if (close) writer.Close();
        else
        {
            writer.WriteEndDocument();
            Assert.Equal(WriteState.Content, writer.WriteState);
            Assert.Equal(0, sink.Flushes);
            writer.Close();
        }
        writer.Close();
        sink.AssertOutput("<p:r xmlns:p=\"urn:r\"><child a=\"é &amp;\" /></p:r>");
        Assert.Equal(1, sink.Flushes);
        Assert.Equal(0, sink.Disposals);
        Assert.Equal(WriteState.Closed, writer.WriteState);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Ordinary_sink_IOException_is_primary_and_terminal_without_later_sink_effects(bool text, bool flush)
    {
        using var sink = new Destination(text);
        var writer = sink.Create();
        writer.WriteStartElement("r");
        writer.WriteString("before");
        var failure = new IOException("ordinary destination failure");
        sink.Failure = failure;
        Assert.Same(failure, Xunit.Record.Exception(() =>
        {
            if (flush) writer.Flush();
            else writer.WriteString("next");
        }));
        Assert.Equal(WriteState.Error, writer.WriteState);
        var effects = (sink.Writes, sink.Flushes, sink.Disposals, sink.Output);
        Assert.Throws<InvalidOperationException>(() => writer.WriteString("later"));
        Assert.Throws<InvalidOperationException>(() => writer.Flush());
        Assert.Throws<InvalidOperationException>(() => writer.WriteEndDocument());
        writer.Close();
        writer.Close();
        Assert.Equal(effects, (sink.Writes, sink.Flushes, sink.Disposals, sink.Output));
        sink.AssertOutput("<r>before");
        Assert.Equal(0, sink.Disposals);
        Assert.Equal(WriteState.Closed, writer.WriteState);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Empty_close_flushes_once_but_explicit_end_requires_a_root(bool text)
    {
        using var empty = new Destination(text);
        var writer = empty.Create();
        writer.Close();
        writer.Close();
        empty.AssertOutput("");
        Assert.Equal(1, empty.Flushes);
        Assert.Equal(0, empty.Disposals);

        using var missing = new Destination(text);
        var incomplete = missing.Create();
        Assert.Throws<InvalidOperationException>(() => incomplete.WriteEndDocument());
        Assert.Equal(WriteState.Error, incomplete.WriteState);
        incomplete.Close();
        missing.AssertOutput("");
        Assert.Equal(0, missing.Flushes);
        Assert.Equal(0, missing.Disposals);
    }

    private sealed class Destination : IDisposable
    {
        private readonly ByteSink? bytes;
        private readonly CharacterSink? chars;
        internal int Writes, Flushes, Disposals;
        internal IOException? Failure;
        internal Destination(bool text)
        {
            if (text) chars = new CharacterSink(this);
            else bytes = new ByteSink(this);
        }
        internal string Output => chars?.ToString() ?? Encoding.UTF8.GetString(bytes!.ToArray());
        internal CoreXmlWriter Create(XmlSerializerOptions? options = null)
        {
            options ??= new();
            return chars is not null ? options.CreateCandidateWriter(chars) : options.CreateCandidateWriter(bytes!);
        }
        internal void AssertOutput(string expected)
        {
            Assert.Equal(expected, Output);
            if (bytes is not null) Assert.Equal(Encoding.UTF8.GetBytes(expected), bytes.ToArray());
        }
        internal void Write() { Writes++; if (Failure is not null) throw Failure; }
        internal void Flush() { Flushes++; if (Failure is not null) throw Failure; }
        public void Dispose() { bytes?.Dispose(); chars?.Dispose(); }

        private sealed class ByteSink(Destination owner) : MemoryStream
        {
            public override void Write(ReadOnlySpan<byte> buffer)
            {
                byte[] copy = buffer.ToArray();
                Write(copy, 0, copy.Length);
            }
            public override void Write(byte[] buffer, int offset, int count) { owner.Write(); base.Write(buffer, offset, count); }
            public override void Flush() => owner.Flush();
            protected override void Dispose(bool disposing) { owner.Disposals++; base.Dispose(disposing); }
        }
        private sealed class CharacterSink(Destination owner) : StringWriter(CultureInfo.InvariantCulture)
        {
            public override void Write(string? value) { owner.Write(); base.Write(value); }
            public override void Flush() => owner.Flush();
            protected override void Dispose(bool disposing) { owner.Disposals++; base.Dispose(disposing); }
        }
    }
}

using System.Buffers;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Experimental.Reader;
using System.Text.Xml.Experimental.Writer;
using System.Xml;
using System.Xml.Linq;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class FifthEditionWriterContextTests
{
    private const string Xml = "http://www.w3.org/XML/1998/namespace";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Context_is_inherited_overridden_cleared_and_restored_at_each_end(bool fullEnd)
    {
        var sink = new ArrayBufferWriter<byte>();
        using var candidate = new FifthEditionXmlWriter(sink, namespaceAware: true);
        using var native = XmlWriter.Create(new StringBuilder(), Settings());
        void Step(Action<XmlWriter> action, string lang, XmlSpace space)
        {
            action(native);
            action(candidate);
            Assert.Equal(lang, native.XmlLang ?? "");
            Assert.Equal(space, native.XmlSpace);
            Assert.Equal(lang, candidate.XmlLang);
            Assert.Equal(space, candidate.XmlSpace);
        }
        void End(XmlWriter w) { if (fullEnd) w.WriteFullEndElement(); else w.WriteEndElement(); }

        Step(_ => { }, "", XmlSpace.None);
        Step(w => w.WriteStartElement("r"), "", XmlSpace.None);
        Step(w => w.WriteAttributeString("lang", "ignored"), "", XmlSpace.None);
        Step(w => w.WriteAttributeString("space", "preserve"), "", XmlSpace.None);
        Step(w => w.WriteAttributeString("xml", "lang", Xml, "en"), "en", XmlSpace.None);
        Step(w => w.WriteAttributeString("xml", "space", Xml, "preserve"), "en", XmlSpace.Preserve);
        Step(w => w.WriteStartElement("inherited"), "en", XmlSpace.Preserve);
        Step(End, "en", XmlSpace.Preserve);
        Step(w => w.WriteStartElement("override"), "en", XmlSpace.Preserve);
        Step(w => w.WriteAttributeString("xml", "lang", Xml, "fr"), "fr", XmlSpace.Preserve);
        Step(w => w.WriteAttributeString("xml", "space", Xml, "default"), "fr", XmlSpace.Default);
        Step(w => w.WriteStartElement("clear"), "fr", XmlSpace.Default);
        Step(w => w.WriteAttributeString("xml", "lang", Xml, ""), "", XmlSpace.Default);
        Step(End, "fr", XmlSpace.Default);
        Step(End, "en", XmlSpace.Preserve);
        Step(w => w.WriteStartElement("sibling"), "en", XmlSpace.Preserve);
        Step(End, "en", XmlSpace.Preserve);
        Step(End, "", XmlSpace.None);
    }

    [Theory]
    [InlineData("lang", "f", "r")]
    [InlineData("space", "pre", "serve")]
    public void Partial_attribute_keeps_inherited_context_until_end_attribute(string name, string first, string last)
    {
        var sink = new ArrayBufferWriter<byte>();
        using var candidate = new FifthEditionXmlWriter(sink, namespaceAware: true);
        using var native = XmlWriter.Create(new StringBuilder(), Settings());
        foreach (XmlWriter w in new XmlWriter[] { native, candidate })
        {
            w.WriteStartElement("r");
            w.WriteAttributeString("xml", "lang", Xml, "en");
            w.WriteAttributeString("xml", "space", Xml, "default");
            w.WriteStartElement("c");
            w.WriteStartAttribute("xml", name, Xml);
        }
        void EqualContext()
        {
            Assert.Equal(native.XmlLang, candidate.XmlLang);
            Assert.Equal(native.XmlSpace, candidate.XmlSpace);
        }
        EqualContext();
        native.WriteString(first); candidate.WriteString(first); EqualContext();
        native.WriteString(last); candidate.WriteString(last); EqualContext();
        Assert.Equal("en", candidate.XmlLang);
        Assert.Equal(XmlSpace.Default, candidate.XmlSpace);
        native.WriteEndAttribute(); candidate.WriteEndAttribute(); EqualContext();
        Assert.Equal(name == "lang" ? "fr" : "en", candidate.XmlLang);
        Assert.Equal(name == "space" ? XmlSpace.Preserve : XmlSpace.Default, candidate.XmlSpace);
        native.WriteEndElement(); candidate.WriteEndElement(); EqualContext();
        native.WriteEndElement(); candidate.WriteEndElement();
        // With no active element, native returns null; the adapter retains its empty-string contract.
        Assert.Null(native.XmlLang); Assert.Equal(string.Empty, candidate.XmlLang);
        Assert.Equal(XmlSpace.None, candidate.XmlSpace);
    }

    [Theory]
    [InlineData("default")]
    [InlineData("preserve")]
    [InlineData(" default ")]
    [InlineData("\t\r\npreserve\n\r\t")]
    [InlineData("")]
    [InlineData("Preserve")]
    [InlineData("invalid")]
    [InlineData("pre serve")]
    [InlineData("\u00a0preserve\u00a0")]
    public void Xml_space_acceptance_and_whitespace_token_semantics_use_real_native_writer(string value)
    {
        // Deliberately ask the native implementation: do not infer trim/token rules from the spec.
        using var nativeBytes = new MemoryStream();
        using var native = XmlWriter.Create(nativeBytes, Settings());
        var sink = new ArrayBufferWriter<byte>();
        using var candidate = new FifthEditionXmlWriter(sink, namespaceAware: true);
        native.WriteStartElement("r"); candidate.WriteStartElement("r");
        native.WriteStartAttribute("xml", "space", Xml);
        candidate.WriteStartAttribute("xml", "space", Xml);
        var nativeError = Xunit.Record.Exception(() => { native.WriteString(value); native.WriteEndAttribute(); });
        var candidateError = Xunit.Record.Exception(() => { candidate.WriteString(value); candidate.WriteEndAttribute(); });
        if (nativeError is not null)
        {
            Assert.NotNull(candidateError);
            Assert.Equal(WriteState.Error, candidate.WriteState);
            Assert.Empty(sink.WrittenSpan.ToArray());
            Assert.Throws<InvalidOperationException>(() => candidate.Flush());
            return;
        }
        Assert.Null(candidateError);
        Assert.Equal(native.XmlSpace, candidate.XmlSpace);
        native.WriteFullEndElement(); native.Flush();
        candidate.WriteFullEndElement(); candidate.Flush();
        Assert.Equal(nativeBytes.ToArray(), sink.WrittenSpan.ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Structured_dom_consumer_preserves_wire_and_reader_context_in_following_siblings(bool useDocument)
    {
        // Only implicit xml binding; explicit xmlns declarations are outside the adapter contract.
        var tree = new XElement("r", new XAttribute(XNamespace.Xml + "lang", "en"),
            new XAttribute(XNamespace.Xml + "space", "preserve"),
            new XElement("c", new XAttribute(XNamespace.Xml + "lang", ""),
                new XAttribute(XNamespace.Xml + "space", "default"), "first"),
            new XElement("s", "second"));
        var document = new XmlDocument();
        document.LoadXml(tree.ToString(SaveOptions.DisableFormatting));
        void Write(XmlWriter w) { if (useDocument) document.DocumentElement!.WriteTo(w); else tree.WriteTo(w); }
        using var nativeBytes = new MemoryStream();
        using (var native = XmlWriter.Create(nativeBytes, Settings())) Write(native);
        var sink = new ArrayBufferWriter<byte>();
        using (var candidate = new FifthEditionXmlWriter(sink, namespaceAware: true)) Write(candidate);
        byte[] bytes = sink.WrittenSpan.ToArray();
        Assert.Equal(nativeBytes.ToArray(), bytes);
        Assert.Equal("<r xml:lang=\"en\" xml:space=\"preserve\"><c xml:lang=\"\" xml:space=\"default\">first</c><s>second</s></r>", Encoding.UTF8.GetString(bytes));
        using var reader = new CandidateXmlReader(new StringReader(Encoding.UTF8.GetString(bytes)), bufferSize: 1);
        var contexts = new List<string>();
        while (reader.Read())
            contexts.Add($"{reader.NodeType}|{reader.Name}|{reader.XmlLang}|{reader.XmlSpace}");
        Assert.Equal(new[] {
            "Element|r|en|Preserve", "Element|c||Default", "Text|||Default",
            "EndElement|c||Default", "Element|s|en|Preserve", "Text||en|Preserve",
            "EndElement|s|en|Preserve", "EndElement|r|en|Preserve" }, contexts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Namespace_free_properties_remain_empty_even_for_plain_lang_and_space(bool explicitFalse)
    {
        var sink = new ArrayBufferWriter<byte>();
        using var w = explicitFalse ? new FifthEditionXmlWriter(sink, namespaceAware: false) : new FifthEditionXmlWriter(sink);
        void Context() { Assert.Equal("", w.XmlLang); Assert.Equal(XmlSpace.None, w.XmlSpace); }
        Context(); w.WriteStartElement("r");
        w.WriteAttributeString("lang", "en"); w.WriteAttributeString("space", "preserve"); Context();
        w.WriteStartElement("c"); Context(); w.WriteEndElement(); Context();
        w.WriteFullEndElement(); Context();
        Assert.Equal("<r lang=\"en\" space=\"preserve\"><c/></r>"u8.ToArray(), sink.WrittenSpan.ToArray());
    }

    [Fact]
    public void Reader_observes_empty_override_then_restores_context_for_following_sibling()
    {
        var sink = new ArrayBufferWriter<byte>();
        using (var w = new FifthEditionXmlWriter(sink, namespaceAware: true))
        {
            w.WriteStartElement("r");
            w.WriteAttributeString("xml", "lang", Xml, "en");
            w.WriteAttributeString("xml", "space", Xml, "preserve");
            w.WriteStartElement("empty");
            w.WriteAttributeString("xml", "lang", Xml, "");
            w.WriteAttributeString("xml", "space", Xml, "default");
            w.WriteEndElement();
            w.WriteStartElement("sibling"); w.WriteEndElement();
            w.WriteEndElement();
        }
        Assert.Equal("<r xml:lang=\"en\" xml:space=\"preserve\"><empty xml:lang=\"\" xml:space=\"default\"/><sibling/></r>"u8.ToArray(), sink.WrittenSpan.ToArray());
        using var reader = new CandidateXmlReader(new StringReader(Encoding.UTF8.GetString(sink.WrittenSpan)), bufferSize: 1);
        Assert.True(reader.Read());
        Assert.True(reader.Read()); Assert.True(reader.IsEmptyElement);
        Assert.Equal("", reader.XmlLang); Assert.Equal(CoreXmlSpace.Default, reader.XmlSpace);
        Assert.True(reader.Read()); Assert.Equal("sibling", reader.Name); Assert.True(reader.IsEmptyElement);
        Assert.Equal("en", reader.XmlLang); Assert.Equal(CoreXmlSpace.Preserve, reader.XmlSpace);
        Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType);
        Assert.Equal("en", reader.XmlLang); Assert.Equal(CoreXmlSpace.Preserve, reader.XmlSpace);
        Assert.False(reader.Read());
    }

    private static XmlWriterSettings Settings() => new()
    {
        OmitXmlDeclaration = true,
        Encoding = new UTF8Encoding(false),
        NewLineHandling = NewLineHandling.Entitize,
        CloseOutput = false
    };
}

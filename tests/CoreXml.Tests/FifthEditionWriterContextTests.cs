using System.Buffers;
using System.Text;
using CoreXml.Internal.Reader;
using CoreXml.Internal.Writer;
using System.Xml;
using System.Xml.Linq;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class FifthEditionWriterContextTests
{
    private const string Xml = "http://www.w3.org/XML/1998/namespace";
    [TestCase(false)]
    [TestCase(true)]
    public void Context_is_inherited_overridden_cleared_and_restored_at_each_end(bool fullEnd)
    {
        var sink = new ArrayBufferWriter<byte>();
        using var candidate = new CoreUtf8XmlWriter(sink, namespaceAware: true);
        using var native = XmlWriter.Create(new StringBuilder(), Settings());
        void Step(Action<XmlWriter> nativeAction, Action<CoreXmlWriter> ownedAction, string lang, XmlSpace space)
        {
            nativeAction(native);
            ownedAction(candidate);
            (native.XmlLang ?? "").ShouldBe(lang);
            native.XmlSpace.ShouldBe(space);
            candidate.XmlLang.ShouldBe(lang);
            candidate.XmlSpace.ShouldBe(OwnedSpace(space));
        }
        void EndNative(XmlWriter w) { if (fullEnd) w.WriteFullEndElement(); else w.WriteEndElement(); }
        void EndOwned(CoreXmlWriter w) { if (fullEnd) w.WriteFullEndElement(); else w.WriteEndElement(); }

        Step(_ => { }, _ => { }, "", XmlSpace.None);
        Step(w => w.WriteStartElement("r"), w => w.WriteStartElement("r"), "", XmlSpace.None);
        Step(w => w.WriteAttributeString("lang", "ignored"), w => w.WriteAttributeString("lang", "ignored"), "", XmlSpace.None);
        Step(w => w.WriteAttributeString("space", "preserve"), w => w.WriteAttributeString("space", "preserve"), "", XmlSpace.None);
        Step(w => w.WriteAttributeString("xml", "lang", Xml, "en"), w => w.WriteAttributeString("xml", "lang", Xml, "en"), "en", XmlSpace.None);
        Step(w => w.WriteAttributeString("xml", "space", Xml, "preserve"), w => w.WriteAttributeString("xml", "space", Xml, "preserve"), "en", XmlSpace.Preserve);
        Step(w => w.WriteStartElement("inherited"), w => w.WriteStartElement("inherited"), "en", XmlSpace.Preserve);
        Step(EndNative, EndOwned, "en", XmlSpace.Preserve);
        Step(w => w.WriteStartElement("override"), w => w.WriteStartElement("override"), "en", XmlSpace.Preserve);
        Step(w => w.WriteAttributeString("xml", "lang", Xml, "fr"), w => w.WriteAttributeString("xml", "lang", Xml, "fr"), "fr", XmlSpace.Preserve);
        Step(w => w.WriteAttributeString("xml", "space", Xml, "default"), w => w.WriteAttributeString("xml", "space", Xml, "default"), "fr", XmlSpace.Default);
        Step(w => w.WriteStartElement("clear"), w => w.WriteStartElement("clear"), "fr", XmlSpace.Default);
        Step(w => w.WriteAttributeString("xml", "lang", Xml, ""), w => w.WriteAttributeString("xml", "lang", Xml, ""), "", XmlSpace.Default);
        Step(EndNative, EndOwned, "fr", XmlSpace.Default);
        Step(EndNative, EndOwned, "en", XmlSpace.Preserve);
        Step(w => w.WriteStartElement("sibling"), w => w.WriteStartElement("sibling"), "en", XmlSpace.Preserve);
        Step(EndNative, EndOwned, "en", XmlSpace.Preserve);
        Step(EndNative, EndOwned, "", XmlSpace.None);
    }
    [TestCase("lang","f","r")]
    [TestCase("space","pre","serve")]
    public void Partial_attribute_keeps_inherited_context_until_end_attribute(string name, string first, string last)
    {
        var sink = new ArrayBufferWriter<byte>();
        using var candidate = new CoreUtf8XmlWriter(sink, namespaceAware: true);
        using var native = XmlWriter.Create(new StringBuilder(), Settings());
        native.WriteStartElement("r");
        native.WriteAttributeString("xml", "lang", Xml, "en");
        native.WriteAttributeString("xml", "space", Xml, "default");
        native.WriteStartElement("c");
        native.WriteStartAttribute("xml", name, Xml);
        candidate.WriteStartElement("r");
        candidate.WriteAttributeString("xml", "lang", Xml, "en");
        candidate.WriteAttributeString("xml", "space", Xml, "default");
        candidate.WriteStartElement("c");
        candidate.WriteStartAttribute("xml", name, Xml);
        void EqualContext()
        {
            candidate.XmlLang.ShouldBe(native.XmlLang);
            candidate.XmlSpace.ShouldBe(OwnedSpace(native.XmlSpace));
        }
        EqualContext();
        native.WriteString(first); candidate.WriteString(first); EqualContext();
        native.WriteString(last); candidate.WriteString(last); EqualContext();
        candidate.XmlLang.ShouldBe("en");
        candidate.XmlSpace.ShouldBe(CoreXmlSpace.Default);
        native.WriteEndAttribute(); candidate.WriteEndAttribute(); EqualContext();
        candidate.XmlLang.ShouldBe(string.Equals(name, "lang", StringComparison.Ordinal) ? "fr" : "en");
        candidate.XmlSpace.ShouldBe(string.Equals(name, "space", StringComparison.Ordinal) ? CoreXmlSpace.Preserve : CoreXmlSpace.Default);
        native.WriteEndElement(); candidate.WriteEndElement(); EqualContext();
        native.WriteEndElement(); candidate.WriteEndElement();
        // With no active element, native returns null; the adapter retains its empty-string contract.
        native.XmlLang.ShouldBeNull(); candidate.XmlLang.ShouldBe(string.Empty);
        candidate.XmlSpace.ShouldBe(CoreXmlSpace.None);
    }
    [TestCase("default")]
    [TestCase("preserve")]
    [TestCase(" default ")]
    [TestCase("\t\r\npreserve\n\r\t")]
    [TestCase("")]
    [TestCase("Preserve")]
    [TestCase("invalid")]
    [TestCase("pre serve")]
    [TestCase("\u00a0preserve\u00a0")]
    public void Xml_space_acceptance_and_whitespace_token_semantics_use_real_native_writer(string value)
    {
        // Deliberately ask the native implementation: do not infer trim/token rules from the spec.
        using var nativeBytes = new MemoryStream();
        using var native = XmlWriter.Create(nativeBytes, Settings());
        var sink = new ArrayBufferWriter<byte>();
        using var candidate = new CoreUtf8XmlWriter(sink, namespaceAware: true);
        native.WriteStartElement("r"); candidate.WriteStartElement("r");
        native.WriteStartAttribute("xml", "space", Xml);
        candidate.WriteStartAttribute("xml", "space", Xml);
        var nativeError = TestRecord.Exception(() => { native.WriteString(value); native.WriteEndAttribute(); });
        var candidateError = TestRecord.Exception(() => { candidate.WriteString(value); candidate.WriteEndAttribute(); });
        if (nativeError is not null)
        {
            candidateError.ShouldNotBeNull();
            candidate.WriteState.ShouldBe(CoreXmlWriteState.Error);
            sink.WrittenSpan.ToArray().ShouldBeEmpty();
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => candidate.Flush());
            return;
        }
        candidateError.ShouldBeNull();
        candidate.XmlSpace.ShouldBe(OwnedSpace(native.XmlSpace));
        native.WriteFullEndElement(); native.Flush();
        candidate.WriteFullEndElement(); candidate.Flush();
        sink.WrittenSpan.ToArray().ShouldBe(nativeBytes.ToArray());
    }
    [TestCase(false)]
    [TestCase(true)]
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
        using (var candidate = new CoreUtf8XmlWriter(sink, namespaceAware: true)) Write(new CoreXmlFrameworkWriter(candidate));
        byte[] bytes = sink.WrittenSpan.ToArray();
        bytes.ShouldBe(nativeBytes.ToArray());
        Encoding.UTF8.GetString(bytes).ShouldBe("<r xml:lang=\"en\" xml:space=\"preserve\"><c xml:lang=\"\" xml:space=\"default\">first</c><s>second</s></r>");
        using var reader = new Utf16ConformanceXmlReader(new StringReader(Encoding.UTF8.GetString(bytes)), bufferSize: 1, historicalExperimentalSemantics: true);
        var contexts = new List<string>();
        while (reader.Read())
            contexts.Add($"{reader.NodeType}|{reader.Name}|{reader.XmlLang}|{reader.XmlSpace}");
        NUnit.Framework.Assert.That(contexts, Is.EqualTo(new[] {
            "Element|r|en|Preserve", "Element|c||Default", "Text|||Default",
            "EndElement|c||Default", "Element|s|en|Preserve", "Text||en|Preserve",
            "EndElement|s|en|Preserve", "EndElement|r|en|Preserve" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Namespace_free_properties_remain_empty_even_for_plain_lang_and_space(bool explicitFalse)
    {
        var sink = new ArrayBufferWriter<byte>();
        using var w = explicitFalse ? new CoreUtf8XmlWriter(sink, namespaceAware: false) : new CoreUtf8XmlWriter(sink);
        void Context() { w.XmlLang.ShouldBe(""); w.XmlSpace.ShouldBe(CoreXmlSpace.None); }
        Context(); w.WriteStartElement("r");
        w.WriteAttributeString("lang", "en"); w.WriteAttributeString("space", "preserve"); Context();
        w.WriteStartElement("c"); Context(); w.WriteEndElement(); Context();
        w.WriteFullEndElement(); Context();
        sink.WrittenSpan.ToArray().ShouldBe("<r lang=\"en\" space=\"preserve\"><c/></r>"u8.ToArray());
    }

    [Test]
    public void Reader_observes_empty_override_then_restores_context_for_following_sibling()
    {
        var sink = new ArrayBufferWriter<byte>();
        using (var w = new CoreUtf8XmlWriter(sink, namespaceAware: true))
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
        sink.WrittenSpan.ToArray().ShouldBe("<r xml:lang=\"en\" xml:space=\"preserve\"><empty xml:lang=\"\" xml:space=\"default\"/><sibling/></r>"u8.ToArray());
        using var reader = new Utf16ConformanceXmlReader(new StringReader(Encoding.UTF8.GetString(sink.WrittenSpan)), bufferSize: 1, historicalExperimentalSemantics: true);
        reader.Read().ShouldBeTrue();
        reader.Read().ShouldBeTrue(); reader.IsEmptyElement.ShouldBeTrue();
        reader.XmlLang.ShouldBe(""); reader.XmlSpace.ShouldBe(CoreXmlSpace.Default);
        reader.Read().ShouldBeTrue(); reader.Name.ShouldBe("sibling"); reader.IsEmptyElement.ShouldBeTrue();
        reader.XmlLang.ShouldBe("en"); reader.XmlSpace.ShouldBe(CoreXmlSpace.Preserve);
        reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
        reader.XmlLang.ShouldBe("en"); reader.XmlSpace.ShouldBe(CoreXmlSpace.Preserve);
        reader.Read().ShouldBeFalse();
    }

    private static CoreXmlSpace OwnedSpace(XmlSpace space) => space switch
    {
        XmlSpace.None => CoreXmlSpace.None,
        XmlSpace.Default => CoreXmlSpace.Default,
        XmlSpace.Preserve => CoreXmlSpace.Preserve,
        _ => throw new ArgumentOutOfRangeException(nameof(space))
    };

    private static XmlWriterSettings Settings() => new()
    {
        OmitXmlDeclaration = true,
        Encoding = new UTF8Encoding(false),
        NewLineHandling = NewLineHandling.Entitize,
        CloseOutput = false
    };
}

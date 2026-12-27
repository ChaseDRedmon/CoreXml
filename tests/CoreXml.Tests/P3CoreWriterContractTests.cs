using System.Globalization;
using System.Text;
using CoreXml;
using WriteState = CoreXml.CoreXmlWriteState;
using CoreWriter = CoreXml.Internal.Writer.CoreUtf8XmlWriter;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// Ordinary qualification of the actual Core factories, not the experimental constructor
// or public serializer selection. Literal expectations are independent of native output.
public sealed class P3CoreWriterContractTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void Repeated_writer_events_keep_argument_order_and_exact_output(bool text)
    {
        using var sink = new Destination(text);
        using var writer = sink.Create();
        writer.WriteStartElement("r");
        writer.WriteStartAttribute(null, "kind", null);
        writer.WriteString("a&b");
        writer.WriteEndAttribute();
        writer.WriteStartElement("p", "first", "urn:p");
        writer.WriteString("one < two");
        writer.WriteEndElement();
        writer.WriteStartElement("second");
        writer.WriteFullEndElement();
        writer.WriteEndElement();
        sink.AssertOutput("<r kind=\"a&amp;b\"><p:first xmlns:p=\"urn:p\">one &lt; two</p:first><second></second></r>");
        writer.WriteState.ShouldBe(WriteState.Content);
        sink.Disposals.ShouldBe(0);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Factory_freezes_options_and_exposes_detached_settings(bool text)
    {
        using var sink = new Destination(text);
        var options = new XmlSerializerOptions();
        using var writer = sink.Create(options);
        writer.ShouldBeOfType<CoreWriter>();
        writer.GetType().Assembly.ShouldBe(typeof(XmlSerializerOptions).Assembly);
        options.IsReadOnly.ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.MaxDepth = 8);
        var settings = writer.Settings.ShouldBeOfType<CoreXmlWriterSettings>();
        var next = writer.Settings.ShouldBeOfType<CoreXmlWriterSettings>();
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
            member.GetMethod.ShouldNotBeNull();
            member.SetMethod.ShouldBeNull();
        }
        next.Encoding.ShouldNotBeSameAs(settings.Encoding);
        foreach (var observation in new[] { settings, next, writer.Settings.ShouldBeOfType<CoreXmlWriterSettings>() })
        {
            observation.Encoding.CodePage.ShouldBe(text ? Encoding.Unicode.CodePage : Encoding.UTF8.CodePage);
            observation.XmlEdition.ShouldBe(Xml10Edition.Fifth);
            observation.XmlEdition.ShouldBe(options.XmlEdition);
            observation.OmitXmlDeclaration.ShouldBeTrue();
            observation.CloseOutput.ShouldBeFalse();
            observation.Indent.ShouldBeFalse();
            observation.CheckCharacters.ShouldBeTrue();
            observation.ConformanceLevel.ShouldBe(CoreXmlConformanceLevel.Document);
            observation.NewLineHandling.ShouldBe(CoreXmlNewLineHandling.Entitize);
            observation.Async.ShouldBeFalse();
        }
        writer.WriteStartDocument();
        writer.WriteStartElement("r");
        writer.WriteEndElement();
        sink.AssertOutput("<r />");
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Encoding_observation_is_detached_and_destination_remains_borrowed(bool text)
    {
        using var sink = new Destination(text);
        var writer = sink.Create();
        var encoding = writer.Settings.ShouldBeOfType<CoreXmlWriterSettings>().Encoding;
        encoding.EncoderFallback = new EncoderReplacementFallback("?");
        writer.Settings!.Encoding.ShouldNotBeSameAs(encoding);
        writer.WriteStartDocument(false);
        writer.WriteStartElement("r");
        writer.WriteString("é 😀");
        writer.WriteEndDocument();
        sink.AssertOutput("<r>é 😀</r>");
        sink.Flushes.ShouldBe(0);
        writer.Flush();
        sink.Flushes.ShouldBe(1);
        writer.Close();
        writer.Close();
        sink.Flushes.ShouldBe(2);
        sink.Disposals.ShouldBe(0);
        writer.WriteState.ShouldBe(WriteState.Closed);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Omitted_declaration_empty_XML_S_and_epilog_keep_document_state(bool text)
    {
        using var sink = new Destination(text);
        using var writer = sink.Create();
        writer.WriteState.ShouldBe(WriteState.Start);
        writer.WriteStartDocument(true);
        writer.WriteState.ShouldBe(WriteState.Prolog);
        sink.AssertOutput("");
        writer.WriteWhitespace(null);
        writer.WriteWhitespace("");
        sink.AssertOutput("");
        writer.WriteWhitespace(" \t\r\n");
        writer.WriteStartElement("r");
        writer.WriteState.ShouldBe(WriteState.Element);
        writer.WriteEndElement();
        writer.WriteState.ShouldBe(WriteState.Content);
        writer.WriteComment("after");
        writer.WriteState.ShouldBe(WriteState.Content);
        writer.WriteProcessingInstruction("done", "ok");
        writer.WriteState.ShouldBe(WriteState.Content);
        writer.WriteWhitespace("");
        writer.WriteWhitespace("\r\n");
        writer.WriteState.ShouldBe(WriteState.Content);
        writer.WriteEndDocument();
        sink.AssertOutput(" \t\r\n<r /><!--after--><?done ok?>\r\n");
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Empty_prolog_whitespace_consumes_the_declaration_position(bool text)
    {
        using var sink = new Destination(text);
        using var writer = sink.Create();
        writer.WriteWhitespace("");
        writer.WriteState.ShouldBe(WriteState.Prolog);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.WriteStartDocument());
        writer.WriteState.ShouldBe(WriteState.Error);
        sink.AssertOutput("");
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Namespace_history_restores_aliases_and_binds_QName_values(bool text)
    {
        using var sink = new Destination(text);
        using var writer = sink.Create();
        writer.WriteStartElement("p", "r", "urn:outer");
        writer.WriteAttributeString("xmlns", "q", null, "urn:outer");
        writer.LookupPrefix("urn:outer").ShouldBe("q");
        writer.WriteStartAttribute("value");
        writer.WriteQualifiedName("item", "urn:outer");
        writer.WriteEndAttribute();
        writer.WriteStartElement("p", "child", "urn:inner");
        writer.LookupPrefix("urn:outer").ShouldBe("q");
        writer.LookupPrefix("urn:inner").ShouldBe("p");
        writer.WriteQualifiedName("item", "urn:outer");
        writer.WriteEndElement();
        writer.LookupPrefix("urn:outer").ShouldBe("q");
        writer.LookupPrefix("urn:inner").ShouldBeNull();
        writer.WriteStartElement("p", "sibling", null);
        writer.LookupPrefix("urn:outer").ShouldBe("p");
        writer.WriteQualifiedName("plain", "");
        writer.WriteEndElement();
        writer.LookupPrefix("urn:outer").ShouldBe("q");
        writer.WriteEndDocument();
        sink.AssertOutput("<p:r xmlns:q=\"urn:outer\" value=\"q:item\" xmlns:p=\"urn:outer\"><p:child xmlns:p=\"urn:inner\">q:item</p:child><p:sibling>plain</p:sibling></p:r>");
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Prefix_lookup_preserves_implicit_and_shadowed_history_with_lazy_tracking(bool text)
    {
        using var sink = new Destination(text);
        using var writer = sink.Create();
        const string xml = "http://www.w3.org/XML/1998/namespace", xmlns = "http://www.w3.org/2000/xmlns/";
        writer.LookupPrefix("").ShouldBe("");
        writer.LookupPrefix(xml).ShouldBe("xml");
        writer.LookupPrefix(xmlns).ShouldBe("xmlns");
        writer.LookupPrefix("urn:absent").ShouldBeNull();
        writer.WriteStartElement("q", "r", "urn:a");
        writer.WriteAttributeString("xmlns", "p", null, "urn:a");
        writer.LookupPrefix("urn:a").ShouldBe("p");
        writer.WriteStartElement("p", "shadow", "urn:b");
        writer.LookupPrefix("urn:b").ShouldBe("p");
        // Native stops at the newest URI match, even when another alias is visible.
        writer.LookupPrefix("urn:a").ShouldBeNull();
        writer.WriteEndElement();
        writer.LookupPrefix("urn:a").ShouldBe("p");
        writer.WriteStartElement(null, "inherited", "urn:a");
        writer.WriteEndElement();
        writer.WriteStartElement("", "defaulted", "urn:d");
        writer.LookupPrefix("urn:d").ShouldBe("");
        writer.LookupPrefix("urn:a").ShouldBe("p");
        writer.LookupPrefix("").ShouldBeNull();
        writer.WriteStartElement("", "reset", "");
        writer.LookupPrefix("").ShouldBe("");
        writer.LookupPrefix("urn:d").ShouldBeNull();
        writer.WriteEndElement();
        writer.LookupPrefix("urn:d").ShouldBe("");
        writer.WriteEndElement();
        writer.LookupPrefix("").ShouldBe("");
        writer.LookupPrefix(xml).ShouldBe("xml");
        writer.LookupPrefix(xmlns).ShouldBe("xmlns");
        writer.WriteEndDocument();
        sink.AssertOutput("<q:r xmlns:p=\"urn:a\" xmlns:q=\"urn:a\"><p:shadow xmlns:p=\"urn:b\" /><p:inherited /><defaulted xmlns=\"urn:d\"><reset xmlns=\"\" /></defaulted></q:r>");
    }
    [TestCase(false)]
    [TestCase(true)]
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
    [TestCase(false)]
    [TestCase(true)]
    public void Ordinary_attribute_prefix_generation_counts_inherited_element_uses(bool text)
    {
        using var sink = new Destination(text);
        using var writer = sink.Create();
        writer.WriteStartElement("p", "r", "urn:r");
        writer.WriteAttributeString(null, "first", "urn:a", "1");
        writer.LookupPrefix("urn:a").ShouldBe("p1");
        writer.WriteStartElement("p", "child", "urn:r");
        writer.WriteAttributeString(null, "second", "urn:b", "2");
        writer.LookupPrefix("urn:b").ShouldBe("p3");
        writer.WriteEndElement();
        writer.LookupPrefix("urn:b").ShouldBeNull();
        writer.WriteEndDocument();
        sink.AssertOutput("<p:r p1:first=\"1\" xmlns:p1=\"urn:a\" xmlns:p=\"urn:r\"><p:child p3:second=\"2\" xmlns:p3=\"urn:b\" /></p:r>");
    }
    [TestCase(false)]
    [TestCase(true)]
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
    [TestCase(false)]
    [TestCase(true)]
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
    [TestCase(false,0)]
    [TestCase(true,0)]
    [TestCase(false,4)]
    [TestCase(true,4)]
    public void Ordinary_binhex_slices_and_empty_values_have_literal_output(bool text, int count)
    {
        using var sink = new Destination(text);
        using var writer = sink.Create();
        byte[] bytes = [99, 0, 1, 254, 255, 99];
        writer.WriteStartElement("r");
        writer.WriteBinHex(bytes, 1, count);
        writer.WriteState.ShouldBe(WriteState.Content);
        writer.WriteEndDocument();
        sink.AssertOutput(count == 0 ? "<r />" : "<r>0001FEFF</r>");
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Modal_base64_remains_outside_the_core_factory_profile(bool text)
    {
        using var sink = new Destination(text);
        using var writer = sink.Create();
        writer.WriteStartElement("r");
        // Retained historical refusal ID: the ordinary factory now admits literal Base64.
        writer.WriteBase64([1, 2, 3], 0, 3);
        writer.WriteEndDocument();
        sink.AssertOutput("<r>AQID</r>");
    }
    [TestCase(false,false)]
    [TestCase(true,false)]
    [TestCase(false,true)]
    [TestCase(true,true)]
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
            writer.WriteState.ShouldBe(WriteState.Content);
            sink.Flushes.ShouldBe(0);
            writer.Close();
        }
        writer.Close();
        sink.AssertOutput("<p:r xmlns:p=\"urn:r\"><child a=\"é &amp;\" /></p:r>");
        sink.Flushes.ShouldBe(1);
        sink.Disposals.ShouldBe(0);
        writer.WriteState.ShouldBe(WriteState.Closed);
    }
    [TestCase(false,false)]
    [TestCase(true,false)]
    [TestCase(false,true)]
    [TestCase(true,true)]
    public void Ordinary_sink_IOException_is_primary_and_terminal_without_later_sink_effects(bool text, bool flush)
    {
        using var sink = new Destination(text);
        var writer = sink.Create();
        writer.WriteStartElement("r");
        writer.WriteString("before");
        var failure = new IOException("ordinary destination failure");
        sink.Failure = failure;
        TestRecord.Exception(() =>
        {
            if (flush) writer.Flush();
            else writer.WriteString("next");
        }).ShouldBeSameAs(failure);
        writer.WriteState.ShouldBe(WriteState.Error);
        var effects = (sink.Writes, sink.Flushes, sink.Disposals, sink.Output);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.WriteString("later"));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.Flush());
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.WriteEndDocument());
        writer.Close();
        writer.Close();
        ((sink.Writes, sink.Flushes, sink.Disposals, sink.Output)).ShouldBe(effects);
        sink.AssertOutput("<r>before");
        sink.Disposals.ShouldBe(0);
        writer.WriteState.ShouldBe(WriteState.Closed);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Empty_close_flushes_once_but_explicit_end_requires_a_root(bool text)
    {
        using var empty = new Destination(text);
        var writer = empty.Create();
        writer.Close();
        writer.Close();
        empty.AssertOutput("");
        empty.Flushes.ShouldBe(1);
        empty.Disposals.ShouldBe(0);

        using var missing = new Destination(text);
        var incomplete = missing.Create();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => incomplete.WriteEndDocument());
        incomplete.WriteState.ShouldBe(WriteState.Error);
        incomplete.Close();
        missing.AssertOutput("");
        missing.Flushes.ShouldBe(0);
        missing.Disposals.ShouldBe(0);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Finite_object_values_have_independent_literal_wire(bool text)
    {
        using var sink = new Destination(text);
        using var writer = sink.Create();
        object[] values =
        [
            true, (byte)255, (sbyte)-8, (short)-16, (ushort)16, -32, 32U, -64L, 64UL,
            "a<&", new byte[] { 0, 1, 254 }, new DateTime(2024, 2, 3, 4, 5, 6, DateTimeKind.Utc),
            new DateTimeOffset(2024, 2, 3, 4, 5, 6, TimeSpan.FromMinutes(330)),
            12.50m, 1.25f, -2.5d, new TimeSpan(1, 2, 3), new Uri("folder/item", UriKind.Relative)
        ];
        writer.WriteStartElement("r");
        foreach (object value in values)
        {
            writer.WriteStartElement("v");
            writer.WriteValue(value);
            writer.WriteEndElement();
        }
        writer.WriteEndDocument();
        sink.AssertOutput("<r><v>true</v><v>255</v><v>-8</v><v>-16</v><v>16</v><v>-32</v><v>32</v><v>-64</v><v>64</v>"
            + "<v>a&lt;&amp;</v><v>AAH+</v><v>2024-02-03T04:05:06Z</v><v>2024-02-03T04:05:06+05:30</v>"
            + "<v>12.50</v><v>1.25</v><v>-2.5</v><v>PT1H2M3S</v><v>folder/item</v></r>");
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Typed_values_and_null_contracts_do_not_use_object_conversion(bool text)
    {
        using var sink = new Destination(text);
        using var writer = sink.Create();
        writer.WriteStartElement("r");
        var before = (sink.Writes, sink.Output, writer.WriteState);
        writer.WriteValue((string?)null);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => writer.WriteValue((object)null!));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => writer.WriteAttributes(null!, false));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => writer.WriteNode(null!, false));
        ((sink.Writes, sink.Output, writer.WriteState)).ShouldBe(before);
        writer.WriteValue("text<&"); writer.WriteString("|");
        writer.WriteValue(false); writer.WriteString("|");
        writer.WriteValue(new DateTime(2024, 2, 3, 4, 5, 6, DateTimeKind.Unspecified)); writer.WriteString("|");
        writer.WriteValue(2.5d); writer.WriteString("|");
        writer.WriteValue(1.25f); writer.WriteString("|");
        writer.WriteValue(12.50m); writer.WriteString("|");
        writer.WriteValue(-32); writer.WriteString("|");
        writer.WriteValue(-64L);
        writer.WriteEndDocument();
        sink.AssertOutput("<r>text&lt;&amp;|false|2024-02-03T04:05:06|2.5|1.25|12.50|-32|-64</r>");
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Typed_offset_uses_local_or_UTC_DateTime_but_object_preserves_offset(bool text)
    {
        using var sink = new Destination(text);
        using var writer = sink.Create();
        var offset = new DateTimeOffset(2024, 2, 3, 4, 5, 6, TimeSpan.FromMinutes(330));
        var utc = new DateTimeOffset(2024, 2, 3, 4, 5, 6, TimeSpan.Zero);
        // Pinned XmlWriter's typed overload dispatches via LocalDateTime/UtcDateTime.
        // The BCL invariant DateTime format is independent of the owned Scalar formatter.
        string localExpected = offset.LocalDateTime.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
        writer.WriteStartElement("r");
        writer.WriteValue(offset); writer.WriteString("|");
        writer.WriteValue(utc); writer.WriteString("|");
        writer.WriteValue((object)offset);
        writer.WriteEndDocument();
        sink.AssertOutput("<r>" + localExpected + "|2024-02-03T04:05:06Z|2024-02-03T04:05:06+05:30</r>");
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Unsupported_ordinary_objects_refuse_before_writing_and_allow_recovery(bool text)
    {
        using var sink = new Destination(text);
        using var writer = sink.Create();
        var navigator = new System.Xml.XPath.XPathDocument(new StringReader("<r />")).CreateNavigator();
        object[] values = [new System.Xml.XmlQualifiedName("item", "urn:ordinary"), new int[] { 1, 2 }, navigator];
        writer.WriteStartElement("r");
        foreach (object value in values)
        {
            var before = (sink.Writes, sink.Output, writer.WriteState);
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => writer.WriteValue(value));
            ((sink.Writes, sink.Output, writer.WriteState)).ShouldBe(before);
        }
        writer.WriteValue("after");
        writer.WriteEndDocument();
        sink.AssertOutput("<r>after</r>");
    }
    [TestCase(false,false)]
    [TestCase(true,false)]
    [TestCase(false,true)]
    [TestCase(true,true)]
    public void Attributes_copy_defaults_and_preserve_exact_element_or_attribute_value_cursor(bool text, bool defaults)
    {
        const string source = "<!DOCTYPE source [<!ATTLIST source flag CDATA 'on'>]><source a='1' b='2'/>";
        using var reader = new XmlSerializerOptions { AllowDtd = true }.CreateCandidateReader(new StringReader(source));
        reader.ReadToFollowing("source").ShouldBeTrue();
        using var sink = new Destination(text);
        using var writer = sink.Create();
        writer.WriteStartElement("r");
        writer.WriteStartElement("element");
        writer.WriteAttributes(reader, defaults);
        reader.NodeType.ShouldBe(CoreXmlNodeType.Element);
        reader.Name.ShouldBe("source");
        reader.Depth.ShouldBe(0);
        writer.WriteEndElement();
        reader.MoveToAttribute("b").ShouldBeTrue();
        writer.WriteStartElement("attribute");
        writer.WriteAttributes(reader, defaults);
        reader.NodeType.ShouldBe(defaults ? CoreXmlNodeType.Text : CoreXmlNodeType.Attribute);
        reader.Name.ShouldBe(defaults ? "" : "flag");
        reader.Value.ShouldBe("on");
        reader.Depth.ShouldBe(defaults ? 2 : 1);
        reader.IsDefault.ShouldBe(!defaults);
        writer.WriteEndDocument();
        sink.AssertOutput(defaults
            ? "<r><element a=\"1\" b=\"2\" flag=\"on\" /><attribute b=\"2\" flag=\"on\" /></r>"
            : "<r><element a=\"1\" b=\"2\" /><attribute b=\"2\" /></r>");
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Attribute_free_copy_and_wrong_text_position_have_no_destination_effects(bool text)
    {
        using var reader = new XmlSerializerOptions().CreateCandidateReader(new StringReader("<source>ordinary</source>"));
        reader.Read().ShouldBeTrue();
        using var sink = new Destination(text);
        using var writer = sink.Create();
        writer.WriteStartElement("r");
        var before = (sink.Writes, sink.Output, writer.WriteState);
        writer.WriteAttributes(reader, false);
        ((sink.Writes, sink.Output, writer.WriteState)).ShouldBe(before);
        reader.NodeType.ShouldBe(CoreXmlNodeType.Element);
        reader.Name.ShouldBe("source");
        reader.Read().ShouldBeTrue();
        reader.NodeType.ShouldBe(CoreXmlNodeType.Text);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => writer.WriteAttributes(reader, false));
        ((sink.Writes, sink.Output, writer.WriteState)).ShouldBe(before);
        reader.NodeType.ShouldBe(CoreXmlNodeType.Text);
        reader.Value.ShouldBe("ordinary");
        writer.WriteString("after");
        writer.WriteEndDocument();
        sink.AssertOutput("<r>after</r>");
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Node_copy_from_initial_reads_document_and_EOF_copy_writes_nothing(bool text)
    {
        using var reader = new XmlSerializerOptions().CreateCandidateReader(new StringReader("<r><empty/><full></full></r>"));
        using var sink = new Destination(text);
        using var writer = sink.Create();
        reader.ReadState.ShouldBe(CoreXmlReadState.Initial);
        reader.NodeType.ShouldBe(CoreXmlNodeType.None);
        writer.WriteNode(reader, false);
        reader.EOF.ShouldBeTrue();
        reader.NodeType.ShouldBe(CoreXmlNodeType.None);
        reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
        sink.AssertOutput("<r><empty /><full></full></r>");
        var before = (sink.Writes, sink.Output, writer.WriteState);
        writer.WriteNode(reader, false);
        ((sink.Writes, sink.Output, writer.WriteState)).ShouldBe(before);
        reader.EOF.ShouldBeTrue();
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Node_copy_subtree_preserves_empty_and_full_ends_and_leaves_next_sibling(bool text)
    {
        using var reader = new XmlSerializerOptions().CreateCandidateReader(
            new StringReader("<source><copy><empty/><full></full></copy><next/></source>"));
        reader.ReadToFollowing("copy").ShouldBeTrue();
        using var sink = new Destination(text);
        using var writer = sink.Create();
        writer.WriteNode(reader, false);
        sink.AssertOutput("<copy><empty /><full></full></copy>");
        reader.NodeType.ShouldBe(CoreXmlNodeType.Element);
        reader.Name.ShouldBe("next");
        reader.Depth.ShouldBe(1);
        reader.IsEmptyElement.ShouldBeTrue();
    }
    [TestCase(false,0)]
    [TestCase(true,0)]
    [TestCase(false,7)]
    [TestCase(true,7)]
    public void Node_copy_loops_over_long_text_and_consumes_only_remaining_chunks(bool text, int prior)
    {
        string value = new string('a', 1100) + new string('b', 1100) + "tail";
        using var reader = new XmlSerializerOptions().CreateCandidateReader(new StringReader("<source>" + value + "</source>"));
        reader.Read().ShouldBeTrue();
        reader.Read().ShouldBeTrue();
        reader.NodeType.ShouldBe(CoreXmlNodeType.Text);
        reader.CanReadValueChunk.ShouldBeTrue();
        if (prior != 0)
        {
            var buffer = new char[prior];
            reader.ReadValueChunk(buffer, 0, prior).ShouldBe(prior);
            new string(buffer).ShouldBe("aaaaaaa");
        }
        using var sink = new Destination(text);
        using var writer = sink.Create();
        writer.WriteStartElement("r");
        writer.WriteNode(reader, false);
        reader.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
        reader.Name.ShouldBe("source");
        reader.Depth.ShouldBe(0);
        writer.WriteEndDocument();
        sink.AssertOutput("<r>" + new string('a', 1100 - prior) + new string('b', 1100) + "tail</r>");
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Node_copy_keeps_prior_comment_when_internal_doctype_is_unsupported_without_cleanup_tail(bool text)
    {
        const string source = "<!--before--><!DOCTYPE r [<!ELEMENT r EMPTY>]><r/>";
        using var reader = new XmlSerializerOptions { AllowDtd = true }.CreateCandidateReader(new StringReader(source));
        using var sink = new Destination(text);
        var writer = sink.Create();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => writer.WriteNode(reader, false));
        sink.AssertOutput("<!--before-->");
        reader.NodeType.ShouldBe(CoreXmlNodeType.DocumentType);
        reader.Name.ShouldBe("r");
        reader.Depth.ShouldBe(0);
        writer.WriteState.ShouldBe(WriteState.Error);
        var before = (sink.Writes, sink.Flushes, sink.Disposals, sink.Output);
        writer.Close();
        writer.Dispose();
        writer.WriteState.ShouldBe(WriteState.Closed);
        ((sink.Writes, sink.Flushes, sink.Disposals, sink.Output)).ShouldBe(before);
    }

    [Test]
    public void Ordinary_raw_fragments_preserve_actual_literal_wire_in_both_editions_and_transports()
    {
        string[] fragments = ["<e/>tail", "<!--c--><?pi v?><e />", "<e /><![CDATA[tail]]>", "<d xml:space=\"default\"><e /><f /></d>"];
        foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
        foreach (bool text in new[] { false, true })
        foreach (bool characters in new[] { false, true })
        foreach (string fragment in fragments)
        {
            using var sink = new Destination(text);
            var writer = sink.Create(new XmlSerializerOptions { XmlEdition = edition });
            writer.WriteStartElement("r");
            if (characters)
            {
                char[] buffer = ("x" + fragment + "y").ToCharArray();
                writer.WriteRaw(buffer, 1, fragment.Length);
            }
            else writer.WriteRaw(fragment);
            writer.WriteState.ShouldBe(WriteState.Content);
            sink.AssertOutput("<r>" + fragment);
            writer.Close(); writer.Close();
            sink.AssertOutput("<r>" + fragment + "</r>");
            sink.Flushes.ShouldBe(1); sink.Disposals.ShouldBe(0);
            writer.WriteState.ShouldBe(WriteState.Closed);
        }
    }

    [Test]
    public void Ordinary_QName_objects_share_attribute_binding_and_element_value_context()
    {
        foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
        foreach (bool text in new[] { false, true })
        {
            using var sink = new Destination(text);
            using var writer = sink.Create(new XmlSerializerOptions { XmlEdition = edition });
            writer.WriteStartElement("p", "r", "urn:r");
            writer.WriteStartAttribute("value");
            writer.WriteValue((object)new XmlExpandedName("item", "urn:value"));
            writer.WriteState.ShouldBe(WriteState.Attribute);
            writer.LookupPrefix("urn:value").ShouldBe("p1");
            writer.WriteString(" ");
            writer.WriteValue((object)new XmlExpandedName("plain", ""));
            writer.WriteEndAttribute();
            writer.WriteQualifiedName("item", "urn:value");
            writer.WriteString(" ");
            writer.WriteValue((object)new XmlExpandedName("plain", ""));
            writer.WriteEndDocument();
            sink.AssertOutput("<p:r value=\"p1:item plain\" xmlns:p1=\"urn:value\" xmlns:p=\"urn:r\">p1:item plain</p:r>");
        }
    }

    [Test]
    public void Ordinary_Base64_carry_splits_and_empty_slices_have_one_literal_value()
    {
        foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
        foreach (bool text in new[] { false, true })
        foreach (int split in Enumerable.Range(0, 6))
        {
            using var sink = new Destination(text);
            using var writer = sink.Create(new XmlSerializerOptions { XmlEdition = edition });
            byte[] bytes = [0, 1, 2, 3, 4];
            writer.WriteStartElement("r");
            writer.WriteBase64(bytes, 0, split);
            writer.WriteBase64(bytes, split, 0);
            writer.WriteBase64(bytes, split, bytes.Length - split);
            writer.WriteState.ShouldBe(WriteState.Content);
            sink.AssertOutput("<r>AAEC"); // Two bytes remain carried, not padded yet.
            writer.WriteEndDocument();
            sink.AssertOutput("<r>AAECAwQ=</r>");
        }
    }

    [Test]
    public void Ordinary_Base64_flush_preserves_carry_until_transition_attribute_end_or_close()
    {
        foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
        foreach (bool text in new[] { false, true })
        foreach (string transition in new[] { "text", "raw", "element", "attribute", "end", "close", "attribute-close" })
        {
            using var sink = new Destination(text);
            var writer = sink.Create(new XmlSerializerOptions { XmlEdition = edition });
            bool attribute = transition.StartsWith("attribute", StringComparison.Ordinal);
            writer.WriteStartElement("r");
            if (attribute) writer.WriteStartAttribute("a");
            writer.WriteBase64([1], 0, 1);
            writer.Flush();
            writer.WriteBase64([2], 0, 1);
            writer.Flush();
            sink.AssertOutput(attribute ? "" : "<r>");
            writer.WriteState.ShouldBe(attribute ? WriteState.Attribute : WriteState.Content);
            switch (transition)
            {
                case "text": writer.WriteString("tail"); break;
                case "raw": writer.WriteRaw("<e/>tail"); break;
                case "element": writer.WriteStartElement("e"); writer.WriteEndElement(); break;
                case "attribute": writer.WriteEndAttribute(); writer.WriteValue("after"); break;
                case "end": writer.WriteEndDocument(); break;
            }
            writer.Close(); writer.Close();
            sink.AssertOutput(transition switch
            {
                "text" => "<r>AQI=tail</r>",
                "raw" => "<r>AQI=<e/>tail</r>",
                "element" => "<r>AQI=<e /></r>",
                "attribute" => "<r a=\"AQI=\">after</r>",
                "attribute-close" => "<r a=\"AQI=\" />",
                _ => "<r>AQI=</r>"
            });
            sink.Flushes.ShouldBe(3); sink.Disposals.ShouldBe(0);
            writer.WriteState.ShouldBe(WriteState.Closed);
        }
    }

    [Test]
    public void Ordinary_raw_XML_S_at_the_finite_content_bound_remains_literal()
    {
        const int contentBound = 1024 * 1024; // RawXmlFragmentValidator.MaxContentLength.
        string fragment = new(' ', contentBound);
        foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
        foreach (bool text in new[] { false, true })
        {
            using var sink = new Destination(text);
            var writer = sink.Create(new XmlSerializerOptions { XmlEdition = edition });
            writer.WriteStartElement("r");
            writer.WriteRaw(fragment);
            writer.Close();
            sink.AssertOutput("<r>" + fragment + "</r>");
            sink.Writes.ShouldBe(1026); // Single start run + 1024 bounded content runs + single end run.
            sink.Flushes.ShouldBe(1); sink.Disposals.ShouldBe(0);
        }
    }

    [Test]
    public void Ordinary_raw_transport_failure_is_terminal_without_cleanup_or_retry()
    {
        foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
        foreach (bool text in new[] { false, true })
        {
            using var sink = new Destination(text);
            var writer = sink.Create(new XmlSerializerOptions { XmlEdition = edition });
            writer.WriteStartElement("r"); writer.WriteString("before");
            var failure = new IOException("ordinary raw destination failure");
            sink.Failure = failure;
            TestRecord.Exception(() => writer.WriteRaw("<e/>tail")).ShouldBeSameAs(failure);
            writer.WriteState.ShouldBe(WriteState.Error);
            var effects = (sink.Writes, sink.Flushes, sink.Disposals, sink.Output);
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.WriteString("later"));
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.Flush());
            writer.Close(); writer.Close();
            ((sink.Writes, sink.Flushes, sink.Disposals, sink.Output)).ShouldBe(effects);
            sink.AssertOutput("<r>before");
            writer.WriteState.ShouldBe(WriteState.Closed);
        }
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
            Output.ShouldBe(expected);
            if (bytes is not null) bytes.ToArray().ShouldBe(Encoding.UTF8.GetBytes(expected));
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

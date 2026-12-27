using System.Text;
using CoreXml;
using CoreXml.Serialization;
using XmlTools.Shared.HistoricalNativeReader;
using static CoreXml.Tests.DtdVerdictAssertions;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class IndependentEditionReaderTests
{
    private static readonly Xml10Edition[] Editions = [Xml10Edition.Fourth, Xml10Edition.Fifth];
    [TestCase("p","Order","code",true)]
    [TestCase("é","Élève","A\u0300",true)]
    [TestCase("p","A\u0387","A\u00B7",true)]
    [TestCase("\u0132","Order","code",false)]
    [TestCase("p","\u0132Order","code",false)]
    [TestCase("p","Order","\u0132code",false)]
    [TestCase("p","\u0387Order","code",false)]
    [TestCase("\U00010000","Order","code",false)]
    [TestCase("p","\U00010000Order","code",false)]
    public void Public_readers_apply_selected_names_to_QName_prefix_local_and_attribute(
        string prefix, string local, string attribute, bool fourthLegal)
    {
        string xml = $"<{prefix}:{local} xmlns:{prefix}='urn:orders' {prefix}:{attribute}='open'>ready</{prefix}:{local}>";
        foreach (var edition in Editions)
        foreach (bool bytes in new[] { false, true })
        foreach (bool events in new[] { false, true })
        {
            var options = new XmlSerializerOptions { XmlEdition = edition };
            using var text = new BorrowedText(xml, 1);
            using var stream = new BorrowedStream(Encoding.UTF8.GetBytes(xml), 1);
            using var reader = Open(options, text, stream, bytes, events);
            options.IsReadOnly.ShouldBeTrue();
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.XmlEdition = Xml10Edition.Fifth);
            if (edition == Xml10Edition.Fourth && !fourthLegal)
            {
                ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Drain(reader));
                reader.ReadState.ShouldBe(CoreXmlReadState.Error);
                continue;
            }
            reader.Read().ShouldBeTrue();
            ((reader.NodeType, reader.Name, reader.LocalName, reader.Prefix, reader.NamespaceURI, reader.Value)).ShouldBe((CoreXmlNodeType.Element, prefix + ":" + local, local, prefix, "urn:orders", ""));
            reader.AttributeCount.ShouldBe(2);
            reader.LookupNamespace(prefix).ShouldBe("urn:orders");
            reader.GetAttribute(attribute, "urn:orders").ShouldBe("open");
            reader.MoveToAttribute(prefix + ":" + attribute).ShouldBeTrue();
            ((reader.LocalName, reader.Prefix, reader.NamespaceURI, reader.Value)).ShouldBe((attribute, prefix, "urn:orders", "open"));
            reader.MoveToElement().ShouldBeTrue();
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.Text); reader.Value.ShouldBe("ready");
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
            ((reader.LocalName, reader.Prefix, reader.NamespaceURI)).ShouldBe((local, prefix, "urn:orders"));
            reader.Read().ShouldBeFalse(); reader.EOF.ShouldBeTrue();
            reader.Close(); text.Disposals.ShouldBe(0); stream.Disposals.ShouldBe(0);
        }
    }
    [TestCase("Order",true)]
    [TestCase("A\u0387",true)]
    [TestCase("\u0132Order",false)]
    [TestCase("\U00010000Order",false)]
    public void Public_readers_preserve_internal_DTD_names_defaults_and_entity_values(string name, bool fourthLegal)
    {
        string xml = $"<!DOCTYPE {name} [<!ELEMENT {name} (#PCDATA)><!ATTLIST {name} mode NMTOKEN 'open'><!ENTITY value 'ready'>]><{name}>&value;</{name}>";
        foreach (var edition in Editions)
        foreach (bool bytes in new[] { false, true })
        foreach (bool events in new[] { false, true })
        {
            var options = new XmlSerializerOptions { XmlEdition = edition, AllowDtd = true };
            using var text = new BorrowedText(xml, 1);
            using var stream = new BorrowedStream(Encoding.UTF8.GetBytes(xml), 1);
            using var reader = Open(options, text, stream, bytes, events);
            if (edition == Xml10Edition.Fourth && !fourthLegal)
                ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Drain(reader));
            else
            {
                reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.DocumentType); reader.Name.ShouldBe(name);
                reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.Element); reader.Name.ShouldBe(name);
                reader.GetAttribute("mode").ShouldBe("open");
                reader.MoveToAttribute("mode").ShouldBeTrue(); reader.IsDefault.ShouldBeTrue(); reader.MoveToElement().ShouldBeTrue();
                reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.Text); reader.Value.ShouldBe("ready");
                reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.EndElement); reader.Name.ShouldBe(name);
                reader.Read().ShouldBeFalse(); reader.EOF.ShouldBeTrue();
            }
        }
    }
    [TestCase("<7Order/>")]
    [TestCase("<p:7Order xmlns:p='urn:orders'/>")]
    [TestCase("<7p:Order xmlns:7p='urn:orders'/>")]
    [TestCase("<p:Order:Line xmlns:p='urn:orders'/>")]
    [TestCase("<?7report ready?><r/>")]
    [TestCase("<?XmL ready?><r/>")]
    public void Neither_edition_admits_malformed_QNames_or_processing_instruction_targets(string xml)
    {
        foreach (var edition in Editions)
        foreach (bool bytes in new[] { false, true })
        foreach (bool events in new[] { false, true })
        {
            using var text = new BorrowedText(xml, 1);
            using var stream = new BorrowedStream(Encoding.UTF8.GetBytes(xml), 1);
            using var reader = Open(new XmlSerializerOptions { XmlEdition = edition }, text, stream, bytes, events);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Drain(reader));
            reader.ReadState.ShouldBe(CoreXmlReadState.Error); reader.EOF.ShouldBeFalse();
        }
    }
    [TestCase("report",true)]
    [TestCase("A\u0387",true)]
    [TestCase("\u0132report",false)]
    [TestCase("\u0387report",false)]
    [TestCase("\U00010000report",false)]
    public void Public_readers_apply_selected_Name_to_processing_instruction_targets(string target, bool fourthLegal)
    {
        foreach (var edition in Editions)
        foreach (bool bytes in new[] { false, true })
        foreach (bool events in new[] { false, true })
        {
            string xml = $"<?{target} ready?><r/>";
            var options = new XmlSerializerOptions { XmlEdition = edition };
            using var text = new BorrowedText(xml, 1);
            using var stream = new BorrowedStream(Encoding.UTF8.GetBytes(xml), 1);
            using var reader = Open(options, text, stream, bytes, events);
            if (edition == Xml10Edition.Fourth && !fourthLegal)
                ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Drain(reader));
            else
            {
                reader.Read().ShouldBeTrue();
                ((reader.NodeType, reader.Name, reader.Value)).ShouldBe((CoreXmlNodeType.ProcessingInstruction, target, "ready"));
                reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.Element); reader.Name.ShouldBe("r");
                reader.IsEmptyElement.ShouldBeTrue(); reader.Read().ShouldBeFalse(); reader.EOF.ShouldBeTrue();
            }
        }
    }
    [TestCase("<!DOCTYPE Order [<!ELEMENT Order EMPTY>]><Order/>","Order",true)]
    [TestCase("<!DOCTYPE \u0132Order [<!ELEMENT \u0132Order EMPTY>]><\u0132Order/>","\u0132Order",false)]
    [TestCase("<!DOCTYPE r [<!ELEMENT r (\u0132item)><!ELEMENT \u0132item EMPTY>]><r><\u0132item/></r>","r",false)]
    [TestCase("<!DOCTYPE r [<!ELEMENT r EMPTY><!ATTLIST r \u0132code CDATA 'open'>]><r/>","r",false)]
    [TestCase("<!DOCTYPE r [<!ELEMENT r (#PCDATA)><!ENTITY \u0132value 'ready'>]><r>&\u0132value;</r>","r",false)]
    [TestCase("<!DOCTYPE r [<!ENTITY % \u0132defs '<!ELEMENT r EMPTY>'>%\u0132defs;]><r/>","r",false)]
    [TestCase("<!DOCTYPE r [<!ELEMENT r EMPTY><!ATTLIST r mode (\u0132open|closed) '\u0132open'>]><r/>","r",false)]
    [TestCase("<!DOCTYPE r [<?\u0132report ready?><!ELEMENT r EMPTY>]><r/>","r",false)]
    public void Internal_DTD_declaration_names_use_the_selected_edition(string xml, string documentType, bool fourthLegal)
    {
        foreach (var edition in Editions)
        foreach (bool bytes in new[] { false, true })
        {
            var options = new XmlSerializerOptions { XmlEdition = edition, AllowDtd = true };
            using var text = new BorrowedText(xml, 1);
            using var stream = new BorrowedStream(Encoding.UTF8.GetBytes(xml), 1);
            if (edition == Xml10Edition.Fourth && !fourthLegal)
                ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Validate(options, text, stream, bytes));
            else
                AssertVerdict(Validate(options, text, stream, bytes), null, documentType);
            options.IsReadOnly.ShouldBeTrue();
            text.Disposals.ShouldBe(0); stream.Disposals.ShouldBe(0);
        }
    }
    [TestCase("ID","order_2",true,true)]
    [TestCase("ID","A\u0387",true,true)]
    [TestCase("ID","\u0132order",false,true)]
    [TestCase("ID","\u0387order",false,true)]
    [TestCase("ID","\U00010000order",false,true)]
    [TestCase("ID","7order",false,false)]
    [TestCase("NMTOKEN","7:order",true,true)]
    [TestCase("NMTOKEN","\u0387",true,true)]
    [TestCase("NMTOKEN","\u0132",false,true)]
    [TestCase("NMTOKEN","\U00010000",false,true)]
    [TestCase("NMTOKEN","two words",false,false)]
    [TestCase("NMTOKENS","one \u0132two",false,true)]
    [TestCase("NMTOKENS"," one  two ",true,true)]
    [TestCase("NMTOKENS","",false,false)]
    public void DTD_attribute_Name_and_Nmtoken_validity_is_edition_scoped(
        string type, string value, bool fourthValid, bool fifthValid)
    {
        foreach (var edition in Editions)
        foreach (bool bytes in new[] { false, true })
        {
            string xml = $"<!DOCTYPE r [<!ELEMENT r EMPTY><!ATTLIST r a {type} #IMPLIED>]><r a='{value}'/>";
            using var text = new BorrowedText(xml, 1);
            using var stream = new BorrowedStream(Encoding.UTF8.GetBytes(xml), 1);
            var options = new XmlSerializerOptions { XmlEdition = edition, AllowDtd = true };
            bool valid = edition == Xml10Edition.Fourth ? fourthValid : fifthValid;
            AssertVerdict(Validate(options, text, stream, bytes), valid ? null : "AttributeValueType");
        }
    }
    [TestCase("IDREF","\u0132order",false)]
    [TestCase("NMTOKEN","\u0132open",false)]
    [TestCase("NMTOKEN","A\u0387",true)]
    public void Unused_internal_DTD_defaults_still_require_selected_lexical_validity(string type, string value, bool fourthValid)
    {
        string xml = $"<!DOCTYPE r [<!ELEMENT r EMPTY><!ELEMENT unused EMPTY><!ATTLIST unused a {type} '{value}'>]><r/>";
        foreach (var edition in Editions)
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new BorrowedText(xml, 1);
            using var stream = new BorrowedStream(Encoding.UTF8.GetBytes(xml), 1);
            var options = new XmlSerializerOptions { XmlEdition = edition, AllowDtd = true };
            AssertVerdict(Validate(options, text, stream, bytes),
                edition == Xml10Edition.Fourth && !fourthValid ? "AttributeValueType" : null);
        }
    }
    [TestCase("1.0",true,true)]
    [TestCase("1.1",false,true)]
    [TestCase("1.7",false,true)]
    [TestCase("1.00",false,true)]
    [TestCase("1.",false,false)]
    [TestCase("1.a",false,false)]
    [TestCase("2.0",false,false)]
    public void Public_reader_and_DTD_validation_declarations_follow_exact_production_26(
        string version, bool fourthLegal, bool fifthLegal)
    {
        foreach (var edition in Editions)
        foreach (bool bytes in new[] { false, true })
        {
            bool legal = edition == Xml10Edition.Fourth ? fourthLegal : fifthLegal;
            string xml = $"<?xml version='{version}'?><r/>";
            foreach (bool events in new[] { false, true })
            {
                using var text = new BorrowedText(xml, 1);
                using var stream = new BorrowedStream(Encoding.UTF8.GetBytes(xml), 1);
                var options = new XmlSerializerOptions { XmlEdition = edition };
                using var reader = Open(options, text, stream, bytes, events);
                if (!legal) ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Drain(reader));
                else
                {
                    reader.Read().ShouldBeTrue();
                    ((reader.NodeType, reader.Name, reader.Value)).ShouldBe((CoreXmlNodeType.XmlDeclaration, "xml", "version='" + version + "'"));
                    reader.GetAttribute("version").ShouldBe(version);
                    reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.Element); reader.Name.ShouldBe("r");
                    reader.Read().ShouldBeFalse(); reader.EOF.ShouldBeTrue();
                }
            }
            string dtd = $"<?xml version='{version}'?><!DOCTYPE r [<!ELEMENT r EMPTY>]><r/>";
            using var dtdText = new BorrowedText(dtd, 1);
            using var dtdStream = new BorrowedStream(Encoding.UTF8.GetBytes(dtd), 1);
            var validation = new XmlSerializerOptions { XmlEdition = edition, AllowDtd = true };
            if (!legal) ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Validate(validation, dtdText, dtdStream, bytes));
            else AssertVerdict(Validate(validation, dtdText, dtdStream, bytes), null);
        }
    }
    [TestCase("Order",true)]
    [TestCase("A\u0387",true)]
    [TestCase("\u0132Order",false)]
    [TestCase("\U00010000Order",false)]
    public void Pull_reader_names_use_selected_edition_and_default_to_Fifth(string name, bool fourthLegal)
    {
        byte[] input = Encoding.UTF8.GetBytes($"<{name}>ready</{name}>");
        PullToken[] expected = [new(PullTokenKind.StartElement, name, ""), new(PullTokenKind.Text, "", "ready"), new(PullTokenKind.EndElement, name, "")];
        foreach (var edition in Editions)
        {
            if (edition == Xml10Edition.Fourth && !fourthLegal)
                ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => PullTokenTestHelper.ReadAll(input, edition));
            else
                PullTokenTestHelper.ReadAll(input, edition).ShouldBe(expected);
        }
        PullTokenTestHelper.ReadAll(input).ShouldBe(expected);
    }
    [TestCase("1.0","report","p",true)]
    [TestCase("1.0","A\u0387","A\u0387",true)]
    [TestCase("1.0","\u0132report","p",false)]
    [TestCase("1.0","report","\u0132",false)]
    [TestCase("1.7","report","p",false)]
    public async Task Async_scalar_and_List_reading_use_selected_edition(string version, string target, string prefix, bool fourthLegal)
    {
        foreach (var edition in Editions)
        {
            string declaration = $"<?xml version='{version}'?><?{target} ready?>";
            using var scalar = new ObservedStream(declaration + $"<Int32 xmlns:{prefix}='urn:orders'>42</Int32>");
            var scalarOptions = new XmlSerializerOptions { XmlEdition = edition };
            using var list = new ObservedStream(declaration + $"<List xmlns:{prefix}='urn:orders'><Item>7</Item><Item>-2</Item></List>");
            var listOptions = new XmlSerializerOptions { XmlEdition = edition };
            if (edition == Xml10Edition.Fourth && !fourthLegal)
            {
                await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => Serializer.DeserializeAsync<int>(scalar, scalarOptions).AsTask());
                await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
                {
                    await foreach (var _ in Serializer.DeserializeAsyncEnumerable<int>(list, listOptions)) { }
                });
            }
            else
            {
                (await Serializer.DeserializeAsync<int>(scalar, scalarOptions)).ShouldBe(42);
                var values = new List<int>();
                await foreach (var value in Serializer.DeserializeAsyncEnumerable<int>(list, listOptions)) values.Add(value);
                values.ShouldBe(new[] { 7, -2 });
                scalar.Position.ShouldBe(scalar.Length); list.Position.ShouldBe(list.Length);
            }
            scalarOptions.IsReadOnly.ShouldBeTrue(); listOptions.IsReadOnly.ShouldBeTrue();
            (scalar.AsyncReads > 0).ShouldBeTrue(); (list.AsyncReads > 0).ShouldBeTrue();
            scalar.SyncReads.ShouldBe(0); list.SyncReads.ShouldBe(0);
            scalar.Disposals.ShouldBe(0); list.Disposals.ShouldBe(0);
        }
    }
    [TestCase(false)] [TestCase(true)]
    public void Edition_options_copy_is_mutable_independent_and_frozen_by_actual_reader_use(bool frozenSource)
    {
        new XmlSerializerOptions().XmlEdition.ShouldBe(Xml10Edition.Fifth);
        XmlSerializerOptions.Default.XmlEdition.ShouldBe(Xml10Edition.Fifth);
        var source = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth };
        if (frozenSource) source.MakeReadOnly();
        var copy = new XmlSerializerOptions(source);
        copy.IsReadOnly.ShouldBeFalse(); copy.XmlEdition.ShouldBe(Xml10Edition.Fourth);
        copy.XmlEdition = Xml10Edition.Fifth;
        source.XmlEdition.ShouldBe(Xml10Edition.Fourth);
        source.IsReadOnly.ShouldBe(frozenSource);
        using var input = new StringReader("<\u0132Order>ready</\u0132Order>");
        using var reader = copy.CreateReader(input);
        reader.Read().ShouldBeTrue(); reader.Name.ShouldBe("\u0132Order");
        reader.ReadElementContentAsString().ShouldBe("ready"); reader.EOF.ShouldBeTrue();
        copy.IsReadOnly.ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => copy.XmlEdition = Xml10Edition.Fourth);
        new XmlSerializerOptions(copy).XmlEdition.ShouldBe(Xml10Edition.Fifth);
    }
    [TestCase(-1)] [TestCase(0)] [TestCase(3)] [TestCase(6)]
    public void Invalid_edition_is_rejected_without_changing_options_or_calling_stream(int value)
    {
        var options = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth };
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => options.XmlEdition = (Xml10Edition)value);
        options.XmlEdition.ShouldBe(Xml10Edition.Fourth); options.IsReadOnly.ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new Utf8XmlReaderOptions { Edition = (Xml10Edition)value });
    }
    [TestCase("reader")] [TestCase("events")] [TestCase("validation")] [TestCase("deserialize")]
    public void Fourth_native_refusal_precedes_text_stream_and_converter_factory_callbacks(string operation)
    {
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new BorrowedText("<Int32>42</Int32>");
            using var stream = new ObservedStream("<Int32>42</Int32>");
            var factory = new ObservedFactory();
            var options = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth, AllowDtd = string.Equals(operation, "validation", StringComparison.Ordinal) };
            options.Converters.Add(factory);
            if (string.Equals(operation, "reader", StringComparison.Ordinal))
            {
                // Preserve the genuine historical Fourth refusal, without a replacement binder.
                var error = ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() =>
                {
                    using var reader = bytes ? HistoricalNativeReaderFactory.CreateReader(stream, options)
                        : HistoricalNativeReaderFactory.CreateReader(text, options);
                });
                error.Message.ShouldBe("The native XML reader does not support explicit XML 1.0 Fourth Edition selection.");
            }
            else if (string.Equals(operation, "events", StringComparison.Ordinal))
            {
                // Retired native refusal: the actual owned Fourth event route now admits this literal.
                using var reader = Open(options, text, stream, bytes, events: true);
                var settings = reader.Settings.ShouldBeOfType<CoreXmlReaderSettings>();
                settings.XmlEdition.ShouldBe(Xml10Edition.Fourth);
                settings.EventObservation.ShouldBeTrue(); settings.AllowDtd.ShouldBeFalse(); settings.CloseInput.ShouldBeFalse();
                settings.MaxDepth.ShouldBe(options.MaxDepth);
                settings.MaxCharactersInDocument.ShouldBe(options.MaxCharactersInDocument);
                settings.MaxCharactersFromEntities.ShouldBe(options.MaxCharactersFromEntities);
                reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.Element); reader.Name.ShouldBe("Int32");
                reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.Text); reader.Value.ShouldBe("42");
                reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.EndElement); reader.Name.ShouldBe("Int32");
                reader.Read().ShouldBeFalse(); reader.EOF.ShouldBeTrue();
            }
            else if (string.Equals(operation, "validation", StringComparison.Ordinal))
            {
                // Retired native refusal: no DTD yields incomplete evidence, not a valid verdict.
                var result = Validate(options, text, stream, bytes);
                result.Validity.ShouldBe(XmlDtdValidity.Incomplete);
                result.ReachedEndOfFile.ShouldBeTrue(); result.IsComplete.ShouldBeFalse();
                result.DocumentTypeName.ShouldBeNull();
            }
            else
            {
                // Retired native refusal: reader/root selection precedes the invalid factory result.
                var error = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
                {
                    if (bytes) _ = Serializer.Deserialize<int>(stream, options);
                    else _ = Serializer.Deserialize<int>("<Int32>42</Int32>", options);
                });
                error.Message.ShouldBe("Converter factory returned an invalid converter for 'System.Int32'.");
            }
            options.IsReadOnly.ShouldBeTrue();
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.XmlEdition = Xml10Edition.Fifth);
            bool readsInput = !string.Equals(operation, "reader", StringComparison.Ordinal);
            if (readsInput && !bytes && !string.Equals(operation, "deserialize", StringComparison.Ordinal)) (text.Reads > 0).ShouldBeTrue();
            else text.Reads.ShouldBe(0);
            if (readsInput && bytes) (stream.SyncReads > 0).ShouldBeTrue();
            else { stream.CapabilityReads.ShouldBe(0); stream.SyncReads.ShouldBe(0); }
            text.Disposals.ShouldBe(0); stream.AsyncReads.ShouldBe(0); stream.Disposals.ShouldBe(0);
            factory.CanConvertCalls.ShouldBe(string.Equals(operation, "deserialize", StringComparison.Ordinal) ? 1 : 0);
            factory.CreateCalls.ShouldBe(string.Equals(operation, "deserialize", StringComparison.Ordinal) ? 1 : 0);
        }
    }
    [TestCase(false)] [TestCase(true)]
    public async Task Fourth_native_async_refusal_precedes_input_and_converter_factory_callbacks(bool list)
    {
        using var stream = new ObservedStream(list ? "<List><Item>42</Item></List>" : "<Int32>42</Int32>");
        var factory = new ObservedFactory();
        var options = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth };
        options.Converters.Add(factory);
        // Retired native refusal: owned async admission resolves the scalar converter before any input.
        InvalidOperationException error;
        if (list)
            error = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => { _ = Serializer.DeserializeAsyncEnumerable<int>(stream, options); });
        else
            error = await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => Serializer.DeserializeAsync<int>(stream, options).AsTask());
        error.Message.ShouldBe("Converter factory returned an invalid converter for 'System.Int32'.");
        options.IsReadOnly.ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.XmlEdition = Xml10Edition.Fifth);
        stream.CapabilityReads.ShouldBe(0); stream.SyncReads.ShouldBe(0); stream.AsyncReads.ShouldBe(0); stream.Disposals.ShouldBe(0);
        factory.CanConvertCalls.ShouldBe(1); factory.CreateCalls.ShouldBe(1);
    }

    private static CoreXmlReader Open(XmlSerializerOptions options, TextReader text, Stream stream, bool bytes, bool events) =>
        events ? (bytes ? options.CreateEventReader(stream) : options.CreateEventReader(text))
            : (bytes ? options.CreateReader(stream) : options.CreateReader(text));

    private static XmlDtdValidationResult Validate(XmlSerializerOptions options, TextReader text, Stream stream, bool bytes) =>
        bytes ? options.ValidateInternalDtd(stream) : options.ValidateInternalDtd(text);

    private static void Drain(CoreXmlReader reader) { while (reader.Read()) { } }

    private sealed class ObservedFactory : XmlConverterFactory
    {
        internal int CanConvertCalls, CreateCalls;
        public override bool CanConvert(Type typeToConvert) { CanConvertCalls++; return true; }
        public override XmlConverter? CreateConverter(Type typeToConvert, XmlSerializerOptions options) { CreateCalls++; return null; }
    }

    // Count virtual transport callbacks independently; async reads do not route through sync Read.
    private sealed class ObservedStream(string xml) : MemoryStream(Encoding.UTF8.GetBytes(xml), writable: false)
    {
        internal int CapabilityReads, SyncReads, AsyncReads, Disposals;
        public override bool CanRead { get { CapabilityReads++; return base.CanRead; } }
        public override int Read(byte[] buffer, int offset, int count) { SyncReads++; return base.Read(buffer, offset, count); }
        public override int Read(Span<byte> buffer) { SyncReads++; return base.Read(buffer); }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            AsyncReads++; cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(base.Read(buffer, offset, Math.Min(count, 1)));
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            AsyncReads++; cancellationToken.ThrowIfCancellationRequested();
            if (buffer.IsEmpty) return ValueTask.FromResult(0);
            int value = base.ReadByte();
            if (value < 0) return ValueTask.FromResult(0);
            buffer.Span[0] = (byte)value;
            return ValueTask.FromResult(1);
        }
        protected override void Dispose(bool disposing) { Disposals++; base.Dispose(disposing); }
    }
}

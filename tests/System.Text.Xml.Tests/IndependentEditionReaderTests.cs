using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using XmlTools.Shared.HistoricalNativeReader;
using static SystemTextXml.Tests.P3InternalDtdValidationTests;
using Serializer = System.Text.Xml.XmlSerializer;
using R = System.Text.Xml.Utf8XmlReader;

namespace SystemTextXml.Tests;

public sealed class IndependentEditionReaderTests
{
    private static readonly Xml10Edition[] Editions = [Xml10Edition.Fourth, Xml10Edition.Fifth];

    // Literal examples from XML 1.0 Fourth [4]/[5]/[84]-[89] and Fifth [4]/[4a].
    // U+0132 and supplementary name characters are Fifth-only; U+0387 is a Fourth continuation.
    [Theory]
    [InlineData("p", "Order", "code", true)]
    [InlineData("é", "Élève", "A\u0300", true)]
    [InlineData("p", "A\u0387", "A\u00B7", true)]
    [InlineData("\u0132", "Order", "code", false)]
    [InlineData("p", "\u0132Order", "code", false)]
    [InlineData("p", "Order", "\u0132code", false)]
    [InlineData("p", "\u0387Order", "code", false)]
    [InlineData("\U00010000", "Order", "code", false)]
    [InlineData("p", "\U00010000Order", "code", false)]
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
            Assert.True(options.IsReadOnly);
            Assert.Throws<InvalidOperationException>(() => options.XmlEdition = Xml10Edition.Fifth);
            if (edition == Xml10Edition.Fourth && !fourthLegal)
            {
                Assert.Throws<XmlProcessingException>(() => Drain(reader));
                Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
                continue;
            }
            Assert.True(reader.Read());
            Assert.Equal((CoreXmlNodeType.Element, prefix + ":" + local, local, prefix, "urn:orders", ""),
                (reader.NodeType, reader.Name, reader.LocalName, reader.Prefix, reader.NamespaceURI, reader.Value));
            Assert.Equal(2, reader.AttributeCount);
            Assert.Equal("urn:orders", reader.LookupNamespace(prefix));
            Assert.Equal("open", reader.GetAttribute(attribute, "urn:orders"));
            Assert.True(reader.MoveToAttribute(prefix + ":" + attribute));
            Assert.Equal((attribute, prefix, "urn:orders", "open"),
                (reader.LocalName, reader.Prefix, reader.NamespaceURI, reader.Value));
            Assert.True(reader.MoveToElement());
            Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.Text, reader.NodeType); Assert.Equal("ready", reader.Value);
            Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType);
            Assert.Equal((local, prefix, "urn:orders"), (reader.LocalName, reader.Prefix, reader.NamespaceURI));
            Assert.False(reader.Read()); Assert.True(reader.EOF);
            reader.Close(); Assert.Equal(0, text.Disposals); Assert.Equal(0, stream.Disposals);
        }
    }

    [Theory]
    [InlineData("Order", true)]
    [InlineData("A\u0387", true)]
    [InlineData("\u0132Order", false)]
    [InlineData("\U00010000Order", false)]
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
                Assert.Throws<XmlProcessingException>(() => Drain(reader));
            else
            {
                Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.DocumentType, reader.NodeType); Assert.Equal(name, reader.Name);
                Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.Element, reader.NodeType); Assert.Equal(name, reader.Name);
                Assert.Equal("open", reader.GetAttribute("mode"));
                Assert.True(reader.MoveToAttribute("mode")); Assert.True(reader.IsDefault); Assert.True(reader.MoveToElement());
                Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.Text, reader.NodeType); Assert.Equal("ready", reader.Value);
                Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType); Assert.Equal(name, reader.Name);
                Assert.False(reader.Read()); Assert.True(reader.EOF);
            }
        }
    }

    [Theory]
    [InlineData("<7Order/>")]
    [InlineData("<p:7Order xmlns:p='urn:orders'/>")]
    [InlineData("<7p:Order xmlns:7p='urn:orders'/>")]
    [InlineData("<p:Order:Line xmlns:p='urn:orders'/>")]
    [InlineData("<?7report ready?><r/>")]
    [InlineData("<?XmL ready?><r/>")]
    public void Neither_edition_admits_malformed_QNames_or_processing_instruction_targets(string xml)
    {
        foreach (var edition in Editions)
        foreach (bool bytes in new[] { false, true })
        foreach (bool events in new[] { false, true })
        {
            using var text = new BorrowedText(xml, 1);
            using var stream = new BorrowedStream(Encoding.UTF8.GetBytes(xml), 1);
            using var reader = Open(new XmlSerializerOptions { XmlEdition = edition }, text, stream, bytes, events);
            Assert.Throws<XmlProcessingException>(() => Drain(reader));
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState); Assert.False(reader.EOF);
        }
    }

    [Theory]
    [InlineData("report", true)]
    [InlineData("A\u0387", true)]
    [InlineData("\u0132report", false)]
    [InlineData("\u0387report", false)]
    [InlineData("\U00010000report", false)]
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
                Assert.Throws<XmlProcessingException>(() => Drain(reader));
            else
            {
                Assert.True(reader.Read());
                Assert.Equal((CoreXmlNodeType.ProcessingInstruction, target, "ready"), (reader.NodeType, reader.Name, reader.Value));
                Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.Element, reader.NodeType); Assert.Equal("r", reader.Name);
                Assert.True(reader.IsEmptyElement); Assert.False(reader.Read()); Assert.True(reader.EOF);
            }
        }
    }

    [Theory]
    [InlineData("<!DOCTYPE Order [<!ELEMENT Order EMPTY>]><Order/>", "Order", true)]
    [InlineData("<!DOCTYPE \u0132Order [<!ELEMENT \u0132Order EMPTY>]><\u0132Order/>", "\u0132Order", false)]
    [InlineData("<!DOCTYPE r [<!ELEMENT r (\u0132item)><!ELEMENT \u0132item EMPTY>]><r><\u0132item/></r>", "r", false)]
    [InlineData("<!DOCTYPE r [<!ELEMENT r EMPTY><!ATTLIST r \u0132code CDATA 'open'>]><r/>", "r", false)]
    [InlineData("<!DOCTYPE r [<!ELEMENT r (#PCDATA)><!ENTITY \u0132value 'ready'>]><r>&\u0132value;</r>", "r", false)]
    [InlineData("<!DOCTYPE r [<!ENTITY % \u0132defs '<!ELEMENT r EMPTY>'>%\u0132defs;]><r/>", "r", false)]
    [InlineData("<!DOCTYPE r [<!ELEMENT r EMPTY><!ATTLIST r mode (\u0132open|closed) '\u0132open'>]><r/>", "r", false)]
    [InlineData("<!DOCTYPE r [<?\u0132report ready?><!ELEMENT r EMPTY>]><r/>", "r", false)]
    public void Internal_DTD_declaration_names_use_the_selected_edition(string xml, string documentType, bool fourthLegal)
    {
        foreach (var edition in Editions)
        foreach (bool bytes in new[] { false, true })
        {
            var options = new XmlSerializerOptions { XmlEdition = edition, AllowDtd = true };
            using var text = new BorrowedText(xml, 1);
            using var stream = new BorrowedStream(Encoding.UTF8.GetBytes(xml), 1);
            if (edition == Xml10Edition.Fourth && !fourthLegal)
                Assert.Throws<XmlProcessingException>(() => Validate(options, text, stream, bytes));
            else
                AssertVerdict(Validate(options, text, stream, bytes), null, documentType);
            Assert.True(options.IsReadOnly);
            Assert.Equal(0, text.Disposals); Assert.Equal(0, stream.Disposals);
        }
    }

    [Theory]
    [InlineData("ID", "order_2", true, true)]
    [InlineData("ID", "A\u0387", true, true)]
    [InlineData("ID", "\u0132order", false, true)]
    [InlineData("ID", "\u0387order", false, true)]
    [InlineData("ID", "\U00010000order", false, true)]
    [InlineData("ID", "7order", false, false)]
    [InlineData("NMTOKEN", "7:order", true, true)]
    [InlineData("NMTOKEN", "\u0387", true, true)]
    [InlineData("NMTOKEN", "\u0132", false, true)]
    [InlineData("NMTOKEN", "\U00010000", false, true)]
    [InlineData("NMTOKEN", "two words", false, false)]
    [InlineData("NMTOKENS", "one \u0132two", false, true)]
    [InlineData("NMTOKENS", " one  two ", true, true)]
    [InlineData("NMTOKENS", "", false, false)]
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

    [Theory]
    [InlineData("IDREF", "\u0132order", false)]
    [InlineData("NMTOKEN", "\u0132open", false)]
    [InlineData("NMTOKEN", "A\u0387", true)]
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

    // [26] Fourth: '1.0'; Fifth: '1.' [0-9]+. Both retain XML 1.0 body semantics.
    [Theory]
    [InlineData("1.0", true, true)]
    [InlineData("1.1", false, true)]
    [InlineData("1.7", false, true)]
    [InlineData("1.00", false, true)]
    [InlineData("1.", false, false)]
    [InlineData("1.a", false, false)]
    [InlineData("2.0", false, false)]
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
                if (!legal) Assert.Throws<XmlProcessingException>(() => Drain(reader));
                else
                {
                    Assert.True(reader.Read());
                    Assert.Equal((CoreXmlNodeType.XmlDeclaration, "xml", "version='" + version + "'"),
                        (reader.NodeType, reader.Name, reader.Value));
                    Assert.Equal(version, reader.GetAttribute("version"));
                    Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.Element, reader.NodeType); Assert.Equal("r", reader.Name);
                    Assert.False(reader.Read()); Assert.True(reader.EOF);
                }
            }
            string dtd = $"<?xml version='{version}'?><!DOCTYPE r [<!ELEMENT r EMPTY>]><r/>";
            using var dtdText = new BorrowedText(dtd, 1);
            using var dtdStream = new BorrowedStream(Encoding.UTF8.GetBytes(dtd), 1);
            var validation = new XmlSerializerOptions { XmlEdition = edition, AllowDtd = true };
            if (!legal) Assert.Throws<XmlProcessingException>(() => Validate(validation, dtdText, dtdStream, bytes));
            else AssertVerdict(Validate(validation, dtdText, dtdStream, bytes), null);
        }
    }

    [Theory]
    [InlineData("1.0", true)]
    [InlineData("1.1", false)]
    [InlineData("1.7", false)]
    [InlineData("1.00", false)]
    public async Task Explicit_token_and_stream_constructors_capture_edition_while_old_constructors_keep_version_policy(
        string version, bool fourthLegal)
    {
        byte[] input = Encoding.UTF8.GetBytes($"<?xml version='{version}'?><r>ready</r>");
        R.Token[] expected = [new(R.TokenKind.XmlDeclaration, "xml", "version='" + version + "'"),
            new(R.TokenKind.StartElement, "r", ""), new(R.TokenKind.Text, "", "ready"), new(R.TokenKind.EndElement, "r", "")];
        foreach (var edition in Editions)
        {
            var reader = new R(edition, limits: null, lexicalMode: true);
            using var stream = new BorrowedStream(input, 1);
            using var pull = new Utf8XmlStreamReader(stream, edition, bufferSize: 1, lexicalMode: true);
            if (edition == Xml10Edition.Fourth && !fourthLegal)
            {
                Assert.Equal(R.FailureKind.Unsupported, Assert.Throws<R.PolicyException>(() => reader.Feed(input, true, out _)).Kind);
                await Assert.ThrowsAsync<R.PolicyException>(async () => { await Tokens(pull); });
            }
            else
            {
                Assert.Equal(expected, reader.Feed(input, true, out int consumed)); Assert.Equal(input.Length, consumed);
                Assert.Equal(expected, await Tokens(pull));
            }
            Assert.Equal(0, stream.Disposals);
        }
        var old = new R(lexicalMode: true);
        using var oldStream = new BorrowedStream(input, 1);
        using var oldPull = new Utf8XmlStreamReader(oldStream, bufferSize: 1, lexicalMode: true);
        if (fourthLegal)
        {
            Assert.Equal(expected, old.Feed(input, true, out _)); Assert.Equal(expected, await Tokens(oldPull));
        }
        else
        {
            Assert.Throws<R.PolicyException>(() => old.Feed(input, true, out _));
            await Assert.ThrowsAsync<R.PolicyException>(async () => { await Tokens(oldPull); });
        }
        // Preserve the existing explicit VersionNum opt-in overloads too.
        Assert.Equal(expected, new R(null, false, true, true).Feed(input, true, out _));
        using var optedStream = new BorrowedStream(input, 1);
        using var optedPull = new Utf8XmlStreamReader(optedStream, 1, null, false, true, true);
        Assert.Equal(expected, await Tokens(optedPull));
    }

    [Theory]
    [InlineData("Order", true)]
    [InlineData("A\u0387", true)]
    [InlineData("\u0132Order", false)]
    [InlineData("\U00010000Order", false)]
    public void Token_and_stream_names_use_explicit_edition_but_old_constructors_remain_Fifth(string name, bool fourthLegal)
    {
        byte[] input = Encoding.UTF8.GetBytes($"<{name}>ready</{name}>");
        R.Token[] expected = [new(R.TokenKind.StartElement, name, ""), new(R.TokenKind.Text, "", "ready"), new(R.TokenKind.EndElement, name, "")];
        foreach (var edition in Editions)
        {
            var reader = new R(edition, limits: null);
            using var stream = new BorrowedStream(input, 1);
            using var pull = new Utf8XmlStreamReader(stream, edition, bufferSize: 1);
            if (edition == Xml10Edition.Fourth && !fourthLegal)
            {
                Assert.Throws<FormatException>(() => reader.Feed(input, true, out _));
                Assert.Throws<FormatException>(() => TokensSync(pull));
            }
            else
            {
                Assert.Equal(expected, reader.Feed(input, true, out _)); Assert.Equal(expected, TokensSync(pull));
            }
        }
        Assert.Equal(expected, new R().Feed(input, true, out _));
        using var oldStream = new BorrowedStream(input, 1);
        using var oldPull = new Utf8XmlStreamReader(oldStream, bufferSize: 1);
        Assert.Equal(expected, TokensSync(oldPull));
    }

    [Theory]
    [InlineData("1.0", "report", "p", true)]
    [InlineData("1.0", "A\u0387", "A\u0387", true)]
    [InlineData("1.0", "\u0132report", "p", false)]
    [InlineData("1.0", "report", "\u0132", false)]
    [InlineData("1.7", "report", "p", false)]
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
                await Assert.ThrowsAsync<XmlProcessingException>(() => Serializer.DeserializeAsync<int>(scalar, scalarOptions).AsTask());
                await Assert.ThrowsAsync<XmlProcessingException>(async () =>
                {
                    await foreach (var _ in Serializer.DeserializeAsyncEnumerable<int>(list, listOptions)) { }
                });
            }
            else
            {
                Assert.Equal(42, await Serializer.DeserializeAsync<int>(scalar, scalarOptions));
                var values = new List<int>();
                await foreach (var value in Serializer.DeserializeAsyncEnumerable<int>(list, listOptions)) values.Add(value);
                Assert.Equal(new[] { 7, -2 }, values);
                Assert.Equal(scalar.Length, scalar.Position); Assert.Equal(list.Length, list.Position);
            }
            Assert.True(scalarOptions.IsReadOnly); Assert.True(listOptions.IsReadOnly);
            Assert.True(scalar.AsyncReads > 0); Assert.True(list.AsyncReads > 0);
            Assert.Equal(0, scalar.SyncReads); Assert.Equal(0, list.SyncReads);
            Assert.Equal(0, scalar.Disposals); Assert.Equal(0, list.Disposals);
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Edition_options_copy_is_mutable_independent_and_frozen_by_actual_reader_use(bool frozenSource)
    {
        Assert.Equal(Xml10Edition.Fifth, new XmlSerializerOptions().XmlEdition);
        Assert.Equal(Xml10Edition.Fifth, XmlSerializerOptions.Default.XmlEdition);
        var source = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth };
        if (frozenSource) source.MakeReadOnly();
        var copy = new XmlSerializerOptions(source);
        Assert.False(copy.IsReadOnly); Assert.Equal(Xml10Edition.Fourth, copy.XmlEdition);
        copy.XmlEdition = Xml10Edition.Fifth;
        Assert.Equal(Xml10Edition.Fourth, source.XmlEdition);
        Assert.Equal(frozenSource, source.IsReadOnly);
        using var input = new StringReader("<\u0132Order>ready</\u0132Order>");
        using var reader = copy.CreateReader(input);
        Assert.True(reader.Read()); Assert.Equal("\u0132Order", reader.Name);
        Assert.Equal("ready", reader.ReadElementContentAsString()); Assert.True(reader.EOF);
        Assert.True(copy.IsReadOnly);
        Assert.Throws<InvalidOperationException>(() => copy.XmlEdition = Xml10Edition.Fourth);
        Assert.Equal(Xml10Edition.Fifth, new XmlSerializerOptions(copy).XmlEdition);
    }

    [Theory]
    [InlineData(-1)] [InlineData(0)] [InlineData(3)] [InlineData(6)]
    public void Invalid_edition_is_rejected_without_changing_options_or_calling_stream(int value)
    {
        var options = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth };
        Assert.Throws<ArgumentOutOfRangeException>(() => options.XmlEdition = (Xml10Edition)value);
        Assert.Equal(Xml10Edition.Fourth, options.XmlEdition); Assert.False(options.IsReadOnly);
        Assert.Throws<ArgumentOutOfRangeException>(() => new R((Xml10Edition)value, limits: null));
        using var input = new ObservedStream("<r/>");
        Assert.Throws<ArgumentOutOfRangeException>(() => new Utf8XmlStreamReader(input, (Xml10Edition)value, bufferSize: 4096));
        Assert.Equal(0, input.CapabilityReads); Assert.Equal(0, input.SyncReads); Assert.Equal(0, input.AsyncReads);
    }

    [Theory]
    [InlineData("reader")] [InlineData("events")] [InlineData("validation")] [InlineData("deserialize")]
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
                var error = Assert.Throws<NotSupportedException>(() =>
                {
                    using var reader = bytes ? HistoricalNativeReaderFactory.CreateReader(stream, options)
                        : HistoricalNativeReaderFactory.CreateReader(text, options);
                });
                Assert.Equal("The native XML reader does not support explicit XML 1.0 Fourth Edition selection.", error.Message);
            }
            else if (string.Equals(operation, "events", StringComparison.Ordinal))
            {
                // Retired native refusal: the actual owned Fourth event route now admits this literal.
                using var reader = Open(options, text, stream, bytes, events: true);
                var settings = Assert.IsType<CoreXmlReaderSettings>(reader.Settings);
                Assert.Equal(Xml10Edition.Fourth, settings.XmlEdition);
                Assert.True(settings.EventObservation); Assert.False(settings.AllowDtd); Assert.False(settings.CloseInput);
                Assert.Equal(options.MaxDepth, settings.MaxDepth);
                Assert.Equal(options.MaxCharactersInDocument, settings.MaxCharactersInDocument);
                Assert.Equal(options.MaxCharactersFromEntities, settings.MaxCharactersFromEntities);
                Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.Element, reader.NodeType); Assert.Equal("Int32", reader.Name);
                Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.Text, reader.NodeType); Assert.Equal("42", reader.Value);
                Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType); Assert.Equal("Int32", reader.Name);
                Assert.False(reader.Read()); Assert.True(reader.EOF);
            }
            else if (string.Equals(operation, "validation", StringComparison.Ordinal))
            {
                // Retired native refusal: no DTD yields incomplete evidence, not a valid verdict.
                var result = Validate(options, text, stream, bytes);
                Assert.Equal(XmlDtdValidity.Incomplete, result.Validity);
                Assert.True(result.ReachedEndOfFile); Assert.False(result.IsComplete);
                Assert.Null(result.DocumentTypeName);
            }
            else
            {
                // Retired native refusal: reader/root selection precedes the invalid factory result.
                var error = Assert.Throws<InvalidOperationException>(() =>
                {
                    if (bytes) _ = Serializer.Deserialize<int>(stream, options);
                    else _ = Serializer.Deserialize<int>("<Int32>42</Int32>", options);
                });
                Assert.Equal("Converter factory returned an invalid converter for 'System.Int32'.", error.Message);
            }
            Assert.True(options.IsReadOnly);
            Assert.Throws<InvalidOperationException>(() => options.XmlEdition = Xml10Edition.Fifth);
            bool readsInput = !string.Equals(operation, "reader", StringComparison.Ordinal);
            if (readsInput && !bytes && !string.Equals(operation, "deserialize", StringComparison.Ordinal)) Assert.True(text.Reads > 0);
            else Assert.Equal(0, text.Reads);
            if (readsInput && bytes) Assert.True(stream.SyncReads > 0);
            else { Assert.Equal(0, stream.CapabilityReads); Assert.Equal(0, stream.SyncReads); }
            Assert.Equal(0, text.Disposals); Assert.Equal(0, stream.AsyncReads); Assert.Equal(0, stream.Disposals);
            Assert.Equal(string.Equals(operation, "deserialize", StringComparison.Ordinal) ? 1 : 0, factory.CanConvertCalls);
            Assert.Equal(string.Equals(operation, "deserialize", StringComparison.Ordinal) ? 1 : 0, factory.CreateCalls);
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Fourth_native_async_refusal_precedes_input_and_converter_factory_callbacks(bool list)
    {
        using var stream = new ObservedStream(list ? "<List><Item>42</Item></List>" : "<Int32>42</Int32>");
        var factory = new ObservedFactory();
        var options = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth };
        options.Converters.Add(factory);
        // Retired native refusal: owned async admission resolves the scalar converter before any input.
        InvalidOperationException error;
        if (list)
            error = Assert.Throws<InvalidOperationException>(() => { _ = Serializer.DeserializeAsyncEnumerable<int>(stream, options); });
        else
            error = await Assert.ThrowsAsync<InvalidOperationException>(() => Serializer.DeserializeAsync<int>(stream, options).AsTask());
        Assert.Equal("Converter factory returned an invalid converter for 'System.Int32'.", error.Message);
        Assert.True(options.IsReadOnly);
        Assert.Throws<InvalidOperationException>(() => options.XmlEdition = Xml10Edition.Fifth);
        Assert.Equal(0, stream.CapabilityReads); Assert.Equal(0, stream.SyncReads); Assert.Equal(0, stream.AsyncReads); Assert.Equal(0, stream.Disposals);
        Assert.Equal(1, factory.CanConvertCalls); Assert.Equal(1, factory.CreateCalls);
    }

    private static CoreXmlReader Open(XmlSerializerOptions options, TextReader text, Stream stream, bool bytes, bool events) =>
        events ? (bytes ? options.CreateEventReader(stream) : options.CreateEventReader(text))
            : (bytes ? options.CreateReader(stream) : options.CreateReader(text));

    private static XmlDtdValidationResult Validate(XmlSerializerOptions options, TextReader text, Stream stream, bool bytes) =>
        bytes ? options.ValidateInternalDtd(stream) : options.ValidateInternalDtd(text);

    private static void Drain(CoreXmlReader reader) { while (reader.Read()) { } }

    private static List<R.Token> TokensSync(Utf8XmlStreamReader reader)
    {
        var result = new List<R.Token>();
        while (reader.Read() is { } batch) result.AddRange(batch);
        return result;
    }

    private static async Task<List<R.Token>> Tokens(Utf8XmlStreamReader reader)
    {
        var result = new List<R.Token>();
        while (await reader.ReadAsync() is { } batch) result.AddRange(batch);
        return result;
    }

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

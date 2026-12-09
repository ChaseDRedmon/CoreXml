using System.Text;
using System.Text.Xml;
using System.Xml;
using Xunit;
using XmlTools.Shared;
using Code = System.Text.Xml.Internal.Reader.ParserErrorCode;
using Failure = System.Text.Xml.Internal.Reader.ParserFailure;

namespace SystemTextXml.Tests;

// Finite public candidate witnesses; execution and broader parity remain separate gates.
public sealed class P3PublicReaderRemainingTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Public_settings_are_mutable_detached_observations_not_parser_policy(bool bytes)
    {
        const string xml = "<root><child>value</child></root>";
        using var text = new ObservedText(xml);
        using var stream = new ObservedStream(xml);
        var options = new XmlSerializerOptions { MaxDepth = 4, MaxCharactersInDocument = 128, MaxCharactersFromEntities = 32 };
        using var reader = bytes ? options.CreateReader(stream) : options.CreateReader(text);
        Assert.IsType<DepthLimitedXmlReader>(reader);
        Assert.True(options.IsReadOnly);
        // Historical method name and rows retain identity; the prior mutable detached snapshots contract is retired.
        var observation = Assert.IsType<CoreXmlReaderSettings>(reader.Settings);
        var properties = typeof(CoreXmlReaderSettings).GetProperties();
        Assert.All(properties, property => Assert.Null(property.GetSetMethod()));
        Assert.Equal(Xml10Edition.Fifth, observation.XmlEdition);
        Assert.False(observation.AllowDtd); Assert.Equal(4, observation.MaxDepth);
        Assert.Equal(128L, observation.MaxCharactersInDocument);
        Assert.Equal(32L, observation.MaxCharactersFromEntities);
        Assert.Equal(64, observation.MaxEntityDepth); Assert.Equal(64, observation.MaxContentModelDepth);
        Assert.False(observation.EventObservation);
        Assert.True(observation.Async); Assert.True(observation.CheckCharacters); Assert.False(observation.CloseInput);
        var values = properties.Select(property => property.GetValue(observation)).ToArray();
        Assert.Equal(values, properties.Select(property => property.GetValue(Assert.IsType<CoreXmlReaderSettings>(reader.Settings))).ToArray());
        Assert.False(options.AllowDtd); Assert.Equal(128L, options.MaxCharactersInDocument);
        Assert.True(reader.Read()); Assert.Equal("root", reader.Name);
        Assert.True(reader.Read()); Assert.Equal("value", reader.ReadElementContentAsString());
        Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType);
        Assert.False(reader.Read()); Assert.True(reader.EOF);
        Assert.Equal(values, properties.Select(property => property.GetValue(Assert.IsType<CoreXmlReaderSettings>(reader.Settings))).ToArray());
        reader.Close();
        Assert.Equal(0, text.Disposals); Assert.Equal(0, stream.Disposals);
        Assert.True(stream.CanRead);
        if (!bytes) Assert.Equal(-1, text.Peek());
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Standalone_empty_PE_is_supported_but_whitespace_is_a_distinct_profile(bool bytes)
    {
        foreach (string standalone in new[] { "yes", "no" })
        foreach (string replacement in new[] { "", " " })
        {
            string xml = "<?xml version='1.0' standalone='" + standalone + "'?><!DOCTYPE r [<!ENTITY % p '" + replacement + "'>%p;]><r/>";
            using var text = new ObservedText(xml);
            using var stream = new ObservedStream(xml);
            var options = new XmlSerializerOptions { AllowDtd = true };
            using var reader = bytes ? options.CreateReader(stream) : options.CreateReader(text);
            Assert.IsType<DepthLimitedXmlReader>(reader);
            Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.XmlDeclaration, reader.NodeType);
            Assert.Equal(standalone, reader.GetAttribute("standalone"));
            if (string.Equals(standalone, "yes", StringComparison.Ordinal) && replacement.Length != 0)
            {
                var error = Assert.Throws<XmlProcessingException>(() => reader.Read());
                Assert.Equal(Code.UnsupportedDtdProfile, Assert.IsType<Failure>(error.InnerException).Code);
                Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
                int calls = bytes ? stream.Reads : text.Reads;
                Assert.False(reader.Read());
                Assert.Equal(calls, bytes ? stream.Reads : text.Reads);
            }
            else
            {
                Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.DocumentType, reader.NodeType);
                Assert.True(reader.Read()); Assert.Equal("r", reader.Name); Assert.True(reader.IsEmptyElement);
                Assert.False(reader.Read()); Assert.True(reader.EOF);
            }
            reader.Close();
            Assert.Equal(0, text.Disposals); Assert.Equal(0, stream.Disposals); Assert.True(stream.CanRead);
        }
    }

    [Fact]
    public async Task Standalone_PE_attribute_declarations_share_normalized_public_reader_routes()
    {
        const string xml = "<?xml version='1.0' standalone='yes'?><!DOCTYPE r [<!ELEMENT r EMPTY><!ENTITY % p '<!ATTLIST r a NMTOKENS #IMPLIED>'>%p;]><r a=' one  two '/>";
        foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
        foreach (bool bytes in new[] { false, true })
        foreach (bool events in new[] { false, true })
        foreach (bool asynchronous in new[] { false, true })
        {
            using var text = new ObservedText(xml);
            using var stream = new ObservedStream(xml);
            var options = new XmlSerializerOptions { AllowDtd = true, XmlEdition = edition };
            using var reader = bytes
                ? events ? options.CreateEventReader(stream) : options.CreateReader(stream)
                : events ? options.CreateEventReader(text) : options.CreateReader(text);
            Task<bool> ReadNode() => asynchronous ? reader.ReadAsync() : Task.FromResult(reader.Read());
            Assert.True(await ReadNode()); Assert.Equal(CoreXmlNodeType.XmlDeclaration, reader.NodeType);
            Assert.True(await ReadNode()); Assert.Equal(CoreXmlNodeType.DocumentType, reader.NodeType);
            Assert.True(await ReadNode()); Assert.Equal("r", reader.Name);
            Assert.Equal("one two", reader.GetAttribute("a"));
            Assert.True(reader.MoveToAttribute("a")); Assert.False(reader.IsDefault);
            Assert.True(reader.ReadAttributeValue()); Assert.Equal("one two", reader.Value);
            Assert.False(reader.ReadAttributeValue()); Assert.True(reader.MoveToElement());
            Assert.False(await ReadNode()); Assert.True(reader.EOF);
            reader.Close();
            Assert.Equal(0, text.Disposals); Assert.Equal(0, stream.Disposals); Assert.True(stream.CanRead);
        }
    }

    [Fact]
    public void Standalone_PE_entity_origins_remain_excluded_before_DTD_publication()
    {
        // Retain the historical test identity and literal; unused internal general
        // declarations now admit publication because all references are guarded.
        const string xml = "<?xml version='1.0' standalone='yes'?><!DOCTYPE r [<!ENTITY % p '<!ELEMENT r EMPTY><!ENTITY word \"hello\">'>%p;]><r/>";
        foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new ObservedText(xml);
            using var stream = new ObservedStream(xml);
            var options = new XmlSerializerOptions { AllowDtd = true, XmlEdition = edition };
            using var reader = bytes ? options.CreateEventReader(stream) : options.CreateEventReader(text);
            Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.XmlDeclaration, reader.NodeType);
            Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.DocumentType, reader.NodeType);
            Assert.True(reader.Read()); Assert.Equal("r", reader.Name); Assert.True(reader.IsEmptyElement);
            Assert.False(reader.Read()); Assert.True(reader.EOF);
            reader.Close();
            Assert.Equal(0, text.Disposals); Assert.Equal(0, stream.Disposals); Assert.True(stream.CanRead);
        }
    }

    [Theory]
    [InlineData("", "", "<r>&word;</r>", true)]
    [InlineData("", "", "<r a='&word;'/>", true)]
    [InlineData("", "<!ATTLIST r a CDATA '&word;'>", "<r/>", false)]
    [InlineData("<!ENTITY owner '&word;'>", "", "<r/>", false)]
    [InlineData("<!ENTITY owner 'first'>", "<!ENTITY owner '&word;'>", "<r/>", false)]
    [InlineData("", "<!ENTITY word 'later'>", "<r>&word;</r>", true)]
    public async Task Standalone_PE_origin_references_outside_PE_fail_at_the_occurrence(string before, string after, string body, bool published)
    {
        string xml = "<?xml version='1.0' standalone='yes'?><!DOCTYPE r [" + before +
            "<!ENTITY % p '<!ELEMENT r ANY><!ENTITY word \"hello\">'>%p;" + after + "]>" + body;
        foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
        foreach (bool bytes in new[] { false, true })
        foreach (bool asynchronous in new[] { false, true })
        {
            using var text = new ObservedText(xml);
            using var stream = new ObservedStream(xml);
            var options = new XmlSerializerOptions { AllowDtd = true, XmlEdition = edition };
            using var reader = bytes ? options.CreateEventReader(stream) : options.CreateEventReader(text);
            Task<bool> ReadNode() => asynchronous ? reader.ReadAsync() : Task.FromResult(reader.Read());
            Assert.True(await ReadNode()); Assert.Equal(CoreXmlNodeType.XmlDeclaration, reader.NodeType);
            if (published) { Assert.True(await ReadNode()); Assert.Equal(CoreXmlNodeType.DocumentType, reader.NodeType); }
            var error = await Assert.ThrowsAsync<XmlProcessingException>(async () => { while (await ReadNode()) { } });
            Assert.Equal(Code.MalformedSubset, Assert.IsType<Failure>(error.InnerException).Code);
            Assert.Contains("Standalone entity reference 'word' requires a declaration outside a parameter entity.", error.Message);
            Assert.Equal(1, error.LineNumber); Assert.Equal(xml.IndexOf("&word;", StringComparison.Ordinal) + 1, error.LinePosition);
            Assert.Null(XmlConformance.Selection.PolicyReason(error));
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState); Assert.False(await ReadNode());
            reader.Close(); Assert.Equal(0, text.Disposals); Assert.Equal(0, stream.Disposals); Assert.True(stream.CanRead);
        }
    }

    [Theory]
    [InlineData("<!ATTLIST r a CDATA \"&word;\">")]
    [InlineData("<!ENTITY unused \"&#38;word;\">")]
    public void Standalone_PE_origin_references_inside_PE_remain_explicit_policy(string declaration)
    {
        string xml = "<?xml version='1.0' standalone='yes'?><!DOCTYPE r [<!ENTITY % p '<!ELEMENT r EMPTY><!ENTITY word \"hello\">" +
            declaration + "'>%p;]><r/>";
        foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new ObservedText(xml);
            using var stream = new ObservedStream(xml);
            var options = new XmlSerializerOptions { AllowDtd = true, XmlEdition = edition };
            using var reader = bytes ? options.CreateEventReader(stream) : options.CreateEventReader(text);
            Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.XmlDeclaration, reader.NodeType);
            var error = Assert.Throws<XmlProcessingException>(() => reader.Read());
            Assert.Equal(Code.UnsupportedDtdProfile, Assert.IsType<Failure>(error.InnerException).Code);
            Assert.Equal("unsupported-dtd-profile-policy", XmlConformance.Selection.PolicyReason(error));
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState); Assert.False(reader.Read());
            reader.Close(); Assert.Equal(0, text.Disposals); Assert.Equal(0, stream.Disposals); Assert.True(stream.CanRead);
        }
    }

    [Theory]
    [InlineData("<!ENTITY unused \"&#38;missing;\">", "&#38;missing;", nameof(Code.UnsupportedDtdProfile),
        "Undeclared raw entity references within parameter entities are outside the supported standalone profile.")]
    [InlineData("<!ENTITY unused \"&missing;\">", "&missing;", nameof(Code.MalformedSubset),
        "EntityValue references undeclared entity 'missing'.")]
    [InlineData("<!ATTLIST r a CDATA \"&#38;missing;\">", "&#38;missing;", nameof(Code.MalformedSubset),
        "Undefined attribute-value entity 'missing'.")]
    public async Task Standalone_missing_raw_names_use_saved_PE_occurrence_policy(string declaration, string spelling, string code, string message)
    {
        // An ampersand from a character reference is not a raw occurrence in the
        // root PE owner's literal. Only the recognized token in the included PE is.
        string xml = "<?xml version='1.0' standalone='yes'?><!DOCTYPE r [<!ENTITY % p '<!ELEMENT r EMPTY>" +
            declaration + "'>%p;]><r/>";
        foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
        foreach (bool bytes in new[] { false, true })
        {
            foreach (bool events in new[] { false, true })
            foreach (bool asynchronous in new[] { false, true })
            {
                using var text = new ObservedText(xml);
                using var stream = new ObservedStream(xml);
                var options = new XmlSerializerOptions { AllowDtd = true, XmlEdition = edition };
                using var reader = bytes
                    ? events ? options.CreateEventReader(stream) : options.CreateReader(stream)
                    : events ? options.CreateEventReader(text) : options.CreateReader(text);
                Task<bool> ReadNode() => asynchronous ? reader.ReadAsync() : Task.FromResult(reader.Read());
                Assert.True(await ReadNode()); Assert.Equal(CoreXmlNodeType.XmlDeclaration, reader.NodeType);
                var error = await Assert.ThrowsAsync<XmlProcessingException>(async () => { await ReadNode(); });
                Check(error);
                Assert.Equal(CoreXmlReadState.Error, reader.ReadState); Assert.False(await ReadNode());
                reader.Close(); Assert.Equal(0, text.Disposals); Assert.Equal(0, stream.Disposals); Assert.True(stream.CanRead);
            }
            foreach (int chunk in new[] { int.MaxValue, 1 })
            {
                using var text = new P3InternalDtdValidationTests.BorrowedText(xml, chunk);
                using var stream = new P3InternalDtdValidationTests.BorrowedStream(Encoding.UTF8.GetBytes(xml), chunk);
                var options = new XmlSerializerOptions { AllowDtd = true, XmlEdition = edition };
                var error = Assert.Throws<XmlProcessingException>(() =>
                    bytes ? options.ValidateInternalDtd(stream) : options.ValidateInternalDtd(text));
                Check(error);
                Assert.True(options.IsReadOnly);
                Assert.Equal(0, text.Disposals); Assert.Equal(0, stream.Disposals); Assert.True(stream.CanRead);
            }
        }

        void Check(XmlProcessingException error)
        {
            Assert.Equal(code, Assert.IsType<Failure>(error.InnerException).Code.ToString());
            Assert.Equal(1, error.LineNumber); Assert.Equal(xml.IndexOf(spelling, StringComparison.Ordinal) + 1, error.LinePosition);
            Assert.Equal(new XmlProcessingException(message, null, error.LineNumber, error.LinePosition).Message, error.Message);
            Assert.Equal(string.Equals(code, nameof(Code.UnsupportedDtdProfile), StringComparison.Ordinal) ? "unsupported-dtd-profile-policy" : null,
                XmlConformance.Selection.PolicyReason(error));
        }
    }

    [Theory]
    [InlineData("yes", "<!ENTITY word 'first'>", "first")]
    [InlineData("no", "", "hello")]
    public void PE_origin_checks_use_the_effective_first_binding_and_selected_standalone(string standalone, string before, string expected)
    {
        string xml = "<?xml version='1.0' standalone='" + standalone + "'?><!DOCTYPE r [" + before +
            "<!ENTITY % p '<!ELEMENT r (#PCDATA)><!ENTITY word \"hello\">'>%p;]><r>&word;</r>";
        foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new ObservedText(xml);
            using var stream = new ObservedStream(xml);
            var options = new XmlSerializerOptions { AllowDtd = true, XmlEdition = edition };
            using var reader = bytes ? options.CreateReader(stream) : options.CreateReader(text);
            Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.XmlDeclaration, reader.NodeType);
            Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.DocumentType, reader.NodeType);
            Assert.True(reader.Read()); Assert.Equal("r", reader.Name);
            Assert.Equal(expected, reader.ReadElementContentAsString());
            Assert.True(reader.EOF); Assert.False(reader.Read());
            reader.Close(); Assert.Equal(0, text.Disposals); Assert.Equal(0, stream.Disposals); Assert.True(stream.CanRead);
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Ordinary_initial_transport_fill_is_bounded_and_does_not_publish_a_node(bool bytes)
    {
        string value = new('a', 8192);
        string xml = "<r>" + value + "</r>";
        using var text = new ObservedText(xml);
        using var stream = new ObservedStream(xml);
        var options = new XmlSerializerOptions();
        using var reader = bytes ? options.CreateReader(stream) : options.CreateReader(text);
        Assert.IsType<DepthLimitedXmlReader>(reader);
        Assert.NotNull(reader.Settings);
        Assert.InRange(bytes ? stream.Units : text.Units, 1, 4096);
        Assert.InRange(bytes ? stream.MaxRequest : text.MaxRequest, 1, 4096);
        Assert.Equal(CoreXmlReadState.Initial, reader.ReadState); Assert.Equal(CoreXmlNodeType.None, reader.NodeType);
        Assert.Empty(reader.Value); Assert.False(reader.EOF);
        Assert.True(reader.Read()); Assert.Equal("r", reader.Name);
        Assert.Equal(value, reader.ReadElementContentAsString());
        Assert.True(reader.EOF); Assert.False(reader.Read());
        reader.Close();
        Assert.Equal(0, text.Disposals); Assert.Equal(0, stream.Disposals); Assert.True(stream.CanRead);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Public_reader_materializes_ordinary_DOM_with_Fifth_Edition_names_and_PI(bool bytes)
    {
        foreach (string name in new[] { "root", "\u037F", "\U00010000" })
        {
            string xml = "<?probe data?><" + name + " " + name + "='a&amp;b'><child>text</child></" + name + ">";
            using var text = new ObservedText(xml);
            using var stream = new ObservedStream(xml);
            var options = new XmlSerializerOptions();
            using var reader = bytes ? options.CreateReader(stream) : options.CreateReader(text);
            Assert.IsType<DepthLimitedXmlReader>(reader); Assert.NotNull(reader.Settings);
            var document = new XmlDocument();
            document.Load(new CoreXmlFrameworkReader(reader));
            var pi = Assert.IsType<XmlProcessingInstruction>(document.FirstChild);
            Assert.Equal("probe", pi.Target); Assert.Equal("data", pi.Data);
            var root = Assert.IsType<XmlElement>(document.DocumentElement);
            Assert.Equal(name, root.Name); Assert.Equal(name, root.LocalName); Assert.Empty(root.NamespaceURI);
            Assert.Equal("a&b", root.GetAttribute(name));
            var attribute = Assert.IsType<XmlAttribute>(root.Attributes[0]);
            Assert.Equal(name, attribute.LocalName);
            var child = Assert.IsType<XmlElement>(root.FirstChild);
            Assert.Equal("child", child.Name); Assert.Equal("text", child.InnerText); Assert.Null(child.NextSibling);
            Assert.True(reader.EOF); Assert.False(reader.Read());
            reader.Close();
            Assert.Equal(0, text.Disposals); Assert.Equal(0, stream.Disposals); Assert.True(stream.CanRead);
        }
    }

    private sealed class ObservedText(string xml) : StringReader(xml)
    {
        internal int Reads, Units, MaxRequest, Disposals;
        public override int Read(char[] buffer, int index, int count)
        {
            Reads++; MaxRequest = Math.Max(MaxRequest, count);
            int read = base.Read(buffer, index, count); Units += read; return read;
        }
        protected override void Dispose(bool disposing) { Disposals++; base.Dispose(disposing); }
    }

    private sealed class ObservedStream(string xml) : MemoryStream(Encoding.UTF8.GetBytes(xml), writable: false)
    {
        internal int Reads, Units, MaxRequest, Disposals;
        public override int Read(byte[] buffer, int offset, int count)
        {
            Reads++; MaxRequest = Math.Max(MaxRequest, count);
            int read = base.Read(buffer, offset, count); Units += read; return read;
        }
        protected override void Dispose(bool disposing) { Disposals++; base.Dispose(disposing); }
    }
}

using System.Text;
using CoreXml;
using System.Xml;
using XmlTools.Shared;
using Code = CoreXml.Internal.Reader.ParserErrorCode;
using Failure = CoreXml.Internal.Reader.ParserFailure;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// Finite public candidate witnesses; execution and broader parity remain separate gates.
public sealed class P3PublicReaderRemainingTests
{
    [TestCase(false)] [TestCase(true)]
    public void Public_settings_are_mutable_detached_observations_not_parser_policy(bool bytes)
    {
        const string xml = "<root><child>value</child></root>";
        using var text = new ObservedText(xml);
        using var stream = new ObservedStream(xml);
        var options = new XmlSerializerOptions { MaxDepth = 4, MaxCharactersInDocument = 128, MaxCharactersFromEntities = 32 };
        using var reader = bytes ? options.CreateReader(stream) : options.CreateReader(text);
        reader.ShouldBeOfType<DepthLimitedXmlReader>();
        options.IsReadOnly.ShouldBeTrue();
        // Historical method name and rows retain identity; the prior mutable detached snapshots contract is retired.
        var observation = reader.Settings.ShouldBeOfType<CoreXmlReaderSettings>();
        var properties = typeof(CoreXmlReaderSettings).GetProperties();
        properties.ShouldAllMatch(property => property.GetSetMethod().ShouldBeNull());
        observation.XmlEdition.ShouldBe(Xml10Edition.Fifth);
        observation.AllowDtd.ShouldBeFalse(); observation.MaxDepth.ShouldBe(4);
        observation.MaxCharactersInDocument.ShouldBe(128L);
        observation.MaxCharactersFromEntities.ShouldBe(32L);
        observation.MaxEntityDepth.ShouldBe(64); observation.MaxContentModelDepth.ShouldBe(64);
        observation.EventObservation.ShouldBeFalse();
        observation.Async.ShouldBeTrue(); observation.CheckCharacters.ShouldBeTrue(); observation.CloseInput.ShouldBeFalse();
        var values = properties.Select(property => property.GetValue(observation)).ToArray();
        properties.Select(property => property.GetValue(reader.Settings.ShouldBeOfType<CoreXmlReaderSettings>())).ToArray().ShouldBe(values);
        options.AllowDtd.ShouldBeFalse(); options.MaxCharactersInDocument.ShouldBe(128L);
        reader.Read().ShouldBeTrue(); reader.Name.ShouldBe("root");
        reader.Read().ShouldBeTrue(); reader.ReadElementContentAsString().ShouldBe("value");
        reader.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
        reader.Read().ShouldBeFalse(); reader.EOF.ShouldBeTrue();
        properties.Select(property => property.GetValue(reader.Settings.ShouldBeOfType<CoreXmlReaderSettings>())).ToArray().ShouldBe(values);
        reader.Close();
        text.Disposals.ShouldBe(0); stream.Disposals.ShouldBe(0);
        stream.CanRead.ShouldBeTrue();
        if (!bytes) text.Peek().ShouldBe(-1);
    }
    [TestCase(false)] [TestCase(true)]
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
            reader.ShouldBeOfType<DepthLimitedXmlReader>();
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.XmlDeclaration);
            reader.GetAttribute("standalone").ShouldBe(standalone);
            if (string.Equals(standalone, "yes", StringComparison.Ordinal) && replacement.Length != 0)
            {
                var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => reader.Read());
                error.InnerException.ShouldBeOfType<Failure>().Code.ShouldBe(Code.UnsupportedDtdProfile);
                reader.ReadState.ShouldBe(CoreXmlReadState.Error);
                int calls = bytes ? stream.Reads : text.Reads;
                reader.Read().ShouldBeFalse();
                (bytes ? stream.Reads : text.Reads).ShouldBe(calls);
            }
            else
            {
                reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.DocumentType);
                reader.Read().ShouldBeTrue(); reader.Name.ShouldBe("r"); reader.IsEmptyElement.ShouldBeTrue();
                reader.Read().ShouldBeFalse(); reader.EOF.ShouldBeTrue();
            }
            reader.Close();
            text.Disposals.ShouldBe(0); stream.Disposals.ShouldBe(0); stream.CanRead.ShouldBeTrue();
        }
    }

    [Test]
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
            (await ReadNode()).ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.XmlDeclaration);
            (await ReadNode()).ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.DocumentType);
            (await ReadNode()).ShouldBeTrue(); reader.Name.ShouldBe("r");
            reader.GetAttribute("a").ShouldBe("one two");
            reader.MoveToAttribute("a").ShouldBeTrue(); reader.IsDefault.ShouldBeFalse();
            reader.ReadAttributeValue().ShouldBeTrue(); reader.Value.ShouldBe("one two");
            reader.ReadAttributeValue().ShouldBeFalse(); reader.MoveToElement().ShouldBeTrue();
            (await ReadNode()).ShouldBeFalse(); reader.EOF.ShouldBeTrue();
            reader.Close();
            text.Disposals.ShouldBe(0); stream.Disposals.ShouldBe(0); stream.CanRead.ShouldBeTrue();
        }
    }

    [Test]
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
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.XmlDeclaration);
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.DocumentType);
            reader.Read().ShouldBeTrue(); reader.Name.ShouldBe("r"); reader.IsEmptyElement.ShouldBeTrue();
            reader.Read().ShouldBeFalse(); reader.EOF.ShouldBeTrue();
            reader.Close();
            text.Disposals.ShouldBe(0); stream.Disposals.ShouldBe(0); stream.CanRead.ShouldBeTrue();
        }
    }
    [TestCase("","","<r>&word;</r>",true)]
    [TestCase("","","<r a='&word;'/>",true)]
    [TestCase("","<!ATTLIST r a CDATA '&word;'>","<r/>",false)]
    [TestCase("<!ENTITY owner '&word;'>","","<r/>",false)]
    [TestCase("<!ENTITY owner 'first'>","<!ENTITY owner '&word;'>","<r/>",false)]
    [TestCase("","<!ENTITY word 'later'>","<r>&word;</r>",true)]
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
            (await ReadNode()).ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.XmlDeclaration);
            if (published) { (await ReadNode()).ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.DocumentType); }
            var error = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () => { while (await ReadNode()) { } });
            error.InnerException.ShouldBeOfType<Failure>().Code.ShouldBe(Code.MalformedSubset);
            error.Message.ShouldContain("Standalone entity reference 'word' requires a declaration outside a parameter entity.",Shouldly.Case.Sensitive);
            error.LineNumber.ShouldBe(1); error.LinePosition.ShouldBe(xml.IndexOf("&word;", StringComparison.Ordinal) + 1);
            XmlConformance.Selection.PolicyReason(error).ShouldBeNull();
            reader.ReadState.ShouldBe(CoreXmlReadState.Error); (await ReadNode()).ShouldBeFalse();
            reader.Close(); text.Disposals.ShouldBe(0); stream.Disposals.ShouldBe(0); stream.CanRead.ShouldBeTrue();
        }
    }
    [TestCase("<!ATTLIST r a CDATA \"&word;\">")]
    [TestCase("<!ENTITY unused \"&#38;word;\">")]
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
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.XmlDeclaration);
            var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => reader.Read());
            error.InnerException.ShouldBeOfType<Failure>().Code.ShouldBe(Code.UnsupportedDtdProfile);
            XmlConformance.Selection.PolicyReason(error).ShouldBe("unsupported-dtd-profile-policy");
            reader.ReadState.ShouldBe(CoreXmlReadState.Error); reader.Read().ShouldBeFalse();
            reader.Close(); text.Disposals.ShouldBe(0); stream.Disposals.ShouldBe(0); stream.CanRead.ShouldBeTrue();
        }
    }
    [TestCase("<!ENTITY unused \"&#38;missing;\">","&#38;missing;",nameof(Code.UnsupportedDtdProfile),        "Undeclared raw entity references within parameter entities are outside the supported standalone profile.")]
    [TestCase("<!ENTITY unused \"&missing;\">","&missing;",nameof(Code.MalformedSubset),        "EntityValue references undeclared entity 'missing'.")]
    [TestCase("<!ATTLIST r a CDATA \"&#38;missing;\">","&#38;missing;",nameof(Code.MalformedSubset),        "Undefined attribute-value entity 'missing'.")]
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
                (await ReadNode()).ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.XmlDeclaration);
                var error = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () => { await ReadNode(); });
                Check(error);
                reader.ReadState.ShouldBe(CoreXmlReadState.Error); (await ReadNode()).ShouldBeFalse();
                reader.Close(); text.Disposals.ShouldBe(0); stream.Disposals.ShouldBe(0); stream.CanRead.ShouldBeTrue();
            }
            foreach (int chunk in new[] { int.MaxValue, 1 })
            {
                using var text = new BorrowedText(xml, chunk);
                using var stream = new BorrowedStream(Encoding.UTF8.GetBytes(xml), chunk);
                var options = new XmlSerializerOptions { AllowDtd = true, XmlEdition = edition };
                var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
_=bytes ? options.ValidateInternalDtd(stream) : options.ValidateInternalDtd(text));
                Check(error);
                options.IsReadOnly.ShouldBeTrue();
                text.Disposals.ShouldBe(0); stream.Disposals.ShouldBe(0); stream.CanRead.ShouldBeTrue();
            }
        }

        void Check(XmlProcessingException error)
        {
            error.InnerException.ShouldBeOfType<Failure>().Code.ToString().ShouldBe(code);
            error.LineNumber.ShouldBe(1); error.LinePosition.ShouldBe(xml.IndexOf(spelling, StringComparison.Ordinal) + 1);
            error.Message.ShouldBe(new XmlProcessingException(message, null, error.LineNumber, error.LinePosition).Message);
            XmlConformance.Selection.PolicyReason(error).ShouldBe(string.Equals(code, nameof(Code.UnsupportedDtdProfile), StringComparison.Ordinal) ? "unsupported-dtd-profile-policy" : null);
        }
    }
    [TestCase("yes","<!ENTITY word 'first'>","first")]
    [TestCase("no","","hello")]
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
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.XmlDeclaration);
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.DocumentType);
            reader.Read().ShouldBeTrue(); reader.Name.ShouldBe("r");
            reader.ReadElementContentAsString().ShouldBe(expected);
            reader.EOF.ShouldBeTrue(); reader.Read().ShouldBeFalse();
            reader.Close(); text.Disposals.ShouldBe(0); stream.Disposals.ShouldBe(0); stream.CanRead.ShouldBeTrue();
        }
    }
    [TestCase(false)] [TestCase(true)]
    public void Ordinary_initial_transport_fill_is_bounded_and_does_not_publish_a_node(bool bytes)
    {
        string value = new('a', 8192);
        string xml = "<r>" + value + "</r>";
        using var text = new ObservedText(xml);
        using var stream = new ObservedStream(xml);
        var options = new XmlSerializerOptions();
        using var reader = bytes ? options.CreateReader(stream) : options.CreateReader(text);
        reader.ShouldBeOfType<DepthLimitedXmlReader>();
        reader.Settings.ShouldNotBeNull();
        (bytes ? stream.Units : text.Units).ShouldBeInRange(1,4096);
        (bytes ? stream.MaxRequest : text.MaxRequest).ShouldBeInRange(1,4096);
        reader.ReadState.ShouldBe(CoreXmlReadState.Initial); reader.NodeType.ShouldBe(CoreXmlNodeType.None);
        reader.Value.ShouldBeEmpty(); reader.EOF.ShouldBeFalse();
        reader.Read().ShouldBeTrue(); reader.Name.ShouldBe("r");
        reader.ReadElementContentAsString().ShouldBe(value);
        reader.EOF.ShouldBeTrue(); reader.Read().ShouldBeFalse();
        reader.Close();
        text.Disposals.ShouldBe(0); stream.Disposals.ShouldBe(0); stream.CanRead.ShouldBeTrue();
    }
    [TestCase(false)] [TestCase(true)]
    public void Public_reader_materializes_ordinary_DOM_with_Fifth_Edition_names_and_PI(bool bytes)
    {
        foreach (string name in new[] { "root", "\u037F", "\U00010000" })
        {
            string xml = "<?probe data?><" + name + " " + name + "='a&amp;b'><child>text</child></" + name + ">";
            using var text = new ObservedText(xml);
            using var stream = new ObservedStream(xml);
            var options = new XmlSerializerOptions();
            using var reader = bytes ? options.CreateReader(stream) : options.CreateReader(text);
            reader.ShouldBeOfType<DepthLimitedXmlReader>(); reader.Settings.ShouldNotBeNull();
            var document = new XmlDocument();
            document.Load(new CoreXmlFrameworkReader(reader));
            var pi = document.FirstChild.ShouldBeOfType<XmlProcessingInstruction>();
            pi.Target.ShouldBe("probe"); pi.Data.ShouldBe("data");
            var root = document.DocumentElement.ShouldBeOfType<XmlElement>();
            root.Name.ShouldBe(name); root.LocalName.ShouldBe(name); root.NamespaceURI.ShouldBeEmpty();
            root.GetAttribute(name).ShouldBe("a&b");
            var attribute = root.Attributes[0].ShouldBeOfType<XmlAttribute>();
            attribute.LocalName.ShouldBe(name);
            var child = root.FirstChild.ShouldBeOfType<XmlElement>();
            child.Name.ShouldBe("child"); child.InnerText.ShouldBe("text"); child.NextSibling.ShouldBeNull();
            reader.EOF.ShouldBeTrue(); reader.Read().ShouldBeFalse();
            reader.Close();
            text.Disposals.ShouldBe(0); stream.Disposals.ShouldBe(0); stream.CanRead.ShouldBeTrue();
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

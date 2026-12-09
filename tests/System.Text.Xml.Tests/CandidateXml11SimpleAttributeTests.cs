using System.Security.Cryptography;
using System.Text;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml;
using System.Xml.Linq;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class CandidateXml11SimpleAttributeTests
{
    private const string Declaration = "<?xml version='1.1'?>";

    [CorpusFact, Trait("Category", "Corpus")]
    public void Original_inputs_and_outputs_are_pinned_and_attribute_values_are_observed()
    {
        string root = CorpusRepository.CorpusRoot;
        Assert.True(Path.IsPathFullyQualified(root));
        var catalog = XElement.Parse(new UTF8Encoding(false, true).GetString(Pinned(root, "xml11.xml", 13748,
            "b37e310e974b07b0084215932dfe591b969035da84787af122a9877a85923d96")));
        foreach (var pin in new[]
        {
            (Id: "031", Length: 259, Hash: "8be8a6603f71246873711fb6799c533ad4ddfec47b24c7cf7c416c08df598dd9", Latin1: true),
            (Id: "033", Length: 241, Hash: "5192f159b5dd2866b29e2769c58ca32af6b5baee7f9840a8a6de772b3f38eeec", Latin1: false)
        })
        {
            var entry = Assert.Single(catalog.Elements("TEST"), e => string.Equals((string?)e.Attribute("ID"), "rmt-" + pin.Id, StringComparison.Ordinal));
            Assert.Equal(pin.Id + ".xml", (string?)entry.Attribute("URI"));
            Assert.Equal("out/" + pin.Id + ".xml", (string?)entry.Attribute("OUTPUT"));
            Assert.Equal("valid", (string?)entry.Attribute("TYPE"));
            Assert.Equal("1.1", (string?)entry.Attribute("VERSION"));
            Assert.Equal("XML1.1", (string?)entry.Attribute("RECOMMENDATION"));
            Assert.Null(entry.Attribute("EDITION"));
            byte[] original = Pinned(root, pin.Id + ".xml", pin.Length, pin.Hash);
            byte[] output = Pinned(root, "out/" + pin.Id + ".xml", 46,
                "3a3ef2ac0a4829bfb1eb3233247f5cf9e36b501d99e4ddb9c895d1a1d1ed66e1");
            Assert.Equal("<?xml version=\"1.1\"?><foo bar=\"abc def\"></foo>", Encoding.UTF8.GetString(output));
            string decoded = (pin.Latin1 ? Encoding.Latin1 : new UTF8Encoding(false, true)).GetString(original);
            Assert.StartsWith("<?xml version=\"1.1\"", decoded);
            Assert.Contains("bar=\"abc" + (pin.Latin1 ? "\u0085" : "\u2028") + "def\"", decoded);
            foreach (bool bytes in new[] { false, true })
            foreach (int buffer in new[] { 1, 7 })
            {
                using var stream = new MemoryStream(original, writable: false);
                using var text = new StringReader(decoded);
                using var reader = bytes
                    ? new CandidateXmlReader(stream, allowDtd: false, xml11: true, xml11ElementDeclarations: true,
                        xml11SimpleAttributes: true, bufferSize: buffer, historicalExperimentalSemantics: true)
                    : new CandidateXmlReader(text, allowDtd: false, xml11: true, xml11ElementDeclarations: true,
                        xml11SimpleAttributes: true, bufferSize: buffer, historicalExperimentalSemantics: true);
                Root(reader, "foo");
                Assert.Equal(1, reader.AttributeCount);
                Assert.Equal("abc def", reader.GetAttribute("bar")); // Value oracle, not canonical byte equality or validity.
                Assert.True(reader.MoveToAttribute("bar"));
                Assert.False(reader.IsDefault);
                Assert.True(reader.MoveToElement());
                Drain(reader);
                Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
            }
        }
    }

    [Theory]
    [InlineData("CDATA", "  a  b  ", "  a  b  ")]
    [InlineData("NMTOKENS", "  a  b  ", "a b")]
    [InlineData("CDATA", "a\t\r\nb\u0085c\u2028d", "a  b c d")]
    [InlineData("NMTOKENS", "a\t\r\nb\u0085c\u2028d", "a b c d")]
    [InlineData("CDATA", "a&#x9;&#xA;&#xD;&#x85;&#x2028;b", "a\t\n\r\u0085\u2028b")]
    [InlineData("NMTOKENS", "a&#x9;&#xA;&#xD;&#x85;&#x2028;b", "a\t\n\r\u0085\u2028b")]
    [InlineData("NMTOKENS", "  a&#x20;  b  ", "a b")]
    [InlineData("ID", "  a\t\r\nb\u0085c\u2028d  ", "a b c d")]
    [InlineData("IDREF", "  a&#x20;  b  ", "a b")]
    [InlineData("IDREFS", "  a&#x9;&#xA;&#xD;&#x85;&#x2028;b  ", "a\t\n\r\u0085\u2028b")]
    [InlineData("NMTOKEN", "  a  b  ", "a b")]
    [InlineData("ID", "", "")]
    [InlineData("IDREF", "", "")]
    [InlineData("IDREFS", "", "")]
    [InlineData("NMTOKEN", "", "")]
    [InlineData("CDATA", "a\r\u0085b\r\u2028c", "a b  c")]
    [InlineData("NMTOKENS", "a\r\u0085b\r\u2028c", "a b c")]
    [InlineData("CDATA", "&lt;&amp;&quot;&apos;&gt;&#x1;&#x7F;", "<&\"'>\u0001\u007f")]
    public void Instance_default_and_fixed_values_distinguish_literals_from_references(string type, string literal, string expected)
    {
        foreach (bool bytes in new[] { false, true })
        foreach (int buffer in new[] { 1, 7 })
        foreach (string mode in new[] { "instance", "default", "fixed" })
        {
            string definition = string.Equals(mode, "instance", StringComparison.Ordinal) ? "#IMPLIED" : (string.Equals(mode, "fixed", StringComparison.Ordinal) ? "#FIXED " : "") + "'" + literal + "'";
            string xml = Declaration + "<!DOCTYPE r [<!ELEMENT r ANY><!ATTLIST r a " + type + " " + definition + ">]>" +
                "<r" + (string.Equals(mode, "instance", StringComparison.Ordinal) ? " a='" + literal + "'" : "") + "/>";
            using var reader = Open(xml, bytes, buffer);
            Root(reader);
            Assert.Equal(expected, reader.GetAttribute("a"));
            Assert.True(reader.MoveToAttribute("a"));
            Assert.Equal(!string.Equals(mode, "instance", StringComparison.Ordinal), reader.IsDefault);
            reader.MoveToElement();
            Drain(reader);
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Defaults_follow_explicit_attributes_in_declaration_order_without_validation(bool bytes)
    {
        using var reader = Open(Declaration + "<!DOCTYPE r [<!ELEMENT r EMPTY>" +
            "<!ATTLIST r absent CDATA #REQUIRED first CDATA 'one' fixed CDATA #FIXED 'declared' last CDATA 'three'>" +
            "<!ATTLIST r first CDATA 'ignored'>]><r z='explicit' fixed='different'>text<c/></r>", bytes);
        Root(reader);
        Assert.Null(reader.GetAttribute("absent")); // Missing #REQUIRED is validity, not well-formedness.
        Assert.Equal(4, reader.AttributeCount);
        string[] names = ["z", "fixed", "first", "last"];
        string[] values = ["explicit", "different", "one", "three"];
        for (int i = 0; i < names.Length; i++)
        {
            reader.MoveToAttribute(i);
            Assert.Equal(names[i], reader.Name);
            Assert.Equal(values[i], reader.Value);
            Assert.Equal(i >= 2, reader.IsDefault);
        }
        reader.MoveToElement();
        Drain(reader); // EMPTY, #FIXED and duplicate declarations are not validated either.
        Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Defaulted_namespaces_and_xml_context_apply_inherit_and_restore(bool bytes)
    {
        foreach (int buffer in new[] { 1, 7 })
        {
            using var reader = Open(Declaration + "<!DOCTYPE r [<!ELEMENT r ANY>" +
                "<!ATTLIST r xmlns CDATA 'urn:root' xmlns:p CDATA 'urn:p' p:a CDATA 'root' " +
                "xml:lang CDATA 'en' xml:space CDATA 'preserve'>" +
                "<!ATTLIST c xmlns CDATA 'urn:child' xmlns:p CDATA 'urn:child-p' p:a CDATA 'child' " +
                "xml:lang CDATA 'fr' xml:space CDATA 'default'>]>" +
                "<r><c><p:leaf plain='value'/></c><p:after plain='value'/></r>", bytes, buffer);
            Root(reader);
            Context("urn:root", "urn:p", "en", CoreXmlSpace.Preserve);
            foreach (string name in new[] { "xmlns", "xmlns:p", "p:a", "xml:lang", "xml:space" })
            {
                Assert.True(reader.MoveToAttribute(name));
                Assert.True(reader.IsDefault);
                Assert.True(reader.MoveToElement());
            }
            Assert.Equal("root", reader.GetAttribute("a", "urn:p"));
            Assert.True(reader.Read()); Assert.Equal("c", reader.Name);
            Context("urn:child", "urn:child-p", "fr", CoreXmlSpace.Default);
            Assert.Equal("child", reader.GetAttribute("a", "urn:child-p"));
            Assert.True(reader.Read()); Assert.Equal("p:leaf", reader.Name);
            Assert.Equal("urn:child-p", reader.NamespaceURI);
            Assert.Equal("value", reader.GetAttribute("plain", ""));
            Context("urn:child", "urn:child-p", "fr", CoreXmlSpace.Default);
            Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType);
            Assert.Equal("c", reader.Name);
            Context("urn:child", "urn:child-p", "fr", CoreXmlSpace.Default);
            Assert.True(reader.Read()); Assert.Equal("p:after", reader.Name);
            Assert.Equal("urn:p", reader.NamespaceURI);
            Assert.Equal("value", reader.GetAttribute("plain", ""));
            Context("urn:root", "urn:p", "en", CoreXmlSpace.Preserve);
            Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType);
            Assert.Equal("r", reader.Name);
            Context("urn:root", "urn:p", "en", CoreXmlSpace.Preserve);
            Drain(reader);
            Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);

            void Context(string defaultUri, string prefixUri, string lang, CoreXmlSpace space)
            {
                Assert.Equal(defaultUri, reader.LookupNamespace(""));
                Assert.Equal(prefixUri, reader.LookupNamespace("p"));
                if (reader.Prefix.Length == 0) Assert.Equal(defaultUri, reader.NamespaceURI);
                Assert.Equal(lang, reader.XmlLang);
                Assert.Equal(space, reader.XmlSpace);
            }
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Defaulted_prefix_bindings_do_not_bypass_duplicate_expanded_attribute_guard(bool bytes)
    {
        foreach (int buffer in new[] { 1, 7 })
        {
            using var reader = Open(Declaration + "<!DOCTYPE r [<!ELEMENT r ANY>" +
                "<!ATTLIST r xmlns:p CDATA 'urn:same' xmlns:q CDATA 'urn:same' q:a CDATA 'default'>]>" +
                "<r p:a='explicit'/>", bytes, buffer);
            bool published = false;
            var error = Assert.Throws<ParserFailure>(() =>
            {
                while (reader.Read())
                {
                    published |= reader.NodeType == CoreXmlNodeType.DocumentType;
                    Assert.NotEqual(CoreXmlNodeType.Element, reader.NodeType);
                }
            });
            Assert.True(published);
            Assert.NotNull(reader.Dtd);
            Assert.Equal(ParserErrorCode.MalformedDocument, error.Code);
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        }
    }

    [Theory]
    // ID, IDREF, IDREFS and NMTOKEN intentionally migrate to positive coverage below.
    [InlineData("ENTITY")] [InlineData("ENTITIES")]
    [InlineData("(a|b)")] [InlineData("NOTATION (n)")]
    public void Denied_attribute_types_fail_even_on_unused_elements(string type)
        => RejectedSubset("<!ATTLIST unused a " + type + " #IMPLIED>", ParserErrorCode.UnsupportedDtdProfile);

    [Theory]
    [InlineData("<!ENTITY e 'value'>")]
    [InlineData("<!ENTITY e SYSTEM 'urn:not-loaded'>")]
    [InlineData("<!ENTITY % p 'value'>")]
    [InlineData("<!ENTITY % p SYSTEM 'urn:not-loaded'>")]
    [InlineData("%p;")]
    [InlineData("<!NOTATION n SYSTEM 'urn:n'>")]
    public void Entity_and_notation_declarations_remain_policy_exclusions(string subset)
        => RejectedSubset(subset, ParserErrorCode.UnsupportedDtdProfile);

    [Theory]
    [InlineData("<!ATTLIST unused a CDATA '<'>")]
    [InlineData("<!ATTLIST unused a CDATA #FIXED '&#0;'>")]
    [InlineData("<!ATTLIST unused a CDATA '\u007f'>")]
    [InlineData("<!ATTLIST unused a CDATA '\u0080'>")]
    [InlineData("<!ATTLIST unused a CDATA #FIXED '\u0001'>")]
    public void Invalid_unused_defaults_fail_before_dtd_publication(string subset)
        => RejectedSubset(subset, ParserErrorCode.MalformedSubset);

    [Theory]
    [InlineData("<!ATTLIST unused a CDATA #IMPLIED><!ATTLIST unused a CDATA '&missing;'>")]
    [InlineData("<!ATTLIST unused a CDATA '&missing;'>")]
    [InlineData("<!ATTLIST unused a CDATA #FIXED '&missing;'>")]
    public void General_references_in_unused_defaults_are_policy_exclusions(string subset)
        => RejectedSubset(subset, ParserErrorCode.UnsupportedDtdProfile);

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Undeclared_instance_entity_fails_after_the_admitted_subset(bool bytes)
    {
        using var reader = Open(Declaration + "<!DOCTYPE r [<!ELEMENT r ANY><!ATTLIST r a CDATA #IMPLIED>]><r a='&missing;'/>", bytes);
        bool published = false;
        var error = Assert.Throws<ParserFailure>(() =>
        {
            while (reader.Read()) published |= reader.NodeType == CoreXmlNodeType.DocumentType;
        });
        Assert.True(published);
        Assert.NotNull(reader.Dtd);
        Assert.Equal(ParserErrorCode.UnsupportedDtdProfile, error.Code);
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
    }

    [Theory]
    [InlineData("SYSTEM 'urn:not-loaded'")]
    [InlineData("PUBLIC 'example' 'urn:not-loaded'")]
    public void External_subsets_are_not_authorized_by_the_attribute_flag(string identifier)
    {
        foreach (bool bytes in new[] { false, true })
        {
            using var reader = Open(Declaration + "<!DOCTYPE r " + identifier + "><r/>", bytes);
            Assert.Equal(ParserErrorCode.ExternalResource, Assert.Throws<ParserFailure>(() => Drain(reader)).Code);
            Assert.True(reader.HasExternalSubset);
            Assert.Null(reader.Dtd);
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Element_only_profile_still_excludes_attlist(bool bytes)
    {
        using var reader = Open(Declaration + "<!DOCTYPE r [<!ELEMENT r ANY><!ATTLIST r a CDATA #IMPLIED>]><r/>",
            bytes, attributes: false);
        Assert.Equal(ParserErrorCode.UnsupportedDtdProfile, Assert.Throws<ParserFailure>(() => Drain(reader)).Code);
        Assert.Null(reader.Dtd);
    }

    [Theory]
    [InlineData(false, false, false)] [InlineData(false, true, false)]
    [InlineData(false, false, true)] [InlineData(false, true, true)]
    [InlineData(true, false, false)] [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public void Bad_flag_combinations_read_neither_source(bool xml11, bool elements, bool allowDtd)
    {
        using var text = new UnreadText();
        using var stream = new UnreadStream();
        Assert.Throws<ArgumentException>(() => new CandidateXmlReader(text, xml11: xml11,
            xml11ElementDeclarations: elements, xml11SimpleAttributes: true, allowDtd: allowDtd, historicalExperimentalSemantics: true));
        Assert.Throws<ArgumentException>(() => new CandidateXmlReader(stream, xml11: xml11,
            xml11ElementDeclarations: elements, xml11SimpleAttributes: true, allowDtd: allowDtd, historicalExperimentalSemantics: true));
        Assert.Equal(0, text.Reads);
        Assert.Equal(0, stream.Reads);
    }

    private static void RejectedSubset(string subset, ParserErrorCode code)
    {
        foreach (bool bytes in new[] { false, true })
        foreach (int buffer in new[] { 1, 7 })
        {
            using var reader = Open(Declaration + "<!DOCTYPE r [<!ELEMENT r ANY>" + subset + "]><r/>", bytes, buffer);
            bool published = false;
            var error = Assert.Throws<ParserFailure>(() =>
            {
                while (reader.Read()) published |= reader.NodeType == CoreXmlNodeType.DocumentType;
            });
            Assert.Equal(code, error.Code);
            Assert.False(published);
            Assert.Null(reader.Dtd);
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        }
    }

    [Theory]
    [InlineData("ID")] [InlineData("IDREF")] [InlineData("IDREFS")] [InlineData("NMTOKEN")]
    public void Tokenized_names_normalize_defaults_and_overrides_without_validating(string type)
    {
        foreach (bool bytes in new[] { false, true })
        foreach (int buffer in new[] { 1, 7 })
        foreach (string mode in new[] { "instance", "default", "fixed", "override" })
        {
            string definition = string.Equals(mode, "instance", StringComparison.Ordinal) ? "#IMPLIED" :
                (mode is "fixed" or "override" ? "#FIXED " : "") + "'  declared  value  '";
            string value = "  9bad\t name&#x20;  !&#x9;&#x85;  ";
            string xml = Declaration + "<!DOCTYPE r [<!ELEMENT r ANY><!ATTLIST r a " + type + " " +
                definition + " b " + type + " #IMPLIED><!ATTLIST c a " + type + " #IMPLIED>]><r" +
                (mode is "instance" or "override" ? " a='" + value + "'" : "") +
                " b='dangling !'><c a='duplicate'/><c a='duplicate'/></r>";
            using var reader = Open(xml, bytes, buffer);
            Root(reader);
            Assert.Equal(mode is "instance" or "override" ? "9bad name !\t\u0085" : "declared value", reader.GetAttribute("a"));
            Assert.True(reader.MoveToAttribute("a"));
            Assert.Equal(mode is "default" or "fixed", reader.IsDefault);
            reader.MoveToElement();
            Assert.Equal("dangling !", reader.GetAttribute("b"));
            Drain(reader); // Lexical validity, duplicate IDs, dangling references and #FIXED are not validated.
            Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
        }
    }

    [Theory]
    [InlineData("CDATA")] [InlineData("ID")] [InlineData("IDREF")]
    [InlineData("IDREFS")] [InlineData("NMTOKEN")] [InlineData("NMTOKENS")]
    public void Losing_simple_types_parse_without_replacing_first_definition(string type)
    {
        foreach (bool bytes in new[] { false, true })
        {
            using var reader = Open(Declaration + "<!DOCTYPE r [<!ELEMENT r ANY><!ATTLIST r a CDATA 'kept'><!ATTLIST r a " + type + " #IMPLIED>]><r/>", bytes);
            Root(reader); Assert.Equal("kept", reader.GetAttribute("a"));
            Assert.Equal(DtdAttributeType.CData, reader.Dtd!.Attributes[("r", "a")].Type);
            Drain(reader);
        }
    }

    [Theory]
    [InlineData("ENTITY")] [InlineData("ENTITIES")] [InlineData("NOTATION")]
    [InlineData("unknown")] [InlineData("(a|b)")]
    public void Losing_types_do_not_bypass_simple_attribute_profile_exclusions(string type)
        => RejectedSubset("<!ATTLIST r a CDATA 'kept'><!ATTLIST r a " + type + " #IMPLIED>", ParserErrorCode.UnsupportedDtdProfile);

    private static CandidateXmlReader Open(string xml, bool bytes, int buffer = 1, bool attributes = true) => bytes
        ? new CandidateXmlReader(new MemoryStream(Encoding.UTF8.GetBytes(xml)), allowDtd: false, xml11: true,
            xml11ElementDeclarations: true, xml11SimpleAttributes: attributes, bufferSize: buffer, historicalExperimentalSemantics: true)
        : new CandidateXmlReader(new StringReader(xml), allowDtd: false, xml11: true,
            xml11ElementDeclarations: true, xml11SimpleAttributes: attributes, bufferSize: buffer, historicalExperimentalSemantics: true);

    private static void Root(CandidateXmlReader reader, string name = "r")
    {
        bool doctype = false;
        while (reader.Read())
        {
            if (reader.NodeType == CoreXmlNodeType.DocumentType) { doctype = true; Assert.NotNull(reader.Dtd); }
            if (reader.NodeType != CoreXmlNodeType.Element) continue;
            Assert.True(doctype);
            Assert.Equal(name, reader.Name);
            return;
        }
        Assert.Fail("No root element observed.");
    }

    private static byte[] Pinned(string root, string name, int length, string hash)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(root, "eduni/xml-1.1", name));
        Assert.Equal(length, data.Length);
        Assert.Equal(hash, Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant());
        return data;
    }
    private static void Drain(CoreXmlReader reader) { while (reader.Read()) { } }
    private sealed class UnreadText : StringReader
    {
        internal int Reads;
        internal UnreadText() : base(Declaration + "<r/>") { }
        public override int Read(char[] buffer, int index, int count) { Reads++; throw new InvalidOperationException("Unexpected read"); }
        public override int Read(Span<char> buffer) { Reads++; throw new InvalidOperationException("Unexpected read"); }
        public override int Read() { Reads++; throw new InvalidOperationException("Unexpected read"); }
    }
    private sealed class UnreadStream : MemoryStream
    {
        internal int Reads;
        public override int Read(byte[] buffer, int offset, int count) { Reads++; throw new InvalidOperationException("Unexpected read"); }
        public override int Read(Span<byte> buffer) { Reads++; throw new InvalidOperationException("Unexpected read"); }
        public override int ReadByte() { Reads++; throw new InvalidOperationException("Unexpected read"); }
    }
}

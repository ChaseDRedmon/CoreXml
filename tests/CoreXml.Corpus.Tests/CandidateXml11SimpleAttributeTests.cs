using System.Security.Cryptography;
using System.Text;
using CoreXml.Internal.Reader;
using System.Xml.Linq;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class CandidateXml11SimpleAttributeTests
{
    private const string Declaration = "<?xml version='1.1'?>";

    [CorpusFact, Category("Corpus")]
    public void Original_inputs_and_outputs_are_pinned_and_attribute_values_are_observed()
    {
        string root = CorpusRepository.CorpusRoot;
        Path.IsPathFullyQualified(root).ShouldBeTrue();
        var catalog = XElement.Parse(new UTF8Encoding(false, true).GetString(Pinned(root, "xml11.xml", 13748,
            "b37e310e974b07b0084215932dfe591b969035da84787af122a9877a85923d96")));
        foreach (var pin in new[]
        {
            (Id: "031", Length: 259, Hash: "8be8a6603f71246873711fb6799c533ad4ddfec47b24c7cf7c416c08df598dd9", Latin1: true),
            (Id: "033", Length: 241, Hash: "5192f159b5dd2866b29e2769c58ca32af6b5baee7f9840a8a6de772b3f38eeec", Latin1: false)
        })
        {
            var entry = catalog.Elements("TEST").Where(e => string.Equals((string?)e.Attribute("ID"), "rmt-" + pin.Id, StringComparison.Ordinal)).ShouldHaveSingleItem();
            ((string?)entry.Attribute("URI")).ShouldBe(pin.Id + ".xml");
            ((string?)entry.Attribute("OUTPUT")).ShouldBe("out/" + pin.Id + ".xml");
            ((string?)entry.Attribute("TYPE")).ShouldBe("valid");
            ((string?)entry.Attribute("VERSION")).ShouldBe("1.1");
            ((string?)entry.Attribute("RECOMMENDATION")).ShouldBe("XML1.1");
            entry.Attribute("EDITION").ShouldBeNull();
            byte[] original = Pinned(root, pin.Id + ".xml", pin.Length, pin.Hash);
            byte[] output = Pinned(root, "out/" + pin.Id + ".xml", 46,
                "3a3ef2ac0a4829bfb1eb3233247f5cf9e36b501d99e4ddb9c895d1a1d1ed66e1");
            Encoding.UTF8.GetString(output).ShouldBe("<?xml version=\"1.1\"?><foo bar=\"abc def\"></foo>");
            string decoded = (pin.Latin1 ? Encoding.Latin1 : new UTF8Encoding(false, true)).GetString(original);
            decoded.ShouldStartWith("<?xml version=\"1.1\"",Shouldly.Case.Sensitive);
            decoded.ShouldContain("bar=\"abc" + (pin.Latin1 ? "\u0085" : "\u2028") + "def\"",Shouldly.Case.Sensitive);
            foreach (bool bytes in new[] { false, true })
            foreach (int buffer in new[] { 1, 7 })
            {
                using var stream = new MemoryStream(original, writable: false);
                using var text = new StringReader(decoded);
                using var reader = bytes
                    ? new Utf16ConformanceXmlReader(stream, allowDtd: false, xml11: true, xml11ElementDeclarations: true,
                        xml11SimpleAttributes: true, bufferSize: buffer, historicalExperimentalSemantics: true)
                    : new Utf16ConformanceXmlReader(text, allowDtd: false, xml11: true, xml11ElementDeclarations: true,
                        xml11SimpleAttributes: true, bufferSize: buffer, historicalExperimentalSemantics: true);
                Root(reader, "foo");
                reader.AttributeCount.ShouldBe(1);
                reader.GetAttribute("bar").ShouldBe("abc def"); // Value oracle, not canonical byte equality or validity.
                reader.MoveToAttribute("bar").ShouldBeTrue();
                reader.IsDefault.ShouldBeFalse();
                reader.MoveToElement().ShouldBeTrue();
                Drain(reader);
                reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
            }
        }
    }
    [TestCase("CDATA","  a  b  ","  a  b  ")]
    [TestCase("NMTOKENS","  a  b  ","a b")]
    [TestCase("CDATA","a\t\r\nb\u0085c\u2028d","a  b c d")]
    [TestCase("NMTOKENS","a\t\r\nb\u0085c\u2028d","a b c d")]
    [TestCase("CDATA","a&#x9;&#xA;&#xD;&#x85;&#x2028;b","a\t\n\r\u0085\u2028b")]
    [TestCase("NMTOKENS","a&#x9;&#xA;&#xD;&#x85;&#x2028;b","a\t\n\r\u0085\u2028b")]
    [TestCase("NMTOKENS","  a&#x20;  b  ","a b")]
    [TestCase("ID","  a\t\r\nb\u0085c\u2028d  ","a b c d")]
    [TestCase("IDREF","  a&#x20;  b  ","a b")]
    [TestCase("IDREFS","  a&#x9;&#xA;&#xD;&#x85;&#x2028;b  ","a\t\n\r\u0085\u2028b")]
    [TestCase("NMTOKEN","  a  b  ","a b")]
    [TestCase("ID","","")]
    [TestCase("IDREF","","")]
    [TestCase("IDREFS","","")]
    [TestCase("NMTOKEN","","")]
    [TestCase("CDATA","a\r\u0085b\r\u2028c","a b  c")]
    [TestCase("NMTOKENS","a\r\u0085b\r\u2028c","a b c")]
    [TestCase("CDATA","&lt;&amp;&quot;&apos;&gt;&#x1;&#x7F;","<&\"'>\u0001\u007f")]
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
            reader.GetAttribute("a").ShouldBe(expected);
            reader.MoveToAttribute("a").ShouldBeTrue();
            reader.IsDefault.ShouldBe(!string.Equals(mode, "instance", StringComparison.Ordinal));
            reader.MoveToElement();
            Drain(reader);
        }
    }
    [TestCase(false)] [TestCase(true)]
    public void Defaults_follow_explicit_attributes_in_declaration_order_without_validation(bool bytes)
    {
        using var reader = Open(Declaration + "<!DOCTYPE r [<!ELEMENT r EMPTY>" +
            "<!ATTLIST r absent CDATA #REQUIRED first CDATA 'one' fixed CDATA #FIXED 'declared' last CDATA 'three'>" +
            "<!ATTLIST r first CDATA 'ignored'>]><r z='explicit' fixed='different'>text<c/></r>", bytes);
        Root(reader);
        reader.GetAttribute("absent").ShouldBeNull(); // Missing #REQUIRED is validity, not well-formedness.
        reader.AttributeCount.ShouldBe(4);
        string[] names = ["z", "fixed", "first", "last"];
        string[] values = ["explicit", "different", "one", "three"];
        for (int i = 0; i < names.Length; i++)
        {
            reader.MoveToAttribute(i);
            reader.Name.ShouldBe(names[i]);
            reader.Value.ShouldBe(values[i]);
            reader.IsDefault.ShouldBe(i >= 2);
        }
        reader.MoveToElement();
        Drain(reader); // EMPTY, #FIXED and duplicate declarations are not validated either.
        reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
    }
    [TestCase(false)] [TestCase(true)]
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
                reader.MoveToAttribute(name).ShouldBeTrue();
                reader.IsDefault.ShouldBeTrue();
                reader.MoveToElement().ShouldBeTrue();
            }
            reader.GetAttribute("a", "urn:p").ShouldBe("root");
            reader.Read().ShouldBeTrue(); reader.Name.ShouldBe("c");
            Context("urn:child", "urn:child-p", "fr", CoreXmlSpace.Default);
            reader.GetAttribute("a", "urn:child-p").ShouldBe("child");
            reader.Read().ShouldBeTrue(); reader.Name.ShouldBe("p:leaf");
            reader.NamespaceURI.ShouldBe("urn:child-p");
            reader.GetAttribute("plain", "").ShouldBe("value");
            Context("urn:child", "urn:child-p", "fr", CoreXmlSpace.Default);
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
            reader.Name.ShouldBe("c");
            Context("urn:child", "urn:child-p", "fr", CoreXmlSpace.Default);
            reader.Read().ShouldBeTrue(); reader.Name.ShouldBe("p:after");
            reader.NamespaceURI.ShouldBe("urn:p");
            reader.GetAttribute("plain", "").ShouldBe("value");
            Context("urn:root", "urn:p", "en", CoreXmlSpace.Preserve);
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
            reader.Name.ShouldBe("r");
            Context("urn:root", "urn:p", "en", CoreXmlSpace.Preserve);
            Drain(reader);
            reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);

            void Context(string defaultUri, string prefixUri, string lang, CoreXmlSpace space)
            {
                reader.LookupNamespace("").ShouldBe(defaultUri);
                reader.LookupNamespace("p").ShouldBe(prefixUri);
                if (reader.Prefix.Length == 0) reader.NamespaceURI.ShouldBe(defaultUri);
                reader.XmlLang.ShouldBe(lang);
                reader.XmlSpace.ShouldBe(space);
            }
        }
    }
    [TestCase(false)] [TestCase(true)]
    public void Defaulted_prefix_bindings_do_not_bypass_duplicate_expanded_attribute_guard(bool bytes)
    {
        foreach (int buffer in new[] { 1, 7 })
        {
            using var reader = Open(Declaration + "<!DOCTYPE r [<!ELEMENT r ANY>" +
                "<!ATTLIST r xmlns:p CDATA 'urn:same' xmlns:q CDATA 'urn:same' q:a CDATA 'default'>]>" +
                "<r p:a='explicit'/>", bytes, buffer);
            bool published = false;
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() =>
            {
                while (reader.Read())
                {
                    published |= reader.NodeType == CoreXmlNodeType.DocumentType;
                    reader.NodeType.ShouldNotBe(CoreXmlNodeType.Element);
                }
            });
            published.ShouldBeTrue();
            reader.Dtd.ShouldNotBeNull();
            error.Code.ShouldBe(ParserErrorCode.MalformedDocument);
            reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        }
    }
    // ID, IDREF, IDREFS and NMTOKEN intentionally migrate to positive coverage below.
    [TestCase("ENTITY")] [TestCase("ENTITIES")]
    [TestCase("(a|b)")] [TestCase("NOTATION (n)")]
    public void Denied_attribute_types_fail_even_on_unused_elements(string type)
        => RejectedSubset("<!ATTLIST unused a " + type + " #IMPLIED>", ParserErrorCode.UnsupportedDtdProfile);
    [TestCase("<!ENTITY e 'value'>")]
    [TestCase("<!ENTITY e SYSTEM 'urn:not-loaded'>")]
    [TestCase("<!ENTITY % p 'value'>")]
    [TestCase("<!ENTITY % p SYSTEM 'urn:not-loaded'>")]
    [TestCase("%p;")]
    [TestCase("<!NOTATION n SYSTEM 'urn:n'>")]
    public void Entity_and_notation_declarations_remain_policy_exclusions(string subset)
        => RejectedSubset(subset, ParserErrorCode.UnsupportedDtdProfile);
    [TestCase("<!ATTLIST unused a CDATA '<'>")]
    [TestCase("<!ATTLIST unused a CDATA #FIXED '&#0;'>")]
    [TestCase("<!ATTLIST unused a CDATA '\u007f'>")]
    [TestCase("<!ATTLIST unused a CDATA '\u0080'>")]
    [TestCase("<!ATTLIST unused a CDATA #FIXED '\u0001'>")]
    public void Invalid_unused_defaults_fail_before_dtd_publication(string subset)
        => RejectedSubset(subset, ParserErrorCode.MalformedSubset);
    [TestCase("<!ATTLIST unused a CDATA #IMPLIED><!ATTLIST unused a CDATA '&missing;'>")]
    [TestCase("<!ATTLIST unused a CDATA '&missing;'>")]
    [TestCase("<!ATTLIST unused a CDATA #FIXED '&missing;'>")]
    public void General_references_in_unused_defaults_are_policy_exclusions(string subset)
        => RejectedSubset(subset, ParserErrorCode.UnsupportedDtdProfile);
    [TestCase(false)] [TestCase(true)]
    public void Undeclared_instance_entity_fails_after_the_admitted_subset(bool bytes)
    {
        using var reader = Open(Declaration + "<!DOCTYPE r [<!ELEMENT r ANY><!ATTLIST r a CDATA #IMPLIED>]><r a='&missing;'/>", bytes);
        bool published = false;
        var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() =>
        {
            while (reader.Read()) published |= reader.NodeType == CoreXmlNodeType.DocumentType;
        });
        published.ShouldBeTrue();
        reader.Dtd.ShouldNotBeNull();
        error.Code.ShouldBe(ParserErrorCode.UnsupportedDtdProfile);
        reader.ReadState.ShouldBe(CoreXmlReadState.Error);
    }
    [TestCase("SYSTEM 'urn:not-loaded'")]
    [TestCase("PUBLIC 'example' 'urn:not-loaded'")]
    public void External_subsets_are_not_authorized_by_the_attribute_flag(string identifier)
    {
        foreach (bool bytes in new[] { false, true })
        {
            using var reader = Open(Declaration + "<!DOCTYPE r " + identifier + "><r/>", bytes);
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader)).Code.ShouldBe(ParserErrorCode.ExternalResource);
            reader.HasExternalSubset.ShouldBe(true);
            reader.Dtd.ShouldBeNull();
        }
    }
    [TestCase(false)] [TestCase(true)]
    public void Element_only_profile_still_excludes_attlist(bool bytes)
    {
        using var reader = Open(Declaration + "<!DOCTYPE r [<!ELEMENT r ANY><!ATTLIST r a CDATA #IMPLIED>]><r/>",
            bytes, attributes: false);
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader)).Code.ShouldBe(ParserErrorCode.UnsupportedDtdProfile);
        reader.Dtd.ShouldBeNull();
    }
    [TestCase(false,false,false)] [TestCase(false,true,false)]
    [TestCase(false,false,true)] [TestCase(false,true,true)]
    [TestCase(true,false,false)] [TestCase(true,false,true)]
    [TestCase(true,true,true)]
    public void Bad_flag_combinations_read_neither_source(bool xml11, bool elements, bool allowDtd)
    {
        using var text = new UnreadText();
        using var stream = new UnreadStream();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new Utf16ConformanceXmlReader(text, xml11: xml11,
            xml11ElementDeclarations: elements, xml11SimpleAttributes: true, allowDtd: allowDtd, historicalExperimentalSemantics: true));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new Utf16ConformanceXmlReader(stream, xml11: xml11,
            xml11ElementDeclarations: elements, xml11SimpleAttributes: true, allowDtd: allowDtd, historicalExperimentalSemantics: true));
        text.Reads.ShouldBe(0);
        stream.Reads.ShouldBe(0);
    }

    private static void RejectedSubset(string subset, ParserErrorCode code)
    {
        foreach (bool bytes in new[] { false, true })
        foreach (int buffer in new[] { 1, 7 })
        {
            using var reader = Open(Declaration + "<!DOCTYPE r [<!ELEMENT r ANY>" + subset + "]><r/>", bytes, buffer);
            bool published = false;
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() =>
            {
                while (reader.Read()) published |= reader.NodeType == CoreXmlNodeType.DocumentType;
            });
            error.Code.ShouldBe(code);
            published.ShouldBeFalse();
            reader.Dtd.ShouldBeNull();
            reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        }
    }
    [TestCase("ID")] [TestCase("IDREF")] [TestCase("IDREFS")] [TestCase("NMTOKEN")]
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
            reader.GetAttribute("a").ShouldBe(mode is "instance" or "override" ? "9bad name !\t\u0085" : "declared value");
            reader.MoveToAttribute("a").ShouldBeTrue();
            reader.IsDefault.ShouldBe(mode is "default" or "fixed");
            reader.MoveToElement();
            reader.GetAttribute("b").ShouldBe("dangling !");
            Drain(reader); // Lexical validity, duplicate IDs, dangling references and #FIXED are not validated.
            reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
        }
    }
    [TestCase("CDATA")] [TestCase("ID")] [TestCase("IDREF")]
    [TestCase("IDREFS")] [TestCase("NMTOKEN")] [TestCase("NMTOKENS")]
    public void Losing_simple_types_parse_without_replacing_first_definition(string type)
    {
        foreach (bool bytes in new[] { false, true })
        {
            using var reader = Open(Declaration + "<!DOCTYPE r [<!ELEMENT r ANY><!ATTLIST r a CDATA 'kept'><!ATTLIST r a " + type + " #IMPLIED>]><r/>", bytes);
            Root(reader); reader.GetAttribute("a").ShouldBe("kept");
            reader.Dtd!.Attributes[("r", "a")].Type.ShouldBe(DtdAttributeType.CData);
            Drain(reader);
        }
    }
    [TestCase("ENTITY")] [TestCase("ENTITIES")] [TestCase("NOTATION")]
    [TestCase("unknown")] [TestCase("(a|b)")]
    public void Losing_types_do_not_bypass_simple_attribute_profile_exclusions(string type)
        => RejectedSubset("<!ATTLIST r a CDATA 'kept'><!ATTLIST r a " + type + " #IMPLIED>", ParserErrorCode.UnsupportedDtdProfile);

    private static Utf16ConformanceXmlReader Open(string xml, bool bytes, int buffer = 1, bool attributes = true) => bytes
        ? new Utf16ConformanceXmlReader(new MemoryStream(Encoding.UTF8.GetBytes(xml)), allowDtd: false, xml11: true,
            xml11ElementDeclarations: true, xml11SimpleAttributes: attributes, bufferSize: buffer, historicalExperimentalSemantics: true)
        : new Utf16ConformanceXmlReader(new StringReader(xml), allowDtd: false, xml11: true,
            xml11ElementDeclarations: true, xml11SimpleAttributes: attributes, bufferSize: buffer, historicalExperimentalSemantics: true);

    private static void Root(Utf16ConformanceXmlReader reader, string name = "r")
    {
        bool doctype = false;
        while (reader.Read())
        {
            if (reader.NodeType == CoreXmlNodeType.DocumentType) { doctype = true; reader.Dtd.ShouldNotBeNull(); }
            if (reader.NodeType != CoreXmlNodeType.Element) continue;
            doctype.ShouldBeTrue();
            reader.Name.ShouldBe(name);
            return;
        }
        throw new ShouldAssertException("No root element observed.");
    }

    private static byte[] Pinned(string root, string name, int length, string hash)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(root, "eduni/xml-1.1", name));
        data.Length.ShouldBe(length);
        Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant().ShouldBe(hash);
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

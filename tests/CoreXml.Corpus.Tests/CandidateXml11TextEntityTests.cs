using System.Security.Cryptography;
using System.Text;
using CoreXml.Internal.Reader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class CandidateXml11TextEntityTests
{
    private const string Declaration = "<?xml version='1.1'?>";

    [CorpusFact, Category("Corpus")]
    public void Original_bytes_have_context_specific_values_not_validity_errors()
    {
        string root = CorpusRepository.CorpusRoot;
        Path.IsPathFullyQualified(root).ShouldBeTrue();
        foreach (var pin in new[]
        {
            (Id: "035", Length: 376, Hash: "bc35339f2c81ef9c9719a99bde53d2d8a21b833570936b7e57a6e62d0fe838d7", Attribute: true, Value: "abc def"),
            (Id: "037", Length: 442, Hash: "d887c03f6a728f7d44b5666809251353d9c69cf9782d333a93241d4c82d4308b", Attribute: true, Value: "abc\u0085def"),
            (Id: "051", Length: 333, Hash: "5c00deed8d4bad65ac02dbf30b71b94f14cd888fbb76b6e02b1f10f24e33aa15", Attribute: false, Value: "\r"),
            (Id: "053", Length: 405, Hash: "c71c1f42216ba60644721c728ec3ac67df3dbc98ea0975606bc427395227a323", Attribute: false, Value: "abc\u0085def")
        })
        {
            byte[] original = File.ReadAllBytes(Path.Combine(root, "eduni", "xml-1.1", pin.Id + ".xml"));
            original.Length.ShouldBe(pin.Length);
            Convert.ToHexString(SHA256.HashData(original)).ToLowerInvariant().ShouldBe(pin.Hash);
            string xml = Encoding.Latin1.GetString(original);
            foreach (bool bytes in new[] { false, true })
            foreach (int buffer in new[] { 1, 7 })
            {
                using var reader = Open(xml, bytes, buffer, attributes: pin.Attribute, models: !pin.Attribute, original: original);
                ReadContent(reader, pin.Attribute ? pin.Value : null).ShouldBe(pin.Attribute ? "" : pin.Value);
                reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
                reader.Dtd.ShouldNotBeNull();
            }
        }
    }
    [TestCase("plain text","plain text","plain text")]
    [TestCase("&#37;","%","%")]
    [TestCase("&#37;p;","%p;","%p;")]
    [TestCase("a\rb","a\nb","a b")]
    [TestCase("a\u0085b","a\nb","a b")]
    [TestCase("a\r\u0085b","a\nb","a b")]
    [TestCase("a&#13;b","a\rb","a b")]
    [TestCase("a&#133;b","a\u0085b","a\u0085b")]
    // Previously excluded by the bounded profile; now admitted with numeric-origin proof.
    [TestCase("&#1;","\u0001","\u0001")]
    [TestCase("&#x7F;&#x9F;","\u007f\u009f","\u007f\u009f")]
    [TestCase("a&#34;&#39;b","a\"'b","a\"'b")]
    public void Safe_replacement_preserves_origin_and_quotes(string replacement, string content, string attribute)
    {
        foreach (bool bytes in new[] { false, true })
        foreach (int buffer in new[] { 1, 7 })
        {
            string xml = Document("<!ENTITY e '" + replacement + "'>", "<r a=\"&e;\">&e;</r>");
            using var reader = Open(xml, bytes, buffer);
            ReadContent(reader, attribute).ShouldBe(content);
            reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
        }
    }

    [Test]
    public void Literal_restricted_controls_remain_malformed()
    {
        foreach (bool bytes in new[] { false, true })
        foreach (string xml in new[] { Document("<!ENTITY e '\u0001'>", "<r/>"),
            Document("<!ENTITY e '&#1;'>", "<r>\u0001</r>"),
            Document("<!ENTITY e '&#1;'>", "<r a='\u0001'/>"),
            Document("<!ENTITY e '&#1;'>", "<r>&e;\u0001</r>") })
        {
            using var reader = Open(xml, bytes);
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => { while (reader.Read()) { } }).Code.ShouldBe(ParserErrorCode.MalformedSubset);
        }
    }

    [Test]
    public void Validated_frame_proof_is_identity_bound_and_ends_at_pop()
    {
        using var input = new Utf16ParserInput(new StringReader("<!ENTITY e '&#1;'>]"), xml11: true);
        var subset = new InternalSubsetReader(input, xml11ElementDeclarations: true, xml11TextEntities: true);
        var entity = subset.ReadModel(stopAtEndBracket: true).Entities[("e", false)];
        input.PushEntity(entity, subset);
        var value = new StringBuilder();
        subset.ReadXmlCharacter(value);
        value.ToString().ShouldBe("\u0001");
        input.PopEntity();
        input.InValidatedXml11TextEntity.ShouldBeFalse();
        input.PushEntity(entity with { }, subset);
        input.InValidatedXml11TextEntity.ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => subset.ReadXmlCharacter(new StringBuilder())).Code.ShouldBe(ParserErrorCode.MalformedSubset);
    }

    [Test]
    public void Unchecked_frames_do_not_inherit_numeric_origin()
    {
        using var input = new Utf16ParserInput(new StringReader("<!ENTITY e '&#1;'>]"), xml11: true);
        var subset = new InternalSubsetReader(input, xml11ElementDeclarations: true, xml11TextEntities: true);
        var entity = subset.ReadModel(stopAtEndBracket: true).Entities[("e", false)];
        input.PushEntity(entity); // Even an admitted definition needs an explicitly proven frame.
        input.InValidatedXml11TextEntity.ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => subset.ReadXmlCharacter(new StringBuilder())).Code.ShouldBe(ParserErrorCode.MalformedSubset);
    }

    [Test]
    public void Direct_references_and_entity_replacements_have_distinct_attribute_normalization()
    {
        foreach (bool bytes in new[] { false, true })
        foreach (int buffer in new[] { 1, 7 })
        {
            using var reader = Open(Document("<!ENTITY e '&#13;&#133;'>",
                "<r direct='&#13;&#133;' expanded='&e;'/>"), bytes, buffer);
            bool seen = false;
            while (reader.Read())
            {
                if (reader.NodeType != CoreXmlNodeType.Element) continue;
                seen = true;
                reader.GetAttribute("direct").ShouldBe("\r\u0085");
                reader.GetAttribute("expanded").ShouldBe(" \u0085");
            }
            seen.ShouldBeTrue();
        }
    }
    [TestCase("<!ENTITY e '&#0;'>")]
    [TestCase("<!ENTITY e '&#xZZ;'>")]
    public void Malformed_character_references_are_syntax_failures(string subset)
    {
        foreach (bool bytes in new[] { false, true })
        {
            using var reader = Open(Document(subset, "<r/>"), bytes);
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() =>
            {
                while (reader.Read()) reader.NodeType.ShouldNotBe(CoreXmlNodeType.DocumentType);
            }).Code.ShouldBe(ParserErrorCode.MalformedSubset);
            reader.Dtd.ShouldBeNull();
            reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        }
    }
    [TestCase(false,false,false)]
    [TestCase(false,true,false)]
    [TestCase(true,false,false)]
    [TestCase(true,true,true)]
    public void Disallowed_flags_do_not_read_borrowed_sources(bool xml11, bool elements, bool dtd)
    {
        using var stream = new UnreadStream();
        using var text = new UnreadText();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new Utf16ConformanceXmlReader(stream, xml11: xml11,
            xml11ElementDeclarations: elements, allowDtd: dtd, xml11TextEntities: true, historicalExperimentalSemantics: true));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new Utf16ConformanceXmlReader(text, xml11: xml11,
            xml11ElementDeclarations: elements, allowDtd: dtd, xml11TextEntities: true, historicalExperimentalSemantics: true));
        stream.Reads.ShouldBe(0);
        text.Reads.ShouldBe(0);
    }
    [TestCase("<!ENTITY % p 'text'>")]
    [TestCase("<!ENTITY e SYSTEM 'urn:never-opened'>")]
    [TestCase("<!ENTITY e PUBLIC 'id' 'urn:never-opened'>")]
    [TestCase("<!ENTITY e '<child/>'>")]
    [TestCase("<!ENTITY e '&#60;child/>'>")]
    [TestCase("<!ENTITY e '&#38;'>")]
    [TestCase("<!ENTITY e ']]>'>")]
    [TestCase("<!ENTITY e '&#93;&#93;&#62;'>")]
    [TestCase("<!ENTITY e '&other;'>")]
    [TestCase("<!ENTITY e '%p;'>")]
    [TestCase("<!NOTATION n SYSTEM 'urn:n'>")]
    public void Inadmissible_declarations_fail_before_dtd_publication(string subset)
    {
        foreach (bool bytes in new[] { false, true })
        foreach (int buffer in new[] { 1, 7 })
        {
            using var reader = Open(Document("<!ENTITY safe 'ok'>" + subset, "<r/>"), bytes, buffer);
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() =>
            {
                while (reader.Read()) reader.NodeType.ShouldNotBe(CoreXmlNodeType.DocumentType);
            }).Code.ShouldBe(ParserErrorCode.UnsupportedDtdProfile);
            reader.Dtd.ShouldBeNull();
            reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        }
    }

    [Test]
    public void Attribute_and_model_selection_is_independent_of_text_entity_selection()
    {
        foreach (bool bytes in new[] { false, true })
        {
            foreach (string subset in new[] { "<!ATTLIST r a CDATA #IMPLIED>", "<!ELEMENT r (r*)>" })
            {
                using var reader = Open(Document(subset + "<!ENTITY e 'ok'>", "<r>&e;</r>"), bytes);
                ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() =>
                {
                    while (reader.Read()) reader.NodeType.ShouldNotBe(CoreXmlNodeType.DocumentType);
                }).Code.ShouldBe(ParserErrorCode.UnsupportedDtdProfile);
                reader.Dtd.ShouldBeNull();
            }
            using var disabled = Open(Document("<!ENTITY e 'ok'>", "<r/>"), bytes, entities: false);
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => { while (disabled.Read()) { } }).Code.ShouldBe(ParserErrorCode.UnsupportedDtdProfile);
            disabled.Dtd.ShouldBeNull();
        }
    }
    [TestCase("abc","abc")]
    [TestCase("a&#1;b","a\u0001b")]
    [TestCase("a&#x1F600;","a\U0001F600")]
    public void Exact_document_and_expansion_quotas_and_borrowed_ownership(string replacement, string expected)
    {
        expected.Length.ShouldBe(3); // UTF-16 units, including a surrogate pair.
        string xml = Document("<!ENTITY e '" + replacement + "'>", "<r>&e;</r>");
        foreach (bool bytes in new[] { false, true })
        foreach (int buffer in new[] { 1, 7 })
        foreach (var limits in new[]
        {
            (Document: (long)xml.Length + 3, Entity: 3L, Error: (ParserErrorCode?)null),
            (Document: (long)xml.Length + 2, Entity: 3L, Error: (ParserErrorCode?)ParserErrorCode.DocumentLimit),
            (Document: (long)xml.Length + 3, Entity: 2L, Error: (ParserErrorCode?)ParserErrorCode.EntityLimit)
        })
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            using var text = new StringReader(xml);
            using (var reader = bytes
                ? new Utf16ConformanceXmlReader(stream, xml11: true, xml11ElementDeclarations: true, xml11TextEntities: true,
                    documentLimit: limits.Document, entityLimit: limits.Entity, bufferSize: buffer, historicalExperimentalSemantics: true)
                : new Utf16ConformanceXmlReader(text, xml11: true, xml11ElementDeclarations: true, xml11TextEntities: true,
                    documentLimit: limits.Document, entityLimit: limits.Entity, bufferSize: buffer, historicalExperimentalSemantics: true))
            {
                if (limits.Error is { } code)
                {
                    ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => { while (reader.Read()) { } }).Code.ShouldBe(code);
                    reader.ReadState.ShouldBe(CoreXmlReadState.Error);
                }
                else ReadContent(reader).ShouldBe(expected);
            }
            stream.CanRead.ShouldBeTrue();
            text.Peek().ShouldBeInRange(-1,char.MaxValue);
        }
    }
    [TestCase("unused")]
    [TestCase("e")]
    public void Unused_and_losing_declarations_do_not_consume_expansion_budget(string name)
    {
        // Only the included winning replacement consumes the expansion budget.
        string xml = Document("<!ENTITY e 'abc'><!ENTITY " + name + " 'abcd'>", "<r>&e;</r>");
        foreach (bool bytes in new[] { false, true })
        foreach (int buffer in new[] { 1, 7 })
        foreach (long limit in new[] { 3L, 4L })
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            using var text = new StringReader(xml);
            using var reader = bytes
                ? new Utf16ConformanceXmlReader(stream, xml11: true, xml11ElementDeclarations: true,
                    xml11TextEntities: true, entityLimit: limit, bufferSize: buffer, historicalExperimentalSemantics: true)
                : new Utf16ConformanceXmlReader(text, xml11: true, xml11ElementDeclarations: true,
                    xml11TextEntities: true, entityLimit: limit, bufferSize: buffer, historicalExperimentalSemantics: true);
            ReadContent(reader).ShouldBe("abc");
            reader.Dtd.ShouldNotBeNull();
            reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
        }
    }
    [TestCase("first")]
    [TestCase("unused")]
    [TestCase("e")]
    public void First_unused_and_losing_declarations_enforce_fixed_replacement_cap(string name)
    {
        foreach (int length in new[] { 1024, 1025 })
        foreach (bool bytes in new[] { false, true })
        foreach (int buffer in new[] { 1, 7 })
        {
            string subset = (string.Equals(name, "first", StringComparison.Ordinal) ? "" : "<!ENTITY e 'abc'>") +
                "<!ENTITY " + name + " '" + new string('x', length) + "'>";
            using var reader = Open(Document(subset, "<r/>"), bytes, buffer);
            if (length == 1024)
            {
                ReadContent(reader).ShouldBe("");
                reader.Dtd.ShouldNotBeNull();
                reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
            }
            else
            {
                ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() =>
                {
                    while (reader.Read()) reader.NodeType.ShouldNotBe(CoreXmlNodeType.DocumentType);
                }).Code.ShouldBe(ParserErrorCode.UnsupportedDtdProfile);
                reader.Dtd.ShouldBeNull();
                reader.ReadState.ShouldBe(CoreXmlReadState.Error);
            }
        }
    }

    private static string Document(string subset, string body)
        => Declaration + "<!DOCTYPE r [" + subset + "]>" + body;

    // Capture only document-element content, never prolog/trailing whitespace.
    private static string ReadContent(Utf16ConformanceXmlReader reader, string? attribute = null)
    {
        var value = new StringBuilder();
        bool inside = false, root = false;
        while (reader.Read())
        {
            if (reader.NodeType == CoreXmlNodeType.Element)
            {
                root = true;
                if (attribute is not null) reader.GetAttribute(string.Equals(reader.Name, "foo", StringComparison.Ordinal) ? "bar" : "a").ShouldBe(attribute);
                inside = !reader.IsEmptyElement;
            }
            else if (reader.NodeType == CoreXmlNodeType.EndElement) inside = false;
            else if (inside) value.Append(reader.Value);
        }
        root.ShouldBeTrue();
        return value.ToString();
    }

    private static Utf16ConformanceXmlReader Open(string xml, bool bytes, int buffer = 1, bool attributes = false,
        bool models = false, bool entities = true, byte[]? original = null)
        => bytes
            ? new Utf16ConformanceXmlReader(new MemoryStream(original ?? Encoding.UTF8.GetBytes(xml)), xml11: true,
                xml11ElementDeclarations: true, xml11TextEntities: entities, xml11SimpleAttributes: attributes,
                xml11ContentModels: models, bufferSize: buffer, historicalExperimentalSemantics: true)
            : new Utf16ConformanceXmlReader(new StringReader(xml), xml11: true,
                xml11ElementDeclarations: true, xml11TextEntities: entities, xml11SimpleAttributes: attributes,
                xml11ContentModels: models, bufferSize: buffer, historicalExperimentalSemantics: true);

    private sealed class UnreadStream : MemoryStream
    {
        internal int Reads;
        public override int Read(byte[] buffer, int offset, int count) { Reads++; throw new InvalidOperationException("Unexpected read"); }
        public override int Read(Span<byte> buffer) { Reads++; throw new InvalidOperationException("Unexpected read"); }
        public override int ReadByte() { Reads++; throw new InvalidOperationException("Unexpected read"); }
    }

    private sealed class UnreadText : StringReader
    {
        internal int Reads;
        internal UnreadText() : base("") { }
        public override int Read(char[] buffer, int index, int count) { Reads++; throw new InvalidOperationException("Unexpected read"); }
        public override int Read(Span<char> buffer) { Reads++; throw new InvalidOperationException("Unexpected read"); }
        public override int Read() { Reads++; throw new InvalidOperationException("Unexpected read"); }
        public override int Peek() { Reads++; throw new InvalidOperationException("Unexpected read"); }
    }
}

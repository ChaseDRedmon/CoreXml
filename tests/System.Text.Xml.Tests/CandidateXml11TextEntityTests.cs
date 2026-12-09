using System.Security.Cryptography;
using System.Text;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class CandidateXml11TextEntityTests
{
    private const string Declaration = "<?xml version='1.1'?>";

    [CorpusFact, Trait("Category", "Corpus")]
    public void Original_bytes_have_context_specific_values_not_validity_errors()
    {
        string root = CorpusRepository.CorpusRoot;
        Assert.True(Path.IsPathFullyQualified(root));
        foreach (var pin in new[]
        {
            (Id: "035", Length: 376, Hash: "bc35339f2c81ef9c9719a99bde53d2d8a21b833570936b7e57a6e62d0fe838d7", Attribute: true, Value: "abc def"),
            (Id: "037", Length: 442, Hash: "d887c03f6a728f7d44b5666809251353d9c69cf9782d333a93241d4c82d4308b", Attribute: true, Value: "abc\u0085def"),
            (Id: "051", Length: 333, Hash: "5c00deed8d4bad65ac02dbf30b71b94f14cd888fbb76b6e02b1f10f24e33aa15", Attribute: false, Value: "\r"),
            (Id: "053", Length: 405, Hash: "c71c1f42216ba60644721c728ec3ac67df3dbc98ea0975606bc427395227a323", Attribute: false, Value: "abc\u0085def")
        })
        {
            byte[] original = File.ReadAllBytes(Path.Combine(root, "eduni", "xml-1.1", pin.Id + ".xml"));
            Assert.Equal(pin.Length, original.Length);
            Assert.Equal(pin.Hash, Convert.ToHexString(SHA256.HashData(original)).ToLowerInvariant());
            string xml = Encoding.Latin1.GetString(original);
            foreach (bool bytes in new[] { false, true })
            foreach (int buffer in new[] { 1, 7 })
            {
                using var reader = Open(xml, bytes, buffer, attributes: pin.Attribute, models: !pin.Attribute, original: original);
                Assert.Equal(pin.Attribute ? "" : pin.Value, ReadContent(reader, pin.Attribute ? pin.Value : null));
                Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
                Assert.NotNull(reader.Dtd);
            }
        }
    }

    [Theory]
    [InlineData("plain text", "plain text", "plain text")]
    [InlineData("&#37;", "%", "%")]
    [InlineData("&#37;p;", "%p;", "%p;")]
    [InlineData("a\rb", "a\nb", "a b")]
    [InlineData("a\u0085b", "a\nb", "a b")]
    [InlineData("a\r\u0085b", "a\nb", "a b")]
    [InlineData("a&#13;b", "a\rb", "a b")]
    [InlineData("a&#133;b", "a\u0085b", "a\u0085b")]
    // Previously excluded by the bounded profile; now admitted with numeric-origin proof.
    [InlineData("&#1;", "\u0001", "\u0001")]
    [InlineData("&#x7F;&#x9F;", "\u007f\u009f", "\u007f\u009f")]
    [InlineData("a&#34;&#39;b", "a\"'b", "a\"'b")]
    public void Safe_replacement_preserves_origin_and_quotes(string replacement, string content, string attribute)
    {
        foreach (bool bytes in new[] { false, true })
        foreach (int buffer in new[] { 1, 7 })
        {
            string xml = Document("<!ENTITY e '" + replacement + "'>", "<r a=\"&e;\">&e;</r>");
            using var reader = Open(xml, bytes, buffer);
            Assert.Equal(content, ReadContent(reader, attribute));
            Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
        }
    }

    [Fact]
    public void Literal_restricted_controls_remain_malformed()
    {
        foreach (bool bytes in new[] { false, true })
        foreach (string xml in new[] { Document("<!ENTITY e '\u0001'>", "<r/>"),
            Document("<!ENTITY e '&#1;'>", "<r>\u0001</r>"),
            Document("<!ENTITY e '&#1;'>", "<r a='\u0001'/>"),
            Document("<!ENTITY e '&#1;'>", "<r>&e;\u0001</r>") })
        {
            using var reader = Open(xml, bytes);
            Assert.Equal(ParserErrorCode.MalformedSubset,
                Assert.Throws<ParserFailure>(() => { while (reader.Read()) { } }).Code);
        }
    }

    [Fact]
    public void Validated_frame_proof_is_identity_bound_and_ends_at_pop()
    {
        using var input = new ParserInput(new StringReader("<!ENTITY e '&#1;'>]"), xml11: true);
        var subset = new InternalSubsetReader(input, xml11ElementDeclarations: true, xml11TextEntities: true);
        var entity = subset.ReadModel(stopAtEndBracket: true).Entities[("e", false)];
        input.PushEntity(entity, subset);
        var value = new StringBuilder();
        subset.ReadXmlCharacter(value);
        Assert.Equal("\u0001", value.ToString());
        input.PopEntity();
        Assert.False(input.InValidatedXml11TextEntity);
        input.PushEntity(entity with { }, subset);
        Assert.False(input.InValidatedXml11TextEntity);
        Assert.Equal(ParserErrorCode.MalformedSubset,
            Assert.Throws<ParserFailure>(() => subset.ReadXmlCharacter(new StringBuilder())).Code);
    }

    [Fact]
    public void Unchecked_frames_do_not_inherit_numeric_origin()
    {
        using var input = new ParserInput(new StringReader("<!ENTITY e '&#1;'>]"), xml11: true);
        var subset = new InternalSubsetReader(input, xml11ElementDeclarations: true, xml11TextEntities: true);
        var entity = subset.ReadModel(stopAtEndBracket: true).Entities[("e", false)];
        input.PushEntity(entity); // Even an admitted definition needs an explicitly proven frame.
        Assert.False(input.InValidatedXml11TextEntity);
        Assert.Equal(ParserErrorCode.MalformedSubset,
            Assert.Throws<ParserFailure>(() => subset.ReadXmlCharacter(new StringBuilder())).Code);
    }

    [Fact]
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
                Assert.Equal("\r\u0085", reader.GetAttribute("direct"));
                Assert.Equal(" \u0085", reader.GetAttribute("expanded"));
            }
            Assert.True(seen);
        }
    }

    [Theory]
    [InlineData("<!ENTITY e '&#0;'>")]
    [InlineData("<!ENTITY e '&#xZZ;'>")]
    public void Malformed_character_references_are_syntax_failures(string subset)
    {
        foreach (bool bytes in new[] { false, true })
        {
            using var reader = Open(Document(subset, "<r/>"), bytes);
            Assert.Equal(ParserErrorCode.MalformedSubset, Assert.Throws<ParserFailure>(() =>
            {
                while (reader.Read()) Assert.NotEqual(CoreXmlNodeType.DocumentType, reader.NodeType);
            }).Code);
            Assert.Null(reader.Dtd);
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        }
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public void Disallowed_flags_do_not_read_borrowed_sources(bool xml11, bool elements, bool dtd)
    {
        using var stream = new UnreadStream();
        using var text = new UnreadText();
        Assert.Throws<ArgumentException>(() => new CandidateXmlReader(stream, xml11: xml11,
            xml11ElementDeclarations: elements, allowDtd: dtd, xml11TextEntities: true, historicalExperimentalSemantics: true));
        Assert.Throws<ArgumentException>(() => new CandidateXmlReader(text, xml11: xml11,
            xml11ElementDeclarations: elements, allowDtd: dtd, xml11TextEntities: true, historicalExperimentalSemantics: true));
        Assert.Equal(0, stream.Reads);
        Assert.Equal(0, text.Reads);
    }

    [Theory]
    [InlineData("<!ENTITY % p 'text'>")]
    [InlineData("<!ENTITY e SYSTEM 'urn:never-opened'>")]
    [InlineData("<!ENTITY e PUBLIC 'id' 'urn:never-opened'>")]
    [InlineData("<!ENTITY e '<child/>'>")]
    [InlineData("<!ENTITY e '&#60;child/>'>")]
    [InlineData("<!ENTITY e '&#38;'>")]
    [InlineData("<!ENTITY e ']]>'>")]
    [InlineData("<!ENTITY e '&#93;&#93;&#62;'>")]
    [InlineData("<!ENTITY e '&other;'>")]
    [InlineData("<!ENTITY e '%p;'>")]
    [InlineData("<!NOTATION n SYSTEM 'urn:n'>")]
    public void Inadmissible_declarations_fail_before_dtd_publication(string subset)
    {
        foreach (bool bytes in new[] { false, true })
        foreach (int buffer in new[] { 1, 7 })
        {
            using var reader = Open(Document("<!ENTITY safe 'ok'>" + subset, "<r/>"), bytes, buffer);
            Assert.Equal(ParserErrorCode.UnsupportedDtdProfile, Assert.Throws<ParserFailure>(() =>
            {
                while (reader.Read()) Assert.NotEqual(CoreXmlNodeType.DocumentType, reader.NodeType);
            }).Code);
            Assert.Null(reader.Dtd);
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        }
    }

    [Fact]
    public void Attribute_and_model_selection_is_independent_of_text_entity_selection()
    {
        foreach (bool bytes in new[] { false, true })
        {
            foreach (string subset in new[] { "<!ATTLIST r a CDATA #IMPLIED>", "<!ELEMENT r (r*)>" })
            {
                using var reader = Open(Document(subset + "<!ENTITY e 'ok'>", "<r>&e;</r>"), bytes);
                Assert.Equal(ParserErrorCode.UnsupportedDtdProfile, Assert.Throws<ParserFailure>(() =>
                {
                    while (reader.Read()) Assert.NotEqual(CoreXmlNodeType.DocumentType, reader.NodeType);
                }).Code);
                Assert.Null(reader.Dtd);
            }
            using var disabled = Open(Document("<!ENTITY e 'ok'>", "<r/>"), bytes, entities: false);
            Assert.Equal(ParserErrorCode.UnsupportedDtdProfile,
                Assert.Throws<ParserFailure>(() => { while (disabled.Read()) { } }).Code);
            Assert.Null(disabled.Dtd);
        }
    }

    [Theory]
    [InlineData("abc", "abc")]
    [InlineData("a&#1;b", "a\u0001b")]
    [InlineData("a&#x1F600;", "a\U0001F600")]
    public void Exact_document_and_expansion_quotas_and_borrowed_ownership(string replacement, string expected)
    {
        Assert.Equal(3, expected.Length); // UTF-16 units, including a surrogate pair.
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
                ? new CandidateXmlReader(stream, xml11: true, xml11ElementDeclarations: true, xml11TextEntities: true,
                    documentLimit: limits.Document, entityLimit: limits.Entity, bufferSize: buffer, historicalExperimentalSemantics: true)
                : new CandidateXmlReader(text, xml11: true, xml11ElementDeclarations: true, xml11TextEntities: true,
                    documentLimit: limits.Document, entityLimit: limits.Entity, bufferSize: buffer, historicalExperimentalSemantics: true))
            {
                if (limits.Error is { } code)
                {
                    Assert.Equal(code, Assert.Throws<ParserFailure>(() => { while (reader.Read()) { } }).Code);
                    Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
                }
                else Assert.Equal(expected, ReadContent(reader));
            }
            Assert.True(stream.CanRead);
            Assert.InRange(text.Peek(), -1, char.MaxValue);
        }
    }

    [Theory]
    [InlineData("unused")]
    [InlineData("e")]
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
                ? new CandidateXmlReader(stream, xml11: true, xml11ElementDeclarations: true,
                    xml11TextEntities: true, entityLimit: limit, bufferSize: buffer, historicalExperimentalSemantics: true)
                : new CandidateXmlReader(text, xml11: true, xml11ElementDeclarations: true,
                    xml11TextEntities: true, entityLimit: limit, bufferSize: buffer, historicalExperimentalSemantics: true);
            Assert.Equal("abc", ReadContent(reader));
            Assert.NotNull(reader.Dtd);
            Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
        }
    }

    [Theory]
    [InlineData("first")]
    [InlineData("unused")]
    [InlineData("e")]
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
                Assert.Equal("", ReadContent(reader));
                Assert.NotNull(reader.Dtd);
                Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
            }
            else
            {
                Assert.Equal(ParserErrorCode.UnsupportedDtdProfile, Assert.Throws<ParserFailure>(() =>
                {
                    while (reader.Read()) Assert.NotEqual(CoreXmlNodeType.DocumentType, reader.NodeType);
                }).Code);
                Assert.Null(reader.Dtd);
                Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
            }
        }
    }

    private static string Document(string subset, string body)
        => Declaration + "<!DOCTYPE r [" + subset + "]>" + body;

    // Capture only document-element content, never prolog/trailing whitespace.
    private static string ReadContent(CandidateXmlReader reader, string? attribute = null)
    {
        var value = new StringBuilder();
        bool inside = false, root = false;
        while (reader.Read())
        {
            if (reader.NodeType == CoreXmlNodeType.Element)
            {
                root = true;
                if (attribute is not null) Assert.Equal(attribute, reader.GetAttribute(string.Equals(reader.Name, "foo", StringComparison.Ordinal) ? "bar" : "a"));
                inside = !reader.IsEmptyElement;
            }
            else if (reader.NodeType == CoreXmlNodeType.EndElement) inside = false;
            else if (inside) value.Append(reader.Value);
        }
        Assert.True(root);
        return value.ToString();
    }

    private static CandidateXmlReader Open(string xml, bool bytes, int buffer = 1, bool attributes = false,
        bool models = false, bool entities = true, byte[]? original = null)
        => bytes
            ? new CandidateXmlReader(new MemoryStream(original ?? Encoding.UTF8.GetBytes(xml)), xml11: true,
                xml11ElementDeclarations: true, xml11TextEntities: entities, xml11SimpleAttributes: attributes,
                xml11ContentModels: models, bufferSize: buffer, historicalExperimentalSemantics: true)
            : new CandidateXmlReader(new StringReader(xml), xml11: true,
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

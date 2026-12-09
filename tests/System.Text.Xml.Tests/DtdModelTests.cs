using System.Text.Xml.Internal.Reader;
using System.Xml;
using Xunit;
using RecordingReader = SystemTextXml.Tests.CandidateReaderTests.RecordingReader;

namespace SystemTextXml.Tests;

public sealed class DtdModelTests
{
    [Theory]
    [InlineData("CDATA", "CData")]
    [InlineData("ID", "Id")]
    [InlineData("IDREF", "IdRef")]
    [InlineData("IDREFS", "IdRefs")]
    [InlineData("ENTITY", "Entity")]
    [InlineData("ENTITIES", "Entities")]
    [InlineData("NMTOKEN", "NmToken")]
    [InlineData("NMTOKENS", "NmTokens")]
    [InlineData("(x|7:a|x)", "Enumeration")]
    [InlineData("NOTATION (x|y)", "Notation")]
    public void All_attribute_types_and_default_kinds_are_recorded_without_validity_checks(string type, string expected)
    {
        string subset = "<!ATTLIST p:r><!ATTLIST p:r a " + type + " ' a  b ' p:b CDATA #FIXED 'fixed' c ID #REQUIRED d CDATA #IMPLIED>";
        var model = Parse(subset);
        Assert.Equal(4, model.Attributes.Count);
        var a = model.Attributes[("p:r", "a")];
        Assert.Equal(Enum.Parse<DtdAttributeType>(expected), a.Type);
        Assert.Equal(string.Equals(type, "CDATA", StringComparison.Ordinal) ? " a  b " : "a b", a.DefaultValue);
        Assert.Equal(DtdDefaultKind.Default, a.DefaultKind);
        Assert.Equal(DtdDefaultKind.Fixed, model.Attributes[("p:r", "p:b")].DefaultKind);
        Assert.Equal("fixed", model.Attributes[("p:r", "p:b")].DefaultValue);
        Assert.Equal(DtdDefaultKind.Required, model.Attributes[("p:r", "c")].DefaultKind);
        Assert.Null(model.Attributes[("p:r", "c")].DefaultValue);
        Assert.Equal(DtdDefaultKind.Implied, model.Attributes[("p:r", "d")].DefaultKind);
        Assert.Null(model.Attributes[("p:r", "d")].DefaultValue);
        // ID defaults, enum membership, duplicate enum tokens and notation declaration are validity concerns.
        if (string.Equals(expected, "Enumeration", StringComparison.Ordinal)) Assert.Equal(new[] { "x", "7:a", "x" }, a.AllowedValues);
        if (string.Equals(expected, "Notation", StringComparison.Ordinal)) Assert.Equal(new[] { "x", "y" }, a.AllowedValues);
    }

    [Theory]
    [InlineData("", "", "")]
    [InlineData("  ", "  ", "")]
    [InlineData(" \r\nxyz", "  xyz", "xyz")]
    [InlineData("\t\r\n\rx", "   x", "x")]
    [InlineData("&#xD;&#xA;xyz", "\r\nxyz", "\r\nxyz")]
    [InlineData("&da;xyz", "  xyz", "xyz")]
    [InlineData("&d;&a;xyz", "  xyz", "xyz")]
    [InlineData("a&#32;  b", "a   b", "a b")]
    [InlineData(" a&#9;  b ", " a\t  b ", "a\t b")]
    [InlineData("\u00A0  x\u0085 \u2003", "\u00A0  x\u0085 \u2003", "\u00A0 x\u0085 \u2003")]
    [InlineData("&lt;&amp;&quot;&apos;&gt;", "<&\"'>", "<&\"'>")]
    [InlineData("%unknown;", "%unknown;", "%unknown;")]
    [InlineData("&#60;", "<", "<")]
    [InlineData("😀", "😀", "😀")]
    public void Attribute_normalization_distinguishes_literal_entity_and_character_reference_whitespace(string literal, string cdata, string tokens)
    {
        const string entities = "<!ENTITY d '&#xD;'><!ENTITY a '&#xA;'><!ENTITY da '&#xD;&#xA;'>";
        foreach (int buffer in new[] { 1, 2, 3, 7, 64 })
        {
            var model = Parse(entities + "<!ATTLIST r c CDATA \"" + literal + "\" t NMTOKENS \"" + literal + "\">", buffer);
            Assert.Equal(cdata, model.Attributes[("r", "c")].DefaultValue);
            Assert.Equal(tokens, model.Attributes[("r", "t")].DefaultValue);
        }
    }

    [Fact]
    public void Chunked_tokenized_normalization_is_space_only_and_preserves_chunk_boundaries()
    {
        string literal = string.Concat(Enumerable.Repeat(" a  b ", 5000)) + "&#9; tail ";
        string expected = string.Join(" ", Enumerable.Repeat("a b", 5000)) + " \t tail";
        Assert.Equal(expected, Parse("<!ATTLIST r a NMTOKENS '" + literal + "'>", 64).Attributes[("r", "a")].DefaultValue);
    }

    [Fact]
    public void Models_are_read_only_and_first_attribute_declaration_wins()
    {
        var model = Parse("<!ATTLIST r a (x|y) 'x' a CDATA 'ignored'><!ATTLIST r a ID #REQUIRED b NOTATION (n|m) #IMPLIED>");
        Assert.Equal(DtdAttributeType.Enumeration, model.Attributes[("r", "a")].Type);
        Assert.Equal("x", model.Attributes[("r", "a")].DefaultValue);
        foreach (var attribute in model.Attributes.Values)
        {
            var values = Assert.IsAssignableFrom<IList<string>>(attribute.AllowedValues);
            Assert.Throws<NotSupportedException>(() => values[0] = "mutated");
            Assert.Throws<NotSupportedException>(() => values.Add("mutated"));
        }
        var attributes = Assert.IsAssignableFrom<IDictionary<(string, string), DtdAttributeDefinition>>(model.Attributes);
        Assert.Throws<NotSupportedException>(() => attributes.Clear());
        var entities = Assert.IsAssignableFrom<IDictionary<(string, bool), EntityDefinition>>(model.Entities);
        Assert.Throws<NotSupportedException>(() => entities.Clear());
        Assert.Equal(new[] { "x", "y" }, model.Attributes[("r", "a")].AllowedValues);
        Assert.Equal(new[] { "n", "m" }, model.Attributes[("r", "b")].AllowedValues);
    }

    [Fact]
    public void Internal_PE_origins_are_external_markup_metadata_not_external_resource_permission()
    {
        const string subset = "<!ENTITY root 'r'><!ATTLIST r a CDATA 'root'>"
            + "<!ENTITY % defs \"<!ENTITY nested 'n'><!ATTLIST r a CDATA 'ignored' b NMTOKENS ' x  y '>\">%defs;"
            + "<!ATTLIST r c CDATA '&nested;'>";
        var model = Parse(subset);
        Assert.False(model.Entities[("root", false)].Origin!.Value.IsExternalMarkupDeclaration);
        Assert.False(model.Entities[("defs", true)].Origin!.Value.IsFromParameterEntity);
        var nested = model.Entities[("nested", false)].Origin!.Value;
        var b = model.Attributes[("r", "b")];
        Assert.True(nested.IsFromParameterEntity);
        Assert.True(nested.IsExternalMarkupDeclaration);
        Assert.True(b.Origin.IsExternalMarkupDeclaration);
        Assert.Equal(nested.Location.EntityId, b.Origin.Location.EntityId);
        Assert.True(nested.Location.EntityId > 0);
        Assert.Equal("subset", nested.Location.BaseUri);
        Assert.False(model.Attributes[("r", "a")].Origin.IsExternalMarkupDeclaration);
        Assert.False(model.Attributes[("r", "c")].Origin.IsExternalMarkupDeclaration);
        Assert.Equal("root", model.Attributes[("r", "a")].DefaultValue);
        Assert.Equal("x y", b.DefaultValue);
        Assert.Equal("n", model.Attributes[("r", "c")].DefaultValue);
    }

    [Fact]
    public void Nested_and_reused_PE_origins_keep_first_invocation_and_restore_root()
    {
        const string subset = "<!ENTITY % leaf \"<!--marker--><!ATTLIST r a CDATA 'x'>\">"
            + "<!ENTITY % mid '&#37;leaf;'>%mid;%leaf;<!ENTITY root 'z'>";
        using var source = new StringReader(subset);
        using var input = new ParserInput(source, bufferSize: 1);
        var locations = new List<SourceLocation>();
        var model = new InternalSubsetReader(input, (_, location) => locations.Add(location)).ReadModel();
        Assert.Equal(2, locations.Count);
        Assert.NotEqual(locations[0].EntityId, locations[1].EntityId);
        Assert.Equal(locations[0].EntityId, model.Attributes[("r", "a")].Origin.Location.EntityId);
        Assert.True(model.Attributes[("r", "a")].Origin.IsExternalMarkupDeclaration);
        Assert.Equal(0, model.Entities[("root", false)].Origin!.Value.Location.EntityId);
        Assert.False(model.Entities[("root", false)].Origin!.Value.IsExternalMarkupDeclaration);
    }

    [Theory]
    [InlineData("GARBAGE(x|y) 'x'")]
    [InlineData("CDATAx(x) 'x'")]
    [InlineData("cdata 'x'")]
    [InlineData("NOTATION(x) 'x'")]
    [InlineData("NOTATION () 'x'")]
    [InlineData("() 'x'")]
    [InlineData("(x|) 'x'")]
    [InlineData("(x y) 'x'")]
    [InlineData("NOTATION (a:b) 'x'")]
    [InlineData("CDATA #fixed 'x'")]
    [InlineData("CDATA #FIXED'x'")]
    [InlineData("CDATA #REQUIREDx")]
    [InlineData("CDATA unquoted")]
    [InlineData("CDATA 'x'b CDATA 'y'")]
    [InlineData("CDATA '<'")]
    [InlineData("CDATA '&unknown;'")]
    [InlineData("CDATA '&#0;'")]
    [InlineData("CDATA '&#x110000;'")]
    public void Malformed_attribute_definitions_fail_closed(string definition) => Reject("<!ATTLIST r a " + definition + ">",
string.Equals(definition, "NOTATION (a:b) 'x'", StringComparison.Ordinal) ? "ColonInNotationAttributeMember" : "MalformedSubset");

    [Theory]
    [InlineData("<!ATTLIST :r a CDATA 'x'>")]
    [InlineData("<!ATTLIST r: a CDATA 'x'>")]
    [InlineData("<!ATTLIST a:b:c a CDATA 'x'>")]
    [InlineData("<!ATTLIST r a:b:c CDATA 'x'>")]
    [InlineData("<!ATTLIST r %type;>")]
    [InlineData("<!ATTLIST r a CDATA 'ok'><!ATTLIST r a GARBAGE(x) 'ignored'>")]
    [InlineData("<!ENTITY e '&#60;'><!ATTLIST r a CDATA '&e;'>")]
    [InlineData("<!ENTITY e '&later;'><!ATTLIST r a CDATA '&e;'><!ENTITY later 'x'>")]
    [InlineData("<!ENTITY % e 'x'><!ATTLIST r a CDATA '&e;'>")]
    public void Invalid_names_duplicates_and_undeclared_or_unsafe_entities_are_not_approximated(string subset) => Reject(subset, "MalformedSubset");

    [Theory]
    [InlineData("<!ATTLIST r a (é|x) #IMPLIED>")]
    [InlineData("<!ATTLIST r a (xé|x) #IMPLIED>")]
    [InlineData("<!ATTLIST r é CDATA #IMPLIED>")]
    public void Fifth_edition_names_in_attributes_and_enumerations_are_supported(string subset)
    {
        using var source = new RecordingReader(subset);
        using var input = new ParserInput(source, bufferSize: 1);
        Assert.Single(new InternalSubsetReader(input).ReadModel().Attributes);
        Assert.Equal(ParserInputState.EndOfInput, input.State);
        Assert.False(source.IsDisposed);
    }

    [Theory]
    [InlineData("<!ATTL", "IST r>")]
    [InlineData("<!ATTLIST r a CDA", "TA 'x'>")]
    [InlineData("<!ATTLIST r a NOTA", "TION (n) #IMPLIED>")]
    [InlineData("<!ATTLIST r a CDATA #REQ", "UIRED>")]
    [InlineData("<!ATTLIST r a CDATA #FIX", "ED 'x'>")]
    [InlineData("<!ATTLIST r a (", "x) 'x'>")]
    [InlineData("<!ATTLIST r a CDATA 'x", "'>")]
    [InlineData("<!ATTLIST r a CDATA '&am", "p;'>")]
    [InlineData("<!ATTLIST r a CDATA '&#x4", "1;'>")]
    public void Truncated_PE_attribute_tokens_cannot_read_parent_completion(string fragment, string parent)
    {
        using var source = new RecordingReader(parent);
        using var input = new ParserInput(source);
        input.PushEntity(new("fragment", true, fragment));
        Assert.Equal(ParserErrorCode.TruncatedToken, Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadModel()).Code);
        Assert.Equal(0, source.Supplied);
        AssertTerminal(input, source);
    }

    [Theory]
    [InlineData("&#38;am")]
    [InlineData("&#38;#x4")]
    public void Partial_references_in_general_replacements_cannot_join_parent_text(string literal)
    {
        string subset = "<!ENTITY e '" + literal + "'><!ATTLIST r a CDATA '&e;p;'>";
        using var source = new RecordingReader(subset);
        using var input = new ParserInput(source, bufferSize: 1);
        Assert.Equal(ParserErrorCode.TruncatedToken, Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadModel()).Code);
        Assert.Equal(subset.LastIndexOf("&e;", StringComparison.Ordinal) + 3, source.Supplied);
        AssertTerminal(input, source);
    }

    [Theory]
    [InlineData(0, 0, 2, "")]
    [InlineData(-1, 0, 2, "DocumentLimit")]
    [InlineData(0, -1, 2, "EntityLimit")]
    [InlineData(0, 0, 1, "EntityNestingLimit")]
    public void Default_general_expansion_reuses_atomic_document_entity_and_depth_limits(int documentDelta, int entityDelta, int depth, string error)
    {
        const string subset = "<!ENTITY a 'xy'><!ENTITY b '&a;&a;'><!ATTLIST r v CDATA '&b;&a;'>";
        using var source = new RecordingReader(subset);
        using var input = new ParserInput(source, documentLimit: subset.Length + 12 + documentDelta, entityLimit: 12 + entityDelta, entityDepthLimit: depth, bufferSize: 1);
        if (error.Length == 0)
        {
            Assert.Equal("xyxyxy", new InternalSubsetReader(input).ReadModel().Attributes[("r", "v")].DefaultValue);
            Assert.Equal(subset.Length + 12, input.Budget.DocumentCharacters);
            Assert.Equal(12, input.Budget.EntityCharacters);
        }
        else
        {
            Assert.Equal(Enum.Parse<ParserErrorCode>(error), Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadModel()).Code);
            Assert.Equal(string.Equals(error, "EntityLimit", StringComparison.Ordinal) ? 10 : string.Equals(error, "EntityNestingLimit", StringComparison.Ordinal) ? 6 : 12, input.Budget.EntityCharacters);
            AssertTerminal(input, source);
        }
    }

    [Fact]
    public void Document_limit_rejects_an_entire_default_replacement_before_charging_it()
    {
        const string subset = "<!ENTITY a 'xy'><!ENTITY b '&a;&a;'><!ATTLIST r v CDATA '&b;'>";
        int prefix = subset.IndexOf("&b;", StringComparison.Ordinal) + 3;
        using var source = new RecordingReader(subset);
        using var input = new ParserInput(source, documentLimit: prefix + 5, bufferSize: 1);
        Assert.Equal(ParserErrorCode.DocumentLimit, Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadModel()).Code);
        Assert.Equal(prefix, source.Supplied);
        Assert.Equal(prefix, input.Budget.DocumentCharacters);
        Assert.Equal(0, input.Budget.EntityCharacters);
        AssertTerminal(input, source);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Actual_default_entity_cycles_are_terminal(bool indirect)
    {
        string subset = "<!ENTITY a '&" + (indirect ? "b" : "a") + ";'><!ENTITY b '&a;'><!ATTLIST r a CDATA '&a;'>";
        Reject(subset, "RecursiveEntity");
    }

    [Theory]
    [InlineData("<!ENTITY lt '&#38;#60;'>")]
    [InlineData("<!ENTITY lt '&#38;#x3c;'>")]
    [InlineData("<!ENTITY amp '&#38;#38;'>")]
    [InlineData("<!ENTITY gt '&#62;'>")]
    [InlineData("<!ENTITY gt '&#38;#x3E;'>")]
    [InlineData("<!ENTITY apos '&#39;'>")]
    [InlineData("<!ENTITY quot '&#34;'>")]
    public void Legal_predefined_declarations_preserve_builtin_attribute_escapes(string declaration)
    {
        var model = Parse(declaration + "<!ATTLIST r a CDATA '&lt;&amp;&gt;&apos;&quot;'>");
        Assert.Equal("<&>'\"", model.Attributes[("r", "a")].DefaultValue);
    }

    [Theory]
    [InlineData("<!ENTITY lt '&#60;'>")]
    [InlineData("<!ENTITY amp '&#38;'>")]
    [InlineData("<!ENTITY amp '&#38;#38;'><!ENTITY amp 'ignored'>")]
    [InlineData("<!ENTITY lt '&#38;#60;'><!ENTITY lt '&#60;'>")]
    [InlineData("<!ENTITY gt 'bad'>")]
    [InlineData("<!ENTITY apos '&#38;#x;'>")]
    [InlineData("<!ENTITY quot '&#38;#X22;'>")]
    public void Invalid_predefined_declarations_are_not_silently_bypassed(string subset) => Reject(subset, "MalformedSubset");

    [Theory]
    [InlineData("<!ENTITY e '&lt;'><!ATTLIST r a CDATA '&e;'>", "<")]
    [InlineData("<!ENTITY e '&#38;#60;'><!ATTLIST r a CDATA '&e;'>", "<")]
    [InlineData("<!ENTITY e '&#34;'><!ATTLIST r a CDATA \"&e;tail\">", "\"tail")]
    [InlineData("<!ENTITY empty ''><!ENTITY e '&empty;ok'><!ATTLIST r a CDATA '&e;&e;'>", "okok")]
    public void Supported_defaults_match_native_default_attribute_values(string subset, string expected)
    {
        Assert.Equal(expected, Parse(subset).Attributes[("r", "a")].DefaultValue);
        using var native = XmlReader.Create(new StringReader("<!DOCTYPE r [" + subset + "]><r/>"), new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, XmlResolver = null });
        native.MoveToContent();
        Assert.Equal(expected, native.GetAttribute("a"));
        Assert.True(native.MoveToAttribute("a"));
        Assert.True(native.IsDefault);
    }

    [Fact]
    public void Invalid_attribute_characters_and_split_surrogates_fail_without_parent_reads()
    {
        foreach (char ch in new[] { '\0', '\u0001', '\uFFFE', '\uFFFF', '\uDC00', '\uD800' })
            Reject("<!ATTLIST r a CDATA '" + ch + "'>", "MalformedSubset");
        using var source = new RecordingReader("\uDC00'>");
        using var input = new ParserInput(source);
        input.PushEntity(new("fragment", true, "<!ATTLIST r a CDATA '\uD800"));
        Assert.Equal(ParserErrorCode.TruncatedToken, Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadModel()).Code);
        Assert.Equal(0, source.Supplied);
        AssertTerminal(input, source);
    }

    private static DtdModel Parse(string subset, int buffer = 1)
    {
        using var source = new StringReader(subset);
        using var input = new ParserInput(source, bufferSize: buffer, baseUri: "subset");
        return new InternalSubsetReader(input).ReadModel();
    }

    private static void Reject(string subset, string code)
    {
        using var source = new RecordingReader(subset);
        using var input = new ParserInput(source, bufferSize: 1);
        Assert.Equal(Enum.Parse<ParserErrorCode>(code), Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadModel()).Code);
        AssertTerminal(input, source);
    }

    private static void AssertTerminal(ParserInput input, RecordingReader source)
    {
        int calls = source.Requests.Count;
        Assert.Equal(ParserInputState.Error, input.State);
        Assert.Equal(0, input.EntityDepth);
        Assert.Equal(0, input.BufferedCharacters);
        Assert.Equal(-1, input.Read());
        Assert.Equal(calls, source.Requests.Count);
        Assert.False(source.IsDisposed);
    }
}

using CoreXml.Internal.Reader;
using System.Xml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class DtdModelTests
{
    [TestCase("CDATA","CData")]
    [TestCase("ID","Id")]
    [TestCase("IDREF","IdRef")]
    [TestCase("IDREFS","IdRefs")]
    [TestCase("ENTITY","Entity")]
    [TestCase("ENTITIES","Entities")]
    [TestCase("NMTOKEN","NmToken")]
    [TestCase("NMTOKENS","NmTokens")]
    [TestCase("(x|7:a|x)","Enumeration")]
    [TestCase("NOTATION (x|y)","Notation")]
    public void All_attribute_types_and_default_kinds_are_recorded_without_validity_checks(string type, string expected)
    {
        string subset = "<!ATTLIST p:r><!ATTLIST p:r a " + type + " ' a  b ' p:b CDATA #FIXED 'fixed' c ID #REQUIRED d CDATA #IMPLIED>";
        var model = Parse(subset);
        model.Attributes.Count.ShouldBe(4);
        var a = model.Attributes[("p:r", "a")];
        a.Type.ShouldBe(Enum.Parse<DtdAttributeType>(expected));
        a.DefaultValue.ShouldBe(string.Equals(type, "CDATA", StringComparison.Ordinal) ? " a  b " : "a b");
        a.DefaultKind.ShouldBe(DtdDefaultKind.Default);
        model.Attributes[("p:r", "p:b")].DefaultKind.ShouldBe(DtdDefaultKind.Fixed);
        model.Attributes[("p:r", "p:b")].DefaultValue.ShouldBe("fixed");
        model.Attributes[("p:r", "c")].DefaultKind.ShouldBe(DtdDefaultKind.Required);
        model.Attributes[("p:r", "c")].DefaultValue.ShouldBeNull();
        model.Attributes[("p:r", "d")].DefaultKind.ShouldBe(DtdDefaultKind.Implied);
        model.Attributes[("p:r", "d")].DefaultValue.ShouldBeNull();
        // ID defaults, enum membership, duplicate enum tokens and notation declaration are validity concerns.
        if (string.Equals(expected, "Enumeration", StringComparison.Ordinal)) a.AllowedValues.ShouldBe(new[] { "x", "7:a", "x" });
        if (string.Equals(expected, "Notation", StringComparison.Ordinal)) a.AllowedValues.ShouldBe(new[] { "x", "y" });
    }
    [TestCase("","","")]
    [TestCase("  ","  ","")]
    [TestCase(" \r\nxyz","  xyz","xyz")]
    [TestCase("\t\r\n\rx","   x","x")]
    [TestCase("&#xD;&#xA;xyz","\r\nxyz","\r\nxyz")]
    [TestCase("&da;xyz","  xyz","xyz")]
    [TestCase("&d;&a;xyz","  xyz","xyz")]
    [TestCase("a&#32;  b","a   b","a b")]
    [TestCase(" a&#9;  b "," a\t  b ","a\t b")]
    [TestCase("\u00A0  x\u0085 \u2003","\u00A0  x\u0085 \u2003","\u00A0 x\u0085 \u2003")]
    [TestCase("&lt;&amp;&quot;&apos;&gt;","<&\"'>","<&\"'>")]
    [TestCase("%unknown;","%unknown;","%unknown;")]
    [TestCase("&#60;","<","<")]
    [TestCase("😀","😀","😀")]
    public void Attribute_normalization_distinguishes_literal_entity_and_character_reference_whitespace(string literal, string cdata, string tokens)
    {
        const string entities = "<!ENTITY d '&#xD;'><!ENTITY a '&#xA;'><!ENTITY da '&#xD;&#xA;'>";
        foreach (int buffer in new[] { 1, 2, 3, 7, 64 })
        {
            var model = Parse(entities + "<!ATTLIST r c CDATA \"" + literal + "\" t NMTOKENS \"" + literal + "\">", buffer);
            model.Attributes[("r", "c")].DefaultValue.ShouldBe(cdata);
            model.Attributes[("r", "t")].DefaultValue.ShouldBe(tokens);
        }
    }

    [Test]
    public void Chunked_tokenized_normalization_is_space_only_and_preserves_chunk_boundaries()
    {
        string literal = string.Concat(Enumerable.Repeat(" a  b ", 5000)) + "&#9; tail ";
        string expected = string.Join(" ", Enumerable.Repeat("a b", 5000)) + " \t tail";
        Parse("<!ATTLIST r a NMTOKENS '" + literal + "'>", 64).Attributes[("r", "a")].DefaultValue.ShouldBe(expected);
    }

    [Test]
    public void Models_are_read_only_and_first_attribute_declaration_wins()
    {
        var model = Parse("<!ATTLIST r a (x|y) 'x' a CDATA 'ignored'><!ATTLIST r a ID #REQUIRED b NOTATION (n|m) #IMPLIED>");
        model.Attributes[("r", "a")].Type.ShouldBe(DtdAttributeType.Enumeration);
        model.Attributes[("r", "a")].DefaultValue.ShouldBe("x");
        foreach (var attribute in model.Attributes.Values)
        {
            var values = attribute.AllowedValues.ShouldBeAssignableTo<IList<string>>();
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => values[0] = "mutated");
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => values.Add("mutated"));
        }
        var attributes = model.Attributes.ShouldBeAssignableTo<IDictionary<(string, string), DtdAttributeDefinition>>();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => attributes.Clear());
        var entities = model.Entities.ShouldBeAssignableTo<IDictionary<(string, bool), EntityDefinition>>();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => entities.Clear());
        model.Attributes[("r", "a")].AllowedValues.ShouldBe(new[] { "x", "y" });
        model.Attributes[("r", "b")].AllowedValues.ShouldBe(new[] { "n", "m" });
    }

    [Test]
    public void Internal_PE_origins_are_external_markup_metadata_not_external_resource_permission()
    {
        const string subset = "<!ENTITY root 'r'><!ATTLIST r a CDATA 'root'>"
            + "<!ENTITY % defs \"<!ENTITY nested 'n'><!ATTLIST r a CDATA 'ignored' b NMTOKENS ' x  y '>\">%defs;"
            + "<!ATTLIST r c CDATA '&nested;'>";
        var model = Parse(subset);
        model.Entities[("root", false)].Origin!.Value.IsExternalMarkupDeclaration.ShouldBeFalse();
        model.Entities[("defs", true)].Origin!.Value.IsFromParameterEntity.ShouldBeFalse();
        var nested = model.Entities[("nested", false)].Origin!.Value;
        var b = model.Attributes[("r", "b")];
        nested.IsFromParameterEntity.ShouldBeTrue();
        nested.IsExternalMarkupDeclaration.ShouldBeTrue();
        b.Origin.IsExternalMarkupDeclaration.ShouldBeTrue();
        b.Origin.Location.EntityId.ShouldBe(nested.Location.EntityId);
        (nested.Location.EntityId > 0).ShouldBeTrue();
        nested.Location.BaseUri.ShouldBe("subset");
        model.Attributes[("r", "a")].Origin.IsExternalMarkupDeclaration.ShouldBeFalse();
        model.Attributes[("r", "c")].Origin.IsExternalMarkupDeclaration.ShouldBeFalse();
        model.Attributes[("r", "a")].DefaultValue.ShouldBe("root");
        b.DefaultValue.ShouldBe("x y");
        model.Attributes[("r", "c")].DefaultValue.ShouldBe("n");
    }

    [Test]
    public void Nested_and_reused_PE_origins_keep_first_invocation_and_restore_root()
    {
        const string subset = "<!ENTITY % leaf \"<!--marker--><!ATTLIST r a CDATA 'x'>\">"
            + "<!ENTITY % mid '&#37;leaf;'>%mid;%leaf;<!ENTITY root 'z'>";
        using var source = new StringReader(subset);
        using var input = new Utf16ParserInput(source, bufferSize: 1);
        var locations = new List<SourceLocation>();
        var model = new InternalSubsetReader(input, (_, location) => locations.Add(location)).ReadModel();
        locations.Count.ShouldBe(2);
        locations[1].EntityId.ShouldNotBe(locations[0].EntityId);
        model.Attributes[("r", "a")].Origin.Location.EntityId.ShouldBe(locations[0].EntityId);
        model.Attributes[("r", "a")].Origin.IsExternalMarkupDeclaration.ShouldBeTrue();
        model.Entities[("root", false)].Origin!.Value.Location.EntityId.ShouldBe(0);
        model.Entities[("root", false)].Origin!.Value.IsExternalMarkupDeclaration.ShouldBeFalse();
    }
    [TestCase("GARBAGE(x|y) 'x'")]
    [TestCase("CDATAx(x) 'x'")]
    [TestCase("cdata 'x'")]
    [TestCase("NOTATION(x) 'x'")]
    [TestCase("NOTATION () 'x'")]
    [TestCase("() 'x'")]
    [TestCase("(x|) 'x'")]
    [TestCase("(x y) 'x'")]
    [TestCase("NOTATION (a:b) 'x'")]
    [TestCase("CDATA #fixed 'x'")]
    [TestCase("CDATA #FIXED'x'")]
    [TestCase("CDATA #REQUIREDx")]
    [TestCase("CDATA unquoted")]
    [TestCase("CDATA 'x'b CDATA 'y'")]
    [TestCase("CDATA '<'")]
    [TestCase("CDATA '&unknown;'")]
    [TestCase("CDATA '&#0;'")]
    [TestCase("CDATA '&#x110000;'")]
    public void Malformed_attribute_definitions_fail_closed(string definition) => Reject("<!ATTLIST r a " + definition + ">",
string.Equals(definition, "NOTATION (a:b) 'x'", StringComparison.Ordinal) ? "ColonInNotationAttributeMember" : "MalformedSubset");
    [TestCase("<!ATTLIST :r a CDATA 'x'>")]
    [TestCase("<!ATTLIST r: a CDATA 'x'>")]
    [TestCase("<!ATTLIST a:b:c a CDATA 'x'>")]
    [TestCase("<!ATTLIST r a:b:c CDATA 'x'>")]
    [TestCase("<!ATTLIST r %type;>")]
    [TestCase("<!ATTLIST r a CDATA 'ok'><!ATTLIST r a GARBAGE(x) 'ignored'>")]
    [TestCase("<!ENTITY e '&#60;'><!ATTLIST r a CDATA '&e;'>")]
    [TestCase("<!ENTITY e '&later;'><!ATTLIST r a CDATA '&e;'><!ENTITY later 'x'>")]
    [TestCase("<!ENTITY % e 'x'><!ATTLIST r a CDATA '&e;'>")]
    public void Invalid_names_duplicates_and_undeclared_or_unsafe_entities_are_not_approximated(string subset) => Reject(subset, "MalformedSubset");
    [TestCase("<!ATTLIST r a (é|x) #IMPLIED>")]
    [TestCase("<!ATTLIST r a (xé|x) #IMPLIED>")]
    [TestCase("<!ATTLIST r é CDATA #IMPLIED>")]
    public void Fifth_edition_names_in_attributes_and_enumerations_are_supported(string subset)
    {
        using var source = new RecordingReader(subset);
        using var input = new Utf16ParserInput(source, bufferSize: 1);
        (new InternalSubsetReader(input).ReadModel().Attributes).ShouldHaveSingleItem();
        input.State.ShouldBe(ParserInputState.EndOfInput);
        source.IsDisposed.ShouldBeFalse();
    }
    [TestCase("<!ATTL","IST r>")]
    [TestCase("<!ATTLIST r a CDA","TA 'x'>")]
    [TestCase("<!ATTLIST r a NOTA","TION (n) #IMPLIED>")]
    [TestCase("<!ATTLIST r a CDATA #REQ","UIRED>")]
    [TestCase("<!ATTLIST r a CDATA #FIX","ED 'x'>")]
    [TestCase("<!ATTLIST r a (","x) 'x'>")]
    [TestCase("<!ATTLIST r a CDATA 'x","'>")]
    [TestCase("<!ATTLIST r a CDATA '&am","p;'>")]
    [TestCase("<!ATTLIST r a CDATA '&#x4","1;'>")]
    public void Truncated_PE_attribute_tokens_cannot_read_parent_completion(string fragment, string parent)
    {
        using var source = new RecordingReader(parent);
        using var input = new Utf16ParserInput(source);
        input.PushEntity(new("fragment", true, fragment));
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(input).ReadModel()).Code.ShouldBe(ParserErrorCode.TruncatedToken);
        source.Supplied.ShouldBe(0);
        AssertTerminal(input, source);
    }
    [TestCase("&#38;am")]
    [TestCase("&#38;#x4")]
    public void Partial_references_in_general_replacements_cannot_join_parent_text(string literal)
    {
        string subset = "<!ENTITY e '" + literal + "'><!ATTLIST r a CDATA '&e;p;'>";
        using var source = new RecordingReader(subset);
        using var input = new Utf16ParserInput(source, bufferSize: 1);
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(input).ReadModel()).Code.ShouldBe(ParserErrorCode.TruncatedToken);
        source.Supplied.ShouldBe(subset.LastIndexOf("&e;", StringComparison.Ordinal) + 3);
        AssertTerminal(input, source);
    }
    [TestCase(0,0,2,"")]
    [TestCase(-1,0,2,"DocumentLimit")]
    [TestCase(0,-1,2,"EntityLimit")]
    [TestCase(0,0,1,"EntityNestingLimit")]
    public void Default_general_expansion_reuses_atomic_document_entity_and_depth_limits(int documentDelta, int entityDelta, int depth, string error)
    {
        const string subset = "<!ENTITY a 'xy'><!ENTITY b '&a;&a;'><!ATTLIST r v CDATA '&b;&a;'>";
        using var source = new RecordingReader(subset);
        using var input = new Utf16ParserInput(source, documentLimit: subset.Length + 12 + documentDelta, entityLimit: 12 + entityDelta, entityDepthLimit: depth, bufferSize: 1);
        if (error.Length == 0)
        {
            new InternalSubsetReader(input).ReadModel().Attributes[("r", "v")].DefaultValue.ShouldBe("xyxyxy");
            input.Budget.DocumentCharacters.ShouldBe(subset.Length + 12);
            input.Budget.EntityCharacters.ShouldBe(12);
        }
        else
        {
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(input).ReadModel()).Code.ShouldBe(Enum.Parse<ParserErrorCode>(error));
            input.Budget.EntityCharacters.ShouldBe(string.Equals(error, "EntityLimit", StringComparison.Ordinal) ? 10 : string.Equals(error, "EntityNestingLimit", StringComparison.Ordinal) ? 6 : 12);
            AssertTerminal(input, source);
        }
    }

    [Test]
    public void Document_limit_rejects_an_entire_default_replacement_before_charging_it()
    {
        const string subset = "<!ENTITY a 'xy'><!ENTITY b '&a;&a;'><!ATTLIST r v CDATA '&b;'>";
        int prefix = subset.IndexOf("&b;", StringComparison.Ordinal) + 3;
        using var source = new RecordingReader(subset);
        using var input = new Utf16ParserInput(source, documentLimit: prefix + 5, bufferSize: 1);
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(input).ReadModel()).Code.ShouldBe(ParserErrorCode.DocumentLimit);
        source.Supplied.ShouldBe(prefix);
        input.Budget.DocumentCharacters.ShouldBe(prefix);
        input.Budget.EntityCharacters.ShouldBe(0);
        AssertTerminal(input, source);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Actual_default_entity_cycles_are_terminal(bool indirect)
    {
        string subset = "<!ENTITY a '&" + (indirect ? "b" : "a") + ";'><!ENTITY b '&a;'><!ATTLIST r a CDATA '&a;'>";
        Reject(subset, "RecursiveEntity");
    }
    [TestCase("<!ENTITY lt '&#38;#60;'>")]
    [TestCase("<!ENTITY lt '&#38;#x3c;'>")]
    [TestCase("<!ENTITY amp '&#38;#38;'>")]
    [TestCase("<!ENTITY gt '&#62;'>")]
    [TestCase("<!ENTITY gt '&#38;#x3E;'>")]
    [TestCase("<!ENTITY apos '&#39;'>")]
    [TestCase("<!ENTITY quot '&#34;'>")]
    public void Legal_predefined_declarations_preserve_builtin_attribute_escapes(string declaration)
    {
        var model = Parse(declaration + "<!ATTLIST r a CDATA '&lt;&amp;&gt;&apos;&quot;'>");
        model.Attributes[("r", "a")].DefaultValue.ShouldBe("<&>'\"");
    }
    [TestCase("<!ENTITY lt '&#60;'>")]
    [TestCase("<!ENTITY amp '&#38;'>")]
    [TestCase("<!ENTITY amp '&#38;#38;'><!ENTITY amp 'ignored'>")]
    [TestCase("<!ENTITY lt '&#38;#60;'><!ENTITY lt '&#60;'>")]
    [TestCase("<!ENTITY gt 'bad'>")]
    [TestCase("<!ENTITY apos '&#38;#x;'>")]
    [TestCase("<!ENTITY quot '&#38;#X22;'>")]
    public void Invalid_predefined_declarations_are_not_silently_bypassed(string subset) => Reject(subset, "MalformedSubset");
    [TestCase("<!ENTITY e '&lt;'><!ATTLIST r a CDATA '&e;'>","<")]
    [TestCase("<!ENTITY e '&#38;#60;'><!ATTLIST r a CDATA '&e;'>","<")]
    [TestCase("<!ENTITY e '&#34;'><!ATTLIST r a CDATA \"&e;tail\">","\"tail")]
    [TestCase("<!ENTITY empty ''><!ENTITY e '&empty;ok'><!ATTLIST r a CDATA '&e;&e;'>","okok")]
    public void Supported_defaults_match_native_default_attribute_values(string subset, string expected)
    {
        Parse(subset).Attributes[("r", "a")].DefaultValue.ShouldBe(expected);
        using var native = XmlReader.Create(new StringReader("<!DOCTYPE r [" + subset + "]><r/>"), new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, XmlResolver = null });
        native.MoveToContent();
        native.GetAttribute("a").ShouldBe(expected);
        native.MoveToAttribute("a").ShouldBeTrue();
        native.IsDefault.ShouldBeTrue();
    }

    [Test]
    public void Invalid_attribute_characters_and_split_surrogates_fail_without_parent_reads()
    {
        foreach (char ch in new[] { '\0', '\u0001', '\uFFFE', '\uFFFF', '\uDC00', '\uD800' })
            Reject("<!ATTLIST r a CDATA '" + ch + "'>", "MalformedSubset");
        using var source = new RecordingReader("\uDC00'>");
        using var input = new Utf16ParserInput(source);
        input.PushEntity(new("fragment", true, "<!ATTLIST r a CDATA '\uD800"));
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(input).ReadModel()).Code.ShouldBe(ParserErrorCode.TruncatedToken);
        source.Supplied.ShouldBe(0);
        AssertTerminal(input, source);
    }

    private static DtdModel Parse(string subset, int buffer = 1)
    {
        using var source = new StringReader(subset);
        using var input = new Utf16ParserInput(source, bufferSize: buffer, baseUri: "subset");
        return new InternalSubsetReader(input).ReadModel();
    }

    private static void Reject(string subset, string code)
    {
        using var source = new RecordingReader(subset);
        using var input = new Utf16ParserInput(source, bufferSize: 1);
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(input).ReadModel()).Code.ShouldBe(Enum.Parse<ParserErrorCode>(code));
        AssertTerminal(input, source);
    }

    private static void AssertTerminal(Utf16ParserInput input, RecordingReader source)
    {
        int calls = source.Requests.Count;
        input.State.ShouldBe(ParserInputState.Error);
        input.EntityDepth.ShouldBe(0);
        input.BufferedCharacters.ShouldBe(0);
        input.Read().ShouldBe(-1);
        source.Requests.Count.ShouldBe(calls);
        source.IsDisposed.ShouldBeFalse();
    }
}

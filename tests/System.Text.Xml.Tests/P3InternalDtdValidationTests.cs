using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;
using System.Xml;
using XmlConformance;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class P3InternalDtdValidationTests
{
    // Literal XML 1.0 validity expectations, not native-parser or catalog-result comparisons.
    [Theory]
    [InlineData("EMPTY", "<r/>", null)]
    [InlineData("EMPTY", "<r></r>", null)]
    [InlineData("EMPTY", "<r> </r>", "ElementValid")]
    [InlineData("EMPTY", "<r><!--note--></r>", "ElementValid")]
    [InlineData("EMPTY", "<r><?note data?></r>", "ElementValid")]
    [InlineData("EMPTY", "<r><![CDATA[]]></r>", "ElementValid")]
    [InlineData("ANY", "<r>text<a/><b/></r>", null)]
    [InlineData("ANY", "<r><unknown/></r>", "ElementValid")]
    [InlineData("(#PCDATA)", "<r>ordinary text</r>", null)]
    [InlineData("(#PCDATA)", "<r><a/></r>", "ElementValid")]
    [InlineData("(#PCDATA|a|b)*", "<r>before<a/>between<b/>after</r>", null)]
    [InlineData("(#PCDATA|a)*", "<r><b/></r>", "ElementValid")]
    [InlineData("(a,b)", "<r><a/><b/></r>", null)]
    [InlineData("(a,b)", "<r><b/><a/></r>", "ElementValid")]
    [InlineData("(a,b)", "<r><a/></r>", "ElementValid")]
    [InlineData("(a|b)", "<r><b/></r>", null)]
    [InlineData("(a|b)", "<r><a/><b/></r>", "ElementValid")]
    [InlineData("(a?,b*,c+)", "<r><c/></r>", null)]
    [InlineData("(a?,b*,c+)", "<r><a/><b/><b/><c/><c/></r>", null)]
    [InlineData("(a?,b*,c+)", "<r><a/><b/></r>", "ElementValid")]
    [InlineData("(a?,b*,c+)", "<r><a/><a/><c/></r>", "ElementValid")]
    [InlineData("((a,b)|(c,b))", "<r><c/><b/></r>", null)]
    [InlineData("((a,b)|(a,c))", "<r><a/><b/></r>", "DeterministicContentModel")]
    [InlineData("(a*,a)", "<r><a/></r>", "DeterministicContentModel")]
    [InlineData("(a)", "<r> \t\n<a/>\r\n</r>", null)]
    [InlineData("(a)", "<r>text<a/></r>", "ElementValid")]
    public void Ordinary_content_models_have_independent_validity_expectations(string model, string body, string? rule)
    {
        string xml = "<!DOCTYPE r [<!ELEMENT r " + model + "><!ELEMENT a EMPTY><!ELEMENT b EMPTY><!ELEMENT c EMPTY>]>" + body;
        foreach (bool bytes in new[] { false, true }) AssertVerdict(Validate(xml, bytes), rule);
    }

    [Theory]
    [InlineData("<!ELEMENT r EMPTY><!ELEMENT s EMPTY>", "<s/>", "RootElementType")]
    [InlineData("", "<r/>", "ElementValid")]
    [InlineData("<!ELEMENT r EMPTY><!ELEMENT r ANY>", "<r/>", "UniqueElementTypeDeclaration")]
    [InlineData("<!ELEMENT r (#PCDATA|a|a)*><!ELEMENT a EMPTY>", "<r/>", "NoDuplicateTypes")]
    [InlineData("<!ELEMENT r EMPTY><!NOTATION image PUBLIC 'image'><!NOTATION image PUBLIC 'image'>", "<r/>", "UniqueNotationName")]
    [InlineData("<!ELEMENT r EMPTY><!ATTLIST r mode (one|one) #IMPLIED>", "<r/>", "NoDuplicateTokens")]
    [InlineData("<!ELEMENT r ANY><!NOTATION image PUBLIC 'image'><!ATTLIST r kind NOTATION (image|image) #IMPLIED>", "<r/>", "NoDuplicateTokens")]
    [InlineData("<!ELEMENT r EMPTY><!ATTLIST r mode CDATA 'first'><!ATTLIST r mode CDATA 'second'>", "<r/>", null)]
    public void Root_and_declaration_rules_are_not_well_formedness_results(string subset, string body, string? rule)
    {
        foreach (bool bytes in new[] { false, true })
            AssertVerdict(Validate("<!DOCTYPE r [" + subset + "]>" + body, bytes), rule);
    }

    [Theory]
    [InlineData("<!ATTLIST r a CDATA #REQUIRED>", "<r a='value'/>", null)]
    [InlineData("<!ATTLIST r a CDATA #REQUIRED>", "<r/>", "RequiredAttribute")]
    [InlineData("<!ATTLIST r a CDATA #FIXED 'value'>", "<r/>", null)]
    [InlineData("<!ATTLIST r a CDATA #FIXED 'value'>", "<r a='value'/>", null)]
    [InlineData("<!ATTLIST r a CDATA #FIXED 'value'>", "<r a='other'/>", "FixedAttributeDefault")]
    [InlineData("<!ATTLIST r a CDATA 'default'>", "<r/>", null)]
    [InlineData("", "<r a='undeclared'/>", "AttributeValueType")]
    [InlineData("<!ATTLIST r a NMTOKEN #IMPLIED>", "<r a='7:a'/>", null)]
    [InlineData("<!ATTLIST r a NMTOKEN #IMPLIED>", "<r a='two words'/>", "AttributeValueType")]
    [InlineData("<!ATTLIST r a NMTOKENS #IMPLIED>", "<r a=' one  two '/>", null)]
    [InlineData("<!ATTLIST r a NMTOKENS #IMPLIED>", "<r a=''/>", "AttributeValueType")]
    [InlineData("<!ATTLIST r a (one|two) #IMPLIED>", "<r a='two'/>", null)]
    [InlineData("<!ATTLIST r a (one|two) #IMPLIED>", "<r a='three'/>", "Enumeration")]
    [InlineData("<!ATTLIST r id ID #IMPLIED>", "<r id='root'/>", null)]
    [InlineData("<!ATTLIST r id ID #IMPLIED>", "<r id='7root'/>", "AttributeValueType")]
    [InlineData("<!ATTLIST item id ID #IMPLIED>", "<r><item id='first'/><item id='second'/></r>", null)]
    [InlineData("<!ATTLIST item id ID #IMPLIED>", "<r><item id='same'/><item id='same'/></r>", "ID")]
    [InlineData("<!ATTLIST r id ID #IMPLIED other ID #IMPLIED>", "<r/>", "OneIDperElementType")]
    [InlineData("<!ATTLIST r id ID 'root'>", "<r/>", "IDAttributeDefault")]
    [InlineData("<!ATTLIST r ref IDREF #IMPLIED><!ATTLIST item id ID #IMPLIED>", "<r ref='later'><item id='later'/></r>", null)]
    [InlineData("<!ATTLIST r ref IDREF #IMPLIED>", "<r ref='absent'/>", "IDREF")]
    [InlineData("<!ATTLIST r refs IDREFS #IMPLIED><!ATTLIST item id ID #IMPLIED>", "<r refs='first second'><item id='first'/><item id='second'/></r>", null)]
    [InlineData("<!ATTLIST r refs IDREFS #IMPLIED><!ATTLIST item id ID #IMPLIED>", "<r refs='first second'><item id='first'/></r>", "IDREF")]
    [InlineData("<!NOTATION image PUBLIC 'image'><!ATTLIST r kind NOTATION (image) #IMPLIED>", "<r kind='image'/>", null)]
    [InlineData("<!NOTATION image PUBLIC 'image'><!ATTLIST r kind NOTATION (image) #IMPLIED>", "<r kind='other'/>", "NotationAttributes")]
    [InlineData("<!ATTLIST r kind NOTATION (image) #IMPLIED>", "<r/>", "NotationAttributes")]
    [InlineData("<!NOTATION image PUBLIC 'image'><!ATTLIST item kind NOTATION (image) #IMPLIED>", "<r/>", "NoNotationonEmptyElement")]
    [InlineData("<!NOTATION image PUBLIC 'image'><!ATTLIST r first NOTATION (image) #IMPLIED second NOTATION (image) #IMPLIED>", "<r/>", "OneNotationPerElementType")]
    public void Ordinary_attributes_enforce_defaults_lexical_types_identity_and_notation(string declarations, string body, string? rule)
    {
        string xml = "<!DOCTYPE r [<!ELEMENT r ANY><!ELEMENT item EMPTY>" + declarations + "]>" + body;
        foreach (bool bytes in new[] { false, true }) AssertVerdict(Validate(xml, bytes), rule);
    }

    // XML 1.0 Fourth/Fifth §§3.3.2, 3.3.3: a fixed CDATA default is normalized
    // before comparison with an explicit value. Literal byte decoding and direct
    // character references provide independent representations of the same value.
    [Theory]
    [InlineData(Xml10Edition.Fourth, "iso-8859-1", false)]
    [InlineData(Xml10Edition.Fourth, "windows-1252", true)]
    [InlineData(Xml10Edition.Fifth, "iso-8859-1", false)]
    [InlineData(Xml10Edition.Fifth, "windows-1252", true)]
    public void Optional_codec_fixed_default_normalizes_and_matches_explicit_value(Xml10Edition edition, string encoding, bool windows)
    {
        byte[] literal = windows ? [0x93, 0x09, 0x80, 0x94] : [0xE9, 0x09, 0xF1];
        string expected = windows ? "\u201C \u20AC\u201D" : "\u00E9 \u00F1";
        string references = windows ? "&#x201C;&#x20;&#x20AC;&#x201D;" : "&#xE9;&#x20;&#xF1;";
        byte[] document = [.. Encoding.ASCII.GetBytes($"<?xml version='1.0' encoding='{encoding}'?>" +
            "<!DOCTYPE r [<!ELEMENT r (item,item)><!ELEMENT item EMPTY><!ATTLIST item label CDATA #FIXED '"),
            .. literal, .. Encoding.ASCII.GetBytes("'>]><r><item/><item label='" + references + "'/></r>")];
        foreach (int chunk in new[] { int.MaxValue, 1 })
        {
            var options = new XmlSerializerOptions { AllowDtd = true, XmlEdition = edition, AllowLatin1AndWindows1252 = true };
            foreach (bool events in new[] { false, true })
            {
                using var input = new BorrowedStream(document, chunk, seekable: false);
                using var reader = events ? options.CreateEventReader(input) : options.CreateReader(input);
                Advance(CoreXmlNodeType.XmlDeclaration, "xml", 0);
                Advance(CoreXmlNodeType.DocumentType, "r", 0);
                Advance(CoreXmlNodeType.Element, "r", 0);
                foreach (bool isDefault in new[] { true, false })
                {
                    Advance(CoreXmlNodeType.Element, "item", 1);
                    Assert.True(reader.IsEmptyElement);
                    Assert.Equal(1, reader.AttributeCount);
                    Assert.Equal(expected, reader.GetAttribute("label"));
                    Assert.True(reader.MoveToAttribute("label"));
                    Assert.Equal(expected, reader.Value);
                    Assert.Equal(isDefault, reader.IsDefault);
                    Assert.True(reader.MoveToElement());
                }
                Advance(CoreXmlNodeType.EndElement, "r", 0);
                Assert.False(reader.Read());
                Assert.True(reader.EOF); Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
                reader.Close(); Assert.Equal(0, input.Disposals); Assert.True(input.CanRead);

                void Advance(CoreXmlNodeType type, string name, int depth)
                {
                    Assert.True(reader.Read()); Assert.Equal(type, reader.NodeType);
                    Assert.Equal(name, reader.Name); Assert.Equal(depth, reader.Depth);
                }
            }
            using var validationInput = new BorrowedStream(document, chunk, seekable: false);
            var result = options.ValidateInternalDtd(validationInput);
            AssertVerdict(result, null);
            Assert.True(result.IsEntityUseComplete); Assert.True(result.IsElementContentWhitespaceComplete);
            Assert.Empty(result.EntityUses); Assert.Empty(result.ElementContentWhitespace);
            Assert.Equal(0, validationInput.Disposals); Assert.True(validationInput.CanRead);
        }
    }

    // [76] is attached to the declaration's NDataDecl, not only its effective binding.
    // These identifiers are inert metadata: no entity reference or resource retrieval.
    [Theory]
    [InlineData("<!ENTITY asset SYSTEM 'urn:example:first' NDATA image>\n<!NOTATION image PUBLIC 'image'>", null)]
    [InlineData("<!ENTITY asset SYSTEM 'urn:example:first' NDATA absent>", "<!ENTITY asset SYSTEM 'urn:example:first'")]
    [InlineData("<!ENTITY asset 'ordinary'>\n<!ENTITY asset SYSTEM 'urn:example:second' NDATA absent>", "<!ENTITY asset SYSTEM 'urn:example:second'")]
    [InlineData("<!ENTITY asset SYSTEM 'urn:example:first' NDATA image>\n<!ENTITY asset SYSTEM 'urn:example:second' NDATA absent>\n<!NOTATION image PUBLIC 'image'>", "<!ENTITY asset SYSTEM 'urn:example:second'")]
    [InlineData("<!ENTITY asset SYSTEM 'urn:example:first' NDATA absent>\n<!ENTITY asset SYSTEM 'urn:example:second' NDATA other>", "<!ENTITY asset SYSTEM 'urn:example:first'")]
    [InlineData("<!ENTITY asset SYSTEM 'urn:example:first' NDATA image>\n<!ENTITY asset SYSTEM 'urn:example:second' NDATA graphic>\n<!NOTATION graphic PUBLIC 'graphic'><!NOTATION image PUBLIC 'image'>", null)]
    public void Notation_declared_applies_to_effective_and_losing_NDataDecls(string declarations, string? locationMarker)
    {
        string xml = "<!DOCTYPE r [<!ELEMENT r EMPTY>\n" + declarations + "]><r/>";
        foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
            foreach (bool bytes in new[] { false, true })
                foreach (int chunk in new[] { int.MaxValue, 1 })
                {
                    var result = Validate(xml, bytes, chunk, edition);
                    AssertVerdict(result, locationMarker is null ? null : "NotationDeclared");
                    if (locationMarker is not null)
                    {
                        int index = xml.IndexOf(locationMarker, StringComparison.Ordinal);
                        Assert.True(index >= 0);
                        Assert.Equal(xml[..index].Count(c => c == '\n') + 1, result.LineNumber);
                        Assert.Equal(index - xml.LastIndexOf('\n', index), result.LinePosition);
                    }
                }
    }

    [Theory]
    [InlineData("<!ENTITY asset SYSTEM 'urn:example:asset' NDATA image>", "<!ATTLIST r a ENTITY #IMPLIED>", "<r a='asset'/>", null)]
    [InlineData("", "<!ATTLIST r a ENTITY #IMPLIED>", "<r a='absent'/>", "EntityName")]
    [InlineData("<!ENTITY asset 'ordinary'>", "<!ATTLIST r a ENTITY #IMPLIED>", "<r a='asset'/>", "EntityName")]
    [InlineData("<!ENTITY asset SYSTEM 'urn:example:asset' NDATA image><!ENTITY second SYSTEM 'urn:example:second' NDATA image>", "<!ATTLIST r a ENTITIES #IMPLIED>", "<r a=' asset  second '/>", null)]
    [InlineData("<!ENTITY asset SYSTEM 'urn:example:asset' NDATA image>", "<!ATTLIST r a ENTITIES #IMPLIED>", "<r a='asset absent'/>", "EntityName")]
    [InlineData("<!ENTITY asset 'ordinary'><!ENTITY asset SYSTEM 'urn:example:asset' NDATA image>", "<!ATTLIST r a ENTITY #IMPLIED>", "<r a='asset'/>", "EntityName")]
    [InlineData("<!ENTITY asset SYSTEM 'urn:example:asset' NDATA image><!ENTITY asset 'ordinary'>", "<!ATTLIST r a ENTITY #IMPLIED>", "<r a='asset'/>", null)]
    [InlineData("<!ENTITY asset SYSTEM 'urn:example:asset' NDATA image>", "<!ATTLIST r a ENTITY 'asset'>", "<r/>", null)]
    [InlineData("", "<!ATTLIST r a ENTITY 'absent'>", "<r/>", "EntityName")]
    [InlineData("", "<!ATTLIST unused a ENTITIES 'absent other'>", "<r/>", null)]
    public void Entity_name_checks_actual_values_against_effective_unparsed_bindings(string entities, string attributes, string body, string? rule)
    {
        string xml = "<!DOCTYPE r [<!ELEMENT r EMPTY><!ELEMENT unused EMPTY><!NOTATION image PUBLIC 'image'>" +
            entities + attributes + "]>" + body;
        foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
            foreach (bool bytes in new[] { false, true })
                foreach (int chunk in new[] { int.MaxValue, 1 })
                    AssertVerdict(Validate(xml, bytes, chunk, edition), rule);
    }

    [Fact]
    public void Losing_notation_observation_uses_existing_evidence_ceiling()
    {
        var exact = new System.Text.Xml.Internal.Reader.DtdValidationEvidence();
        Assert.True(exact.Reserve(System.Text.Xml.Internal.Reader.DtdValidationEvidence.Limit - 2));
        exact.ObserveLosingNotationReference("n", default);
        Assert.True(exact.IsComplete); Assert.Single(exact.LosingNotationReferences);
        exact.ObserveLosingNotationReference("m", default);
        Assert.False(exact.IsComplete); Assert.Single(exact.LosingNotationReferences);

        var shortEvidence = new System.Text.Xml.Internal.Reader.DtdValidationEvidence();
        Assert.True(shortEvidence.Reserve(System.Text.Xml.Internal.Reader.DtdValidationEvidence.Limit - 1));
        shortEvidence.ObserveLosingNotationReference("n", default);
        Assert.False(shortEvidence.IsComplete); Assert.Empty(shortEvidence.LosingNotationReferences);
    }

    [Theory]
    [InlineData("ENTITY 'ordinary'", null)]
    [InlineData("ENTITY 'two words'", "AttributeValueType")]
    [InlineData("ENTITIES 'one two'", null)]
    [InlineData("ENTITIES '7wrong'", "AttributeValueType")]
    [InlineData("NMTOKEN '7token'", null)]
    [InlineData("NMTOKEN 'two words'", "AttributeValueType")]
    [InlineData("IDREF 'ordinary'", null)]
    [InlineData("IDREF '7wrong'", "AttributeValueType")]
    public void E9_unused_defaults_require_lexical_syntax_not_effective_identity_binding(string declaration, string? rule)
    {
        string xml = "<!DOCTYPE r [<!ELEMENT r EMPTY><!ELEMENT unused EMPTY><!ATTLIST unused a " + declaration + ">]><r/>";
        foreach (bool bytes in new[] { false, true }) AssertVerdict(Validate(xml, bytes), rule);
    }

    [Theory]
    [InlineData("<r/>", null)]
    [InlineData("<?xml version='1.0' standalone='no'?><r/>", false)]
    [InlineData("<?xml version='1.0' standalone='yes'?><r/>", true)]
    public void No_doctype_is_incomplete_even_after_clean_EOF(string xml, bool? standalone)
    {
        foreach (bool bytes in new[] { false, true })
        {
            var result = Validate(xml, bytes);
            Assert.Equal(XmlDtdValidity.Incomplete, result.Validity);
            Assert.True(result.ReachedEndOfFile); Assert.False(result.IsComplete);
            Assert.Null(result.DocumentTypeName); Assert.Equal(standalone, result.Standalone);
            AssertNoDiagnostic(result);
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Validation_retains_standalone_and_works_with_representative_capped_input(bool bytes)
    {
        const string xml = "<?xml version='1.0' standalone='yes'?><!DOCTYPE r [<!ELEMENT r (item+)><!ELEMENT item EMPTY><!ATTLIST item id ID #REQUIRED>]><r>\n<item id='first'/><item id='second'/></r>";
        var result = Validate(xml, bytes, 1);
        AssertVerdict(result, null); Assert.True(result.Standalone);
    }

    [Theory]
    [InlineData("<!ENTITY % empty ''>%empty;", "<r><item id='target'/></r>", null)]
    [InlineData("<!ENTITY % unused '<!ELEMENT other EMPTY>'><!ENTITY % empty ''>%empty;", "<r><item id='target'/></r>", null)]
    [InlineData("<!ENTITY % empty ''><!ENTITY % empty '<!ELEMENT other EMPTY>'>%empty;", "<r><item id='target'/></r>", null)]
    [InlineData("<!ENTITY % empty ''>%empty;", "<r><item/></r>", "RequiredAttribute")]
    [InlineData("<!ENTITY % empty ''>%empty;", "<r ref='target'><item id='target'/></r>", null)]
    [InlineData("<!ENTITY % empty ''>%empty;", "<r ref='missing'><item id='target'/></r>", "IDREF")]
    public void Standalone_empty_PE_inclusions_preserve_complete_attribute_validity(string parameters, string body, string? rule)
    {
        string xml = "<?xml version='1.0' standalone='yes'?><!DOCTYPE r [" + parameters +
            "<!ELEMENT r (item)><!ELEMENT item EMPTY><!ATTLIST r ref IDREF #IMPLIED><!ATTLIST item id ID #REQUIRED>]>" + body;
        foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
            foreach (bool bytes in new[] { false, true })
                foreach (int chunk in new[] { int.MaxValue, 1 })
                {
                    var result = Validate(xml, bytes, chunk, edition);
                    AssertVerdict(result, rule);
                    Assert.True(result.Standalone);
                }
    }

    // §2.9: internal PE declarations count as external markup; validity turns on
    // their actual effect, not just the presence of a nonempty PE replacement.
    [Theory]
    [InlineData("", "<!ELEMENT r EMPTY>", "", "<r/>", null)]
    [InlineData("<!ELEMENT item EMPTY>", "<!ELEMENT r (item)>", "", "<r><item/></r>", null)]
    [InlineData("<!ELEMENT item EMPTY>", "<!ELEMENT r (item)>", "", "<r> <item/></r>", "StandaloneDocumentDeclaration")]
    [InlineData("<!ELEMENT r (item)>", "<!ELEMENT item EMPTY>", "", "<r> <item/></r>", null)]
    [InlineData("<!ELEMENT r EMPTY>", "<!ATTLIST r a NMTOKENS #IMPLIED>", "", "<r a='one two'/>", null)]
    [InlineData("<!ELEMENT r EMPTY>", "<!ATTLIST r a NMTOKENS #IMPLIED>", "", "<r a=' one  two '/>", "StandaloneDocumentDeclaration")]
    [InlineData("<!ELEMENT r EMPTY>", "<!ATTLIST r a NMTOKENS #IMPLIED>", "", "<r a='one\ttwo'/>", null)]
    [InlineData("<!ELEMENT r EMPTY>", "<!ATTLIST r a NMTOKENS #IMPLIED>", "", "<r a='one&#x20;two'/>", null)]
    [InlineData("<!ELEMENT r EMPTY>", "<!ATTLIST r a NMTOKENS #IMPLIED>", "", "<r a='one&#x20;&#x20;two'/>", "StandaloneDocumentDeclaration")]
    [InlineData("<!ELEMENT r EMPTY><!ENTITY words 'one two'>", "<!ATTLIST r a NMTOKENS #IMPLIED>", "", "<r a='&words;'/>", null)]
    [InlineData("<!ELEMENT r EMPTY><!ENTITY words ' one two '>", "<!ATTLIST r a NMTOKENS #IMPLIED>", "", "<r a='&words;'/>", "StandaloneDocumentDeclaration")]
    [InlineData("<!ELEMENT r EMPTY>", "<!ATTLIST r a CDATA \"value\">", "", "<r/>", "StandaloneDocumentDeclaration")]
    [InlineData("<!ELEMENT r EMPTY>", "<!ATTLIST r a CDATA \"value\">", "", "<r a='value'/>", null)]
    [InlineData("<!ELEMENT r EMPTY>", "<!ATTLIST r a CDATA #IMPLIED>", "", "<r a=' one  two '/>", null)]
    [InlineData("<!ELEMENT r EMPTY><!ATTLIST r a CDATA #IMPLIED>", "<!ATTLIST r a NMTOKENS #IMPLIED b CDATA #IMPLIED>", "", "<r a=' one  two '/>", null)]
    [InlineData("<!ELEMENT r EMPTY>", "<!ATTLIST r a NMTOKENS #IMPLIED>", "<!ATTLIST r a CDATA #IMPLIED>", "<r a=' one  two '/>", "StandaloneDocumentDeclaration")]
    [InlineData("<!ELEMENT r EMPTY><!ELEMENT unused EMPTY>", "<!ATTLIST unused a CDATA \"value\">", "", "<r/>", null)]
    public void Standalone_PE_declarations_observe_actual_validity_effects(string before, string replacement, string after, string body, string? rule)
    {
        foreach (bool standalone in new[] { true, false })
        {
            string xml = "<?xml version='1.0' standalone='" + (standalone ? "yes" : "no") + "'?><!DOCTYPE r [" +
                before + "<!ENTITY % declarations '" + replacement + "'>%declarations;" + after + "]>" + body;
            foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
                foreach (bool bytes in new[] { false, true })
                    foreach (int chunk in new[] { int.MaxValue, 1 })
                    {
                        var result = Validate(xml, bytes, chunk, edition);
                        AssertVerdict(result, standalone ? rule : null);
                        Assert.Equal(standalone, result.Standalone);
                    }
        }
    }

    [Theory]
    [InlineData("<!ELEMENT r EMPTY><!ENTITY % p '<!ENTITY word \"hello\">'>%p;", "<r/>", null)]
    [InlineData("<!ENTITY word 'first'><!ENTITY % p '<!ELEMENT r (#PCDATA)><!ENTITY word \"later\">'>%p;", "<r>&word;</r>", null)]
    [InlineData("<!ELEMENT r (item)><!ELEMENT item EMPTY><!ATTLIST r ref IDREF #IMPLIED><!ATTLIST item id ID #REQUIRED><!ENTITY % p '<!ENTITY word \"hello\">'>%p;", "<r ref='target'><item id='target'/></r>", null)]
    [InlineData("<!ELEMENT r (item)><!ELEMENT item EMPTY><!ATTLIST r ref IDREF #IMPLIED><!ATTLIST item id ID #REQUIRED><!ENTITY % p '<!ENTITY word \"hello\">'>%p;", "<r ref='missing'><item id='target'/></r>", "IDREF")]
    public void Standalone_unused_PE_origin_general_bindings_preserve_complete_validity(string subset, string body, string? rule)
    {
        string xml = "<?xml version='1.0' standalone='yes'?><!DOCTYPE r [" + subset + "]>" + body;
        foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
            foreach (bool bytes in new[] { false, true })
                foreach (int chunk in new[] { int.MaxValue, 1 })
                {
                    var result = Validate(xml, bytes, chunk, edition);
                    AssertVerdict(result, rule);
                    Assert.True(result.Standalone);
                }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Definite_validity_diagnostic_retains_the_actual_root_location_and_still_reaches_EOF(bool bytes)
    {
        const string xml = "<!DOCTYPE r [<!ELEMENT r EMPTY><!ELEMENT s EMPTY>]>\n<s/>";
        var result = Validate(xml, bytes);
        AssertVerdict(result, "RootElementType");
        Assert.Null(result.Standalone);
        Assert.Equal(2, result.LineNumber); Assert.Equal(1, result.LinePosition);
    }

    [Theory]
    [InlineData("<!DOCTYPE r [<!ELEMENT r EMPTY>]><r>")]
    [InlineData("<!DOCTYPE r [<!ELEMENT r EMPTY>]><r></s>")]
    [InlineData("<!DOCTYPE r [<!ELEMENT r EMPTY>]><r/><s/>")]
    public void Syntax_failures_throw_instead_of_returning_validity(string xml)
    {
        foreach (bool bytes in new[] { false, true })
        {
            var error = Assert.Throws<XmlProcessingException>(() => Validate(xml, bytes));
            Assert.IsType<XmlProcessingException>(error);
            Assert.True(error.LineNumber > 0); Assert.True(error.LinePosition > 0);
        }
    }

    [Theory]
    [InlineData(false, false)] [InlineData(false, true)]
    [InlineData(true, false)] [InlineData(true, true)]
    public void Unsupported_validation_configuration_rejects_before_input(bool bytes, bool native)
    {
        using var text = new BorrowedText("<r/>");
        using var stream = new BorrowedStream(Encoding.UTF8.GetBytes("<r/>"));
        // Legacy method/argument/row identities remain; native selected the now-removed reader API.
        // Its prior native refusal is retired by the API break, not a validation fallback.
        var options = new XmlSerializerOptions { AllowDtd = native };
        if (!native)
        {
            Assert.Throws<NotSupportedException>(() =>
            {
                if (bytes) options.ValidateInternalDtd(stream); else options.ValidateInternalDtd(text);
            });
            Assert.Equal(0, text.Reads); Assert.Equal(0, stream.Reads);
        }
        else
        {
            var result = bytes ? options.ValidateInternalDtd(stream) : options.ValidateInternalDtd(text);
            Assert.Equal(XmlDtdValidity.Incomplete, result.Validity);
            Assert.True(result.ReachedEndOfFile); Assert.False(result.IsComplete);
            Assert.Null(result.DocumentTypeName); Assert.Null(result.Standalone);
            AssertNoDiagnostic(result);
            Assert.True(bytes ? stream.Reads > 0 : text.Reads > 0);
            Assert.Equal(0, bytes ? text.Reads : stream.Reads);
            if (bytes) Assert.Equal(-1, stream.ReadByte()); else Assert.Equal(-1, text.Peek());
        }
        Assert.True(options.IsReadOnly);
        Assert.Equal(0, text.Disposals); Assert.Equal(0, stream.Disposals);
        Assert.True(stream.CanRead);
    }

    [CorpusFact, Trait("Category", "Corpus")]
    public void Original_E9_and_E15_controls_keep_their_independent_ordinary_validity_expectations()
    {
        // Existing pinned originals only; no derived payloads or native validation substitution.
        foreach (var (id, rule) in new (string, string?)[]
        {
            ("rmt-e2e-9a", null), ("rmt-e2e-9b", "AttributeValueType"),
            ("rmt-e2e-15e", null), ("rmt-e2e-15f", null),
            ("rmt-e2e-15g", "ElementValid"), ("rmt-e2e-15h", "ElementValid")
        })
        {
            byte[] original = ReadOriginal(DtdValidationOracle.Cases.Single(p => string.Equals(p.Id, id, StringComparison.Ordinal)));
            foreach (bool bytes in new[] { false, true })
            {
                using var stream = new BorrowedStream(original, 7);
                // Decode the authenticated UTF-8 original with BOM detection.
                using var decoder = new StreamReader(new MemoryStream(original, writable: false), Encoding.UTF8, true);
                using var text = new BorrowedText(decoder.ReadToEnd(), 7);
                var options = new XmlSerializerOptions { AllowDtd = true };
                var result = bytes ? options.ValidateInternalDtd(stream) : options.ValidateInternalDtd(text);
                AssertVerdict(result, rule, documentType: null);
                if (rule is not null) Assert.False(result.IsElementContentWhitespaceComplete);
                Assert.False(string.IsNullOrEmpty(result.DocumentTypeName));
                Assert.Equal(0, stream.Disposals); Assert.Equal(0, text.Disposals);
            }
        }
    }

    private static XmlDtdValidationResult Validate(string xml, bool bytes, int chunk = int.MaxValue, Xml10Edition edition = Xml10Edition.Fifth)
    {
        using var stream = new BorrowedStream(Encoding.UTF8.GetBytes(xml), chunk);
        using var text = new BorrowedText(xml, chunk);
        var options = new XmlSerializerOptions { AllowDtd = true, XmlEdition = edition };
        try { return bytes ? options.ValidateInternalDtd(stream) : options.ValidateInternalDtd(text); }
        finally
        {
            Assert.True(options.IsReadOnly);
            Assert.Throws<InvalidOperationException>(() => options.AllowDtd = false);
            Assert.Equal(0, stream.Disposals); Assert.Equal(0, text.Disposals);
            if (bytes) Assert.True(stream.CanRead); else _ = text.Peek();
        }
    }

    internal static void AssertVerdict(XmlDtdValidationResult result, string? rule, string? documentType = "r")
    {
        Assert.Equal(rule is null ? XmlDtdValidity.Valid : XmlDtdValidity.Invalid, result.Validity);
        Assert.True(result.ReachedEndOfFile); Assert.True(result.IsComplete);
        if (documentType is not null) Assert.Equal(documentType, result.DocumentTypeName);
        Assert.Equal(rule, result.Rule);
        if (rule is null) AssertNoDiagnostic(result);
        else
        {
            Assert.False(string.IsNullOrWhiteSpace(result.Message)); Assert.Equal("", result.BaseUri);
            Assert.True(result.LineNumber > 0); Assert.True(result.LinePosition > 0);
        }
    }

    private static void AssertNoDiagnostic(XmlDtdValidationResult result)
    {
        Assert.Null(result.Rule); Assert.Null(result.Message); Assert.Null(result.BaseUri);
        Assert.Null(result.LineNumber); Assert.Null(result.LinePosition);
    }

    internal static byte[] ReadOriginal(DtdCasePin pin)
    {
        Assert.Empty(pin.Dependencies);
        string root = CorpusRepository.CorpusRoot;
        string path = LocalCatalogResolver.CheckedPath(root, new Uri(Path.Combine(root, pin.Input.Path["xmlconf/".Length..])));
        byte[] original = File.ReadAllBytes(path);
        Assert.Equal(pin.Input.Length, original.Length);
        Assert.Equal(pin.Input.Sha256, Convert.ToHexString(SHA256.HashData(original)).ToLowerInvariant());
        return original;
    }

    internal sealed class BorrowedText(string text, int chunk = int.MaxValue) : StringReader(text)
    {
        internal int Reads, Disposals;
        public override int Read() { Reads++; return base.Read(); }
        public override int Read(char[] buffer, int index, int count) { Reads++; return base.Read(buffer, index, Math.Min(count, chunk)); }
        public override int Read(Span<char> buffer) { Reads++; return base.Read(buffer[..Math.Min(buffer.Length, chunk)]); }
        protected override void Dispose(bool disposing) { Disposals++; base.Dispose(disposing); }
    }

    internal sealed class BorrowedStream(byte[] bytes, int chunk = int.MaxValue, bool seekable = true) : MemoryStream(bytes, writable: false)
    {
        internal int Reads, Disposals;
        public override bool CanSeek => seekable && base.CanSeek;
        public override long Length => seekable ? base.Length : throw new NotSupportedException();
        public override long Position
        {
            get => seekable ? base.Position : throw new NotSupportedException();
            set { if (!seekable) throw new NotSupportedException(); base.Position = value; }
        }
        public override long Seek(long offset, SeekOrigin loc) => seekable ? base.Seek(offset, loc) : throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) { Reads++; return base.Read(buffer, offset, Math.Min(count, chunk)); }
        public override int Read(Span<byte> buffer) { Reads++; return base.Read(buffer[..Math.Min(buffer.Length, chunk)]); }
        protected override void Dispose(bool disposing) { Disposals++; base.Dispose(disposing); }
    }
}

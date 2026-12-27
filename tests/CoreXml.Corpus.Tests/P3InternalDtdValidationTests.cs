using System.Security.Cryptography;
using System.Text;
using CoreXml;
using System.Xml;
using XmlConformance;
using static CoreXml.Tests.DtdVerdictAssertions;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class P3InternalDtdValidationTests
{
    [TestCase("EMPTY","<r/>",null)]
    [TestCase("EMPTY","<r></r>",null)]
    [TestCase("EMPTY","<r> </r>","ElementValid")]
    [TestCase("EMPTY","<r><!--note--></r>","ElementValid")]
    [TestCase("EMPTY","<r><?note data?></r>","ElementValid")]
    [TestCase("EMPTY","<r><![CDATA[]]></r>","ElementValid")]
    [TestCase("ANY","<r>text<a/><b/></r>",null)]
    [TestCase("ANY","<r><unknown/></r>","ElementValid")]
    [TestCase("(#PCDATA)","<r>ordinary text</r>",null)]
    [TestCase("(#PCDATA)","<r><a/></r>","ElementValid")]
    [TestCase("(#PCDATA|a|b)*","<r>before<a/>between<b/>after</r>",null)]
    [TestCase("(#PCDATA|a)*","<r><b/></r>","ElementValid")]
    [TestCase("(a,b)","<r><a/><b/></r>",null)]
    [TestCase("(a,b)","<r><b/><a/></r>","ElementValid")]
    [TestCase("(a,b)","<r><a/></r>","ElementValid")]
    [TestCase("(a|b)","<r><b/></r>",null)]
    [TestCase("(a|b)","<r><a/><b/></r>","ElementValid")]
    [TestCase("(a?,b*,c+)","<r><c/></r>",null)]
    [TestCase("(a?,b*,c+)","<r><a/><b/><b/><c/><c/></r>",null)]
    [TestCase("(a?,b*,c+)","<r><a/><b/></r>","ElementValid")]
    [TestCase("(a?,b*,c+)","<r><a/><a/><c/></r>","ElementValid")]
    [TestCase("((a,b)|(c,b))","<r><c/><b/></r>",null)]
    [TestCase("((a,b)|(a,c))","<r><a/><b/></r>","DeterministicContentModel")]
    [TestCase("(a*,a)","<r><a/></r>","DeterministicContentModel")]
    [TestCase("(a)","<r> \t\n<a/>\r\n</r>",null)]
    [TestCase("(a)","<r>text<a/></r>","ElementValid")]
    public void Ordinary_content_models_have_independent_validity_expectations(string model, string body, string? rule)
    {
        string xml = "<!DOCTYPE r [<!ELEMENT r " + model + "><!ELEMENT a EMPTY><!ELEMENT b EMPTY><!ELEMENT c EMPTY>]>" + body;
        foreach (bool bytes in new[] { false, true }) AssertVerdict(Validate(xml, bytes), rule);
    }
    [TestCase("<!ELEMENT r EMPTY><!ELEMENT s EMPTY>","<s/>","RootElementType")]
    [TestCase("","<r/>","ElementValid")]
    [TestCase("<!ELEMENT r EMPTY><!ELEMENT r ANY>","<r/>","UniqueElementTypeDeclaration")]
    [TestCase("<!ELEMENT r (#PCDATA|a|a)*><!ELEMENT a EMPTY>","<r/>","NoDuplicateTypes")]
    [TestCase("<!ELEMENT r EMPTY><!NOTATION image PUBLIC 'image'><!NOTATION image PUBLIC 'image'>","<r/>","UniqueNotationName")]
    [TestCase("<!ELEMENT r EMPTY><!ATTLIST r mode (one|one) #IMPLIED>","<r/>","NoDuplicateTokens")]
    [TestCase("<!ELEMENT r ANY><!NOTATION image PUBLIC 'image'><!ATTLIST r kind NOTATION (image|image) #IMPLIED>","<r/>","NoDuplicateTokens")]
    [TestCase("<!ELEMENT r EMPTY><!ATTLIST r mode CDATA 'first'><!ATTLIST r mode CDATA 'second'>","<r/>",null)]
    public void Root_and_declaration_rules_are_not_well_formedness_results(string subset, string body, string? rule)
    {
        foreach (bool bytes in new[] { false, true })
            AssertVerdict(Validate("<!DOCTYPE r [" + subset + "]>" + body, bytes), rule);
    }
    [TestCase("<!ATTLIST r a CDATA #REQUIRED>","<r a='value'/>",null)]
    [TestCase("<!ATTLIST r a CDATA #REQUIRED>","<r/>","RequiredAttribute")]
    [TestCase("<!ATTLIST r a CDATA #FIXED 'value'>","<r/>",null)]
    [TestCase("<!ATTLIST r a CDATA #FIXED 'value'>","<r a='value'/>",null)]
    [TestCase("<!ATTLIST r a CDATA #FIXED 'value'>","<r a='other'/>","FixedAttributeDefault")]
    [TestCase("<!ATTLIST r a CDATA 'default'>","<r/>",null)]
    [TestCase("","<r a='undeclared'/>","AttributeValueType")]
    [TestCase("<!ATTLIST r a NMTOKEN #IMPLIED>","<r a='7:a'/>",null)]
    [TestCase("<!ATTLIST r a NMTOKEN #IMPLIED>","<r a='two words'/>","AttributeValueType")]
    [TestCase("<!ATTLIST r a NMTOKENS #IMPLIED>","<r a=' one  two '/>",null)]
    [TestCase("<!ATTLIST r a NMTOKENS #IMPLIED>","<r a=''/>","AttributeValueType")]
    [TestCase("<!ATTLIST r a (one|two) #IMPLIED>","<r a='two'/>",null)]
    [TestCase("<!ATTLIST r a (one|two) #IMPLIED>","<r a='three'/>","Enumeration")]
    [TestCase("<!ATTLIST r id ID #IMPLIED>","<r id='root'/>",null)]
    [TestCase("<!ATTLIST r id ID #IMPLIED>","<r id='7root'/>","AttributeValueType")]
    [TestCase("<!ATTLIST item id ID #IMPLIED>","<r><item id='first'/><item id='second'/></r>",null)]
    [TestCase("<!ATTLIST item id ID #IMPLIED>","<r><item id='same'/><item id='same'/></r>","ID")]
    [TestCase("<!ATTLIST r id ID #IMPLIED other ID #IMPLIED>","<r/>","OneIDperElementType")]
    [TestCase("<!ATTLIST r id ID 'root'>","<r/>","IDAttributeDefault")]
    [TestCase("<!ATTLIST r ref IDREF #IMPLIED><!ATTLIST item id ID #IMPLIED>","<r ref='later'><item id='later'/></r>",null)]
    [TestCase("<!ATTLIST r ref IDREF #IMPLIED>","<r ref='absent'/>","IDREF")]
    [TestCase("<!ATTLIST r refs IDREFS #IMPLIED><!ATTLIST item id ID #IMPLIED>","<r refs='first second'><item id='first'/><item id='second'/></r>",null)]
    [TestCase("<!ATTLIST r refs IDREFS #IMPLIED><!ATTLIST item id ID #IMPLIED>","<r refs='first second'><item id='first'/></r>","IDREF")]
    [TestCase("<!NOTATION image PUBLIC 'image'><!ATTLIST r kind NOTATION (image) #IMPLIED>","<r kind='image'/>",null)]
    [TestCase("<!NOTATION image PUBLIC 'image'><!ATTLIST r kind NOTATION (image) #IMPLIED>","<r kind='other'/>","NotationAttributes")]
    [TestCase("<!ATTLIST r kind NOTATION (image) #IMPLIED>","<r/>","NotationAttributes")]
    [TestCase("<!NOTATION image PUBLIC 'image'><!ATTLIST item kind NOTATION (image) #IMPLIED>","<r/>","NoNotationonEmptyElement")]
    [TestCase("<!NOTATION image PUBLIC 'image'><!ATTLIST r first NOTATION (image) #IMPLIED second NOTATION (image) #IMPLIED>","<r/>","OneNotationPerElementType")]
    public void Ordinary_attributes_enforce_defaults_lexical_types_identity_and_notation(string declarations, string body, string? rule)
    {
        string xml = "<!DOCTYPE r [<!ELEMENT r ANY><!ELEMENT item EMPTY>" + declarations + "]>" + body;
        foreach (bool bytes in new[] { false, true }) AssertVerdict(Validate(xml, bytes), rule);
    }
    [TestCase(Xml10Edition.Fourth,"iso-8859-1",false)]
    [TestCase(Xml10Edition.Fourth,"windows-1252",true)]
    [TestCase(Xml10Edition.Fifth,"iso-8859-1",false)]
    [TestCase(Xml10Edition.Fifth,"windows-1252",true)]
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
                    reader.IsEmptyElement.ShouldBeTrue();
                    reader.AttributeCount.ShouldBe(1);
                    reader.GetAttribute("label").ShouldBe(expected);
                    reader.MoveToAttribute("label").ShouldBeTrue();
                    reader.Value.ShouldBe(expected);
                    reader.IsDefault.ShouldBe(isDefault);
                    reader.MoveToElement().ShouldBeTrue();
                }
                Advance(CoreXmlNodeType.EndElement, "r", 0);
                reader.Read().ShouldBeFalse();
                reader.EOF.ShouldBeTrue(); reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
                reader.Close(); input.Disposals.ShouldBe(0); input.CanRead.ShouldBeTrue();

                void Advance(CoreXmlNodeType type, string name, int depth)
                {
                    reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(type);
                    reader.Name.ShouldBe(name); reader.Depth.ShouldBe(depth);
                }
            }
            using var validationInput = new BorrowedStream(document, chunk, seekable: false);
            var result = options.ValidateInternalDtd(validationInput);
            AssertVerdict(result, null);
            result.IsEntityUseComplete.ShouldBeTrue(); result.IsElementContentWhitespaceComplete.ShouldBeTrue();
            result.EntityUses.ShouldBeEmpty(); result.ElementContentWhitespace.ShouldBeEmpty();
            validationInput.Disposals.ShouldBe(0); validationInput.CanRead.ShouldBeTrue();
        }
    }
    [TestCase("<!ENTITY asset SYSTEM 'urn:example:first' NDATA image>\n<!NOTATION image PUBLIC 'image'>",null)]
    [TestCase("<!ENTITY asset SYSTEM 'urn:example:first' NDATA absent>","<!ENTITY asset SYSTEM 'urn:example:first'")]
    [TestCase("<!ENTITY asset 'ordinary'>\n<!ENTITY asset SYSTEM 'urn:example:second' NDATA absent>","<!ENTITY asset SYSTEM 'urn:example:second'")]
    [TestCase("<!ENTITY asset SYSTEM 'urn:example:first' NDATA image>\n<!ENTITY asset SYSTEM 'urn:example:second' NDATA absent>\n<!NOTATION image PUBLIC 'image'>","<!ENTITY asset SYSTEM 'urn:example:second'")]
    [TestCase("<!ENTITY asset SYSTEM 'urn:example:first' NDATA absent>\n<!ENTITY asset SYSTEM 'urn:example:second' NDATA other>","<!ENTITY asset SYSTEM 'urn:example:first'")]
    [TestCase("<!ENTITY asset SYSTEM 'urn:example:first' NDATA image>\n<!ENTITY asset SYSTEM 'urn:example:second' NDATA graphic>\n<!NOTATION graphic PUBLIC 'graphic'><!NOTATION image PUBLIC 'image'>",null)]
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
                        (index >= 0).ShouldBeTrue();
                        result.LineNumber.ShouldBe(xml[..index].Count(c => c == '\n') + 1);
                        result.LinePosition.ShouldBe(index - xml.LastIndexOf('\n', index));
                    }
                }
    }
    [TestCase("<!ENTITY asset SYSTEM 'urn:example:asset' NDATA image>","<!ATTLIST r a ENTITY #IMPLIED>","<r a='asset'/>",null)]
    [TestCase("","<!ATTLIST r a ENTITY #IMPLIED>","<r a='absent'/>","EntityName")]
    [TestCase("<!ENTITY asset 'ordinary'>","<!ATTLIST r a ENTITY #IMPLIED>","<r a='asset'/>","EntityName")]
    [TestCase("<!ENTITY asset SYSTEM 'urn:example:asset' NDATA image><!ENTITY second SYSTEM 'urn:example:second' NDATA image>","<!ATTLIST r a ENTITIES #IMPLIED>","<r a=' asset  second '/>",null)]
    [TestCase("<!ENTITY asset SYSTEM 'urn:example:asset' NDATA image>","<!ATTLIST r a ENTITIES #IMPLIED>","<r a='asset absent'/>","EntityName")]
    [TestCase("<!ENTITY asset 'ordinary'><!ENTITY asset SYSTEM 'urn:example:asset' NDATA image>","<!ATTLIST r a ENTITY #IMPLIED>","<r a='asset'/>","EntityName")]
    [TestCase("<!ENTITY asset SYSTEM 'urn:example:asset' NDATA image><!ENTITY asset 'ordinary'>","<!ATTLIST r a ENTITY #IMPLIED>","<r a='asset'/>",null)]
    [TestCase("<!ENTITY asset SYSTEM 'urn:example:asset' NDATA image>","<!ATTLIST r a ENTITY 'asset'>","<r/>",null)]
    [TestCase("","<!ATTLIST r a ENTITY 'absent'>","<r/>","EntityName")]
    [TestCase("","<!ATTLIST unused a ENTITIES 'absent other'>","<r/>",null)]
    public void Entity_name_checks_actual_values_against_effective_unparsed_bindings(string entities, string attributes, string body, string? rule)
    {
        string xml = "<!DOCTYPE r [<!ELEMENT r EMPTY><!ELEMENT unused EMPTY><!NOTATION image PUBLIC 'image'>" +
            entities + attributes + "]>" + body;
        foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
            foreach (bool bytes in new[] { false, true })
                foreach (int chunk in new[] { int.MaxValue, 1 })
                    AssertVerdict(Validate(xml, bytes, chunk, edition), rule);
    }

    [Test]
    public void Losing_notation_observation_uses_existing_evidence_ceiling()
    {
        var exact = new CoreXml.Internal.Reader.DtdValidationEvidence();
        exact.Reserve(CoreXml.Internal.Reader.DtdValidationEvidence.Limit - 2).ShouldBeTrue();
        exact.ObserveLosingNotationReference("n", default);
        exact.IsComplete.ShouldBeTrue(); (exact.LosingNotationReferences).ShouldHaveSingleItem();
        exact.ObserveLosingNotationReference("m", default);
        exact.IsComplete.ShouldBeFalse(); (exact.LosingNotationReferences).ShouldHaveSingleItem();

        var shortEvidence = new CoreXml.Internal.Reader.DtdValidationEvidence();
        shortEvidence.Reserve(CoreXml.Internal.Reader.DtdValidationEvidence.Limit - 1).ShouldBeTrue();
        shortEvidence.ObserveLosingNotationReference("n", default);
        shortEvidence.IsComplete.ShouldBeFalse(); shortEvidence.LosingNotationReferences.ShouldBeEmpty();
    }
    [TestCase("ENTITY 'ordinary'",null)]
    [TestCase("ENTITY 'two words'","AttributeValueType")]
    [TestCase("ENTITIES 'one two'",null)]
    [TestCase("ENTITIES '7wrong'","AttributeValueType")]
    [TestCase("NMTOKEN '7token'",null)]
    [TestCase("NMTOKEN 'two words'","AttributeValueType")]
    [TestCase("IDREF 'ordinary'",null)]
    [TestCase("IDREF '7wrong'","AttributeValueType")]
    public void E9_unused_defaults_require_lexical_syntax_not_effective_identity_binding(string declaration, string? rule)
    {
        string xml = "<!DOCTYPE r [<!ELEMENT r EMPTY><!ELEMENT unused EMPTY><!ATTLIST unused a " + declaration + ">]><r/>";
        foreach (bool bytes in new[] { false, true }) AssertVerdict(Validate(xml, bytes), rule);
    }
    [TestCase("<r/>",null)]
    [TestCase("<?xml version='1.0' standalone='no'?><r/>",false)]
    [TestCase("<?xml version='1.0' standalone='yes'?><r/>",true)]
    public void No_doctype_is_incomplete_even_after_clean_EOF(string xml, bool? standalone)
    {
        foreach (bool bytes in new[] { false, true })
        {
            var result = Validate(xml, bytes);
            result.Validity.ShouldBe(XmlDtdValidity.Incomplete);
            result.ReachedEndOfFile.ShouldBeTrue(); result.IsComplete.ShouldBeFalse();
            result.DocumentTypeName.ShouldBeNull(); result.Standalone.ShouldBe(standalone);
            AssertNoDiagnostic(result);
        }
    }
    [TestCase(false)] [TestCase(true)]
    public void Validation_retains_standalone_and_works_with_representative_capped_input(bool bytes)
    {
        const string xml = "<?xml version='1.0' standalone='yes'?><!DOCTYPE r [<!ELEMENT r (item+)><!ELEMENT item EMPTY><!ATTLIST item id ID #REQUIRED>]><r>\n<item id='first'/><item id='second'/></r>";
        var result = Validate(xml, bytes, 1);
        AssertVerdict(result, null); result.Standalone.ShouldBe(true);
    }
    [TestCase("<!ENTITY % empty ''>%empty;","<r><item id='target'/></r>",null)]
    [TestCase("<!ENTITY % unused '<!ELEMENT other EMPTY>'><!ENTITY % empty ''>%empty;","<r><item id='target'/></r>",null)]
    [TestCase("<!ENTITY % empty ''><!ENTITY % empty '<!ELEMENT other EMPTY>'>%empty;","<r><item id='target'/></r>",null)]
    [TestCase("<!ENTITY % empty ''>%empty;","<r><item/></r>","RequiredAttribute")]
    [TestCase("<!ENTITY % empty ''>%empty;","<r ref='target'><item id='target'/></r>",null)]
    [TestCase("<!ENTITY % empty ''>%empty;","<r ref='missing'><item id='target'/></r>","IDREF")]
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
                    result.Standalone.ShouldBe(true);
                }
    }
    [TestCase("","<!ELEMENT r EMPTY>","","<r/>",null)]
    [TestCase("<!ELEMENT item EMPTY>","<!ELEMENT r (item)>","","<r><item/></r>",null)]
    [TestCase("<!ELEMENT item EMPTY>","<!ELEMENT r (item)>","","<r> <item/></r>","StandaloneDocumentDeclaration")]
    [TestCase("<!ELEMENT r (item)>","<!ELEMENT item EMPTY>","","<r> <item/></r>",null)]
    [TestCase("<!ELEMENT r EMPTY>","<!ATTLIST r a NMTOKENS #IMPLIED>","","<r a='one two'/>",null)]
    [TestCase("<!ELEMENT r EMPTY>","<!ATTLIST r a NMTOKENS #IMPLIED>","","<r a=' one  two '/>","StandaloneDocumentDeclaration")]
    [TestCase("<!ELEMENT r EMPTY>","<!ATTLIST r a NMTOKENS #IMPLIED>","","<r a='one\ttwo'/>",null)]
    [TestCase("<!ELEMENT r EMPTY>","<!ATTLIST r a NMTOKENS #IMPLIED>","","<r a='one&#x20;two'/>",null)]
    [TestCase("<!ELEMENT r EMPTY>","<!ATTLIST r a NMTOKENS #IMPLIED>","","<r a='one&#x20;&#x20;two'/>","StandaloneDocumentDeclaration")]
    [TestCase("<!ELEMENT r EMPTY><!ENTITY words 'one two'>","<!ATTLIST r a NMTOKENS #IMPLIED>","","<r a='&words;'/>",null)]
    [TestCase("<!ELEMENT r EMPTY><!ENTITY words ' one two '>","<!ATTLIST r a NMTOKENS #IMPLIED>","","<r a='&words;'/>","StandaloneDocumentDeclaration")]
    [TestCase("<!ELEMENT r EMPTY>","<!ATTLIST r a CDATA \"value\">","","<r/>","StandaloneDocumentDeclaration")]
    [TestCase("<!ELEMENT r EMPTY>","<!ATTLIST r a CDATA \"value\">","","<r a='value'/>",null)]
    [TestCase("<!ELEMENT r EMPTY>","<!ATTLIST r a CDATA #IMPLIED>","","<r a=' one  two '/>",null)]
    [TestCase("<!ELEMENT r EMPTY><!ATTLIST r a CDATA #IMPLIED>","<!ATTLIST r a NMTOKENS #IMPLIED b CDATA #IMPLIED>","","<r a=' one  two '/>",null)]
    [TestCase("<!ELEMENT r EMPTY>","<!ATTLIST r a NMTOKENS #IMPLIED>","<!ATTLIST r a CDATA #IMPLIED>","<r a=' one  two '/>","StandaloneDocumentDeclaration")]
    [TestCase("<!ELEMENT r EMPTY><!ELEMENT unused EMPTY>","<!ATTLIST unused a CDATA \"value\">","","<r/>",null)]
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
                        result.Standalone.ShouldBe(standalone);
                    }
        }
    }
    [TestCase("<!ELEMENT r EMPTY><!ENTITY % p '<!ENTITY word \"hello\">'>%p;","<r/>",null)]
    [TestCase("<!ENTITY word 'first'><!ENTITY % p '<!ELEMENT r (#PCDATA)><!ENTITY word \"later\">'>%p;","<r>&word;</r>",null)]
    [TestCase("<!ELEMENT r (item)><!ELEMENT item EMPTY><!ATTLIST r ref IDREF #IMPLIED><!ATTLIST item id ID #REQUIRED><!ENTITY % p '<!ENTITY word \"hello\">'>%p;","<r ref='target'><item id='target'/></r>",null)]
    [TestCase("<!ELEMENT r (item)><!ELEMENT item EMPTY><!ATTLIST r ref IDREF #IMPLIED><!ATTLIST item id ID #REQUIRED><!ENTITY % p '<!ENTITY word \"hello\">'>%p;","<r ref='missing'><item id='target'/></r>","IDREF")]
    public void Standalone_unused_PE_origin_general_bindings_preserve_complete_validity(string subset, string body, string? rule)
    {
        string xml = "<?xml version='1.0' standalone='yes'?><!DOCTYPE r [" + subset + "]>" + body;
        foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
            foreach (bool bytes in new[] { false, true })
                foreach (int chunk in new[] { int.MaxValue, 1 })
                {
                    var result = Validate(xml, bytes, chunk, edition);
                    AssertVerdict(result, rule);
                    result.Standalone.ShouldBe(true);
                }
    }
    [TestCase(false)] [TestCase(true)]
    public void Definite_validity_diagnostic_retains_the_actual_root_location_and_still_reaches_EOF(bool bytes)
    {
        const string xml = "<!DOCTYPE r [<!ELEMENT r EMPTY><!ELEMENT s EMPTY>]>\n<s/>";
        var result = Validate(xml, bytes);
        AssertVerdict(result, "RootElementType");
        result.Standalone.ShouldBeNull();
        result.LineNumber.ShouldBe(2); result.LinePosition.ShouldBe(1);
    }
    [TestCase("<!DOCTYPE r [<!ELEMENT r EMPTY>]><r>")]
    [TestCase("<!DOCTYPE r [<!ELEMENT r EMPTY>]><r></s>")]
    [TestCase("<!DOCTYPE r [<!ELEMENT r EMPTY>]><r/><s/>")]
    public void Syntax_failures_throw_instead_of_returning_validity(string xml)
    {
        foreach (bool bytes in new[] { false, true })
        {
            var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Validate(xml, bytes));
            error.ShouldBeOfType<XmlProcessingException>();
            (error.LineNumber > 0).ShouldBeTrue(); (error.LinePosition > 0).ShouldBeTrue();
        }
    }
    [TestCase(false,false)] [TestCase(false,true)]
    [TestCase(true,false)] [TestCase(true,true)]
    public void Unsupported_validation_configuration_rejects_before_input(bool bytes, bool native)
    {
        using var text = new BorrowedText("<r/>");
        using var stream = new BorrowedStream(Encoding.UTF8.GetBytes("<r/>"));
        // Legacy method/argument/row identities remain; native selected the now-removed reader API.
        // Its prior native refusal is retired by the API break, not a validation fallback.
        var options = new XmlSerializerOptions { AllowDtd = native };
        if (!native)
        {
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() =>
            {
                if (bytes) options.ValidateInternalDtd(stream); else options.ValidateInternalDtd(text);
            });
            text.Reads.ShouldBe(0); stream.Reads.ShouldBe(0);
        }
        else
        {
            var result = bytes ? options.ValidateInternalDtd(stream) : options.ValidateInternalDtd(text);
            result.Validity.ShouldBe(XmlDtdValidity.Incomplete);
            result.ReachedEndOfFile.ShouldBeTrue(); result.IsComplete.ShouldBeFalse();
            result.DocumentTypeName.ShouldBeNull(); result.Standalone.ShouldBeNull();
            AssertNoDiagnostic(result);
            (bytes ? stream.Reads > 0 : text.Reads > 0).ShouldBeTrue();
            (bytes ? text.Reads : stream.Reads).ShouldBe(0);
            if (bytes) stream.ReadByte().ShouldBe(-1); else text.Peek().ShouldBe(-1);
        }
        options.IsReadOnly.ShouldBeTrue();
        text.Disposals.ShouldBe(0); stream.Disposals.ShouldBe(0);
        stream.CanRead.ShouldBeTrue();
    }

    [CorpusFact, Category("Corpus")]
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
                if (rule is not null) result.IsElementContentWhitespaceComplete.ShouldBeFalse();
                string.IsNullOrEmpty(result.DocumentTypeName).ShouldBeFalse();
                stream.Disposals.ShouldBe(0); text.Disposals.ShouldBe(0);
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
            options.IsReadOnly.ShouldBeTrue();
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.AllowDtd = false);
            stream.Disposals.ShouldBe(0); text.Disposals.ShouldBe(0);
            if (bytes) stream.CanRead.ShouldBeTrue(); else _ = text.Peek();
        }
    }

    internal static byte[] ReadOriginal(DtdCasePin pin)
    {
        pin.Dependencies.ShouldBeEmpty();
        string root = CorpusRepository.CorpusRoot;
        string path = LocalCatalogResolver.CheckedPath(root, new Uri(Path.Combine(root, pin.Input.Path["xmlconf/".Length..])));
        byte[] original = File.ReadAllBytes(path);
        original.Length.ShouldBe(pin.Input.Length);
        Convert.ToHexString(SHA256.HashData(original)).ToLowerInvariant().ShouldBe(pin.Input.Sha256);
        return original;
    }
}

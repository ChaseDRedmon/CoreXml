using System.Text;
using CoreXml.Internal.Reader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// Finite candidate-only witnesses. Existing native oracles and original corpus tests
// remain separate; these cases do not establish backend adoption or full conformance.
public sealed class P3CandidateClosureTests
{
    [TestCase(" \t p:local \r\n","local","urn:p")]
    [TestCase("plain","plain","urn:default")]
    [TestCase("\u037F:名","名","urn:unicode")]
    [TestCase("\U00010000:\U00010001","\U00010001","urn:supplementary")]
    public void Scalar_QName_uses_XML_S_and_fifth_edition_names(string value, string local, string ns)
    {
        foreach (int buffer in new[] { 1, 7, 64 })
        {
            using var reader = Open("<r xmlns='urn:default' xmlns:p='urn:p' xmlns:Ϳ='urn:unicode' xmlns:𐀀='urn:supplementary'><v>" + value + "</v><after/></r>", buffer);
            reader.Read().ShouldBeTrue(); reader.Read().ShouldBeTrue();
            // Exercise the no-explicit-resolver path despite CoreXmlReader's nonnullable annotation.
            reader.ReadElementContentAs(typeof(XmlExpandedName), null!).ShouldBe(new XmlExpandedName(local, ns));
            reader.LocalName.ShouldBe("after");
            reader.NodeType.ShouldBe(CoreXmlNodeType.Element);
        }
    }
    [TestCase("")]
    [TestCase(" \t\r\n")]
    [TestCase(" p:a\tplain\r\n\U00010000:\U00010001 ")]
    public void QName_lists_split_only_XML_S_and_keep_attribute_cursor(string value)
    {
        // Character references preserve the intended separators in an attribute.
        string literal = value.Replace("\t", "&#9;", StringComparison.Ordinal).Replace("\r", "&#13;", StringComparison.Ordinal).Replace("\n", "&#10;", StringComparison.Ordinal);
        using var reader = Open("<r xmlns='urn:default' xmlns:p='urn:p' xmlns:𐀀='urn:supplementary' a='" + literal + "'/>", 1);
        reader.Read().ShouldBeTrue(); reader.MoveToAttribute("a").ShouldBeTrue();
        var names = reader.ReadContentAs(typeof(XmlExpandedName[]), null).ShouldBeOfType<XmlExpandedName[]>();
        if (value.Contains("p:a", StringComparison.Ordinal))
            names.ShouldBe(new[] { new XmlExpandedName("a", "urn:p"), new XmlExpandedName("plain", "urn:default"), new XmlExpandedName("𐀁", "urn:supplementary") });
        else names.ShouldBeEmpty();
        reader.NodeType.ShouldBe(CoreXmlNodeType.Attribute); reader.Name.ShouldBe("a");
        reader.Value.ShouldBe(value);
        reader.MoveToElement().ShouldBeTrue(); reader.Read().ShouldBeFalse();
    }
    [TestCase(":a")]
    [TestCase("p:")]
    [TestCase("p:a:b")]
    [TestCase("a\u00a0b")]
    [TestCase("a\u0085b")]
    public void Lexically_invalid_QNames_never_call_the_resolver(string value)
    {
        using var reader = Open("<r a='" + value + "'/>", 1);
        reader.Read().ShouldBeTrue(); reader.MoveToAttribute("a").ShouldBeTrue();
        var resolver = new Resolver(_ => "urn:unused");
        var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => reader.ReadContentAs(typeof(XmlExpandedName), resolver));
        error.InnerException.ShouldBeOfType<FormatException>(); resolver.Calls.ShouldBeEmpty();
        reader.NodeType.ShouldBe(CoreXmlNodeType.Attribute);
    }
    [TestCase("a\u00a0b")]
    [TestCase("a\u0085b")]
    [TestCase("p:a:b")]
    public void Invalid_late_QName_list_items_stop_before_their_namespace_lookup(string invalid)
    {
        string value = "p:first " + invalid + " p:last";
        using var reader = Open("<r a='" + value + "'/>", 1);
        reader.Read().ShouldBeTrue(); reader.MoveToAttribute("a").ShouldBeTrue();
        var resolver = new Resolver(_ => "urn:explicit");
        var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => reader.ReadContentAs(typeof(XmlExpandedName[]), resolver));
        error.InnerException.ShouldBeOfType<FormatException>();
        NUnit.Framework.Assert.That(resolver.Calls, Is.EqualTo(new[] { "p" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        reader.NodeType.ShouldBe(CoreXmlNodeType.Attribute); reader.Name.ShouldBe("a");
        reader.Value.ShouldBe(value); reader.ReadState.ShouldBe(CoreXmlReadState.Interactive);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Inherited_QName_array_element_conversion_precedes_leaving_its_namespace_scope(bool invalid)
    {
        string value = invalid ? "p:first p:a:b p:last" : "p:first p:last";
        using var reader = Open("<r xmlns:p='urn:parent'><v xmlns:p='urn:child'>" + value + "</v><after/></r>", 1);
        reader.Read().ShouldBeTrue(); reader.Read().ShouldBeTrue();
        if (invalid)
        {
            var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => reader.ReadElementContentAs(typeof(XmlExpandedName[]), null!));
            error.InnerException.ShouldBeOfType<FormatException>();
            reader.NodeType.ShouldBe(CoreXmlNodeType.EndElement); reader.Name.ShouldBe("v");
            reader.LookupNamespace("p").ShouldBe("urn:child");
            reader.ReadState.ShouldBe(CoreXmlReadState.Interactive);
            reader.Read().ShouldBeTrue();
        }
        else
        {
            var names = reader.ReadElementContentAs(typeof(XmlExpandedName[]), null!).ShouldBeOfType<XmlExpandedName[]>();
            names.ShouldBe(new[] { new XmlExpandedName("first", "urn:child"), new XmlExpandedName("last", "urn:child") });
        }
        reader.NodeType.ShouldBe(CoreXmlNodeType.Element); reader.Name.ShouldBe("after");
        reader.LookupNamespace("p").ShouldBe("urn:parent");
    }

    [Test]
    public void Explicit_QName_resolver_is_exclusive_and_list_failure_stops_later_lookups()
    {
        using var reader = Open("<r xmlns:p='urn:reader' a='p:a plain p:b'/>", 1);
        reader.Read().ShouldBeTrue(); reader.MoveToAttribute("a").ShouldBeTrue();
        var resolver = new Resolver(prefix => string.Equals(prefix, "p", StringComparison.Ordinal) ? "urn:explicit" : "");
        var names = reader.ReadContentAs(typeof(XmlExpandedName[]), resolver).ShouldBeOfType<XmlExpandedName[]>();
        names.ShouldBe(new[] { new XmlExpandedName("a", "urn:explicit"), new XmlExpandedName("plain", ""), new XmlExpandedName("b", "urn:explicit") });
        NUnit.Framework.Assert.That(resolver.Calls, Is.EqualTo(new[] { "p", "", "p" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        var missing = new Resolver(_ => null);
        var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => reader.ReadContentAs(typeof(XmlExpandedName[]), missing));
        error.InnerException.ShouldBeOfType<InvalidCastException>(); NUnit.Framework.Assert.That(missing.Calls, Is.EqualTo(new[] { "p" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        reader.Value.ShouldBe("p:a plain p:b");
        var late = new Resolver(prefix => string.Equals(prefix, "p", StringComparison.Ordinal) ? "urn:explicit" : null);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => reader.ReadContentAs(typeof(XmlExpandedName[]), late));
        NUnit.Framework.Assert.That(late.Calls, Is.EqualTo(new[] { "p", "" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); // No lookup for the third item.
    }
    [TestCase("read",false)]
    [TestCase("close",false)]
    [TestCase("attribute",false)]
    [TestCase("chunk",false)]
    [TestCase("nested",false)]
    [TestCase("read",true)]
    public void Resolver_navigation_failure_cannot_be_swallowed_or_replaced(string operation, bool replace)
    {
        using var reader = Open("<r a='p:a p:b'/>", 1);
        reader.Read().ShouldBeTrue(); reader.MoveToAttribute("a").ShouldBeTrue();
        ParserFailure? observed = null;
        var resolver = new Resolver(_ =>
        {
            try
            {
                switch (operation)
                {
                    case "read": reader.Read(); break;
                    case "close": reader.Close(); break;
                    case "attribute": reader.MoveToElement(); break;
                    case "chunk": reader.ReadValueChunk(new char[1], 0, 1); break;
                    default: reader.ReadContentAs(typeof(XmlExpandedName), null); break;
                }
            }
            catch (ParserFailure error) { observed = error; }
            if (replace) throw new IOException("resolver replacement exception");
            return "urn:ignored";
        });
        var failure = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.ReadContentAs(typeof(XmlExpandedName[]), resolver));
        failure.ShouldBeSameAs(observed); failure.Code.ShouldBe(ParserErrorCode.ReentrantOperation);
        resolver.Calls.ShouldHaveSingleItem(); reader.ReadState.ShouldBe(CoreXmlReadState.Error); reader.Read().ShouldBeFalse();
    }
    [TestCase("CDATA","  a  b  ")]
    [TestCase("NMTOKENS","a b")]
    public void First_attribute_binding_preserves_normalization_origin_and_segments(string type, string expected)
    {
        string subset = "<!ENTITY e '  a  b  '><!ATTLIST r a " + type + " '&e;' b CDATA 'second'>" +
            "<!ATTLIST r a (1|two:three) #FIXED 'ignored' c CDATA 'third'>";
        using var reader = Open("<!DOCTYPE r [" + subset + "]><r/>", 1, true);
        reader.Read().ShouldBeTrue();
        var first = reader.Dtd!.Attributes[("r", "a")];
        first.DefaultValue.ShouldBe(expected); first.Origin.IsFromParameterEntity.ShouldBeFalse();
        first.DefaultKind.ShouldBe(DtdDefaultKind.Default);
        reader.Read().ShouldBeTrue(); reader.GetAttribute("a").ShouldBe(expected);
        NUnit.Framework.Assert.That(Enumerable.Range(0, reader.AttributeCount).Select(i => { reader.MoveToAttribute(i); return reader.Name; }), Is.EqualTo(new[] { "a", "b", "c" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        reader.MoveToAttribute("a").ShouldBeTrue(); reader.IsDefault.ShouldBeTrue();
        reader.ReadAttributeValue().ShouldBeTrue(); reader.Value.ShouldBe(expected);
        reader.ReadAttributeValue().ShouldBeFalse(); reader.MoveToElement().ShouldBeTrue(); reader.Read().ShouldBeFalse();
    }
    [TestCase("EMPTY","ANY")]
    [TestCase("(a?,(b|c)+)*","((d,e?)|f)+")]
    [TestCase("(#PCDATA|a)*","(#PCDATA)*")]
    public void Losing_element_models_parse_but_do_not_replace_first_binding(string first, string later)
    {
        string subset = "<!ELEMENT r " + first + "><!ELEMENT r " + later + ">";
        using var input = new Utf16ParserInput(new StringReader(subset), bufferSize: 1);
        var model = new InternalSubsetReader(input).ReadModel();
        var element = (model.Elements).ShouldHaveSingleItem().Value;
        element.ContentModel.ShouldBe(first);
        element.Origin.Location.ShouldBe(new SourceLocation("", 1, 1, 0));
        input.State.ShouldBe(ParserInputState.EndOfInput);
    }
    [TestCase("(a,b|c)")]
    [TestCase("((a,b),())")]
    [TestCase("(a**)")]
    [TestCase("(a|)")]
    public void Losing_element_models_keep_the_same_grammar_errors_as_winners(string model)
    {
        foreach (string prefix in new[] { "", "<!ELEMENT r EMPTY>" })
        {
            using var input = new Utf16ParserInput(new StringReader(prefix + "<!ELEMENT r " + model + ">"), bufferSize: 1);
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(input).ReadModel());
            error.Code.ShouldBe(ParserErrorCode.MalformedSubset); input.State.ShouldBe(ParserInputState.Error);
        }
    }
    [TestCase("SYSTEM ''",null,null,"")]
    [TestCase("PUBLIC ''","","",null)]
    [TestCase("PUBLIC '  A\r\n  B  '","  A\n  B  ","A B",null)]
    [TestCase("PUBLIC \"-'()+,./:=?;!*#@$_%\" 'system'","-'()+,./:=?;!*#@$_%","-'()+,./:=?;!*#@$_%","system")]
    public void Notation_metadata_keeps_literal_and_normalized_PublicId_separate(string identifier, string? literal, string? normalized, string? system)
    {
        using var input = new Utf16ParserInput(new StringReader("<!NOTATION n " + identifier + "><!NOTATION n SYSTEM 'ignored'>"), bufferSize: 1);
        var notation = new InternalSubsetReader(input).ReadModel().Notations["n"];
        notation.PublicId.ShouldBe(literal); notation.NormalizedPublicId.ShouldBe(normalized);
        notation.SystemId.ShouldBe(system); notation.Origin.Location.ShouldBe(new SourceLocation("", 1, 1, 0));
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Entity_metadata_normalizes_only_PublicId_and_retains_first_binding(bool parameter)
    {
        const string declaration = "<!ENTITY e PUBLIC '  A  B  ' ' untouched  system ' >";
        string subset = parameter ? "<!ENTITY % p \"" + declaration + "\">%p;" : declaration;
        using var input = new Utf16ParserInput(new StringReader(subset + "<!ENTITY e 'ignored'>"), bufferSize: 1);
        var entity = new InternalSubsetReader(input).ReadModel().Entities[("e", false)];
        entity.PublicId.ShouldBe("  A  B  "); entity.NormalizedPublicId.ShouldBe("A B");
        entity.SystemId.ShouldBe(" untouched  system "); entity.IsExternal.ShouldBeTrue();
        entity.Origin!.Value.IsFromParameterEntity.ShouldBe(parameter);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Comment_and_PI_capture_and_discard_have_the_same_cursor_and_normalization(bool capture)
    {
        const string subset = "<!--a\r\n𐀀--><?pi a\r\nb??><!ELEMENT r EMPTY>";
        var comments = new List<(string, SourceLocation)>();
        var instructions = new List<(string, string, SourceLocation)>();
        using var input = new Utf16ParserInput(new StringReader(subset), bufferSize: 1);
        var model = new InternalSubsetReader(input,
            capture ? (value, origin) => comments.Add((value, origin)) : null,
            capture ? (target, value, origin) => instructions.Add((target, value, origin)) : null).ReadModel();
        (model.Elements).ShouldHaveSingleItem(); input.Budget.DocumentCharacters.ShouldBe(subset.Length);
        input.State.ShouldBe(ParserInputState.EndOfInput);
        if (capture)
        {
            comments.ShouldHaveSingleItem().ShouldBe(("a\n𐀀", new SourceLocation("", 1, 1, 0)));
            instructions.ShouldHaveSingleItem().ShouldBe(("pi", "a\nb?", new SourceLocation("", 2, 6, 0)));
        }
        else { comments.ShouldBeEmpty(); instructions.ShouldBeEmpty(); }
    }

    [Test]
    public void PI_observer_changes_apply_to_the_next_dispatch_and_raw_subset_stays_complete()
    {
        const string subset = "<?one a?><?two b?><?three c?>";
        using var input = new Utf16ParserInput(new StringReader(subset), bufferSize: 1);
        var calls = new List<string>();
        var lexer = new InternalSubsetReader(input);
        lexer.ProcessingInstructionObserver = (target, _, _) =>
        {
            calls.Add(target);
            lexer.ProcessingInstructionObserver = (next, _, _) => { calls.Add(next); lexer.ProcessingInstructionObserver = null; };
        };
        lexer.ReadModel(); NUnit.Framework.Assert.That(calls, Is.EqualTo(new[] { "one", "two" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        using var reader = Open("<!DOCTYPE r [" + subset + "]><r/>", 1, true);
        reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.DocumentType); reader.Value.ShouldBe(subset);
    }
    [TestCase("default","default","","Whitespace")]
    [TestCase("preserve","preserve","","SignificantWhitespace")]
    [TestCase("preserve","default","","Whitespace")]
    [TestCase("default","preserve","","SignificantWhitespace")]
    [TestCase("preserve","default","x","Text")]
    public void ReadText_preserves_XML_S_value_and_inherited_space(string parent, string child, string text, string kind)
    {
        using var reader = Open("<r xml:space='" + parent + "'><c xml:space=' " + child + " '>&#32;\t" + text + "\r\n </c><after/></r>", 1);
        reader.Read().ShouldBeTrue(); reader.Read().ShouldBeTrue();
        reader.GetAttribute("xml:space").ShouldBe(" " + child + " ");
        reader.XmlSpace.ShouldBe(Enum.Parse<CoreXmlSpace>(child, true));
        reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(Enum.Parse<CoreXmlNodeType>(kind));
        reader.Value.ShouldBe(" \t" + text + "\n ");
        reader.Read().ShouldBeTrue(); reader.Read().ShouldBeTrue(); reader.Name.ShouldBe("after");
        reader.XmlSpace.ShouldBe(Enum.Parse<CoreXmlSpace>(parent, true));
    }
    [TestCase("Preserve")]
    [TestCase("other")]
    [TestCase("\u00a0preserve")]
    public void Invalid_xml_space_is_an_optional_report_not_a_generic_syntax_failure(string value)
    {
        string xml = "<r xml:space='" + value + "'/>";
        using var reader = Open(xml, 1);
        var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.Read());
        error.Code.ShouldBe(ParserErrorCode.InvalidXmlSpace);
        error.Location.Column.ShouldBe(xml.Length + 1); // Current scanner cursor, not an attribute-origin claim.
        reader.ReadState.ShouldBe(CoreXmlReadState.Error); reader.Read().ShouldBeFalse();
        using var ordinary = Open("<r xml:Space='" + value + "'/>", 1);
        ordinary.Read().ShouldBeTrue(); ordinary.GetAttribute("xml:Space").ShouldBe(value); ordinary.XmlSpace.ShouldBe(CoreXmlSpace.None);
    }
    [TestCase("<r><!DOCTYPE","MalformedDocument")]
    [TestCase("<r/><!DOCTYPE","MalformedDocument")]
    [TestCase("<!DOCTYPE","DtdProhibited")]
    [TestCase("<r><!DOCTYP","TruncatedToken")]
    public void DTD_off_placement_uses_the_complete_keyword_without_reading_a_header(string xml, string code)
    {
        foreach (bool bytes in new[] { false, true })
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            using var text = new StringReader(xml);
            using var reader = bytes ? new Utf16ConformanceXmlReader(stream, bufferSize: 1) : new Utf16ConformanceXmlReader(text, bufferSize: 1);
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => { while (reader.Read()) { } });
            error.Code.ShouldBe(Enum.Parse<ParserErrorCode>(code)); reader.HasExternalSubset.ShouldBeNull(); reader.Dtd.ShouldBeNull();
            reader.ReadState.ShouldBe(CoreXmlReadState.Error); reader.Read().ShouldBeFalse();
        }
    }
    [TestCase("SYSTEM 'id'","ExternalResource",true)]
    [TestCase("PUBLIC '#public' '%23system'","ExternalResource",true)]
    [TestCase("PUBLIC 'id'","MalformedSubset",false)]
    [TestCase("PUBLIC 'id''system'","MalformedSubset",false)]
    [TestCase("SYSTEM 'id' junk","MalformedSubset",false)]
    [TestCase("SYSTEM 'id#fragment'","SystemIdentifierFragment",false)]
    [TestCase("PUBLIC 'bad\tid' 'system'","MalformedSubset",false)]
    public void External_DOCTYPE_header_grammar_is_checked_before_policy_denial(string header, string code, bool complete)
    {
        string xml = "<!DOCTYPE r " + header + "><r/>";
        using var reader = Open(xml, 1, true);
        var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.Read());
        error.Code.ShouldBe(Enum.Parse<ParserErrorCode>(code));
        reader.HasExternalSubset.ShouldBe(complete ? (bool?)true : null);
        reader.Dtd.ShouldBeNull(); reader.NodeType.ShouldBe(CoreXmlNodeType.None);
        if (complete)
            reader.Input.Location.Column.ShouldBe(xml.IndexOf("><r/>", StringComparison.Ordinal) + 1);
        reader.ReadState.ShouldBe(CoreXmlReadState.Error); reader.Read().ShouldBeFalse();
    }
    [TestCase(":n")]
    [TestCase("n:")]
    [TestCase("p:n")]
    public void Namespace_Name_constraints_report_their_exact_context_at_the_colon(string name)
    {
        foreach (var (xml, code) in new[] {
            ("<?" + name + "?><r/>", ParserErrorCode.ColonInProcessingInstructionTarget),
            ("<!DOCTYPE r [<!ENTITY " + name + " 'value'>]><r/>", ParserErrorCode.ColonInDtdDeclarationName),
            ("<!DOCTYPE r [<!ENTITY e SYSTEM 'inert' NDATA " + name + ">]><r/>", ParserErrorCode.ColonInNDataNotationName),
            ("<!DOCTYPE r [<!ATTLIST r a NOTATION (first|" + name + ") #IMPLIED>]><r/>", ParserErrorCode.ColonInNotationAttributeMember),
            ("<r>&" + name + ";</r>", ParserErrorCode.ColonInGeneralEntityReference) })
        {
            using var reader = Open(xml, 1, true);
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => { while (reader.Read()) { } });
            error.Code.ShouldBe(code); error.Location.Column.ShouldBe(xml.IndexOf(':') + 1);
            error.UnresolvedReference.ShouldBeNull(); reader.ReadState.ShouldBe(CoreXmlReadState.Error); reader.Read().ShouldBeFalse();
        }
        // Colons remain legal in the distinct Nmtoken grammar, even in a losing type.
        using var input = new Utf16ParserInput(new StringReader("<!ATTLIST r a CDATA 'first'><!ATTLIST r a (" + name + ") #IMPLIED>"), bufferSize: 1);
        new InternalSubsetReader(input).ReadModel().Attributes[("r", "a")].DefaultValue.ShouldBe("first");
    }

    [Test]
    public void Missing_prior_PE_binding_is_not_a_general_unresolved_reference()
    {
        const string xml = "<!DOCTYPE r [%missing;]><r/>";
        using var reader = Open(xml, 1, true);
        var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.Read());
        error.Code.ShouldBe(ParserErrorCode.MissingPriorParameterEntityBinding);
        // P21.2 (1bf1ad1f) standardized MissingPriorParameterEntityBinding on the parameter-entity token start location (col 15), matching RecursiveEntity and GeneralEntityReference.
        error.Location.Column.ShouldBe(xml.IndexOf('%') + 2);
        error.UnresolvedReference.ShouldBeNull(); reader.UnresolvedReference.ShouldBeNull(); reader.Dtd.ShouldBeNull();
        reader.ReadState.ShouldBe(CoreXmlReadState.Error); reader.Read().ShouldBeFalse();
    }

    private static Utf16ConformanceXmlReader Open(string xml, int buffer, bool dtd = false) => new(new StringReader(xml), dtd, bufferSize: buffer);

    private sealed class Resolver(Func<string, string?> lookup) : ICoreXmlNamespaceResolver
    {
        internal List<string> Calls { get; } = new();
        public string? LookupNamespace(string prefix) { Calls.Add(prefix); return lookup(prefix); }
        public IDictionary<string, string> GetNamespacesInScope(CoreXmlNamespaceScope scope) => throw new NotSupportedException();
        public string? LookupPrefix(string namespaceName) => throw new NotSupportedException();
    }
}

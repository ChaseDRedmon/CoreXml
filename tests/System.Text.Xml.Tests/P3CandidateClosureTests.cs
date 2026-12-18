using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using Xunit;

namespace SystemTextXml.Tests;

// Finite candidate-only witnesses. Existing native oracles and original corpus tests
// remain separate; these cases do not establish backend adoption or full conformance.
public sealed class P3CandidateClosureTests
{
    [Theory]
    [InlineData(" \t p:local \r\n", "local", "urn:p")]
    [InlineData("plain", "plain", "urn:default")]
    [InlineData("\u037F:名", "名", "urn:unicode")]
    [InlineData("\U00010000:\U00010001", "\U00010001", "urn:supplementary")]
    public void Scalar_QName_uses_XML_S_and_fifth_edition_names(string value, string local, string ns)
    {
        foreach (int buffer in new[] { 1, 7, 64 })
        {
            using var reader = Open("<r xmlns='urn:default' xmlns:p='urn:p' xmlns:Ϳ='urn:unicode' xmlns:𐀀='urn:supplementary'><v>" + value + "</v><after/></r>", buffer);
            Assert.True(reader.Read()); Assert.True(reader.Read());
            // Exercise the no-explicit-resolver path despite CoreXmlReader's nonnullable annotation.
            Assert.Equal(new XmlExpandedName(local, ns), reader.ReadElementContentAs(typeof(XmlExpandedName), null!));
            Assert.Equal("after", reader.LocalName);
            Assert.Equal(CoreXmlNodeType.Element, reader.NodeType);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \t\r\n")]
    [InlineData(" p:a\tplain\r\n\U00010000:\U00010001 ")]
    public void QName_lists_split_only_XML_S_and_keep_attribute_cursor(string value)
    {
        // Character references preserve the intended separators in an attribute.
        string literal = value.Replace("\t", "&#9;", StringComparison.Ordinal).Replace("\r", "&#13;", StringComparison.Ordinal).Replace("\n", "&#10;", StringComparison.Ordinal);
        using var reader = Open("<r xmlns='urn:default' xmlns:p='urn:p' xmlns:𐀀='urn:supplementary' a='" + literal + "'/>", 1);
        Assert.True(reader.Read()); Assert.True(reader.MoveToAttribute("a"));
        var names = Assert.IsType<XmlExpandedName[]>(reader.ReadContentAs(typeof(XmlExpandedName[]), null));
        if (value.Contains("p:a", StringComparison.Ordinal))
            Assert.Equal(new[] { new XmlExpandedName("a", "urn:p"), new XmlExpandedName("plain", "urn:default"), new XmlExpandedName("𐀁", "urn:supplementary") }, names);
        else Assert.Empty(names);
        Assert.Equal(CoreXmlNodeType.Attribute, reader.NodeType); Assert.Equal("a", reader.Name);
        Assert.Equal(value, reader.Value);
        Assert.True(reader.MoveToElement()); Assert.False(reader.Read());
    }

    [Theory]
    [InlineData(":a")]
    [InlineData("p:")]
    [InlineData("p:a:b")]
    [InlineData("a\u00a0b")]
    [InlineData("a\u0085b")]
    public void Lexically_invalid_QNames_never_call_the_resolver(string value)
    {
        using var reader = Open("<r a='" + value + "'/>", 1);
        Assert.True(reader.Read()); Assert.True(reader.MoveToAttribute("a"));
        var resolver = new Resolver(_ => "urn:unused");
        var error = Assert.Throws<XmlProcessingException>(() => reader.ReadContentAs(typeof(XmlExpandedName), resolver));
        Assert.IsType<FormatException>(error.InnerException); Assert.Empty(resolver.Calls);
        Assert.Equal(CoreXmlNodeType.Attribute, reader.NodeType);
    }

    [Theory]
    [InlineData("a\u00a0b")]
    [InlineData("a\u0085b")]
    [InlineData("p:a:b")]
    public void Invalid_late_QName_list_items_stop_before_their_namespace_lookup(string invalid)
    {
        string value = "p:first " + invalid + " p:last";
        using var reader = Open("<r a='" + value + "'/>", 1);
        Assert.True(reader.Read()); Assert.True(reader.MoveToAttribute("a"));
        var resolver = new Resolver(_ => "urn:explicit");
        var error = Assert.Throws<XmlProcessingException>(() => reader.ReadContentAs(typeof(XmlExpandedName[]), resolver));
        Assert.IsType<FormatException>(error.InnerException);
        Assert.Equal(new[] { "p" }, resolver.Calls, StringComparer.Ordinal);
        Assert.Equal(CoreXmlNodeType.Attribute, reader.NodeType); Assert.Equal("a", reader.Name);
        Assert.Equal(value, reader.Value); Assert.Equal(CoreXmlReadState.Interactive, reader.ReadState);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Inherited_QName_array_element_conversion_precedes_leaving_its_namespace_scope(bool invalid)
    {
        string value = invalid ? "p:first p:a:b p:last" : "p:first p:last";
        using var reader = Open("<r xmlns:p='urn:parent'><v xmlns:p='urn:child'>" + value + "</v><after/></r>", 1);
        Assert.True(reader.Read()); Assert.True(reader.Read());
        if (invalid)
        {
            var error = Assert.Throws<XmlProcessingException>(() => reader.ReadElementContentAs(typeof(XmlExpandedName[]), null!));
            Assert.IsType<FormatException>(error.InnerException);
            Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType); Assert.Equal("v", reader.Name);
            Assert.Equal("urn:child", reader.LookupNamespace("p"));
            Assert.Equal(CoreXmlReadState.Interactive, reader.ReadState);
            Assert.True(reader.Read());
        }
        else
        {
            var names = Assert.IsType<XmlExpandedName[]>(reader.ReadElementContentAs(typeof(XmlExpandedName[]), null!));
            Assert.Equal(new[] { new XmlExpandedName("first", "urn:child"), new XmlExpandedName("last", "urn:child") }, names);
        }
        Assert.Equal(CoreXmlNodeType.Element, reader.NodeType); Assert.Equal("after", reader.Name);
        Assert.Equal("urn:parent", reader.LookupNamespace("p"));
    }

    [Fact]
    public void Explicit_QName_resolver_is_exclusive_and_list_failure_stops_later_lookups()
    {
        using var reader = Open("<r xmlns:p='urn:reader' a='p:a plain p:b'/>", 1);
        Assert.True(reader.Read()); Assert.True(reader.MoveToAttribute("a"));
        var resolver = new Resolver(prefix => string.Equals(prefix, "p", StringComparison.Ordinal) ? "urn:explicit" : "");
        var names = Assert.IsType<XmlExpandedName[]>(reader.ReadContentAs(typeof(XmlExpandedName[]), resolver));
        Assert.Equal(new[] { new XmlExpandedName("a", "urn:explicit"), new XmlExpandedName("plain", ""), new XmlExpandedName("b", "urn:explicit") }, names);
        Assert.Equal(new[] { "p", "", "p" }, resolver.Calls, StringComparer.Ordinal);
        var missing = new Resolver(_ => null);
        var error = Assert.Throws<XmlProcessingException>(() => reader.ReadContentAs(typeof(XmlExpandedName[]), missing));
        Assert.IsType<InvalidCastException>(error.InnerException); Assert.Equal(new[] { "p" }, missing.Calls, StringComparer.Ordinal);
        Assert.Equal("p:a plain p:b", reader.Value);
        var late = new Resolver(prefix => string.Equals(prefix, "p", StringComparison.Ordinal) ? "urn:explicit" : null);
        Assert.Throws<XmlProcessingException>(() => reader.ReadContentAs(typeof(XmlExpandedName[]), late));
        Assert.Equal(new[] { "p", "" }, late.Calls, StringComparer.Ordinal); // No lookup for the third item.
    }

    [Theory]
    [InlineData("read", false)]
    [InlineData("close", false)]
    [InlineData("attribute", false)]
    [InlineData("chunk", false)]
    [InlineData("nested", false)]
    [InlineData("read", true)]
    public void Resolver_navigation_failure_cannot_be_swallowed_or_replaced(string operation, bool replace)
    {
        using var reader = Open("<r a='p:a p:b'/>", 1);
        Assert.True(reader.Read()); Assert.True(reader.MoveToAttribute("a"));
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
        var failure = Assert.Throws<ParserFailure>(() => reader.ReadContentAs(typeof(XmlExpandedName[]), resolver));
        Assert.Same(observed, failure); Assert.Equal(ParserErrorCode.ReentrantOperation, failure.Code);
        Assert.Single(resolver.Calls); Assert.Equal(CoreXmlReadState.Error, reader.ReadState); Assert.False(reader.Read());
    }

    [Theory]
    [InlineData("CDATA", "  a  b  ")]
    [InlineData("NMTOKENS", "a b")]
    public void First_attribute_binding_preserves_normalization_origin_and_segments(string type, string expected)
    {
        string subset = "<!ENTITY e '  a  b  '><!ATTLIST r a " + type + " '&e;' b CDATA 'second'>" +
            "<!ATTLIST r a (1|two:three) #FIXED 'ignored' c CDATA 'third'>";
        using var reader = Open("<!DOCTYPE r [" + subset + "]><r/>", 1, true);
        Assert.True(reader.Read());
        var first = reader.Dtd!.Attributes[("r", "a")];
        Assert.Equal(expected, first.DefaultValue); Assert.False(first.Origin.IsFromParameterEntity);
        Assert.Equal(DtdDefaultKind.Default, first.DefaultKind);
        Assert.True(reader.Read()); Assert.Equal(expected, reader.GetAttribute("a"));
        Assert.Equal(new[] { "a", "b", "c" }, Enumerable.Range(0, reader.AttributeCount).Select(i => { reader.MoveToAttribute(i); return reader.Name; }), StringComparer.Ordinal);
        Assert.True(reader.MoveToAttribute("a")); Assert.True(reader.IsDefault);
        Assert.True(reader.ReadAttributeValue()); Assert.Equal(expected, reader.Value);
        Assert.False(reader.ReadAttributeValue()); Assert.True(reader.MoveToElement()); Assert.False(reader.Read());
    }

    [Theory]
    [InlineData("EMPTY", "ANY")]
    [InlineData("(a?,(b|c)+)*", "((d,e?)|f)+")]
    [InlineData("(#PCDATA|a)*", "(#PCDATA)*")]
    public void Losing_element_models_parse_but_do_not_replace_first_binding(string first, string later)
    {
        string subset = "<!ELEMENT r " + first + "><!ELEMENT r " + later + ">";
        using var input = new ParserInput(new StringReader(subset), bufferSize: 1);
        var model = new InternalSubsetReader(input).ReadModel();
        var element = Assert.Single(model.Elements).Value;
        Assert.Equal(first, element.ContentModel);
        Assert.Equal(new SourceLocation("", 1, 1, 0), element.Origin.Location);
        Assert.Equal(ParserInputState.EndOfInput, input.State);
    }

    [Theory]
    [InlineData("(a,b|c)")]
    [InlineData("((a,b),())")]
    [InlineData("(a**)")]
    [InlineData("(a|)")]
    public void Losing_element_models_keep_the_same_grammar_errors_as_winners(string model)
    {
        foreach (string prefix in new[] { "", "<!ELEMENT r EMPTY>" })
        {
            using var input = new ParserInput(new StringReader(prefix + "<!ELEMENT r " + model + ">"), bufferSize: 1);
            var error = Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadModel());
            Assert.Equal(ParserErrorCode.MalformedSubset, error.Code); Assert.Equal(ParserInputState.Error, input.State);
        }
    }

    [Theory]
    [InlineData("SYSTEM ''", null, null, "")]
    [InlineData("PUBLIC ''", "", "", null)]
    [InlineData("PUBLIC '  A\r\n  B  '", "  A\n  B  ", "A B", null)]
    [InlineData("PUBLIC \"-'()+,./:=?;!*#@$_%\" 'system'", "-'()+,./:=?;!*#@$_%", "-'()+,./:=?;!*#@$_%", "system")]
    public void Notation_metadata_keeps_literal_and_normalized_PublicId_separate(string identifier, string? literal, string? normalized, string? system)
    {
        using var input = new ParserInput(new StringReader("<!NOTATION n " + identifier + "><!NOTATION n SYSTEM 'ignored'>"), bufferSize: 1);
        var notation = new InternalSubsetReader(input).ReadModel().Notations["n"];
        Assert.Equal(literal, notation.PublicId); Assert.Equal(normalized, notation.NormalizedPublicId);
        Assert.Equal(system, notation.SystemId); Assert.Equal(new SourceLocation("", 1, 1, 0), notation.Origin.Location);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Entity_metadata_normalizes_only_PublicId_and_retains_first_binding(bool parameter)
    {
        const string declaration = "<!ENTITY e PUBLIC '  A  B  ' ' untouched  system ' >";
        string subset = parameter ? "<!ENTITY % p \"" + declaration + "\">%p;" : declaration;
        using var input = new ParserInput(new StringReader(subset + "<!ENTITY e 'ignored'>"), bufferSize: 1);
        var entity = new InternalSubsetReader(input).ReadModel().Entities[("e", false)];
        Assert.Equal("  A  B  ", entity.PublicId); Assert.Equal("A B", entity.NormalizedPublicId);
        Assert.Equal(" untouched  system ", entity.SystemId); Assert.True(entity.IsExternal);
        Assert.Equal(parameter, entity.Origin!.Value.IsFromParameterEntity);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Comment_and_PI_capture_and_discard_have_the_same_cursor_and_normalization(bool capture)
    {
        const string subset = "<!--a\r\n𐀀--><?pi a\r\nb??><!ELEMENT r EMPTY>";
        var comments = new List<(string, SourceLocation)>();
        var instructions = new List<(string, string, SourceLocation)>();
        using var input = new ParserInput(new StringReader(subset), bufferSize: 1);
        var model = new InternalSubsetReader(input,
            capture ? (value, origin) => comments.Add((value, origin)) : null,
            capture ? (target, value, origin) => instructions.Add((target, value, origin)) : null).ReadModel();
        Assert.Single(model.Elements); Assert.Equal(subset.Length, input.Budget.DocumentCharacters);
        Assert.Equal(ParserInputState.EndOfInput, input.State);
        if (capture)
        {
            Assert.Equal(("a\n𐀀", new SourceLocation("", 1, 1, 0)), Assert.Single(comments));
            Assert.Equal(("pi", "a\nb?", new SourceLocation("", 2, 6, 0)), Assert.Single(instructions));
        }
        else { Assert.Empty(comments); Assert.Empty(instructions); }
    }

    [Fact]
    public void PI_observer_changes_apply_to_the_next_dispatch_and_raw_subset_stays_complete()
    {
        const string subset = "<?one a?><?two b?><?three c?>";
        using var input = new ParserInput(new StringReader(subset), bufferSize: 1);
        var calls = new List<string>();
        var lexer = new InternalSubsetReader(input);
        lexer.ProcessingInstructionObserver = (target, _, _) =>
        {
            calls.Add(target);
            lexer.ProcessingInstructionObserver = (next, _, _) => { calls.Add(next); lexer.ProcessingInstructionObserver = null; };
        };
        lexer.ReadModel(); Assert.Equal(new[] { "one", "two" }, calls, StringComparer.Ordinal);
        using var reader = Open("<!DOCTYPE r [" + subset + "]><r/>", 1, true);
        Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.DocumentType, reader.NodeType); Assert.Equal(subset, reader.Value);
    }

    [Theory]
    [InlineData("default", "default", "", "Whitespace")]
    [InlineData("preserve", "preserve", "", "SignificantWhitespace")]
    [InlineData("preserve", "default", "", "Whitespace")]
    [InlineData("default", "preserve", "", "SignificantWhitespace")]
    [InlineData("preserve", "default", "x", "Text")]
    public void ReadText_preserves_XML_S_value_and_inherited_space(string parent, string child, string text, string kind)
    {
        using var reader = Open("<r xml:space='" + parent + "'><c xml:space=' " + child + " '>&#32;\t" + text + "\r\n </c><after/></r>", 1);
        Assert.True(reader.Read()); Assert.True(reader.Read());
        Assert.Equal(" " + child + " ", reader.GetAttribute("xml:space"));
        Assert.Equal(Enum.Parse<CoreXmlSpace>(child, true), reader.XmlSpace);
        Assert.True(reader.Read()); Assert.Equal(Enum.Parse<CoreXmlNodeType>(kind), reader.NodeType);
        Assert.Equal(" \t" + text + "\n ", reader.Value);
        Assert.True(reader.Read()); Assert.True(reader.Read()); Assert.Equal("after", reader.Name);
        Assert.Equal(Enum.Parse<CoreXmlSpace>(parent, true), reader.XmlSpace);
    }

    [Theory]
    [InlineData("Preserve")]
    [InlineData("other")]
    [InlineData("\u00a0preserve")]
    public void Invalid_xml_space_is_an_optional_report_not_a_generic_syntax_failure(string value)
    {
        string xml = "<r xml:space='" + value + "'/>";
        using var reader = Open(xml, 1);
        var error = Assert.Throws<ParserFailure>(() => reader.Read());
        Assert.Equal(ParserErrorCode.InvalidXmlSpace, error.Code);
        Assert.Equal(xml.Length + 1, error.Location.Column); // Current scanner cursor, not an attribute-origin claim.
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState); Assert.False(reader.Read());
        using var ordinary = Open("<r xml:Space='" + value + "'/>", 1);
        Assert.True(ordinary.Read()); Assert.Equal(value, ordinary.GetAttribute("xml:Space")); Assert.Equal(CoreXmlSpace.None, ordinary.XmlSpace);
    }

    [Theory]
    [InlineData("<r><!DOCTYPE", "MalformedDocument")]
    [InlineData("<r/><!DOCTYPE", "MalformedDocument")]
    [InlineData("<!DOCTYPE", "DtdProhibited")]
    [InlineData("<r><!DOCTYP", "TruncatedToken")]
    public void DTD_off_placement_uses_the_complete_keyword_without_reading_a_header(string xml, string code)
    {
        foreach (bool bytes in new[] { false, true })
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            using var text = new StringReader(xml);
            using var reader = bytes ? new StandardXmlReader(stream, bufferSize: 1) : new StandardXmlReader(text, bufferSize: 1);
            var error = Assert.Throws<ParserFailure>(() => { while (reader.Read()) { } });
            Assert.Equal(Enum.Parse<ParserErrorCode>(code), error.Code); Assert.Null(reader.HasExternalSubset); Assert.Null(reader.Dtd);
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState); Assert.False(reader.Read());
        }
    }

    [Theory]
    [InlineData("SYSTEM 'id'", "ExternalResource", true)]
    [InlineData("PUBLIC '#public' '%23system'", "ExternalResource", true)]
    [InlineData("PUBLIC 'id'", "MalformedSubset", false)]
    [InlineData("PUBLIC 'id''system'", "MalformedSubset", false)]
    [InlineData("SYSTEM 'id' junk", "MalformedSubset", false)]
    [InlineData("SYSTEM 'id#fragment'", "SystemIdentifierFragment", false)]
    [InlineData("PUBLIC 'bad\tid' 'system'", "MalformedSubset", false)]
    public void External_DOCTYPE_header_grammar_is_checked_before_policy_denial(string header, string code, bool complete)
    {
        string xml = "<!DOCTYPE r " + header + "><r/>";
        using var reader = Open(xml, 1, true);
        var error = Assert.Throws<ParserFailure>(() => reader.Read());
        Assert.Equal(Enum.Parse<ParserErrorCode>(code), error.Code);
        Assert.Equal(complete ? (bool?)true : null, reader.HasExternalSubset);
        Assert.Null(reader.Dtd); Assert.Equal(CoreXmlNodeType.None, reader.NodeType);
        if (complete)
            Assert.Equal(xml.IndexOf("><r/>", StringComparison.Ordinal) + 1, reader.Input.Location.Column);
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState); Assert.False(reader.Read());
    }

    [Theory]
    [InlineData(":n")]
    [InlineData("n:")]
    [InlineData("p:n")]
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
            var error = Assert.Throws<ParserFailure>(() => { while (reader.Read()) { } });
            Assert.Equal(code, error.Code); Assert.Equal(xml.IndexOf(':') + 1, error.Location.Column);
            Assert.Null(error.UnresolvedReference); Assert.Equal(CoreXmlReadState.Error, reader.ReadState); Assert.False(reader.Read());
        }
        // Colons remain legal in the distinct Nmtoken grammar, even in a losing type.
        using var input = new ParserInput(new StringReader("<!ATTLIST r a CDATA 'first'><!ATTLIST r a (" + name + ") #IMPLIED>"), bufferSize: 1);
        Assert.Equal("first", new InternalSubsetReader(input).ReadModel().Attributes[("r", "a")].DefaultValue);
    }

    [Fact]
    public void Missing_prior_PE_binding_is_not_a_general_unresolved_reference()
    {
        const string xml = "<!DOCTYPE r [%missing;]><r/>";
        using var reader = Open(xml, 1, true);
        var error = Assert.Throws<ParserFailure>(() => reader.Read());
        Assert.Equal(ParserErrorCode.MissingPriorParameterEntityBinding, error.Code);
        // P21.2 (1bf1ad1f) standardized MissingPriorParameterEntityBinding on the parameter-entity token start location (col 15), matching RecursiveEntity and GeneralEntityReference.
        Assert.Equal(xml.IndexOf('%') + 2, error.Location.Column);
        Assert.Null(error.UnresolvedReference); Assert.Null(reader.UnresolvedReference); Assert.Null(reader.Dtd);
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState); Assert.False(reader.Read());
    }

    private static StandardXmlReader Open(string xml, int buffer, bool dtd = false) => new(new StringReader(xml), dtd, bufferSize: buffer);

    private sealed class Resolver(Func<string, string?> lookup) : ICoreXmlNamespaceResolver
    {
        internal List<string> Calls { get; } = new();
        public string? LookupNamespace(string prefix) { Calls.Add(prefix); return lookup(prefix); }
        public IDictionary<string, string> GetNamespacesInScope(CoreXmlNamespaceScope scope) => throw new NotSupportedException();
        public string? LookupPrefix(string namespaceName) => throw new NotSupportedException();
    }
}

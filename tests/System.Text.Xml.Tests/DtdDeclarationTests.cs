using System.Net;
using System.Text.Xml.Internal.Reader;
using System.Xml;
using Xunit;
using RecordingReader = SystemTextXml.Tests.CandidateReaderTests.RecordingReader;

namespace SystemTextXml.Tests;

public sealed class DtdDeclarationTests
{
    [Theory]
    [InlineData("EMPTY", "Empty", "EMPTY")]
    [InlineData("ANY", "Any", "ANY")]
    [InlineData("(#PCDATA)", "Mixed", "(#PCDATA)")]
    [InlineData("( #PCDATA )*", "Mixed", "(#PCDATA)*")]
    [InlineData("( #PCDATA | p:a | b )*", "Mixed", "(#PCDATA|p:a|b)*")]
    [InlineData("(#PCDATA|a|a)*", "Mixed", "(#PCDATA|a|a)*")]
    [InlineData("(a)", "Children", "(a)")]
    [InlineData("( a ?)", "Malformed", "")]
    [InlineData("( a? )", "Children", "(a?)")]
    [InlineData("(a,b*)+", "Children", "(a,b*)+")]
    [InlineData("(a|b)?", "Children", "(a|b)?")]
    [InlineData("(a?, (b | c)+)*", "Children", "(a?,(b|c)+)*")]
    [InlineData("(((p:a)))", "Children", "(((p:a)))")]
    [InlineData("(a|a)", "Children", "(a|a)")]
    [InlineData("(a*,a)", "Children", "(a*,a)")]
    public void Content_models_preserve_tokens_without_claiming_validity(string content, string kind, string tokens)
    {
        if (string.Equals(kind, "Malformed", StringComparison.Ordinal)) { Reject("<!ELEMENT r " + content + ">", "MalformedSubset"); return; }
        foreach (int buffer in new[] { 1, 2, 3, 7, 64 })
        {
            var element = Parse("<!ELEMENT p:r " + content + ">", buffer).Elements["p:r"];
            Assert.Equal(Enum.Parse<DtdContentKind>(kind), element.ContentKind);
            Assert.Equal(tokens, element.ContentModel);
            Assert.Equal(new SourceLocation("subset", 1, 1, 0), element.Origin.Location);
            Assert.False(element.Origin.IsExternalMarkupDeclaration);
        }
    }

    [Theory]
    [InlineData("()")]
    [InlineData("(a|)")]
    [InlineData("(a,)")]
    [InlineData("(|a)")]
    [InlineData("(a,b|c)")]
    [InlineData("(a|b,c)")]
    [InlineData("(#PCDATA|a)")]
    [InlineData("(#PCDATA)+")]
    [InlineData("(#PCDATA)?")]
    [InlineData("(#PCDATA) *")]
    [InlineData("(#PCDATA|a) *")]
    [InlineData("(#pcdata)")]
    [InlineData("(#PCDATA,a)*")]
    [InlineData("((#PCDATA))")]
    [InlineData("(a**)")]
    [InlineData("(a)*+")]
    [InlineData("EMPTY?")]
    [InlineData("ANYTHING")]
    [InlineData("a")]
    [InlineData("(a b)")]
    [InlineData("(a:b:c)")]
    [InlineData("(:a)")]
    [InlineData("(a:)")]
    [InlineData("(1bad)")]
    [InlineData("(%type;)")]
    [InlineData("(&type;)")]
    public void Invalid_element_grammar_is_not_approximated(string content) => Reject("<!ELEMENT r " + content + ">", "MalformedSubset");

    [Theory]
    [InlineData(1)]
    [InlineData(64)]
    [InlineData(1024)]
    public void Content_model_depth_is_bounded_without_CLR_recursion(int depth)
    {
        string content = new string('(', depth) + "a" + new string(')', depth);
        using var source = new StringReader("<!ELEMENT r " + content + ">");
        using var input = new ParserInput(source, bufferSize: 1);
        Assert.Equal(content, new InternalSubsetReader(input, contentModelDepthLimit: depth).ReadModel().Elements["r"].ContentModel);

        string excess = "<!ELEMENT r (" + content + ")>";
        using var badSource = new RecordingReader(excess);
        using var badInput = new ParserInput(badSource, bufferSize: 1);
        Assert.Equal(ParserErrorCode.ContentModelNestingLimit,
            Assert.Throws<ParserFailure>(() => new InternalSubsetReader(badInput, contentModelDepthLimit: depth).ReadModel()).Code);
        AssertTerminal(badInput, badSource);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1025)]
    [InlineData(int.MaxValue)]
    public void Invalid_content_depth_configuration_does_not_consume_input(int depth)
    {
        using var source = new RecordingReader("unread");
        using var input = new ParserInput(source);
        Assert.Throws<ArgumentOutOfRangeException>(() => new InternalSubsetReader(input, contentModelDepthLimit: depth));
        Assert.Equal(0, source.Supplied);
        Assert.Equal(ParserInputState.Active, input.State);
    }

    [Fact]
    public void Default_content_depth_and_wide_models_have_independent_limits()
    {
        string atLimit = new string('(', 64) + "a" + new string(')', 64);
        Assert.Equal(atLimit, Parse("<!ELEMENT r " + atLimit + ">").Elements["r"].ContentModel);
        Reject("<!ELEMENT r (" + atLimit + ")>", "ContentModelNestingLimit");
        string wide = "(" + string.Join(",", Enumerable.Repeat("a", 10000)) + ")";
        Assert.Equal(wide, Parse("<!ELEMENT r " + wide + ">", 64).Elements["r"].ContentModel);
    }

    [Theory]
    [InlineData("SYSTEM 'file:///never-open'", null, "file:///never-open")]
    [InlineData("SYSTEM ''", null, "")]
    [InlineData("PUBLIC ''", "", null)]
    [InlineData("PUBLIC '  A\r\n  B  '", "  A\n  B  ", null)]
    [InlineData("PUBLIC '#public' '%23system'", "#public", "%23system")]
    [InlineData("PUBLIC \"-'()+,./:=?;!*#@$_%\"", "-'()+,./:=?;!*#@$_%", null)]
    [InlineData("SYSTEM \"spaces < > &name; %p; %23 ' \t😀\"", null, "spaces < > &name; %p; %23 ' \t😀")]
    [InlineData("SYSTEM 'a\r\nb\rc'", null, "a\nb\nc")]
    [InlineData("PUBLIC 'id' \"https://example.invalid/never-open\"", "id", "https://example.invalid/never-open")]
    public void Notation_identifiers_are_inert_XML_literals_not_resolved_URIs(string declaration, string? publicId, string? systemId)
    {
        foreach (int buffer in new[] { 1, 2, 3, 7, 64 })
        {
            var notation = Parse("<!NOTATION n " + declaration + ">", buffer).Notations["n"];
            Assert.Equal(publicId, notation.PublicId);
            Assert.Equal(systemId, notation.SystemId);
            Assert.False(notation.Origin.IsExternalMarkupDeclaration);
        }
    }

    [Theory]
    [InlineData("PUBLIC 'a\"b'")]
    [InlineData("PUBLIC 'a\"b' 'system'")]
    [InlineData("PUBLIC 'a\tb'")]
    [InlineData("PUBLIC 'a&b'")]
    [InlineData("PUBLIC 'é'")]
    [InlineData("PUBLIC 'a\\b'")]
    [InlineData("PUBLIC 'id''system'")]
    [InlineData("SYSTEM 'id#fragment'")]
    [InlineData("PUBLIC 'id' 'id#fragment'")]
    [InlineData("SYSTEM '&#65;'")]
    [InlineData("SYSTEM id")]
    [InlineData("SYSTEM")]
    [InlineData("PUBLIC 'id' 'x' 'extra'")]
    [InlineData("PUBLIC 'id' PUBLIC 'other'")]
    [InlineData("PUBLICX 'id'")]
    [InlineData("system 'id'")]
    public void Invalid_notation_identifiers_are_rejected(string declaration) => Reject("<!NOTATION n " + declaration + ">",
        declaration is "SYSTEM 'id#fragment'" or "PUBLIC 'id' 'id#fragment'" or "SYSTEM '&#65;'"
            ? "SystemIdentifierFragment" : "MalformedSubset");

    [Theory]
    [InlineData("<!NOTATION a:b SYSTEM 'id'>", "ColonInDtdDeclarationName")]
    [InlineData("<!NOTATION :a PUBLIC 'id'>", "ColonInDtdDeclarationName")]
    [InlineData("<!NOTATION 1bad PUBLIC 'id'>")]
    [InlineData("<!ELEMENT r EMPTY><!ELEMENT r (a|)>")]
    [InlineData("<!NOTATION n SYSTEM 'first'><!NOTATION n PUBLIC 'a\"b'>")]
    public void Names_duplicates_and_resource_policy_remain_strict(string subset, string code = "MalformedSubset") => Reject(subset, code);

    [Fact]
    public void Notation_and_unused_external_entity_publish_inert_metadata_together()
    {
        const string subset = "<!NOTATION n SYSTEM 'metadata'><!ENTITY e SYSTEM 'file:///never-open'>";
        using var input = new ParserInput(new StringReader(subset), bufferSize: 1);
        var model = new InternalSubsetReader(input).ReadModel();
        Assert.Equal("metadata", model.Notations["n"].SystemId);
        Assert.Equal("file:///never-open", model.Entities[("e", false)].SystemId);
        Assert.Equal(ParserInputState.EndOfInput, input.State);
    }

    [Theory]
    [InlineData("<!ELEMENT é EMPTY>")]
    [InlineData("<!ELEMENT r (é)>")]
    [InlineData("<!ELEMENT r (#PCDATA|é)*>")]
    [InlineData("<!NOTATION é SYSTEM 'id'>")]
    public void Fifth_edition_names_in_elements_models_and_notations_are_supported(string subset)
    {
        using var source = new RecordingReader(subset);
        using var input = new ParserInput(source, bufferSize: 1);
        var model = new InternalSubsetReader(input).ReadModel();
        Assert.Equal(1, model.Elements.Count + model.Notations.Count);
        Assert.Equal(ParserInputState.EndOfInput, input.State);
        Assert.False(source.IsDisposed);
    }

    [Theory]
    [InlineData("<!ELEM", "ENT r EMPTY>")]
    [InlineData("<!ELEMENT r EMPT", "Y>")]
    [InlineData("<!ELEMENT r (a|", "b)>")]
    [InlineData("<!ELEMENT r ((a)", ")>")]
    [InlineData("<!ELEMENT r (#PCDATA|a)", "*>")]
    [InlineData("<!ELEMENT r (a)*", ">")]
    [InlineData("<!NOTA", "TION n PUBLIC 'id'>")]
    [InlineData("<!NOTATION n SYST", "EM 'id'>")]
    [InlineData("<!NOTATION n PUBLIC 'id", "'>")]
    [InlineData("<!NOTATION n SYSTEM 'id", "'>")]
    [InlineData("<!NOTATION n PUBLIC 'id' 'system'", ">")]
    public void No_declaration_token_or_literal_can_join_parent_entity_text(string fragment, string parent)
    {
        using var source = new RecordingReader(parent);
        using var input = new ParserInput(source);
        input.PushEntity(new("fragment", true, fragment));
        DtdModel? result = null;
        Assert.Equal(ParserErrorCode.TruncatedToken,
            Assert.Throws<ParserFailure>(() => result = new InternalSubsetReader(input).ReadModel()).Code);
        Assert.Null(result);
        Assert.Equal(0, source.Supplied);
        AssertTerminal(input, source);
    }

    [Fact]
    public void Declaration_maps_are_read_only_and_first_origins_survive_nested_reuse()
    {
        const string subset = "<!ELEMENT r EMPTY><!NOTATION n SYSTEM 'first'>"
            + "<!ENTITY % leaf \"<!--marker--><!ELEMENT r ANY><!ELEMENT child (a)><!NOTATION n PUBLIC 'ignored'><!NOTATION m PUBLIC 'metadata'>\">"
            + "<!ENTITY % mid '&#37;leaf;'>%mid;%leaf;<!ELEMENT root ANY><!NOTATION root SYSTEM 'root'>";
        using var source = new StringReader(subset);
        using var input = new ParserInput(source, bufferSize: 1, baseUri: "subset");
        var locations = new List<SourceLocation>();
        var model = new InternalSubsetReader(input, (_, location) => locations.Add(location)).ReadModel();
        Assert.Equal(2, locations.Count);
        Assert.NotEqual(locations[0].EntityId, locations[1].EntityId);
        Assert.Equal(DtdContentKind.Empty, model.Elements["r"].ContentKind);
        Assert.Equal("first", model.Notations["n"].SystemId);
        Assert.False(model.Elements["r"].Origin.IsExternalMarkupDeclaration);
        Assert.False(model.Notations["n"].Origin.IsExternalMarkupDeclaration);
        Assert.Equal(locations[0].EntityId, model.Elements["child"].Origin.Location.EntityId);
        Assert.Equal(locations[0].EntityId, model.Notations["m"].Origin.Location.EntityId);
        Assert.True(model.Elements["child"].Origin.IsExternalMarkupDeclaration);
        Assert.True(model.Notations["m"].Origin.IsExternalMarkupDeclaration);
        Assert.Equal("subset", model.Notations["m"].Origin.Location.BaseUri);
        Assert.False(model.Elements["root"].Origin.IsExternalMarkupDeclaration);
        Assert.False(model.Notations["root"].Origin.IsExternalMarkupDeclaration);
        var elements = Assert.IsAssignableFrom<IDictionary<string, DtdElementDefinition>>(model.Elements);
        var notations = Assert.IsAssignableFrom<IDictionary<string, DtdNotationDefinition>>(model.Notations);
        Assert.Throws<NotSupportedException>(() => elements.Clear());
        Assert.Throws<NotSupportedException>(() => notations.Clear());
    }

    [Theory]
    [InlineData("SYSTEM 'file:///never-open'")]
    [InlineData("PUBLIC '  A\n  B  '")]
    [InlineData("PUBLIC 'id' 'https://example.invalid/never-open'")]
    public void Native_notation_metadata_matches_without_external_resolution(string notation)
    {
        var candidate = Parse("<!NOTATION n " + notation + ">").Notations["n"];
        var resolver = new DenyingResolver();
        var document = new XmlDocument { XmlResolver = resolver };
        document.LoadXml("<!DOCTYPE r [<!NOTATION n " + notation + ">]><r/>");
        var native = Assert.IsType<XmlNotation>(document.DocumentType!.Notations.GetNamedItem("n"));
        Assert.Equal(native.PublicId, candidate.PublicId);
        Assert.Equal(native.SystemId, candidate.SystemId);
        Assert.Equal(0, resolver.Calls);
    }

    [Theory]
    [InlineData("EMPTY")]
    [InlineData("ANY")]
    [InlineData("(#PCDATA)")]
    [InlineData("(#PCDATA)*")]
    [InlineData("(#PCDATA|a|b)*")]
    [InlineData("(a)")]
    [InlineData("(a?,(b|c)+)*")]
    public void Bounded_element_grammar_fixtures_are_accepted_by_native_nonvalidating_reader(string content)
    {
        Assert.Equal(content, Parse("<!ELEMENT r " + content + ">").Elements["r"].ContentModel);
        using var source = new StringReader("<!DOCTYPE r [<!ELEMENT r " + content + ">]><r/>");
        using var native = XmlReader.Create(source, new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, XmlResolver = null });
        while (native.Read()) { }
    }

    [Fact]
    public void Identifier_characters_and_PE_normalization_share_existing_boundaries()
    {
        foreach (char ch in new[] { '\0', '\u0001', '\uFFFE', '\uFFFF', '\uDC00', '\uD800' })
            Reject("<!NOTATION n SYSTEM '" + ch + "'>", "MalformedSubset");
        using var source = new RecordingReader("\uDC00'>");
        using var input = new ParserInput(source);
        input.PushEntity(new("fragment", true, "<!NOTATION n SYSTEM '\uD800"));
        Assert.Equal(ParserErrorCode.TruncatedToken, Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadModel()).Code);
        Assert.Equal(0, source.Supplied);
        AssertTerminal(input, source);

        const string subset = "<!ENTITY % defs \"<!NOTATION n PUBLIC 'a&#13;&#10;b' 'system&#13;&#10;id'>\">%defs;";
        var notation = Parse(subset).Notations["n"];
        Assert.Equal("a\r\nb", notation.PublicId);
        Assert.Equal("system\r\nid", notation.SystemId);
        Assert.True(notation.Origin.IsFromParameterEntity);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(64)]
    public void Declaration_refills_and_PE_publication_preserve_character_quota_boundaries(int buffer)
    {
        const string subset = "<!ELEMENT r (a,b?)><!NOTATION n PUBLIC 'id' 'file:///never-open'>";
        using var exactSource = new StringReader(subset);
        using var exact = new ParserInput(exactSource, documentLimit: subset.Length, bufferSize: buffer);
        var model = new InternalSubsetReader(exact).ReadModel();
        Assert.Single(model.Elements);
        Assert.Single(model.Notations);
        Assert.Equal(subset.Length, exact.Budget.DocumentCharacters);

        using var excessSource = new RecordingReader(subset);
        using var excess = new ParserInput(excessSource, documentLimit: subset.Length - 1, bufferSize: buffer);
        DtdModel? rejected = null;
        Assert.Equal(ParserErrorCode.DocumentLimit,
            Assert.Throws<ParserFailure>(() => rejected = new InternalSubsetReader(excess).ReadModel()).Code);
        Assert.Null(rejected);
        Assert.Equal(subset.Length, excessSource.Supplied); // Only the one excess source character admitted.
        Assert.True(excess.Budget.DocumentCharacters <= subset.Length - 1);
        AssertTerminal(excess, excessSource);

        using var peSource = new RecordingReader("<!ENTITY % defs \"" + subset + "\">%defs;");
        using var pe = new ParserInput(peSource, entityLimit: subset.Length - 1, bufferSize: buffer);
        Assert.Equal(ParserErrorCode.EntityLimit, Assert.Throws<ParserFailure>(() => new InternalSubsetReader(pe).ReadModel()).Code);
        Assert.Equal(0, pe.Budget.EntityCharacters); // Entire replacement rejected before publication.
        AssertTerminal(pe, peSource);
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

    private sealed class DenyingResolver : XmlResolver
    {
        internal int Calls { get; private set; }
        public override ICredentials? Credentials { set => throw new NotSupportedException(); }
        public override object GetEntity(Uri absoluteUri, string? role, Type? ofObjectToReturn)
        {
            Calls++;
            throw new InvalidOperationException("Notation metadata must not resolve external resources.");
        }
    }
}

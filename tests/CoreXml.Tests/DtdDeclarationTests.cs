using System.Net;
using CoreXml.Internal.Reader;
using System.Xml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class DtdDeclarationTests
{
    [TestCase("EMPTY","Empty","EMPTY")]
    [TestCase("ANY","Any","ANY")]
    [TestCase("(#PCDATA)","Mixed","(#PCDATA)")]
    [TestCase("( #PCDATA )*","Mixed","(#PCDATA)*")]
    [TestCase("( #PCDATA | p:a | b )*","Mixed","(#PCDATA|p:a|b)*")]
    [TestCase("(#PCDATA|a|a)*","Mixed","(#PCDATA|a|a)*")]
    [TestCase("(a)","Children","(a)")]
    [TestCase("( a ?)","Malformed","")]
    [TestCase("( a? )","Children","(a?)")]
    [TestCase("(a,b*)+","Children","(a,b*)+")]
    [TestCase("(a|b)?","Children","(a|b)?")]
    [TestCase("(a?, (b | c)+)*","Children","(a?,(b|c)+)*")]
    [TestCase("(((p:a)))","Children","(((p:a)))")]
    [TestCase("(a|a)","Children","(a|a)")]
    [TestCase("(a*,a)","Children","(a*,a)")]
    public void Content_models_preserve_tokens_without_claiming_validity(string content, string kind, string tokens)
    {
        if (string.Equals(kind, "Malformed", StringComparison.Ordinal)) { Reject("<!ELEMENT r " + content + ">", "MalformedSubset"); return; }
        foreach (int buffer in new[] { 1, 2, 3, 7, 64 })
        {
            var element = Parse("<!ELEMENT p:r " + content + ">", buffer).Elements["p:r"];
            element.ContentKind.ShouldBe(Enum.Parse<DtdContentKind>(kind));
            element.ContentModel.ShouldBe(tokens);
            element.Origin.Location.ShouldBe(new SourceLocation("subset", 1, 1, 0));
            element.Origin.IsExternalMarkupDeclaration.ShouldBeFalse();
        }
    }
    [TestCase("()")]
    [TestCase("(a|)")]
    [TestCase("(a,)")]
    [TestCase("(|a)")]
    [TestCase("(a,b|c)")]
    [TestCase("(a|b,c)")]
    [TestCase("(#PCDATA|a)")]
    [TestCase("(#PCDATA)+")]
    [TestCase("(#PCDATA)?")]
    [TestCase("(#PCDATA) *")]
    [TestCase("(#PCDATA|a) *")]
    [TestCase("(#pcdata)")]
    [TestCase("(#PCDATA,a)*")]
    [TestCase("((#PCDATA))")]
    [TestCase("(a**)")]
    [TestCase("(a)*+")]
    [TestCase("EMPTY?")]
    [TestCase("ANYTHING")]
    [TestCase("a")]
    [TestCase("(a b)")]
    [TestCase("(a:b:c)")]
    [TestCase("(:a)")]
    [TestCase("(a:)")]
    [TestCase("(1bad)")]
    [TestCase("(%type;)")]
    [TestCase("(&type;)")]
    public void Invalid_element_grammar_is_not_approximated(string content) => Reject("<!ELEMENT r " + content + ">", "MalformedSubset");
    [TestCase(1)]
    [TestCase(64)]
    [TestCase(1024)]
    public void Content_model_depth_is_bounded_without_CLR_recursion(int depth)
    {
        string content = new string('(', depth) + "a" + new string(')', depth);
        using var source = new StringReader("<!ELEMENT r " + content + ">");
        using var input = new Utf16ParserInput(source, bufferSize: 1);
        new InternalSubsetReader(input, contentModelDepthLimit: depth).ReadModel().Elements["r"].ContentModel.ShouldBe(content);

        string excess = "<!ELEMENT r (" + content + ")>";
        using var badSource = new RecordingReader(excess);
        using var badInput = new Utf16ParserInput(badSource, bufferSize: 1);
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(badInput, contentModelDepthLimit: depth).ReadModel()).Code.ShouldBe(ParserErrorCode.ContentModelNestingLimit);
        AssertTerminal(badInput, badSource);
    }
    [TestCase(0)]
    [TestCase(-1)]
    [TestCase(1025)]
    [TestCase(int.MaxValue)]
    public void Invalid_content_depth_configuration_does_not_consume_input(int depth)
    {
        using var source = new RecordingReader("unread");
        using var input = new Utf16ParserInput(source);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new InternalSubsetReader(input, contentModelDepthLimit: depth));
        source.Supplied.ShouldBe(0);
        input.State.ShouldBe(ParserInputState.Active);
    }

    [Test]
    public void Default_content_depth_and_wide_models_have_independent_limits()
    {
        string atLimit = new string('(', 64) + "a" + new string(')', 64);
        Parse("<!ELEMENT r " + atLimit + ">").Elements["r"].ContentModel.ShouldBe(atLimit);
        Reject("<!ELEMENT r (" + atLimit + ")>", "ContentModelNestingLimit");
        string wide = "(" + string.Join(",", Enumerable.Repeat("a", 10000)) + ")";
        Parse("<!ELEMENT r " + wide + ">", 64).Elements["r"].ContentModel.ShouldBe(wide);
    }
    [TestCase("SYSTEM 'file:///never-open'",null,"file:///never-open")]
    [TestCase("SYSTEM ''",null,"")]
    [TestCase("PUBLIC ''","",null)]
    [TestCase("PUBLIC '  A\r\n  B  '","  A\n  B  ",null)]
    [TestCase("PUBLIC '#public' '%23system'","#public","%23system")]
    [TestCase("PUBLIC \"-'()+,./:=?;!*#@$_%\"","-'()+,./:=?;!*#@$_%",null)]
    [TestCase("SYSTEM \"spaces < > &name; %p; %23 ' \t😀\"",null,"spaces < > &name; %p; %23 ' \t😀")]
    [TestCase("SYSTEM 'a\r\nb\rc'",null,"a\nb\nc")]
    [TestCase("PUBLIC 'id' \"https://example.invalid/never-open\"","id","https://example.invalid/never-open")]
    public void Notation_identifiers_are_inert_XML_literals_not_resolved_URIs(string declaration, string? publicId, string? systemId)
    {
        foreach (int buffer in new[] { 1, 2, 3, 7, 64 })
        {
            var notation = Parse("<!NOTATION n " + declaration + ">", buffer).Notations["n"];
            notation.PublicId.ShouldBe(publicId);
            notation.SystemId.ShouldBe(systemId);
            notation.Origin.IsExternalMarkupDeclaration.ShouldBeFalse();
        }
    }
    [TestCase("PUBLIC 'a\"b'")]
    [TestCase("PUBLIC 'a\"b' 'system'")]
    [TestCase("PUBLIC 'a\tb'")]
    [TestCase("PUBLIC 'a&b'")]
    [TestCase("PUBLIC 'é'")]
    [TestCase("PUBLIC 'a\\b'")]
    [TestCase("PUBLIC 'id''system'")]
    [TestCase("SYSTEM 'id#fragment'")]
    [TestCase("PUBLIC 'id' 'id#fragment'")]
    [TestCase("SYSTEM '&#65;'")]
    [TestCase("SYSTEM id")]
    [TestCase("SYSTEM")]
    [TestCase("PUBLIC 'id' 'x' 'extra'")]
    [TestCase("PUBLIC 'id' PUBLIC 'other'")]
    [TestCase("PUBLICX 'id'")]
    [TestCase("system 'id'")]
    public void Invalid_notation_identifiers_are_rejected(string declaration) => Reject("<!NOTATION n " + declaration + ">",
        declaration is "SYSTEM 'id#fragment'" or "PUBLIC 'id' 'id#fragment'" or "SYSTEM '&#65;'"
            ? "SystemIdentifierFragment" : "MalformedSubset");
    [TestCase("<!NOTATION a:b SYSTEM 'id'>","ColonInDtdDeclarationName")]
    [TestCase("<!NOTATION :a PUBLIC 'id'>","ColonInDtdDeclarationName")]
    [TestCase("<!NOTATION 1bad PUBLIC 'id'>")]
    [TestCase("<!ELEMENT r EMPTY><!ELEMENT r (a|)>")]
    [TestCase("<!NOTATION n SYSTEM 'first'><!NOTATION n PUBLIC 'a\"b'>")]
    public void Names_duplicates_and_resource_policy_remain_strict(string subset, string code = "MalformedSubset") => Reject(subset, code);

    [Test]
    public void Notation_and_unused_external_entity_publish_inert_metadata_together()
    {
        const string subset = "<!NOTATION n SYSTEM 'metadata'><!ENTITY e SYSTEM 'file:///never-open'>";
        using var input = new Utf16ParserInput(new StringReader(subset), bufferSize: 1);
        var model = new InternalSubsetReader(input).ReadModel();
        model.Notations["n"].SystemId.ShouldBe("metadata");
        model.Entities[("e", false)].SystemId.ShouldBe("file:///never-open");
        input.State.ShouldBe(ParserInputState.EndOfInput);
    }
    [TestCase("<!ELEMENT é EMPTY>")]
    [TestCase("<!ELEMENT r (é)>")]
    [TestCase("<!ELEMENT r (#PCDATA|é)*>")]
    [TestCase("<!NOTATION é SYSTEM 'id'>")]
    public void Fifth_edition_names_in_elements_models_and_notations_are_supported(string subset)
    {
        using var source = new RecordingReader(subset);
        using var input = new Utf16ParserInput(source, bufferSize: 1);
        var model = new InternalSubsetReader(input).ReadModel();
        (model.Elements.Count + model.Notations.Count).ShouldBe(1);
        input.State.ShouldBe(ParserInputState.EndOfInput);
        source.IsDisposed.ShouldBeFalse();
    }
    [TestCase("<!ELEM","ENT r EMPTY>")]
    [TestCase("<!ELEMENT r EMPT","Y>")]
    [TestCase("<!ELEMENT r (a|","b)>")]
    [TestCase("<!ELEMENT r ((a)",")>")]
    [TestCase("<!ELEMENT r (#PCDATA|a)","*>")]
    [TestCase("<!ELEMENT r (a)*",">")]
    [TestCase("<!NOTA","TION n PUBLIC 'id'>")]
    [TestCase("<!NOTATION n SYST","EM 'id'>")]
    [TestCase("<!NOTATION n PUBLIC 'id","'>")]
    [TestCase("<!NOTATION n SYSTEM 'id","'>")]
    [TestCase("<!NOTATION n PUBLIC 'id' 'system'",">")]
    public void No_declaration_token_or_literal_can_join_parent_entity_text(string fragment, string parent)
    {
        using var source = new RecordingReader(parent);
        using var input = new Utf16ParserInput(source);
        input.PushEntity(new("fragment", true, fragment));
        DtdModel? result = null;
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => result = new InternalSubsetReader(input).ReadModel()).Code.ShouldBe(ParserErrorCode.TruncatedToken);
        result.ShouldBeNull();
        source.Supplied.ShouldBe(0);
        AssertTerminal(input, source);
    }

    [Test]
    public void Declaration_maps_are_read_only_and_first_origins_survive_nested_reuse()
    {
        const string subset = "<!ELEMENT r EMPTY><!NOTATION n SYSTEM 'first'>"
            + "<!ENTITY % leaf \"<!--marker--><!ELEMENT r ANY><!ELEMENT child (a)><!NOTATION n PUBLIC 'ignored'><!NOTATION m PUBLIC 'metadata'>\">"
            + "<!ENTITY % mid '&#37;leaf;'>%mid;%leaf;<!ELEMENT root ANY><!NOTATION root SYSTEM 'root'>";
        using var source = new StringReader(subset);
        using var input = new Utf16ParserInput(source, bufferSize: 1, baseUri: "subset");
        var locations = new List<SourceLocation>();
        var model = new InternalSubsetReader(input, (_, location) => locations.Add(location)).ReadModel();
        locations.Count.ShouldBe(2);
        locations[1].EntityId.ShouldNotBe(locations[0].EntityId);
        model.Elements["r"].ContentKind.ShouldBe(DtdContentKind.Empty);
        model.Notations["n"].SystemId.ShouldBe("first");
        model.Elements["r"].Origin.IsExternalMarkupDeclaration.ShouldBeFalse();
        model.Notations["n"].Origin.IsExternalMarkupDeclaration.ShouldBeFalse();
        model.Elements["child"].Origin.Location.EntityId.ShouldBe(locations[0].EntityId);
        model.Notations["m"].Origin.Location.EntityId.ShouldBe(locations[0].EntityId);
        model.Elements["child"].Origin.IsExternalMarkupDeclaration.ShouldBeTrue();
        model.Notations["m"].Origin.IsExternalMarkupDeclaration.ShouldBeTrue();
        model.Notations["m"].Origin.Location.BaseUri.ShouldBe("subset");
        model.Elements["root"].Origin.IsExternalMarkupDeclaration.ShouldBeFalse();
        model.Notations["root"].Origin.IsExternalMarkupDeclaration.ShouldBeFalse();
        var elements = model.Elements.ShouldBeAssignableTo<IDictionary<string, DtdElementDefinition>>();
        var notations = model.Notations.ShouldBeAssignableTo<IDictionary<string, DtdNotationDefinition>>();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => elements.Clear());
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => notations.Clear());
    }
    [TestCase("SYSTEM 'file:///never-open'")]
    [TestCase("PUBLIC '  A\n  B  '")]
    [TestCase("PUBLIC 'id' 'https://example.invalid/never-open'")]
    public void Native_notation_metadata_matches_without_external_resolution(string notation)
    {
        var candidate = Parse("<!NOTATION n " + notation + ">").Notations["n"];
        var resolver = new DenyingResolver();
        var document = new XmlDocument { XmlResolver = resolver };
        document.LoadXml("<!DOCTYPE r [<!NOTATION n " + notation + ">]><r/>");
        var native = document.DocumentType!.Notations.GetNamedItem("n").ShouldBeOfType<XmlNotation>();
        candidate.PublicId.ShouldBe(native.PublicId);
        candidate.SystemId.ShouldBe(native.SystemId);
        resolver.Calls.ShouldBe(0);
    }
    [TestCase("EMPTY")]
    [TestCase("ANY")]
    [TestCase("(#PCDATA)")]
    [TestCase("(#PCDATA)*")]
    [TestCase("(#PCDATA|a|b)*")]
    [TestCase("(a)")]
    [TestCase("(a?,(b|c)+)*")]
    public void Bounded_element_grammar_fixtures_are_accepted_by_native_nonvalidating_reader(string content)
    {
        Parse("<!ELEMENT r " + content + ">").Elements["r"].ContentModel.ShouldBe(content);
        using var source = new StringReader("<!DOCTYPE r [<!ELEMENT r " + content + ">]><r/>");
        using var native = XmlReader.Create(source, new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, XmlResolver = null });
        while (native.Read()) { }
    }

    [Test]
    public void Identifier_characters_and_PE_normalization_share_existing_boundaries()
    {
        foreach (char ch in new[] { '\0', '\u0001', '\uFFFE', '\uFFFF', '\uDC00', '\uD800' })
            Reject("<!NOTATION n SYSTEM '" + ch + "'>", "MalformedSubset");
        using var source = new RecordingReader("\uDC00'>");
        using var input = new Utf16ParserInput(source);
        input.PushEntity(new("fragment", true, "<!NOTATION n SYSTEM '\uD800"));
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(input).ReadModel()).Code.ShouldBe(ParserErrorCode.TruncatedToken);
        source.Supplied.ShouldBe(0);
        AssertTerminal(input, source);

        const string subset = "<!ENTITY % defs \"<!NOTATION n PUBLIC 'a&#13;&#10;b' 'system&#13;&#10;id'>\">%defs;";
        var notation = Parse(subset).Notations["n"];
        notation.PublicId.ShouldBe("a\r\nb");
        notation.SystemId.ShouldBe("system\r\nid");
        notation.Origin.IsFromParameterEntity.ShouldBeTrue();
    }
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(7)]
    [TestCase(64)]
    public void Declaration_refills_and_PE_publication_preserve_character_quota_boundaries(int buffer)
    {
        const string subset = "<!ELEMENT r (a,b?)><!NOTATION n PUBLIC 'id' 'file:///never-open'>";
        using var exactSource = new StringReader(subset);
        using var exact = new Utf16ParserInput(exactSource, documentLimit: subset.Length, bufferSize: buffer);
        var model = new InternalSubsetReader(exact).ReadModel();
        (model.Elements).ShouldHaveSingleItem();
        (model.Notations).ShouldHaveSingleItem();
        exact.Budget.DocumentCharacters.ShouldBe(subset.Length);

        using var excessSource = new RecordingReader(subset);
        using var excess = new Utf16ParserInput(excessSource, documentLimit: subset.Length - 1, bufferSize: buffer);
        DtdModel? rejected = null;
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => rejected = new InternalSubsetReader(excess).ReadModel()).Code.ShouldBe(ParserErrorCode.DocumentLimit);
        rejected.ShouldBeNull();
        excessSource.Supplied.ShouldBe(subset.Length); // Only the one excess source character admitted.
        (excess.Budget.DocumentCharacters <= subset.Length - 1).ShouldBeTrue();
        AssertTerminal(excess, excessSource);

        using var peSource = new RecordingReader("<!ENTITY % defs \"" + subset + "\">%defs;");
        using var pe = new Utf16ParserInput(peSource, entityLimit: subset.Length - 1, bufferSize: buffer);
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(pe).ReadModel()).Code.ShouldBe(ParserErrorCode.EntityLimit);
        pe.Budget.EntityCharacters.ShouldBe(0); // Entire replacement rejected before publication.
        AssertTerminal(pe, peSource);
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

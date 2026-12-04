using System.Text.Xml.Internal.Reader;
using System.Text.Xml;
using System.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class DtdExternalEntityModelTests
{
    [Fact]
    public void External_declarations_are_inert_metadata_with_the_declaration_origin()
    {
        const string subset = "<!ENTITY ext SYSTEM 'file:///never-open'><!ENTITY pub PUBLIC '  public  ' 'system%23frag'><!ENTITY parsed SYSTEM 'parsed'><!ENTITY image SYSTEM 'image' NDATA png>";
        using var source = new StringReader(subset);
        using var input = new ParserInput(source, baseUri: "subset", bufferSize: 1);
        var model = new InternalSubsetReader(input).ReadModel();

        AssertEntity(model, "ext", "", null, "file:///never-open", null, false, true);
        AssertEntity(model, "pub", "", "  public  ", "system%23frag", null, false, true);
        AssertEntity(model, "parsed", "", null, "parsed", null, false, true);
        AssertEntity(model, "image", "", null, "image", "png", true, true);
        Assert.All(model.Entities.Values, entity => Assert.Equal("subset", entity.BaseUri));
        Assert.Equal("  public  ", model.Entities[("pub", false)].PublicId);

        var entities = Assert.IsAssignableFrom<IDictionary<(string, bool), EntityDefinition>>(model.Entities);
        Assert.Throws<NotSupportedException>(() => entities.Clear());
    }

    [Fact]
    public void External_declarations_from_parameter_entities_keep_their_source_origin_and_separate_key()
    {
        const string subset = "<!ENTITY % defs \"<!ENTITY ext SYSTEM 'literal&#37;23frag'>\">%defs;";
        using var source = new StringReader(subset);
        using var input = new ParserInput(source, baseUri: "subset", bufferSize: 1);
        var model = new InternalSubsetReader(input).ReadModel();
        var entity = model.Entities[("ext", false)];
        Assert.Equal("literal%23frag", entity.SystemId);
        Assert.Equal("", entity.Text);
        Assert.True(entity.Origin!.Value.IsFromParameterEntity);
        Assert.True(entity.Origin.Value.IsExternalMarkupDeclaration);
        Assert.Equal("subset", entity.Origin.Value.Location.BaseUri);
        Assert.False(model.Entities.ContainsKey(("ext", true)));
    }

    [Theory]
    [InlineData("SYSTEM 'system'", null, "system")]
    [InlineData("PUBLIC 'public' 'system'", "public", "system")]
    public void External_general_entity_declarations_are_accepted_but_never_expanded(string identifier, string? publicId, string systemId)
    {
        string document = "<!DOCTYPE r [<!ENTITY ext " + identifier + ">]><r>&ext;</r>";
        using var reader = new CandidateXmlReader(new StringReader(document), allowDtd: true, bufferSize: 1, historicalExperimentalSemantics: true);
        Assert.True(reader.Read());
        Assert.Equal(CoreXmlNodeType.DocumentType, reader.NodeType);
        Assert.Equal(publicId, reader.Dtd!.Entities[("ext", false)].PublicId);
        Assert.Equal(systemId, reader.Dtd.Entities[("ext", false)].SystemId);
        Assert.Equal("", reader.Dtd.Entities[("ext", false)].Text);
        Assert.True(reader.Read());
        Assert.Equal(CoreXmlNodeType.Element, reader.NodeType);
        Assert.Equal("r", reader.Name);
        Assert.Equal(ParserErrorCode.ExternalResource, Assert.Throws<ParserFailure>(() => reader.Read()).Code);
    }

    [Fact]
    public void Unparsed_entity_metadata_is_exposed_natively_without_resolver_calls()
    {
        const string documentText = "<!DOCTYPE r [<!NOTATION image SYSTEM 'notation'><!ENTITY picture PUBLIC 'public' 'image' NDATA image>]><r/>";
        using var candidate = new CandidateXmlReader(new StringReader(documentText), allowDtd: true, historicalExperimentalSemantics: true);
        while (candidate.Read()) { }
        var picture = candidate.Dtd!.Entities[("picture", false)];
        Assert.True(picture.IsUnparsed);
        Assert.Equal("image", picture.NotationName);
        Assert.Equal("public", picture.PublicId);
        Assert.Equal("image", picture.SystemId);

        var resolver = new CountingResolver();
        var document = new XmlDocument { XmlResolver = resolver };
        document.LoadXml(documentText);
        var entity = Assert.IsType<XmlEntity>(document.DocumentType!.Entities.GetNamedItem("picture"));
        Assert.Equal("image", entity.SystemId);
        Assert.Equal("public", entity.PublicId);
        Assert.Equal("image", entity.NotationName);
        Assert.Equal(0, resolver.Calls);
    }

    [Fact]
    public void Entity_typed_attributes_remain_names_without_entity_or_notation_validation()
    {
        const string declarations = "<!NOTATION image SYSTEM 'notation'><!ENTITY picture SYSTEM 'image' NDATA image><!ATTLIST r item ENTITY #IMPLIED>";
        using var valid = new CandidateXmlReader(new StringReader("<!DOCTYPE r [" + declarations + "]><r item='picture'/>"), allowDtd: true, historicalExperimentalSemantics: true);
        Assert.True(valid.Read()); Assert.True(valid.Read());
        Assert.Equal("picture", valid.GetAttribute("item"));
        Assert.Equal(DtdAttributeType.Entity, valid.Dtd!.Attributes[("r", "item")].Type);
        Assert.False(valid.Read());

        // This reader does not perform validating entity/notation checks.
        using var missing = new CandidateXmlReader(new StringReader("<!DOCTYPE r [<!ATTLIST r item ENTITY #IMPLIED>]><r item='missing'/>"), allowDtd: true, historicalExperimentalSemantics: true);
        Assert.True(missing.Read()); Assert.True(missing.Read());
        Assert.Equal("missing", missing.GetAttribute("item"));
        Assert.False(missing.Read());
    }

    [Fact]
    public void First_entity_binding_wins_across_internal_parsed_external_and_unparsed_kinds()
    {
        const string subset = "<!NOTATION n SYSTEM 'n'><!ENTITY e 'first'><!ENTITY e SYSTEM 'ignored'><!ENTITY x SYSTEM 'external'><!ENTITY x 'ignored'><!ENTITY u SYSTEM 'unparsed' NDATA n><!ENTITY u 'ignored'>";
        using var source = new StringReader(subset);
        using var input = new ParserInput(source, bufferSize: 1);
        var model = new InternalSubsetReader(input).ReadModel();
        Assert.Equal("first", model.Entities[("e", false)].Text);
        Assert.Null(model.Entities[("e", false)].SystemId);
        Assert.Equal("external", model.Entities[("x", false)].SystemId);
        Assert.False(model.Entities[("x", false)].IsUnparsed);
        Assert.Equal("unparsed", model.Entities[("u", false)].SystemId);
        Assert.True(model.Entities[("u", false)].IsUnparsed);
    }

    [Theory]
    [InlineData(false, "SYSTEM ''", null, "")]
    [InlineData(true, "SYSTEM ''", null, "")]
    [InlineData(true, "PUBLIC '  public  ' 'relative%23&literal;'", "  public  ", "relative%23&literal;")]
    [InlineData(false, "PUBLIC '' ''", "", "")]
    public void General_and_parameter_identifiers_preserve_nullness_and_literal_text(bool parameter, string identifier, string? publicId, string systemId)
    {
        foreach (int buffer in new[] { 1, 2, 7, 64 })
        {
            string subset = $"\n<!ENTITY {(parameter ? "% " : "")}é {identifier}>";
            using var input = new ParserInput(new StringReader(subset), baseUri: "not a URI []", bufferSize: buffer);
            var entity = new InternalSubsetReader(input).ReadModel().Entities[("é", parameter)];
            Assert.True(entity.IsExternal); Assert.False(entity.IsUnparsed);
            Assert.Equal(publicId, entity.PublicId); Assert.Equal(systemId, entity.SystemId);
            Assert.Equal(parameter, entity.IsParameter);
            Assert.Equal(new SourceLocation("not a URI []", 2, 1, 0), entity.Origin!.Value.Location);
            Assert.Equal(entity.Origin.Value.Location.Line, entity.Line);
            Assert.Equal(entity.Origin.Value.Location.Column, entity.Column);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Every_effective_binding_kind_survives_every_later_binding_kind(int first)
    {
        string[] definitions = ["<!ENTITY e 'first'>", "<!ENTITY e SYSTEM 'external'>", "<!ENTITY e SYSTEM 'unparsed' NDATA n>"];
        foreach (int later in new[] { 0, 1, 2 })
        foreach (int buffer in new[] { 1, 7, 64 })
        {
            string document = "<!DOCTYPE r [" + definitions[first] + definitions[later] + "<!ENTITY % e SYSTEM 'separate'>]><r>&e;</r>";
            using var reader = new CandidateXmlReader(new StringReader(document), true, bufferSize: buffer, historicalExperimentalSemantics: true);
            Assert.True(reader.Read()); Assert.True(reader.Read());
            var entity = reader.Dtd!.Entities[("e", false)];
            Assert.Equal(first != 0, entity.IsExternal); Assert.Equal(first == 2, entity.IsUnparsed);
            Assert.True(reader.Dtd.Entities[("e", true)].IsExternal);
            if (first == 0)
            { Assert.True(reader.Read()); Assert.Equal("first", reader.Value); while (reader.Read()) { } }
            else Assert.Equal(first == 1 ? ParserErrorCode.ExternalResource : ParserErrorCode.UnparsedEntityReference,
                Assert.Throws<ParserFailure>(() => reader.Read()).Code);
        }
    }

    [Fact]
    public void Nested_reused_parameter_entities_keep_first_declaration_invocation_origin()
    {
        const string subset = "<!ENTITY % inner \"<!ENTITY e SYSTEM 'relative'>\"><!ENTITY % outer '&#37;inner;'>%outer;%outer;";
        using var input = new ParserInput(new StringReader(subset), bufferSize: 1, baseUri: "declared-here");
        var model = new InternalSubsetReader(input).ReadModel();
        var entity = model.Entities[("e", false)];
        Assert.True(entity.Origin!.Value.IsFromParameterEntity);
        Assert.Equal(2, entity.Origin.Value.Location.EntityId); // First outer->inner invocation, not later duplicate.
        Assert.Equal("declared-here", entity.BaseUri);
        Assert.Equal("relative", entity.SystemId);
        Assert.Equal(0, input.EntityDepth);
    }

    private static void AssertEntity(DtdModel model, string name, string text, string? publicId, string? systemId, string? notation, bool unparsed, bool external)
    {
        var entity = model.Entities[(name, false)];
        Assert.Equal(text, entity.Text);
        Assert.Equal(publicId, entity.PublicId);
        Assert.Equal(systemId, entity.SystemId);
        Assert.Equal(notation, entity.NotationName);
        Assert.Equal(unparsed, entity.IsUnparsed);
        Assert.Equal(external, entity.IsExternal);
        Assert.Equal("subset", entity.BaseUri);
        Assert.NotNull(entity.Origin);
        Assert.Equal("subset", entity.Origin!.Value.Location.BaseUri);
    }

    private sealed class CountingResolver : XmlResolver
    {
        internal int Calls { get; private set; }
        public override System.Net.ICredentials? Credentials { set { } }
        public override object GetEntity(Uri absoluteUri, string? role, Type? ofObjectToReturn)
        {
            Calls++;
            throw new InvalidOperationException("External entity metadata must not be resolved.");
        }
    }
}

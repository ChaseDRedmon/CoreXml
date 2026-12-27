using CoreXml.Internal.Reader;
using System.Xml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class DtdExternalEntityModelTests
{
    [Test]
    public void External_declarations_are_inert_metadata_with_the_declaration_origin()
    {
        const string subset = "<!ENTITY ext SYSTEM 'file:///never-open'><!ENTITY pub PUBLIC '  public  ' 'system%23frag'><!ENTITY parsed SYSTEM 'parsed'><!ENTITY image SYSTEM 'image' NDATA png>";
        using var source = new StringReader(subset);
        using var input = new Utf16ParserInput(source, baseUri: "subset", bufferSize: 1);
        var model = new InternalSubsetReader(input).ReadModel();

        AssertEntity(model, "ext", "", null, "file:///never-open", null, false, true);
        AssertEntity(model, "pub", "", "  public  ", "system%23frag", null, false, true);
        AssertEntity(model, "parsed", "", null, "parsed", null, false, true);
        AssertEntity(model, "image", "", null, "image", "png", true, true);
        model.Entities.Values.ShouldAllMatch(entity => entity.BaseUri.ShouldBe("subset"));
        model.Entities[("pub", false)].PublicId.ShouldBe("  public  ");

        var entities = model.Entities.ShouldBeAssignableTo<IDictionary<(string, bool), EntityDefinition>>();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => entities.Clear());
    }

    [Test]
    public void External_declarations_from_parameter_entities_keep_their_source_origin_and_separate_key()
    {
        const string subset = "<!ENTITY % defs \"<!ENTITY ext SYSTEM 'literal&#37;23frag'>\">%defs;";
        using var source = new StringReader(subset);
        using var input = new Utf16ParserInput(source, baseUri: "subset", bufferSize: 1);
        var model = new InternalSubsetReader(input).ReadModel();
        var entity = model.Entities[("ext", false)];
        entity.SystemId.ShouldBe("literal%23frag");
        entity.Text.ShouldBe("");
        entity.Origin!.Value.IsFromParameterEntity.ShouldBeTrue();
        entity.Origin.Value.IsExternalMarkupDeclaration.ShouldBeTrue();
        entity.Origin.Value.Location.BaseUri.ShouldBe("subset");
        model.Entities.ContainsKey(("ext", true)).ShouldBeFalse();
    }
    [TestCase("SYSTEM 'system'",null,"system")]
    [TestCase("PUBLIC 'public' 'system'","public","system")]
    public void External_general_entity_declarations_are_accepted_but_never_expanded(string identifier, string? publicId, string systemId)
    {
        string document = "<!DOCTYPE r [<!ENTITY ext " + identifier + ">]><r>&ext;</r>";
        using var reader = new Utf16ConformanceXmlReader(new StringReader(document), allowDtd: true, bufferSize: 1, historicalExperimentalSemantics: true);
        reader.Read().ShouldBeTrue();
        reader.NodeType.ShouldBe(CoreXmlNodeType.DocumentType);
        reader.Dtd!.Entities[("ext", false)].PublicId.ShouldBe(publicId);
        reader.Dtd.Entities[("ext", false)].SystemId.ShouldBe(systemId);
        reader.Dtd.Entities[("ext", false)].Text.ShouldBe("");
        reader.Read().ShouldBeTrue();
        reader.NodeType.ShouldBe(CoreXmlNodeType.Element);
        reader.Name.ShouldBe("r");
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.Read()).Code.ShouldBe(ParserErrorCode.ExternalResource);
    }

    [Test]
    public void Unparsed_entity_metadata_is_exposed_natively_without_resolver_calls()
    {
        const string documentText = "<!DOCTYPE r [<!NOTATION image SYSTEM 'notation'><!ENTITY picture PUBLIC 'public' 'image' NDATA image>]><r/>";
        using var candidate = new Utf16ConformanceXmlReader(new StringReader(documentText), allowDtd: true, historicalExperimentalSemantics: true);
        while (candidate.Read()) { }
        var picture = candidate.Dtd!.Entities[("picture", false)];
        picture.IsUnparsed.ShouldBeTrue();
        picture.NotationName.ShouldBe("image");
        picture.PublicId.ShouldBe("public");
        picture.SystemId.ShouldBe("image");

        var resolver = new CountingResolver();
        var document = new XmlDocument { XmlResolver = resolver };
        document.LoadXml(documentText);
        var entity = document.DocumentType!.Entities.GetNamedItem("picture").ShouldBeOfType<XmlEntity>();
        entity.SystemId.ShouldBe("image");
        entity.PublicId.ShouldBe("public");
        entity.NotationName.ShouldBe("image");
        resolver.Calls.ShouldBe(0);
    }

    [Test]
    public void Entity_typed_attributes_remain_names_without_entity_or_notation_validation()
    {
        const string declarations = "<!NOTATION image SYSTEM 'notation'><!ENTITY picture SYSTEM 'image' NDATA image><!ATTLIST r item ENTITY #IMPLIED>";
        using var valid = new Utf16ConformanceXmlReader(new StringReader("<!DOCTYPE r [" + declarations + "]><r item='picture'/>"), allowDtd: true, historicalExperimentalSemantics: true);
        valid.Read().ShouldBeTrue(); valid.Read().ShouldBeTrue();
        valid.GetAttribute("item").ShouldBe("picture");
        valid.Dtd!.Attributes[("r", "item")].Type.ShouldBe(DtdAttributeType.Entity);
        valid.Read().ShouldBeFalse();

        // This reader does not perform validating entity/notation checks.
        using var missing = new Utf16ConformanceXmlReader(new StringReader("<!DOCTYPE r [<!ATTLIST r item ENTITY #IMPLIED>]><r item='missing'/>"), allowDtd: true, historicalExperimentalSemantics: true);
        missing.Read().ShouldBeTrue(); missing.Read().ShouldBeTrue();
        missing.GetAttribute("item").ShouldBe("missing");
        missing.Read().ShouldBeFalse();
    }

    [Test]
    public void First_entity_binding_wins_across_internal_parsed_external_and_unparsed_kinds()
    {
        const string subset = "<!NOTATION n SYSTEM 'n'><!ENTITY e 'first'><!ENTITY e SYSTEM 'ignored'><!ENTITY x SYSTEM 'external'><!ENTITY x 'ignored'><!ENTITY u SYSTEM 'unparsed' NDATA n><!ENTITY u 'ignored'>";
        using var source = new StringReader(subset);
        using var input = new Utf16ParserInput(source, bufferSize: 1);
        var model = new InternalSubsetReader(input).ReadModel();
        model.Entities[("e", false)].Text.ShouldBe("first");
        model.Entities[("e", false)].SystemId.ShouldBeNull();
        model.Entities[("x", false)].SystemId.ShouldBe("external");
        model.Entities[("x", false)].IsUnparsed.ShouldBeFalse();
        model.Entities[("u", false)].SystemId.ShouldBe("unparsed");
        model.Entities[("u", false)].IsUnparsed.ShouldBeTrue();
    }
    [TestCase(false,"SYSTEM ''",null,"")]
    [TestCase(true,"SYSTEM ''",null,"")]
    [TestCase(true,"PUBLIC '  public  ' 'relative%23&literal;'","  public  ","relative%23&literal;")]
    [TestCase(false,"PUBLIC '' ''","","")]
    public void General_and_parameter_identifiers_preserve_nullness_and_literal_text(bool parameter, string identifier, string? publicId, string systemId)
    {
        foreach (int buffer in new[] { 1, 2, 7, 64 })
        {
            string subset = $"\n<!ENTITY {(parameter ? "% " : "")}é {identifier}>";
            using var input = new Utf16ParserInput(new StringReader(subset), baseUri: "not a URI []", bufferSize: buffer);
            var entity = new InternalSubsetReader(input).ReadModel().Entities[("é", parameter)];
            entity.IsExternal.ShouldBeTrue(); entity.IsUnparsed.ShouldBeFalse();
            entity.PublicId.ShouldBe(publicId); entity.SystemId.ShouldBe(systemId);
            entity.IsParameter.ShouldBe(parameter);
            entity.Origin!.Value.Location.ShouldBe(new SourceLocation("not a URI []", 2, 1, 0));
            entity.Line.ShouldBe(entity.Origin.Value.Location.Line);
            entity.Column.ShouldBe(entity.Origin.Value.Location.Column);
        }
    }
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    public void Every_effective_binding_kind_survives_every_later_binding_kind(int first)
    {
        string[] definitions = ["<!ENTITY e 'first'>", "<!ENTITY e SYSTEM 'external'>", "<!ENTITY e SYSTEM 'unparsed' NDATA n>"];
        foreach (int later in new[] { 0, 1, 2 })
        foreach (int buffer in new[] { 1, 7, 64 })
        {
            string document = "<!DOCTYPE r [" + definitions[first] + definitions[later] + "<!ENTITY % e SYSTEM 'separate'>]><r>&e;</r>";
            using var reader = new Utf16ConformanceXmlReader(new StringReader(document), true, bufferSize: buffer, historicalExperimentalSemantics: true);
            reader.Read().ShouldBeTrue(); reader.Read().ShouldBeTrue();
            var entity = reader.Dtd!.Entities[("e", false)];
            entity.IsExternal.ShouldBe(first != 0); entity.IsUnparsed.ShouldBe(first == 2);
            reader.Dtd.Entities[("e", true)].IsExternal.ShouldBeTrue();
            if (first == 0)
            { reader.Read().ShouldBeTrue(); reader.Value.ShouldBe("first"); while (reader.Read()) { } }
            else ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.Read()).Code.ShouldBe(first == 1 ? ParserErrorCode.ExternalResource : ParserErrorCode.UnparsedEntityReference);
        }
    }

    [Test]
    public void Nested_reused_parameter_entities_keep_first_declaration_invocation_origin()
    {
        const string subset = "<!ENTITY % inner \"<!ENTITY e SYSTEM 'relative'>\"><!ENTITY % outer '&#37;inner;'>%outer;%outer;";
        using var input = new Utf16ParserInput(new StringReader(subset), bufferSize: 1, baseUri: "declared-here");
        var model = new InternalSubsetReader(input).ReadModel();
        var entity = model.Entities[("e", false)];
        entity.Origin!.Value.IsFromParameterEntity.ShouldBeTrue();
        entity.Origin.Value.Location.EntityId.ShouldBe(2); // First outer->inner invocation, not later duplicate.
        entity.BaseUri.ShouldBe("declared-here");
        entity.SystemId.ShouldBe("relative");
        input.EntityDepth.ShouldBe(0);
    }

    private static void AssertEntity(DtdModel model, string name, string text, string? publicId, string? systemId, string? notation, bool unparsed, bool external)
    {
        var entity = model.Entities[(name, false)];
        entity.Text.ShouldBe(text);
        entity.PublicId.ShouldBe(publicId);
        entity.SystemId.ShouldBe(systemId);
        entity.NotationName.ShouldBe(notation);
        entity.IsUnparsed.ShouldBe(unparsed);
        entity.IsExternal.ShouldBe(external);
        entity.BaseUri.ShouldBe("subset");
        entity.Origin.ShouldNotBeNull();
        entity.Origin!.Value.Location.BaseUri.ShouldBe("subset");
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

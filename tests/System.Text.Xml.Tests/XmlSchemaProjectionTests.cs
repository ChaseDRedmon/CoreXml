using System.Reflection;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Schema;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using System.Xml.Schema;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class XmlSchemaProjectionTests
{
    private const string Nil = " xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'";

    // Compile the public result, not a separately reconstructed schema. Neither reader can resolve URLs.
    private static XmlSchemaSet Compile(XmlTypeInfo info, XmlSerializerOptions options)
    {
        var schemas = new XmlSchemaSet { XmlResolver = null };
        using var input = XmlReader.Create(new StringReader(XmlSchemaProjection.Export(info, options)),
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        schemas.Add(null, input);
        schemas.Compile();
        Assert.True(schemas.IsCompiled);
        return schemas;
    }

    private static bool Valid(XmlSchemaSet schemas, string xml)
    {
        var errors = new List<string>();
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
            ValidationType = ValidationType.Schema, Schemas = schemas,
            // Unknown roots may produce only a warning; those must fail validation too.
            ValidationFlags = XmlSchemaValidationFlags.ReportValidationWarnings
        };
        settings.ValidationEventHandler += (_, e) => errors.Add(e.Message);
        using var reader = XmlReader.Create(new StringReader(xml), settings);
        while (reader.Read()) { }
        return errors.Count == 0;
    }

    private static XmlPropertyInfo Property(string name, Type type, object? value,
        XmlMemberKind kind = XmlMemberKind.Element, bool required = false, int order = 0,
        Func<object, object?, bool>? predicate = null, bool nullable = true,
        XmlIgnoreCondition? ignore = null) => new(name, type, _ => value, null, kind, "", required,
            order, predicate, nullable && (type == typeof(string) || Nullable.GetUnderlyingType(type) is not null),
            nullable && (type == typeof(string) || Nullable.GetUnderlyingType(type) is not null), ignore);

    private static XmlTypeInfo<ProjectionModel> Info(params XmlPropertyInfo[] properties) =>
        new("record", () => new ProjectionModel(), properties);

    private static async Task AssertOutputs(XmlSchemaSet schemas, XmlTypeInfo<ProjectionModel> info, XmlSerializerOptions options, ProjectionModel value)
    {
        Assert.True(Valid(schemas, Serializer.Serialize(value, options, info)));
        using var stream = new MemoryStream();
        await Serializer.SerializeAsync(stream, value, options, info);
        Assert.True(Valid(schemas, Encoding.UTF8.GetString(stream.ToArray())));
    }

    // Literal wire contracts: no declaration or indentation, fixed xmlns/attribute order,
    // and a space before each empty-element close, as in the prior framework output.
    [Fact]
    public void Empty_projection_has_literal_schema_output()
    {
        Assert.Equal(
            """<xs:schema elementFormDefault="unqualified" attributeFormDefault="unqualified" xmlns:xs="http://www.w3.org/2001/XMLSchema"><xs:element name="record"><xs:complexType><xs:sequence /></xs:complexType></xs:element></xs:schema>""",
            XmlSchemaProjection.Export(Info(), new()));
    }

    [Fact]
    public void Ordered_elements_and_attributes_have_literal_schema_output()
    {
        var info = Info(Property("last", typeof(int), 3, order: 10),
            Property("z", typeof(bool), true, XmlMemberKind.Attribute, required: true, order: 20),
            Property("b", typeof(int), 2), Property("a", typeof(int), 1),
            Property("first", typeof(bool), false, order: -10),
            Property("label", typeof(string), "ok", XmlMemberKind.Attribute, order: -20));
        Assert.Equal(
            """<xs:schema elementFormDefault="unqualified" attributeFormDefault="unqualified" xmlns:xs="http://www.w3.org/2001/XMLSchema"><xs:element name="record"><xs:complexType><xs:sequence><xs:element name="first" type="xs:boolean" minOccurs="1" nillable="false" /><xs:element name="b" type="xs:int" minOccurs="1" nillable="false" /><xs:element name="a" type="xs:int" minOccurs="1" nillable="false" /><xs:element name="last" type="xs:int" minOccurs="1" nillable="false" /></xs:sequence><xs:attribute name="label" type="xs:string" use="optional" /><xs:attribute name="z" type="xs:boolean" use="required" /></xs:complexType></xs:element></xs:schema>""",
            XmlSchemaProjection.Export(info, new()));
    }

    [Fact]
    public void Omitted_conditional_and_nillable_members_have_literal_schema_output()
    {
        var info = Info(Property("omitted", typeof(int), 5, ignore: XmlIgnoreCondition.WhenWriting),
            Property("hidden", typeof(bool), true, XmlMemberKind.Attribute, ignore: XmlIgnoreCondition.WhenWriting),
            Property("conditional", typeof(int), 1, predicate: (_, _) => false),
            Property("nil", typeof(string), null),
            Property("optional", typeof(int?), null, ignore: XmlIgnoreCondition.WhenWritingNull),
            Property("required", typeof(bool?), null, required: true, ignore: XmlIgnoreCondition.WhenWriting));
        Assert.Equal(
            """<xs:schema elementFormDefault="unqualified" attributeFormDefault="unqualified" xmlns:xs="http://www.w3.org/2001/XMLSchema"><xs:element name="record"><xs:complexType><xs:sequence><xs:element name="conditional" type="xs:int" minOccurs="0" nillable="false" /><xs:element name="nil" type="xs:string" minOccurs="1" nillable="true" /><xs:element name="optional" type="xs:int" minOccurs="0" nillable="false" /><xs:element name="required" type="xs:boolean" minOccurs="1" nillable="true" /></xs:sequence></xs:complexType></xs:element></xs:schema>""",
            XmlSchemaProjection.Export(info, new()));
    }

    [Fact]
    public void Fourth_edition_Bmp_names_have_literal_schema_output()
    {
        var info = Info(Property("café", typeof(string), "ok"),
            Property("état", typeof(bool), true, XmlMemberKind.Attribute));
        Assert.Equal(
            """<xs:schema elementFormDefault="unqualified" attributeFormDefault="unqualified" xmlns:xs="http://www.w3.org/2001/XMLSchema"><xs:element name="record"><xs:complexType><xs:sequence><xs:element name="café" type="xs:string" minOccurs="1" nillable="true" /></xs:sequence><xs:attribute name="état" type="xs:boolean" use="optional" /></xs:complexType></xs:element></xs:schema>""",
            XmlSchemaProjection.Export(info, new() { XmlEdition = Xml10Edition.Fourth }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Manual_and_genuine_generated_definitions_validate_real_outputs_and_literal_controls(bool generated)
    {
        XmlTypeInfo<ProjectionModel> info = generated ? ProjectionContext.Default.Entry : Info(
            Property("last", typeof(int?), null, order: 10),
            Property("enabled", typeof(bool), true, XmlMemberKind.Attribute, required: true),
            Property("first", typeof(int), int.MinValue, order: -10),
            Property("label", typeof(string), "<&\"", order: 0));
        var options = new XmlSerializerOptions();
        var schemas = Compile(info, options);
        await AssertOutputs(schemas, info, options, new ProjectionModel { First = int.MinValue, Label = "<&\"", Enabled = true });
        Assert.True(Valid(schemas, "<record enabled='1'><first>-2147483648</first><label/><last>2147483647</last></record>"));
        Assert.True(Valid(schemas, $"<record enabled='false'><first>0</first><label{Nil}/><last{Nil}/></record>"));
        foreach (var xml in new[]
        {
            "<record><first>0</first><label/><last>0</last></record>",
            "<record enabled='yes'><first>0</first><label/><last>0</last></record>",
            "<record enabled='true'><first>2147483648</first><label/><last>0</last></record>",
            "<record enabled='true'><label/><first>0</first><last>0</last></record>",
            "<record enabled='true'><first>0</first><label/></record>",
            "<record enabled='true'><first>0</first><label/><last>0</last><last>1</last></record>",
            "<record enabled='true' extra='x'><first>0</first><label/><last>0</last></record>",
            "<record xmlns='urn:wrong' enabled='true'><first xmlns=''>0</first><label xmlns=''/><last xmlns=''>0</last></record>",
            "<record enabled='true'><first xmlns='urn:wrong'>0</first><label/><last>0</last></record>",
            "<record xmlns:w='urn:wrong' w:enabled='true'><first>0</first><label/><last>0</last></record>",
            "<record enabled='true'><first>0</first><label/><last>0</last><unexpected/></record>",
            "<wrong enabled='true'><first>0</first><label/><last>0</last></wrong>",
            $"<record enabled='true'><first{Nil}/><label/><last>0</last></record>",
            $"<record{Nil}/>"
        }) Assert.False(Valid(schemas, xml), xml);
        // Null roots can serialize, but are explicitly outside the successful nonnull-root projection domain.
        Assert.False(Valid(schemas, Serializer.Serialize<ProjectionModel>(null!, options, info)));
    }

    [Fact]
    public async Task Stable_ties_attributes_first_and_predicate_overapproximation()
    {
        var info = Info(Property("b", typeof(int), 2), Property("a", typeof(int), 1),
            Property("flag", typeof(bool?), true, XmlMemberKind.Attribute, order: 100),
            Property("conditional", typeof(bool), false, predicate: (_, _) => false),
            Property("omitted", typeof(int), 5, ignore: XmlIgnoreCondition.WhenWriting));
        var options = new XmlSerializerOptions();
        var schemas = Compile(info, options);
        Assert.Equal("<record flag=\"true\"><b>2</b><a>1</a></record>", Serializer.Serialize(new ProjectionModel(), options, info));
        await AssertOutputs(schemas, info, options, new());
        Assert.True(Valid(schemas, "<record><b>2</b><a>1</a><conditional>true</conditional></record>"));
        Assert.False(Valid(schemas, "<record><a>1</a><b>2</b></record>"));
        Assert.False(Valid(schemas, "<record><b>2</b><a>1</a><omitted>5</omitted></record>"));
    }

    [Theory]
    [InlineData(XmlIgnoreCondition.Never, false)]
    [InlineData(XmlIgnoreCondition.WhenWritingNull, false)]
    [InlineData(XmlIgnoreCondition.WhenWritingDefault, false)]
    [InlineData(XmlIgnoreCondition.Never, true)]
    public async Task Actual_options_local_override_required_null_and_optional_attributes(XmlIgnoreCondition condition, bool legacy)
    {
        var info = Info(Property("required", typeof(string), null, required: true),
            Property("optional", typeof(string), null),
            Property("kept", typeof(int), 0, ignore: XmlIgnoreCondition.Never),
            Property("attr", typeof(int?), null, XmlMemberKind.Attribute));
        var options = new XmlSerializerOptions { DefaultIgnoreCondition = condition, IgnoreNullValues = legacy };
        var schemas = Compile(info, options);
        await AssertOutputs(schemas, info, options, new());
        bool omitted = legacy || condition != XmlIgnoreCondition.Never;
        Assert.Equal(omitted, Valid(schemas, $"<record><required{Nil}/><kept>0</kept></record>"));
        Assert.False(Valid(schemas, "<record><kept>0</kept></record>"));
        Assert.False(Valid(schemas, $"<record><required{Nil}/><kept>0</kept><optional/></record>"));
    }

    [Fact]
    public async Task Required_predicate_and_nonnullable_null_failures_are_not_output_promises()
    {
        foreach (var property in new[]
        {
            Property("value", typeof(int), 1, required: true, predicate: (_, _) => false),
            Property("value", typeof(string), null, required: true, nullable: false),
            Property("value", typeof(string), null, XmlMemberKind.Attribute, required: true)
        })
        {
            var info = Info(property);
            var options = new XmlSerializerOptions { RespectNullableAnnotations = true };
            _ = Compile(info, options);
            Assert.Throws<XmlProcessingException>(() => Serializer.Serialize(new ProjectionModel(), options, info));
            using var stream = new MemoryStream();
            await Assert.ThrowsAsync<XmlProcessingException>(() => Serializer.SerializeAsync(stream, new ProjectionModel(), options, info));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Malformed_attribute_getters_reject_wrong_runtime_scalar_types_sync_and_async(bool nullable)
    {
        foreach (var pair in new[] { (typeof(int), (object)"12"), (typeof(bool), (object)1), (typeof(string), (object)12) })
        {
            var type = nullable && pair.Item1.IsValueType ? typeof(Nullable<>).MakeGenericType(pair.Item1) : pair.Item1;
            var info = Info(Property("value", type, pair.Item2, XmlMemberKind.Attribute));
            var options = new XmlSerializerOptions();
            _ = Compile(info, options);
            Assert.Throws<ArgumentException>(() => Serializer.Serialize(new ProjectionModel(), options, info));
            using var stream = new MemoryStream();
            await Assert.ThrowsAsync<ArgumentException>(() => Serializer.SerializeAsync(stream, new ProjectionModel(), options, info));
        }
    }

    [Theory]
    [InlineData(typeof(int))]
    [InlineData(typeof(bool))]
    public async Task Null_from_declared_value_getters_matches_optional_attribute_and_legacy_element_omission(Type type)
    {
        var info = Info(Property("attribute", type, null, XmlMemberKind.Attribute),
            Property("element", type, null));
        var options = new XmlSerializerOptions { IgnoreNullValues = true };
        var schemas = Compile(info, options);
        Assert.Equal("<record />", Serializer.Serialize(new ProjectionModel(), options, info));
        await AssertOutputs(schemas, info, options, new());
        Assert.True(Valid(schemas, "<record/>"));
        Assert.False(Valid(schemas, $"<record><element{Nil}/></record>"));

        // Without legacy omission the value-typed element is still required and non-nillable.
        var strictSchemas = Compile(info, new XmlSerializerOptions());
        Assert.False(Valid(strictSchemas, "<record/>"));
        Assert.False(Valid(strictSchemas, $"<record><element{Nil}/></record>"));
        var required = Info(Property("attribute", type, null, XmlMemberKind.Attribute, required: true));
        var requiredOptions = new XmlSerializerOptions { IgnoreNullValues = true };
        var requiredSchemas = Compile(required, requiredOptions);
        Assert.False(Valid(requiredSchemas, "<record/>"));
        Assert.Throws<XmlProcessingException>(() => Serializer.Serialize(new ProjectionModel(), requiredOptions, required));
        using var stream = new MemoryStream();
        await Assert.ThrowsAsync<XmlProcessingException>(() => Serializer.SerializeAsync(stream, new ProjectionModel(), requiredOptions, required));
        Assert.True(stream.CanWrite);
    }

    [Fact]
    public void Export_never_executes_factories_accessors_predicates_hooks_resolvers_or_converter_factories()
    {
        static object Fail() => throw new InvalidOperationException("model probe");
        var info = new XmlTypeInfo(typeof(ProjectionModel), "record", Fail,
            [new XmlPropertyInfo("value", typeof(int), _ => Fail(), (_, _) => Fail(), XmlMemberKind.Element,
                "", false, 0, (_, _) => throw new InvalidOperationException("predicate probe"))], "",
            _ => Fail(), _ => Fail(), _ => Fail(), _ => Fail());
        var options = new XmlSerializerOptions { TypeInfoResolver = new RejectResolver() };
        _ = Compile(info, options);
        Assert.True(options.IsReadOnly);
        var converters = new XmlSerializerOptions();
        converters.Converters.Add(new RejectConverter());
        Assert.Throws<NotSupportedException>(() => XmlSchemaProjection.Export(info, converters));
        Assert.False(converters.IsReadOnly);
    }

    [Fact]
    public async Task Nullable_annotations_control_nil_not_presence_and_local_Never_overrides_legacy_null_omission()
    {
        var info = Info(Property("value", typeof(string), "ok", nullable: false, ignore: XmlIgnoreCondition.Never));
        var options = new XmlSerializerOptions { RespectNullableAnnotations = true, IgnoreNullValues = true };
        var schemas = Compile(info, options);
        await AssertOutputs(schemas, info, options, new());
        Assert.True(Valid(schemas, "<record><value/></record>"));
        Assert.False(Valid(schemas, "<record/>"));
        Assert.False(Valid(schemas, $"<record><value{Nil}/></record>"));
    }

    [Fact]
    public void Custom_Type_wrappers_are_rejected_without_querying_the_wrapper()
    {
        var root = new ProbeType(typeof(ProjectionModel));
        var member = new ProbeType(typeof(int));
        var rootInfo = new XmlTypeInfo(root, "record", null, []);
        var memberInfo = Info(Property("value", member, 1));
        root.Armed = member.Armed = true;
        Assert.Throws<NotSupportedException>(() => XmlSchemaProjection.Export(rootInfo, new()));
        Assert.Throws<NotSupportedException>(() => XmlSchemaProjection.Export(memberInfo, new()));
    }

    private sealed class ProbeType(Type type) : TypeDelegator(type)
    {
        public bool Armed { get; set; }
        public override Type UnderlyingSystemType => Armed ? throw new InvalidOperationException("Type probe") : base.UnderlyingSystemType;
        public override string Name => Armed ? throw new InvalidOperationException("Type probe") : base.Name;
    }

    [Fact]
    public void Bounds_and_excluded_contracts_reject_without_replacing_the_public_definition()
    {
        _ = Compile(new XmlTypeInfo(typeof(ProjectionModel), new string('r', 256), null, []), new());
        _ = Compile(Info(Property(new string('p', 256), typeof(string), "")), new());
        _ = Compile(Info(Enumerable.Range(0, 64).Select(i => Property("p" + i, typeof(int), i)).ToArray()), new());
        foreach (var info in new XmlTypeInfo[]
        {
            Info(Enumerable.Range(0, 65).Select(i => Property("p" + i, typeof(int), i)).ToArray()),
            Info(Property(new string('a', 257), typeof(int), 0)),
            Info(Property("value", typeof(long), 0L)),
            Info(Property("value", typeof(string), "", XmlMemberKind.Text)),
            new XmlTypeInfo(typeof(ProjectionModel), "record", null, [], "urn:excluded"),
            new XmlTypeInfo(typeof(List<int>), "record", null, []),
            new XmlTypeInfo(typeof(object), "record", null, []),
            new XmlTypeInfo(new TypeDelegator(typeof(ProjectionModel)), "record", null, []),
            Info(Property("value", new TypeDelegator(typeof(int)), 1))
        })
        {
            var options = new XmlSerializerOptions();
            Assert.Throws<NotSupportedException>(() => XmlSchemaProjection.Export(info, options));
            Assert.True(options.IsReadOnly);
        }
        Assert.Throws<NotSupportedException>(() => XmlSchemaProjection.Export(Info(Property("p", typeof(int), 1)), new() { MaxDepth = 1 }));
        _ = Compile(Info(Property("p", typeof(int), 1, ignore: XmlIgnoreCondition.WhenWriting)), new() { MaxDepth = 1 });
        Assert.Throws<NotSupportedException>(() => XmlSchemaProjection.Export(Info(), new() { IgnoreReferenceCycles = true }));
        Assert.Throws<ArgumentNullException>(() => XmlSchemaProjection.Export(null!, new()));
        Assert.Throws<ArgumentNullException>(() => XmlSchemaProjection.Export(Info(), null!));
    }

    private sealed class RejectResolver : IXmlTypeInfoResolver
    {
        public XmlTypeInfo? GetTypeInfo(Type type) => throw new InvalidOperationException("resolver probe");
    }
    private sealed class RejectConverter : XmlConverterFactory
    {
        public override bool CanConvert(Type typeToConvert) => throw new InvalidOperationException("converter probe");
        public override XmlConverter? CreateConverter(Type typeToConvert, XmlSerializerOptions options) => throw new InvalidOperationException("converter probe");
    }
}

[XmlRoot("record")]
public sealed class ProjectionModel
{
    [XmlElement("last"), XmlPropertyOrder(10)] public int? Last { get; set; }
    [XmlAttribute("enabled"), XmlRequired] public bool Enabled { get; set; }
    [XmlElement("first"), XmlPropertyOrder(-10)] public int First { get; set; }
    [XmlElement("label")] public string? Label { get; set; }
}

[XmlSerializable(typeof(ProjectionModel), TypeInfoPropertyName = "Entry")]
public partial class ProjectionContext : XmlSerializerContext;

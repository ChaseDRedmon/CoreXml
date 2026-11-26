using System.Xml;
using System.Xml.Schema;
using Xunit;

namespace SystemTextXml.Tests;

// Independent hand-written XSD 1.0 Second Edition controls, NOT original W3C suite cases.
// Normative rule mapping and limits: docs/XSD-PROFILES.md.
public sealed class XsdSemanticControlsTests
{
    private const string Facets = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
          <xs:element name="amount">
            <xs:simpleType><xs:restriction base="xs:decimal">
              <xs:minInclusive value="1.25"/><xs:maxInclusive value="9.75"/>
              <xs:fractionDigits value="2"/>
            </xs:restriction></xs:simpleType>
          </xs:element>
        </xs:schema>
        """;

    [Theory]
    [InlineData("1.25", true)]
    [InlineData("9.75", true)]
    [InlineData("5.50", true)]
    [InlineData("1.24", false)]
    [InlineData("9.76", false)]
    [InlineData("5.501", false)]
    public void DecimalRestrictionChecksValueSpaceAndInclusiveBoundaries(string value, bool valid)
    {
        var schemas = Compile(Facets);
        AssertOutcome(schemas, $"<amount>{value}</amount>", valid);
    }

    private const string Identity = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                   xmlns:c="urn:controls:catalog" targetNamespace="urn:controls:catalog"
                   elementFormDefault="qualified" attributeFormDefault="qualified">
          <xs:element name="catalog">
            <xs:complexType><xs:sequence>
              <xs:element name="item" minOccurs="0" maxOccurs="unbounded">
                <xs:complexType><xs:attribute name="id" type="xs:int" use="required"/></xs:complexType>
              </xs:element>
              <xs:element name="use" minOccurs="0" maxOccurs="unbounded">
                <xs:complexType><xs:attribute name="ref" type="xs:int" use="required"/></xs:complexType>
              </xs:element>
            </xs:sequence></xs:complexType>
            <xs:key name="itemKey"><xs:selector xpath="c:item"/><xs:field xpath="@c:id"/></xs:key>
            <xs:keyref name="itemReference" refer="c:itemKey">
              <xs:selector xpath="c:use"/><xs:field xpath="@c:ref"/>
            </xs:keyref>
          </xs:element>
        </xs:schema>
        """;

    [Theory]
    // Different instance prefixes must still match the schema's expanded names.
    [InlineData("<p:item p:id='01'/><p:use p:ref='1'/>", true)]
    [InlineData("<p:item p:id='1'/><p:use p:ref='2'/>", false)]
    [InlineData("<p:item p:id='1'/><p:item p:id='01'/>", false)]
    public void QualifiedKeyAndKeyrefUseNamespacesAndTypedEquality(string content, bool valid)
    {
        var schemas = Compile(Identity);
        AssertOutcome(schemas, $"<p:catalog xmlns:p='urn:controls:catalog'>{content}</p:catalog>", valid);
    }

    private const string Values = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
          <xs:element name="values"><xs:complexType>
            <xs:attribute name="suggested" type="xs:int" default="007"/>
            <xs:attribute name="locked" type="xs:int" fixed="009"/>
          </xs:complexType></xs:element>
        </xs:schema>
        """;

    [Theory]
    // System.Xml exposes synthesized xs:int attributes in canonical lexical form;
    // explicit attributes retain their source spelling even when the typed value agrees.
    [InlineData("<values/>", "7", 7, "9", true)]
    [InlineData("<values suggested='008' locked='+009'/>", "008", 8, "+009", false)]
    public void DefaultAndFixedExposeLexicalAndTypedReaderInformation(
        string xml, string suggestedLexical, int suggested, string lockedLexical, bool suppliedBySchema)
    {
        var schemas = Compile(Values);
        using var reader = CreateReader(schemas, xml);
        Assert.Equal(XmlNodeType.Element, reader.MoveToContent());
        AssertTypedAttribute(reader, "suggested", suggestedLexical, suggested, suppliedBySchema);
        AssertTypedAttribute(reader, "locked", lockedLexical, 9, suppliedBySchema);
        reader.MoveToElement();
        while (reader.Read()) { }
    }

    [Fact]
    public void FixedRejectsDifferentTypedValueButDefaultAllowsOverride()
    {
        var schemas = Compile(Values);
        AssertOutcome(schemas, "<values suggested='8' locked='9'/>", true);
        AssertOutcome(schemas, "<values suggested='8' locked='10'/>", false);
    }

    private static void AssertTypedAttribute(XmlReader reader, string name, string lexical, int value, bool isDefault)
    {
        Assert.True(reader.MoveToAttribute(name));
        Assert.Equal(lexical, reader.Value);
        Assert.Equal(isDefault, reader.IsDefault);
        var info = reader.SchemaInfo;
        Assert.NotNull(info);
        Assert.Equal(XmlSchemaValidity.Valid, info.Validity);
        Assert.Equal(isDefault, info.IsDefault);
        Assert.NotNull(info.SchemaAttribute);
        Assert.Equal(XmlTypeCode.Int, info.SchemaType!.TypeCode);
        Assert.Equal(typeof(int), reader.ValueType);
        var typed = Assert.IsType<int>(reader.ReadContentAsObject());
        Assert.Equal(value, typed);
        // Explicit canonicalization of the reader's typed value, not a claim that Value is rewritten.
        Assert.Equal(value == 9 ? "9" : value == 8 ? "8" : "7", XmlConvert.ToString(typed));
    }

    private const string Importer = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" xmlns:t="urn:controls:types">
          <xs:import namespace="urn:controls:types"/>
          <xs:element name="count" type="t:Count"/>
        </xs:schema>
        """;
    private const string Imported = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:controls:types">
          <xs:simpleType name="Count"><xs:restriction base="xs:int">
            <xs:minInclusive value="0"/>
          </xs:restriction></xs:simpleType>
        </xs:schema>
        """;

    [Fact]
    public void ImportRequiresExplicitPreloadedDependencyBeforeInstanceValidation()
    {
        // Missing referenced type is a schema compilation failure, not an invalid instance.
        Assert.Throws<XmlSchemaException>(() => Compile(Importer));
        var schemas = Compile(Imported, Importer);
        Assert.Equal(2, schemas.Count);
        AssertOutcome(schemas, "<count>0</count>", true);
        AssertOutcome(schemas, "<count>-1</count>", false);
    }

    private static XmlSchemaSet Compile(params string[] sources)
    {
        var schemas = new XmlSchemaSet { XmlResolver = null };
        foreach (var source in sources)
        {
            using var reader = XmlReader.Create(new StringReader(source), SecureSettings());
            schemas.Add(null, reader);
        }
        // No handler: schema errors throw and cannot become instance outcomes.
        schemas.Compile();
        Assert.True(schemas.IsCompiled);
        return schemas;
    }

    private static XmlReaderSettings SecureSettings() => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = 16384
    };

    private static XmlReader CreateReader(XmlSchemaSet schemas, string xml, List<XmlSeverityType>? events = null)
    {
        Assert.True(schemas.IsCompiled);
        var settings = SecureSettings();
        settings.ValidationType = ValidationType.Schema;
        settings.Schemas = schemas;
        // Assign explicitly: identity processing is essential; inline schemas/location hints stay off.
        settings.ValidationFlags = XmlSchemaValidationFlags.ProcessIdentityConstraints |
                                   XmlSchemaValidationFlags.ReportValidationWarnings;
        if (events is not null)
            settings.ValidationEventHandler += (_, e) => events.Add(e.Severity);
        return XmlReader.Create(new StringReader(xml), settings);
    }

    private static void AssertOutcome(XmlSchemaSet schemas, string xml, bool valid)
    {
        var events = new List<XmlSeverityType>();
        using var reader = CreateReader(schemas, xml, events);
        while (reader.Read()) { }
        if (valid)
            Assert.Empty(events);
        else
            Assert.Contains(XmlSeverityType.Error, events);
    }
}

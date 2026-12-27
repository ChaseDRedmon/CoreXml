using System.Xml;
using System.Xml.Schema;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// Independent hand-written XSD 1.0 Second Edition controls, NOT original W3C suite cases.
// Normative rule mapping and limits: docs/CONFORMANCE.md.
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
    [TestCase("1.25",true)]
    [TestCase("9.75",true)]
    [TestCase("5.50",true)]
    [TestCase("1.24",false)]
    [TestCase("9.76",false)]
    [TestCase("5.501",false)]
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
    // Different instance prefixes must still match the schema's expanded names.
    [TestCase("<p:item p:id='01'/><p:use p:ref='1'/>",true)]
    [TestCase("<p:item p:id='1'/><p:use p:ref='2'/>",false)]
    [TestCase("<p:item p:id='1'/><p:item p:id='01'/>",false)]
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
    // System.Xml exposes synthesized xs:int attributes in canonical lexical form;
    // explicit attributes retain their source spelling even when the typed value agrees.
    [TestCase("<values/>","7",7,"9",true)]
    [TestCase("<values suggested='008' locked='+009'/>","008",8,"+009",false)]
    public void DefaultAndFixedExposeLexicalAndTypedReaderInformation(
        string xml, string suggestedLexical, int suggested, string lockedLexical, bool suppliedBySchema)
    {
        var schemas = Compile(Values);
        using var reader = CreateReader(schemas, xml);
        reader.MoveToContent().ShouldBe(XmlNodeType.Element);
        AssertTypedAttribute(reader, "suggested", suggestedLexical, suggested, suppliedBySchema);
        AssertTypedAttribute(reader, "locked", lockedLexical, 9, suppliedBySchema);
        reader.MoveToElement();
        while (reader.Read()) { }
    }

    [Test]
    public void FixedRejectsDifferentTypedValueButDefaultAllowsOverride()
    {
        var schemas = Compile(Values);
        AssertOutcome(schemas, "<values suggested='8' locked='9'/>", true);
        AssertOutcome(schemas, "<values suggested='8' locked='10'/>", false);
    }

    private static void AssertTypedAttribute(XmlReader reader, string name, string lexical, int value, bool isDefault)
    {
        reader.MoveToAttribute(name).ShouldBeTrue();
        reader.Value.ShouldBe(lexical);
        reader.IsDefault.ShouldBe(isDefault);
        var info = reader.SchemaInfo;
        info.ShouldNotBeNull();
        info.Validity.ShouldBe(XmlSchemaValidity.Valid);
        info.IsDefault.ShouldBe(isDefault);
        info.SchemaAttribute.ShouldNotBeNull();
        info.SchemaType!.TypeCode.ShouldBe(XmlTypeCode.Int);
        reader.ValueType.ShouldBe(typeof(int));
        var typed = reader.ReadContentAsObject().ShouldBeOfType<int>();
        typed.ShouldBe(value);
        // Explicit canonicalization of the reader's typed value, not a claim that Value is rewritten.
        XmlConvert.ToString(typed).ShouldBe(value == 9 ? "9" : value == 8 ? "8" : "7");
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

    [Test]
    public void ImportRequiresExplicitPreloadedDependencyBeforeInstanceValidation()
    {
        // Missing referenced type is a schema compilation failure, not an invalid instance.
        ShouldlyTestExtensions.ShouldThrowExact<XmlSchemaException>(() => Compile(Importer));
        var schemas = Compile(Imported, Importer);
        schemas.Count.ShouldBe(2);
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
        schemas.IsCompiled.ShouldBeTrue();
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
        schemas.IsCompiled.ShouldBeTrue();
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
            events.ShouldBeEmpty();
        else
            events.ShouldContain(XmlSeverityType.Error);
    }
}

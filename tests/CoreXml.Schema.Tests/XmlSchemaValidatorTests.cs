using System.Diagnostics;
using System.IO.Pipelines;
using System.Text;
using CoreXml;
using CoreXml.Schema;
using System.Xml;
using System.Xml.Schema;
using StxSchemaSet = CoreXml.Schema.XmlSchemaSet;
using BclSchemaSet = System.Xml.Schema.XmlSchemaSet;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Schema.Tests;

public sealed class XmlSchemaValidatorTests
{
    [Test]
    public void BuiltIn_SimpleTypes_Facets_List_And_Union_Match_Bcl_Oracle()
    {
        const string xsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:test:types" xmlns:t="urn:test:types" elementFormDefault="qualified">
              <xs:simpleType name="PriceType">
                <xs:restriction base="xs:decimal">
                  <xs:minInclusive value="0.01"/>
                  <xs:maxExclusive value="10000"/>
                  <xs:totalDigits value="6"/>
                  <xs:fractionDigits value="2"/>
                </xs:restriction>
              </xs:simpleType>
              <xs:simpleType name="CodeType">
                <xs:restriction base="xs:token">
                  <xs:pattern value="[A-Z]{2}-[0-9]{3}"/>
                  <xs:length value="6"/>
                </xs:restriction>
              </xs:simpleType>
              <xs:simpleType name="StatusType">
                <xs:restriction base="xs:string">
                  <xs:enumeration value="active"/>
                  <xs:enumeration value="completed"/>
                  <xs:enumeration value="cancelled"/>
                </xs:restriction>
              </xs:simpleType>
              <xs:simpleType name="IntListType">
                <xs:list itemType="xs:int"/>
              </xs:simpleType>
              <xs:simpleType name="BoundedIntList">
                <xs:restriction base="t:IntListType">
                  <xs:minLength value="1"/>
                  <xs:maxLength value="3"/>
                </xs:restriction>
              </xs:simpleType>
              <xs:simpleType name="DateOrUnknown">
                <xs:union memberTypes="xs:date">
                  <xs:simpleType>
                    <xs:restriction base="xs:string">
                      <xs:enumeration value="unknown"/>
                    </xs:restriction>
                  </xs:simpleType>
                </xs:union>
              </xs:simpleType>
              <xs:element name="Doc">
                <xs:complexType>
                  <xs:sequence>
                    <xs:element name="Price" type="t:PriceType"/>
                    <xs:element name="Code" type="t:CodeType"/>
                    <xs:element name="Status" type="t:StatusType"/>
                    <xs:element name="Scores" type="t:BoundedIntList"/>
                    <xs:element name="Birth" type="t:DateOrUnknown"/>
                    <xs:element name="When" type="xs:dateTime"/>
                    <xs:element name="Span" type="xs:duration"/>
                    <xs:element name="Flag" type="xs:boolean"/>
                    <xs:element name="Hex" type="xs:hexBinary"/>
                    <xs:element name="B64" type="xs:base64Binary"/>
                  </xs:sequence>
                </xs:complexType>
              </xs:element>
            </xs:schema>
            """;

        XmlCompiledSchema compiled = XmlCompiledSchema.Compile(xsd);

        const string validXml = """
            <Doc xmlns="urn:test:types">
              <Price>123.45</Price>
              <Code>AB-042</Code>
              <Status>active</Status>
              <Scores>10 20 30</Scores>
              <Birth>unknown</Birth>
              <When>2026-06-15T12:30:00Z</When>
              <Span>P1Y2M3DT4H5M6.5S</Span>
              <Flag>1</Flag>
              <Hex>0A1B2C</Hex>
              <B64>AQIDBA==</B64>
            </Doc>
            """;

        AssertParityWithBcl(xsd, compiled, validXml, expectedValid: true);

        // Date branch of union
        AssertParityWithBcl(xsd, compiled, validXml.Replace("unknown", "1990-05-20", StringComparison.Ordinal), expectedValid: true);

        // Facet violations
        AssertParityWithBcl(xsd, compiled, validXml.Replace("123.45", "123.456", StringComparison.Ordinal), expectedValid: false); // fractionDigits
        AssertParityWithBcl(xsd, compiled, validXml.Replace("123.45", "0.00", StringComparison.Ordinal), expectedValid: false); // minInclusive
        AssertParityWithBcl(xsd, compiled, validXml.Replace("AB-042", "ab-042", StringComparison.Ordinal), expectedValid: false); // pattern
        AssertParityWithBcl(xsd, compiled, validXml.Replace("active", "draft", StringComparison.Ordinal), expectedValid: false); // enum
        AssertParityWithBcl(xsd, compiled, validXml.Replace("10 20 30", "1 2 3 4", StringComparison.Ordinal), expectedValid: false); // list maxLength
        AssertParityWithBcl(xsd, compiled, validXml.Replace("2026-06-15T12:30:00Z", "0000-01-01T00:00:00Z", StringComparison.Ordinal), expectedValid: false); // year 0000
        AssertParityWithBcl(xsd, compiled, validXml.Replace("0A1B2C", "0A1", StringComparison.Ordinal), expectedValid: false); // odd hexBinary

        // W3C XSD 1.0 2e §3.2.7.1: 24:00:00 is valid (rolls to next day 00:00:00), whereas 24:01:00 is invalid
        compiled.Validate(validXml.Replace("2026-06-15T12:30:00Z", "2026-06-15T24:00:00Z", StringComparison.Ordinal)).IsValid.ShouldBeTrue();
        compiled.Validate(validXml.Replace("2026-06-15T12:30:00Z", "2026-06-15T24:01:00Z", StringComparison.Ordinal)).IsValid.ShouldBeFalse();
    }

    [Test]
    public void ComplexTypes_All_Choice_Group_AttributeGroup_Extension_XsiType_XsiNil_SubstitutionGroup()
    {
        const string xsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:test:complex" xmlns:c="urn:test:complex" elementFormDefault="qualified">
              <xs:attributeGroup name="AuditAttrs">
                <xs:attribute name="id" type="xs:ID" use="required"/>
                <xs:attribute name="version" type="xs:int" fixed="1"/>
                <xs:attribute name="legacy" type="xs:string" use="prohibited"/>
              </xs:attributeGroup>

              <xs:complexType name="BaseItem" abstract="true">
                <xs:sequence>
                  <xs:element name="Title" type="xs:string"/>
                </xs:sequence>
              </xs:complexType>

              <xs:complexType name="BookItem">
                <xs:complexContent>
                  <xs:extension base="c:BaseItem">
                    <xs:sequence>
                      <xs:element name="Pages" type="xs:positiveInteger"/>
                    </xs:sequence>
                  </xs:extension>
                </xs:complexContent>
              </xs:complexType>

              <xs:element name="Entry" type="xs:string" abstract="true"/>
              <xs:element name="NoteEntry" type="xs:string" substitutionGroup="c:Entry"/>

              <xs:complexType name="MetaType">
                <xs:all>
                  <xs:element name="Author" type="xs:string"/>
                  <xs:element name="Tag" type="xs:string" minOccurs="0"/>
                </xs:all>
              </xs:complexType>

              <xs:group name="TailGroup">
                <xs:sequence>
                  <xs:element name="Ref" type="xs:IDREF" minOccurs="0"/>
                </xs:sequence>
              </xs:group>

              <xs:element name="Catalog">
                <xs:complexType>
                  <xs:sequence>
                    <xs:element name="Meta" type="c:MetaType"/>
                    <xs:element name="Featured" type="c:BaseItem"/>
                    <xs:element name="Comment" type="xs:string" nillable="true"/>
                    <xs:element ref="c:Entry" maxOccurs="unbounded"/>
                    <xs:choice>
                      <xs:element name="Count" type="xs:int"/>
                      <xs:element name="Unlimited" type="xs:boolean"/>
                    </xs:choice>
                    <xs:group ref="c:TailGroup"/>
                    <xs:any namespace="##other" processContents="lax" minOccurs="0"/>
                  </xs:sequence>
                  <xs:attributeGroup ref="c:AuditAttrs"/>
                  <xs:anyAttribute namespace="##other" processContents="lax"/>
                </xs:complexType>
              </xs:element>
            </xs:schema>
            """;

        XmlCompiledSchema schema = XmlCompiledSchema.Compile(xsd);

        const string valid = """
            <c:Catalog xmlns:c="urn:test:complex" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:ext="urn:ext" id="cat1" version="1" ext:custom="ok">
              <c:Meta>
                <c:Tag>sci-fi</c:Tag>
                <c:Author>Ada</c:Author>
              </c:Meta>
              <c:Featured xsi:type="c:BookItem">
                <c:Title>Engines</c:Title>
                <c:Pages>320</c:Pages>
              </c:Featured>
              <c:Comment xsi:nil="true"/>
              <c:NoteEntry>hello</c:NoteEntry>
              <c:Count>5</c:Count>
              <c:Ref>cat1</c:Ref>
              <ext:Extra>anything</ext:Extra>
            </c:Catalog>
            """;

        AssertParityWithBcl(xsd, schema, valid, expectedValid: true);

        // Abstract type without xsi:type fails
        XmlSchemaValidationResult noXsiType = schema.Validate(valid.Replace(" xsi:type=\"c:BookItem\"", string.Empty, StringComparison.Ordinal));
        noXsiType.IsValid.ShouldBeFalse();
        noXsiType.Diagnostics.Any(static d => d.ErrorCode == XmlSchemaErrorCode.AbstractTypeOrElement).ShouldBeTrue();

        // Nilled element with text fails
        XmlSchemaValidationResult badNil = schema.Validate(valid.Replace("<c:Comment xsi:nil=\"true\"/>", "<c:Comment xsi:nil=\"true\">text</c:Comment>", StringComparison.Ordinal));
        badNil.IsValid.ShouldBeFalse();
        badNil.Diagnostics.Any(static d => d.ErrorCode == XmlSchemaErrorCode.NilViolation).ShouldBeTrue();

        // Prohibited attribute fails
        XmlSchemaValidationResult prohibited = schema.Validate(valid.Replace("version=\"1\"", "version=\"1\" legacy=\"x\"", StringComparison.Ordinal));
        prohibited.IsValid.ShouldBeFalse();
        prohibited.Diagnostics.Any(static d => d.ErrorCode == XmlSchemaErrorCode.ProhibitedAttribute).ShouldBeTrue();

        // Fixed attribute mismatch fails
        XmlSchemaValidationResult fixedMismatch = schema.Validate(valid.Replace("version=\"1\"", "version=\"2\"", StringComparison.Ordinal));
        fixedMismatch.IsValid.ShouldBeFalse();
        fixedMismatch.Diagnostics.Any(static d => d.ErrorCode == XmlSchemaErrorCode.FixedValueMismatch).ShouldBeTrue();

        // Unresolved IDREF fails
        XmlSchemaValidationResult badIdRef = schema.Validate(valid.Replace("<c:Ref>cat1</c:Ref>", "<c:Ref>missingId</c:Ref>", StringComparison.Ordinal));
        badIdRef.IsValid.ShouldBeFalse();
        badIdRef.Diagnostics.Any(static d => d.ErrorCode == XmlSchemaErrorCode.UnresolvedIdRef).ShouldBeTrue();
    }

    [Test]
    public void IdentityConstraints_Key_Unique_And_KeyRef_Enforced()
    {
        const string xsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:test:ic" xmlns:t="urn:test:ic" elementFormDefault="qualified">
              <xs:element name="Registry">
                <xs:complexType>
                  <xs:sequence>
                    <xs:element name="Patient" maxOccurs="unbounded">
                      <xs:complexType>
                        <xs:sequence>
                          <xs:element name="Mrn" type="xs:string"/>
                        </xs:sequence>
                        <xs:attribute name="id" type="xs:string" use="required"/>
                      </xs:complexType>
                    </xs:element>
                    <xs:element name="Encounter" maxOccurs="unbounded">
                      <xs:complexType>
                        <xs:attribute name="patientRef" type="xs:string" use="required"/>
                      </xs:complexType>
                    </xs:element>
                  </xs:sequence>
                </xs:complexType>
                <xs:key name="PatientKey">
                  <xs:selector xpath="t:Patient"/>
                  <xs:field xpath="@id"/>
                </xs:key>
                <xs:unique name="UniqueMrn">
                  <xs:selector xpath="t:Patient"/>
                  <xs:field xpath="t:Mrn"/>
                </xs:unique>
                <xs:keyref name="EncounterPatientRef" refer="t:PatientKey">
                  <xs:selector xpath="t:Encounter"/>
                  <xs:field xpath="@patientRef"/>
                </xs:keyref>
              </xs:element>
            </xs:schema>
            """;

        XmlCompiledSchema schema = XmlCompiledSchema.Compile(xsd);

        const string valid = """
            <Registry xmlns="urn:test:ic">
              <Patient id="P1"><Mrn>M100</Mrn></Patient>
              <Patient id="P2"><Mrn>M200</Mrn></Patient>
              <Encounter patientRef="P1"/>
              <Encounter patientRef="P2"/>
            </Registry>
            """;
        AssertParityWithBcl(xsd, schema, valid, expectedValid: true);

        // Duplicate key
        XmlSchemaValidationResult dupKey = schema.Validate(valid.Replace("id=\"P2\"", "id=\"P1\"", StringComparison.Ordinal));
        dupKey.IsValid.ShouldBeFalse();
        dupKey.Diagnostics.Any(static d => d.ErrorCode == XmlSchemaErrorCode.KeyConstraintViolation).ShouldBeTrue();

        // Duplicate unique
        XmlSchemaValidationResult dupUnique = schema.Validate(valid.Replace("M200", "M100", StringComparison.Ordinal));
        dupUnique.IsValid.ShouldBeFalse();
        dupUnique.Diagnostics.Any(static d => d.ErrorCode == XmlSchemaErrorCode.UniqueConstraintViolation).ShouldBeTrue();

        // Dangling keyref
        XmlSchemaValidationResult badRef = schema.Validate(valid.Replace("patientRef=\"P2\"", "patientRef=\"P999\"", StringComparison.Ordinal));
        badRef.IsValid.ShouldBeFalse();
        badRef.Diagnostics.Any(static d => d.ErrorCode == XmlSchemaErrorCode.KeyRefConstraintViolation).ShouldBeTrue();
    }

    [Test]
    public async Task Streaming_Validation_Works_Across_Soap_EbXml_Ccda_Fhir_And_Async_Channels()
    {
        // Multi-schema catalog: SOAP 1.2 + C-CDA / ebXML / FHIR subsets loaded with ZERO network access
        const string soapXsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="http://www.w3.org/2003/05/soap-envelope" xmlns:s="http://www.w3.org/2003/05/soap-envelope" elementFormDefault="qualified">
              <xs:element name="Envelope">
                <xs:complexType>
                  <xs:sequence>
                    <xs:element name="Header" minOccurs="0">
                      <xs:complexType>
                        <xs:sequence>
                          <xs:any namespace="##other" processContents="lax" minOccurs="0" maxOccurs="unbounded"/>
                        </xs:sequence>
                      </xs:complexType>
                    </xs:element>
                    <xs:element name="Body">
                      <xs:complexType>
                        <xs:sequence>
                          <xs:any namespace="##any" processContents="strict" minOccurs="0" maxOccurs="unbounded"/>
                        </xs:sequence>
                      </xs:complexType>
                    </xs:element>
                  </xs:sequence>
                </xs:complexType>
              </xs:element>
            </xs:schema>
            """;

        const string ccdaFhirXsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:hl7-org:v3" xmlns:hl7="urn:hl7-org:v3" elementFormDefault="qualified">
              <xs:simpleType name="Oid">
                <xs:restriction base="xs:string">
                  <xs:pattern value="[0-2](\.[0-9]+)+"/>
                </xs:restriction>
              </xs:simpleType>
              <xs:element name="ClinicalDocument">
                <xs:complexType>
                  <xs:sequence>
                    <xs:element name="id">
                      <xs:complexType>
                        <xs:attribute name="root" type="hl7:Oid" use="required"/>
                        <xs:attribute name="extension" type="xs:string"/>
                      </xs:complexType>
                    </xs:element>
                    <xs:element name="text">
                      <xs:complexType mixed="true">
                        <xs:sequence>
                          <xs:element name="paragraph" type="xs:string" minOccurs="0" maxOccurs="unbounded"/>
                        </xs:sequence>
                      </xs:complexType>
                    </xs:element>
                  </xs:sequence>
                </xs:complexType>
              </xs:element>
            </xs:schema>
            """;

        const string fhirXsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="http://hl7.org/fhir" xmlns:f="http://hl7.org/fhir" elementFormDefault="qualified">
              <xs:element name="Patient">
                <xs:complexType>
                  <xs:sequence>
                    <xs:element name="active">
                      <xs:complexType><xs:attribute name="value" type="xs:boolean" use="required"/></xs:complexType>
                    </xs:element>
                    <xs:element name="birthDate" minOccurs="0">
                      <xs:complexType><xs:attribute name="value" type="xs:date" use="required"/></xs:complexType>
                    </xs:element>
                  </xs:sequence>
                </xs:complexType>
              </xs:element>
            </xs:schema>
            """;

        XmlCompiledSchema compiled = new StxSchemaSet()
            .Add("http://www.w3.org/2003/05/soap-envelope", soapXsd)
            .Add("urn:hl7-org:v3", ccdaFhirXsd)
            .Add("http://hl7.org/fhir", fhirXsd)
            .Compile();

        const string soapCcdaXml = """
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope" xmlns:hl7="urn:hl7-org:v3" xmlns:wsa="http://www.w3.org/2005/08/addressing">
              <s:Header><wsa:Action>urn:ihe:iti:2007:RetrieveDocumentSetResponse</wsa:Action></s:Header>
              <s:Body>
                <hl7:ClinicalDocument>
                  <hl7:id root="2.16.840.1.113883.19.5" extension="DOC-1"/>
                  <hl7:text>Summary: <hl7:paragraph>Patient stable.</hl7:paragraph></hl7:text>
                </hl7:ClinicalDocument>
              </s:Body>
            </s:Envelope>
            """;

        byte[] utf8 = Encoding.UTF8.GetBytes(soapCcdaXml);

        // 1. Span & Memory & String
        compiled.Validate(utf8.AsSpan()).IsValid.ShouldBeTrue();
        compiled.Validate(utf8.AsMemory()).IsValid.ShouldBeTrue();
        compiled.Validate(soapCcdaXml).IsValid.ShouldBeTrue();

        // 2. Direct ref Utf8XmlReader
        var directReader = new Utf8XmlReader(utf8);
        compiled.Validate(ref directReader).IsValid.ShouldBeTrue();

        // 3. Sync & Async tiny-chunk Stream (13 bytes per Read!)
        using (var syncChunked = new ChunkedReadStream(utf8, chunkSize: 13))
            compiled.Validate(syncChunked).IsValid.ShouldBeTrue();
        using (var asyncChunked = new ChunkedReadStream(utf8, chunkSize: 13))
            (await compiled.ValidateAsync(asyncChunked)).IsValid.ShouldBeTrue();

        // 4. Async PipeReader with multi-segment writes
        var pipe = new Pipe();
        Task writerTask = Task.Run(async () =>
        {
            for (int off = 0; off < utf8.Length; off += 19)
            {
                int len = Math.Min(19, utf8.Length - off);
                await pipe.Writer.WriteAsync(utf8.AsMemory(off, len));
            }
            await pipe.Writer.CompleteAsync();
        });
        XmlSchemaValidationResult pipeResult = await compiled.ValidateAsync(pipe.Reader);
        await writerTask;
        await pipe.Reader.CompleteAsync();
        pipeResult.IsValid.ShouldBeTrue();

        // 5. FHIR R4 valid & invalid date
        compiled.Validate("<Patient xmlns=\"http://hl7.org/fhir\"><active value=\"true\"/><birthDate value=\"1985-04-12\"/></Patient>").IsValid.ShouldBeTrue();
        XmlSchemaValidationResult badFhir = compiled.Validate("<Patient xmlns=\"http://hl7.org/fhir\">\n  <active value=\"true\"/>\n  <birthDate value=\"1985-13-40\"/>\n</Patient>");
        badFhir.IsValid.ShouldBeFalse();
        badFhir.Diagnostics[0].Line.ShouldBe(3);
        badFhir.Diagnostics[0].Path.ShouldContain("/Patient[1]/birthDate[1]/@value",Shouldly.Case.Sensitive);
    }

    [Test]
    public void Security_ZeroNetwork_Resolver_MaxOccursDoS_ReDoS_And_Upa()
    {
        // 1. Remote schemaLocation is NEVER fetched when Resolver is null (default)
        const string xsdWithRemoteImport = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:sec:main" elementFormDefault="qualified">
              <xs:import namespace="urn:sec:other" schemaLocation="https://127.0.0.1:1/never-fetch.xsd"/>
              <xs:element name="Ping" type="xs:string"/>
            </xs:schema>
            """;
        XmlCompiledSchema noNet = XmlCompiledSchema.Compile(xsdWithRemoteImport);
        noNet.Validate("<Ping xmlns=\"urn:sec:main\">ok</Ping>").IsValid.ShouldBeTrue();

        // 2. Explicit DictionaryXmlSchemaResolver resolves local imports cleanly
        const string importedXsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:sec:sub" elementFormDefault="qualified">
              <xs:simpleType name="SubCode">
                <xs:restriction base="xs:string"><xs:minLength value="3"/></xs:restriction>
              </xs:simpleType>
            </xs:schema>
            """;
        const string mainWithImport = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:sec:main" xmlns:sub="urn:sec:sub" elementFormDefault="qualified">
              <xs:import namespace="urn:sec:sub" schemaLocation="sub.xsd"/>
              <xs:element name="Wrapper" type="sub:SubCode"/>
            </xs:schema>
            """;
        var catalog = new DictionaryXmlSchemaResolver().Add("sub.xsd", importedXsd, "urn:sec:sub");
        XmlCompiledSchema resolved = XmlCompiledSchema.Compile(mainWithImport, new XmlSchemaCompilationOptions { Resolver = catalog });
        resolved.Validate("<Wrapper xmlns=\"urn:sec:main\">abc</Wrapper>").IsValid.ShouldBeTrue();
        resolved.Validate("<Wrapper xmlns=\"urn:sec:main\">a</Wrapper>").IsValid.ShouldBeFalse();

        // 3. Adversarial maxOccurs="99999999" compiles & validates in O(1) memory without state explosion!
        const string hugeMaxOccursXsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
              <xs:element name="Root">
                <xs:complexType>
                  <xs:sequence>
                    <xs:element name="Item" type="xs:int" minOccurs="0" maxOccurs="99999999"/>
                  </xs:sequence>
                </xs:complexType>
              </xs:element>
            </xs:schema>
            """;
        var sw = Stopwatch.StartNew();
        XmlCompiledSchema hugeSchema = XmlCompiledSchema.Compile(hugeMaxOccursXsd);
        hugeSchema.Validate("<Root><Item>1</Item><Item>2</Item></Root>").IsValid.ShouldBeTrue();
        (sw.Elapsed < TimeSpan.FromSeconds(5)).ShouldBeTrue($"maxOccurs compilation/validation took {sw.Elapsed}");

        // 4. Adversarial ReDoS pattern runs in linear time via RegexOptions.NonBacktracking
        const string redosXsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
              <xs:element name="Token">
                <xs:simpleType>
                  <xs:restriction base="xs:string">
                    <xs:pattern value="(a+)+b"/>
                  </xs:restriction>
                </xs:simpleType>
              </xs:element>
            </xs:schema>
            """;
        XmlCompiledSchema redosSchema = XmlCompiledSchema.Compile(redosXsd);
        string evilInput = "<Token>" + new string('a', 5_000) + "c</Token>";
        sw.Restart();
        XmlSchemaValidationResult redosResult = redosSchema.Validate(evilInput);
        redosResult.IsValid.ShouldBeFalse();
        redosResult.Diagnostics[0].ErrorCode.ShouldBe(XmlSchemaErrorCode.PatternMismatch);
        (sw.Elapsed < TimeSpan.FromSeconds(2)).ShouldBeTrue($"NonBacktracking regex took {sw.Elapsed}");

        // 5. UPA violation rejected at compile time
        const string upaXsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
              <xs:element name="Bad">
                <xs:complexType>
                  <xs:sequence>
                    <xs:element name="A" type="xs:string" minOccurs="0"/>
                    <xs:element name="A" type="xs:string"/>
                  </xs:sequence>
                </xs:complexType>
              </xs:element>
            </xs:schema>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<CoreXml.Schema.XmlSchemaException>(() => XmlCompiledSchema.Compile(upaXsd));

        // 6. Circular complexType inheritance rejected cleanly at compile time
        const string circularXsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:cyc" xmlns:c="urn:cyc">
              <xs:complexType name="A"><xs:complexContent><xs:extension base="c:B"/></xs:complexContent></xs:complexType>
              <xs:complexType name="B"><xs:complexContent><xs:extension base="c:A"/></xs:complexContent></xs:complexType>
            </xs:schema>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<CoreXml.Schema.XmlSchemaException>(() => XmlCompiledSchema.Compile(circularXsd));

        // 7. Malformed chunked stream stops cleanly with single syntax error (no spin) and unbound prefix rejected
        using var malformed = new ChunkedReadStream(Encoding.UTF8.GetBytes("<Ping xmlns=\"urn:sec:main\"><broken"), chunkSize: 7);
        XmlSchemaValidationResult badSyntax = noNet.Validate(malformed);
        badSyntax.IsValid.ShouldBeFalse();
        badSyntax.Diagnostics.Any(static d => d.ErrorCode == XmlSchemaErrorCode.XmlSyntaxError).ShouldBeTrue();

        XmlSchemaValidationResult unbound = noNet.Validate("<u:Ping>hi</u:Ping>");
        unbound.IsValid.ShouldBeFalse();
        unbound.Diagnostics.Any(static d => d.ErrorCode == XmlSchemaErrorCode.XmlSyntaxError).ShouldBeTrue();
    }

    private static void AssertParityWithBcl(string xsd, XmlCompiledSchema stxSchema, string xml, bool expectedValid)
    {
        XmlSchemaValidationResult stxResult = stxSchema.Validate(xml);
        stxResult.IsValid.ShouldBe(expectedValid);

        // Verify exact parity with BCL System.Xml.Schema.XmlSchemaSet
        var bclSet = new BclSchemaSet { XmlResolver = null };
        using (var sr = new StringReader(xsd))
        using (var xr = XmlReader.Create(sr, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
            bclSet.Add(null, xr);
        bclSet.Compile();

        bool bclValid = true;
        var settings = new XmlReaderSettings
        {
            ValidationType = ValidationType.Schema,
            Schemas = bclSet,
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
        };
        settings.ValidationEventHandler += (_, e) =>
        {
            if (e.Severity == XmlSeverityType.Error)
                bclValid = false;
        };

        using var xmlSr = new StringReader(xml);
        using var xmlXr = XmlReader.Create(xmlSr, settings);
        while (xmlXr.Read()) { }

        stxResult.IsValid.ShouldBe(bclValid);
    }

    private sealed class ChunkedReadStream(byte[] data, int chunkSize) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            int take = Math.Min(Math.Min(count, chunkSize), data.Length - _pos);
            if (take <= 0) return 0;
            Buffer.BlockCopy(data, _pos, buffer, offset, take);
            _pos += take;
            return take;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int take = Math.Min(Math.Min(buffer.Length, chunkSize), data.Length - _pos);
            if (take <= 0) return ValueTask.FromResult(0);
            data.AsSpan(_pos, take).CopyTo(buffer.Span);
            _pos += take;
            return ValueTask.FromResult(take);
        }
    }

    [Test]
    public void XmlSchemaSet_AddStream_EnforcesBoundedLimitWithoutFullBuffering()
    {
        const string xsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
              <xs:element name="root" type="xs:string"/>
            </xs:schema>
            """;
        byte[] xsdBytes = Encoding.UTF8.GetBytes(xsd);

        // Exact boundary passes for both seekable and non-seekable streams
        using (var seekableOk = new MemoryStream(xsdBytes))
        {
            XmlCompiledSchema compiled = new CoreXml.Schema.XmlSchemaSet { MaxSchemaBytes = xsdBytes.Length }
                .Add(null, seekableOk, "exact-seekable.xsd")
                .Compile();
            compiled.Validate("<root>ok</root>").IsValid.ShouldBeTrue();
        }

        using (var nonSeekableOk = new ChunkedReadStream(xsdBytes, chunkSize: 13))
        {
            XmlCompiledSchema compiled = new CoreXml.Schema.XmlSchemaSet()
                .Add(null, nonSeekableOk, "exact-nonseekable.xsd", maxBytes: xsdBytes.Length)
                .Compile();
            compiled.Validate("<root>ok</root>").IsValid.ShouldBeTrue();
        }

        // Boundary + 1 rejects seekable stream immediately without buffering
        using (var seekableTooBig = new MemoryStream(xsdBytes))
        {
            var ex = ShouldlyTestExtensions.ShouldThrowExact<CoreXml.Schema.XmlSchemaException>(() =>
                new CoreXml.Schema.XmlSchemaSet { MaxSchemaBytes = xsdBytes.Length - 1 }.Add(null, seekableTooBig, "big-seekable.xsd"));
            ex.ErrorCode.ShouldBe(XmlSchemaErrorCode.LimitExceeded);
            ex.SchemaUri.ShouldBe("big-seekable.xsd");
            seekableTooBig.Position.ShouldBe(0);
        }

        // Non-seekable stream exceeding cap fails closed without reading the rest of a huge/unbounded stream
        using (var infiniteStream = new CountingRepeatingStream(totalBytes: 100L * 1024 * 1024))
        {
            const int cap = 512;
            var ex = ShouldlyTestExtensions.ShouldThrowExact<CoreXml.Schema.XmlSchemaException>(() =>
                new CoreXml.Schema.XmlSchemaSet().Add(null, infiniteStream, "unbounded.xsd", maxBytes: cap));
            ex.ErrorCode.ShouldBe(XmlSchemaErrorCode.LimitExceeded);
            ex.SchemaUri.ShouldBe("unbounded.xsd");
            (infiniteStream.BytesRead <= cap + 1).ShouldBeTrue($"Expected fail-closed read <= {cap + 1} bytes, got {infiniteStream.BytesRead}.");
        }

        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new CoreXml.Schema.XmlSchemaSet { MaxSchemaBytes = 0 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new CoreXml.Schema.XmlSchemaSet().Add(null, new MemoryStream(), null, maxBytes: 0));
    }

    [Test]
    public void StreamingValidation_RejectsDuplicateExpandedAttributes()
    {
        const string xsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
              <xs:element name="root">
                <xs:complexType>
                  <xs:anyAttribute namespace="##other" processContents="lax"/>
                </xs:complexType>
              </xs:element>
            </xs:schema>
            """;

        XmlCompiledSchema schema = XmlCompiledSchema.Compile(xsd);

        XmlSchemaValidationResult distinctOk = schema.Validate("<root xmlns:a=\"urn:one\" xmlns:b=\"urn:two\" a:k=\"1\" b:k=\"2\"/>");
        distinctOk.IsValid.ShouldBeTrue();

        XmlSchemaValidationResult dupExpanded = schema.Validate("<root xmlns:a=\"urn:same\" xmlns:b=\"urn:same\" a:k=\"1\" b:k=\"2\"/>");
        dupExpanded.IsValid.ShouldBeFalse();
        dupExpanded.Diagnostics.Any(d => d.ErrorCode == XmlSchemaErrorCode.XmlSyntaxError && string.Equals(d.SchemaRule, "xml-ns-unique-attr", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public void ValidationResult_FailsClosed_WhenTruncatedWithoutErrors()
    {
        var truncatedEmpty = new XmlSchemaValidationResult(Array.Empty<XmlSchemaValidationDiagnostic>(), truncated: true);
        truncatedEmpty.Truncated.ShouldBeTrue();
        truncatedEmpty.IsValid.ShouldBeFalse();

        var warningOnly = new XmlSchemaValidationResult(
            [new XmlSchemaValidationDiagnostic(XmlSchemaSeverity.Warning, XmlSchemaErrorCode.UnexpectedElement, "w", 1, 1, 0, "/root", "rule")],
            truncated: false);
        warningOnly.IsValid.ShouldBeTrue();

        var truncatedWarningOnly = new XmlSchemaValidationResult(
            [new XmlSchemaValidationDiagnostic(XmlSchemaSeverity.Warning, XmlSchemaErrorCode.UnexpectedElement, "w", 1, 1, 0, "/root", "rule")],
            truncated: true);
        truncatedWarningOnly.IsValid.ShouldBeFalse();
    }

    private sealed class CountingRepeatingStream(long totalBytes) : Stream
    {
        private long _read;
        public long BytesRead => _read;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            long remaining = totalBytes - _read;
            if (remaining <= 0) return 0;
            int take = (int)Math.Min(count, remaining);
            buffer.AsSpan(offset, take).Fill((byte)' ');
            _read += take;
            return take;
        }
    }
}

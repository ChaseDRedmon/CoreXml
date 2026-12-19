using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Xml.Schema;
using Xunit;

namespace SystemTextXml.Schema.Tests;

public sealed class P30SchemaSecurityTests
{
    [Fact]
    public void H06_Decimal_MillionZeros_BoundedRejection_NoHangOrOom()
    {
        const string xsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
              <xs:simpleType name="NonNegativeDecimal">
                <xs:restriction base="xs:decimal">
                  <xs:minInclusive value="0"/>
                </xs:restriction>
              </xs:simpleType>
              <xs:element name="r">
                <xs:complexType>
                  <xs:simpleContent>
                    <xs:extension base="NonNegativeDecimal">
                      <xs:attribute name="a" type="NonNegativeDecimal"/>
                    </xs:extension>
                  </xs:simpleContent>
                </xs:complexType>
              </xs:element>
            </xs:schema>
            """;

        XmlCompiledSchema schema = XmlCompiledSchema.Compile(xsd);

        string oneMillionZeros = new('0', 1_000_000);
        string attrPayload = "<r a=\"0." + oneMillionZeros + "1\">0</r>";

        var sw = Stopwatch.StartNew();
        XmlSchemaValidationResult attrResult = schema.Validate(attrPayload);
        sw.Stop();

        Assert.False(attrResult.IsValid);
        Assert.Contains(attrResult.Diagnostics, static d => d.ErrorCode == XmlSchemaErrorCode.InvalidAttributeValue);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"1M-zero decimal attribute took {sw.Elapsed}");

        // Element simple content with 1M zeros is also rejected in bounded time
        string elemPayload = "<r>0." + oneMillionZeros + "1</r>";
        sw.Restart();
        XmlSchemaValidationResult elemResult = schema.Validate(elemPayload);
        sw.Stop();

        Assert.False(elemResult.IsValid);
        Assert.Contains(elemResult.Diagnostics, static d => d.ErrorCode == XmlSchemaErrorCode.InvalidSimpleValue);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"1M-zero decimal element took {sw.Elapsed}");

        // >65,536 lexical chars even with zero significant digits ("0." + 70,000 trailing zeros) is rejected cleanly
        string longZeroPayload = "<r a=\"0." + new string('0', 70_000) + "\">0</r>";
        XmlSchemaValidationResult longZeroResult = schema.Validate(longZeroPayload);
        Assert.False(longZeroResult.IsValid);
        Assert.Contains(longZeroResult.Diagnostics, static d => d.ErrorCode == XmlSchemaErrorCode.InvalidAttributeValue);
    }

    [Fact]
    public void H06_Decimal_SignificantDigitCap_And_HighPrecisionSemantics()
    {
        const string xsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                       targetNamespace="urn:p30:h06"
                       xmlns:t="urn:p30:h06"
                       elementFormDefault="qualified">
              <xs:simpleType name="TinyMinExcl">
                <xs:restriction base="xs:decimal">
                  <xs:minExclusive value="0.00000000000000000001"/>
                  <xs:maxInclusive value="0.00000000000000000002"/>
                </xs:restriction>
              </xs:simpleType>
              <xs:simpleType name="NegRange">
                <xs:restriction base="xs:decimal">
                  <xs:minInclusive value="-0.00000000000000000002"/>
                  <xs:maxExclusive value="-0.00000000000000000001"/>
                </xs:restriction>
              </xs:simpleType>
              <xs:simpleType name="ZeroOnly">
                <xs:restriction base="xs:decimal">
                  <xs:enumeration value="0"/>
                </xs:restriction>
              </xs:simpleType>
              <xs:simpleType name="DigitConstrained">
                <xs:restriction base="xs:decimal">
                  <xs:totalDigits value="4"/>
                  <xs:fractionDigits value="2"/>
                </xs:restriction>
              </xs:simpleType>
              <xs:simpleType name="BoundedInt">
                <xs:restriction base="xs:integer">
                  <xs:minInclusive value="-1000000000000000000000000000000"/>
                  <xs:maxInclusive value="1000000000000000000000000000000"/>
                </xs:restriction>
              </xs:simpleType>
              <xs:element name="Doc">
                <xs:complexType>
                  <xs:sequence>
                    <xs:element name="RawDec" type="xs:decimal"/>
                    <xs:element name="Tiny" type="t:TinyMinExcl"/>
                    <xs:element name="Neg" type="t:NegRange"/>
                    <xs:element name="Zero" type="t:ZeroOnly"/>
                    <xs:element name="Digits" type="t:DigitConstrained"/>
                    <xs:element name="BigInt" type="t:BoundedInt"/>
                  </xs:sequence>
                </xs:complexType>
              </xs:element>
            </xs:schema>
            """;

        XmlCompiledSchema schema = XmlCompiledSchema.Compile(xsd);

        static string MakeDoc(
            string rawDec = "1.5",
            string tiny = "0.00000000000000000002",
            string neg = "-0.00000000000000000002",
            string zero = "0",
            string digits = "12.34",
            string bigInt = "0") =>
            $"""
            <Doc xmlns="urn:p30:h06">
              <RawDec>{rawDec}</RawDec>
              <Tiny>{tiny}</Tiny>
              <Neg>{neg}</Neg>
              <Zero>{zero}</Zero>
              <Digits>{digits}</Digits>
              <BigInt>{bigInt}</BigInt>
            </Doc>
            """;

        // Baseline valid
        Assert.True(schema.Validate(MakeDoc()).IsValid);

        // High-precision positive boundary: 2e-20 > 1e-20 passes, 1e-20 == minExclusive fails, 3e-20 > maxInclusive fails
        Assert.True(schema.Validate(MakeDoc(tiny: "0.000000000000000000015")).IsValid);
        Assert.False(schema.Validate(MakeDoc(tiny: "0.00000000000000000001")).IsValid);
        Assert.False(schema.Validate(MakeDoc(tiny: "0.00000000000000000003")).IsValid);

        // High-precision negative ordering: -2e-20 <= val < -1e-20
        Assert.True(schema.Validate(MakeDoc(neg: "-0.000000000000000000015")).IsValid);
        Assert.False(schema.Validate(MakeDoc(neg: "-0.00000000000000000001")).IsValid);
        Assert.False(schema.Validate(MakeDoc(neg: "-0.00000000000000000003")).IsValid);
        Assert.False(schema.Validate(MakeDoc(neg: "0")).IsValid);

        // Zero normalization: -0, -0.0, +0.00, 0.000 all equal 0
        Assert.True(schema.Validate(MakeDoc(zero: "-0")).IsValid);
        Assert.True(schema.Validate(MakeDoc(zero: "-0.0")).IsValid);
        Assert.True(schema.Validate(MakeDoc(zero: "+0.00")).IsValid);
        Assert.True(schema.Validate(MakeDoc(zero: "000.0000")).IsValid);
        Assert.False(schema.Validate(MakeDoc(zero: "0.00000000000000000001")).IsValid);

        // totalDigits / fractionDigits canonicalization (leading/trailing zeros ignored)
        Assert.True(schema.Validate(MakeDoc(digits: "00012.34000")).IsValid);
        Assert.True(schema.Validate(MakeDoc(digits: "-00.00")).IsValid);
        Assert.False(schema.Validate(MakeDoc(digits: "123.45")).IsValid); // totalDigits 5 > 4
        Assert.False(schema.Validate(MakeDoc(digits: "1.234")).IsValid); // fractionDigits 3 > 2

        // xs:integer bounds (beyond 64-bit) and rejection of decimal point
        Assert.True(schema.Validate(MakeDoc(bigInt: "999999999999999999999999999999")).IsValid);
        Assert.True(schema.Validate(MakeDoc(bigInt: "-1000000000000000000000000000000")).IsValid);
        Assert.False(schema.Validate(MakeDoc(bigInt: "1000000000000000000000000000001")).IsValid);
        Assert.False(schema.Validate(MakeDoc(bigInt: "-1000000000000000000000000000001")).IsValid);
        Assert.False(schema.Validate(MakeDoc(bigInt: "10.0")).IsValid);

        // Significant digits cap: 1,024 accepted, 1,025 rejected cleanly
        string exact1024 = new('1', 1024);
        string exact1024Frac = "0." + new string('2', 1024);
        Assert.True(schema.Validate(MakeDoc(rawDec: exact1024)).IsValid);
        Assert.True(schema.Validate(MakeDoc(rawDec: exact1024Frac)).IsValid);

        string over1025Int = new('1', 1025);
        string over1025Frac = "0." + new string('2', 1025);
        string over1025Split = new string('1', 600) + "." + new string('2', 425);

        XmlSchemaValidationResult r1 = schema.Validate(MakeDoc(rawDec: over1025Int));
        Assert.False(r1.IsValid);
        Assert.Contains(r1.Diagnostics, static d => d.ErrorCode == XmlSchemaErrorCode.InvalidSimpleValue);

        XmlSchemaValidationResult r2 = schema.Validate(MakeDoc(rawDec: over1025Frac));
        Assert.False(r2.IsValid);
        Assert.Contains(r2.Diagnostics, static d => d.ErrorCode == XmlSchemaErrorCode.InvalidSimpleValue);

        XmlSchemaValidationResult r3 = schema.Validate(MakeDoc(rawDec: over1025Split));
        Assert.False(r3.IsValid);
        Assert.Contains(r3.Diagnostics, static d => d.ErrorCode == XmlSchemaErrorCode.InvalidSimpleValue);
    }

    [Theory]
    [InlineData("""
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:p30:h07" xmlns:t="urn:p30:h07">
          <xs:attribute name="a" ref="t:a"/>
        </xs:schema>
        """)]
    [InlineData("""
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
          <xs:attribute name="a" ref="a"/>
        </xs:schema>
        """)]
    [InlineData("""
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:p30:h07" xmlns:t="urn:p30:h07">
          <xs:attribute name="a" ref="t:b"/>
          <xs:attribute name="b" ref="t:a"/>
        </xs:schema>
        """)]
    [InlineData("""
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:p30:h07" xmlns:t="urn:p30:h07">
          <xs:attribute name="b" type="xs:string"/>
          <xs:element name="r">
            <xs:complexType>
              <xs:attribute name="a" ref="t:b"/>
            </xs:complexType>
          </xs:element>
        </xs:schema>
        """)]
    [InlineData("""
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
          <xs:element name="r">
            <xs:complexType>
              <xs:attribute name="a" ref="b"/>
            </xs:complexType>
          </xs:element>
        </xs:schema>
        """)]
    public void H07_SelfReferential_MutualCyclic_And_InvalidNameRefAttributes_ThrowSchemaCompileError(string xsd)
    {
        XmlSchemaException ex = Assert.Throws<XmlSchemaException>(() => XmlCompiledSchema.Compile(xsd));
        Assert.Equal(XmlSchemaErrorCode.SchemaCompileError, ex.ErrorCode);
    }

    [Fact]
    public void H07_ValidGlobalAttributeReference_StillCompilesAndValidates()
    {
        const string xsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:p30:h07" xmlns:t="urn:p30:h07">
              <xs:attribute name="a" type="xs:int"/>
              <xs:element name="r">
                <xs:complexType>
                  <xs:attribute ref="t:a" use="required"/>
                </xs:complexType>
              </xs:element>
            </xs:schema>
            """;

        XmlCompiledSchema schema = XmlCompiledSchema.Compile(xsd);
        Assert.True(schema.Validate("<r xmlns=\"urn:p30:h07\" xmlns:t=\"urn:p30:h07\" t:a=\"42\"/>").IsValid);
        Assert.False(schema.Validate("<r xmlns=\"urn:p30:h07\" xmlns:t=\"urn:p30:h07\" t:a=\"bad\"/>").IsValid);
        Assert.False(schema.Validate("<r xmlns=\"urn:p30:h07\"/>").IsValid);
    }

    [Fact]
    public void H08_AttributeGroup_35LevelBinaryDag_DoesNotHangExponentially()
    {
        var sb = new StringBuilder();
        sb.Append("""<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:p30:h08" xmlns:t="urn:p30:h08">""");
        for (int i = 0; i < 35; i++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"""
                  <xs:attributeGroup name="G{i}">
                    <xs:attributeGroup ref="t:G{i + 1}"/>
                    <xs:attributeGroup ref="t:G{i + 1}"/>
                  </xs:attributeGroup>
                """);
        }
        sb.Append("""
              <xs:attributeGroup name="G35">
                <xs:attribute name="leaf" type="xs:int" use="optional"/>
              </xs:attributeGroup>
              <xs:element name="Root">
                <xs:complexType>
                  <xs:attributeGroup ref="t:G0"/>
                </xs:complexType>
              </xs:element>
            </xs:schema>
            """);

        string xsd = sb.ToString();
        var sw = Stopwatch.StartNew();
        XmlCompiledSchema? compiled = null;
        XmlSchemaException? limitEx = null;
        try
        {
            compiled = XmlCompiledSchema.Compile(xsd);
        }
        catch (XmlSchemaException ex) when (ex.ErrorCode == XmlSchemaErrorCode.LimitExceeded)
        {
            limitEx = ex;
        }
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"35-level binary-DAG attributeGroup compile took {sw.Elapsed}");
        Assert.True(compiled is not null || limitEx is not null);

        if (compiled is not null)
        {
            Assert.True(compiled.Validate("<Root xmlns=\"urn:p30:h08\" leaf=\"7\"/>").IsValid);
            Assert.False(compiled.Validate("<Root xmlns=\"urn:p30:h08\" leaf=\"not-int\"/>").IsValid);
        }
    }

    [Fact]
    public void H08_AttributeGroup_10LevelDiamondDag_MergesAttributesAndValidatesAccurately()
    {
        var sb = new StringBuilder();
        sb.Append("""<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:p30:h08d" xmlns:t="urn:p30:h08d">""");
        for (int i = 0; i < 10; i++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"""
                  <xs:attributeGroup name="D{i}">
                    <xs:attribute name="a{i}" type="xs:int" use="optional"/>
                    <xs:attributeGroup ref="t:D{i + 1}"/>
                    <xs:attributeGroup ref="t:D{i + 1}"/>
                  </xs:attributeGroup>
                """);
        }
        sb.Append("""
              <xs:attributeGroup name="D10">
                <xs:attribute name="reqLeaf" type="xs:token" use="required"/>
                <xs:attribute name="flagLeaf" type="xs:boolean" use="optional"/>
              </xs:attributeGroup>
              <xs:element name="Doc">
                <xs:complexType>
                  <xs:attributeGroup ref="t:D0"/>
                </xs:complexType>
              </xs:element>
            </xs:schema>
            """);

        XmlCompiledSchema compiled = XmlCompiledSchema.Compile(sb.ToString());

        Assert.True(compiled.Validate("<Doc xmlns=\"urn:p30:h08d\" reqLeaf=\"ok\" flagLeaf=\"true\" a0=\"1\" a5=\"5\" a9=\"9\"/>").IsValid);

        XmlSchemaValidationResult missingReq = compiled.Validate("<Doc xmlns=\"urn:p30:h08d\" a0=\"1\"/>");
        Assert.False(missingReq.IsValid);
        Assert.Contains(missingReq.Diagnostics, static d => d.ErrorCode == XmlSchemaErrorCode.MissingRequiredAttribute);

        XmlSchemaValidationResult badAttrType = compiled.Validate("<Doc xmlns=\"urn:p30:h08d\" reqLeaf=\"ok\" a5=\"bad\"/>");
        Assert.False(badAttrType.IsValid);
        Assert.Contains(badAttrType.Diagnostics, static d => d.ErrorCode == XmlSchemaErrorCode.InvalidAttributeValue);
    }

    [Fact]
    public void H08_AttributeGroup_ExpansionBudgetExceeded_ThrowsLimitExceeded()
    {
        // Build 30 attribute groups each introducing 5 distinct attributes (150 attributes total),
        // referenced 4 times by Root -> 600 attribute expansions, exceeding MaxComponents=50 / MaxParticles=50 (budget 200).
        var sb = new StringBuilder();
        sb.Append("""<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:p30:h08b" xmlns:t="urn:p30:h08b">""");
        for (int g = 0; g < 10; g++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<xs:attributeGroup name=\"G{g}\">");
            for (int a = 0; a < 10; a++)
            {
                sb.Append(CultureInfo.InvariantCulture, $"<xs:attribute name=\"g{g}_a{a}\" type=\"xs:string\"/>");
            }
            sb.Append("</xs:attributeGroup>");
        }
        sb.Append("""<xs:element name="Root"><xs:complexType>""");
        for (int g = 0; g < 10; g++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<xs:attributeGroup ref=\"t:G{g}\"/>");
        }
        // Repeat references on 5 sibling elements so total attribute expansions > max(MaxParticles, MaxComponents*4)
        sb.Append("</xs:complexType></xs:element>");
        for (int e = 0; e < 4; e++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<xs:element name=\"E{e}\"><xs:complexType>");
            for (int g = 0; g < 10; g++)
            {
                sb.Append(CultureInfo.InvariantCulture, $"<xs:attributeGroup ref=\"t:G{g}\"/>");
            }
            sb.Append("</xs:complexType></xs:element>");
        }
        sb.Append("</xs:schema>");

        var options = new XmlSchemaCompilationOptions
        {
            MaxComponents = 100,
            MaxParticles = 100,
        };
        XmlSchemaException ex = Assert.Throws<XmlSchemaException>(() => XmlCompiledSchema.Compile(sb.ToString(), options));
        Assert.Equal(XmlSchemaErrorCode.LimitExceeded, ex.ErrorCode);
    }

    [Fact]
    public void H09_DeepChains_5000_ThrowLimitExceeded_WithoutStackOverflow()
    {
        // (a) 5,000-deep complexType extension chain
        XmlSchemaException ctEx = Assert.Throws<XmlSchemaException>(() =>
            XmlCompiledSchema.Compile(BuildComplexTypeChainXsd(5_000)));
        Assert.Equal(XmlSchemaErrorCode.LimitExceeded, ctEx.ErrorCode);

        // (b) 5,000-deep simpleType restriction chain
        XmlSchemaException stEx = Assert.Throws<XmlSchemaException>(() =>
            XmlCompiledSchema.Compile(BuildSimpleTypeChainXsd(5_000)));
        Assert.Equal(XmlSchemaErrorCode.LimitExceeded, stEx.ErrorCode);

        // (c) 5,000-deep xs:group ref chain
        XmlSchemaException gEx = Assert.Throws<XmlSchemaException>(() =>
            XmlCompiledSchema.Compile(BuildGroupChainXsd(5_000)));
        Assert.Equal(XmlSchemaErrorCode.LimitExceeded, gEx.ErrorCode);

        // (d) 5,000-deep xs:attributeGroup ref chain
        XmlSchemaException agEx = Assert.Throws<XmlSchemaException>(() =>
            XmlCompiledSchema.Compile(BuildAttributeGroupChainXsd(5_000)));
        Assert.Equal(XmlSchemaErrorCode.LimitExceeded, agEx.ErrorCode);

        // (e) 5,000-deep substitutionGroup chain
        XmlSchemaException sgEx = Assert.Throws<XmlSchemaException>(() =>
            XmlCompiledSchema.Compile(BuildSubstitutionGroupChainXsd(5_000)));
        Assert.Equal(XmlSchemaErrorCode.LimitExceeded, sgEx.ErrorCode);
    }

    [Fact]
    public void H09_MaxCompilationDepth_CustomBoundary_AcceptsAtLimit_RejectsAboveLimit()
    {
        var depth4Options = new XmlSchemaCompilationOptions { MaxCompilationDepth = 4 };

        // complexType extension chain: depth 4 (T3 -> T2 -> T1 -> T0) accepted, depth 5 rejected
        Assert.NotNull(XmlCompiledSchema.Compile(BuildComplexTypeChainXsd(4), depth4Options));
        Assert.Equal(
            XmlSchemaErrorCode.LimitExceeded,
            Assert.Throws<XmlSchemaException>(() => XmlCompiledSchema.Compile(BuildComplexTypeChainXsd(5), depth4Options)).ErrorCode);

        // simpleType restriction chain: depth 4 (S3 -> S2 -> S1 -> S0) accepted, depth 5 rejected
        Assert.NotNull(XmlCompiledSchema.Compile(BuildSimpleTypeChainXsd(4), depth4Options));
        Assert.Equal(
            XmlSchemaErrorCode.LimitExceeded,
            Assert.Throws<XmlSchemaException>(() => XmlCompiledSchema.Compile(BuildSimpleTypeChainXsd(5), depth4Options)).ErrorCode);

        // substitutionGroup chain: 4 hops (E4 -> E3 -> E2 -> E1 -> E0) accepted, 5 hops rejected
        Assert.NotNull(XmlCompiledSchema.Compile(BuildSubstitutionGroupChainXsd(5), depth4Options));
        Assert.Equal(
            XmlSchemaErrorCode.LimitExceeded,
            Assert.Throws<XmlSchemaException>(() => XmlCompiledSchema.Compile(BuildSubstitutionGroupChainXsd(6), depth4Options)).ErrorCode);

        // xs:group chain (Root -> CT -> seq + each group adds seq+ref + Leaf = 3 + 2*N + 2 depth frames)
        var depth10Options = new XmlSchemaCompilationOptions { MaxCompilationDepth = 10 };
        Assert.NotNull(XmlCompiledSchema.Compile(BuildGroupChainXsd(2), depth10Options));
        Assert.Equal(
            XmlSchemaErrorCode.LimitExceeded,
            Assert.Throws<XmlSchemaException>(() => XmlCompiledSchema.Compile(BuildGroupChainXsd(3), depth10Options)).ErrorCode);

        // xs:attributeGroup chain (Root -> CT -> N groups -> leaf attribute = 2 + N + 1 depth frames)
        Assert.NotNull(XmlCompiledSchema.Compile(BuildAttributeGroupChainXsd(7), depth10Options));
        Assert.Equal(
            XmlSchemaErrorCode.LimitExceeded,
            Assert.Throws<XmlSchemaException>(() => XmlCompiledSchema.Compile(BuildAttributeGroupChainXsd(8), depth10Options)).ErrorCode);

        // Invalid MaxCompilationDepth (< 1) fails validation on Compile
        Assert.Throws<InvalidOperationException>(() =>
            XmlCompiledSchema.Compile(BuildSimpleTypeChainXsd(1), new XmlSchemaCompilationOptions { MaxCompilationDepth = 0 }));
    }

    [Fact]
    public void H09_DeepInlineParticles_And_ExtensionChain_IterativeUpaAndValidationWork()
    {
        // 100-deep inline sequence/choice particle tree (within default MaxCompilationDepth = 128)
        // exercises iterative ComputeFirstAndNullable & CheckUpa without recursion overflow.
        const int particleDepth = 100;
        var sb = new StringBuilder();
        sb.Append("""
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:p30:h09p" xmlns:t="urn:p30:h09p" elementFormDefault="qualified">
              <xs:element name="Root">
                <xs:complexType>
            """);
        for (int i = 0; i < particleDepth; i++)
        {
            sb.Append(i % 2 == 0 ? "<xs:sequence>" : "<xs:choice>");
        }
        sb.Append("""<xs:element name="Leaf" type="xs:int"/>""");
        for (int i = particleDepth - 1; i >= 0; i--)
        {
            sb.Append(i % 2 == 0 ? "</xs:sequence>" : "</xs:choice>");
        }
        sb.Append("""
                </xs:complexType>
              </xs:element>
            </xs:schema>
            """);

        XmlCompiledSchema inlineSchema = XmlCompiledSchema.Compile(sb.ToString());
        Assert.True(inlineSchema.Validate("<Root xmlns=\"urn:p30:h09p\"><Leaf>42</Leaf></Root>").IsValid);
        Assert.False(inlineSchema.Validate("<Root xmlns=\"urn:p30:h09p\"><Leaf>bad</Leaf></Root>").IsValid);
        Assert.False(inlineSchema.Validate("<Root xmlns=\"urn:p30:h09p\"/>").IsValid);

        // 100-deep complexType extension chain combining particles (exercises CombineExtensionParticles + iterative CheckUpa)
        string chain100Xsd = BuildComplexTypeChainWithElementsXsd(100);
        XmlCompiledSchema chain100Schema = XmlCompiledSchema.Compile(chain100Xsd);

        var validXml = new StringBuilder("<Root xmlns=\"urn:p30:h09e\">");
        for (int i = 0; i < 100; i++)
        {
            validXml.Append(CultureInfo.InvariantCulture, $"<e{i}>{i}</e{i}>");
        }
        validXml.Append("</Root>");
        Assert.True(chain100Schema.Validate(validXml.ToString()).IsValid);

        // UPA violation embedded inside a deep particle tree is still detected by iterative CheckUpa
        var upaSb = new StringBuilder();
        upaSb.Append("""<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"><xs:element name="Bad"><xs:complexType>""");
        for (int i = 0; i < 40; i++)
        {
            upaSb.Append("<xs:sequence>");
        }
        upaSb.Append("""<xs:element name="Dup" type="xs:string" minOccurs="0"/><xs:element name="Dup" type="xs:string"/>""");
        for (int i = 0; i < 40; i++)
        {
            upaSb.Append("</xs:sequence>");
        }
        upaSb.Append("</xs:complexType></xs:element></xs:schema>");

        XmlSchemaException upaEx = Assert.Throws<XmlSchemaException>(() => XmlCompiledSchema.Compile(upaSb.ToString()));
        Assert.Equal(XmlSchemaErrorCode.SchemaCompileError, upaEx.ErrorCode);
    }

    private static string BuildComplexTypeChainXsd(int count)
    {
        var sb = new StringBuilder();
        sb.Append("""<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:p30:ct" xmlns:t="urn:p30:ct">""");
        for (int i = count - 1; i >= 1; i--)
        {
            sb.Append(CultureInfo.InvariantCulture,
                $"<xs:complexType name=\"T{i}\"><xs:complexContent><xs:extension base=\"t:T{i - 1}\"/></xs:complexContent></xs:complexType>");
        }
        sb.Append("""<xs:complexType name="T0"/>""");
        sb.Append(CultureInfo.InvariantCulture, $"<xs:element name=\"Root\" type=\"t:T{count - 1}\"/></xs:schema>");
        return sb.ToString();
    }

    private static string BuildComplexTypeChainWithElementsXsd(int count)
    {
        var sb = new StringBuilder();
        sb.Append("""<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:p30:h09e" xmlns:t="urn:p30:h09e" elementFormDefault="qualified">""");
        sb.Append("""<xs:complexType name="T0"><xs:sequence><xs:element name="e0" type="xs:int"/></xs:sequence></xs:complexType>""");
        for (int i = 1; i < count; i++)
        {
            sb.Append(CultureInfo.InvariantCulture,
                $"<xs:complexType name=\"T{i}\"><xs:complexContent><xs:extension base=\"t:T{i - 1}\"><xs:sequence><xs:element name=\"e{i}\" type=\"xs:int\"/></xs:sequence></xs:extension></xs:complexContent></xs:complexType>");
        }
        sb.Append(CultureInfo.InvariantCulture, $"<xs:element name=\"Root\" type=\"t:T{count - 1}\"/></xs:schema>");
        return sb.ToString();
    }

    private static string BuildSimpleTypeChainXsd(int count)
    {
        var sb = new StringBuilder();
        sb.Append("""<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:p30:st" xmlns:t="urn:p30:st">""");
        for (int i = count - 1; i >= 1; i--)
        {
            sb.Append(CultureInfo.InvariantCulture,
                $"<xs:simpleType name=\"S{i}\"><xs:restriction base=\"t:S{i - 1}\"/></xs:simpleType>");
        }
        sb.Append("""<xs:simpleType name="S0"><xs:restriction base="xs:int"/></xs:simpleType>""");
        sb.Append(CultureInfo.InvariantCulture, $"<xs:element name=\"Root\" type=\"t:S{count - 1}\"/></xs:schema>");
        return sb.ToString();
    }

    private static string BuildGroupChainXsd(int count)
    {
        var sb = new StringBuilder();
        sb.Append("""<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:p30:g" xmlns:t="urn:p30:g">""");
        sb.Append("""<xs:group name="G0"><xs:sequence><xs:element name="Leaf" type="xs:string"/></xs:sequence></xs:group>""");
        for (int i = 1; i < count; i++)
        {
            sb.Append(CultureInfo.InvariantCulture,
                $"<xs:group name=\"G{i}\"><xs:sequence><xs:group ref=\"t:G{i - 1}\"/></xs:sequence></xs:group>");
        }
        sb.Append(CultureInfo.InvariantCulture,
            $"<xs:element name=\"Root\"><xs:complexType><xs:sequence><xs:group ref=\"t:G{count - 1}\"/></xs:sequence></xs:complexType></xs:element></xs:schema>");
        return sb.ToString();
    }

    private static string BuildAttributeGroupChainXsd(int count)
    {
        var sb = new StringBuilder();
        sb.Append("""<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:p30:ag" xmlns:t="urn:p30:ag">""");
        sb.Append("""<xs:attributeGroup name="AG0"><xs:attribute name="leaf" type="xs:string"/></xs:attributeGroup>""");
        for (int i = 1; i < count; i++)
        {
            sb.Append(CultureInfo.InvariantCulture,
                $"<xs:attributeGroup name=\"AG{i}\"><xs:attributeGroup ref=\"t:AG{i - 1}\"/></xs:attributeGroup>");
        }
        sb.Append(CultureInfo.InvariantCulture,
            $"<xs:element name=\"Root\"><xs:complexType><xs:attributeGroup ref=\"t:AG{count - 1}\"/></xs:complexType></xs:element></xs:schema>");
        return sb.ToString();
    }

    private static string BuildSubstitutionGroupChainXsd(int count)
    {
        var sb = new StringBuilder();
        sb.Append("""<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:p30:sg" xmlns:t="urn:p30:sg">""");
        sb.Append("""<xs:element name="E0" type="xs:string"/>""");
        for (int i = 1; i < count; i++)
        {
            sb.Append(CultureInfo.InvariantCulture,
                $"<xs:element name=\"E{i}\" type=\"xs:string\" substitutionGroup=\"t:E{i - 1}\"/>");
        }
        sb.Append("</xs:schema>");
        return sb.ToString();
    }
}

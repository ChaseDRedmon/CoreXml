using System.Diagnostics;
using System.Globalization;
using System.Text;
using CoreXml.Schema;
using Xunit;

namespace CoreXml.Schema.Tests;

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

    [Fact]
    public void H09_ReverseDeclared_5000DeepChains_ThrowLimitExceeded_FastWithoutCubicOrOomBlowup()
    {
        // 1. Reverse-declared 5,000-deep xs:complexType extension chain with minOccurs="0" elements (cubic O(N^3) UPA repro)
        string revCtMinOccurs0 = BuildReverseComplexTypeChainWithOptionalElementsXsd(5_000);
        var swCt = Stopwatch.StartNew();
        XmlSchemaException ctEx = Assert.Throws<XmlSchemaException>(() => XmlCompiledSchema.Compile(revCtMinOccurs0));
        swCt.Stop();
        Assert.Equal(XmlSchemaErrorCode.LimitExceeded, ctEx.ErrorCode);
        Assert.True(swCt.Elapsed < TimeSpan.FromSeconds(2), $"Reverse 5,000 complexType took {swCt.Elapsed}");

        // 2. Reverse-declared 5,000-deep xs:simpleType restriction chain with <xs:pattern value="a+"/>
        string revStPattern = BuildReverseSimpleTypePatternChainXsd(5_000);
        var swSt = Stopwatch.StartNew();
        long beforeAlloc = GC.GetAllocatedBytesForCurrentThread();
        XmlSchemaException stEx = Assert.Throws<XmlSchemaException>(() => XmlCompiledSchema.Compile(revStPattern));
        long allocBytes = GC.GetAllocatedBytesForCurrentThread() - beforeAlloc;
        swSt.Stop();
        Assert.Equal(XmlSchemaErrorCode.LimitExceeded, stEx.ErrorCode);
        Assert.True(swSt.Elapsed < TimeSpan.FromSeconds(2), $"Reverse 5,000 simpleType took {swSt.Elapsed}");
        Assert.True(allocBytes < 64L * 1024 * 1024, $"Reverse 5,000 simpleType allocated {allocBytes:N0} bytes");

        // 3. Reverse-declared 5,000-deep xs:attributeGroup chains (both referenced and unreferenced)
        foreach (bool includeRootRef in new[] { true, false })
        {
            var swAg = Stopwatch.StartNew();
            XmlSchemaException agEx = Assert.Throws<XmlSchemaException>(() =>
                XmlCompiledSchema.Compile(BuildReverseAttributeGroupChainXsd(5_000, includeRootRef)));
            swAg.Stop();
            Assert.Equal(XmlSchemaErrorCode.LimitExceeded, agEx.ErrorCode);
            Assert.True(swAg.Elapsed < TimeSpan.FromSeconds(2), $"Reverse 5,000 attributeGroup (ref={includeRootRef}) took {swAg.Elapsed}");
        }

        // 4. Reverse-declared 5,000-deep xs:group chains (both referenced and unreferenced)
        foreach (bool includeRootRef in new[] { true, false })
        {
            var swG = Stopwatch.StartNew();
            XmlSchemaException gEx = Assert.Throws<XmlSchemaException>(() =>
                XmlCompiledSchema.Compile(BuildReverseGroupChainXsd(5_000, includeRootRef)));
            swG.Stop();
            Assert.Equal(XmlSchemaErrorCode.LimitExceeded, gEx.ErrorCode);
            Assert.True(swG.Elapsed < TimeSpan.FromSeconds(2), $"Reverse 5,000 group (ref={includeRootRef}) took {swG.Elapsed}");
        }
    }

    [Fact]
    public void H09_ReverseDeclared_MaxCompilationDepth4Boundary_AcceptsDepth4AndRejectsDepth5()
    {
        var depth4Options = new XmlSchemaCompilationOptions { MaxCompilationDepth = 4 };

        // Reverse complexType chain: T0..T3 (depth 4) accepted, T0..T4 (depth 5) rejected
        Assert.NotNull(XmlCompiledSchema.Compile(BuildReverseComplexTypeChainXsd(4), depth4Options));
        Assert.Equal(
            XmlSchemaErrorCode.LimitExceeded,
            Assert.Throws<XmlSchemaException>(() =>
                XmlCompiledSchema.Compile(BuildReverseComplexTypeChainXsd(5), depth4Options)).ErrorCode);

        // Reverse simpleType chain: S0..S3 (depth 4) accepted, S0..S4 (depth 5) rejected
        Assert.NotNull(XmlCompiledSchema.Compile(BuildReverseSimpleTypePatternChainXsd(4), depth4Options));
        Assert.Equal(
            XmlSchemaErrorCode.LimitExceeded,
            Assert.Throws<XmlSchemaException>(() =>
                XmlCompiledSchema.Compile(BuildReverseSimpleTypePatternChainXsd(5), depth4Options)).ErrorCode);

        // Reverse unreferenced empty attributeGroup chain: AG0..AG3 (depth 4) accepted, AG0..AG4 (depth 5) rejected
        Assert.NotNull(XmlCompiledSchema.Compile(BuildReverseEmptyAttributeGroupChainXsd(4), depth4Options));
        Assert.Equal(
            XmlSchemaErrorCode.LimitExceeded,
            Assert.Throws<XmlSchemaException>(() =>
                XmlCompiledSchema.Compile(BuildReverseEmptyAttributeGroupChainXsd(5), depth4Options)).ErrorCode);

        // Reverse unreferenced group chain: G0 (<sequence/>, depth 1), G1 (seq->groupRef->G0, depth 3) accepted; G2 (depth 5) rejected
        Assert.NotNull(XmlCompiledSchema.Compile(BuildReverseEmptyGroupChainXsd(2), depth4Options));
        Assert.Equal(
            XmlSchemaErrorCode.LimitExceeded,
            Assert.Throws<XmlSchemaException>(() =>
                XmlCompiledSchema.Compile(BuildReverseEmptyGroupChainXsd(3), depth4Options)).ErrorCode);
    }

    [Fact]
    public void H09_UpaMemoization_400DeepOptionalReverseChain_And_RecursiveElementCycles_CompileAndValidateCleanly()
    {
        // 1. Raised MaxCompilationDepth = 500 on 400-deep reverse-declared complexType chain with minOccurs="0":
        //    proves O(N^3) UPA blowup is eliminated via memoization / iterative UPA.
        string chain400Xsd = BuildReverseComplexTypeChainWithOptionalElementsXsd(400);
        var sw = Stopwatch.StartNew();
        XmlCompiledSchema compiled400 = XmlCompiledSchema.Compile(chain400Xsd, new XmlSchemaCompilationOptions { MaxCompilationDepth = 500 });
        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"400-deep minOccurs=0 reverse complexType compile took {sw.Elapsed}");
        Assert.True(compiled400.Validate("<Root xmlns=\"urn:p30:rct\"><e0>1</e0><e399>2</e399></Root>").IsValid);
        Assert.False(compiled400.Validate("<Root xmlns=\"urn:p30:rct\"><e399>1</e399><e0>2</e0></Root>").IsValid);

        // 2. Self-recursive complexType (<xs:complexType name="Node"> referencing type="t:Node")
        const string selfRecursiveXsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:p30:rec" xmlns:t="urn:p30:rec" elementFormDefault="qualified">
              <xs:complexType name="Node">
                <xs:sequence>
                  <xs:element name="Val" type="xs:int"/>
                  <xs:element name="Next" type="t:Node" minOccurs="0"/>
                </xs:sequence>
              </xs:complexType>
              <xs:element name="Root" type="t:Node"/>
            </xs:schema>
            """;
        XmlCompiledSchema selfRecSchema = XmlCompiledSchema.Compile(selfRecursiveXsd);
        Assert.True(selfRecSchema.Validate("<Root xmlns=\"urn:p30:rec\"><Val>1</Val><Next><Val>2</Val><Next><Val>3</Val></Next></Next></Root>").IsValid);
        Assert.False(selfRecSchema.Validate("<Root xmlns=\"urn:p30:rec\"><Val>1</Val><Next><Val>bad</Val></Next></Root>").IsValid);

        // 3. Mutual element-type recursion (A <-> B)
        const string mutualRecursiveXsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:p30:mrec" xmlns:t="urn:p30:mrec" elementFormDefault="qualified">
              <xs:complexType name="A">
                <xs:sequence>
                  <xs:element name="BChild" type="t:B" minOccurs="0"/>
                </xs:sequence>
                <xs:attribute name="id" type="xs:int" use="required"/>
              </xs:complexType>
              <xs:complexType name="B">
                <xs:sequence>
                  <xs:element name="AChild" type="t:A" minOccurs="0"/>
                </xs:sequence>
                <xs:attribute name="tag" type="xs:token" use="required"/>
              </xs:complexType>
              <xs:element name="Root" type="t:A"/>
            </xs:schema>
            """;
        XmlCompiledSchema mutualSchema = XmlCompiledSchema.Compile(mutualRecursiveXsd);
        Assert.True(mutualSchema.Validate("<Root xmlns=\"urn:p30:mrec\" id=\"1\"><BChild tag=\"x\"><AChild id=\"2\"/></BChild></Root>").IsValid);
        Assert.False(mutualSchema.Validate("<Root xmlns=\"urn:p30:mrec\" id=\"1\"><BChild tag=\"x\"><AChild id=\"bad\"/></BChild></Root>").IsValid);
    }

    private static string BuildReverseComplexTypeChainXsd(int count)
    {
        var sb = new StringBuilder(count * 120 + 256);
        sb.Append("""<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:p30:rct0" xmlns:t="urn:p30:rct0">""");
        sb.Append("""<xs:complexType name="T0"/>""");
        for (int i = 1; i < count; i++)
        {
            sb.Append(CultureInfo.InvariantCulture,
                $"<xs:complexType name=\"T{i}\"><xs:complexContent><xs:extension base=\"t:T{i - 1}\"/></xs:complexContent></xs:complexType>");
        }
        sb.Append(CultureInfo.InvariantCulture, $"<xs:element name=\"Root\" type=\"t:T{count - 1}\"/></xs:schema>");
        return sb.ToString();
    }

    private static string BuildReverseComplexTypeChainWithOptionalElementsXsd(int count)
    {
        var sb = new StringBuilder(count * 160 + 256);
        sb.Append("""<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:p30:rct" xmlns:t="urn:p30:rct" elementFormDefault="qualified">""");
        sb.Append("""<xs:complexType name="T0"><xs:sequence><xs:element name="e0" type="xs:int" minOccurs="0"/></xs:sequence></xs:complexType>""");
        for (int i = 1; i < count; i++)
        {
            sb.Append(CultureInfo.InvariantCulture,
                $"<xs:complexType name=\"T{i}\"><xs:complexContent><xs:extension base=\"t:T{i - 1}\"><xs:sequence><xs:element name=\"e{i}\" type=\"xs:int\" minOccurs=\"0\"/></xs:sequence></xs:extension></xs:complexContent></xs:complexType>");
        }
        sb.Append(CultureInfo.InvariantCulture, $"<xs:element name=\"Root\" type=\"t:T{count - 1}\"/></xs:schema>");
        return sb.ToString();
    }

    private static string BuildReverseSimpleTypePatternChainXsd(int count)
    {
        var sb = new StringBuilder(count * 110 + 256);
        sb.Append("""<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:p30:rst" xmlns:t="urn:p30:rst">""");
        sb.Append("""<xs:simpleType name="S0"><xs:restriction base="xs:string"><xs:pattern value="a+"/></xs:restriction></xs:simpleType>""");
        for (int i = 1; i < count; i++)
        {
            sb.Append(CultureInfo.InvariantCulture,
                $"<xs:simpleType name=\"S{i}\"><xs:restriction base=\"t:S{i - 1}\"><xs:pattern value=\"a+\"/></xs:restriction></xs:simpleType>");
        }
        sb.Append(CultureInfo.InvariantCulture, $"<xs:element name=\"Root\" type=\"t:S{count - 1}\"/></xs:schema>");
        return sb.ToString();
    }

    private static string BuildReverseAttributeGroupChainXsd(int count, bool includeRootRef)
    {
        var sb = new StringBuilder(count * 100 + 256);
        sb.Append("""<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:p30:rag" xmlns:t="urn:p30:rag">""");
        sb.Append("""<xs:attributeGroup name="AG0"><xs:attribute name="leaf" type="xs:string"/></xs:attributeGroup>""");
        for (int i = 1; i < count; i++)
        {
            sb.Append(CultureInfo.InvariantCulture,
                $"<xs:attributeGroup name=\"AG{i}\"><xs:attributeGroup ref=\"t:AG{i - 1}\"/></xs:attributeGroup>");
        }
        if (includeRootRef)
        {
            sb.Append(CultureInfo.InvariantCulture,
                $"<xs:element name=\"Root\"><xs:complexType><xs:attributeGroup ref=\"t:AG{count - 1}\"/></xs:complexType></xs:element>");
        }
        sb.Append("</xs:schema>");
        return sb.ToString();
    }

    private static string BuildReverseGroupChainXsd(int count, bool includeRootRef)
    {
        var sb = new StringBuilder(count * 100 + 256);
        sb.Append("""<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:p30:rg" xmlns:t="urn:p30:rg">""");
        sb.Append("""<xs:group name="G0"><xs:sequence><xs:element name="Leaf" type="xs:string"/></xs:sequence></xs:group>""");
        for (int i = 1; i < count; i++)
        {
            sb.Append(CultureInfo.InvariantCulture,
                $"<xs:group name=\"G{i}\"><xs:sequence><xs:group ref=\"t:G{i - 1}\"/></xs:sequence></xs:group>");
        }
        if (includeRootRef)
        {
            sb.Append(CultureInfo.InvariantCulture,
                $"<xs:element name=\"Root\"><xs:complexType><xs:sequence><xs:group ref=\"t:G{count - 1}\"/></xs:sequence></xs:complexType></xs:element>");
        }
        sb.Append("</xs:schema>");
        return sb.ToString();
    }

    private static string BuildReverseEmptyAttributeGroupChainXsd(int count)
    {
        var sb = new StringBuilder(count * 90 + 128);
        sb.Append("""<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:p30:reag" xmlns:t="urn:p30:reag">""");
        sb.Append("""<xs:attributeGroup name="AG0"/>""");
        for (int i = 1; i < count; i++)
        {
            sb.Append(CultureInfo.InvariantCulture,
                $"<xs:attributeGroup name=\"AG{i}\"><xs:attributeGroup ref=\"t:AG{i - 1}\"/></xs:attributeGroup>");
        }
        sb.Append("</xs:schema>");
        return sb.ToString();
    }

    private static string BuildReverseEmptyGroupChainXsd(int count)
    {
        var sb = new StringBuilder(count * 90 + 128);
        sb.Append("""<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:p30:reg" xmlns:t="urn:p30:reg">""");
        sb.Append("""<xs:group name="G0"><xs:sequence/></xs:group>""");
        for (int i = 1; i < count; i++)
        {
            sb.Append(CultureInfo.InvariantCulture,
                $"<xs:group name=\"G{i}\"><xs:sequence><xs:group ref=\"t:G{i - 1}\"/></xs:sequence></xs:group>");
        }
        sb.Append("</xs:schema>");
        return sb.ToString();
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

    [Fact]
    public void M10_ElementText_PreRentLimitCheck_And_AttributeValueQuota()
    {
        const string xsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
              <xs:element name="r">
                <xs:complexType>
                  <xs:simpleContent>
                    <xs:extension base="xs:string">
                      <xs:attribute name="a" type="xs:string"/>
                    </xs:extension>
                  </xs:simpleContent>
                </xs:complexType>
              </xs:element>
            </xs:schema>
            """;

        XmlCompiledSchema schema = XmlCompiledSchema.Compile(xsd);

        // Unescaped element text far above MaxElementTextChars is rejected without renting multi-MiB buffer
        string oversizedText = "<r>" + new string('A', 4 * 1024 * 1024) + "</r>";
        var elemOpts = new XmlSchemaValidationOptions { MaxElementTextChars = 256 };
        XmlSchemaValidationResult elemRes = schema.Validate(oversizedText, elemOpts);
        Assert.False(elemRes.IsValid);
        Assert.Contains(elemRes.Diagnostics, static d => d.ErrorCode == XmlSchemaErrorCode.LimitExceeded && string.Equals(d.SchemaRule, "stx-limit-element-text", StringComparison.Ordinal));

        // Escaped element text above safe raw byte bound is rejected cleanly
        string escapedText = "<r>" + string.Concat(Enumerable.Repeat("&amp;", 500)) + "</r>";
        XmlSchemaValidationResult escElemRes = schema.Validate(escapedText, new XmlSchemaValidationOptions { MaxElementTextChars = 100 });
        Assert.False(escElemRes.IsValid);
        Assert.Contains(escElemRes.Diagnostics, static d => d.ErrorCode == XmlSchemaErrorCode.LimitExceeded && string.Equals(d.SchemaRule, "stx-limit-element-text", StringComparison.Ordinal));

        // Attribute value exact boundary passes, +1 fails with LimitExceeded
        var attrOpts = new XmlSchemaValidationOptions { MaxAttributeValueChars = 64 };
        Assert.True(schema.Validate("<r a=\"" + new string('x', 64) + "\">ok</r>", attrOpts).IsValid);

        XmlSchemaValidationResult attrOver = schema.Validate("<r a=\"" + new string('x', 65) + "\">ok</r>", attrOpts);
        Assert.False(attrOver.IsValid);
        Assert.Contains(attrOver.Diagnostics, static d => d.ErrorCode == XmlSchemaErrorCode.LimitExceeded && string.Equals(d.SchemaRule, "stx-limit-attribute-value", StringComparison.Ordinal));

        // Multi-byte UTF-8 attribute counting chars (64 'é' = 128 bytes <= 64 chars passes; 65 'é' = 130 bytes fails)
        Assert.True(schema.Validate("<r a=\"" + new string('é', 64) + "\">ok</r>", attrOpts).IsValid);
        XmlSchemaValidationResult utf8AttrOver = schema.Validate("<r a=\"" + new string('é', 65) + "\">ok</r>", attrOpts);
        Assert.False(utf8AttrOver.IsValid);
        Assert.Contains(utf8AttrOver.Diagnostics, static d => d.ErrorCode == XmlSchemaErrorCode.LimitExceeded);

        // Escaped attribute value over quota fails cleanly
        XmlSchemaValidationResult escAttrOver = schema.Validate("<r a=\"" + string.Concat(Enumerable.Repeat("&amp;", 65)) + "\">ok</r>", attrOpts);
        Assert.False(escAttrOver.IsValid);
        Assert.Contains(escAttrOver.Diagnostics, static d => d.ErrorCode == XmlSchemaErrorCode.LimitExceeded);

        // Invalid option value rejected
        Assert.Throws<InvalidOperationException>(() => schema.Validate("<r/>", new XmlSchemaValidationOptions { MaxAttributeValueChars = 0 }));

        // Streaming runner accepts MaxDocumentBytes = long.MaxValue without overflow
        using var ms = new MemoryStream("<r a=\"ok\">hello</r>"u8.ToArray());
        Assert.True(schema.Validate(ms, new XmlSchemaValidationOptions { MaxDocumentBytes = long.MaxValue }).IsValid);
    }

    [Fact]
    public void M10_Diagnostics_TruncateOversizedInvalidValues()
    {
        const string xsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
              <xs:simpleType name="OnlyDigits">
                <xs:restriction base="xs:string">
                  <xs:pattern value="[0-9]+"/>
                </xs:restriction>
              </xs:simpleType>
              <xs:simpleType name="UnionIntOrBool">
                <xs:union memberTypes="xs:int xs:boolean"/>
              </xs:simpleType>
              <xs:element name="r">
                <xs:complexType>
                  <xs:sequence>
                    <xs:element name="p" type="OnlyDigits"/>
                    <xs:element name="u" type="UnionIntOrBool"/>
                    <xs:element name="f" type="xs:string" fixed="expected"/>
                    <xs:element name="i" type="xs:int"/>
                  </xs:sequence>
                  <xs:attribute name="fa" type="xs:string" fixed="fixedattr"/>
                  <xs:attribute name="qa" type="xs:QName"/>
                </xs:complexType>
              </xs:element>
            </xs:schema>
            """;

        XmlCompiledSchema schema = XmlCompiledSchema.Compile(xsd);
        string huge = new('Z', 100_000);
        string surrogateBoundary = new string('A', 127) + "🚀" + "tail";
        string xml = $"<r fa=\"{huge}\" qa=\"badprefix:{huge}\"><p>{huge}</p><u>{huge}</u><f>{huge}</f><i>{huge}</i></r>";

        XmlSchemaValidationResult result = schema.Validate(xml);
        Assert.False(result.IsValid);
        Assert.True(result.Diagnostics.Count >= 6);
        foreach (XmlSchemaValidationDiagnostic diag in result.Diagnostics)
        {
            Assert.True(diag.Message.Length <= 256, $"Diagnostic message exceeded cap ({diag.Message.Length} chars): {diag.Message}");
            Assert.Contains("...", diag.Message, StringComparison.Ordinal);
        }

        // Surrogate pair straddling index 127/128 must not split into a lone high surrogate
        string surrogateXml = $"<r><p>{surrogateBoundary}</p><u>ok</u><f>expected</f><i>1</i></r>";
        XmlSchemaValidationResult surrogateRes = schema.Validate(surrogateXml);
        XmlSchemaValidationDiagnostic surrogateDiag = Assert.Single(surrogateRes.Diagnostics, static d => d.ErrorCode == XmlSchemaErrorCode.PatternMismatch);
        Assert.Contains("'" + new string('A', 127) + "...'", surrogateDiag.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(surrogateDiag.Message, static c => char.IsSurrogate(c));

        // Oversized xsi:nil, xsi:type (unbound prefix & unknown type) must also be truncated
        const string xsiXsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
              <xs:element name="r">
                <xs:complexType>
                  <xs:sequence>
                    <xs:element name="a" type="xs:string" nillable="true"/>
                    <xs:element name="b" type="xs:string"/>
                    <xs:element name="c" type="xs:string"/>
                  </xs:sequence>
                </xs:complexType>
              </xs:element>
            </xs:schema>
            """;
        XmlCompiledSchema xsiSchema = XmlCompiledSchema.Compile(xsiXsd);
        string xsiXml = $"<r xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><a xsi:nil=\"{huge}\"/><b xsi:type=\"{huge}:Type\"/><c xsi:type=\"{huge}\"/></r>";
        XmlSchemaValidationResult xsiRes = xsiSchema.Validate(xsiXml);
        Assert.False(xsiRes.IsValid);
        Assert.True(xsiRes.Diagnostics.Count >= 3);
        foreach (XmlSchemaValidationDiagnostic diag in xsiRes.Diagnostics)
        {
            Assert.True(diag.Message.Length <= 384, $"XSI diagnostic message exceeded cap ({diag.Message.Length} chars): {diag.Message}");
            Assert.Contains("...", diag.Message, StringComparison.Ordinal);
        }

        // Remaining quota == 0 with an escaped non-empty token rejects cleanly before copying/decoding
        XmlSchemaValidationResult zeroRemRes = xsiSchema.Validate(
            "<r><a>0123456789<![CDATA[x]]>&amp;</a><b/><c/></r>",
            new XmlSchemaValidationOptions { MaxElementTextChars = 10 });
        Assert.False(zeroRemRes.IsValid);
        Assert.Contains(zeroRemRes.Diagnostics, static d => d.ErrorCode == XmlSchemaErrorCode.LimitExceeded && string.Equals(d.SchemaRule, "stx-limit-element-text", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("selector", "child::")]
    [InlineData("field", "child::")]
    [InlineData("field", "attribute::")]
    [InlineData("field", "@")]
    [InlineData("field", "child::@a")]
    [InlineData("field", "child::attribute::a")]
    [InlineData("selector", "p:")]
    [InlineData("selector", ":a")]
    [InlineData("selector", "a:b:c")]
    [InlineData("selector", "item | ")]
    public void L03_ParseRestrictedXPath_MalformedAxesAndEmptySteps_ThrowXmlSchemaException(string element, string xpath)
    {
        string constraint = string.Equals(element, "selector", StringComparison.Ordinal)
            ? $"<xs:selector xpath=\"{xpath}\"/><xs:field xpath=\"@id\"/>"
            : $"<xs:selector xpath=\"item\"/><xs:field xpath=\"{xpath}\"/>";
        string xsd = $"""
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" xmlns:p="urn:p">
              <xs:element name="root">
                <xs:complexType>
                  <xs:sequence>
                    <xs:element name="item" maxOccurs="unbounded"/>
                  </xs:sequence>
                </xs:complexType>
                <xs:unique name="u">
                  {constraint}
                </xs:unique>
              </xs:element>
            </xs:schema>
            """;

        XmlSchemaException ex = Assert.Throws<XmlSchemaException>(() => XmlCompiledSchema.Compile(xsd));
        Assert.Equal(XmlSchemaErrorCode.SchemaCompileError, ex.ErrorCode);
    }

    [Theory]
    [InlineData("(?=a)a", XmlSchemaErrorCode.SchemaCompileError)]
    [InlineData("(?!a)b", XmlSchemaErrorCode.SchemaCompileError)]
    [InlineData("(?<=a)b", XmlSchemaErrorCode.SchemaCompileError)]
    [InlineData("(?<!a)b", XmlSchemaErrorCode.SchemaCompileError)]
    [InlineData("(?>a)", XmlSchemaErrorCode.SchemaCompileError)]
    [InlineData(@"(a)\1", XmlSchemaErrorCode.SchemaCompileError)]
    [InlineData("a{10000000}", XmlSchemaErrorCode.LimitExceeded)]
    [InlineData("a{99999999999999999999}", XmlSchemaErrorCode.LimitExceeded)]
    [InlineData("(a{1000}){1000}", XmlSchemaErrorCode.SchemaCompileError)]
    public void L04_XsdRegexPattern_UnsupportedConstructsAndHugeQuantifiers_ThrowXmlSchemaException(string pattern, XmlSchemaErrorCode expectedCode)
    {
        string escapedPattern = System.Security.SecurityElement.Escape(pattern)!;
        string xsd = $"""
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
              <xs:simpleType name="P">
                <xs:restriction base="xs:string">
                  <xs:pattern value="{escapedPattern}"/>
                </xs:restriction>
              </xs:simpleType>
              <xs:element name="r" type="P"/>
            </xs:schema>
            """;

        XmlSchemaException ex = Assert.Throws<XmlSchemaException>(() => XmlCompiledSchema.Compile(xsd));
        Assert.Equal(expectedCode, ex.ErrorCode);
    }

    [Fact]
    public void XsRedefine_And_UnresolvedXsInclude_FailClosed_And_InstanceSchemaLocationHints_NeverInvokeResolver()
    {
        // 1. <xs:redefine> must fail closed instead of dropping child restrictions and loading unrestricted base types
        const string baseXsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:sec:redef" xmlns:t="urn:sec:redef">
              <xs:simpleType name="CodeType"><xs:restriction base="xs:string"/></xs:simpleType>
              <xs:element name="Code" type="t:CodeType"/>
            </xs:schema>
            """;
        const string redefineXsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:sec:redef" xmlns:t="urn:sec:redef">
              <xs:redefine schemaLocation="base.xsd">
                <xs:simpleType name="CodeType">
                  <xs:restriction base="t:CodeType"><xs:maxLength value="3"/></xs:restriction>
                </xs:simpleType>
              </xs:redefine>
            </xs:schema>
            """;
        var resolver = new DictionaryXmlSchemaResolver().Add("base.xsd", Encoding.UTF8.GetBytes(baseXsd));
        XmlSchemaException redefEx = Assert.Throws<XmlSchemaException>(() =>
            XmlCompiledSchema.Compile(redefineXsd, new XmlSchemaCompilationOptions { Resolver = resolver }));
        Assert.Equal(XmlSchemaErrorCode.SchemaCompileError, redefEx.ErrorCode);

        // 2. Unresolved <xs:include> fails closed both when Resolver is null and when Resolver returns null
        const string includeXsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:sec:inc">
              <xs:include schemaLocation="missing-part.xsd"/>
              <xs:element name="Root" type="xs:string"/>
            </xs:schema>
            """;
        XmlSchemaException incNullResolverEx = Assert.Throws<XmlSchemaException>(() => XmlCompiledSchema.Compile(includeXsd));
        Assert.Equal(XmlSchemaErrorCode.SchemaCompileError, incNullResolverEx.ErrorCode);

        XmlSchemaException incMissingEx = Assert.Throws<XmlSchemaException>(() =>
            XmlCompiledSchema.Compile(includeXsd, new XmlSchemaCompilationOptions { Resolver = new DictionaryXmlSchemaResolver() }));
        Assert.Equal(XmlSchemaErrorCode.SchemaCompileError, incMissingEx.ErrorCode);

        // Cross-namespace <xs:include> targetNamespace mismatch fails closed
        const string wrongNsPart = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:sec:other">
              <xs:element name="Other" type="xs:string"/>
            </xs:schema>
            """;
        var wrongNsResolver = new DictionaryXmlSchemaResolver().Add("missing-part.xsd", Encoding.UTF8.GetBytes(wrongNsPart));
        XmlSchemaException wrongNsEx = Assert.Throws<XmlSchemaException>(() =>
            XmlCompiledSchema.Compile(includeXsd, new XmlSchemaCompilationOptions { Resolver = wrongNsResolver }));
        Assert.Equal(XmlSchemaErrorCode.SchemaCompileError, wrongNsEx.ErrorCode);

        // Preloaded cross-namespace <xs:include> in XmlSchemaSet ALSO fails closed (never bypassed by preloadedLocations)
        var badPreloadedSet = new XmlSchemaSet();
        badPreloadedSet.Add("urn:sec:inc", Encoding.UTF8.GetBytes(includeXsd), "main.xsd");
        badPreloadedSet.Add("urn:sec:other", Encoding.UTF8.GetBytes(wrongNsPart), "missing-part.xsd");
        Assert.Equal(XmlSchemaErrorCode.SchemaCompileError, Assert.Throws<XmlSchemaException>(() => badPreloadedSet.Compile()).ErrorCode);

        // Preloaded chameleon <xs:include> retargets into the including schema's namespace without phantom "" globals
        const string chameleonPart = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
              <xs:simpleType name="ChameleonCode"><xs:restriction base="xs:string"><xs:minLength value="2"/></xs:restriction></xs:simpleType>
            </xs:schema>
            """;
        const string chameleonMain = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:sec:cham" xmlns:t="urn:sec:cham">
              <xs:include schemaLocation="cham-part.xsd"/>
              <xs:element name="Item" type="t:ChameleonCode"/>
            </xs:schema>
            """;
        var chameleonSet = new XmlSchemaSet();
        chameleonSet.Add("urn:sec:cham", Encoding.UTF8.GetBytes(chameleonMain), "cham-main.xsd");
        chameleonSet.Add(targetNamespace: null, Encoding.UTF8.GetBytes(chameleonPart), "cham-part.xsd");
        XmlCompiledSchema chameleonCompiled = chameleonSet.Compile();
        Assert.True(chameleonCompiled.Validate("<Item xmlns=\"urn:sec:cham\">ok</Item>").IsValid);
        Assert.False(chameleonCompiled.Validate("<Item xmlns=\"urn:sec:cham\">x</Item>").IsValid);

        // DictionaryXmlSchemaResolver with targetNamespace registered for main.xsd never masks missing or relative <xs:include>
        var nsRegisteredMissingResolver = new DictionaryXmlSchemaResolver()
            .Add("sub/main.xsd", Encoding.UTF8.GetBytes(includeXsd), targetNamespace: "urn:sec:inc");
        var setWithNsFallbackTrap = new XmlSchemaSet();
        setWithNsFallbackTrap.Add("urn:sec:inc", Encoding.UTF8.GetBytes(includeXsd), "sub/main.xsd");
        Assert.Equal(
            XmlSchemaErrorCode.SchemaCompileError,
            Assert.Throws<XmlSchemaException>(() => setWithNsFallbackTrap.Compile(new XmlSchemaCompilationOptions { Resolver = nsRegisteredMissingResolver })).ErrorCode);

        var nsRegisteredRelativeResolver = new DictionaryXmlSchemaResolver()
            .Add("sub/main.xsd", Encoding.UTF8.GetBytes(chameleonMain), targetNamespace: "urn:sec:cham")
            .Add("sub/cham-part.xsd", Encoding.UTF8.GetBytes(chameleonPart));
        var setWithRelativeInclude = new XmlSchemaSet();
        setWithRelativeInclude.Add("urn:sec:cham", Encoding.UTF8.GetBytes(chameleonMain), "sub/main.xsd");
        Assert.True(setWithRelativeInclude.Compile(new XmlSchemaCompilationOptions { Resolver = nsRegisteredRelativeResolver }).Validate("<Item xmlns=\"urn:sec:cham\">ok</Item>").IsValid);

        // 3. Untrusted XML instance xsi:schemaLocation / xsi:noNamespaceSchemaLocation NEVER invokes IXmlSchemaResolver
        int resolverCalls = 0;
        var countingResolver = new CountingSchemaResolver(() => resolverCalls++);
        const string cleanXsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:sec:inst">
              <xs:element name="Order" type="xs:string"/>
            </xs:schema>
            """;
        XmlCompiledSchema compiled = XmlCompiledSchema.Compile(cleanXsd, new XmlSchemaCompilationOptions { Resolver = countingResolver });
        Assert.Equal(0, resolverCalls);

        const string hostileInstance = """
            <Order xmlns="urn:sec:inst"
                   xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"
                   xsi:schemaLocation="urn:sec:inst http://169.254.169.254/latest/meta-data/ urn:evil file:///etc/passwd"
                   xsi:noNamespaceSchemaLocation="http://attacker.example/evil.xsd">ok</Order>
            """;
        XmlSchemaValidationResult valRes = compiled.Validate(hostileInstance);
        Assert.True(valRes.IsValid);
        Assert.Equal(0, resolverCalls);
    }

    [Fact]
    public async Task Issue1253_StreamingSchemaValidation_DripIncompleteComment_RunsInLinearTime()
    {
        const string xsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
              <xs:element name="Order" type="xs:string"/>
            </xs:schema>
            """;
        XmlCompiledSchema schema = XmlCompiledSchema.Compile(xsd);

        const int bodyLen = 1_024 * 1024;
        var sb = new StringBuilder(bodyLen);
        while (sb.Length < bodyLen)
            sb.Append("a > ' \" < / b ");
        string commentBody = sb.ToString(0, bodyLen);

        byte[] validBytes = Encoding.UTF8.GetBytes($"<Order><!--{commentBody}-->ok</Order>");
        byte[] unclosedBytes = Encoding.UTF8.GetBytes($"<Order><!--{commentBody}");

        using (var syncDrip = new DripStream(validBytes, 128))
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            XmlSchemaValidationResult r = schema.Validate(syncDrip);
            sw.Stop();
            Assert.True(r.IsValid);
            Assert.True(sw.ElapsedMilliseconds < 2_000, $"Schema sync drip took {sw.ElapsedMilliseconds} ms");
        }

        await using (var asyncDrip = new DripStream(unclosedBytes, 128))
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            XmlSchemaValidationResult r = await schema.ValidateAsync(asyncDrip);
            sw.Stop();
            Assert.False(r.IsValid);
            Assert.Contains(r.Diagnostics, static d => d.ErrorCode == XmlSchemaErrorCode.XmlSyntaxError);
            Assert.True(sw.ElapsedMilliseconds < 2_000, $"Schema async drip took {sw.ElapsedMilliseconds} ms");
        }

        var pipe = new System.IO.Pipelines.Pipe(new System.IO.Pipelines.PipeOptions(pauseWriterThreshold: 0, resumeWriterThreshold: 0));
        var swPipe = System.Diagnostics.Stopwatch.StartNew();
        ValueTask<XmlSchemaValidationResult> pipeTask = schema.ValidateAsync(pipe.Reader);
        for (int off = 0; off < validBytes.Length; off += 128)
            await pipe.Writer.WriteAsync(validBytes.AsMemory(off, Math.Min(128, validBytes.Length - off)));
        await pipe.Writer.CompleteAsync();
        XmlSchemaValidationResult pipeRes = await pipeTask;
        swPipe.Stop();
        Assert.True(pipeRes.IsValid);
        Assert.True(swPipe.ElapsedMilliseconds < 2_000, $"Schema PipeReader drip took {swPipe.ElapsedMilliseconds} ms");
    }

    private sealed class DripStream(byte[] data, int chunk) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_pos >= data.Length) return 0;
            int n = Math.Min(Math.Min(count, chunk), data.Length - _pos);
            data.AsSpan(_pos, n).CopyTo(buffer.AsSpan(offset, n));
            _pos += n;
            return n;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_pos >= data.Length) return ValueTask.FromResult(0);
            int n = Math.Min(Math.Min(buffer.Length, chunk), data.Length - _pos);
            data.AsMemory(_pos, n).CopyTo(buffer);
            _pos += n;
            return ValueTask.FromResult(n);
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class CountingSchemaResolver(Action onCall) : IXmlSchemaResolver
    {
        public ReadOnlyMemory<byte>? ResolveSchema(string? targetNamespace, string? schemaLocation)
        {
            onCall();
            return null;
        }
    }
}

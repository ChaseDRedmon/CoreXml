using CoreXml.Schema;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Schema.Tests;

public sealed class TemporalEngineHardeningTests
{
    [Test]
    public void DateTime_ExtremeProlepticYears_AndPartialOrder_WorkWithoutOverflow()
    {
        const string xsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
              <xs:simpleType name="WideDateTime">
                <xs:restriction base="xs:dateTime">
                  <xs:minInclusive value="-30000-01-01T00:00:00Z"/>
                  <xs:maxInclusive value="30000-12-31T23:59:59Z"/>
                </xs:restriction>
              </xs:simpleType>
              <xs:simpleType name="HugeDate">
                <xs:restriction base="xs:date">
                  <xs:minInclusive value="-2147483647-01-01Z"/>
                  <xs:maxInclusive value="2147483647-12-31Z"/>
                </xs:restriction>
              </xs:simpleType>
              <xs:element name="r">
                <xs:complexType>
                  <xs:sequence>
                    <xs:element name="dt" type="WideDateTime" minOccurs="0"/>
                    <xs:element name="d" type="HugeDate" minOccurs="0"/>
                  </xs:sequence>
                </xs:complexType>
              </xs:element>
            </xs:schema>
            """;

        XmlCompiledSchema schema = XmlCompiledSchema.Compile(xsd);

        schema.Validate("<r><dt>30000-01-01T00:00:00Z</dt></r>").IsValid.ShouldBeTrue();
        schema.Validate("<r><dt>-30000-01-01T00:00:00Z</dt></r>").IsValid.ShouldBeTrue();
        schema.Validate("<r><dt>30001-01-01T00:00:00Z</dt></r>").IsValid.ShouldBeFalse();
        schema.Validate("<r><dt>-30001-01-01T00:00:00Z</dt></r>").IsValid.ShouldBeFalse();

        // Unzoned vs zoned ±14h boundary at >4-digit years
        schema.Validate("<r><dt>30000-12-31T09:59:58</dt></r>").IsValid.ShouldBeTrue();
        schema.Validate("<r><dt>30000-12-31T09:59:59</dt></r>").IsValid.ShouldBeFalse(); // indeterminate at -14:00 boundary
        schema.Validate("<r><dt>30000-12-31T10:00:00</dt></r>").IsValid.ShouldBeFalse();

        // Full ±int.MaxValue years without Int64 overflow
        schema.Validate("<r><d>-2147483647-01-01Z</d></r>").IsValid.ShouldBeTrue();
        schema.Validate("<r><d>2147483647-12-31Z</d></r>").IsValid.ShouldBeTrue();
        schema.Validate("<r><d>2147483647-12-31</d></r>").IsValid.ShouldBeFalse();
    }

    [Test]
    public void DateTime_SubTickPrecision_DistinguishesOrdersAndUniqueness()
    {
        const string xsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
              <xs:simpleType name="SubTickRange">
                <xs:restriction base="xs:dateTime">
                  <xs:minExclusive value="2026-01-01T00:00:00Z"/>
                  <xs:maxInclusive value="2026-01-01T00:00:00.00000001Z"/>
                </xs:restriction>
              </xs:simpleType>
              <xs:simpleType name="UnzonedSubTick">
                <xs:restriction base="xs:dateTime">
                  <xs:minExclusive value="2026-06-14T22:00:00Z"/>
                </xs:restriction>
              </xs:simpleType>
              <xs:simpleType name="NegYearSubTick">
                <xs:restriction base="xs:dateTime">
                  <xs:minExclusive value="-0001-01-01T00:00:00Z"/>
                </xs:restriction>
              </xs:simpleType>
              <xs:element name="r">
                <xs:complexType>
                  <xs:sequence>
                    <xs:element name="t" type="SubTickRange" minOccurs="0"/>
                    <xs:element name="u" type="UnzonedSubTick" minOccurs="0"/>
                    <xs:element name="n" type="NegYearSubTick" minOccurs="0"/>
                    <xs:element name="item" type="xs:dateTime" minOccurs="0" maxOccurs="unbounded"/>
                  </xs:sequence>
                </xs:complexType>
                <xs:unique name="uniqDt">
                  <xs:selector xpath="item"/>
                  <xs:field xpath="."/>
                </xs:unique>
              </xs:element>
            </xs:schema>
            """;

        XmlCompiledSchema schema = XmlCompiledSchema.Compile(xsd);

        schema.Validate("<r><t>2026-01-01T00:00:00.000000001Z</t></r>").IsValid.ShouldBeTrue();
        schema.Validate("<r><t>2026-01-01T00:00:00.00000001Z</t></r>").IsValid.ShouldBeTrue();
        schema.Validate("<r><t>2026-01-01T00:00:00.00000001000Z</t></r>").IsValid.ShouldBeTrue();
        schema.Validate("<r><t>2026-01-01T00:00:00Z</t></r>").IsValid.ShouldBeFalse();
        schema.Validate("<r><t>2026-01-01T00:00:00.000000011Z</t></r>").IsValid.ShouldBeFalse();
        schema.Validate("<r><t>2026-01-01T00:00:00.00000002Z</t></r>").IsValid.ShouldBeFalse();

        // Unzoned ±14h boundary incorporates sub-tick precision:
        // 2026-06-15T12:00:00.00000001 unzoned has earliest instant 2026-06-14T22:00:00.00000001Z > 2026-06-14T22:00:00Z
        schema.Validate("<r><u>2026-06-15T12:00:00.00000001</u></r>").IsValid.ShouldBeTrue();
        // 2026-06-15T12:00:00 unzoned has earliest instant 2026-06-14T22:00:00Z (indeterminate against minExclusive)
        schema.Validate("<r><u>2026-06-15T12:00:00</u></r>").IsValid.ShouldBeFalse();

        // Negative year sub-ticks move strictly forward in time
        schema.Validate("<r><n>-0001-01-01T00:00:00.00000001Z</n></r>").IsValid.ShouldBeTrue();
        schema.Validate("<r><n>-0001-01-01T00:00:00Z</n></r>").IsValid.ShouldBeFalse();

        // xs:unique treats .00000001Z and Z as distinct, and .000000010Z and .00000001Z as duplicates
        schema.Validate("<r><item>2026-01-01T00:00:00Z</item><item>2026-01-01T00:00:00.00000001Z</item></r>").IsValid.ShouldBeTrue();
        XmlSchemaValidationResult dup = schema.Validate("<r><item>2026-01-01T00:00:00.000000010Z</item><item>2026-01-01T00:00:00.00000001Z</item></r>");
        dup.IsValid.ShouldBeFalse();
        dup.Diagnostics.Any(static d => d.ErrorCode == XmlSchemaErrorCode.UniqueConstraintViolation).ShouldBeTrue();
    }

    [Test]
    public void Duration_LargeValues_ExactPartialOrder_SubTicks_And_400YearHashCanonicalization()
    {
        const string xsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
              <xs:simpleType name="OverOneDay">
                <xs:restriction base="xs:duration">
                  <xs:minExclusive value="P1D"/>
                </xs:restriction>
              </xs:simpleType>
              <xs:simpleType name="OverOneMonth">
                <xs:restriction base="xs:duration">
                  <xs:minExclusive value="P1M"/>
                </xs:restriction>
              </xs:simpleType>
              <xs:simpleType name="UnderOneYear">
                <xs:restriction base="xs:duration">
                  <xs:maxInclusive value="P1Y"/>
                </xs:restriction>
              </xs:simpleType>
              <xs:simpleType name="SignedRange">
                <xs:restriction base="xs:duration">
                  <xs:minExclusive value="-P20001MT500000000000S"/>
                  <xs:maxExclusive value="P20001MT500000000000S"/>
                </xs:restriction>
              </xs:simpleType>
              <xs:simpleType name="NegativeSubTick">
                <xs:restriction base="xs:duration">
                  <xs:maxExclusive value="PT0S"/>
                </xs:restriction>
              </xs:simpleType>
              <xs:simpleType name="PositiveSubTick">
                <xs:restriction base="xs:duration">
                  <xs:minExclusive value="PT0S"/>
                </xs:restriction>
              </xs:simpleType>
              <xs:simpleType name="FourHundredYears">
                <xs:restriction base="xs:duration">
                  <xs:enumeration value="P400Y"/>
                </xs:restriction>
              </xs:simpleType>
              <xs:element name="r">
                <xs:complexType>
                  <xs:sequence>
                    <xs:element name="raw" type="xs:duration" minOccurs="0"/>
                    <xs:element name="gt1d" type="OverOneDay" minOccurs="0"/>
                    <xs:element name="gt1m" type="OverOneMonth" minOccurs="0"/>
                    <xs:element name="le1y" type="UnderOneYear" minOccurs="0"/>
                    <xs:element name="sr" type="SignedRange" minOccurs="0"/>
                    <xs:element name="neg" type="NegativeSubTick" minOccurs="0"/>
                    <xs:element name="pos" type="PositiveSubTick" minOccurs="0"/>
                    <xs:element name="c400" type="FourHundredYears" minOccurs="0"/>
                    <xs:element name="item" type="xs:duration" minOccurs="0" maxOccurs="unbounded"/>
                  </xs:sequence>
                </xs:complexType>
                <xs:unique name="uniqDur">
                  <xs:selector xpath="item"/>
                  <xs:field xpath="."/>
                </xs:unique>
              </xs:element>
            </xs:schema>
            """;

        XmlCompiledSchema schema = XmlCompiledSchema.Compile(xsd);

        // Large durations previously rejected or overflowing
        schema.Validate("<r><raw>P999999999Y</raw></r>").IsValid.ShouldBeTrue();
        schema.Validate("<r><raw>P2147483648D</raw></r>").IsValid.ShouldBeTrue();
        schema.Validate("<r><raw>PT922337203685S</raw></r>").IsValid.ShouldBeTrue();
        schema.Validate("<r><raw>P1MT79228162514264337593543950335S</raw></r>").IsValid.ShouldBeTrue();
        // Exceeding Int128 ticks fails cleanly without throwing
        schema.Validate("<r><raw>PT999999999999999999999999999999999S</raw></r>").IsValid.ShouldBeFalse();

        // Exact 4-reference-date partial order (no broken |Months| > 20_000 heuristic or long overflow)
        schema.Validate("<r><gt1d>P2001Y</gt1d></r>").IsValid.ShouldBeTrue();
        schema.Validate("<r><gt1m>PT922337203684S</gt1m></r>").IsValid.ShouldBeTrue();
        schema.Validate("<r><gt1m>P1MT79228162514264337593543950335S</gt1m></r>").IsValid.ShouldBeTrue();
        schema.Validate("<r><le1y>P360D</le1y></r>").IsValid.ShouldBeTrue();
        schema.Validate("<r><le1y>P365D</le1y></r>").IsValid.ShouldBeFalse();
        schema.Validate("<r><sr>PT0S</sr></r>").IsValid.ShouldBeTrue();
        schema.Validate("<r><sr>-P20001MT500000000000S</sr></r>").IsValid.ShouldBeFalse();
        schema.Validate("<r><sr>P20001MT500000000000S</sr></r>").IsValid.ShouldBeFalse();

        // Signed sub-100ns precision: -PT0.00000001S < PT0S < PT0.00000001S
        schema.Validate("<r><neg>-PT0.00000001S</neg></r>").IsValid.ShouldBeTrue();
        schema.Validate("<r><neg>PT0S</neg></r>").IsValid.ShouldBeFalse();
        schema.Validate("<r><neg>-PT0.00000000S</neg></r>").IsValid.ShouldBeFalse();
        schema.Validate("<r><pos>PT0.00000001S</pos></r>").IsValid.ShouldBeTrue();
        schema.Validate("<r><pos>PT0S</pos></r>").IsValid.ShouldBeFalse();
        schema.Validate("<r><pos>-PT0.00000001S</pos></r>").IsValid.ShouldBeFalse();

        // 400-year Gregorian cycle equivalence in enumeration and xs:unique HashSet
        schema.Validate("<r><c400>P146097D</c400></r>").IsValid.ShouldBeTrue();
        schema.Validate("<r><c400>P4800M</c400></r>").IsValid.ShouldBeTrue();

        XmlSchemaValidationResult dupCycle = schema.Validate("<r><item>P400Y</item><item>P146097D</item></r>");
        dupCycle.IsValid.ShouldBeFalse();
        dupCycle.Diagnostics.Any(static d => d.ErrorCode == XmlSchemaErrorCode.UniqueConstraintViolation).ShouldBeTrue();

        XmlSchemaValidationResult dupNegCycle = schema.Validate("<r><item>-P400Y</item><item>-P146097D</item></r>");
        dupNegCycle.IsValid.ShouldBeFalse();
        dupNegCycle.Diagnostics.Any(static d => d.ErrorCode == XmlSchemaErrorCode.UniqueConstraintViolation).ShouldBeTrue();

        // Distinct sub-tick durations are unique
        schema.Validate("<r><item>-PT0.00000001S</item><item>PT0S</item><item>PT0.00000001S</item></r>").IsValid.ShouldBeTrue();

        // 4-reference-date equal pairs (P1Y365D == P2Y, -P1Y365D == -P2Y, P2Y365D == P3Y, P3Y365D == P4Y, P100Y36524D == P200Y)
        // must produce identical hash codes in xs:unique HashSet<XsdTypedValue> and match xs:enumeration.
        foreach ((string a, string b) in new[]
        {
            ("P1Y365D", "P2Y"),
            ("-P1Y365D", "-P2Y"),
            ("P2Y365D", "P3Y"),
            ("P3Y365D", "P4Y"),
            ("P100Y36524D", "P200Y"),
        })
        {
            XmlSchemaValidationResult dupPair = schema.Validate($"<r><item>{a}</item><item>{b}</item></r>");
            dupPair.IsValid.ShouldBeFalse($"Expected duplicate violation for {a} == {b}");
            dupPair.Diagnostics.Any(static d => d.ErrorCode == XmlSchemaErrorCode.UniqueConstraintViolation).ShouldBeTrue();
        }

        const string enumXsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
              <xs:simpleType name="TwoYears">
                <xs:restriction base="xs:duration">
                  <xs:enumeration value="P2Y"/>
                </xs:restriction>
              </xs:simpleType>
              <xs:element name="r" type="TwoYears"/>
            </xs:schema>
            """;
        XmlCompiledSchema enumSchema = XmlCompiledSchema.Compile(enumXsd);
        enumSchema.Validate("<r>P1Y365D</r>").IsValid.ShouldBeTrue();
    }
}

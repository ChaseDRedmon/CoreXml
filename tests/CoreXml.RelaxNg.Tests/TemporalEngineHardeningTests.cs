using CoreXml.RelaxNg;
using CoreXml.RelaxNg.Nvdl;
using Xunit;

namespace CoreXml.RelaxNg.Tests;

public sealed class TemporalEngineHardeningTests
{
    [Fact]
    public void DateTime_Date_Time_EnforceTimezonePartialOrder_24HourTime_ProlepticYears_And_SubTicks()
    {
        // Unzoned vs zoned equality and ±14h partial ordering
        RelaxNgSchema dtEq = RelaxNgSchema.CompileCompact("""element d { xsd:dateTime "2026-06-15T12:00:00Z" }""");
        Assert.True(dtEq.Validate("<d>2026-06-15T14:00:00+02:00</d>").IsValid);
        Assert.False(dtEq.Validate("<d>2026-06-15T12:00:00</d>").IsValid);
        Assert.False(dtEq.Validate("<d>2026-06-15T12:00:00.00000001Z</d>").IsValid);

        RelaxNgSchema dtRange = RelaxNgSchema.CompileCompact("""element d { xsd:dateTime { minInclusive = "2026-06-15T00:00:00Z" } }""");
        Assert.False(dtRange.Validate("<d>2026-06-15T12:00:00</d>").IsValid); // indeterminate within ±14h
        Assert.True(dtRange.Validate("<d>2026-06-15T14:00:01</d>").IsValid);  // earliest instant is 00:00:01Z >= 00:00:00Z

        // xs:time 24:00:00Z == 00:00:00Z (no day rollover)
        RelaxNgSchema timeEq = RelaxNgSchema.CompileCompact("""element t { xsd:time "00:00:00Z" }""");
        Assert.True(timeEq.Validate("<t>24:00:00Z</t>").IsValid);
        Assert.False(timeEq.Validate("<t>00:00:00</t>").IsValid);

        // Proleptic BCE, >4-digit years, and 9999/0001 boundary offsets
        RelaxNgSchema proleptic = RelaxNgSchema.CompileCompact("""
            element doc {
              element dt { xsd:dateTime }*,
              element d { xsd:date }*
            }
            """);
        Assert.True(proleptic.Validate("""
            <doc>
              <dt>9999-12-31T24:00:00Z</dt>
              <dt>9999-12-31T24:00:00+05:00</dt>
              <dt>-0001-01-01T00:00:00.00000001Z</dt>
              <d>-0001-01-01</d>
              <d>10000-01-01</d>
              <d>0001-01-01+01:00</d>
              <d>9999-12-31-01:00</d>
            </doc>
            """).IsValid);

        // Sub-100ns fractional ordering
        RelaxNgSchema subTickMin = RelaxNgSchema.CompileCompact("""element d { xsd:dateTime { minExclusive = "2026-01-01T00:00:00Z" } }""");
        Assert.True(subTickMin.Validate("<d>2026-01-01T00:00:00.00000001Z</d>").IsValid);
        Assert.False(subTickMin.Validate("<d>2026-01-01T00:00:00Z</d>").IsValid);
    }

    [Fact]
    public void AllFiveGregorianTypes_SupportValueEnumerationAndBoundFacets()
    {
        const string rnc = """
            element g {
              element ym { xsd:gYearMonth { minInclusive = "2026-01Z" maxExclusive = "2026-06Z" } },
              element y { xsd:gYear { enumeration = "-0001Z" enumeration = "2026Z" } },
              element md { xsd:gMonthDay { minInclusive = "--02-28Z" maxInclusive = "--02-29Z" } },
              element d { xsd:gDay { minExclusive = "---10Z" maxExclusive = "---20Z" } },
              element m { xsd:gMonth "--05Z" }
            }
            """;

        RelaxNgSchema schema = RelaxNgSchema.CompileCompact(rnc);
        Assert.True(schema.Validate("<g><ym>2026-02+00:00</ym><y>-0001+00:00</y><md>--02-29Z</md><d>---15Z</d><m>--05+00:00</m></g>").IsValid);
        // Unzoned vs zoned: 2026-02 is >14h away from both bounds (valid); 2026-01 is within ±14h of minInclusive 2026-01Z (indeterminate/rejected)
        Assert.True(schema.Validate("<g><ym>2026-02</ym><y>-0001Z</y><md>--02-29Z</md><d>---15Z</d><m>--05Z</m></g>").IsValid);
        Assert.False(schema.Validate("<g><ym>2026-01</ym><y>-0001Z</y><md>--02-29Z</md><d>---15Z</d><m>--05Z</m></g>").IsValid);
        Assert.False(schema.Validate("<g><ym>2026-06Z</ym><y>2026Z</y><md>--02-29Z</md><d>---15Z</d><m>--05Z</m></g>").IsValid);
        Assert.False(schema.Validate("<g><ym>2026-02Z</ym><y>2025Z</y><md>--02-29Z</md><d>---15Z</d><m>--05Z</m></g>").IsValid);
        Assert.False(schema.Validate("<g><ym>2026-02Z</ym><y>2026Z</y><md>--03-01Z</md><d>---15Z</d><m>--05Z</m></g>").IsValid);
        Assert.False(schema.Validate("<g><ym>2026-02Z</ym><y>2026Z</y><md>--02-29Z</md><d>---10Z</d><m>--05Z</m></g>").IsValid);
        Assert.False(schema.Validate("<g><ym>2026-02Z</ym><y>2026Z</y><md>--02-29Z</md><d>---15Z</d><m>--05</m></g>").IsValid);
    }

    [Fact]
    public void Duration_OverflowSafe_4ReferenceDateOrder_SubTickPrecision_And_CycleEquality()
    {
        const string rng = """
            <element xmlns="http://relaxng.org/ns/structure/1.0"
                     datatypeLibrary="http://www.w3.org/2001/XMLSchema-datatypes"
                     name="d">
              <data type="duration">
                <param name="maxInclusive">P2M</param>
              </data>
            </element>
            """;
        RelaxNgSchema max2m = RelaxNgSchema.CompileXml(rng);

        // Must cleanly reject without throwing OverflowException
        Assert.False(max2m.Validate("<d>P1MT79228162514264337593543950335S</d>").IsValid);
        Assert.True(max2m.Validate("<d>P1M</d>").IsValid);

        // P360D < P1Y across all 4 reference dates; P365D vs P1Y is incomparable
        RelaxNgSchema max1y = RelaxNgSchema.CompileCompact("""element d { xsd:duration { maxInclusive = "P1Y" } }""");
        Assert.True(max1y.Validate("<d>P360D</d>").IsValid);
        Assert.False(max1y.Validate("<d>P365D</d>").IsValid);

        // 30-digit fractional seconds do NOT round to zero
        RelaxNgSchema gt0 = RelaxNgSchema.CompileCompact("""element d { xsd:duration { minExclusive = "PT0S" } }""");
        Assert.True(gt0.Validate("<d>PT0.000000000000000000000000000001S</d>").IsValid);
        Assert.False(gt0.Validate("<d>PT0S</d>").IsValid);

        RelaxNgSchema lt0 = RelaxNgSchema.CompileCompact("""element d { xsd:duration { maxExclusive = "PT0S" } }""");
        Assert.True(lt0.Validate("<d>-PT0.000000000000000000000000000001S</d>").IsValid);
        Assert.False(lt0.Validate("<d>PT0S</d>").IsValid);

        // 400-year Gregorian cycle equivalence
        RelaxNgSchema eq400 = RelaxNgSchema.CompileCompact("""element d { xsd:duration "P400Y" }""");
        Assert.True(eq400.Validate("<d>P146097D</d>").IsValid);

        // Non-400-year 4-reference-date equal pairs (P1Y365D == P2Y, etc.) + Equals/GetHashCode contract on internal XsdDuration
        System.Reflection.Assembly rngAsm = typeof(RelaxNgSchema).Assembly;
        Type datatypesType = rngAsm.GetType("CoreXml.RelaxNg.Internal.RelaxNgDatatypes", throwOnError: true)!;
        Type kindEnumType = rngAsm.GetType("CoreXml.RelaxNg.Internal.BuiltInDatatypeKind", throwOnError: true)!;
        object xsdDurationKind = Enum.Parse(kindEnumType, "XsdDuration");
        Type datatypeValueType = rngAsm.GetType("CoreXml.RelaxNg.Internal.DatatypeValue", throwOnError: true)!;
        System.Reflection.MethodInfo tryParseBase = datatypesType.GetMethod(
            "TryParseBaseValue",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic,
            null,
            [kindEnumType, typeof(string), typeof(Func<string, string?>), datatypeValueType.MakeByRefType()],
            null)!;
        System.Reflection.PropertyInfo durProp = datatypeValueType.GetProperty(
            "DurationValue",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;

        object ParseDuration(string lexical)
        {
            object?[] args = [xsdDurationKind, lexical, null, null];
            Assert.True((bool)tryParseBase.Invoke(null, args)!);
            return durProp.GetValue(args[3])!;
        }

        foreach ((string a, string b) in new[]
        {
            ("P1Y365D", "P2Y"),
            ("-P1Y365D", "-P2Y"),
            ("P2Y365D", "P3Y"),
            ("P3Y365D", "P4Y"),
            ("P100Y36524D", "P200Y"),
            ("P400Y", "P146097D"),
        })
        {
            RelaxNgSchema eqPair = RelaxNgSchema.CompileCompact($"element d {{ xsd:duration \"{b}\" }}");
            Assert.True(eqPair.Validate($"<d>{a}</d>").IsValid, $"Expected {a} == {b}");

            object da = ParseDuration(a);
            object db = ParseDuration(b);
            Assert.True(da.Equals(db), $"Expected XsdDuration.Equals for {a} and {b}");
            Assert.Equal(da.GetHashCode(), db.GetHashCode());
        }

        // 20-digit xs:gYear ordering and equality bounds
        RelaxNgSchema bigGYear = RelaxNgSchema.CompileCompact("""
            element y {
              xsd:gYear {
                minInclusive = "99999999999999999998Z"
                maxInclusive = "99999999999999999999Z"
              }
            }
            """);
        Assert.True(bigGYear.Validate("<y>99999999999999999999+00:00</y>").IsValid);
        Assert.True(bigGYear.Validate("<y>99999999999999999998Z</y>").IsValid);
        Assert.False(bigGYear.Validate("<y>99999999999999999997Z</y>").IsValid);
        Assert.False(bigGYear.Validate("<y>100000000000000000000Z</y>").IsValid);
    }

    [Fact]
    public void NvdlDispatch_ValidatesRelaxNgProlepticTemporalAndDurationFacets()
    {
        const string nvdl = """
            <rules xmlns="http://purl.oclc.org/dsdl/nvdl/ns/structure/1.0">
              <namespace ns="urn:t3:event">
                <validate schema="event.rnc" schemaType="application/relax-ng-compact-syntax"/>
              </namespace>
            </rules>
            """;
        const string rnc = """
            default namespace = "urn:t3:event"
            element event {
              element at { xsd:dateTime { minExclusive = "-0001-12-31T23:59:59Z" } },
              element span { xsd:duration { minExclusive = "PT0S" maxInclusive = "P1Y" } }
            }
            """;
        var resolver = new DictionaryRelaxNgResourceResolver().Add("event.rnc", rnc);
        NvdlSchema schema = NvdlSchema.Compile(nvdl, new NvdlCompilationOptions { ResourceResolver = resolver });

        Assert.True(schema.Validate("""<event xmlns="urn:t3:event"><at>0001-01-01T00:00:00.00000001Z</at><span>P360D</span></event>""").IsValid);
        Assert.False(schema.Validate("""<event xmlns="urn:t3:event"><at>0001-01-01T00:00:00.00000001Z</at><span>P1MT79228162514264337593543950335S</span></event>""").IsValid);
    }
}

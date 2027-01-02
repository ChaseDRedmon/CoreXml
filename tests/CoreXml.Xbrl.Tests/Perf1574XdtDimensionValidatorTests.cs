using System.Text;
using CoreXml.Xbrl;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Xbrl.Tests;

[TestFixture]
public sealed class Perf1574XdtDimensionValidatorTests
{
    private const string InstanceXml = """
        <xbrli:xbrl
            xmlns:xbrli="http://www.xbrl.org/2003/instance"
            xmlns:xbrldi="http://xbrl.org/2006/xbrldi"
            xmlns:ex="http://example.com/tax">
          <xbrli:context id="c_ok">
            <xbrli:entity>
              <xbrli:identifier scheme="http://example.com/id">001</xbrli:identifier>
              <xbrli:segment>
                <xbrldi:explicitMember dimension="ex:RegionAxis">ex:North</xbrldi:explicitMember>
              </xbrli:segment>
            </xbrli:entity>
            <xbrli:period><xbrli:instant>2026-12-31</xbrli:instant></xbrli:period>
          </xbrli:context>
          <xbrli:context id="c_dup">
            <xbrli:entity>
              <xbrli:identifier scheme="http://example.com/id">001</xbrli:identifier>
              <xbrli:segment>
                <xbrldi:explicitMember dimension="ex:RegionAxis">ex:North</xbrldi:explicitMember>
                <xbrldi:explicitMember dimension="ex:RegionAxis">ex:South</xbrldi:explicitMember>
              </xbrli:segment>
            </xbrli:entity>
            <xbrli:period><xbrli:instant>2026-12-31</xbrli:instant></xbrli:period>
          </xbrli:context>
          <xbrli:context id="c_bad_mem">
            <xbrli:entity>
              <xbrli:identifier scheme="http://example.com/id">001</xbrli:identifier>
              <xbrli:segment>
                <xbrldi:explicitMember dimension="ex:RegionAxis">ex:Mars</xbrldi:explicitMember>
              </xbrli:segment>
            </xbrli:entity>
            <xbrli:period><xbrli:instant>2026-12-31</xbrli:instant></xbrli:period>
          </xbrli:context>
          <ex:Revenue contextRef="c_ok">100</ex:Revenue>
        </xbrli:xbrl>
        """;

    [Test]
    public void Validate_reports_duplicate_and_invalid_explicit_members_and_accepts_valid_hypercube()
    {
        const string ns = "http://example.com/tax";
        var regionAxis = new XmlExpandedName("RegionAxis", ns);
        var north = new XmlExpandedName("North", ns);
        var south = new XmlExpandedName("South", ns);
        var revenue = new XmlExpandedName("Revenue", ns);
        var hcName = new XmlExpandedName("SalesTable", ns);

        var dims = new Dictionary<XmlExpandedName, XdtDimensionDefinition>
        {
            [regionAxis] = new XdtDimensionDefinition(
                regionAxis,
                IsTyped: false,
                AllowedMembers: new HashSet<XmlExpandedName> { north, south }),
        };
        var hc = new XdtHypercube(hcName, Closed: true, [regionAxis]);
        var schema = new XdtSchema(
            dims,
            new Dictionary<XmlExpandedName, XdtHypercube> { [hcName] = hc },
            [new XdtPrimaryItemRule(revenue, IsAll: true, "segment", hc)]);

        XbrlInstance instance = XbrlInstanceReader.Parse(Encoding.UTF8.GetBytes(InstanceXml));
        XdtValidationResult result = XdtDimensionValidator.Validate(instance, schema);

        result.IsValid.ShouldBeFalse();
        result.Findings.ShouldContain(f => string.Equals(f.Code, "CXML_XDT_DUP_DIM", StringComparison.Ordinal) &&
            string.Equals(f.ContextId, "c_dup", StringComparison.Ordinal));
        result.Findings.ShouldContain(f => string.Equals(f.Code, "CXML_XDT_INVALID_MEMBER", StringComparison.Ordinal) &&
            string.Equals(f.ContextId, "c_bad_mem", StringComparison.Ordinal));
        result.Findings.ShouldNotContain(f => string.Equals(f.ContextId, "c_ok", StringComparison.Ordinal));
    }

    [Test]
    public void Validate_reports_unknown_dimension_and_all_hypercube_violation()
    {
        const string ns = "http://example.com/tax";
        var regionAxis = new XmlExpandedName("RegionAxis", ns);
        var revenue = new XmlExpandedName("Revenue", ns);
        var hcName = new XmlExpandedName("SalesTable", ns);
        var hc = new XdtHypercube(hcName, Closed: true, [regionAxis]);

        var schema = new XdtSchema(
            new Dictionary<XmlExpandedName, XdtDimensionDefinition>(),
            new Dictionary<XmlExpandedName, XdtHypercube> { [hcName] = hc },
            [new XdtPrimaryItemRule(revenue, IsAll: true, "scenario", hc)]);

        XbrlInstance instance = XbrlInstanceReader.Parse(Encoding.UTF8.GetBytes(InstanceXml));
        XdtValidationResult result = XdtDimensionValidator.Validate(instance, schema);

        result.IsValid.ShouldBeFalse();
        result.Findings.ShouldContain(f => string.Equals(f.Code, "CXML_XDT_UNKNOWN_DIM", StringComparison.Ordinal));
        result.Findings.ShouldContain(f => string.Equals(f.Code, "CXML_XDT_ALL_HYPERCUBE", StringComparison.Ordinal) &&
            string.Equals(f.ContextId, "c_ok", StringComparison.Ordinal));
    }
}

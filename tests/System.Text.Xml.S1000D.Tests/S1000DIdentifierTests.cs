using System.Text.Xml.Dom;
using System.Text.Xml.S1000D;
using Xunit;

namespace SystemTextXml.S1000D.Tests;

public sealed class S1000DIdentifierTests
{
    [Theory]
    [InlineData("DMC-S1000DBIKE-AAA-D00-00-00-00AA-041A-A_009-00_EN-US.XML", false, "009", "00", "EN", "US")]
    [InlineData("DMC-S1000DBIKE-AAA-D00-00-00-00AA-041A-A_00001-00_SX-US.XML", true, "00001", "00", "SX", "US")]
    [InlineData("DMC-AEROX1-A-29-10-0000-01A-520A-A-T01A_00012-03_en-US", true, "00012", "03", "EN", "US")]
    [InlineData("DMC-ACFT-B-A00-00-00-00A-022A-D", false, null, null, null, null)]
    public void DmcParser_parses_issue_4_1_through_6_0_identifiers(
        string raw,
        bool expectedExtended,
        string? expectedIssue,
        string? expectedInWork,
        string? expectedLang,
        string? expectedCountry)
    {
        DmcCode dmc = DmcParser.Parse(raw);
        Assert.Equal(expectedExtended, dmc.HasExtendedIssueNumber);
        Assert.Equal(expectedIssue, dmc.IssueNumber);
        Assert.Equal(expectedInWork, dmc.InWork);
        Assert.Equal(expectedLang, dmc.LanguageIsoCode);
        Assert.Equal(expectedCountry, dmc.CountryIsoCode);
        Assert.Equal(expectedExtended ? S1000DIssue.Issue50 : S1000DIssue.Issue41, dmc.InferredMinimumIssue);
        Assert.True(DmcParser.TryParse(dmc.ToCanonicalCode(), out DmcCode? roundTrip));
        Assert.Equal(dmc.ToCanonicalBaseCode(), roundTrip!.ToCanonicalBaseCode());
    }

    [Theory]
    [InlineData("")]
    [InlineData("PMC-S1000DBIKE-12345-00001-00")]
    [InlineData("DMC-S1000DBIKE-AAA-D00-00-00-00AA-041A-A_0001-00")] // 4-digit issue rejected
    [InlineData("DMC-../AAA-D00-00-00-00AA-041A-A")]
    [InlineData("DMC-S1000DBIKE-AAA-D00-00-00-00AA-041A-Z")] // invalid itemLocationCode
    [InlineData("DMC-S1000DBIKE-AAA-D00-00-00-00AA-041A-A\n_001-00")]
    [InlineData("DMC-AEROX1-A-29-10-0000-01A-520A-A-T01A-EXTRA")] // overflow dash segments
    [InlineData("DMC-S1000DBIKE-AAA-D00-00-00-00AA-041A-A_001-00_EN-US_EXTRA")] // overflow underscore groups
    [InlineData("DMC-S1000DBIKE-AAA-D00-00-00-00AA-041A-A_001-00-01")] // overflow suffix dash parts
    public void DmcParser_rejects_malformed_or_traversing_inputs(string raw)
    {
        Assert.False(DmcParser.TryParse(raw, out _));
        S1000DException ex = Assert.Throws<S1000DException>(() => DmcParser.Parse(raw));
        Assert.Equal(S1000DFailureKind.InvalidIdentifier, ex.FailureKind);
        Assert.Null(ex.InnerException);
        Assert.DoesNotContain(raw.Length > 0 ? raw : "DMC-NEVER", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("PMC-S1000DBIKE-U8025-EPWG1-00_005-00_SX-US.XML", false, "005")]
    [InlineData("PMC-AEROX1-12345-ABCDE-01_00002-01_EN-US.xml", true, "00002")]
    public void PmcParser_parses_3_and_5_digit_issues(string raw, bool expectedExtended, string expectedIssue)
    {
        PmcCode pmc = PmcParser.Parse(raw);
        Assert.Equal(expectedExtended, pmc.HasExtendedIssueNumber);
        Assert.Equal(expectedIssue, pmc.IssueNumber);
        Assert.Equal(expectedExtended ? S1000DIssue.Issue50 : S1000DIssue.Issue41, pmc.InferredMinimumIssue);
    }

    [Theory]
    [InlineData("ICN-S1000DBIKE-AAA-D000000-0-U8025-00536-A-001-01.SVG", false, false, "001", "SVG")]
    [InlineData("ICN-S1000DBIKE-AAA-D000000-0-U8025-00536-A-00001-01.svg", false, true, "00001", "SVG")]
    [InlineData("ICN-U8025-00536-00003-02.PNG", true, true, "00003", "PNG")]
    [InlineData("ICN-U8025-0-00536-A-004-01.CGM", true, false, "004", "CGM")]
    public void IcnParser_parses_model_and_cage_forms(
        string raw,
        bool expectedCage,
        bool expectedExtended,
        string expectedIssue,
        string expectedExt)
    {
        IcnCode icn = IcnParser.Parse(raw);
        Assert.Equal(expectedCage, icn.IsCageBased);
        Assert.Equal(expectedExtended, icn.HasExtendedIssueNumber);
        Assert.Equal(expectedIssue, icn.IssueNumber);
        Assert.Equal(expectedExt, icn.FileExtension);
    }

    [Theory]
    [InlineData("ICN-U8025-00536-0001-01.SVG")] // 4-digit issue rejected
    [InlineData("ICN-U8025-00536-001-00.SVG")] // security code 00 rejected
    [InlineData("ICN-U8025-../00536-001-01.SVG")]
    [InlineData("ICN-S1000DBIKE-AAA-D000000-0-U8025-00536-A-001-01-EXTRA.SVG")] // overflow dash segments
    public void IcnParser_rejects_invalid_identifiers(string raw)
    {
        Assert.False(IcnParser.TryParse(raw, out _));
        Assert.Throws<S1000DException>(() => IcnParser.Parse(raw));
    }

    [Fact]
    public void PmcParser_rejects_overflow_segments()
    {
        Assert.False(PmcParser.TryParse("PMC-S1000DBIKE-U8025-EPWG1-00-EXTRA", out _));
        Assert.False(PmcParser.TryParse("PMC-S1000DBIKE-U8025-EPWG1-00_005-00_EN-US_EXTRA", out _));
    }

    [Fact]
    public void DmcParser_and_PmcParser_parse_xml_elements()
    {
        const string xml = """
            <ident>
              <dmCode modelIdentCode="AEROX" systemDiffCode="A" systemCode="29" subSystemCode="1" subSubSystemCode="0"
                      assyCode="00" disassyCode="00" disassyCodeVariant="A" infoCode="040" infoCodeVariant="A" itemLocationCode="A"/>
              <pmCode modelIdentCode="AEROX" pmIssuer="U8025" pmNumber="PM001" pmVolume="01"/>
              <issueInfo issueNumber="00001" inWork="00"/>
              <language languageIsoCode="en" countryIsoCode="US"/>
            </ident>
            """;

        using XmlDocument doc = XmlDocument.Parse(xml);
        XmlElementView[] children = doc.RootElement.Elements().ToArray();
        DmcCode dmc = DmcParser.ParseElement(children[0], children[2], children[3]);
        PmcCode pmc = PmcParser.ParseElement(children[1], children[2], children[3]);

        Assert.True(dmc.HasExtendedIssueNumber);
        Assert.Equal("DMC-AEROX-A-29-10-00-00A-040A-A_00001-00_EN-US", dmc.ToCanonicalCode());
        Assert.True(pmc.HasExtendedIssueNumber);
        Assert.Equal("PMC-AEROX-U8025-PM001-01_00001-00_EN-US", pmc.ToCanonicalCode());
    }
}

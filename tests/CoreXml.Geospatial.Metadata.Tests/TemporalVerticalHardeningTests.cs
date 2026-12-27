using CoreXml.Geospatial.Metadata;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Geospatial.Metadata.Tests;

public sealed class TemporalVerticalHardeningTests
{
    private static string BuildIso19115_3(string dateElementXml) =>
        $"""
        <mdb:MD_Metadata
          xmlns:mdb="https://schemas.isotc211.org/19115/-3/mdb/1.0"
          xmlns:mri="https://schemas.isotc211.org/19115/-3/mri/1.0"
          xmlns:cit="https://schemas.isotc211.org/19115/-3/cit/2.0"
          xmlns:mcc="https://schemas.isotc211.org/19115/-3/mcc/1.0"
          xmlns:gco="https://schemas.isotc211.org/19115/-3/gco/1.0"
          xmlns:gex="https://schemas.isotc211.org/19115/-3/gex/1.0">
          <mdb:metadataIdentifier>
            <mcc:MD_Identifier><mcc:code><gco:CharacterString>ds-1</gco:CharacterString></mcc:code></mcc:MD_Identifier>
          </mdb:metadataIdentifier>
          <mdb:contact><cit:CI_Responsibility><cit:party><cit:CI_Organisation><cit:name><gco:CharacterString>Org</gco:CharacterString></cit:name></cit:CI_Organisation></cit:party></cit:CI_Responsibility></mdb:contact>
          <mdb:dateInfo><cit:CI_Date><cit:date>{dateElementXml}</cit:date></cit:CI_Date></mdb:dateInfo>
          <mdb:identificationInfo>
            <mri:MD_DataIdentification>
              <mri:citation><cit:CI_Citation><cit:title><gco:CharacterString>Title</gco:CharacterString></cit:title></cit:CI_Citation></mri:citation>
              <mri:abstract><gco:CharacterString>Abstract</gco:CharacterString></mri:abstract>
            </mri:MD_DataIdentification>
          </mdb:identificationInfo>
        </mdb:MD_Metadata>
        """;
    [TestCase("<gco:Date>2025-02-29</gco:Date>")]
    [TestCase("<gco:DateTime>2026-01-01garbage</gco:DateTime>")]
    [TestCase("<gco:DateTime>2026-01-01T25:00:00Z</gco:DateTime>")]
    [TestCase("<gco:DateTime>2026-01-01T12:00:00z</gco:DateTime>")]
    public void Validator_RejectsInvalidDatesInStructuralIssuesAndInspireSchematron(string dateElementXml)
    {
        Iso19115ValidationResult res = Iso19115MetadataValidator.Validate(BuildIso19115_3(dateElementXml));
        res.IsValid.ShouldBeFalse();
        res.Issues.Any(i => string.Equals(i.Code, "ISO19115_INVALID_DATE", StringComparison.Ordinal)).ShouldBeTrue();
        res.SchematronReport!.Findings.Any(f => string.Equals(f.AssertionId, "ins-date", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public void Validator_Gmd_RejectsInvalidDateTimeSuffix()
    {
        const string gmd = """
            <gmd:MD_Metadata xmlns:gmd="http://www.isotc211.org/2005/gmd" xmlns:gco="http://www.isotc211.org/2005/gco">
              <gmd:fileIdentifier><gco:CharacterString>gmd-1</gco:CharacterString></gmd:fileIdentifier>
              <gmd:contact><gmd:CI_ResponsibleParty><gmd:organisationName><gco:CharacterString>Org</gco:CharacterString></gmd:organisationName></gmd:CI_ResponsibleParty></gmd:contact>
              <gmd:dateStamp><gco:DateTime>2024-01-20extra</gco:DateTime></gmd:dateStamp>
              <gmd:identificationInfo>
                <gmd:MD_DataIdentification>
                  <gmd:citation><gmd:CI_Citation><gmd:title><gco:CharacterString>Title</gco:CharacterString></gmd:title></gmd:CI_Citation></gmd:citation>
                  <gmd:abstract><gco:CharacterString>Abstract</gco:CharacterString></gmd:abstract>
                </gmd:MD_DataIdentification>
              </gmd:identificationInfo>
            </gmd:MD_Metadata>
            """;

        Iso19115ValidationResult res = Iso19115MetadataValidator.Validate(gmd);
        res.IsValid.ShouldBeFalse();
        res.Issues.Any(i => string.Equals(i.Code, "ISO19115_INVALID_DATE", StringComparison.Ordinal)).ShouldBeTrue();
        res.SchematronReport!.Findings.Any(f => string.Equals(f.AssertionId, "ins-date", StringComparison.Ordinal)).ShouldBeTrue();
    }
}

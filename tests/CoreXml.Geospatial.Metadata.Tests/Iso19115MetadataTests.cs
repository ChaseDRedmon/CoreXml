using System.Text;
using CoreXml.Catalogs;
using CoreXml.Geospatial.Metadata;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Geospatial.Metadata.Tests;

public sealed class Iso19115MetadataTests
{
    private const string Iso19115_3_2023 = """
        <mdb:MD_Metadata
          xmlns:mdb="https://schemas.isotc211.org/19115/-3/mdb/1.0"
          xmlns:mri="https://schemas.isotc211.org/19115/-3/mri/1.0"
          xmlns:cit="https://schemas.isotc211.org/19115/-3/cit/2.0"
          xmlns:mcc="https://schemas.isotc211.org/19115/-3/mcc/1.0"
          xmlns:gco="https://schemas.isotc211.org/19115/-3/gco/1.0"
          xmlns:gex="https://schemas.isotc211.org/19115/-3/gex/1.0"
          xmlns:mrs="https://schemas.isotc211.org/19115/-3/mrs/1.0">
          <mdb:metadataIdentifier>
            <mcc:MD_Identifier><mcc:code><gco:CharacterString>ds-2023-001</gco:CharacterString></mcc:code></mcc:MD_Identifier>
          </mdb:metadataIdentifier>
          <mdb:contact><cit:CI_Responsibility><cit:party><cit:CI_Organisation><cit:name><gco:CharacterString>Synthetic Geo Agency</gco:CharacterString></cit:name></cit:CI_Organisation></cit:party></cit:CI_Responsibility></mdb:contact>
          <mdb:dateInfo><cit:CI_Date><cit:date><gco:DateTime>2026-05-01T12:00:00Z</gco:DateTime></cit:date></cit:CI_Date></mdb:dateInfo>
          <mdb:referenceSystemInfo><mrs:MD_ReferenceSystem><mrs:referenceSystemIdentifier><mcc:MD_Identifier><mcc:code><gco:CharacterString>EPSG:4326</gco:CharacterString></mcc:code></mcc:MD_Identifier></mrs:referenceSystemIdentifier></mrs:MD_ReferenceSystem></mdb:referenceSystemInfo>
          <mdb:identificationInfo>
            <mri:MD_DataIdentification>
              <mri:citation><cit:CI_Citation><cit:title><gco:CharacterString>Elevation Grid 2026</gco:CharacterString></cit:title></cit:CI_Citation></mri:citation>
              <mri:abstract><gco:CharacterString>Synthetic elevation dataset for unit testing.</gco:CharacterString></mri:abstract>
              <mri:extent><gex:EX_Extent><gex:geographicElement><gex:EX_GeographicBoundingBox>
                <gex:westBoundLongitude><gco:Decimal>-10.5</gco:Decimal></gex:westBoundLongitude>
                <gex:eastBoundLongitude><gco:Decimal>20.5</gco:Decimal></gex:eastBoundLongitude>
                <gex:southBoundLatitude><gco:Decimal>40.0</gco:Decimal></gex:southBoundLatitude>
                <gex:northBoundLatitude><gco:Decimal>55.0</gco:Decimal></gex:northBoundLatitude>
              </gex:EX_GeographicBoundingBox></gex:geographicElement></gex:EX_Extent></mri:extent>
            </mri:MD_DataIdentification>
          </mdb:identificationInfo>
        </mdb:MD_Metadata>
        """;

    private const string Iso19115_3_Legacy = """
        <mdb:MD_Metadata
          xmlns:mdb="http://standards.iso.org/iso/19115/-3/mdb/2.0"
          xmlns:mri="http://standards.iso.org/iso/19115/-3/mri/1.0"
          xmlns:cit="http://standards.iso.org/iso/19115/-3/cit/2.0"
          xmlns:mcc="http://standards.iso.org/iso/19115/-3/mcc/1.0"
          xmlns:gco="http://standards.iso.org/iso/19115/-3/gco/1.0"
          xmlns:gex="http://standards.iso.org/iso/19115/-3/gex/1.0">
          <mdb:metadataIdentifier>
            <mcc:MD_Identifier><mcc:code><gco:CharacterString>ds-legacy-001</gco:CharacterString></mcc:code></mcc:MD_Identifier>
          </mdb:metadataIdentifier>
          <mdb:contact><cit:CI_Responsibility><cit:party><cit:CI_Organisation><cit:name><gco:CharacterString>Legacy Agency</gco:CharacterString></cit:name></cit:CI_Organisation></cit:party></cit:CI_Responsibility></mdb:contact>
          <mdb:dateInfo><cit:CI_Date><cit:date><gco:Date>2025-11-15</gco:Date></cit:date></cit:CI_Date></mdb:dateInfo>
          <mdb:identificationInfo>
            <mri:MD_DataIdentification>
              <mri:citation><cit:CI_Citation><cit:title><gco:CharacterString>Legacy Roads</gco:CharacterString></cit:title></cit:CI_Citation></mri:citation>
              <mri:abstract><gco:CharacterString>Synthetic legacy ISO 19115-3 dataset.</gco:CharacterString></mri:abstract>
              <mri:extent><gex:EX_Extent><gex:geographicElement><gex:EX_GeographicBoundingBox>
                <gex:westBoundLongitude><gco:Decimal>-5.0</gco:Decimal></gex:westBoundLongitude>
                <gex:eastBoundLongitude><gco:Decimal>5.0</gco:Decimal></gex:eastBoundLongitude>
                <gex:southBoundLatitude><gco:Decimal>45.0</gco:Decimal></gex:southBoundLatitude>
                <gex:northBoundLatitude><gco:Decimal>50.0</gco:Decimal></gex:northBoundLatitude>
              </gex:EX_GeographicBoundingBox></gex:geographicElement></gex:EX_Extent></mri:extent>
            </mri:MD_DataIdentification>
          </mdb:identificationInfo>
        </mdb:MD_Metadata>
        """;

    private const string Iso19139Gmd = """
        <gmd:MD_Metadata xmlns:gmd="http://www.isotc211.org/2005/gmd" xmlns:gco="http://www.isotc211.org/2005/gco">
          <gmd:fileIdentifier><gco:CharacterString>gmd-001</gco:CharacterString></gmd:fileIdentifier>
          <gmd:language><gmd:LanguageCode codeListValue="eng"/></gmd:language>
          <gmd:contact><gmd:CI_ResponsibleParty><gmd:organisationName><gco:CharacterString>GMD Org</gco:CharacterString></gmd:organisationName></gmd:CI_ResponsibleParty></gmd:contact>
          <gmd:dateStamp><gco:Date>2024-01-20</gco:Date></gmd:dateStamp>
          <gmd:identificationInfo>
            <gmd:MD_DataIdentification>
              <gmd:citation><gmd:CI_Citation><gmd:title><gco:CharacterString>GMD Rivers</gco:CharacterString></gmd:title></gmd:CI_Citation></gmd:citation>
              <gmd:abstract><gco:CharacterString>Synthetic ISO 19139 gmd metadata record.</gco:CharacterString></gmd:abstract>
              <gmd:extent><gmd:EX_Extent><gmd:geographicElement><gmd:EX_GeographicBoundingBox>
                <gmd:westBoundLongitude><gco:Decimal>2.0</gco:Decimal></gmd:westBoundLongitude>
                <gmd:eastBoundLongitude><gco:Decimal>8.0</gco:Decimal></gmd:eastBoundLongitude>
                <gmd:southBoundLatitude><gco:Decimal>48.0</gco:Decimal></gmd:southBoundLatitude>
                <gmd:northBoundLatitude><gco:Decimal>52.0</gco:Decimal></gmd:northBoundLatitude>
              </gmd:EX_GeographicBoundingBox></gmd:geographicElement></gmd:EX_Extent></gmd:extent>
            </gmd:MD_DataIdentification>
          </gmd:identificationInfo>
        </gmd:MD_Metadata>
        """;
    [TestCase(Iso19115Profile.Iso19115Part3Edition2023,"ds-2023-001","Elevation Grid 2026",Iso19115_3_2023)]
    [TestCase(Iso19115Profile.Iso19115Part3Legacy,"ds-legacy-001","Legacy Roads",Iso19115_3_Legacy)]
    [TestCase(Iso19115Profile.Iso19139Gmd,"gmd-001","GMD Rivers",Iso19139Gmd)]
    public void Validate_PassesAcross2023LegacyAndGmdProfiles(Iso19115Profile expectedProfile, string expectedId, string expectedTitle, string xml)
    {
        Iso19115ValidationResult result = Iso19115MetadataValidator.Validate(xml);
        result.IsValid.ShouldBeTrue(string.Join("; ", result.Issues.Select(i => i.Message)));
        result.Profile.ShouldBe(expectedProfile);
        result.Record.FileIdentifier.ShouldBe(expectedId);
        result.Record.Title.ShouldBe(expectedTitle);
        result.SchematronReport.ShouldNotBeNull();
        result.SchematronReport!.IsValid.ShouldBeTrue();
    }

    [Test]
    public void Validate_InspireSchematronXPath2_DetectsInvalidBoundingBox()
    {
        string bad = Iso19115_3_2023.Replace("<gco:Decimal>40.0</gco:Decimal>", "<gco:Decimal>60.0</gco:Decimal>", StringComparison.Ordinal);
        Iso19115ValidationResult result = Iso19115MetadataValidator.Validate(bad);
        result.IsValid.ShouldBeFalse();
        result.Issues.Any(i => string.Equals(i.Code, "ISO19115_INVALID_BBOX", StringComparison.Ordinal)).ShouldBeTrue();
        result.SchematronReport.ShouldNotBeNull();
        result.SchematronReport!.IsValid.ShouldBeFalse();
        result.SchematronReport.Findings.Any(f => string.Equals(f.AssertionId, "ins-bbox-lat", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public void Validate_SupportsOfflineCatalogBackedXsdValidation()
    {
        const string catalogXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <uri name="http://example.invalid/iso/common.xsd" uri="schemas/common.xsd"/>
            </catalog>
            """;
        const string commonXsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="https://schemas.isotc211.org/19115/-3/gco/1.0" elementFormDefault="qualified">
              <xs:element name="CharacterString" type="xs:string"/>
            </xs:schema>
            """;
        const string rootXsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" xmlns:gco="https://schemas.isotc211.org/19115/-3/gco/1.0" targetNamespace="https://schemas.isotc211.org/19115/-3/mdb/1.0" elementFormDefault="qualified">
              <xs:import namespace="https://schemas.isotc211.org/19115/-3/gco/1.0" schemaLocation="http://example.invalid/iso/common.xsd"/>
              <xs:element name="MD_Metadata">
                <xs:complexType><xs:sequence><xs:any minOccurs="0" maxOccurs="unbounded" processContents="skip"/></xs:sequence></xs:complexType>
              </xs:element>
            </xs:schema>
            """;

        XmlCatalog catalog = XmlCatalog.Parse(catalogXml);
        byte[] commonBytes = Encoding.UTF8.GetBytes(commonXsd);
        var resolver = new CatalogSchemaResolver(catalog, key => string.Equals(key, "schemas/common.xsd", StringComparison.Ordinal) ? (ReadOnlyMemory<byte>?)commonBytes : null);
        Iso19115ValidationResult result = Iso19115MetadataValidator.Validate(Iso19115_3_2023, new Iso19115ValidationOptions
        {
            RootSchemaXml = rootXsd,
            RootSchemaTargetNamespace = Iso19115Namespaces.Mdb2023,
            CatalogSchemaResolver = resolver,
        });

        result.IsValid.ShouldBeTrue();
        result.SchemaResult.ShouldNotBeNull();
        result.SchemaResult!.IsValid.ShouldBeTrue();
    }

    [Test]
    public void Read_RejectsDtdFailClosed()
    {
        const string dtd = "<!DOCTYPE mdb:MD_Metadata><mdb:MD_Metadata xmlns:mdb=\"https://schemas.isotc211.org/19115/-3/mdb/1.0\"/>";
        ShouldlyTestExtensions.ShouldThrowExact<Iso19115Exception>(() => Iso19115MetadataReader.Read(dtd)).FailureKind.ShouldBe(Iso19115FailureKind.InvalidXml);
    }
    [TestCase("https://schemas.isotc211.org/19115/-3/mdb/2.0",Iso19115Profile.Iso19115Part3Edition2023)]
    [TestCase("http://standards.iso.org/iso/19115/-3/mdb/1.0",Iso19115Profile.Iso19115Part3Legacy)]
    public void Validate_AppliesInspireSchematronOnAlternateMdbVersions(string mdbUri, Iso19115Profile expectedProfile)
    {
        string source = expectedProfile == Iso19115Profile.Iso19115Part3Edition2023
            ? Iso19115_3_2023.Replace(Iso19115Namespaces.Mdb2023, mdbUri, StringComparison.Ordinal)
            : Iso19115_3_Legacy.Replace(Iso19115Namespaces.MdbLegacy20, mdbUri, StringComparison.Ordinal);

        Iso19115ValidationResult ok = Iso19115MetadataValidator.Validate(source);
        ok.IsValid.ShouldBeTrue();
        ok.Profile.ShouldBe(expectedProfile);
        ok.SchematronReport.ShouldNotBeNull();
        (ok.SchematronReport!.RulesEvaluated > 0).ShouldBeTrue();

        string badDate = source
            .Replace("2026-05-01T12:00:00Z", "not-a-date", StringComparison.Ordinal)
            .Replace("2025-11-15", "not-a-date", StringComparison.Ordinal);
        Iso19115ValidationResult invalid = Iso19115MetadataValidator.Validate(badDate);
        invalid.IsValid.ShouldBeFalse();
        invalid.SchematronReport!.Findings.Any(f => string.Equals(f.AssertionId, "ins-date", StringComparison.Ordinal)).ShouldBeTrue();
    }
    [TestCase("NaN")]
    [TestCase("Infinity")]
    [TestCase("1e5")]
    public void Validate_NonDecimalBoundingBox_ReportsDiagnosticsWithoutThrowing(string badValue)
    {
        string xml = Iso19115_3_2023.Replace("<gco:Decimal>-10.5</gco:Decimal>", $"<gco:Decimal>{badValue}</gco:Decimal>", StringComparison.Ordinal);
        Iso19115ValidationResult res = Iso19115MetadataValidator.Validate(xml);
        res.IsValid.ShouldBeFalse();
        res.SchematronReport.ShouldNotBeNull();
        res.SchematronReport!.Findings.Any(f => string.Equals(f.AssertionId, "ins-bbox-lon", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public void ValidationResult_WarningOnlyIssuesStayValid_ErrorIssuesInvalidate()
    {
        Iso19115MetadataRecord record = Iso19115MetadataReader.Read(Iso19115_3_2023);
        var warningOnly = new Iso19115ValidationResult(
            record,
            [new Iso19115ValidationIssue("W001", "Advisory warning.", IsError: false)],
            schemaResult: null,
            schematronReport: null);
        warningOnly.IsValid.ShouldBeTrue();

        var withError = new Iso19115ValidationResult(
            record,
            [
                new Iso19115ValidationIssue("W001", "Advisory warning.", IsError: false),
                new Iso19115ValidationIssue("E001", "Fatal issue.", IsError: true),
            ],
            schemaResult: null,
            schematronReport: null);
        withError.IsValid.ShouldBeFalse();
    }
}

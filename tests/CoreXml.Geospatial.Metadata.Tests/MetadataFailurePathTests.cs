using CoreXml.Schematron;
using CoreXml.TestSupport;
using CoreXml.XPath2;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Geospatial.Metadata.Tests;

[TestFixture]
public sealed class MetadataFailurePathTests
{
    [Test]
    public void Iso19115MetadataValidator_InvalidRootSchemaXml_WrapsInIso19115Exception()
    {
        const string validMeta = """
            <mdb:MD_Metadata xmlns:mdb="http://standards.iso.org/iso/19115/-3/mdb/2.0"
                             xmlns:mcc="http://standards.iso.org/iso/19115/-3/mcc/1.0"
                             xmlns:gco="http://standards.iso.org/iso/19115/-3/gco/1.0"
                             xmlns:mri="http://standards.iso.org/iso/19115/-3/mri/1.0"
                             xmlns:cit="http://standards.iso.org/iso/19115/-3/cit/2.0"
                             xmlns:mrs="http://standards.iso.org/iso/19115/-3/mrs/1.0">
              <mdb:metadataIdentifier><mcc:MD_Identifier><mcc:code><gco:CharacterString>id-1</gco:CharacterString></mcc:code></mcc:MD_Identifier></mdb:metadataIdentifier>
              <mdb:dateInfo><cit:CI_Date><cit:date><gco:Date>2026-01-01</gco:Date></cit:date></cit:CI_Date></mdb:dateInfo>
              <mdb:referenceSystemInfo><mrs:MD_ReferenceSystem><mrs:referenceSystemIdentifier><mcc:MD_Identifier><mcc:code><gco:CharacterString>EPSG:4326</gco:CharacterString></mcc:code></mcc:MD_Identifier></mrs:referenceSystemIdentifier></mrs:MD_ReferenceSystem></mdb:referenceSystemInfo>
              <mdb:identificationInfo><mri:MD_DataIdentification><mri:citation><cit:CI_Citation><cit:title><gco:CharacterString>Test</gco:CharacterString></cit:title></cit:CI_Citation></mri:citation><mri:abstract><gco:CharacterString>Abs</gco:CharacterString></mri:abstract></mri:MD_DataIdentification></mdb:identificationInfo>
            </mdb:MD_Metadata>
            """;

        Iso19115Exception ex = ShouldlyTestExtensions.ShouldThrowExact<Iso19115Exception>(() =>
            Iso19115MetadataValidator.Validate(
                System.Text.Encoding.UTF8.GetBytes(validMeta),
                new Iso19115ValidationOptions
                {
                    RootSchemaXml = "<xs:schema xmlns:xs=\"http://www.w3.org/2001/XMLSchema\"><xs:element name=\"a\" type=\"xs:NoSuchType\"/></xs:schema>",
                    RunInspireSchematron = false,
                }));

        ex.FailureKind.ShouldBe(Iso19115FailureKind.SchemaError);
        ex.InnerException.ShouldBeNull();
    }

    [Test]
    public void Iso19115MetadataValidator_SchematronFailure_ThrowsSchematronErrorWithoutInnerLeak()
    {
        const string validMeta = """
            <mdb:MD_Metadata xmlns:mdb="http://standards.iso.org/iso/19115/-3/mdb/2.0"
                             xmlns:mcc="http://standards.iso.org/iso/19115/-3/mcc/1.0"
                             xmlns:gco="http://standards.iso.org/iso/19115/-3/gco/1.0"
                             xmlns:mri="http://standards.iso.org/iso/19115/-3/mri/1.0"
                             xmlns:cit="http://standards.iso.org/iso/19115/-3/cit/2.0"
                             xmlns:mrs="http://standards.iso.org/iso/19115/-3/mrs/1.0">
              <mdb:metadataIdentifier><mcc:MD_Identifier><mcc:code><gco:CharacterString>id-1</gco:CharacterString></mcc:code></mcc:MD_Identifier></mdb:metadataIdentifier>
              <mdb:dateInfo><cit:CI_Date><cit:date><gco:Date>2026-01-01</gco:Date></cit:date></cit:CI_Date></mdb:dateInfo>
              <mdb:identificationInfo><mri:MD_DataIdentification><mri:citation><cit:CI_Citation><cit:title><gco:CharacterString>Test</gco:CharacterString></cit:title></cit:CI_Citation></mri:citation><mri:abstract><gco:CharacterString>Abs</gco:CharacterString></mri:abstract></mri:MD_DataIdentification></mdb:identificationInfo>
            </mdb:MD_Metadata>
            """;

        // XPath 2.0 runtime division-by-zero triggers SchematronException inside CustomSchematron.Validate.
        const string throwingSch = """
            <schema xmlns="http://purl.oclc.org/dsdl/schematron" queryBinding="xpath2">
              <pattern id="p1">
                <rule context="*">
                  <assert test="1 idiv 0 eq 1">fail</assert>
                </rule>
              </pattern>
            </schema>
            """;
        SchematronSchema customSch = SchematronSchema.Compile(throwingSch, new SchematronCompilationOptions().UseXPath2());

        Iso19115Exception ex = ShouldlyTestExtensions.ShouldThrowExact<Iso19115Exception>(() =>
            Iso19115MetadataValidator.Validate(
                System.Text.Encoding.UTF8.GetBytes(validMeta),
                new Iso19115ValidationOptions
                {
                    CustomSchematron = customSch,
                    RunInspireSchematron = false,
                }));

        ex.FailureKind.ShouldBe(Iso19115FailureKind.SchematronError);
        ex.InnerException.ShouldBeNull();
    }

    [Test]
    public void Iso19115MetadataReader_UnsupportedRootOrNamespace_DoesNotEchoUntrustedWireValues()
    {
        const string secretRoot = "SecretRootElement999";
        Iso19115Exception ex = ShouldlyTestExtensions.ShouldThrowExact<Iso19115Exception>(() =>
            Iso19115MetadataReader.Read($"<{secretRoot}/>"));

        ex.FailureKind.ShouldBe(Iso19115FailureKind.UnsupportedProfile);
        ex.Message.ShouldNotContain(secretRoot, Shouldly.Case.Sensitive);
    }
}

using System.IO.Compression;
using System.Text;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.TaxFiling.Tests;

[TestFixture]
public sealed class TaxFilingFailurePathTests
{
    private sealed class TrackingMemoryStream(byte[] buffer) : MemoryStream(buffer)
    {
        public bool WasDisposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            WasDisposed = true;
            base.Dispose(disposing);
        }
    }

    [Test]
    public void IrsMefValidator_MalformedZipWithLeaveOpenFalse_DisposesCallerStream()
    {
        using var stream = new TrackingMemoryStream("NOT_A_VALID_ZIP_PAYLOAD"u8.ToArray());
        TaxFilingValidationResult result = IrsMefValidator.ValidateSubmissionZip(stream, leaveOpen: false);

        result.IsValid.ShouldBeFalse();
        stream.WasDisposed.ShouldBeTrue();
        result.Diagnostics.ShouldNotBeEmpty();
        result.Diagnostics[0].Message.ShouldNotContain("NOT_A_VALID_ZIP_PAYLOAD");
    }

    [Test]
    public void IrsMefValidator_MalformedZipWithLeaveOpenTrue_LeavesCallerStreamOpen()
    {
        using var stream = new TrackingMemoryStream("NOT_A_VALID_ZIP_PAYLOAD"u8.ToArray());
        TaxFilingValidationResult result = IrsMefValidator.ValidateSubmissionZip(stream, leaveOpen: true);

        result.IsValid.ShouldBeFalse();
        stream.WasDisposed.ShouldBeFalse();
    }

    [Test]
    public void IrsMefValidator_PreCanceledWithLeaveOpenFalse_DisposesStreamAndThrowsOperationCanceled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        using var stream = new TrackingMemoryStream(BuildMinimalMefZipWithAttachment());
        ShouldlyTestExtensions.ShouldThrowExact<OperationCanceledException>(() =>
            IrsMefValidator.ValidateSubmissionZip(
                stream,
                new TaxFilingValidationOptions { CancellationToken = cts.Token },
                leaveOpen: false));
        stream.WasDisposed.ShouldBeTrue();
    }

    [Test]
    public void StreamingTaxScanner_RunSpan_HonorsPreCanceledToken()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        byte[] xml = """<CRS_OECD xmlns="urn:oecd:ties:crs:v3" version="3.0"/>"""u8.ToArray();
        ShouldlyTestExtensions.ShouldThrowExact<OperationCanceledException>(() =>
            CrsV3Validator.Validate(xml, new TaxFilingValidationOptions { CancellationToken = cts.Token }));

        // String overload must also throw OperationCanceledException before size/surrogate encoding
        string badSurrogateAndOversized = new string('x', 128) + '\uD800';
        ShouldlyTestExtensions.ShouldThrowExact<OperationCanceledException>(() =>
            CrsV3Validator.Validate(
                badSurrogateAndOversized,
                new TaxFilingValidationOptions { MaxDocumentBytes = 32, CancellationToken = cts.Token }));
    }

    [Test]
    public void Validators_InvalidVersionAndMalformedXml_ScrubWireValuesFromDiagnostics()
    {
        byte[] badCrsVersion = """<CRS_OECD xmlns="urn:oecd:ties:crs:v3" version="SECRET_WIRE_VER_999"/>"""u8.ToArray();
        TaxFilingValidationResult crsResult = CrsV3Validator.Validate(badCrsVersion);
        crsResult.IsValid.ShouldBeFalse();
        foreach (TaxFilingDiagnostic d in crsResult.Diagnostics)
            d.Message.ShouldNotContain("SECRET_WIRE_VER_999");

        byte[] badSaftVersion = """
            <AuditFile xmlns="urn:OECD:StandardAuditFile-Tax:2.00">
              <Header><AuditFileVersion>SECRET_SAFT_VER_777</AuditFileVersion></Header>
            </AuditFile>
            """u8.ToArray();
        TaxFilingValidationResult saftResult = Saft20Validator.Validate(badSaftVersion);
        saftResult.IsValid.ShouldBeFalse();
        foreach (TaxFilingDiagnostic d in saftResult.Diagnostics)
            d.Message.ShouldNotContain("SECRET_SAFT_VER_777");

        // Unpaired surrogate string must be scrubbed
        string badSurrogate = "<CRS_OECD>" + '\uD800' + "</CRS_OECD>";
        TaxFilingValidationResult surrResult = CrsV3Validator.Validate(badSurrogate);
        surrResult.IsValid.ShouldBeFalse();
        surrResult.Diagnostics.ShouldContain(d => d.Code == "XML-SYNTAX");
        surrResult.Diagnostics[0].Message.ShouldNotContain("D800");
    }

    private static byte[] BuildMinimalMefZipWithAttachment()
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            ZipArchiveEntry manifest = archive.CreateEntry("manifest/manifest.xml");
            using (Stream s = manifest.Open())
            {
                byte[] b = """
                    <IRSSubmissionManifest xmlns="http://www.irs.gov/efile">
                      <SubmissionId>12345620250010000001</SubmissionId>
                      <EFIN>123456</EFIN>
                      <TaxYr>2025</TaxYr>
                      <GovernmentCd>IRS</GovernmentCd>
                      <FederalSubmissionTypeCd>1040</FederalSubmissionTypeCd>
                      <TIN>123456789</TIN>
                    </IRSSubmissionManifest>
                    """u8.ToArray();
                s.Write(b, 0, b.Length);
            }

            ZipArchiveEntry attachment = archive.CreateEntry("attachment/schedule.pdf");
            using (Stream s = attachment.Open())
            {
                byte[] b = Encoding.UTF8.GetBytes("TAXPAYER_TIN_999001234_CONFIDENTIAL");
                s.Write(b, 0, b.Length);
            }
        }

        return ms.ToArray();
    }
}

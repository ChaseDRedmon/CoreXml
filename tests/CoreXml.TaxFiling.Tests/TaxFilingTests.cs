using System.IO.Compression;
using System.Text;
using CoreXml.Packaging.Zip;
using CoreXml.TaxFiling;
using Xunit;

namespace CoreXml.TaxFiling.Tests;

public sealed class TaxFilingTests
{
    private const string ValidCrsV3 = """
        <CRS_OECD xmlns="urn:oecd:ties:crs:v3" version="3.0">
          <MessageSpec>
            <TransmittingCountry>DE</TransmittingCountry>
            <ReceivingCountry>FR</ReceivingCountry>
            <MessageType>CRS</MessageType>
            <MessageRefId>DE-2026-0001</MessageRefId>
            <MessageTypeIndic>CRS701</MessageTypeIndic>
            <ReportingPeriod>2025-12-31</ReportingPeriod>
          </MessageSpec>
          <CrsBody>
            <ReportingGroup>
              <AccountReport>
                <DocSpec><DocTypeIndic>OECD1</DocTypeIndic><DocRefId>DOC-1</DocRefId></DocSpec>
                <AccountBalance currCode="EUR">1000.25</AccountBalance>
                <Payment><PaymentAmnt currCode="EUR">50.75</PaymentAmnt></Payment>
              </AccountReport>
            </ReportingGroup>
          </CrsBody>
        </CRS_OECD>
        """;

    [Fact]
    public void CrsV3_ValidStreamsCorrectly_EvenWithTinyChunks()
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(ValidCrsV3);
        using var chunked = new TinyChunkStream(utf8, 17);
        TaxFilingValidationResult res = CrsV3Validator.Validate(chunked);
        Assert.True(res.IsValid, string.Join("; ", res.Diagnostics));
        Assert.Equal("3.0", res.SchemaVersion);
        Assert.Equal(1, res.RecordCount);
        Assert.Equal(1051.00m, res.ControlTotal);
    }

    [Theory]
    [InlineData("<CRS_OECD xmlns=\"urn:oecd:ties:crs:v2\" version=\"2.0\"><MessageSpec/></CRS_OECD>")]
    [InlineData("<CRS_OECD xmlns=\"urn:oecd:ties:crs:v3\" version=\"2.0\"><MessageSpec/></CRS_OECD>")]
    [InlineData("<CRS_OECD xmlns=\"urn:oecd:ties:crs:v1\" version=\"1.0\"><MessageSpec/></CRS_OECD>")]
    public void CrsV3_ExplicitlyRejectsLegacyV2AndV1(string xml)
    {
        TaxFilingValidationResult res = CrsV3Validator.Validate(xml);
        Assert.False(res.IsValid);
        Assert.Contains(res.Diagnostics, d => string.Equals(d.Code, "CRS-LEGACY-VERSION", StringComparison.Ordinal));
    }

    [Fact]
    public void Fatca201_AndCbcV2_ValidateAndRejectLegacyOrDuplicate()
    {
        const string fatca = """
            <FATCA_OECD xmlns="urn:oecd:ties:fatca:v2" version="2.0.1">
              <MessageSpec>
                <TransmittingCountry>GB</TransmittingCountry>
                <ReceivingCountry>US</ReceivingCountry>
                <MessageType>FATCA</MessageType>
                <MessageRefId>GB-FATCA-1</MessageRefId>
                <ReportingPeriod>2025-12-31</ReportingPeriod>
              </MessageSpec>
              <FATCA>
                <ReportingGroup>
                  <AccountReport>
                    <DocSpec><DocTypeIndic>FATCA1</DocTypeIndic><DocRefId>F-1</DocRefId></DocSpec>
                    <AccountBalance currCode="USD">250.00</AccountBalance>
                  </AccountReport>
                </ReportingGroup>
              </FATCA>
            </FATCA_OECD>
            """;
        TaxFilingValidationResult fRes = Fatca201Validator.Validate(fatca);
        Assert.True(fRes.IsValid, string.Join("; ", fRes.Diagnostics));
        Assert.Equal(250.00m, fRes.ControlTotal);

        TaxFilingValidationResult dupFatca = Fatca201Validator.Validate(fatca.Replace("</FATCA>", "</FATCA><MessageSpec/>", StringComparison.Ordinal));
        Assert.False(dupFatca.IsValid);
        Assert.Contains(dupFatca.Diagnostics, d => string.Equals(d.Code, "FATCA-DUP-HEADER", StringComparison.Ordinal));

        const string cbc = """
            <CBC_OECD xmlns="urn:oecd:ties:cbc:v2" version="2.0">
              <MessageSpec>
                <TransmittingCountry>DE</TransmittingCountry>
                <ReceivingCountry>NL</ReceivingCountry>
                <MessageType>CBC</MessageType>
                <MessageRefId>DE-CBC-1</MessageRefId>
                <MessageTypeIndic>CBC401</MessageTypeIndic>
                <ReportingPeriod>2025-12-31</ReportingPeriod>
              </MessageSpec>
              <CbcBody>
                <CbcReports>
                  <DocSpec><DocTypeIndic>OECD1</DocTypeIndic><DocRefId>C-1</DocRefId></DocSpec>
                  <Summary><Revenues><Total>1000.00</Total></Revenues><ProfitOrLoss>200.00</ProfitOrLoss><TaxPaid>50.00</TaxPaid></Summary>
                </CbcReports>
              </CbcBody>
            </CBC_OECD>
            """;
        Assert.True(CbcV2Validator.Validate(cbc).IsValid);

        TaxFilingValidationResult cbcV1 = CbcV2Validator.Validate("<CBC_OECD xmlns=\"urn:oecd:ties:cbc:v1\" version=\"1.0\"/>");
        Assert.False(cbcV1.IsValid);
        Assert.Contains(cbcV1.Diagnostics, d => string.Equals(d.Code, "CBC-LEGACY-VERSION", StringComparison.Ordinal));
    }

    [Fact]
    public void Saft20_ReconcilesExactDecimalTotalsAndSkipsExtensions()
    {
        const string saft = """
            <AuditFile xmlns="urn:OECD:StandardAuditFile-Tax:2.00">
              <Header>
                <AuditFileVersion>2.00</AuditFileVersion>
                <AuditFileCountry>NO</AuditFileCountry>
                <DefaultCurrencyCode>NOK</DefaultCurrencyCode>
              </Header>
              <CustomExtension><Unknown>ignored</Unknown></CustomExtension>
              <GeneralLedgerEntries>
                <NumberOfEntries>2</NumberOfEntries>
                <TotalDebit>150.75</TotalDebit>
                <TotalCredit>150.75</TotalCredit>
                <Journal>
                  <Transaction>
                    <Line><DebitAmount><Amount>100.25</Amount></DebitAmount></Line>
                    <Line><CreditAmount><Amount>100.25</Amount></CreditAmount></Line>
                  </Transaction>
                  <Transaction>
                    <Line><DebitAmount><Amount>50.50</Amount></DebitAmount></Line>
                    <Line><CreditAmount><Amount>50.50</Amount></CreditAmount></Line>
                  </Transaction>
                </Journal>
              </GeneralLedgerEntries>
            </AuditFile>
            """;
        TaxFilingValidationResult ok = Saft20Validator.Validate(saft);
        Assert.True(ok.IsValid, string.Join("; ", ok.Diagnostics));
        Assert.Equal(2, ok.RecordCount);
        Assert.Equal(150.75m, ok.DebitTotal);
        Assert.Equal(150.75m, ok.CreditTotal);

        string unbalanced = saft.Replace("<Amount>50.50</Amount></CreditAmount>", "<Amount>49.50</Amount></CreditAmount>", StringComparison.Ordinal);
        TaxFilingValidationResult bad = Saft20Validator.Validate(unbalanced);
        Assert.False(bad.IsValid);
        Assert.Contains(bad.Diagnostics, d => string.Equals(d.Code, "SAFT-UNBALANCED", StringComparison.Ordinal));
    }

    [Fact]
    public void IrsMef_ValidManifestAndZip_AndRejectsBombAndZipSlip()
    {
        const string manifest = """
            <IRSSubmissionManifest xmlns="http://www.irs.gov/efile">
              <SubmissionId>12345620260010000001</SubmissionId>
              <EFIN>123456</EFIN>
              <TaxYr>2025</TaxYr>
              <GovernmentCd>IRS</GovernmentCd>
              <FederalSubmissionTypeCd>1120</FederalSubmissionTypeCd>
            </IRSSubmissionManifest>
            """;
        TaxFilingValidationResult mRes = IrsMefValidator.ValidateManifest(manifest);
        Assert.True(mRes.IsValid, string.Join("; ", mRes.Diagnostics));
        Assert.Equal("12345620260010000001", mRes.SubmissionId);

        using var goodZip = new MemoryStream();
        using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(goodZip, leaveOpen: true))
        {
            writer.AddEntry("manifest/manifest.xml", Encoding.UTF8.GetBytes(manifest));
            writer.AddEntry("xml/return.xml", "<Return xmlns=\"http://www.irs.gov/efile\"/>"u8);
        }

        goodZip.Position = 0;
        TaxFilingValidationResult zipOk = IrsMefValidator.ValidateSubmissionZip(goodZip);
        Assert.True(zipOk.IsValid, string.Join("; ", zipOk.Diagnostics));
        Assert.Equal(2, zipOk.ZipEntryCount);

        // Zip-slip traversal entry.
        using var slipZip = new MemoryStream();
        using (var rawZip = new ZipArchive(slipZip, ZipArchiveMode.Create, leaveOpen: true))
        {
            ZipArchiveEntry evil = rawZip.CreateEntry("../evil.xml");
            using Stream s = evil.Open();
            s.Write("<Evil/>"u8);
        }

        slipZip.Position = 0;
        TaxFilingValidationResult slipRes = IrsMefValidator.ValidateSubmissionZip(slipZip);
        Assert.False(slipRes.IsValid);

        // Compression bomb ratio rejection.
        using var bombZip = new MemoryStream();
        using (var rawBomb = new ZipArchive(bombZip, ZipArchiveMode.Create, leaveOpen: true))
        {
            ZipArchiveEntry big = rawBomb.CreateEntry("xml/bomb.xml", CompressionLevel.SmallestSize);
            using Stream s = big.Open();
            byte[] zeros = new byte[256 * 1024];
            s.Write(zeros);
        }

        bombZip.Position = 0;
        TaxFilingValidationResult bombRes = IrsMefValidator.ValidateSubmissionZip(
            bombZip,
            new TaxFilingValidationOptions { MaxZipCompressionRatio = 5.0 });
        Assert.False(bombRes.IsValid);
        Assert.Contains(bombRes.Diagnostics, d => d.Code.StartsWith("MEF-ZIP-", StringComparison.Ordinal));
    }

    [Fact]
    public void TaxValidators_RefuseDtdAndXxe()
    {
        const string xxe = "<!DOCTYPE CRS_OECD [<!ENTITY e SYSTEM \"file:///etc/passwd\">]><CRS_OECD>&e;</CRS_OECD>";
        Assert.Contains(CrsV3Validator.Validate(xxe).Diagnostics, d => string.Equals(d.Code, "TAX-DTD-PROHIBITED", StringComparison.Ordinal));
        Assert.Contains(Fatca201Validator.Validate(xxe).Diagnostics, d => string.Equals(d.Code, "TAX-DTD-PROHIBITED", StringComparison.Ordinal));
        Assert.Contains(CbcV2Validator.Validate(xxe).Diagnostics, d => string.Equals(d.Code, "TAX-DTD-PROHIBITED", StringComparison.Ordinal));
        Assert.Contains(Saft20Validator.Validate(xxe).Diagnostics, d => string.Equals(d.Code, "TAX-DTD-PROHIBITED", StringComparison.Ordinal));
        Assert.Contains(IrsMefValidator.ValidateManifest(xxe).Diagnostics, d => string.Equals(d.Code, "TAX-DTD-PROHIBITED", StringComparison.Ordinal));
    }

    [Fact]
    public void StreamingTaxScanner_HandlesSplitTokenInHalfToFullBufferWindow()
    {
        // With BufferSize=4096 and chunk size=3000 (in [2048, 4095]), a ~3200-byte attribute token forces consumed==0 before EOF.
        string longRef = new('A', 3200);
        string xml = ValidCrsV3.Replace("DE-2026-0001", longRef, StringComparison.Ordinal);
        byte[] utf8 = Encoding.UTF8.GetBytes(xml);
        using var chunked = new TinyChunkStream(utf8, 3000);
        TaxFilingValidationResult res = CrsV3Validator.Validate(chunked, new TaxFilingValidationOptions { BufferSize = 4096 });
        Assert.True(res.IsValid, string.Join("; ", res.Diagnostics));
        Assert.Equal(1, res.RecordCount);
    }

    [Fact]
    public void TaxValidators_RejectScale29_EmptyElements_AndMissingReconciliationHeaders()
    {
        string crsScale29 = ValidCrsV3.Replace("1000.25", "0.00000000000000000000000000009", StringComparison.Ordinal);
        TaxFilingValidationResult s29Res = CrsV3Validator.Validate(crsScale29);
        Assert.False(s29Res.IsValid);
        Assert.Contains(s29Res.Diagnostics, d => string.Equals(d.Code, "CRS-DECIMAL", StringComparison.Ordinal));

        string crsEmptyBalance = ValidCrsV3.Replace("<AccountBalance currCode=\"EUR\">1000.25</AccountBalance>", "<AccountBalance currCode=\"EUR\"/>", StringComparison.Ordinal);
        Assert.False(CrsV3Validator.Validate(crsEmptyBalance).IsValid);

        string crsNoIndic = ValidCrsV3.Replace("<MessageTypeIndic>CRS701</MessageTypeIndic>", string.Empty, StringComparison.Ordinal);
        TaxFilingValidationResult noIndicRes = CrsV3Validator.Validate(crsNoIndic);
        Assert.False(noIndicRes.IsValid);
        Assert.Contains(noIndicRes.Diagnostics, d => string.Equals(d.Code, "CRS-MSG-INDIC", StringComparison.Ordinal));

        const string saftMissingGl = "<AuditFile xmlns=\"urn:OECD:StandardAuditFile-Tax:2.00\"><Header><AuditFileVersion>2.00</AuditFileVersion><AuditFileCountry>NO</AuditFileCountry><DefaultCurrencyCode>NOK</DefaultCurrencyCode></Header></AuditFile>";
        TaxFilingValidationResult missGlRes = Saft20Validator.Validate(saftMissingGl);
        Assert.False(missGlRes.IsValid);
        Assert.Contains(missGlRes.Diagnostics, d => string.Equals(d.Code, "SAFT-GL-MISSING", StringComparison.Ordinal));

        const string saftDupGl = "<AuditFile xmlns=\"urn:OECD:StandardAuditFile-Tax:2.00\"><Header><AuditFileVersion>2.00</AuditFileVersion></Header><GeneralLedgerEntries><NumberOfEntries>0</NumberOfEntries><TotalDebit>0.00</TotalDebit><TotalCredit>0.00</TotalCredit></GeneralLedgerEntries><GeneralLedgerEntries/></AuditFile>";
        TaxFilingValidationResult dupGlRes = Saft20Validator.Validate(saftDupGl);
        Assert.False(dupGlRes.IsValid);
        Assert.Contains(dupGlRes.Diagnostics, d => string.Equals(d.Code, "SAFT-DUP-HEADER", StringComparison.Ordinal));

        const string emptyManifest = "<IRSSubmissionManifest xmlns=\"http://www.irs.gov/efile\"><SubmissionId/><EFIN/><TaxYr/></IRSSubmissionManifest>";
        TaxFilingValidationResult emRes = IrsMefValidator.ValidateManifest(emptyManifest);
        Assert.False(emRes.IsValid);
        Assert.Contains(emRes.Diagnostics, d => string.Equals(d.Code, "MEF-SUB-ID", StringComparison.Ordinal));
        Assert.Contains(emRes.Diagnostics, d => string.Equals(d.Code, "MEF-EFIN", StringComparison.Ordinal));
        Assert.Contains(emRes.Diagnostics, d => string.Equals(d.Code, "MEF-TAX-YR", StringComparison.Ordinal));
    }

    [Fact]
    public void TaxValidators_ReportingPeriod_EnforcesStrictIsoDate()
    {
        string leapXml = ValidCrsV3.Replace("2025-12-31", " 2024-02-29 ", StringComparison.Ordinal);
        TaxFilingValidationResult leapRes = CrsV3Validator.Validate(leapXml);
        Assert.True(leapRes.IsValid, string.Join("; ", leapRes.Diagnostics));

        foreach (string badDate in new[] { "2025-02-29", "2025-12-31Z", "2025/12/31", "2025-12-31+02:00" })
        {
            string badXml = ValidCrsV3.Replace("2025-12-31", badDate, StringComparison.Ordinal);
            TaxFilingValidationResult badRes = CrsV3Validator.Validate(badXml);
            Assert.False(badRes.IsValid, $"Expected reject for ReportingPeriod '{badDate}'");
        }
    }

    [Fact]
    public void TaxFilingValidationOptions_MaxDepth_IsClampedToPreventOverflow()
    {
        var opts = new TaxFilingValidationOptions();
        opts.MaxDepth = 1;
        opts.MaxDepth = 1024;
        Assert.Throws<ArgumentOutOfRangeException>(() => opts.MaxDepth = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => opts.MaxDepth = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => opts.MaxDepth = 1025);
        Assert.Throws<ArgumentOutOfRangeException>(() => opts.MaxDepth = int.MaxValue);

        TaxFilingValidationResult res = CrsV3Validator.Validate(ValidCrsV3, opts);
        Assert.True(res.IsValid, string.Join("; ", res.Diagnostics));
    }

    private sealed class TinyChunkStream(byte[] data, int maxChunk) : Stream
    {
        private int _pos;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int take = Math.Min(Math.Min(count, maxChunk), data.Length - _pos);
            if (take <= 0) return 0;
            Buffer.BlockCopy(data, _pos, buffer, offset, take);
            _pos += take;
            return take;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

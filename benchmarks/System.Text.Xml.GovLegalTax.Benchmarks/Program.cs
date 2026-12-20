using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Xml.EInvoicing;
using System.Text.Xml.TaxFiling;
using System.Xml;
using System.Xml.Schema;

namespace SystemTextXml.GovLegalTax.Benchmarks;

internal static class Program
{
    private const string UblInvoiceMiniXsd = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                   targetNamespace="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"
                   xmlns:cac="urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"
                   xmlns:cbc="urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2"
                   elementFormDefault="qualified">
          <xs:element name="Invoice">
            <xs:complexType><xs:sequence><xs:any minOccurs="0" maxOccurs="unbounded" processContents="skip"/></xs:sequence></xs:complexType>
          </xs:element>
        </xs:schema>
        """;

    private const string SaftMiniXsd = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                   targetNamespace="urn:OECD:StandardAuditFile-Tax:2.00"
                   elementFormDefault="qualified">
          <xs:element name="AuditFile">
            <xs:complexType><xs:sequence><xs:any minOccurs="0" maxOccurs="unbounded" processContents="skip"/></xs:sequence></xs:complexType>
          </xs:element>
        </xs:schema>
        """;

    private static readonly byte[] s_peppolUtf8 = Encoding.UTF8.GetBytes(BuildUblSample(EInvoicingConstants.PeppolBis3CustomizationId, includeDeFields: false));
    private static readonly byte[] s_xrechnungUtf8 = Encoding.UTF8.GetBytes(BuildUblSample(EInvoicingConstants.XRechnung302CustomizationId, includeDeFields: true));
    private static readonly byte[] s_facturXUtf8 = Encoding.UTF8.GetBytes(BuildCiiSample());
    private static readonly XmlSchemaSet s_bclInvoiceSchemas = BuildBclSchemaSet(UblInvoiceMiniXsd);
    private static readonly XmlSchemaSet s_bclSaftSchemas = BuildBclSchemaSet(SaftMiniXsd);
    private static readonly XmlReaderSettings s_bclInvoiceReaderSettings = new() { DtdProcessing = DtdProcessing.Prohibit, ValidationType = ValidationType.Schema, Schemas = s_bclInvoiceSchemas, IgnoreComments = true, IgnoreWhitespace = true };
    private static readonly XmlReaderSettings s_bclSaftReaderSettings = new() { DtdProcessing = DtdProcessing.Prohibit, ValidationType = ValidationType.Schema, Schemas = s_bclSaftSchemas, IgnoreComments = true, IgnoreWhitespace = true };

    private static int Main(string[] args)
    {
        bool verifyOnly = args.Length == 1 && string.Equals(args[0], "--verify", StringComparison.Ordinal);
        bool runFull = args.Length == 0 || string.Equals(args[0], "--run", StringComparison.Ordinal);
        if (!verifyOnly && !runFull)
        {
            Console.Error.WriteLine("Usage: System.Text.Xml.GovLegalTax.Benchmarks [--verify|--run]");
            return 2;
        }

        // Pre-timing equivalence checks vs native System.Xml.Schema.XmlSchemaSet + System.Xml.XmlReader.
        EInvoicingValidationResult pepRes = PeppolBis3Profile.Validate(s_peppolUtf8);
        EInvoicingValidationResult xrRes = XRechnungProfile.Validate(s_xrechnungUtf8, require302: true);
        EInvoicingValidationResult fxRes = FacturXXmlProfile.Validate(s_facturXUtf8);
        int bclInvOk = ValidateWithBcl(s_peppolUtf8, s_bclInvoiceReaderSettings);
        if (!pepRes.IsValid || !xrRes.IsValid || !fxRes.IsValid || bclInvOk != 1)
            throw new InvalidOperationException($"Invoice verify failed: pep={pepRes.IsValid}, xr={xrRes.IsValid}, fx={fxRes.IsValid}, bcl={bclInvOk}");

        using (var saftCheck = new SyntheticSaftStream(targetBytes: 256 * 1024))
        {
            TaxFilingValidationResult stxSaft = Saft20Validator.Validate(saftCheck);
            if (!stxSaft.IsValid || stxSaft.RecordCount != saftCheck.TransactionCount)
                throw new InvalidOperationException($"SAF-T verify failed: valid={stxSaft.IsValid}, records={stxSaft.RecordCount}/{saftCheck.TransactionCount}");
        }

        using (var saftBclCheck = new SyntheticSaftStream(targetBytes: 256 * 1024))
        {
            long bclCount = ScanStreamWithBcl(saftBclCheck, s_bclSaftReaderSettings, "Transaction");
            if (bclCount != saftBclCheck.TransactionCount)
                throw new InvalidOperationException($"SAF-T BCL verify failed: {bclCount} vs {saftBclCheck.TransactionCount}");
        }

        using (var crsCheck = new SyntheticCrsStream(targetBytes: 256 * 1024))
        {
            TaxFilingValidationResult stxCrs = CrsV3Validator.Validate(crsCheck);
            if (!stxCrs.IsValid || stxCrs.RecordCount != crsCheck.RecordCount)
                throw new InvalidOperationException($"CRS verify failed: valid={stxCrs.IsValid}, records={stxCrs.RecordCount}/{crsCheck.RecordCount}");
        }

        using (var fatcaCheck = new SyntheticFatcaStream(targetBytes: 256 * 1024))
        {
            TaxFilingValidationResult stxFatca = Fatca201Validator.Validate(fatcaCheck);
            if (!stxFatca.IsValid || stxFatca.RecordCount != fatcaCheck.RecordCount)
                throw new InvalidOperationException($"FATCA verify failed: valid={stxFatca.IsValid}, records={stxFatca.RecordCount}/{fatcaCheck.RecordCount}");
        }

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"VERIFY invoices_ok=true pep_lines={pepRes.LineCount} xr_lines={xrRes.LineCount} fx_lines={fxRes.LineCount} saft_crs_fatca_equiv=true"));
        if (verifyOnly)
            return 0;

        Console.WriteLine($"RUNTIME {Environment.Version} OS={Environment.OSVersion}");
        Console.WriteLine("# Note: BCL baselines use XmlSchemaSet with xs:any processContents=\"skip\" + XmlReader tag scanning only; STX performs full exact decimal & Schematron xpath2 validation.");
        Console.WriteLine("suite,workload,scale,rate,rate_unit,p50_ms,p95_ms,alloc_B_per_unit,gen0,gen1,gen2,peak_rss_mb,peak_live_mb");

        // 1. E-invoicing batch benchmarks (100, 1000, 10000 invoices).
        int[] invoiceCounts = [100, 1_000, 10_000];
        foreach (int count in invoiceCounts)
        {
            RunBatch("einvoice", "en16931_peppol_stx", count, () => PeppolBis3Profile.Validate(s_peppolUtf8), "invoices/s");
            RunBatch("einvoice", "xrechnung_302_stx", count, () => XRechnungProfile.Validate(s_xrechnungUtf8, require302: true), "invoices/s");
            RunBatch("einvoice", "facturx_cii_stx", count, () => FacturXXmlProfile.Validate(s_facturXUtf8), "invoices/s");
            RunBatch("einvoice", "ubl_bcl_xsd_reader", count, () => ValidateWithBcl(s_peppolUtf8, s_bclInvoiceReaderSettings), "invoices/s");
        }

        // 2. Streaming O(depth) tax-filing dumps (10 MiB, 100 MiB, 500 MiB — zero 500 MiB buffer allocated!).
        (string Label, long Bytes)[] dumpSizes =
        [
            ("10MiB", 10L * 1024 * 1024),
            ("100MiB", 100L * 1024 * 1024),
            ("500MiB", 500L * 1024 * 1024),
        ];

        foreach ((string label, long bytes) in dumpSizes)
        {
            RunStreaming("tax", "saft20_stx", label, bytes, () =>
            {
                using var s = new SyntheticSaftStream(bytes);
                return Saft20Validator.Validate(s).BytesProcessed;
            });
            RunStreaming("tax", "crs30_stx", label, bytes, () =>
            {
                using var s = new SyntheticCrsStream(bytes);
                return CrsV3Validator.Validate(s).BytesProcessed;
            });
            RunStreaming("tax", "fatca201_stx", label, bytes, () =>
            {
                using var s = new SyntheticFatcaStream(bytes);
                return Fatca201Validator.Validate(s).BytesProcessed;
            });
            // Compare BCL XmlReader + XmlSchemaSet on 10 MiB & 100 MiB (and 500 MiB for full parity).
            RunStreaming("tax", "saft20_bcl_xsd_reader", label, bytes, () =>
            {
                using var s = new SyntheticSaftStream(bytes);
                return ScanStreamWithBcl(s, s_bclSaftReaderSettings, "Transaction");
            });
        }

        return 0;
    }

    private static void RunBatch<T>(string suite, string workload, int count, Func<T> action, string unit)
    {
        // Tier-1 / PGO warmup.
        for (int w = 0; w < 20; w++)
            _ = action();

        const int trials = 3;
        var rates = new double[trials];
        var p50 = new double[trials];
        var p95 = new double[trials];
        var allocPerItem = new double[trials];
        var g0 = new int[trials];
        var g1 = new int[trials];
        var g2 = new int[trials];
        double livePeakMb = 0;

        double[] latencies = new double[count];
        for (int t = 0; t < trials; t++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            int c0 = GC.CollectionCount(0);
            int c1 = GC.CollectionCount(1);
            int c2 = GC.CollectionCount(2);
            long alloc0 = GC.GetTotalAllocatedBytes(precise: true);
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < count; i++)
            {
                long s0 = Stopwatch.GetTimestamp();
                _ = action();
                latencies[i] = Stopwatch.GetElapsedTime(s0).TotalMilliseconds;
            }

            double sec = Stopwatch.GetElapsedTime(start).TotalSeconds;
            long allocDelta = GC.GetTotalAllocatedBytes(precise: true) - alloc0;
            livePeakMb = Math.Max(livePeakMb, GC.GetTotalMemory(forceFullCollection: false) / (1024.0 * 1024.0));
            Array.Sort(latencies);

            rates[t] = count / sec;
            p50[t] = Percentile(latencies, 0.50);
            p95[t] = Percentile(latencies, 0.95);
            allocPerItem[t] = (double)allocDelta / count;
            g0[t] = GC.CollectionCount(0) - c0;
            g1[t] = GC.CollectionCount(1) - c1;
            g2[t] = GC.CollectionCount(2) - c2;
        }

        double rssMb = Process.GetCurrentProcess().PeakWorkingSet64 / (1024.0 * 1024.0);
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"{suite},{workload},{count},{Median(rates):F1},{unit},{Median(p50):F4},{Median(p95):F4},{Median(allocPerItem):F0},{MedianInt(g0)},{MedianInt(g1)},{MedianInt(g2)},{rssMb:F1},{livePeakMb:F1}"));
    }

    private static void RunStreaming(string suite, string workload, string scaleLabel, long bytes, Func<long> action)
    {
        // Warmup once for dumps <= 10 MiB to keep total runtime fast on 100 MiB / 500 MiB.
        if (bytes <= 10L * 1024 * 1024)
            _ = action();

        const int trials = 3;
        var mibPerSec = new double[trials];
        var elapsedMs = new double[trials];
        var allocPerMiB = new double[trials];
        var g0 = new int[trials];
        var g1 = new int[trials];
        var g2 = new int[trials];
        double livePeakMb = 0;
        double mib = bytes / (1024.0 * 1024.0);

        for (int t = 0; t < trials; t++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            int c0 = GC.CollectionCount(0);
            int c1 = GC.CollectionCount(1);
            int c2 = GC.CollectionCount(2);
            long alloc0 = GC.GetTotalAllocatedBytes(precise: true);
            long start = Stopwatch.GetTimestamp();
            _ = action();
            TimeSpan dt = Stopwatch.GetElapsedTime(start);
            long allocDelta = GC.GetTotalAllocatedBytes(precise: true) - alloc0;
            livePeakMb = Math.Max(livePeakMb, GC.GetTotalMemory(forceFullCollection: false) / (1024.0 * 1024.0));

            elapsedMs[t] = dt.TotalMilliseconds;
            mibPerSec[t] = mib / dt.TotalSeconds;
            allocPerMiB[t] = allocDelta / mib;
            g0[t] = GC.CollectionCount(0) - c0;
            g1[t] = GC.CollectionCount(1) - c1;
            g2[t] = GC.CollectionCount(2) - c2;
        }

        double rssMb = Process.GetCurrentProcess().PeakWorkingSet64 / (1024.0 * 1024.0);
        double medMs = Median(elapsedMs);
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"{suite},{workload},{scaleLabel},{Median(mibPerSec):F1},MiB/s,{medMs:F2},{medMs:F2},{Median(allocPerMiB):F0},{MedianInt(g0)},{MedianInt(g1)},{MedianInt(g2)},{rssMb:F1},{livePeakMb:F1}"));
    }

    private static int ValidateWithBcl(byte[] utf8, XmlReaderSettings settings)
    {
        using var ms = new MemoryStream(utf8, writable: false);
        using var reader = XmlReader.Create(ms, settings);
        while (reader.Read()) { }
        return 1;
    }

    private static long ScanStreamWithBcl(Stream stream, XmlReaderSettings settings, string recordLocalName)
    {
        long count = 0;
        using var reader = XmlReader.Create(stream, settings);
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && string.Equals(reader.LocalName, recordLocalName, StringComparison.Ordinal))
                count++;
        }

        return count;
    }

    private static XmlSchemaSet BuildBclSchemaSet(string xsd)
    {
        var set = new XmlSchemaSet();
        using var sr = new StringReader(xsd);
        using var xr = XmlReader.Create(sr, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        set.Add(null, xr);
        set.Compile();
        return set;
    }

    private static double Percentile(double[] sorted, double p)
    {
        int idx = (int)Math.Clamp(Math.Ceiling(p * sorted.Length) - 1, 0, sorted.Length - 1);
        return sorted[idx];
    }

    private static double Median(double[] values)
    {
        Array.Sort(values);
        return values[values.Length / 2];
    }

    private static int MedianInt(int[] values)
    {
        Array.Sort(values);
        return values[values.Length / 2];
    }

    private static string BuildUblSample(string customizationId, bool includeDeFields)
    {
        string de = includeDeFields
            ? "<cac:Contact><cbc:Name>Max</cbc:Name><cbc:Telephone>+49-30-1</cbc:Telephone><cbc:ElectronicMail>a@b.invalid</cbc:ElectronicMail></cac:Contact>"
            : string.Empty;
        return $"""
            <Invoice xmlns="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"
                     xmlns:cac="urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"
                     xmlns:cbc="urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2">
              <cbc:CustomizationID>{customizationId}</cbc:CustomizationID>
              <cbc:ProfileID>{EInvoicingConstants.PeppolBis3ProfileId}</cbc:ProfileID>
              <cbc:ID>INV-1</cbc:ID>
              <cbc:IssueDate>2026-03-15</cbc:IssueDate>
              <cbc:InvoiceTypeCode>380</cbc:InvoiceTypeCode>
              <cbc:DocumentCurrencyCode>EUR</cbc:DocumentCurrencyCode>
              <cbc:BuyerReference>04011000-12345-03</cbc:BuyerReference>
              <cac:AccountingSupplierParty><cac:Party><cbc:EndpointID schemeID="9930">DE1</cbc:EndpointID><cac:PartyLegalEntity><cbc:RegistrationName>Seller</cbc:RegistrationName></cac:PartyLegalEntity>{de}</cac:Party></cac:AccountingSupplierParty>
              <cac:AccountingCustomerParty><cac:Party><cbc:EndpointID schemeID="9930">DE2</cbc:EndpointID><cac:PartyLegalEntity><cbc:RegistrationName>Buyer</cbc:RegistrationName></cac:PartyLegalEntity></cac:Party></cac:AccountingCustomerParty>
              <cac:PaymentMeans><cbc:PaymentMeansCode>30</cbc:PaymentMeansCode></cac:PaymentMeans>
              <cac:TaxTotal>
                <cbc:TaxAmount currencyID="EUR">28.50</cbc:TaxAmount>
                <cac:TaxSubtotal>
                  <cbc:TaxableAmount currencyID="EUR">150.00</cbc:TaxableAmount>
                  <cbc:TaxAmount currencyID="EUR">28.50</cbc:TaxAmount>
                  <cac:TaxCategory><cbc:ID>S</cbc:ID><cbc:Percent>19</cbc:Percent><cac:TaxScheme><cbc:ID>VAT</cbc:ID></cac:TaxScheme></cac:TaxCategory>
                </cac:TaxSubtotal>
              </cac:TaxTotal>
              <cac:LegalMonetaryTotal>
                <cbc:LineExtensionAmount currencyID="EUR">150.00</cbc:LineExtensionAmount>
                <cbc:TaxExclusiveAmount currencyID="EUR">150.00</cbc:TaxExclusiveAmount>
                <cbc:TaxInclusiveAmount currencyID="EUR">178.50</cbc:TaxInclusiveAmount>
                <cbc:PayableAmount currencyID="EUR">178.50</cbc:PayableAmount>
              </cac:LegalMonetaryTotal>
              <cac:InvoiceLine><cbc:ID>1</cbc:ID><cbc:InvoicedQuantity unitCode="EA">1</cbc:InvoicedQuantity><cbc:LineExtensionAmount currencyID="EUR">100.00</cbc:LineExtensionAmount><cac:Item><cbc:Name>A</cbc:Name><cac:ClassifiedTaxCategory><cbc:ID>S</cbc:ID><cbc:Percent>19</cbc:Percent><cac:TaxScheme><cbc:ID>VAT</cbc:ID></cac:TaxScheme></cac:ClassifiedTaxCategory></cac:Item></cac:InvoiceLine>
              <cac:InvoiceLine><cbc:ID>2</cbc:ID><cbc:InvoicedQuantity unitCode="EA">1</cbc:InvoicedQuantity><cbc:LineExtensionAmount currencyID="EUR">50.00</cbc:LineExtensionAmount><cac:Item><cbc:Name>B</cbc:Name><cac:ClassifiedTaxCategory><cbc:ID>S</cbc:ID><cbc:Percent>19</cbc:Percent><cac:TaxScheme><cbc:ID>VAT</cbc:ID></cac:TaxScheme></cac:ClassifiedTaxCategory></cac:Item></cac:InvoiceLine>
            </Invoice>
            """;
    }

    private static string BuildCiiSample() => """
        <rsm:CrossIndustryInvoice xmlns:rsm="urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100" xmlns:ram="urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:100">
          <rsm:ExchangedDocumentContext><ram:GuidelineSpecifiedDocumentContextParameter><ram:ID>urn:cen.eu:en16931:2017</ram:ID></ram:GuidelineSpecifiedDocumentContextParameter></rsm:ExchangedDocumentContext>
          <rsm:ExchangedDocument><ram:ID>FX-1</ram:ID><ram:TypeCode>380</ram:TypeCode></rsm:ExchangedDocument>
          <rsm:SupplyChainTradeTransaction>
            <ram:IncludedSupplyChainTradeLineItem><ram:SpecifiedLineTradeSettlement><ram:SpecifiedTradeSettlementLineMonetarySummation><ram:LineTotalAmount>150.00</ram:LineTotalAmount></ram:SpecifiedTradeSettlementLineMonetarySummation></ram:SpecifiedLineTradeSettlement></ram:IncludedSupplyChainTradeLineItem>
            <ram:ApplicableHeaderTradeSettlement>
              <ram:InvoiceCurrencyCode>EUR</ram:InvoiceCurrencyCode>
              <ram:ApplicableTradeTax><ram:CalculatedAmount>28.50</ram:CalculatedAmount><ram:BasisAmount>150.00</ram:BasisAmount><ram:RateApplicablePercent>19</ram:RateApplicablePercent></ram:ApplicableTradeTax>
              <ram:SpecifiedTradeSettlementHeaderMonetarySummation>
                <ram:LineTotalAmount>150.00</ram:LineTotalAmount><ram:TaxBasisTotalAmount>150.00</ram:TaxBasisTotalAmount><ram:TaxTotalAmount>28.50</ram:TaxTotalAmount><ram:GrandTotalAmount>178.50</ram:GrandTotalAmount><ram:DuePayableAmount>178.50</ram:DuePayableAmount>
              </ram:SpecifiedTradeSettlementHeaderMonetarySummation>
            </ram:ApplicableHeaderTradeSettlement>
          </rsm:SupplyChainTradeTransaction>
        </rsm:CrossIndustryInvoice>
        """;

    private sealed class SyntheticRepeatingStream : Stream
    {
        private readonly byte[] _header;
        private readonly byte[] _record;
        private readonly byte[] _footer;
        private readonly long _repeats;
        private int _phase;
        private int _pos;
        private long _done;

        public SyntheticRepeatingStream(byte[] header, byte[] record, byte[] footer, long repeats)
        {
            _header = header;
            _record = record;
            _footer = footer;
            _repeats = repeats;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _header.Length + (_repeats * _record.Length) + _footer.Length;
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int written = 0;
            while (written < count && _phase < 3)
            {
                byte[] src = _phase switch { 0 => _header, 1 => _record, _ => _footer };
                int take = Math.Min(count - written, src.Length - _pos);
                Buffer.BlockCopy(src, _pos, buffer, offset + written, take);
                written += take;
                _pos += take;
                if (_pos == src.Length)
                {
                    _pos = 0;
                    if (_phase == 1)
                    {
                        _done++;
                        if (_done >= _repeats)
                            _phase = 2;
                    }
                    else
                    {
                        _phase++;
                    }
                }
            }

            return written;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class SyntheticSaftStream : Stream
    {
        private static readonly byte[] s_record = Encoding.UTF8.GetBytes(
            "<Transaction><Line><DebitAmount><Amount>10.00</Amount></DebitAmount></Line><Line><CreditAmount><Amount>10.00</Amount></CreditAmount></Line></Transaction>\n");
        private static readonly byte[] s_footer = Encoding.UTF8.GetBytes("</Journal></GeneralLedgerEntries></AuditFile>");
        private readonly SyntheticRepeatingStream _inner;
        public long TransactionCount { get; }

        public SyntheticSaftStream(long targetBytes)
        {
            TransactionCount = Math.Max(1, targetBytes / s_record.Length);
            decimal total = TransactionCount * 10.00m;
            byte[] header = Encoding.UTF8.GetBytes(string.Create(
                CultureInfo.InvariantCulture,
                $"<AuditFile xmlns=\"urn:OECD:StandardAuditFile-Tax:2.00\"><Header><AuditFileVersion>2.00</AuditFileVersion><AuditFileCountry>NO</AuditFileCountry><DefaultCurrencyCode>NOK</DefaultCurrencyCode></Header><GeneralLedgerEntries><NumberOfEntries>{TransactionCount}</NumberOfEntries><TotalDebit>{total:F2}</TotalDebit><TotalCredit>{total:F2}</TotalCredit><Journal>\n"));
            _inner = new SyntheticRepeatingStream(header, s_record, s_footer, TransactionCount);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _inner.Length;
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class SyntheticCrsStream : Stream
    {
        private static readonly byte[] s_header = Encoding.UTF8.GetBytes(
            "<CRS_OECD xmlns=\"urn:oecd:ties:crs:v3\" version=\"3.0\"><MessageSpec><TransmittingCountry>DE</TransmittingCountry><ReceivingCountry>FR</ReceivingCountry><MessageType>CRS</MessageType><MessageRefId>CRS-BENCH</MessageRefId><MessageTypeIndic>CRS701</MessageTypeIndic><ReportingPeriod>2025-12-31</ReportingPeriod></MessageSpec><CrsBody><ReportingGroup>\n");
        private static readonly byte[] s_record = Encoding.UTF8.GetBytes(
            "<AccountReport><DocSpec><DocTypeIndic>OECD1</DocTypeIndic><DocRefId>D-1</DocRefId></DocSpec><AccountBalance currCode=\"EUR\">100.00</AccountBalance></AccountReport>\n");
        private static readonly byte[] s_footer = Encoding.UTF8.GetBytes("</ReportingGroup></CrsBody></CRS_OECD>");
        private readonly SyntheticRepeatingStream _inner;
        public long RecordCount { get; }

        public SyntheticCrsStream(long targetBytes)
        {
            RecordCount = Math.Max(1, targetBytes / s_record.Length);
            _inner = new SyntheticRepeatingStream(s_header, s_record, s_footer, RecordCount);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _inner.Length;
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class SyntheticFatcaStream : Stream
    {
        private static readonly byte[] s_header = Encoding.UTF8.GetBytes(
            "<FATCA_OECD xmlns=\"urn:oecd:ties:fatca:v2\" version=\"2.0.1\"><MessageSpec><TransmittingCountry>GB</TransmittingCountry><ReceivingCountry>US</ReceivingCountry><MessageType>FATCA</MessageType><MessageRefId>FATCA-BENCH</MessageRefId><ReportingPeriod>2025-12-31</ReportingPeriod></MessageSpec><FATCA><ReportingGroup>\n");
        private static readonly byte[] s_record = Encoding.UTF8.GetBytes(
            "<AccountReport><DocSpec><DocTypeIndic>FATCA1</DocTypeIndic><DocRefId>F-1</DocRefId></DocSpec><AccountBalance currCode=\"USD\">100.00</AccountBalance></AccountReport>\n");
        private static readonly byte[] s_footer = Encoding.UTF8.GetBytes("</ReportingGroup></FATCA></FATCA_OECD>");
        private readonly SyntheticRepeatingStream _inner;
        public long RecordCount { get; }

        public SyntheticFatcaStream(long targetBytes)
        {
            RecordCount = Math.Max(1, targetBytes / s_record.Length);
            _inner = new SyntheticRepeatingStream(s_header, s_record, s_footer, RecordCount);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _inner.Length;
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

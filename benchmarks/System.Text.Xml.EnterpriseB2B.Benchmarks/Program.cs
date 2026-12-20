using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Xml.Catalogs;
using System.Text.Xml.CodeLists;
using System.Text.Xml.Dom;
using System.Text.Xml.ReliableMessaging;
using System.Text.Xml.Serialization;
using System.Text.Xml.Wsdl;
using System.Text.Xml.XPath;
using System.Xml;
using System.Xml.XPath;
using StxSerializer = System.Text.Xml.XmlSerializer;
using StockSerializer = System.Xml.Serialization.XmlSerializer;

namespace SystemTextXml.EnterpriseB2B.Benchmarks;

[XmlRoot("OrderRequest", Namespace = "urn:bench:orders")]
[System.Xml.Serialization.XmlRoot("OrderRequest", Namespace = "urn:bench:orders")]
public sealed class BenchOrderRequest
{
    [XmlAttribute("version")]
    [System.Xml.Serialization.XmlAttribute("version")]
    public int Version { get; set; }

    [XmlElement("OrderId", Namespace = "urn:bench:orders")]
    [XmlPropertyOrder(0)]
    [System.Xml.Serialization.XmlElement("OrderId", Namespace = "urn:bench:orders", Order = 0)]
    public string OrderId { get; set; } = string.Empty;

    [XmlElement("Currency", Namespace = "urn:bench:orders")]
    [XmlPropertyOrder(1)]
    [System.Xml.Serialization.XmlElement("Currency", Namespace = "urn:bench:orders", Order = 1)]
    public string Currency { get; set; } = string.Empty;

    [XmlElement("Amount", Namespace = "urn:bench:orders")]
    [XmlPropertyOrder(2)]
    [System.Xml.Serialization.XmlElement("Amount", Namespace = "urn:bench:orders", Order = 2)]
    public decimal Amount { get; set; }
}

[XmlSerializable(typeof(BenchOrderRequest))]
public sealed partial class BenchOrderContext : XmlSerializerContext;

internal static class Program
{
    private const string UblNsInv = "urn:oasis:names:specification:ubl:schema:xsd:Invoice-2";
    private const string UblNsCac = "urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2";
    private const string UblNsCbc = "urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2";

    private const string BenchWsdl = """
        <wsdl:definitions xmlns:wsdl="http://schemas.xmlsoap.org/wsdl/"
                          xmlns:soap="http://schemas.xmlsoap.org/wsdl/soap/"
                          xmlns:xs="http://www.w3.org/2001/XMLSchema"
                          xmlns:tns="urn:bench:orders"
                          name="OrderService"
                          targetNamespace="urn:bench:orders">
          <wsdl:types>
            <xs:schema targetNamespace="urn:bench:orders" elementFormDefault="qualified">
              <xs:complexType name="OrderRequest">
                <xs:sequence>
                  <xs:element name="OrderId" type="xs:string"/>
                  <xs:element name="Currency" type="xs:string"/>
                  <xs:element name="Amount" type="xs:decimal"/>
                </xs:sequence>
                <xs:attribute name="version" type="xs:int" use="required"/>
              </xs:complexType>
              <xs:element name="OrderRequest" type="tns:OrderRequest"/>
            </xs:schema>
          </wsdl:types>
          <wsdl:message name="SubmitIn"><wsdl:part name="p" element="tns:OrderRequest"/></wsdl:message>
          <wsdl:message name="SubmitOut"><wsdl:part name="p" element="tns:OrderRequest"/></wsdl:message>
          <wsdl:portType name="OrderPT">
            <wsdl:operation name="Submit">
              <wsdl:input message="tns:SubmitIn"/>
              <wsdl:output message="tns:SubmitOut"/>
            </wsdl:operation>
          </wsdl:portType>
          <wsdl:binding name="OrderSoap" type="tns:OrderPT">
            <soap:binding style="document" transport="http://schemas.xmlsoap.org/soap/http"/>
            <wsdl:operation name="Submit">
              <soap:operation soapAction="urn:bench:orders/Submit"/>
              <wsdl:input><soap:body use="literal"/></wsdl:input>
              <wsdl:output><soap:body use="literal"/></wsdl:output>
            </wsdl:operation>
          </wsdl:binding>
        </wsdl:definitions>
        """;

    private static readonly StockSerializer s_stockOrderSerializer = new(typeof(BenchOrderRequest));

    private static int Main(string[] args)
    {
        bool verifyOnly = args.Length == 1 && string.Equals(args[0], "--verify", StringComparison.Ordinal);
        bool runFull = args.Length == 0 || string.Equals(args[0], "--run", StringComparison.Ordinal);
        if (!verifyOnly && !runFull)
        {
            Console.Error.WriteLine("Usage: System.Text.Xml.EnterpriseB2B.Benchmarks [--verify|--run]");
            return 2;
        }

        // Build genericode fixtures (100, 10k, 100k rows)
        byte[] gc100 = BuildGenericodeUtf8(100);
        byte[] gc10k = BuildGenericodeUtf8(10_000);
        byte[] gc100k = BuildGenericodeUtf8(100_000);

        CodeListTable tbl100 = GenericodeReader.Read(gc100);
        CodeListTable tbl10k = GenericodeReader.Read(gc10k);
        CodeListTable tbl100k = GenericodeReader.Read(gc100k);

        HashSet<string> base100 = LoadGenericodeBaseline(gc100);
        HashSet<string> base10k = LoadGenericodeBaseline(gc10k);
        HashSet<string> base100k = LoadGenericodeBaseline(gc100k);

        // Build UBL 2.4 CVA validator (XPath 1.0 and XPath 2.0)
        var codeLists = new Dictionary<string, CodeListTable>(StringComparer.Ordinal) { ["Codes.gc"] = tbl10k };
        const string cva1Xml = """
            <cva:ContextValueAssociation
                xmlns:cva="http://docs.oasis-open.org/codelist/ns/ContextValueAssociation/1.0/"
                xmlns:inv="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"
                xmlns:cac="urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"
                xmlns:cbc="urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2">
              <ValueLists><ValueList xml:id="codes" uri="Codes.gc"/></ValueLists>
              <Contexts>
                <Context item="cbc:DocumentCurrencyCode" values="codes"/>
                <Context scope="cac:InvoiceLine" item="cbc:LineExtensionAmount/@currencyID" values="codes"/>
              </Contexts>
            </cva:ContextValueAssociation>
            """;
        const string cva2Xml = """
            <cva:ContextValueAssociation
                xmlns:cva="http://docs.oasis-open.org/codelist/ns/ContextValueAssociation/1.0/"
                xmlns:inv="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"
                xmlns:cac="urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"
                xmlns:cbc="urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2"
                queryBinding="xpath2">
              <ValueLists><ValueList xml:id="codes" uri="Codes.gc"/></ValueLists>
              <Contexts>
                <Context item="cbc:DocumentCurrencyCode[matches(., '^CODE[0-9]+$')]" values="codes"/>
                <Context scope="cac:InvoiceLine" item="cbc:LineExtensionAmount/@currencyID" values="codes"/>
              </Contexts>
            </cva:ContextValueAssociation>
            """;

        CvaValidator cva1 = new(CvaCompiler.Compile(cva1Xml, codeLists));
        CvaValidator cva2 = new(CvaCompiler.Compile(cva2Xml, codeLists));
        byte[] ublDocBytes = BuildUblInvoiceUtf8(20);
        using System.Text.Xml.Dom.XmlDocument ublDom = System.Text.Xml.Dom.XmlDocument.Parse(ublDocBytes);
        XmlXPathDocument ublXPathDoc = XmlXPathDocument.Create(ublDom);

        // Pre-parse XPathDocument and pre-compile XPath expressions for apples-to-apples System.Xml baseline.
        XPathNavigator baseUblNav = CreateBaselineUblNavigator(ublDocBytes, out XPathExpression baseDocCurExpr, out XPathExpression baseLineCurExpr);

        // Pre-verify equivalence vs System.Xml baseline
        if (tbl100.RowCount != base100.Count || tbl10k.RowCount != base10k.Count || tbl100k.RowCount != base100k.Count)
            throw new InvalidOperationException("Genericode row count mismatch vs System.Xml baseline.");

        string probeStr = "CODE000050";
        byte[] probeUtf8 = Encoding.UTF8.GetBytes(probeStr);
        if (!tbl100.ContainsCode(probeUtf8) || !tbl10k.ContainsCode(probeUtf8) || !tbl100k.ContainsCode(probeUtf8) || !base100k.Contains(probeStr))
            throw new InvalidOperationException("CodeList lookup verification failed.");

        CvaValidationResult cva1Res = cva1.Validate(ublXPathDoc);
        CvaValidationResult cva2Res = cva2.Validate(ublXPathDoc);
        int baseUblChecked = ValidateUblBaseline(baseUblNav, baseDocCurExpr, baseLineCurExpr, base10k);
        if (!cva1Res.IsValid || !cva2Res.IsValid || cva1Res.NodesChecked != baseUblChecked || cva2Res.NodesChecked != baseUblChecked)
            throw new InvalidOperationException($"CVA verification mismatch: cva1={cva1Res.NodesChecked}, cva2={cva2Res.NodesChecked}, base={baseUblChecked}");

        // WSDL DTO verification
        Wsdl11Document wsdlDoc = Wsdl11Document.Parse(BenchWsdl);
        WsdlGeneratedSource wsdlGen = WsdlCodeGenerator.Generate(wsdlDoc);
        var sampleOrder = new BenchOrderRequest { Version = 2, OrderId = "ORD-2026-0001", Currency = "CODE000042", Amount = 1234.56m };
        byte[] stxOrderBytes = StxSerializer.SerializeToUtf8Bytes(sampleOrder, BenchOrderContext.Default);
        byte[] stockOrderBytes = SerializeOrderStock(sampleOrder);
        BenchOrderRequest? stxOrderCopy = StxSerializer.Deserialize<BenchOrderRequest>(stxOrderBytes, BenchOrderContext.Default);
        BenchOrderRequest? stockOrderCopy = DeserializeOrderStock(stockOrderBytes);
        if (stxOrderCopy is null || stockOrderCopy is null ||
            !string.Equals(stxOrderCopy.OrderId, stockOrderCopy.OrderId, StringComparison.Ordinal) ||
            stxOrderCopy.Amount != stockOrderCopy.Amount || wsdlGen.GeneratedTypes.Count == 0)
            throw new InvalidOperationException("WSDL DTO round-trip verification failed.");

        // WS-RM verification
        var rmHeader = new WsRmSequenceHeader("urn:uuid:bench-seq-0001", 1);
        byte[] rmBytes = WsRmHeaderCodec.SerializeSequence(rmHeader);
        byte[] rmStockBytes = SerializeWsRmStock(rmHeader);
        if (!WsRmHeaderCodec.TryParseSequenceHeader(rmBytes, out WsRmSequenceHeader? rmParsed) ||
            rmParsed != rmHeader ||
            ParseWsRmStock(rmStockBytes) != rmHeader)
            throw new InvalidOperationException("WS-RM round-trip verification failed.");

        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"VERIFY gc=(100:{tbl100.RowCount},10k:{tbl10k.RowCount},100k:{tbl100k.RowCount}) cvaNodes={cva1Res.NodesChecked} wsdlTypes={wsdlGen.GeneratedTypes.Count} wsrmBytes={rmBytes.Length}"));

        if (verifyOnly)
            return 0;

        Console.WriteLine($"RUNTIME {Environment.Version} OS={Environment.OSVersion}");
        Console.WriteLine("# Note: peak_rss_mb reports cumulative process-wide Process.PeakWorkingSet64.");
        Console.WriteLine("group,bench,ops_per_s,ns_per_op,mib_per_s,p50_ms,p95_ms,alloc_B_per_op,gen0,gen1,gen2,peak_rss_mb");

        RunScenario("gc_load_100", "stx_genericode_read", 400, gc100.Length, () => GenericodeReader.Read(gc100));
        RunScenario("gc_load_100", "sysxml_xmlreader", 400, gc100.Length, () => LoadGenericodeBaseline(gc100));
        RunScenario("gc_load_10k", "stx_genericode_read", 15, gc10k.Length, () => GenericodeReader.Read(gc10k));
        RunScenario("gc_load_10k", "sysxml_xmlreader", 15, gc10k.Length, () => LoadGenericodeBaseline(gc10k));
        RunScenario("gc_load_100k", "stx_genericode_read", 3, gc100k.Length, () => GenericodeReader.Read(gc100k));
        RunScenario("gc_load_100k", "sysxml_xmlreader", 3, gc100k.Length, () => LoadGenericodeBaseline(gc100k));

        RunLookupScenario("gc_lookup_100", "stx_utf8_span_lookup", 200_000, () => tbl100.ContainsCode(probeUtf8));
        RunLookupScenario("gc_lookup_100", "stx_char_span_lookup", 200_000, () => tbl100.ContainsCode(probeStr.AsSpan()));
        RunLookupScenario("gc_lookup_100", "sysxml_dict_string", 200_000, () => base100.Contains(probeStr));
        RunLookupScenario("gc_lookup_10k", "stx_utf8_span_lookup", 200_000, () => tbl10k.ContainsCode(probeUtf8));
        RunLookupScenario("gc_lookup_10k", "stx_char_span_lookup", 200_000, () => tbl10k.ContainsCode(probeStr.AsSpan()));
        RunLookupScenario("gc_lookup_10k", "sysxml_dict_string", 200_000, () => base10k.Contains(probeStr));
        RunLookupScenario("gc_lookup_100k", "stx_utf8_span_lookup", 200_000, () => tbl100k.ContainsCode(probeUtf8));
        RunLookupScenario("gc_lookup_100k", "stx_char_span_lookup", 200_000, () => tbl100k.ContainsCode(probeStr.AsSpan()));
        RunLookupScenario("gc_lookup_100k", "sysxml_dict_string", 200_000, () => base100k.Contains(probeStr));

        RunScenario("ubl24_cva_batch", "stx_cva_xpath10", 400, ublDocBytes.Length, () => cva1.Validate(ublXPathDoc));
        RunScenario("ubl24_cva_batch", "stx_cva_xpath20", 400, ublDocBytes.Length, () => cva2.Validate(ublXPathDoc));
        RunScenario("ubl24_cva_batch", "sysxml_xpath_nav", 400, ublDocBytes.Length, () => ValidateUblBaseline(baseUblNav, baseDocCurExpr, baseLineCurExpr, base10k));

        RunScenario("wsdl_dto_roundtrip", "stx_sourcegen_ser_deser", 5_000, stxOrderBytes.Length, () =>
        {
            byte[] b = StxSerializer.SerializeToUtf8Bytes(sampleOrder, BenchOrderContext.Default);
            return StxSerializer.Deserialize<BenchOrderRequest>(b, BenchOrderContext.Default);
        });
        RunScenario("wsdl_dto_roundtrip", "sysxml_serializer_ser_deser", 5_000, stockOrderBytes.Length, () =>
        {
            byte[] b = SerializeOrderStock(sampleOrder);
            return DeserializeOrderStock(b);
        });

        var rmManager = new WsRmSequenceManager(new WsRmLimits { MaxMessageNumber = 10_000_000 });
        rmManager.CreateSequence("urn:uuid:bench-seq-0001");
        ulong stxMsgNo = 0;
        RunScenario("wsrm_msg_throughput", "stx_codec_and_manager", 10_000, rmBytes.Length, () =>
        {
            stxMsgNo++;
            var h = new WsRmSequenceHeader("urn:uuid:bench-seq-0001", stxMsgNo);
            byte[] wire = WsRmHeaderCodec.SerializeSequence(h);
            if (!WsRmHeaderCodec.TryParseSequenceHeader(wire, out WsRmSequenceHeader? parsed) || parsed is null)
                throw new InvalidOperationException("Failed to parse WS-RM sequence header.");
            return rmManager.RecordInboundMessage(parsed.Identifier, parsed.MessageNumber);
        });
        RunScenario("wsrm_msg_throughput", "sysxml_codec_roundtrip", 10_000, rmStockBytes.Length, () =>
        {
            byte[] wire = SerializeWsRmStock(rmHeader);
            return ParseWsRmStock(wire);
        });

        return 0;
    }

    private static void RunLookupScenario(string group, string name, int iterations, Func<bool> action)
    {
        for (int i = 0; i < 10_000; i++)
            _ = action();

        const int trials = 3;
        var opsPerSec = new double[trials];
        var nsPerOp = new double[trials];
        var allocPerOp = new double[trials];
        var gen0Arr = new int[trials];
        var gen1Arr = new int[trials];
        var gen2Arr = new int[trials];

        for (int t = 0; t < trials; t++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            int g0 = GC.CollectionCount(0);
            int g1 = GC.CollectionCount(1);
            int g2 = GC.CollectionCount(2);
            long allocStart = GC.GetTotalAllocatedBytes(precise: true);
            long start = Stopwatch.GetTimestamp();

            int hits = 0;
            for (int i = 0; i < iterations; i++)
            {
                if (action())
                    hits++;
            }

            double totalSec = Stopwatch.GetElapsedTime(start).TotalSeconds;
            long allocDelta = GC.GetTotalAllocatedBytes(precise: true) - allocStart;
            if (hits != iterations)
                throw new InvalidOperationException($"{group}/{name} returned unexpected hit count {hits}.");

            opsPerSec[t] = iterations / totalSec;
            nsPerOp[t] = (totalSec * 1_000_000_000.0) / iterations;
            allocPerOp[t] = (double)allocDelta / iterations;
            gen0Arr[t] = GC.CollectionCount(0) - g0;
            gen1Arr[t] = GC.CollectionCount(1) - g1;
            gen2Arr[t] = GC.CollectionCount(2) - g2;
        }

        double peakRssMb = Process.GetCurrentProcess().PeakWorkingSet64 / (1024.0 * 1024.0);
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"{group},{name},{Median(opsPerSec):F0},{Median(nsPerOp):F2},0.00,0.0000,0.0000,{Median(allocPerOp):F0},{MedianInt(gen0Arr)},{MedianInt(gen1Arr)},{MedianInt(gen2Arr)},{peakRssMb:F1}"));
    }

    private static void RunScenario<T>(string group, string name, int iterations, int bytesPerOp, Func<T> action)
    {
        _ = action();
        _ = action();

        const int trials = 3;
        var opsPerSec = new double[trials];
        var nsPerOp = new double[trials];
        var mibPerSec = new double[trials];
        var p50Ms = new double[trials];
        var p95Ms = new double[trials];
        var allocPerOp = new double[trials];
        var gen0Arr = new int[trials];
        var gen1Arr = new int[trials];
        var gen2Arr = new int[trials];
        var latencies = new double[iterations];

        for (int t = 0; t < trials; t++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            int g0 = GC.CollectionCount(0);
            int g1 = GC.CollectionCount(1);
            int g2 = GC.CollectionCount(2);
            long allocStart = GC.GetTotalAllocatedBytes(precise: true);
            long trialStart = Stopwatch.GetTimestamp();

            for (int i = 0; i < iterations; i++)
            {
                long opStart = Stopwatch.GetTimestamp();
                _ = action();
                long opEnd = Stopwatch.GetTimestamp();
                latencies[i] = Stopwatch.GetElapsedTime(opStart, opEnd).TotalMilliseconds;
            }

            double totalSec = Stopwatch.GetElapsedTime(trialStart).TotalSeconds;
            long allocDelta = GC.GetTotalAllocatedBytes(precise: true) - allocStart;

            Array.Sort(latencies);
            double ops = iterations / totalSec;
            opsPerSec[t] = ops;
            nsPerOp[t] = (totalSec * 1_000_000_000.0) / iterations;
            mibPerSec[t] = (ops * bytesPerOp) / (1024.0 * 1024.0);
            p50Ms[t] = Percentile(latencies, 0.50);
            p95Ms[t] = Percentile(latencies, 0.95);
            allocPerOp[t] = (double)allocDelta / iterations;
            gen0Arr[t] = GC.CollectionCount(0) - g0;
            gen1Arr[t] = GC.CollectionCount(1) - g1;
            gen2Arr[t] = GC.CollectionCount(2) - g2;
        }

        double peakRssMb = Process.GetCurrentProcess().PeakWorkingSet64 / (1024.0 * 1024.0);
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"{group},{name},{Median(opsPerSec):F2},{Median(nsPerOp):F0},{Median(mibPerSec):F2},{Median(p50Ms):F4},{Median(p95Ms):F4},{Median(allocPerOp):F0},{MedianInt(gen0Arr)},{MedianInt(gen1Arr)},{MedianInt(gen2Arr)},{peakRssMb:F1}"));
    }

    private static byte[] BuildGenericodeUtf8(int rowCount)
    {
        var sb = new StringBuilder(rowCount * 96 + 512);
        sb.Append("""<gc:CodeList xmlns:gc="http://docs.oasis-open.org/codelist/ns/genericode/1.0/"><Identification><ShortName>BenchCodes</ShortName></Identification><ColumnSet><Column Id="code" Use="required"><ShortName>Code</ShortName></Column><Key Id="pk"><ColumnRef Ref="code"/></Key></ColumnSet><SimpleCodeList>""");
        for (int i = 0; i < rowCount; i++)
            sb.Append(CultureInfo.InvariantCulture, $"<Row><Value ColumnRef=\"code\"><SimpleValue>CODE{i:D6}</SimpleValue></Value></Row>");
        sb.Append("</SimpleCodeList></gc:CodeList>");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private static HashSet<string> LoadGenericodeBaseline(byte[] utf8)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        using var ms = new MemoryStream(utf8, writable: false);
        using var reader = XmlReader.Create(ms, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, IgnoreWhitespace = true });
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && string.Equals(reader.LocalName, "SimpleValue", StringComparison.Ordinal))
                set.Add(reader.ReadElementContentAsString());
        }
        return set;
    }

    private static byte[] BuildUblInvoiceUtf8(int lineCount)
    {
        var sb = new StringBuilder(lineCount * 128 + 512);
        sb.Append(CultureInfo.InvariantCulture, $"<inv:Invoice xmlns:inv=\"{UblNsInv}\" xmlns:cac=\"{UblNsCac}\" xmlns:cbc=\"{UblNsCbc}\">");
        sb.Append("<cbc:DocumentCurrencyCode>CODE000001</cbc:DocumentCurrencyCode>");
        for (int i = 0; i < lineCount; i++)
            sb.Append(CultureInfo.InvariantCulture, $"<cac:InvoiceLine><cbc:LineExtensionAmount currencyID=\"CODE{(i % 100):D6}\">{10 + i}.00</cbc:LineExtensionAmount></cac:InvoiceLine>");
        sb.Append("</inv:Invoice>");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private static XPathNavigator CreateBaselineUblNavigator(
        byte[] utf8,
        out XPathExpression docCurExpr,
        out XPathExpression lineCurExpr)
    {
        using var ms = new MemoryStream(utf8, writable: false);
        using var reader = XmlReader.Create(ms, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        var doc = new XPathDocument(reader);
        XPathNavigator nav = doc.CreateNavigator();
        var mgr = new XmlNamespaceManager(nav.NameTable);
        mgr.AddNamespace("inv", UblNsInv);
        mgr.AddNamespace("cac", UblNsCac);
        mgr.AddNamespace("cbc", UblNsCbc);
        docCurExpr = nav.Compile("//cbc:DocumentCurrencyCode");
        docCurExpr.SetContext(mgr);
        lineCurExpr = nav.Compile("//cac:InvoiceLine//cbc:LineExtensionAmount/@currencyID");
        lineCurExpr.SetContext(mgr);
        return nav;
    }

    private static int ValidateUblBaseline(
        XPathNavigator nav,
        XPathExpression docCurExpr,
        XPathExpression lineCurExpr,
        HashSet<string> validCodes)
    {
        int count = 0;
        XPathNodeIterator docCur = nav.Select(docCurExpr);
        while (docCur.MoveNext())
        {
            count++;
            if (!validCodes.Contains(docCur.Current!.Value))
                throw new InvalidOperationException("Baseline currency invalid.");
        }

        XPathNodeIterator lineCur = nav.Select(lineCurExpr);
        while (lineCur.MoveNext())
        {
            count++;
            if (!validCodes.Contains(lineCur.Current!.Value))
                throw new InvalidOperationException("Baseline line currency invalid.");
        }

        return count;
    }

    private static byte[] SerializeOrderStock(BenchOrderRequest order)
    {
        using var ms = new MemoryStream(256);
        using (var writer = XmlWriter.Create(ms, new XmlWriterSettings { Encoding = new UTF8Encoding(false), OmitXmlDeclaration = true }))
            s_stockOrderSerializer.Serialize(writer, order);
        return ms.ToArray();
    }

    private static BenchOrderRequest? DeserializeOrderStock(byte[] utf8)
    {
        using var ms = new MemoryStream(utf8, writable: false);
        using var reader = XmlReader.Create(ms, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        return (BenchOrderRequest?)s_stockOrderSerializer.Deserialize(reader);
    }

    private static byte[] SerializeWsRmStock(WsRmSequenceHeader header)
    {
        using var ms = new MemoryStream(256);
        using (var writer = XmlWriter.Create(ms, new XmlWriterSettings { Encoding = new UTF8Encoding(false), OmitXmlDeclaration = true }))
        {
            writer.WriteStartElement("wsrm", "Sequence", WsRmProtocol.Namespace);
            writer.WriteAttributeString("s", "mustUnderstand", WsRmProtocol.Soap12Namespace, "true");
            writer.WriteElementString("wsrm", "Identifier", WsRmProtocol.Namespace, header.Identifier);
            writer.WriteElementString("wsrm", "MessageNumber", WsRmProtocol.Namespace, header.MessageNumber.ToString(CultureInfo.InvariantCulture));
            writer.WriteEndElement();
        }
        return ms.ToArray();
    }

    private static WsRmSequenceHeader ParseWsRmStock(byte[] utf8)
    {
        string? id = null;
        ulong msgNo = 0;
        using var ms = new MemoryStream(utf8, writable: false);
        using var reader = XmlReader.Create(ms, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, IgnoreWhitespace = true });
        while (!reader.EOF)
        {
            if (reader.NodeType == XmlNodeType.Element)
            {
                if (string.Equals(reader.LocalName, "Identifier", StringComparison.Ordinal))
                {
                    id = reader.ReadElementContentAsString();
                    continue;
                }
                if (string.Equals(reader.LocalName, "MessageNumber", StringComparison.Ordinal))
                {
                    msgNo = ulong.Parse(reader.ReadElementContentAsString(), CultureInfo.InvariantCulture);
                    continue;
                }
            }
            if (!reader.Read())
                break;
        }
        return new WsRmSequenceHeader(id!, msgNo, mustUnderstand: true);
    }

    private static double Percentile(double[] sorted, double p)
    {
        if (sorted.Length == 0) return 0;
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
}

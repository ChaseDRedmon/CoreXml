using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Xml.Fpml;
using System.Text.Xml.Xbrl;
using System.Xml;

namespace SystemTextXml.Xbrl.Benchmarks;

internal static class Program
{
    private sealed record XbrlFixture(string Label, int FactCount, byte[] Utf8Xml, XbrlInstance Parsed, byte[] OimJsonUtf8);
    private sealed record IxbrlFixture(string Label, int FactCount, byte[] Utf8Xhtml);
    private sealed record FpmlFixture(string Label, int TradeCount, byte[] Utf8Xml);

    private static int Main(string[] args)
    {
        bool verifyOnly = args.Length == 1 && string.Equals(args[0], "--verify", StringComparison.Ordinal);
        bool runFull = args.Length == 0 || string.Equals(args[0], "--run", StringComparison.Ordinal);
        if (!verifyOnly && !runFull)
        {
            Console.Error.WriteLine("Usage: System.Text.Xml.Xbrl.Benchmarks [--verify|--run]");
            return 2;
        }

        XbrlFixture[] xbrlFixtures =
        [
            BuildXbrlFixture("100f", 100),
            BuildXbrlFixture("5000f", 5_000),
            BuildXbrlFixture("50000f", 50_000),
        ];

        IxbrlFixture[] ixbrlFixtures =
        [
            BuildIxbrlFixture("100f", 100),
            BuildIxbrlFixture("5000f", 5_000),
        ];

        FpmlFixture[] fpmlFixtures =
        [
            BuildFpmlFixture("100t", 100),
            BuildFpmlFixture("1000t", 1_000),
            BuildFpmlFixture("10000t", 10_000),
        ];

        byte[] taxonomyZip = BuildTaxonomyPackageZip();

        // Pre-timing equivalence verification against native System.Xml baselines.
        foreach (XbrlFixture fx in xbrlFixtures)
        {
            int bclCount = CountXbrlFactsWithSystemXmlReader(fx.Utf8Xml);
            XbrlInstance stx = XbrlInstanceReader.Parse(fx.Utf8Xml);
            XbrlInstance fromJson = OimConverter.FromJson(fx.OimJsonUtf8);
            if (bclCount != fx.FactCount || stx.Facts.Count != fx.FactCount || fromJson.Facts.Count != fx.FactCount)
                throw new InvalidOperationException($"{fx.Label}: XBRL fact count mismatch (bcl={bclCount}, stx={stx.Facts.Count}, json={fromJson.Facts.Count})");
            if (stx.Facts[0].DecimalValue != fromJson.Facts[0].DecimalValue)
                throw new InvalidOperationException($"{fx.Label}: OIM decimal mismatch");
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"VERIFY xbrl {fx.Label} bytes={fx.Utf8Xml.Length} facts={stx.Facts.Count} jsonBytes={fx.OimJsonUtf8.Length}"));
        }

        foreach (IxbrlFixture fx in ixbrlFixtures)
        {
            int bclIx = CountIxbrlFactsWithSystemXmlReader(fx.Utf8Xhtml);
            XbrlInstance stxIx = InlineXbrlExtractor.Extract(fx.Utf8Xhtml);
            if (bclIx != fx.FactCount || stxIx.Facts.Count != fx.FactCount)
                throw new InvalidOperationException($"{fx.Label}: iXBRL fact count mismatch (bcl={bclIx}, stx={stxIx.Facts.Count})");
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"VERIFY ixbrl {fx.Label} bytes={fx.Utf8Xhtml.Length} facts={stxIx.Facts.Count}"));
        }

        {
            using var ms = new MemoryStream(taxonomyZip, writable: false);
            using XbrlTaxonomyPackageReader pkg = XbrlTaxonomyPackageReader.Open(ms);
            XbrlDts dts = XbrlDtsLoader.LoadFromPackage(pkg);
            if (dts.LoadedDocuments.Count != 2)
                throw new InvalidOperationException($"Taxonomy DTS load mismatch: {dts.LoadedDocuments.Count}");
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"VERIFY taxpkg zipBytes={taxonomyZip.Length} docs={dts.LoadedDocuments.Count} concepts={dts.Concepts.Count}"));
        }

        foreach (FpmlFixture fx in fpmlFixtures)
        {
            int bclTrades = CountFpmlTradesWithSystemXmlReader(fx.Utf8Xml);
            FpmlMessage stxFpml = FpmlEnvelopeReader.Parse(fx.Utf8Xml);
            if (bclTrades != fx.TradeCount || stxFpml.Trades.Count != fx.TradeCount)
                throw new InvalidOperationException($"{fx.Label}: FpML trade count mismatch (bcl={bclTrades}, stx={stxFpml.Trades.Count})");
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"VERIFY fpml {fx.Label} bytes={fx.Utf8Xml.Length} trades={stxFpml.Trades.Count}"));
        }

        if (verifyOnly)
            return 0;

        Console.WriteLine($"RUNTIME {Environment.Version} OS={Environment.OSVersion}");
        Console.WriteLine("scenario,fixture,items_per_s,mib_per_s,alloc_B_per_item,p50_ms,p95_ms,gen0,gen1,gen2,peak_rss_mb");

        foreach (XbrlFixture fx in xbrlFixtures)
        {
            int iters = fx.FactCount <= 100 ? 100 : fx.FactCount <= 5_000 ? 15 : 3;
            RunScenario("xbrl_parse_stx", fx.Label, fx.FactCount, fx.Utf8Xml.Length, iters, () => XbrlInstanceReader.Parse(fx.Utf8Xml));
            RunScenario("xbrl_parse_bcl_xmlreader", fx.Label, fx.FactCount, fx.Utf8Xml.Length, iters, () => CountXbrlFactsWithSystemXmlReader(fx.Utf8Xml));
            if (fx.FactCount <= 5_000)
                RunScenario("xbrl_parse_bcl_xmldoc", fx.Label, fx.FactCount, fx.Utf8Xml.Length, iters, () => CountXbrlFactsWithSystemXmlDocument(fx.Utf8Xml));
            RunScenario("oim_xml_to_json", fx.Label, fx.FactCount, fx.Utf8Xml.Length, iters, () => OimConverter.ToJsonUtf8Bytes(fx.Parsed));
            RunScenario("oim_json_to_model", fx.Label, fx.FactCount, fx.OimJsonUtf8.Length, iters, () => OimConverter.FromJson(fx.OimJsonUtf8));
        }

        foreach (IxbrlFixture fx in ixbrlFixtures)
        {
            int iters = fx.FactCount <= 100 ? 60 : 8;
            RunScenario("ixbrl_extract_stx", fx.Label, fx.FactCount, fx.Utf8Xhtml.Length, iters, () => InlineXbrlExtractor.Extract(fx.Utf8Xhtml));
            RunScenario("ixbrl_scan_bcl_xmlreader", fx.Label, fx.FactCount, fx.Utf8Xhtml.Length, iters, () => CountIxbrlFactsWithSystemXmlReader(fx.Utf8Xhtml));
        }

        RunScenario("taxpkg_zip_dts_load", "pkg", 1, taxonomyZip.Length, 40, () =>
        {
            using var ms = new MemoryStream(taxonomyZip, writable: false);
            using XbrlTaxonomyPackageReader pkg = XbrlTaxonomyPackageReader.Open(ms);
            return XbrlDtsLoader.LoadFromPackage(pkg);
        });

        foreach (FpmlFixture fx in fpmlFixtures)
        {
            int iters = fx.TradeCount <= 100 ? 80 : fx.TradeCount <= 1_000 ? 20 : 4;
            RunScenario("fpml_parse_stx", fx.Label, fx.TradeCount, fx.Utf8Xml.Length, iters, () => FpmlEnvelopeReader.Parse(fx.Utf8Xml));
            RunScenario("fpml_scan_bcl_xmlreader", fx.Label, fx.TradeCount, fx.Utf8Xml.Length, iters, () => CountFpmlTradesWithSystemXmlReader(fx.Utf8Xml));
            if (fx.TradeCount <= 1_000)
                RunScenario("fpml_parse_bcl_xmldoc", fx.Label, fx.TradeCount, fx.Utf8Xml.Length, iters, () => CountFpmlTradesWithSystemXmlDocument(fx.Utf8Xml));
        }

        return 0;
    }

    private static void RunScenario<T>(string name, string label, int itemsPerOp, int bytesPerOp, int iterations, Func<T> action)
    {
        // Warmup for Tier-1/PGO compilation.
        _ = action();
        _ = action();

        const int trials = 3;
        var itemsPerSec = new double[trials];
        var mibPerSec = new double[trials];
        var allocPerItem = new double[trials];
        var p50Ms = new double[trials];
        var p95Ms = new double[trials];
        var g0Arr = new int[trials];
        var g1Arr = new int[trials];
        var g2Arr = new int[trials];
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
            long start = Stopwatch.GetTimestamp();

            for (int i = 0; i < iterations; i++)
            {
                long opStart = Stopwatch.GetTimestamp();
                _ = action();
                latencies[i] = Stopwatch.GetElapsedTime(opStart).TotalMilliseconds;
            }

            double sec = Stopwatch.GetElapsedTime(start).TotalSeconds;
            long allocDelta = GC.GetTotalAllocatedBytes(precise: true) - allocStart;
            Array.Sort(latencies);

            itemsPerSec[t] = (double)itemsPerOp * iterations / sec;
            mibPerSec[t] = ((double)bytesPerOp * iterations) / (1024.0 * 1024.0) / sec;
            allocPerItem[t] = (double)allocDelta / ((double)itemsPerOp * iterations);
            p50Ms[t] = Percentile(latencies, 0.50);
            p95Ms[t] = Percentile(latencies, 0.95);
            g0Arr[t] = GC.CollectionCount(0) - g0;
            g1Arr[t] = GC.CollectionCount(1) - g1;
            g2Arr[t] = GC.CollectionCount(2) - g2;
        }

        double peakRssMb = Process.GetCurrentProcess().PeakWorkingSet64 / (1024.0 * 1024.0);
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"{name},{label},{Median(itemsPerSec):F1},{Median(mibPerSec):F2},{Median(allocPerItem):F0},{Median(p50Ms):F4},{Median(p95Ms):F4},{MedianInt(g0Arr)},{MedianInt(g1Arr)},{MedianInt(g2Arr)},{peakRssMb:F1}"));
    }

    private static XbrlFixture BuildXbrlFixture(string label, int factCount)
    {
        var sb = new StringBuilder(factCount * 110 + 1024);
        sb.Append("""<xbrli:xbrl xmlns:xbrli="http://www.xbrl.org/2003/instance" xmlns:iso4217="http://www.xbrl.org/2003/iso4217" xmlns:eg="urn:stx:eg">""");
        sb.Append("""<xbrli:context id="c1"><xbrli:entity><xbrli:identifier scheme="urn:lei">5493001KJTIIGC8Y1R12</xbrli:identifier></xbrli:entity><xbrli:period><xbrli:instant>2025-12-31</xbrli:instant></xbrli:period></xbrli:context>""");
        sb.Append("""<xbrli:unit id="u1"><xbrli:measure>iso4217:USD</xbrli:measure></xbrli:unit>""");
        for (int i = 0; i < factCount; i++)
        {
            decimal val = 1000.00m + (i * 0.1234m);
            sb.Append(CultureInfo.InvariantCulture, $"<eg:Revenue id=\"f{i}\" contextRef=\"c1\" unitRef=\"u1\" decimals=\"4\">{val:F4}</eg:Revenue>");
        }
        sb.Append("</xbrli:xbrl>");
        byte[] utf8 = Encoding.UTF8.GetBytes(sb.ToString());
        XbrlInstance parsed = XbrlInstanceReader.Parse(utf8);
        byte[] json = OimConverter.ToJsonUtf8Bytes(parsed);
        return new XbrlFixture(label, factCount, utf8, parsed, json);
    }

    private static IxbrlFixture BuildIxbrlFixture(string label, int factCount)
    {
        var sb = new StringBuilder(factCount * 140 + 1024);
        sb.Append("""<html xmlns="http://www.w3.org/1999/xhtml" xmlns:ix="http://www.xbrl.org/2013/inlineXBRL" xmlns:xbrli="http://www.xbrl.org/2003/instance" xmlns:iso4217="http://www.xbrl.org/2003/iso4217" xmlns:eg="urn:stx:eg" xml:lang="en"><body><ix:header><ix:resources>""");
        sb.Append("""<xbrli:context id="c1"><xbrli:entity><xbrli:identifier scheme="urn:lei">5493001KJTIIGC8Y1R12</xbrli:identifier></xbrli:entity><xbrli:period><xbrli:instant>2025-12-31</xbrli:instant></xbrli:period></xbrli:context>""");
        sb.Append("""<xbrli:unit id="u1"><xbrli:measure>iso4217:USD</xbrli:measure></xbrli:unit></ix:resources></ix:header><table>""");
        for (int i = 0; i < factCount; i++)
        {
            decimal val = 500.00m + (i * 0.25m);
            sb.Append(CultureInfo.InvariantCulture, $"<tr><td><ix:nonFraction id=\"ix{i}\" name=\"eg:Revenue\" contextRef=\"c1\" unitRef=\"u1\" decimals=\"2\">{val:F2}</ix:nonFraction></td></tr>");
        }
        sb.Append("</table></body></html>");
        return new IxbrlFixture(label, factCount, Encoding.UTF8.GetBytes(sb.ToString()));
    }

    private static FpmlFixture BuildFpmlFixture(string label, int tradeCount)
    {
        var sb = new StringBuilder(tradeCount * 520 + 1024);
        sb.Append("""<dataDocument xmlns="http://www.fpml.org/FpML-5/recordkeeping" fpmlVersion="5-14">""");
        sb.Append("""<header><messageId>MSG-BENCH</messageId><sentBy>BANKA</sentBy><creationTimestamp>2025-06-01T12:00:00Z</creationTimestamp></header>""");
        sb.Append("""<party id="p1"><partyId partyIdScheme="http://www.fpml.org/coding-scheme/external/iso17442">5493001KJTIIGC8Y1R12</partyId></party>""");
        sb.Append("""<party id="p2"><partyId partyIdScheme="http://www.fpml.org/coding-scheme/external/iso17442">213800WAVVOPS85N2205</partyId></party>""");
        for (int i = 0; i < tradeCount; i++)
        {
            decimal notional = 10_000_000.00m + (i * 0.50m);
            sb.Append(CultureInfo.InvariantCulture, $"""<trade id="t{i}"><tradeHeader><partyTradeIdentifier><partyReference href="#p1"/><tradeId>TID-{i}</tradeId></partyTradeIdentifier><tradeDate>2025-06-01</tradeDate></tradeHeader><swap><swapStream id="s{i}a"><payerPartyReference href="#p1"/><receiverPartyReference href="#p2"/><calculationPeriodDates><effectiveDate><unadjustedDate>2025-06-03</unadjustedDate></effectiveDate><terminationDate><unadjustedDate>2030-06-03</unadjustedDate></terminationDate></calculationPeriodDates><calculationPeriodAmount><calculation><notionalSchedule><notionalStepSchedule><initialValue>{notional:F2}</initialValue><currency>USD</currency></notionalStepSchedule></notionalSchedule><fixedRateSchedule><initialValue>0.0425</initialValue></fixedRateSchedule></calculation></calculationPeriodAmount></swapStream></swap></trade>""");
        }
        sb.Append("</dataDocument>");
        return new FpmlFixture(label, tradeCount, Encoding.UTF8.GetBytes(sb.ToString()));
    }

    private static byte[] BuildTaxonomyPackageZip()
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            AddEntry(archive, "bench-pkg/META-INF/taxonomyPackage.xml", """<tp:taxonomyPackage xmlns:tp="http://xbrl.org/2016/taxonomy-package"><tp:identifier>urn:bench:tax</tp:identifier><tp:name>Bench</tp:name><tp:entryPoints><tp:entryPoint><tp:name>Main</tp:name><tp:entryPointDocument href="http://example.invalid/bench/entry.xsd"/></tp:entryPoint></tp:entryPoints></tp:taxonomyPackage>""");
            AddEntry(archive, "bench-pkg/META-INF/catalog.xml", """<catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog"><rewriteURI uriStartString="http://example.invalid/bench/" rewritePrefix="../tax/"/></catalog>""");
            AddEntry(archive, "bench-pkg/tax/entry.xsd", """<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" xmlns:link="http://www.xbrl.org/2003/linkbase" xmlns:xlink="http://www.w3.org/1999/xlink" targetNamespace="urn:bench:eg"><xs:annotation><xs:appinfo><link:linkbaseRef xlink:type="simple" xlink:href="def.xml"/></xs:appinfo></xs:annotation><xs:element name="Revenue" id="eg_Revenue"/></xs:schema>""");
            AddEntry(archive, "bench-pkg/tax/def.xml", """<link:linkbase xmlns:link="http://www.xbrl.org/2003/linkbase" xmlns:xlink="http://www.w3.org/1999/xlink"><link:definitionLink xlink:type="extended"><link:loc xlink:type="locator" xlink:href="entry.xsd#eg_Revenue" xlink:label="r"/></link:definitionLink></link:linkbase>""");
        }
        return ms.ToArray();
    }

    private static void AddEntry(ZipArchive archive, string name, string content)
    {
        ZipArchiveEntry entry = archive.CreateEntry(name, CompressionLevel.Fastest);
        using Stream s = entry.Open();
        s.Write(Encoding.UTF8.GetBytes(content));
    }

    private static int CountXbrlFactsWithSystemXmlReader(byte[] utf8)
    {
        using var ms = new MemoryStream(utf8, writable: false);
        using var reader = System.Xml.XmlReader.Create(ms, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        int count = 0;
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && reader.Depth == 1 && string.Equals(reader.LocalName, "Revenue", StringComparison.Ordinal))
                count++;
        }
        return count;
    }

    private static int CountXbrlFactsWithSystemXmlDocument(byte[] utf8)
    {
        var doc = new System.Xml.XmlDocument { XmlResolver = null };
        using var ms = new MemoryStream(utf8, writable: false);
        doc.Load(ms);
        return doc.DocumentElement!.GetElementsByTagName("Revenue", "urn:stx:eg").Count;
    }

    private static int CountIxbrlFactsWithSystemXmlReader(byte[] utf8)
    {
        using var ms = new MemoryStream(utf8, writable: false);
        using var reader = System.Xml.XmlReader.Create(ms, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        int count = 0;
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && string.Equals(reader.LocalName, "nonFraction", StringComparison.Ordinal))
                count++;
        }
        return count;
    }

    private static int CountFpmlTradesWithSystemXmlReader(byte[] utf8)
    {
        using var ms = new MemoryStream(utf8, writable: false);
        using var reader = System.Xml.XmlReader.Create(ms, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        int count = 0;
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && string.Equals(reader.LocalName, "trade", StringComparison.Ordinal))
                count++;
        }
        return count;
    }

    private static int CountFpmlTradesWithSystemXmlDocument(byte[] utf8)
    {
        var doc = new System.Xml.XmlDocument { XmlResolver = null };
        using var ms = new MemoryStream(utf8, writable: false);
        doc.Load(ms);
        return doc.DocumentElement!.GetElementsByTagName("trade", "http://www.fpml.org/FpML-5/recordkeeping").Count;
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

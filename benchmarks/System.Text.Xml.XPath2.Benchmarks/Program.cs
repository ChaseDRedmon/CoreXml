using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Xml.Dom;
using System.Text.Xml.Schematron;
using System.Text.Xml.XPath;
using System.Text.Xml.XPath2;

namespace SystemTextXml.XPath2.Benchmarks;

internal static class Program
{
    private sealed record FixtureDoc(string Label, byte[] Utf8, XmlDocument Document, XmlXPathDocument XPathDoc, int LineCount, decimal ExpectedSum);

    private static readonly XmlXPathOptions s_xpath1BenchOptions = new() { MaxEvaluationSteps = 2_000_000 };
    private static readonly XmlXPathContext s_xpath1BenchContext = new() { Options = s_xpath1BenchOptions };
    private static readonly XmlXPath2Options s_benchOptions = new() { MaxEvaluationSteps = 2_000_000 };
    private static readonly XmlXPath2Context s_benchContext = new() { Options = s_benchOptions };
    private static readonly XmlNamespaceContext s_ns = new XmlNamespaceContext().AddNamespace("inv", "urn:bench:inv");
    private static readonly XmlXPathExpression s_xpath1Sum = XmlXPathExpression.Compile("sum(//inv:line/@amt)", s_ns, s_xpath1BenchOptions);
    private static readonly XmlXPath2Expression s_xpath2Sum = XmlXPath2Expression.Compile("round-half-to-even(sum(//inv:line/xs:decimal(@amt)), 2)", s_ns, s_benchOptions);
    private static readonly XmlXPath2Expression s_xpath2FilterRegex = XmlXPath2Expression.Compile("count(//inv:line[matches(@sku, '^SKU-[0-9]{4}$') and xs:decimal(@amt) ge 10.00])", s_ns, s_benchOptions);

    private const string SchematronXPath1Xml = """
        <schema xmlns="http://purl.oclc.org/dsdl/schematron">
          <ns prefix="inv" uri="urn:bench:inv"/>
          <pattern id="p1">
            <rule context="inv:line">
              <assert id="a1" test="number(@amt) > 0">Positive amount required.</assert>
            </rule>
          </pattern>
        </schema>
        """;

    private const string SchematronXPath2Xml = """
        <schema xmlns="http://purl.oclc.org/dsdl/schematron" queryBinding="xpath2">
          <ns prefix="inv" uri="urn:bench:inv"/>
          <pattern id="p2">
            <rule context="inv:invoice">
              <let name="tot" value="round-half-to-even(sum(inv:line/xs:decimal(@amt)), 2)"/>
              <assert id="a2" test="$tot eq xs:decimal(@expected) and (every $l in inv:line satisfies matches($l/@sku, '^SKU-[0-9]+$'))">Invoice mismatch.</assert>
            </rule>
          </pattern>
        </schema>
        """;

    private const string SchematronXPath2PerLineXml = """
        <schema xmlns="http://purl.oclc.org/dsdl/schematron" queryBinding="xpath2">
          <ns prefix="inv" uri="urn:bench:inv"/>
          <pattern id="p2-line">
            <rule context="inv:line">
              <assert id="a2-line" test="xs:decimal(@amt) gt 0">Positive amount required.</assert>
            </rule>
          </pattern>
        </schema>
        """;

    private static readonly SchematronSchema s_sch1 = SchematronSchema.Compile(SchematronXPath1Xml);
    private static readonly SchematronSchema s_sch2 = SchematronSchema.Compile(SchematronXPath2Xml, new SchematronCompilationOptions().UseXPath2(s_benchOptions));
    private static readonly SchematronSchema s_sch2PerLine = SchematronSchema.Compile(SchematronXPath2PerLineXml, new SchematronCompilationOptions().UseXPath2(s_benchOptions));
    private static readonly SchematronValidationOptions s_sch1Opts = new() { XPathOptions = s_xpath1BenchOptions, MaxXPathSteps = 5_000_000 };
    private static readonly SchematronValidationOptions s_sch2Opts = new() { MaxXPathSteps = 5_000_000 };

    private static int Main(string[] args)
    {
        bool verifyOnly = args.Length == 1 && string.Equals(args[0], "--verify", StringComparison.Ordinal);
        bool runFull = args.Length == 0 || string.Equals(args[0], "--run", StringComparison.Ordinal);
        if (!verifyOnly && !runFull)
        {
            Console.Error.WriteLine("Usage: System.Text.Xml.XPath2.Benchmarks [--verify|--run]");
            return 2;
        }

        FixtureDoc[] fixtures =
        [
            BuildFixture("4KiB", 4 * 1024),
            BuildFixture("256KiB", 256 * 1024),
            BuildFixture("5MiB", 5 * 1024 * 1024),
        ];

        try
        {
            foreach (FixtureDoc fx in fixtures)
            {
                double x1 = s_xpath1Sum.EvaluateNumber(fx.XPathDoc.RootNode, s_xpath1BenchContext);
                decimal x2 = s_xpath2Sum.EvaluateDecimal(fx.XPathDoc.RootNode, s_benchContext);
                long matched = s_xpath2FilterRegex.Evaluate(fx.XPathDoc.RootNode, s_benchContext)[0].AsInteger();
                SchematronReport r1 = s_sch1.Validate(fx.Document, s_sch1Opts);
                SchematronReport r2 = s_sch2.Validate(fx.Document, s_sch2Opts);
                SchematronReport r2Line = s_sch2PerLine.Validate(fx.Document, s_sch2Opts);

                if (Math.Abs(x1 - (double)fx.ExpectedSum) > 0.01)
                    throw new InvalidOperationException($"{fx.Label}: XPath1 sum mismatch {x1} vs {fx.ExpectedSum}");
                if (x2 != fx.ExpectedSum)
                    throw new InvalidOperationException($"{fx.Label}: XPath2 sum mismatch {x2} vs {fx.ExpectedSum}");
                if (!r1.IsValid || !r2.IsValid || !r2Line.IsValid || r2Line.RulesEvaluated != r1.RulesEvaluated)
                    throw new InvalidOperationException($"{fx.Label}: Schematron validation failed (r1={r1.IsValid}, r2={r2.IsValid}, r2Line={r2Line.IsValid}, r1Rules={r1.RulesEvaluated}, r2LineRules={r2Line.RulesEvaluated})");

                Console.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"VERIFY {fx.Label} bytes={fx.Utf8.Length} lines={fx.LineCount} sum={x2:F2} regexMatches={matched} sch1Rules={r1.RulesEvaluated} sch2Rules={r2.RulesEvaluated} sch2LineRules={r2Line.RulesEvaluated}"));
            }

            if (verifyOnly)
                return 0;

            Console.WriteLine($"RUNTIME {Environment.Version} OS={Environment.OSVersion}");
            Console.WriteLine("# Note: peak_rss_mb reports cumulative process-wide Process.PeakWorkingSet64.");
            Console.WriteLine("doc,bench,ops_per_s,docs_per_s,p50_ms,p95_ms,alloc_B_per_op,gen0,gen1,gen2,peak_rss_mb");

            foreach (FixtureDoc fx in fixtures)
            {
                int iters = fx.Utf8.Length < 16 * 1024 ? 500 : fx.Utf8.Length < 1024 * 1024 ? 40 : 5;
                RunScenario(fx, "xpath1_sum", iters, f => s_xpath1Sum.EvaluateNumber(f.XPathDoc.RootNode, s_xpath1BenchContext));
                RunScenario(fx, "xpath2_decimal_sum", iters, f => s_xpath2Sum.EvaluateDecimal(f.XPathDoc.RootNode, s_benchContext));
                RunScenario(fx, "xpath2_regex_filter", iters, f => s_xpath2FilterRegex.Evaluate(f.XPathDoc.RootNode, s_benchContext));
                RunScenario(fx, "schematron_xpath1", Math.Max(3, iters / 2), f => s_sch1.Validate(f.Document, s_sch1Opts));
                RunScenario(fx, "schematron_xpath2_per_line", Math.Max(3, iters / 2), f => s_sch2PerLine.Validate(f.Document, s_sch2Opts));
                RunScenario(fx, "schematron_xpath2", Math.Max(3, iters / 2), f => s_sch2.Validate(f.Document, s_sch2Opts));
            }
            return 0;
        }
        finally
        {
            foreach (FixtureDoc fx in fixtures)
                fx.Document.Dispose();
        }
    }

    private static void RunScenario<T>(FixtureDoc fx, string name, int iterations, Func<FixtureDoc, T> action)
    {
        // Warmup
        _ = action(fx);
        _ = action(fx);

        const int trials = 3;
        var opsPerSec = new double[trials];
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
                _ = action(fx);
                long opEnd = Stopwatch.GetTimestamp();
                latencies[i] = Stopwatch.GetElapsedTime(opStart, opEnd).TotalMilliseconds;
            }

            double totalSec = Stopwatch.GetElapsedTime(trialStart).TotalSeconds;
            long allocDelta = GC.GetTotalAllocatedBytes(precise: true) - allocStart;

            Array.Sort(latencies);
            opsPerSec[t] = iterations / totalSec;
            p50Ms[t] = Percentile(latencies, 0.50);
            p95Ms[t] = Percentile(latencies, 0.95);
            allocPerOp[t] = (double)allocDelta / iterations;
            gen0Arr[t] = GC.CollectionCount(0) - g0;
            gen1Arr[t] = GC.CollectionCount(1) - g1;
            gen2Arr[t] = GC.CollectionCount(2) - g2;
        }

        double peakRssMb = Process.GetCurrentProcess().PeakWorkingSet64 / (1024.0 * 1024.0);
        double medOps = Median(opsPerSec);
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"{fx.Label},{name},{medOps:F2},{medOps:F2},{Median(p50Ms):F4},{Median(p95Ms):F4},{Median(allocPerOp):F0},{MedianInt(gen0Arr)},{MedianInt(gen1Arr)},{MedianInt(gen2Arr)},{peakRssMb:F1}"));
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

    private static FixtureDoc BuildFixture(string label, int targetBytes)
    {
        var body = new StringBuilder(targetBytes + 256);
        int lineCount = 0;
        decimal total = 0m;
        while (body.Length + 128 < targetBytes)
        {
            lineCount++;
            decimal amt = 1.00m + ((lineCount % 97) * 0.25m);
            total += amt;
            body.Append(CultureInfo.InvariantCulture, $"<inv:line sku=\"SKU-{lineCount:D4}\" currency=\"EUR\" unit=\"EA\" desc=\"Synthetic invoice line item\" amt=\"{amt:F2}\">Item {lineCount}</inv:line>\n");
        }
        decimal expected = Math.Round(total, 2, MidpointRounding.ToEven);
        string xml = $"<inv:invoice xmlns:inv=\"urn:bench:inv\" expected=\"{expected.ToString("F2", CultureInfo.InvariantCulture)}\">\n{body}</inv:invoice>";
        byte[] utf8 = Encoding.UTF8.GetBytes(xml);
        XmlDocument doc = XmlDocument.Parse(utf8);
        XmlXPathDocument xdoc = XmlXPathDocument.Create(doc);
        return new FixtureDoc(label, utf8, doc, xdoc, lineCount, expected);
    }
}

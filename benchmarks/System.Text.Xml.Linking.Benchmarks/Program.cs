using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Dom;
using System.Text.Xml.Linking;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using BclXmlDocument = System.Xml.XmlDocument;
using BclXmlNamespaceManager = System.Xml.XmlNamespaceManager;
using BclXmlNode = System.Xml.XmlNode;
using StxXmlDocument = System.Text.Xml.Dom.XmlDocument;

namespace SystemTextXml.Linking.Benchmarks;

public static class Program
{
    private static readonly int[] s_entryCounts = [1_000, 10_000, 100_000];

    public static int Main(string[] args)
    {
        if (args.Length == 0 || string.Equals(args[0], "--verify", StringComparison.Ordinal))
        {
            return RunVerify();
        }
        if (string.Equals(args[0], "--run", StringComparison.Ordinal))
        {
            RunSummary();
            return 0;
        }
        if (string.Equals(args[0], "--parse-only", StringComparison.Ordinal))
        {
            RunParseOnly();
            return 0;
        }
        if (string.Equals(args[0], "--bdn", StringComparison.Ordinal))
        {
            BenchmarkRunner.Run<LinkingBenchmarks>(args: args[1..]);
            return 0;
        }

        Console.Error.WriteLine("Usage: [--verify | --run | --parse-only | --bdn [bdn-args...]]");
        return 1;
    }

    private static void RunParseOnly()
    {
        Console.WriteLine("| Benchmark | Entries | ops/s | MiB/s | p50 (ms) | p95 (ms) | B/op | Gen0/1/2 | Peak RSS (MiB) |");
        Console.WriteLine("| --- | ---: | ---: | ---: | ---: | ---: | ---: | --- | ---: |");
        const int n = 100_000;
        LinkingCorpus corpus = LinkingCorpus.Create(n);
        // Allow Tier 1 + PGO to stabilize before measuring.
        for (int w = 0; w < 5; w++)
            _ = LinkingWorkload.RunStxParseUtf8(corpus);
        MeasureRow("STX XLinkGraph.Parse(utf8) [isolated]", n, corpus.Utf8Xml.Length, 10, () => LinkingWorkload.RunStxParseUtf8(corpus));
    }

    private static int RunVerify()
    {
        foreach (int n in s_entryCounts)
        {
            LinkingCorpus corpus = LinkingCorpus.Create(n);
            int stxHits = LinkingWorkload.RunStx(corpus);
            int streamCount = LinkingWorkload.RunStxParseUtf8(corpus);
            int bclHits = LinkingWorkload.RunBcl(corpus);
            if (stxHits != corpus.ProbeIds.Length || bclHits != corpus.ProbeIds.Length || streamCount != n)
            {
                Console.Error.WriteLine($"FAIL n={n}: stx={stxHits} stream={streamCount} bcl={bclHits} expected={corpus.ProbeIds.Length}");
                return 1;
            }
            Console.WriteLine($"OK n={n} bytes={corpus.Utf8Xml.Length} probes={stxHits} streamLinks={streamCount}");
        }
        return 0;
    }

    private static void RunSummary()
    {
        Console.WriteLine("| Benchmark | Entries | ops/s | MiB/s | p50 (ms) | p95 (ms) | B/op | Gen0/1/2 | Peak RSS (MiB) |");
        Console.WriteLine("| --- | ---: | ---: | ---: | ---: | ---: | ---: | --- | ---: |");

        foreach (int n in s_entryCounts)
        {
            LinkingCorpus corpus = LinkingCorpus.Create(n);
            int iterations = n switch
            {
                1_000 => 20,
                10_000 => 6,
                _ => 3,
            };
            int bclIterations = n >= 100_000 ? 1 : iterations;

            MeasureRow("STX XLinkGraph.Parse(utf8)", n, corpus.Utf8Xml.Length, iterations, () => LinkingWorkload.RunStxParseUtf8(corpus));
            MeasureRow("STX XLinkGraph+IdIndex+Resolve", n, corpus.Utf8Xml.Length, iterations, () => LinkingWorkload.RunStx(corpus));
            MeasureRow("BCL XmlDocument+SelectSingleNode", n, corpus.Utf8Xml.Length, bclIterations, () => LinkingWorkload.RunBcl(corpus));
        }
    }

    private static void MeasureRow(string name, int entries, int bytes, int iterations, Func<int> action)
    {
        // Warmup
        _ = action();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        int gen0Before = GC.CollectionCount(0);
        int gen1Before = GC.CollectionCount(1);
        int gen2Before = GC.CollectionCount(2);
        long allocBefore = GC.GetTotalAllocatedBytes(precise: true);

        double[] samplesMs = new double[iterations];
        double totalSeconds = 0;
        for (int i = 0; i < iterations; i++)
        {
            long t0 = Stopwatch.GetTimestamp();
            int hits = action();
            double elapsedSec = Stopwatch.GetElapsedTime(t0).TotalSeconds;
            if (hits == 0)
                throw new InvalidOperationException("Unexpected zero hits.");
            samplesMs[i] = elapsedSec * 1000.0;
            totalSeconds += elapsedSec;
        }

        long allocAfter = GC.GetTotalAllocatedBytes(precise: true);
        int gen0 = GC.CollectionCount(0) - gen0Before;
        int gen1 = GC.CollectionCount(1) - gen1Before;
        int gen2 = GC.CollectionCount(2) - gen2Before;

        Array.Sort(samplesMs);
        double p50 = Percentile(samplesMs, 0.50);
        double p95 = Percentile(samplesMs, 0.95);
        double opsPerSec = iterations / totalSeconds;
        double mibPerSec = (bytes * (double)iterations) / (1024.0 * 1024.0) / totalSeconds;
        double bytesPerOp = (allocAfter - allocBefore) / (double)iterations;
        double peakRssMiB = Process.GetCurrentProcess().WorkingSet64 / (1024.0 * 1024.0);

        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"| {name} | {entries:N0} | {opsPerSec:N2} | {mibPerSec:N2} | {p50:N3} | {p95:N3} | {bytesPerOp:N0} | {gen0}/{gen1}/{gen2} | {peakRssMiB:N1} |"));
    }

    private static double Percentile(double[] sorted, double p)
    {
        if (sorted.Length == 1)
            return sorted[0];
        double rank = p * (sorted.Length - 1);
        int lo = (int)Math.Floor(rank);
        int hi = Math.Min(lo + 1, sorted.Length - 1);
        double frac = rank - lo;
        return sorted[lo] + (sorted[hi] - sorted[lo]) * frac;
    }
}

internal sealed class LinkingCorpus
{
    public const string GmlNamespace = "http://www.opengis.net/gml/3.2";
    public const string XLinkNamespace = "http://www.w3.org/1999/xlink";

    public static readonly XmlLinkOptions LinkOptions = new()
    {
        MaxGraphNodes = 512_000,
        MaxArcs = 256_000,
        MaxDocumentBytes = 64 * 1024 * 1024,
        CustomIdAttributes = [XmlExpandedName.Get("id", GmlNamespace)],
    };

    public byte[] Utf8Xml { get; }
    public string[] ProbeIds { get; }
    public int EntryCount { get; }

    private LinkingCorpus(byte[] utf8Xml, string[] probeIds, int entryCount)
    {
        Utf8Xml = utf8Xml;
        ProbeIds = probeIds;
        EntryCount = entryCount;
    }

    public static LinkingCorpus Create(int entryCount)
    {
        var sb = new StringBuilder(entryCount * 112);
        sb.Append("<Catalog xmlns:xlink=\"");
        sb.Append(XLinkNamespace);
        sb.Append("\" xmlns:gml=\"");
        sb.Append(GmlNamespace);
        sb.Append("\">");
        for (int i = 0; i < entryCount; i++)
        {
            if ((i & 1) == 0)
            {
                sb.Append("<Target xml:id=\"id-");
                sb.Append(i);
                sb.Append("\"/>");
            }
            else
            {
                sb.Append("<Target gml:id=\"id-");
                sb.Append(i);
                sb.Append("\"/>");
            }

            sb.Append("<Ref xlink:type=\"simple\" xlink:href=\"#id-");
            sb.Append(i);
            sb.Append("\"/>");
        }
        sb.Append("</Catalog>");

        byte[] utf8 = Encoding.UTF8.GetBytes(sb.ToString());
        const int probeCount = 16;
        string[] probes = new string[probeCount];
        for (int p = 0; p < probeCount; p++)
        {
            int idx = (int)(((long)p * (entryCount - 1)) / (probeCount - 1));
            probes[p] = $"id-{idx}";
        }

        return new LinkingCorpus(utf8, probes, entryCount);
    }
}

internal static class LinkingWorkload
{
    public static int RunStxParseUtf8(LinkingCorpus corpus)
    {
        XLinkGraph graph = XLinkGraph.Parse(corpus.Utf8Xml, LinkingCorpus.LinkOptions);
        return graph.SimpleLinks.Count;
    }

    public static int RunStx(LinkingCorpus corpus)
    {
        using StxXmlDocument doc = StxXmlDocument.Parse(
            corpus.Utf8Xml,
            new XmlDocumentOptions { MaxDocumentBytes = 64 * 1024 * 1024 });
        XLinkGraph graph = XLinkGraph.Parse(doc, LinkingCorpus.LinkOptions);
        XmlFragmentResolver resolver = XmlFragmentResolver.BuildIdIndex(doc, LinkingCorpus.LinkOptions);

        int hits = 0;
        for (int i = 0; i < corpus.ProbeIds.Length; i++)
        {
            if (resolver.TryResolve("#" + corpus.ProbeIds[i], out _))
                hits++;
        }
        return hits + (graph.SimpleLinks.Count > 0 ? 0 : -1);
    }

    public static int RunBcl(LinkingCorpus corpus)
    {
        var doc = new BclXmlDocument();
        using (var ms = new MemoryStream(corpus.Utf8Xml, writable: false))
            doc.Load(ms);

        var ns = new BclXmlNamespaceManager(doc.NameTable);
        ns.AddNamespace("xml", "http://www.w3.org/XML/1998/namespace");
        ns.AddNamespace("gml", LinkingCorpus.GmlNamespace);
        ns.AddNamespace("xlink", LinkingCorpus.XLinkNamespace);

        int hits = 0;
        for (int i = 0; i < corpus.ProbeIds.Length; i++)
        {
            string id = corpus.ProbeIds[i];
            BclXmlNode? node = doc.SelectSingleNode($"//*[@xml:id='{id}' or @gml:id='{id}']", ns);
            if (node is not null)
                hits++;
        }
        return hits;
    }
}

[MemoryDiagnoser]
public class LinkingBenchmarks
{
    private LinkingCorpus _corpus = null!;

    [Params(1_000, 10_000, 100_000)]
    public int EntryCount { get; set; }

    [GlobalSetup]
    public void Setup() => _corpus = LinkingCorpus.Create(EntryCount);

    [Benchmark(Description = "STX XLinkGraph + XmlFragmentResolver")]
    public int StxLinkAndResolve() => LinkingWorkload.RunStx(_corpus);

    [Benchmark(Baseline = true, Description = "BCL XmlDocument + SelectSingleNode")]
    public int BclLoadAndXPath() => LinkingWorkload.RunBcl(_corpus);
}

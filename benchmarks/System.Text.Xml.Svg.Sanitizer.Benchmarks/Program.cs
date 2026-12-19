using System.Buffers;
using System.Collections.Frozen;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Xml.Svg.Sanitizer;
using System.Xml;
using System.Xml.Linq;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;

namespace SystemTextXml.Svg.Sanitizer.Benchmarks;

internal static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length > 0 && string.Equals(args[0], "--bdn", StringComparison.Ordinal))
        {
            BenchmarkRunner.Run<SvgSanitizerBenchmarks>(args: args[1..]);
            return 0;
        }

        if (args.Length > 0 && string.Equals(args[0], "--verify", StringComparison.Ordinal))
        {
            return RunVerify();
        }

        return RunQuickTable();
    }

    private static int RunVerify()
    {
        var fixtures = SvgBenchmarkFixtures.CreateAll();
        var sanitizer = new SvgSanitizer();

        foreach (var (name, utf8) in fixtures)
        {
            byte[] stxOut = sanitizer.Sanitize(utf8, out SvgSanitizationReport report);
            byte[] xdocOut = SvgDomBaselines.ScrubXDocument(utf8);
            byte[] xmlDocOut = SvgDomBaselines.ScrubXmlDocument(utf8);

            if (stxOut.Length == 0 || xdocOut.Length == 0 || xmlDocOut.Length == 0)
                throw new InvalidOperationException($"Empty sanitized output for fixture {name}.");

            AssertNoDangerousTokens(name, "SvgSanitizer", stxOut);
            AssertNoDangerousTokens(name, "XDocument", xdocOut);
            AssertNoDangerousTokens(name, "XmlDocument", xmlDocOut);

            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"VERIFY OK {name}: in={utf8.Length}B stx={stxOut.Length}B xdoc={xdocOut.Length}B xmldoc={xmlDocOut.Length}B strippedElem={report.StrippedElementCount} strippedAttr={report.StrippedAttributeCount}"));
        }

        return 0;
    }

    private static void AssertNoDangerousTokens(string fixture, string engine, byte[] output)
    {
        string text = Encoding.UTF8.GetString(output);
        if (text.Contains("<script", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("onclick=", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("javascript:", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Unsafe token survived in {fixture} ({engine}).");
        }
    }

    private static int RunQuickTable()
    {
        var fixtures = SvgBenchmarkFixtures.CreateAll();
        var sanitizer = new SvgSanitizer();
        var outputBuf = new ArrayBufferWriter<byte>(2 * 1024 * 1024);

        Console.WriteLine("| Fixture | Size | Engine | MiB/s | p50 (ms) | p95 (ms) | B/op | Gen0 | Gen1 | Gen2 | Peak RSS (MiB) |");
        Console.WriteLine("| --- | ---: | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |");

        foreach (var (name, utf8) in fixtures)
        {
            int iterations = utf8.Length < 10_000 ? 100 : (utf8.Length < 500_000 ? 20 : 8);

            Measure(name, utf8, "SvgSanitizer", iterations, () =>
            {
                outputBuf.ResetWrittenCount();
                sanitizer.Sanitize(utf8, outputBuf, out _);
            });

            Measure(name, utf8, "XDocument", iterations, () =>
            {
                _ = SvgDomBaselines.ScrubXDocument(utf8);
            });

            Measure(name, utf8, "XmlDocument", iterations, () =>
            {
                _ = SvgDomBaselines.ScrubXmlDocument(utf8);
            });
        }

        return 0;
    }

    private static void Measure(string fixture, byte[] utf8, string engine, int iterations, Action action)
    {
        // Warmup long enough (iteration and elapsed-time floors) for Tier-1 Dynamic PGO promotion.
        const int MinWarmupIterations = 20;
        const double MinWarmupMs = 300.0;
        long warmupStart = Stopwatch.GetTimestamp();
        int warmupIterations = 0;
        while (warmupIterations < MinWarmupIterations || Stopwatch.GetElapsedTime(warmupStart).TotalMilliseconds < MinWarmupMs)
        {
            action();
            warmupIterations++;
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        int gen0Before = GC.CollectionCount(0);
        int gen1Before = GC.CollectionCount(1);
        int gen2Before = GC.CollectionCount(2);
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();

        double[] samplesMs = new double[iterations];
        double totalMs = 0;

        for (int i = 0; i < iterations; i++)
        {
            long t0 = Stopwatch.GetTimestamp();
            action();
            double ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            samplesMs[i] = ms;
            totalMs += ms;
        }

        long allocBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        int gen0 = GC.CollectionCount(0) - gen0Before;
        int gen1 = GC.CollectionCount(1) - gen1Before;
        int gen2 = GC.CollectionCount(2) - gen2Before;

        Array.Sort(samplesMs);
        double p50 = samplesMs[samplesMs.Length / 2];
        double p95 = samplesMs[Math.Min(samplesMs.Length - 1, (int)(samplesMs.Length * 0.95))];
        double meanSec = (totalMs / iterations) / 1000.0;
        double mibPerSec = (utf8.Length / (1024.0 * 1024.0)) / Math.Max(meanSec, 1e-9);
        double bytesPerOp = (double)allocBytes / iterations;
        double peakRssMib = Process.GetCurrentProcess().PeakWorkingSet64 / (1024.0 * 1024.0);

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"| {fixture} | {utf8.Length / 1024.0:F1} KiB | {engine} | {mibPerSec:F1} | {p50:F3} | {p95:F3} | {bytesPerOp:F0} | {gen0} | {gen1} | {gen2} | {peakRssMib:F1} |"));
    }
}

[MemoryDiagnoser]
public class SvgSanitizerBenchmarks
{
    private readonly SvgSanitizer _sanitizer = new();
    private readonly ArrayBufferWriter<byte> _output = new(2 * 1024 * 1024);
    private byte[] _payload = [];

    [Params("icon-2k", "chart-256k", "use-css-1m")]
    public string Fixture { get; set; } = "icon-2k";

    [GlobalSetup]
    public void Setup()
    {
        foreach (var (name, utf8) in SvgBenchmarkFixtures.CreateAll())
        {
            if (string.Equals(name, Fixture, StringComparison.Ordinal))
            {
                _payload = utf8;
                return;
            }
        }
        throw new InvalidOperationException($"Unknown fixture {Fixture}.");
    }

    [Benchmark(Baseline = true)]
    public int SvgSanitizerUtf8()
    {
        _output.ResetWrittenCount();
        _sanitizer.Sanitize(_payload, _output, out _);
        return _output.WrittenCount;
    }

    [Benchmark]
    public int XDocumentDomScrub() => SvgDomBaselines.ScrubXDocument(_payload).Length;

    [Benchmark]
    public int XmlDocumentDomScrub() => SvgDomBaselines.ScrubXmlDocument(_payload).Length;
}

internal static class SvgBenchmarkFixtures
{
    public static (string Name, byte[] Utf8)[] CreateAll() =>
    [
        ("icon-2k", Encoding.UTF8.GetBytes(BuildIcon2KiB())),
        ("chart-256k", Encoding.UTF8.GetBytes(BuildChart256KiB())),
        ("use-css-1m", Encoding.UTF8.GetBytes(BuildUseAndCss1MiB())),
    ];

    private static string BuildIcon2KiB()
    {
        var sb = new StringBuilder(2400);
        sb.Append("""<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" viewBox="0 0 64 64" width="64" height="64">""");
        sb.Append("""<defs><linearGradient id="g0" x1="0%" y1="0%" x2="100%" y2="100%"><stop offset="0%" stop-color="#0af"/><stop offset="100%" stop-color="#036"/></linearGradient><circle id="dot" r="2"/></defs>""");
        sb.Append("""<script>alert(1)</script>""");
        for (int i = 0; i < 16; i++)
        {
            sb.Append(CultureInfo.InvariantCulture,
                $"<path d=\"M{i} {i} L{i + 12} {i + 4} L{i + 6} {i + 18} Z\" fill=\"url(#g0)\" stroke=\"#123\" stroke-width=\"1\" opacity=\"0.85\"/>");
        }
        sb.Append("""<use xlink:href="#dot" x="10" y="10" onclick="evil()"/>""");
        sb.Append("""<circle cx="32" cy="32" r="20" fill="none" stroke="#fff" stroke-width="2" style="opacity:0.9;fill:none"/>""");
        sb.Append("</svg>");
        return sb.ToString();
    }

    private static string BuildChart256KiB()
    {
        var sb = new StringBuilder(270_000);
        sb.Append("""<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1200 600">""");
        sb.Append("""<style>.bar{fill:#2b6cb0;stroke:#1a365d;stroke-width:0.5}.lbl{font-size:10px;fill:#333}</style>""");
        sb.Append("""<defs><clipPath id="cp"><rect x="0" y="0" width="1200" height="600"/></clipPath></defs>""");
        sb.Append("""<g clip-path="url(#cp)">""");
        int i = 0;
        while (sb.Length < 261_800)
        {
            int x = (i * 7) % 1180;
            int h = 20 + ((i * 17) % 500);
            sb.Append(CultureInfo.InvariantCulture,
                $"<rect class=\"bar\" x=\"{x}\" y=\"{600 - h}\" width=\"5\" height=\"{h}\" fill=\"#2b6cb0\" opacity=\"0.9\" style=\"stroke-width:1;fill:#2b6cb0\"/>");
            if ((i & 31) == 0)
                sb.Append("""<script>void(0)</script>""");
            i++;
        }
        sb.Append("</g></svg>");
        return sb.ToString();
    }

    private static string BuildUseAndCss1MiB()
    {
        var sb = new StringBuilder(1_060_000);
        sb.Append("""<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" viewBox="0 0 2000 2000">""");
        sb.Append("""<style>""");
        for (int c = 0; c < 400; c++)
        {
            sb.Append(CultureInfo.InvariantCulture,
                $".c{c}{{fill:#{(c * 37 % 0xFFFFFF):x6};stroke:#{(c * 91 % 0xFFFFFF):x6};stroke-width:1;opacity:0.8}}");
        }
        sb.Append("</style>");
        sb.Append("""<defs>""");
        for (int s = 0; s < 50; s++)
        {
            sb.Append(CultureInfo.InvariantCulture,
                $"<symbol id=\"s{s}\" viewBox=\"0 0 20 20\"><path d=\"M0 0 L20 10 L10 20 Z\" class=\"c{s}\"/></symbol>");
        }
        sb.Append("</defs><g>");
        // Emit 512 <use> instances (safely within default MaxExpandedUseInstances=1024).
        for (int u = 0; u < 512; u++)
        {
            sb.Append(CultureInfo.InvariantCulture,
                $"<use xlink:href=\"#s{u % 50}\" x=\"{(u * 13) % 1980}\" y=\"{(u * 29) % 1980}\" class=\"c{u % 400}\"/>");
        }
        int p = 0;
        while (sb.Length < 1_048_000)
        {
            sb.Append(CultureInfo.InvariantCulture,
                $"<path d=\"M{p % 1000} {(p * 3) % 1000} L{(p + 10) % 1000} {(p + 20) % 1000}\" class=\"c{p % 400}\" style=\"fill:none;stroke:#333;stroke-width:1;opacity:0.75\"/>");
            p++;
        }
        sb.Append("</g></svg>");
        return sb.ToString();
    }
}

internal static class SvgDomBaselines
{
    private static readonly FrozenSet<string> s_allowedElements = SvgSanitizerOptions.CreateDefaultAllowedElements().ToFrozenSet(StringComparer.Ordinal);
    private static readonly FrozenSet<string> s_allowedAttributes = SvgSanitizerOptions.CreateDefaultAllowedAttributes().ToFrozenSet(StringComparer.Ordinal);
    private static readonly XmlReaderSettings s_readerSettings = new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };

    public static byte[] ScrubXDocument(byte[] utf8)
    {
        XDocument doc;
        using (var ms = new MemoryStream(utf8, writable: false))
        using (var reader = XmlReader.Create(ms, s_readerSettings))
        {
            doc = XDocument.Load(reader);
        }

        if (doc.Root is null || !string.Equals(doc.Root.Name.LocalName, "svg", StringComparison.Ordinal))
            throw new InvalidOperationException("Non-SVG root.");

        var toRemove = new List<XElement>();
        foreach (XElement elem in doc.Descendants())
        {
            if (!s_allowedElements.Contains(elem.Name.LocalName))
            {
                toRemove.Add(elem);
                continue;
            }

            List<XAttribute>? badAttrs = null;
            foreach (XAttribute attr in elem.Attributes())
            {
                if (attr.IsNamespaceDeclaration)
                    continue;
                string name = attr.Name.LocalName;
                if (name.StartsWith("on", StringComparison.OrdinalIgnoreCase) ||
                    (!s_allowedAttributes.Contains(name) && !string.Equals(attr.Name.NamespaceName, "http://www.w3.org/1999/xlink", StringComparison.Ordinal)) ||
                    (string.Equals(name, "href", StringComparison.Ordinal) && !attr.Value.StartsWith('#')))
                {
                    badAttrs ??= [];
                    badAttrs.Add(attr);
                }
            }

            if (badAttrs is not null)
            {
                for (int i = 0; i < badAttrs.Count; i++)
                    badAttrs[i].Remove();
            }
        }

        for (int i = 0; i < toRemove.Count; i++)
            toRemove[i].Remove();

        using var outMs = new MemoryStream(utf8.Length);
        using (var writer = XmlWriter.Create(outMs, new XmlWriterSettings { Encoding = Encoding.UTF8, OmitXmlDeclaration = true }))
        {
            doc.Save(writer);
        }
        return outMs.ToArray();
    }

    public static byte[] ScrubXmlDocument(byte[] utf8)
    {
        var doc = new XmlDocument { XmlResolver = null };
        using (var ms = new MemoryStream(utf8, writable: false))
        using (var reader = XmlReader.Create(ms, s_readerSettings))
        {
            doc.Load(reader);
        }

        if (doc.DocumentElement is null || !string.Equals(doc.DocumentElement.LocalName, "svg", StringComparison.Ordinal))
            throw new InvalidOperationException("Non-SVG root.");

        ScrubXmlNode(doc.DocumentElement);

        using var outMs = new MemoryStream(utf8.Length);
        using (var writer = XmlWriter.Create(outMs, new XmlWriterSettings { Encoding = Encoding.UTF8, OmitXmlDeclaration = true }))
        {
            doc.Save(writer);
        }
        return outMs.ToArray();
    }

    private static void ScrubXmlNode(XmlElement elem)
    {
        if (elem.Attributes is not null)
        {
            for (int i = elem.Attributes.Count - 1; i >= 0; i--)
            {
                XmlAttribute attr = elem.Attributes[i];
                if (attr.Name.StartsWith("xmlns", StringComparison.Ordinal))
                    continue;
                string name = attr.LocalName;
                if (name.StartsWith("on", StringComparison.OrdinalIgnoreCase) ||
                    (!s_allowedAttributes.Contains(name) && !string.Equals(attr.NamespaceURI, "http://www.w3.org/1999/xlink", StringComparison.Ordinal)) ||
                    (string.Equals(name, "href", StringComparison.Ordinal) && !attr.Value.StartsWith('#')))
                {
                    elem.Attributes.RemoveAt(i);
                }
            }
        }

        for (int i = elem.ChildNodes.Count - 1; i >= 0; i--)
        {
            XmlNode? child = elem.ChildNodes[i];
            if (child is XmlElement childElem)
            {
                if (!s_allowedElements.Contains(childElem.LocalName))
                    elem.RemoveChild(childElem);
                else
                    ScrubXmlNode(childElem);
            }
            else if (child is XmlComment or XmlProcessingInstruction)
            {
                elem.RemoveChild(child);
            }
        }
    }
}

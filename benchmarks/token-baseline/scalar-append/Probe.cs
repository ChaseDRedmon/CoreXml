// Standalone source probe: compile optimized against framework references and the exact
// shipping System.Text.Xml.dll, never project references/packages. No SDK run by author.
// CLI: Probe.dll ascii|bmp|supplementary|mixed (ONE case per fresh process).
// PREDECLARED allocation target, not a measured claim: after/before MedianBytes <= .75
// for BOTH bmp and supplementary, and <= 1.00 for ascii. Mixed is diagnostic.
// Coordinator: retain raw JSON/stdout/stderr/exits from THREE fresh processes PER SIDE
// PER CASE, alternating before/after, after/before, before/after. Compare the median
// of the three process medians; retain every trial, including noisy/contradictory ones.
// Identical probe source, compiler/flags, references, runtime, host and GC settings on
// both sides; authenticate their hashes externally. No calibration or performance gate.
// Report timing, but make NO performance claim if replicates are noisy/contradictory.
// This measures fresh-reader + single-final-Feed documents, not isolated private Append.
// Use an external hard timeout; never reuse/overwrite a completed evidence directory.

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Xml;
using Kind = System.Text.Xml.Utf8XmlReader.TokenKind;
using Token = System.Text.Xml.Utf8XmlReader.Token;

internal static class Probe
{
    private const int WarmupBatches = 7, Batches = 9, Documents = 64;
    private sealed record Trial(int Batch, int Count, long Ticks, long AllocatedBytes,
        long ConsumedBytes, long TokenCount, int Gen0, int Gen1, int Gen2);

    public static void Main(string[] args)
    {
        if (args.Length != 1 || args[0] is not ("ascii" or "bmp" or "supplementary" or "mixed"))
            throw new ArgumentException("Use: Probe.dll ascii|bmp|supplementary|mixed");
#if DEBUG
        throw new InvalidOperationException("Compile optimized without DEBUG.");
#endif
        bool mixed = args[0] == "mixed";
        // Literal blocks and independently declared token expectations; never ask the
        // reader (or another XML parser) to generate its own oracle. BMP is > U+00FF.
        string scalar = args[0] switch
        {
            "ascii" => "a", "bmp" => "\u4E2D", "supplementary" => "\U0001F600",
            _ => "a\u4E2D\U0001F600\u03A9"
        };
        string value = string.Concat(Enumerable.Repeat(scalar, mixed ? 256 : 4096));
        string xml;
        Token[] expected;
        if (mixed)
        {
            // Four 1024-scalar payloads, plus Unicode names, PI, references and
            // literal/reference normalization controls. No namespace mode involved.
            xml = "<\u4E2D\U00010000 \u03A9=\"" + value + "\t&#x9;&amp;\">" +
                value + "\r\n&#xD;&#x1F600;&lt;<!--" + value + "--><![CDATA[" +
                value + "]]><?\u03A9 \u4E2D\U0001F600?></\u4E2D\U00010000>";
            expected = new[]
            {
                new Token(Kind.StartElement, "\u4E2D\U00010000", ""),
                new Token(Kind.Attribute, "\u03A9", value + " \t&"),
                new Token(Kind.Text, "", value + "\n\r\U0001F600<"),
                new Token(Kind.Comment, "", value),
                new Token(Kind.CData, "", value),
                new Token(Kind.ProcessingInstruction, "\u03A9", "\u4E2D\U0001F600"),
                new Token(Kind.EndElement, "\u4E2D\U00010000", "")
            };
        }
        else
        {
            xml = "<r>" + value + "</r>";
            expected = new[] { new Token(Kind.StartElement, "r", ""),
                new Token(Kind.Text, "", value), new Token(Kind.EndElement, "r", "") };
        }
        // Private, never mutated, and reused for validation, warmup and all trials.
        byte[] wire = new UTF8Encoding(false, true).GetBytes(xml);
        void Validate()
        {
            var reader = new Utf8XmlReader(lexicalMode: mixed);
            Token[] actual = reader.Feed(wire.AsSpan(), true, out int consumed);
            if (consumed != wire.Length || !actual.SequenceEqual(expected))
                throw new InvalidOperationException("Exact token/name/value/namespace or consumed-byte mismatch.");
        }
        long Run(out long consumedTotal)
        {
            long count = 0;
            consumedTotal = 0;
            for (int i = 0; i < Documents; i++)
            {
                var reader = new Utf8XmlReader(lexicalMode: mixed);
                Token[] tokens = reader.Feed(wire.AsSpan(), true, out int consumed);
                count += tokens.Length; // Consume each operation, not merely the last result.
                consumedTotal += consumed;
            }
            return count;
        }
        void CheckCounts(long tokens, long bytes)
        {
            if (tokens != (long)Documents * expected.Length || bytes != (long)Documents * wire.Length)
                throw new InvalidOperationException("Batch count mismatch.");
        }
        Validate(); // Semantic assertions and all oracle construction are outside timing.
        long totalTokens = 0, totalBytes = 0;
        for (int i = 0; i < WarmupBatches; i++)
        {
            long count = Run(out long bytes);
            CheckCounts(count, bytes);
            totalTokens += count;
            totalBytes += bytes;
        }
        var trials = new Trial[Batches];
        for (int batch = 0; batch < Batches; batch++)
        {
            int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
            long allocation = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            long count = Run(out long bytes);
            long ticks = Stopwatch.GetTimestamp() - start;
            long allocated = GC.GetAllocatedBytesForCurrentThread() - allocation;
            CheckCounts(count, bytes);
            totalTokens += count;
            totalBytes += bytes;
            trials[batch] = new(batch, Documents, ticks, allocated, bytes, count,
                GC.CollectionCount(0) - g0, GC.CollectionCount(1) - g1, GC.CollectionCount(2) - g2);
        }
        Validate();
        string corePath = typeof(Utf8XmlReader).Assembly.Location;
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            Profile = "shipping-scalar-append-v1", Case = args[0],
            Target = "after/before B/op <=0.75 for bmp AND supplementary; <=1.00 for ascii; mixed diagnostic",
            Framework = RuntimeInformation.FrameworkDescription, OS = RuntimeInformation.OSDescription,
            Architecture = RuntimeInformation.ProcessArchitecture.ToString(), ServerGC = GCSettings.IsServerGC,
            Stopwatch.Frequency, CorePath = corePath,
            CoreSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(corePath))),
            WireBytes = wire.Length, WireSha256 = Convert.ToHexString(SHA256.HashData(wire)),
            ExpectedTokens = expected.Length, WarmupBatches, Batches, Documents,
            MedianNs = Median(trials.Select(t => t.Ticks * (1e9 / Stopwatch.Frequency) / t.Count)),
            MedianBytes = Median(trials.Select(t => t.AllocatedBytes / (double)t.Count)),
            TotalTokens = totalTokens, TotalConsumedBytes = totalBytes, Trials = trials,
            Limits = "Fixed-count warmed whole-document probe, not calibrated gate. Managed thread allocations only. External runner owns three-process alternating replication and timeout. Timing has no performance claim if noisy. No backend, conformance or AOT claim."
        }));
    }

    private static double Median(System.Collections.Generic.IEnumerable<double> samples)
    {
        double[] sorted = samples.Order().ToArray();
        return sorted[sorted.Length / 2]; // Nine measured batches.
    }
}

// Source-only shipping WriteEscaped probe. No private API, project references or packages.
// PREDECLARED TARGET (not a measured claim): after/before median ns/op <= 0.95
// for BOTH Text and Attribute on free/sparse; dense <= 1.05; no B/op increase.
// Compare median of three fresh-process medians for each case, identical runtime,
// host and fixed iteration count, alternating before/after order. Retain all raw JSON.
// Noise/contradictory replicates mean inconclusive, not permission to drop samples.
// Includes writer construction, character validation, markup and sink reset: not an
// isolated private-method microbenchmark. Namespace/lexical modes remain OFF.
//
// Coordinator-only offline compilation recipe (NOT executed by author):
// Set DOTNET to the approved dotnet executable, CSC to that SDK's Roslyn/bincore/csc.dll,
// REF to the approved net10.0 reference-pack directory, CORE to the exact shipping
// System.Text.Xml.dll for this side, SOURCE to this file, OUT to a NEW evidence dir.
// Use the SAME SOURCE SHA256, SDK/reference/runtime and flags for before and after.
// All paths must be absolute; CORE must be named System.Text.Xml.dll. No project refs.
// rtk proxy mkdir "$OUT"
// rtk proxy bash -c 'printf "%s\n" -nostdlib+ -target:exe -optimize+ -debug- -nullable:enable -warnaserror+ -deterministic+ -langversion:latest > "$1/compile.rsp"; for f in "$2"/*.dll; do printf -- "-r:\"%s\"\n" "$f"; done >> "$1/compile.rsp"; printf -- "-r:\"%s\"\n-out:\"%s/Probe.dll\"\n\"%s\"\n" "$3" "$1" "$4" >> "$1/compile.rsp"' _ "$OUT" "$REF" "$CORE" "$SOURCE"
// rtk proxy "$DOTNET" "$CSC" -noconfig @"$OUT/compile.rsp"
// rtk proxy cp "$CORE" "$OUT/System.Text.Xml.dll"
// rtk proxy bash -c 'printf "%s\n" "{\"runtimeOptions\":{\"tfm\":\"net10.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"10.0.8\"},\"rollForward\":\"Disable\"}}" > "$1/Probe.runtimeconfig.json"' _ "$OUT"
// (10.0.8 must be the coordinator-approved installed runtime; no automatic fallback.)
// rtk proxy "$DOTNET" "$OUT/Probe.dll" free Text --verify-only
// Then each of free/sparse/dense x Text/Attribute, three processes per side:
// rtk proxy timeout 130s "$DOTNET" "$OUT/Probe.dll" sparse Attribute
// Capture stdout/stderr/exit separately per invocation, never overwrite old evidence.
// Retain SHA256 of SOURCE, CORE, reference files, compiler, runtimeconfig and Probe.dll.

using System;
using System.Buffers;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Xml;

internal static class Probe
{
    private const int Warmups = 1000, Batches = 15, Iterations = 512;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private sealed record Trial(int Batch, int Count, long Ticks, long AllocatedBytes,
        int Gen0, int Gen1, int Gen2, long ConsumedBytes);

    public static void Main(string[] args)
    {
        bool verifyOnly = args.Length == 3 && args[2] == "--verify-only";
        if ((args.Length != 2 && !verifyOnly) ||
            args[0] is not ("free" or "sparse" or "dense") ||
            args[1] is not ("Text" or "Attribute"))
            throw new ArgumentException("Use: free|sparse|dense Text|Attribute [--verify-only]");
#if DEBUG
        throw new InvalidOperationException("Compile optimized without DEBUG.");
#endif
        bool attribute = args[1] == "Attribute";
        // Independent literal input/output blocks, not computed with the writer or
        // a copy of its escaping algorithm. Each case exceeds 4096 UTF-16 units;
        // supplementary scalars exercise UTF-8 encoding and 1024-unit run boundaries.
        string plain = string.Concat(Enumerable.Repeat("abcdefghijklmnopqrstuvwxyz0123456789😀Ω", 28));
        string block = args[0] switch
        {
            "free" => plain,
            "sparse" => plain + "&<>\"\r\n\t😀",
            _ => "A😀&<>\"\r\n\t"
        };
        string expectedBlock = args[0] switch
        {
            "free" => plain,
            "sparse" => plain + (attribute
                ? "&amp;&lt;&gt;&quot;&#xD;&#xA;&#x9;😀"
                : "&amp;&lt;&gt;\"&#xD;\n\t😀"),
            _ => attribute ? "A😀&amp;&lt;&gt;&quot;&#xD;&#xA;&#x9;"
                : "A😀&amp;&lt;&gt;\"&#xD;\n\t"
        };
        int repeats = (8192 + block.Length - 1) / block.Length;
        string value = string.Concat(Enumerable.Repeat(block, repeats));
        string escaped = string.Concat(Enumerable.Repeat(expectedBlock, repeats));
        byte[] expected = Utf8.GetBytes(attribute ? "<r a=\"" + escaped + "\"/>" : "<r>" + escaped + "</r>");
        var sink = new ArrayBufferWriter<byte>(expected.Length + 4096);
        var deadline = Stopwatch.StartNew();
        void CheckDeadline()
        {
            if (deadline.Elapsed.TotalSeconds > 120)
                throw new InvalidOperationException("120 second limit exceeded; no successful result.");
        }
        int Write()
        {
            // One preallocated reusable sink for validation, warmup and every batch.
            sink.ResetWrittenCount();
            var writer = new Utf8XmlWriter(sink, 1, 8, 1, expected.Length + 4096L);
            writer.StartElement("r");
            if (attribute) writer.Attribute("a", value);
            else writer.Text(value);
            writer.EndElement();
            writer.Complete();
            if (writer.BytesWritten != sink.WrittenCount)
                throw new InvalidOperationException("Writer/sink length mismatch.");
            return sink.WrittenCount;
        }
        void Validate()
        {
            Write();
            CheckWire(expected, sink.WrittenSpan);
        }
        // Oracle and deliberate mismatch control are OUTSIDE every timing interval.
        Validate();
        bool rejected = false;
        try { CheckWire(new byte[] { 1 }, new byte[] { 2 }); }
        catch (InvalidOperationException) { rejected = true; }
        if (!rejected) throw new InvalidOperationException("Mismatch control failed.");
        var trials = new Trial[verifyOnly ? 0 : Batches];
        long consumed = 0;
        if (!verifyOnly)
        {
            for (int i = 0; i < Warmups; i++) { consumed += Write(); CheckDeadline(); }
            for (int batch = 0; batch < Batches; batch++)
            {
                CheckDeadline();
                int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
                long allocation = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp(), lengths = 0;
                for (int i = 0; i < Iterations; i++)
                {
                    lengths += Write();
                    CheckDeadline();
                }
                long ticks = Stopwatch.GetTimestamp() - start;
                long bytes = GC.GetAllocatedBytesForCurrentThread() - allocation;
                consumed += lengths;
                if (lengths != (long)expected.Length * Iterations)
                    throw new InvalidOperationException("Consumed length mismatch.");
                trials[batch] = new(batch, Iterations, ticks, bytes,
                    GC.CollectionCount(0) - g0, GC.CollectionCount(1) - g1,
                    GC.CollectionCount(2) - g2, lengths);
            }
        }
        Validate();
        CheckDeadline();
        string corePath = typeof(Utf8XmlWriter).Assembly.Location;
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            Profile = "shipping-escape-scan-v1", Case = args[0], Operation = args[1],
            VerifyOnly = verifyOnly, Target = "free/sparse <=0.95 after/before; dense <=1.05; no B/op increase",
            Framework = RuntimeInformation.FrameworkDescription, OS = RuntimeInformation.OSDescription,
            Architecture = RuntimeInformation.ProcessArchitecture.ToString(), ServerGC = GCSettings.IsServerGC,
            Stopwatch.Frequency, CorePath = corePath,
            CoreSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(corePath))),
            InputUtf16Units = value.Length, InputSha256 = Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(value))),
            WireBytes = expected.Length, WireSha256 = Convert.ToHexString(SHA256.HashData(expected)),
            WarmupsPerformed = verifyOnly ? 0 : Warmups, Batches, Iterations,
            MedianNs = verifyOnly ? (double?)null : Median(trials.Select(t => t.Ticks * (1e9 / Stopwatch.Frequency) / t.Count)),
            MedianBytes = verifyOnly ? (double?)null : Median(trials.Select(t => t.AllocatedBytes / (double)t.Count)),
            ConsumedBytes = consumed, Trials = trials,
            Limits = "Fixed-count warmed end-to-end writer probe; deadline checks timed. Thread managed allocations only. No cold, namespace, lexical, stream, calibration, CPU isolation or statistical confidence claim. External runner owns three-process replication, alternating order and hard timeout."
        }, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void CheckWire(ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual)
    {
        if (!expected.SequenceEqual(actual)) throw new InvalidOperationException("Exact UTF-8 mismatch.");
    }

    private static double Median(System.Collections.Generic.IEnumerable<double> samples)
    {
        double[] sorted = samples.Order().ToArray();
        return sorted[sorted.Length / 2]; // Fifteen batches: odd count.
    }
}

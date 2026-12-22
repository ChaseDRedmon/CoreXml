using System.Buffers;
using System.Text;
using System.Text.Json;

namespace PubMedBench;

internal static class JsonReportWriter
{
    public static string FormatScanLine(
        string engine,
        string runtime,
        int tier,
        string workload,
        int threads,
        long fileBytes,
        int warmup,
        int iters,
        TimingStats stats,
        long peakRssKb,
        bool doctypePrologSkipped,
        string textBytesMode,
        ScanResult scan,
        long? decodedTextBytes)
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            WriteCommonFields(
                writer,
                engine,
                runtime,
                tier,
                workload,
                phase: "total",
                threads,
                fileBytes,
                warmup,
                iters,
                stats,
                peakRssKb,
                doctypePrologSkipped);

            writer.WriteStartObject("verify");
            writer.WriteNumber("element_count", scan.ElementCount);
            writer.WriteNumber("attribute_count", scan.AttributeCount);
            writer.WriteNumber("text_node_count", scan.TextNodeCount);
            writer.WriteNumber("total_text_bytes", scan.TotalTextBytes);
            writer.WriteNumber("non_ws_text_node_count", scan.NonWsTextNodeCount);
            writer.WriteNumber("non_ws_text_bytes", scan.NonWsTextBytes);
            writer.WriteString("text_bytes_mode", textBytesMode);
            if (decodedTextBytes is long decoded)
            {
                writer.WriteNumber("decoded_text_bytes", decoded);
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public static string FormatQ1Line(
        string engine,
        string runtime,
        int tier,
        int threads,
        long fileBytes,
        int warmup,
        int iters,
        TimingStats stats,
        long peakRssKb,
        bool doctypePrologSkipped,
        Q1Result result)
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            WriteCommonFields(
                writer,
                engine,
                runtime,
                tier,
                workload: "q1",
                phase: "total",
                threads,
                fileBytes,
                warmup,
                iters,
                stats,
                peakRssKb,
                doctypePrologSkipped);

            writer.WriteStartObject("verify");
            writer.WriteNumber("q1_mesh_heading_count", result.MeshHeadingCount);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public static string FormatQ2Line(
        string engine,
        string runtime,
        int tier,
        int threads,
        long fileBytes,
        int warmup,
        int iters,
        TimingStats stats,
        long peakRssKb,
        bool doctypePrologSkipped,
        Q2Result result)
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            WriteCommonFields(
                writer,
                engine,
                runtime,
                tier,
                workload: "q2",
                phase: "total",
                threads,
                fileBytes,
                warmup,
                iters,
                stats,
                peakRssKb,
                doctypePrologSkipped);

            writer.WriteStartObject("verify");
            writer.WriteNumber("q2_major_descriptor_count", result.MajorDescriptorCount);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public static string FormatQ3Line(
        string engine,
        string runtime,
        int tier,
        int threads,
        long fileBytes,
        int warmup,
        int iters,
        TimingStats stats,
        long peakRssKb,
        bool doctypePrologSkipped,
        Q3Result result)
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            WriteCommonFields(
                writer,
                engine,
                runtime,
                tier,
                workload: "q3",
                phase: "total",
                threads,
                fileBytes,
                warmup,
                iters,
                stats,
                peakRssKb,
                doctypePrologSkipped);

            writer.WriteStartObject("verify");
            writer.WriteNumber("q3_abstract_count", result.AbstractCount);
            writer.WriteNumber("q3_text_bytes", result.TextBytes);
            writer.WriteString("q3_fnv1a", Fnv1a64.FormatHex(result.Fnv1aHash));
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public static string FormatGenerateLine(string outputPath, long fileBytes, int targetMb)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("action", "generate-attr-heavy");
            writer.WriteString("file", outputPath);
            writer.WriteNumber("target_mb", targetMb);
            writer.WriteNumber("file_bytes", fileBytes);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void WriteCommonFields(
        Utf8JsonWriter writer,
        string engine,
        string runtime,
        int tier,
        string workload,
        string phase,
        int threads,
        long fileBytes,
        int warmup,
        int iters,
        TimingStats stats,
        long peakRssKb,
        bool doctypePrologSkipped)
    {
        writer.WriteString("engine", engine);
        writer.WriteString("runtime", runtime);
        writer.WriteNumber("tier", tier);
        writer.WriteString("workload", workload);
        writer.WriteString("phase", phase);
        writer.WriteNumber("threads", threads);
        writer.WriteNumber("file_bytes", fileBytes);
        writer.WriteNumber("warmup", warmup);
        writer.WriteNumber("iters", iters);
        writer.WriteNumber("median_ms", Math.Round(stats.MedianMs, 6));
        writer.WriteNumber("min_ms", Math.Round(stats.MinMs, 6));
        writer.WriteNumber("p95_ms", Math.Round(stats.P95Ms, 6));
        writer.WriteNumber("gib_per_s", Math.Round(stats.GiBPerSecond, 4));
        writer.WriteNumber("gb_per_s", Math.Round(stats.GBPerSecond, 4));
        writer.WriteNumber("peak_rss_kb", peakRssKb);
        writer.WriteNumber("managed_alloc_bytes", stats.MedianManagedAllocBytes);
        writer.WriteBoolean("doctype_prolog_skipped", doctypePrologSkipped);
    }
}

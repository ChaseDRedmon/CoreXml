using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace PubMedBench;

internal enum EngineKind
{
    Stx,
    SysXml,
}

internal enum WorkloadKind
{
    Scan,
    Q1,
    Q2,
    Q3,
    All,
}

internal sealed record CliOptions(
    EngineKind Engine,
    string FilePath,
    int Tier,
    WorkloadKind Workload,
    int Warmup,
    int Iters,
    int Threads,
    bool Verify,
    string RuntimeLabel,
    string? GenerateAttrHeavyPath,
    int TargetMb);

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct ScanResult(
    long ElementCount,
    long AttributeCount,
    long TextNodeCount,
    long TotalTextBytes,
    long NonWsTextNodeCount,
    long NonWsTextBytes);

[StructLayout(LayoutKind.Auto)]
internal readonly record struct Q1Result(long MeshHeadingCount);

[StructLayout(LayoutKind.Auto)]
internal readonly record struct Q2Result(long MajorDescriptorCount);

[StructLayout(LayoutKind.Auto)]
internal readonly record struct Q3Result(long AbstractCount, long TextBytes, ulong Fnv1aHash);

[StructLayout(LayoutKind.Auto)]
internal readonly record struct TimingStats(
    double MedianMs,
    double MinMs,
    double P95Ms,
    double GiBPerSecond,
    double GBPerSecond,
    long MedianManagedAllocBytes);

internal static class Fnv1a64
{
    public const ulong OffsetBasis = 0xcbf29ce484222325UL;
    public const ulong Prime = 0x100000001b3UL;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Update(ulong hash, ReadOnlySpan<byte> data)
    {
        foreach (byte b in data)
        {
            hash ^= b;
            hash *= Prime;
        }

        return hash;
    }

    public static string FormatHex(ulong hash) =>
        string.Concat("0x", hash.ToString("x16", CultureInfo.InvariantCulture));
}

internal static class BenchmarkMetrics
{
    private const double BytesPerGiB = 1073741824.0;
    private const double BytesPerGB = 1_000_000_000.0;

    public static TimingStats ComputeStats(double[] msSamples, long[] allocSamples, long fileBytes)
    {
        ArgumentNullException.ThrowIfNull(msSamples);
        ArgumentNullException.ThrowIfNull(allocSamples);

        int n = msSamples.Length;
        if (n == 0)
        {
            throw new ArgumentException("At least one sample is required.", nameof(msSamples));
        }

        Array.Sort(msSamples);
        Array.Sort(allocSamples);

        double minMs = msSamples[0];
        double medianMs = (n & 1) == 1
            ? msSamples[n / 2]
            : (msSamples[(n / 2) - 1] + msSamples[n / 2]) * 0.5;
        int p95Index = Math.Max(0, (int)Math.Ceiling(0.95 * n) - 1);
        double p95Ms = msSamples[Math.Min(p95Index, n - 1)];

        long medianAlloc = (n & 1) == 1
            ? allocSamples[n / 2]
            : (allocSamples[(n / 2) - 1] + allocSamples[n / 2]) / 2;

        double medianSec = medianMs / 1000.0;
        double gibPerSec = medianSec > 0.0 ? (fileBytes / BytesPerGiB) / medianSec : 0.0;
        double gbPerSec = medianSec > 0.0 ? (fileBytes / BytesPerGB) / medianSec : 0.0;

        return new TimingStats(medianMs, minMs, p95Ms, gibPerSec, gbPerSec, medianAlloc);
    }

    public static string DetectRuntimeLabel()
    {
        int major = Environment.Version.Major;
        string baseTfm = string.Create(CultureInfo.InvariantCulture, $"net{major}.0");
        return RuntimeFeature.IsDynamicCodeCompiled ? baseTfm : string.Concat(baseTfm, "-aot");
    }

    public static long ReadPeakRssKb()
    {
        const string statusPath = "/proc/self/status";
        if (!File.Exists(statusPath))
        {
            return 0;
        }

        try
        {
            foreach (string line in File.ReadLines(statusPath))
            {
                if (!line.StartsWith("VmHWM:", StringComparison.Ordinal))
                {
                    continue;
                }

                ReadOnlySpan<char> valueSpan = line.AsSpan(6).Trim();
                int spaceIdx = valueSpan.IndexOf(' ');
                if (spaceIdx > 0)
                {
                    valueSpan = valueSpan[..spaceIdx];
                }

                if (long.TryParse(valueSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out long kb))
                {
                    return kb;
                }

                break;
            }
        }
        catch (IOException)
        {
            return 0;
        }
        catch (UnauthorizedAccessException)
        {
            return 0;
        }

        return 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsAllXmlWhitespace(ReadOnlySpan<byte> utf8)
    {
        if (utf8.IsEmpty)
        {
            return true;
        }

        byte b0 = utf8[0];
        if (b0 > (byte)' ' || (b0 != (byte)' ' && b0 != (byte)'\n' && b0 != (byte)'\r' && b0 != (byte)'\t'))
        {
            return false;
        }

        for (int i = 1; i < utf8.Length; i++)
        {
            byte b = utf8[i];
            if (b != (byte)' ' && b != (byte)'\n' && b != (byte)'\r' && b != (byte)'\t')
            {
                return false;
            }
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsAllXmlWhitespace(string text)
    {
        if (text.Length == 0)
        {
            return true;
        }

        char c0 = text[0];
        if (c0 > ' ' || (c0 != ' ' && c0 != '\n' && c0 != '\r' && c0 != '\t'))
        {
            return false;
        }

        for (int i = 1; i < text.Length; i++)
        {
            char c = text[i];
            if (c != ' ' && c != '\n' && c != '\r' && c != '\t')
            {
                return false;
            }
        }

        return true;
    }
}

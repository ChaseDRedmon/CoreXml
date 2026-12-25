using System.IO.Compression;
using CoreXml.Fuzzing;
using Xunit;

namespace CoreXml.FuzzRegressions;

public sealed class ZstdFuzzRegressionTests
{
    [Fact]
    public void CheckedInZstdCorpus_ReplaysCleanly()
    {
        string corpusDir = FuzzArtifactRegressionTests.LocateCorpusDirectory("corpus_zstd");
        string[] files = Directory.EnumerateFiles(corpusDir)
            .Where(static f => !f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            .OrderBy(static f => f, StringComparer.Ordinal)
            .ToArray();

        Assert.NotEmpty(files);
        foreach (string file in files)
        {
            FuzzTargetRunner.Run("zstd", File.ReadAllBytes(file));
        }
    }

    [Theory]
    [InlineData(0)] // 0 B cap
    [InlineData(1)] // 64 B cap
    [InlineData(2)] // 1 KiB cap
    [InlineData(3)] // 16 KiB cap
    [InlineData(4)] // 64 KiB cap
    public void SyntheticDecompressionBomb_NeverExceedsMaxDecompressedBytes(byte capSelector)
    {
        byte[] raw = new byte[512 * 1024];
        raw.AsSpan().Fill((byte)'Z');
        using var ms = new MemoryStream();
        using (var zs = new ZstandardStream(ms, CompressionLevel.SmallestSize, leaveOpen: true))
            zs.Write(raw);

        // Single-byte chunking + raw bomb payload + selected cap
        byte[] framed = FuzzInput.Frame(flags: 0x02, chunkHint: 1, mutationSelector: 0, secondarySelector: capSelector, ms.ToArray());
        FuzzTargetRunner.Run("zstd", framed);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void ZstdMutationModes_AllEnforceQuotasAndTeardown(byte mutationSelector)
    {
        byte[] garbage = [0x28, 0xB5, 0x2F, 0xFD, 0xFF, 0x00, 0x01, 0x02];
        byte[] framed = FuzzInput.Frame(flags: 0x06, chunkHint: 1, mutationSelector: mutationSelector, secondarySelector: 1, garbage);
        FuzzTargetRunner.Run("zstd", framed);
    }

    [Fact]
    public void ZstdDeterministicMutationSweep_ZeroFindings()
    {
        string corpusDir = FuzzArtifactRegressionTests.LocateCorpusDirectory("corpus_zstd");
        string crashDir = Path.Combine(Path.GetTempPath(), $"corexml-fuzz-reg-zstd-{Guid.NewGuid():N}");
        try
        {
            InProcessFuzzer.FuzzSummary summary = InProcessFuzzer.Run(
                "zstd",
                corpusDir,
                TimeSpan.FromMilliseconds(150),
                crashDir,
                seed: 20260200);

            Assert.True(summary.Executions > 0);
            Assert.True(
                summary.UniqueFindings == 0,
                $"Mutation sweep for target 'zstd' produced {summary.UniqueFindings} finding(s): {string.Join(", ", summary.CrashFiles)}");
        }
        finally
        {
            if (Directory.Exists(crashDir))
                Directory.Delete(crashDir, recursive: true);
        }
    }
}

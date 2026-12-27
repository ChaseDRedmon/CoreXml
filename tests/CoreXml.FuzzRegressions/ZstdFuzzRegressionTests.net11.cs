using System.IO.Compression;
using CoreXml.Fuzzing;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.FuzzRegressions;

public sealed class ZstdFuzzRegressionTests
{
    [Test]
    public void CheckedInZstdCorpus_ReplaysCleanly()
    {
        string corpusDir = FuzzArtifactRegressionTests.LocateCorpusDirectory("corpus_zstd");
        string[] files = Directory.EnumerateFiles(corpusDir)
            .Where(static f => !f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            .OrderBy(static f => f, StringComparer.Ordinal)
            .ToArray();

        files.ShouldNotBeEmpty();
        foreach (string file in files)
        {
            FuzzTargetRunner.Run("zstd", File.ReadAllBytes(file));
        }
    }
    [TestCase(0)] // 0 B cap
    [TestCase(1)] // 64 B cap
    [TestCase(2)] // 1 KiB cap
    [TestCase(3)] // 16 KiB cap
    [TestCase(4)] // 64 KiB cap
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
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(4)]
    [TestCase(5)]
    public void ZstdMutationModes_AllEnforceQuotasAndTeardown(byte mutationSelector)
    {
        byte[] garbage = [0x28, 0xB5, 0x2F, 0xFD, 0xFF, 0x00, 0x01, 0x02];
        byte[] framed = FuzzInput.Frame(flags: 0x06, chunkHint: 1, mutationSelector: mutationSelector, secondarySelector: 1, garbage);
        FuzzTargetRunner.Run("zstd", framed);
    }

    [Test]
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

            (summary.Executions > 0).ShouldBeTrue();
            (summary.UniqueFindings == 0).ShouldBeTrue(                $"Mutation sweep for target 'zstd' produced {summary.UniqueFindings} finding(s): {string.Join(", ", summary.CrashFiles)}");
        }
        finally
        {
            if (Directory.Exists(crashDir))
                Directory.Delete(crashDir, recursive: true);
        }
    }
}

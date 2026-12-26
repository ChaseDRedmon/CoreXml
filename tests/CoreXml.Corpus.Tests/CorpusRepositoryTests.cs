using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Xunit;

namespace CoreXml.Tests;

public sealed class CorpusRepositoryTests
{
    [CorpusFact, Trait("Category", "Corpus")]
    public async Task Pinned_fixture_is_shared_by_concurrent_callers()
    {
        var roots = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => CorpusRepository.CorpusRoot)));
        Assert.All(roots, root => Assert.Equal(roots[0], root));
        Assert.True(File.Exists(Path.Combine(roots[0], "xmlconf.xml")));
        Assert.Equal("f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb",
            Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(CorpusRepository.ArchivePath))));
    }

    [Fact]
    public void Unconfigured_discovery_uses_only_binary_ancestors()
    {
        string root = SourceRoot();
        Assert.Equal(root, CorpusRepository.Find(null, Path.Combine(root, "tests/CoreXml.Tests")));
    }

    [Fact]
    public void Explicit_source_root_works_from_external_outputs_and_is_canonicalized()
    {
        string root = SourceRoot();
        string external = Path.GetPathRoot(root)!;
        Assert.Equal(root, CorpusRepository.Find(root, external));
        Assert.Equal(root, CorpusRepository.Find(Path.Combine(root, ".") + Path.DirectorySeparatorChar, external));

        Assert.Equal(Path.Combine(root, "artifacts"), CorpusRepository.FindReportRoot(null, root));
        string imageRoot = Path.Combine(external, "out", "dynamic-images");
        string reportRoot = Path.Combine(imageRoot, "corpus-reports");
        Assert.Equal(reportRoot, CorpusRepository.FindReportRoot(imageRoot, root));
        Assert.Equal(reportRoot, CorpusRepository.FindReportRoot(Path.Combine(imageRoot, ".") + Path.DirectorySeparatorChar, root));
        foreach (string configured in new[] { "", " ", "relative/images" })
        {
            var error = Assert.Throws<ArgumentException>(() => CorpusRepository.FindReportRoot(configured, root));
            Assert.Equal("configuredRoot", error.ParamName);
            Assert.Contains("STX_XML_TEST_IMAGE_ROOT", error.Message);
        }
    }

    [Theory]
    [InlineData("relative")]
    [InlineData("blank")]
    [InlineData("missing")]
    [InlineData("wrong-directory")]
    public void Invalid_explicit_root_never_falls_back_to_a_valid_binary_location(string scenario)
    {
        string root = SourceRoot();
        string configured = scenario switch
        {
            "relative" => "relative/source",
            "blank" => " ",
            "missing" => Path.Combine(root, "does-not-exist-" + Guid.NewGuid().ToString("N")),
            _ => Path.Combine(root, "docs")
        };
        if (scenario is "relative" or "blank")
        {
            var error = Assert.Throws<ArgumentException>(() => CorpusRepository.Find(configured, root));
            Assert.Equal("configuredRoot", error.ParamName);
            Assert.Contains(CorpusRepository.SourceRootVariable, error.Message);
        }
        else
            Assert.Contains(CorpusRepository.SourceRootVariable,
                Assert.Throws<DirectoryNotFoundException>(() => CorpusRepository.Find(configured, root)).Message);
    }

    [Fact]
    public void Unconfigured_external_outputs_fail_with_an_actionable_root_requirement()
    {
        string external = Path.GetPathRoot(SourceRoot())!;
        Assert.Contains(CorpusRepository.SourceRootVariable,
            Assert.Throws<DirectoryNotFoundException>(() => CorpusRepository.Find(null, external)).Message);
    }

    // Test setup only: discovery itself must not fall back to a baked compiler/source path.
    // Under ContinuousIntegrationBuild=true (DeterministicSourcePaths), [CallerFilePath] maps to "/_/...",
    // so prefer an explicit checkout root from the environment or the test binary's real directory tree.
    private static string SourceRoot([CallerFilePath] string file = "")
    {
        if (Environment.GetEnvironmentVariable(CorpusRepository.SourceRootVariable) is { Length: > 0 } configured &&
            Directory.Exists(configured))
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(configured));
        }

        string? fileDir = Path.GetDirectoryName(file);
        if (!string.IsNullOrEmpty(fileDir))
        {
            string candidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(fileDir, "../..")));
            if (Directory.Exists(candidate))
                return candidate;
        }

        return CorpusRepository.Find(null, AppContext.BaseDirectory);
    }
}

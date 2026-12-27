using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class CorpusRepositoryTests
{
    [CorpusFact, Category("Corpus")]
    public async Task Pinned_fixture_is_shared_by_concurrent_callers()
    {
        var roots = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => CorpusRepository.CorpusRoot)));
        roots.ShouldAllMatch(root => root.ShouldBe(roots[0]));
        File.Exists(Path.Combine(roots[0], "xmlconf.xml")).ShouldBeTrue();
        Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(CorpusRepository.ArchivePath))).ShouldBe("f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb");
    }

    [Test]
    public void Unconfigured_discovery_uses_only_binary_ancestors()
    {
        string root = SourceRoot();
        CorpusRepository.Find(null, Path.Combine(root, "tests/CoreXml.Tests")).ShouldBe(root);
    }

    [Test]
    public void Explicit_source_root_works_from_external_outputs_and_is_canonicalized()
    {
        string root = SourceRoot();
        string external = Path.GetPathRoot(root)!;
        CorpusRepository.Find(root, external).ShouldBe(root);
        CorpusRepository.Find(Path.Combine(root, ".") + Path.DirectorySeparatorChar, external).ShouldBe(root);

        CorpusRepository.FindReportRoot(null, root).ShouldBe(Path.Combine(root, "artifacts"));
        string imageRoot = Path.Combine(external, "out", "dynamic-images");
        string reportRoot = Path.Combine(imageRoot, "corpus-reports");
        CorpusRepository.FindReportRoot(imageRoot, root).ShouldBe(reportRoot);
        CorpusRepository.FindReportRoot(Path.Combine(imageRoot, ".") + Path.DirectorySeparatorChar, root).ShouldBe(reportRoot);
        foreach (string configured in new[] { "", " ", "relative/images" })
        {
            var error = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => CorpusRepository.FindReportRoot(configured, root));
            error.ParamName.ShouldBe("configuredRoot");
            error.Message.ShouldContain("STX_XML_TEST_IMAGE_ROOT",Shouldly.Case.Sensitive);
        }
    }
    [TestCase("relative")]
    [TestCase("blank")]
    [TestCase("missing")]
    [TestCase("wrong-directory")]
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
            var error = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => CorpusRepository.Find(configured, root));
            error.ParamName.ShouldBe("configuredRoot");
            error.Message.ShouldContain(CorpusRepository.SourceRootVariable,Shouldly.Case.Sensitive);
        }
        else
            ShouldlyTestExtensions.ShouldThrowExact<DirectoryNotFoundException>(() => CorpusRepository.Find(configured, root)).Message.ShouldContain(CorpusRepository.SourceRootVariable,Shouldly.Case.Sensitive);
    }

    [Test]
    public void Unconfigured_external_outputs_fail_with_an_actionable_root_requirement()
    {
        string external = Path.GetPathRoot(SourceRoot())!;
        ShouldlyTestExtensions.ShouldThrowExact<DirectoryNotFoundException>(() => CorpusRepository.Find(null, external)).Message.ShouldContain(CorpusRepository.SourceRootVariable,Shouldly.Case.Sensitive);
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

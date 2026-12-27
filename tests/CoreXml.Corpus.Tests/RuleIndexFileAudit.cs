using System.Text.Json;
using XmlConformance;
using static CoreXml.Tests.ProductionDtdCorpusAudit;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

// Trusted local test files only. No report-selected paths, process launcher or
// arbitrary untrusted-file CLI. Reject obvious non-file inputs before opening;
// stable local directories are required (not an atomic no-follow sandbox).
internal static class RuleIndexFileAudit
{
    internal const int InputLimit = 128 * 1024 * 1024;
    internal static byte[] ReadInput(string path, int limit = InputLimit)
    {
        RequireFile(path, limit);
        return ReadBounded(path, limit);
    }

    private static void RequireFile(string path, int limit)
    {
        Path.IsPathFullyQualified(path).ShouldBeTrue("Expected an explicit absolute local input path.");
        var file = new FileInfo(path);
        (file.Exists && file.LinkTarget is null && (file.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.None).ShouldBeTrue("Expected a local file, not a link or directory.");
        // Empty JSON cannot be valid. On the supported host this also rejects
        // empty special files such as a FIFO before a potentially blocking open.
        file.Length.ShouldBeInRange(1,limit);
    }

    internal static void BuildFromFiles(string matrixPath, string registryPath, string outputPath, string? archivePath, bool fixtureOutputs = false, bool summary = false, int outputLimit = 32 * 1024 * 1024)
    {
        (!fixtureOutputs || archivePath is not null).ShouldBeTrue("fixture outputs require archive"); Path.IsPathFullyQualified(outputPath).ShouldBeTrue();
        byte[] matrixBytes = ReadInput(matrixPath), registryBytes = ReadInput(registryPath); using var matrix = ReadReportBytes(matrixBytes); using var registry = ReadReportBytes(registryBytes);
        bool candidate = matrix.RootElement.TryGetProperty("ProductionPolicy", out _);
        if (candidate) (archivePath is not null).ShouldBeTrue("candidate index requires a real pinned archive");
        else RuleIndexMetadataAudit.CheckLegacyAdmission(matrix.RootElement);
        // Legacy unbound projection still uses independent private source
        // evidence; it does not emit ArchiveBinding or promote input assertions.
        string source = archivePath ?? CorpusRepository.ArchivePath; RequireFile(source, MatrixArchiveVerification.ArchiveLimit);
        using var archive = new MatrixArchiveVerification(source, CanonicalCorpusAudit.ArchiveHash);
        var (originals, _) = CanonicalCorpusAudit.BindCatalog(Path.Combine(CorpusRepository.CorpusRoot, "xmlconf.xml"), archive);
        var overlay = CanonicalCorpusAudit.Overlay(Path.Combine(CorpusRepository.Root, "tools/XmlConformance/overlays/w3c-20130923-paths.json"));
        var (_, _, graph) = RuleIndexCoverageAudit.LoadLinks(originals);
        var pins = RuleIndexCuratedAudit.Load(originals, archive, RuleIndexOriginalCorpusTests.LoadOriginalIdentities(originals, archive), graph);
        RuleIndexMetadataAudit.BuildAndWrite(outputPath, matrix.RootElement, Hash(matrixBytes), registry.RootElement, Hash(registryBytes), originals, pins, archivePath is null ? null : archive, overlay, fixtureOutputs, summary, outputLimit);
    }
}

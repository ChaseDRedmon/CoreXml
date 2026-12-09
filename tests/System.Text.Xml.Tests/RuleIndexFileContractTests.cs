using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Xunit.Sdk;
using static SystemTextXml.Tests.ProductionDtdCorpusAudit;

namespace SystemTextXml.Tests;

internal static class RuleIndexFileContractTests
{
    private static string Registry => Path.Combine(CorpusRepository.Root, "tools/XmlConformance/rules/registry.json");

    internal static void CheckActual(string matrixPath, string archivePath, string bindingDirectory)
    {
        string directory = Path.Combine(bindingDirectory, "file-preflight"); Directory.CreateDirectory(directory);
        string output = Path.Combine(directory, "index.json"), refused = Path.Combine(directory, "refused.json");
        string inputHash = Hash(RuleIndexFileAudit.ReadInput(matrixPath)), registryHash = Hash(RuleIndexFileAudit.ReadInput(Registry));
        RuleIndexFileAudit.BuildFromFiles(matrixPath, Registry, output, archivePath, fixtureOutputs: true, summary: true);
        using var expected = ReadReport(Path.Combine(bindingDirectory, "rule-index-outputs-summary.json"), CanonicalCorpusAudit.ReportLimit); using var actual = ReadReport(output, CanonicalCorpusAudit.ReportLimit);
        Equal(expected.RootElement, actual.RootElement);
        byte[] original = File.ReadAllBytes(output);
        Assert.Throws<IOException>(() => RuleIndexFileAudit.BuildFromFiles(matrixPath, Registry, output, archivePath, fixtureOutputs: true, summary: true));
        Assert.Equal(original, File.ReadAllBytes(output));
        Assert.ThrowsAny<XunitException>(() => RuleIndexFileAudit.BuildFromFiles(matrixPath, Registry, output, archivePath, outputLimit: 1)); Assert.Equal(original, File.ReadAllBytes(output));
        Assert.ThrowsAny<XunitException>(() => RuleIndexFileAudit.BuildFromFiles(matrixPath, Registry, refused, archivePath, outputLimit: 1)); Assert.False(File.Exists(refused));
        var missing = Assert.ThrowsAny<XunitException>(() => RuleIndexFileAudit.BuildFromFiles(matrixPath, Registry, refused, null)); Assert.Contains("candidate index requires a real pinned archive", missing.Message, StringComparison.Ordinal); Assert.False(File.Exists(refused));
        missing = Assert.ThrowsAny<XunitException>(() => RuleIndexFileAudit.BuildFromFiles(Path.Combine(directory, "absent-matrix"), Path.Combine(directory, "absent-registry"), refused, null, fixtureOutputs: true)); Assert.Contains("fixture outputs require archive", missing.Message, StringComparison.Ordinal); Assert.False(File.Exists(refused));
        string invalidArchive = Path.Combine(directory, "wrong-archive.bin"); File.WriteAllBytes(invalidArchive, [1, 2, 3]);
        var invalid = Assert.Throws<InvalidDataException>(() => RuleIndexFileAudit.BuildFromFiles(matrixPath, Registry, refused, invalidArchive)); Assert.Equal("Supplied archive does not match the pinned SHA-256.", invalid.Message); Assert.False(File.Exists(refused));
        string invalidRegistry = Path.Combine(directory, "wrong-registry.json"); var registry = JsonNode.Parse(File.ReadAllBytes(Registry))!;
        registry["Profiles"]![0]!["SourceSha256"] = new string('0', 64); Save(invalidRegistry, registry);
        var registryError = Assert.ThrowsAny<XunitException>(() => RuleIndexFileAudit.BuildFromFiles(matrixPath, invalidRegistry, refused, archivePath)); Assert.Contains("named constraint recommendation hash mismatch", registryError.Message, StringComparison.Ordinal); Assert.False(File.Exists(refused));
        // The input hash is a valid hash from another genuine selected member.
        // Refusal must be due to exact member binding, not absent hash syntax.
        var altered = JsonNode.Parse(RuleIndexFileAudit.ReadInput(matrixPath))!; var rows = altered["Rows"]![4]!["Results"]!.AsArray();
        var first = rows.Single(c => string.Equals((string)c!["Id"]!, "id04", StringComparison.Ordinal))!; var second = rows.Single(c => string.Equals((string)c!["Id"]!, "id05", StringComparison.Ordinal))!; Assert.NotEqual((string)first["InputSha256"]!, (string)second["InputSha256"]!, StringComparer.Ordinal);
        first["InputSha256"] = second["InputSha256"]!.DeepClone(); string changed = Path.Combine(directory, "wrong-member-report.json"); Save(changed, altered);
        var memberError = Assert.ThrowsAny<XunitException>(() => RuleIndexFileAudit.BuildFromFiles(changed, Registry, refused, archivePath)); Assert.Contains("input does not match exact archive/snapshot member: id04", memberError.Message, StringComparison.Ordinal); Assert.False(File.Exists(refused));
        string duplicate = Path.Combine(directory, "duplicate.json"); File.WriteAllText(duplicate, "{\"x\":1,\"x\":2}"); Assert.ThrowsAny<XunitException>(() => RuleIndexFileAudit.BuildFromFiles(duplicate, Registry, refused, archivePath)); Assert.False(File.Exists(refused));
        string empty = Path.Combine(directory, "empty.json"); File.WriteAllBytes(empty, []); Assert.ThrowsAny<XunitException>(() => RuleIndexFileAudit.ReadInput(empty));
        Assert.ThrowsAny<XunitException>(() => RuleIndexFileAudit.ReadInput(directory)); Assert.ThrowsAny<XunitException>(() => RuleIndexFileAudit.ReadInput(matrixPath, 1));
        // Symlink creation is supported on the Linux corpus qualification host.
        // Other platforms still reject links if supplied; no elevated privileges.
        if (OperatingSystem.IsLinux())
        {
            string link = Path.Combine(directory, "link.json"); File.CreateSymbolicLink(link, duplicate); Assert.ThrowsAny<XunitException>(() => RuleIndexFileAudit.ReadInput(link));
        }
        Assert.Equal(inputHash, Hash(RuleIndexFileAudit.ReadInput(matrixPath))); Assert.Equal(registryHash, Hash(RuleIndexFileAudit.ReadInput(Registry)));
        Save(Path.Combine(directory, "receipt.json"), JsonSerializer.SerializeToNode(new { MatrixSha256 = inputHash, RegistrySha256 = registryHash, OutputSha256 = Hash(original), RefusedOutputAbsent = true, ExistingOutputUnchanged = true, Controls = new[] { "missing-archive", "fixture-outputs-before-input", "wrong-archive", "wrong-registry", "same-member-hash", "duplicate-json", "empty", "directory", "input-bound", "output-bound-fresh", "output-bound-existing", "exclusive-output" }, LinuxLinkChecked = OperatingSystem.IsLinux(), Scope = "Trusted local test files; no standalone process or historical execution authentication." })!);
    }

    internal static void CheckSmoke(string matrixPath, string directory)
    {
        string refused = Path.Combine(directory, "rule-index-refused.json"); byte[] original = RuleIndexFileAudit.ReadInput(matrixPath);
        var error = Assert.ThrowsAny<XunitException>(() => RuleIndexFileAudit.BuildFromFiles(matrixPath, Registry, refused, null));
        Assert.Contains("unverified matrix provenance assertions", error.Message, StringComparison.Ordinal); Assert.False(File.Exists(refused)); Assert.Equal(original, RuleIndexFileAudit.ReadInput(matrixPath));
        // A different failure is not accepted as the provenance refusal.
        var changed = JsonNode.Parse(original)!; changed["Engine"] = "candidate"; string other = Path.Combine(directory, "wrong-engine-report.json"); Save(other, changed);
        var wrong = Assert.ThrowsAny<XunitException>(() => RuleIndexFileAudit.BuildFromFiles(other, Registry, refused, null)); Assert.DoesNotContain("unverified matrix provenance assertions", wrong.Message, StringComparison.Ordinal); Assert.False(File.Exists(refused));
        Save(Path.Combine(directory, "rule-index-smoke-refusal.json"), JsonSerializer.SerializeToNode(new { MatrixSha256 = Hash(original), Reason = "unverified matrix provenance assertions", OutputAbsent = true, InputUnchanged = true, OtherEngineRejected = true, Scope = "Actual emitted unauthenticated smoke refused by in-process index API, not a child-process result or authenticated index." })!);
    }

    internal static void CheckRefusal(string matrixPath, string archivePath, string outputPath)
    {
        byte[] bytes = RuleIndexFileAudit.ReadInput(matrixPath); string hash = Hash(bytes); using var doc = ReadReportBytes(bytes); var report = doc.RootElement;
        var error = Assert.ThrowsAny<XunitException>(() => RuleIndexFileAudit.BuildFromFiles(matrixPath, Registry, outputPath, archivePath));
        bool candidate = report.TryGetProperty("ProductionPolicy", out _), capped = report.GetProperty("Transport").GetString()!.Contains("nonseekable", StringComparison.Ordinal);
        string expected = candidate && !report.TryGetProperty("ProductionStructuredOutcomes", out _) ? "candidate requires opted-in structured outcomes" :
            capped ? "nonseekable" : candidate ? "selected-ids" : "unverified matrix provenance assertions";
        Assert.Contains(expected, error.Message, StringComparison.Ordinal); Assert.False(File.Exists(outputPath)); Assert.Equal(hash, Hash(RuleIndexFileAudit.ReadInput(matrixPath)));
        Save(outputPath + ".receipt.json", JsonSerializer.SerializeToNode(new { MatrixSha256 = hash, ExpectedRefusal = expected, OutputAbsent = true, InputUnchanged = true })!);
    }

    private static void Save(string path, JsonNode value) { using var file = new FileStream(path, FileMode.CreateNew); JsonSerializer.Serialize(file, value); }
}

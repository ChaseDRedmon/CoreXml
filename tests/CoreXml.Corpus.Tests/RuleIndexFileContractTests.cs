using System.Text.Json;
using System.Text.Json.Nodes;
using static CoreXml.Tests.ProductionDtdCorpusAudit;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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
        ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => RuleIndexFileAudit.BuildFromFiles(matrixPath, Registry, output, archivePath, fixtureOutputs: true, summary: true));
        File.ReadAllBytes(output).ShouldBe(original);
        Should.Throw<ShouldAssertException>(() => RuleIndexFileAudit.BuildFromFiles(matrixPath, Registry, output, archivePath, outputLimit: 1)); File.ReadAllBytes(output).ShouldBe(original);
        Should.Throw<ShouldAssertException>(() => RuleIndexFileAudit.BuildFromFiles(matrixPath, Registry, refused, archivePath, outputLimit: 1)); File.Exists(refused).ShouldBeFalse();
        var missing = Should.Throw<ShouldAssertException>(() => RuleIndexFileAudit.BuildFromFiles(matrixPath, Registry, refused, null)); missing.Message.ShouldContain("candidate index requires a real pinned archive",Shouldly.Case.Sensitive); File.Exists(refused).ShouldBeFalse();
        missing = Should.Throw<ShouldAssertException>(() => RuleIndexFileAudit.BuildFromFiles(Path.Combine(directory, "absent-matrix"), Path.Combine(directory, "absent-registry"), refused, null, fixtureOutputs: true)); missing.Message.ShouldContain("fixture outputs require archive",Shouldly.Case.Sensitive); File.Exists(refused).ShouldBeFalse();
        string invalidArchive = Path.Combine(directory, "wrong-archive.bin"); File.WriteAllBytes(invalidArchive, [1, 2, 3]);
        var invalid = ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => RuleIndexFileAudit.BuildFromFiles(matrixPath, Registry, refused, invalidArchive)); invalid.Message.ShouldBe("Supplied archive does not match the pinned SHA-256."); File.Exists(refused).ShouldBeFalse();
        string invalidRegistry = Path.Combine(directory, "wrong-registry.json"); var registry = JsonNode.Parse(File.ReadAllBytes(Registry))!;
        registry["Profiles"]![0]!["SourceSha256"] = new string('0', 64); Save(invalidRegistry, registry);
        var registryError = Should.Throw<ShouldAssertException>(() => RuleIndexFileAudit.BuildFromFiles(matrixPath, invalidRegistry, refused, archivePath)); registryError.Message.ShouldContain("named constraint recommendation hash mismatch",Shouldly.Case.Sensitive); File.Exists(refused).ShouldBeFalse();
        // The input hash is a valid hash from another genuine selected member.
        // Refusal must be due to exact member binding, not absent hash syntax.
        var altered = JsonNode.Parse(RuleIndexFileAudit.ReadInput(matrixPath))!; var rows = altered["Rows"]![4]!["Results"]!.AsArray();
        var first = rows.Single(c => string.Equals((string)c!["Id"]!, "id04", StringComparison.Ordinal))!; var second = rows.Single(c => string.Equals((string)c!["Id"]!, "id05", StringComparison.Ordinal))!; string.Equals((string)first["InputSha256"]!, (string)second["InputSha256"]!, StringComparison.Ordinal).ShouldBeFalse();
        first["InputSha256"] = second["InputSha256"]!.DeepClone(); string changed = Path.Combine(directory, "wrong-member-report.json"); Save(changed, altered);
        var memberError = Should.Throw<ShouldAssertException>(() => RuleIndexFileAudit.BuildFromFiles(changed, Registry, refused, archivePath)); memberError.Message.ShouldContain("input does not match exact archive/snapshot member: id04",Shouldly.Case.Sensitive); File.Exists(refused).ShouldBeFalse();
        string duplicate = Path.Combine(directory, "duplicate.json"); File.WriteAllText(duplicate, "{\"x\":1,\"x\":2}"); Should.Throw<ShouldAssertException>(() => RuleIndexFileAudit.BuildFromFiles(duplicate, Registry, refused, archivePath)); File.Exists(refused).ShouldBeFalse();
        string empty = Path.Combine(directory, "empty.json"); File.WriteAllBytes(empty, []); Should.Throw<ShouldAssertException>(() => RuleIndexFileAudit.ReadInput(empty));
        Should.Throw<ShouldAssertException>(() => RuleIndexFileAudit.ReadInput(directory)); Should.Throw<ShouldAssertException>(() => RuleIndexFileAudit.ReadInput(matrixPath, 1));
        // Symlink creation is supported on the Linux corpus qualification host.
        // Other platforms still reject links if supplied; no elevated privileges.
        if (OperatingSystem.IsLinux())
        {
            string link = Path.Combine(directory, "link.json"); File.CreateSymbolicLink(link, duplicate); Should.Throw<ShouldAssertException>(() => RuleIndexFileAudit.ReadInput(link));
        }
        Hash(RuleIndexFileAudit.ReadInput(matrixPath)).ShouldBe(inputHash); Hash(RuleIndexFileAudit.ReadInput(Registry)).ShouldBe(registryHash);
        Save(Path.Combine(directory, "receipt.json"), JsonSerializer.SerializeToNode(new { MatrixSha256 = inputHash, RegistrySha256 = registryHash, OutputSha256 = Hash(original), RefusedOutputAbsent = true, ExistingOutputUnchanged = true, Controls = new[] { "missing-archive", "fixture-outputs-before-input", "wrong-archive", "wrong-registry", "same-member-hash", "duplicate-json", "empty", "directory", "input-bound", "output-bound-fresh", "output-bound-existing", "exclusive-output" }, LinuxLinkChecked = OperatingSystem.IsLinux(), Scope = "Trusted local test files; no standalone process or historical execution authentication." })!);
    }

    internal static void CheckSmoke(string matrixPath, string directory)
    {
        string refused = Path.Combine(directory, "rule-index-refused.json"); byte[] original = RuleIndexFileAudit.ReadInput(matrixPath);
        var error = Should.Throw<ShouldAssertException>(() => RuleIndexFileAudit.BuildFromFiles(matrixPath, Registry, refused, null));
        error.Message.ShouldContain("unverified matrix provenance assertions",Shouldly.Case.Sensitive); File.Exists(refused).ShouldBeFalse(); RuleIndexFileAudit.ReadInput(matrixPath).ShouldBe(original);
        // A different failure is not accepted as the provenance refusal.
        var changed = JsonNode.Parse(original)!; changed["Engine"] = "candidate"; string other = Path.Combine(directory, "wrong-engine-report.json"); Save(other, changed);
        var wrong = Should.Throw<ShouldAssertException>(() => RuleIndexFileAudit.BuildFromFiles(other, Registry, refused, null)); wrong.Message.ShouldNotContain("unverified matrix provenance assertions",Shouldly.Case.Sensitive); File.Exists(refused).ShouldBeFalse();
        Save(Path.Combine(directory, "rule-index-smoke-refusal.json"), JsonSerializer.SerializeToNode(new { MatrixSha256 = Hash(original), Reason = "unverified matrix provenance assertions", OutputAbsent = true, InputUnchanged = true, OtherEngineRejected = true, Scope = "Actual emitted unauthenticated smoke refused by in-process index API, not a child-process result or authenticated index." })!);
    }

    internal static void CheckRefusal(string matrixPath, string archivePath, string outputPath)
    {
        byte[] bytes = RuleIndexFileAudit.ReadInput(matrixPath); string hash = Hash(bytes); using var doc = ReadReportBytes(bytes); var report = doc.RootElement;
        var error = Should.Throw<ShouldAssertException>(() => RuleIndexFileAudit.BuildFromFiles(matrixPath, Registry, outputPath, archivePath));
        bool candidate = report.TryGetProperty("ProductionPolicy", out _), capped = report.GetProperty("Transport").GetString()!.Contains("nonseekable", StringComparison.Ordinal);
        string expected = candidate && !report.TryGetProperty("ProductionStructuredOutcomes", out _) ? "candidate requires opted-in structured outcomes" :
            capped ? "nonseekable" : candidate ? "selected-ids" : "unverified matrix provenance assertions";
        error.Message.ShouldContain(expected,Shouldly.Case.Sensitive); File.Exists(outputPath).ShouldBeFalse(); Hash(RuleIndexFileAudit.ReadInput(matrixPath)).ShouldBe(hash);
        Save(outputPath + ".receipt.json", JsonSerializer.SerializeToNode(new { MatrixSha256 = hash, ExpectedRefusal = expected, OutputAbsent = true, InputUnchanged = true })!);
    }

    private static void Save(string path, JsonNode value) { using var file = new FileStream(path, FileMode.CreateNew); JsonSerializer.Serialize(file, value); }
}

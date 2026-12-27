using System.Text.Json;
using System.Text.Json.Nodes;
using XmlConformance;
using static CoreXml.Tests.CorpusEditionAuditTests;
using static CoreXml.Tests.ProductionDtdCorpusAudit;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class ProductionTransportAuditTests
{
    [CorpusFact, Category("Corpus")]
    public void Historical_native_production_transports_keep_mismatches_and_raw_evidence()
    {
        string root = CorpusRepository.CorpusRoot, archivePath = CorpusRepository.ArchivePath;
        string overlayPath = Path.Combine(CorpusRepository.Root, "tools/XmlConformance/overlays/w3c-20130923-paths.json");
        string directory = Path.Combine(CorpusRepository.ReportRoot, "production-native-transport-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        string ordinaryPath = Path.Combine(directory, "ordinary.json");
        string[] args = ["--edition-matrix", Path.Combine(root, "xmlconf.xml"), ordinaryPath, "--engine", "production", "--all-applicable", "--archive", archivePath, "--overlay", overlayPath, "--production-structured-outcomes", "--production-native-reader"];
        // Actual historical native control retains known mismatch outcomes;
        // an execution exit 1 is evidence, never converted to an acceptance exit.
        EditionMatrix.Run(args).ShouldBe(1); using var ordinaryDoc = ReadReport(ordinaryPath, CanonicalCorpusAudit.ReportLimit);
        using var archive = new MatrixArchiveVerification(archivePath, CanonicalCorpusAudit.ArchiveHash); var (originals, catalog) = CanonicalCorpusAudit.BindCatalog(Path.Combine(root, "xmlconf.xml"), archive);
        AuditPair(ordinaryDoc.RootElement, ordinaryPath, args, false, originals, catalog, CanonicalCorpusAudit.Overlay(overlayPath), archive, directory);
        global::NUnit.Framework.TestContext.Out.WriteLine($"Historical native ordinary/three-byte reports and both comparison results (observations, not acceptance): {directory}");
    }

    internal static void AuditPair(JsonElement ordinary, string ordinaryPath, string[] args, bool candidate, CanonicalCorpusAudit.Original[] originals, JsonElement catalog, JsonElement overlay, MatrixArchiveVerification archive, string directory)
    {
        string cappedPath = Path.Combine(directory, "capped.json"); string[] cappedArgs = (string[])args.Clone(); cappedArgs[2] = cappedPath;
        EditionMatrix.Run([.. cappedArgs, "--production-short-read"]).ShouldBe(candidate ? 0 : 1);
        using var cappedDoc = ReadReport(cappedPath, CanonicalCorpusAudit.ReportLimit); var capped = cappedDoc.RootElement;
        RuleIndexFileContractTests.CheckRefusal(cappedPath, CorpusRepository.ArchivePath, Path.Combine(directory, "rule-index-refused-capped.json"));
        if (!candidate) RuleIndexFileContractTests.CheckRefusal(ordinaryPath, CorpusRepository.ArchivePath, Path.Combine(directory, "rule-index-refused-ordinary.json"));
        var first = ProductionTransportAudit.Validate(ordinary, false, candidate, originals, catalog, overlay, archive); var second = ProductionTransportAudit.Validate(capped, true, candidate, originals, catalog, overlay, archive);
        ProductionTransportContractTests.CheckFullSchema(ordinary, false, candidate);
        ProductionTransportContractTests.CheckFullSchema(capped, true, candidate);
        var inputs = new { Ordinary = Hash(ReadBounded(ordinaryPath, CanonicalCorpusAudit.ReportLimit)), ShortRead = Hash(ReadBounded(cappedPath, CanonicalCorpusAudit.ReportLimit)) };
        Expect(ordinary, "Executions", 1718); Expect(capped, "Executions", 1718); first.Inputs.Count.ShouldBe(1718); second.Inputs.Count.ShouldBe(1718);
        first.BoundProfiles["XML10-ed5"].ShouldBe(1670); first.BoundProfiles["NS10-ed3"].ShouldBe(48);
        foreach (bool structured in new[] { false, true })
        {
            var comparison = ProductionTransportAudit.Compare(ordinary, capped, first, second, structured);
            var result = comparison.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value, StringComparer.Ordinal); result.Add("InputReportSha256", inputs);
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(result); bytes.Length.ShouldBeInRange(1,32 * 1024 * 1024);
            using (var file = new FileStream(Path.Combine(directory, structured ? "status-location.json" : "strict.json"), FileMode.CreateNew)) file.Write(bytes);
            if (candidate)
            { Expect(comparison, "Agreement", true); Expect(comparison, "DifferenceCount", 0); if (structured) Expect(comparison, "EqualExpectationMismatchCount", 0); }
            else
            {
                (first.Counts.GetValueOrDefault("fail") > 0).ShouldBeTrue(); (second.Counts.GetValueOrDefault("fail") > 0).ShouldBeTrue();
                if (structured)
                {
                    (comparison.GetProperty("EqualExpectationMismatchCount").GetInt32() > 0).ShouldBeTrue();
                    var paired = ordinary.GetProperty("Rows").EnumerateArray().Zip(capped.GetProperty("Rows").EnumerateArray()).SelectMany(p =>
                        p.First.GetProperty("Results").EnumerateArray().Zip(p.Second.GetProperty("Results").EnumerateArray()).Select(r => (Profile: Get(p.First.GetProperty("Profile"), "Id"), r.First, r.Second))).ToArray();
                    int reasons = paired.Count(p => !string.Equals(Get(p.First, "Reason"), Get(p.Second, "Reason"), StringComparison.Ordinal)); Expect(comparison, "RawReasonDifferenceCount", reasons);
                    // Positive rejection locations are necessary even for equal
                    // actual native failures. Compare their identities directly.
                    var insufficient = paired.Where(p => p.First.GetProperty("InputSha256").ValueKind != JsonValueKind.Null && (MissingLocation(p.First) || MissingLocation(p.Second)))
                        .Select(p => (p.Profile, Get(p.First, "Id"))).ToArray();
                    comparison.GetProperty("Differences").EnumerateArray().Where(d => d.GetProperty("Fields").TryGetProperty("InsufficientEvidence", out _)).Select(d => (Get(d, "Profile"), Get(d, "Id"))).ShouldBe(insufficient);
                }
            }
        }
        if (candidate)
        {
            // Both report carriers are authenticated, not just equal claims.
            // Substitute a different valid input hash solely in report metadata.
            var altered = JsonNode.Parse(ordinary.GetRawText())!; var attempted = altered["Rows"]![4]!["Results"]!.AsArray().Where(c => c!["InputSha256"] is not null).ToArray();
            string sha = (string)attempted[0]!["InputSha256"]!; attempted[0]!["InputSha256"] = attempted.First(c => !string.Equals((string)c!["InputSha256"]!, sha, StringComparison.Ordinal))!["InputSha256"]!.DeepClone();
            Should.Throw<ShouldAssertException>(() => ProductionTransportAudit.Validate(JsonSerializer.SerializeToElement(altered), false, true, originals, catalog, overlay, archive));
            // A raw reason change on a fully bound accepted observation is a
            // strict difference, but status/location may waive only that reason.
            var changed = JsonNode.Parse(capped.GetRawText())!;
            var accepted = changed["Rows"]![4]!["Results"]!.AsArray().First(c => string.Equals(c?["ProductionEvaluation"]?["Outcome"]?.GetValue<string>(), "accepted-to-eof", StringComparison.Ordinal))!;
            accepted["Reason"] = "different metadata observation";
            var changedReport = JsonSerializer.SerializeToElement(changed);
            Expect(ProductionTransportAudit.Compare(ordinary, changedReport, first, second, false), "DifferenceCount", 1);
            var location = ProductionTransportAudit.Compare(ordinary, changedReport, first, second, true); Expect(location, "Agreement", true); Expect(location, "RawReasonDifferenceCount", 1);
            // Even equal report claims and equal profile counts cannot replace
            // one missing exact bound input tuple in status/location mode.
            var missing = first.Inputs.First(); var remaining = first.Inputs.Where(i => i != missing).ToHashSet();
            var unbound = ProductionTransportAudit.Compare(ordinary, capped, first with { Inputs = remaining }, second with { Inputs = remaining }, true);
            Expect(unbound, "Agreement", false); Expect(unbound, "DifferenceCount", 1); var difference = unbound.GetProperty("Differences")[0]; Expect(difference, "Id", missing.Id); difference.GetProperty("Fields").TryGetProperty("InsufficientEvidence", out _).ShouldBeTrue();
        }
        static bool MissingLocation(JsonElement row)
        {
            var evidence = row.GetProperty("ProductionEvaluation");
            return evidence.ValueKind == JsonValueKind.Null || string.Equals(Get(evidence, "Outcome"), "rejected", StringComparison.Ordinal) && new[] { "LineNumber", "LinePosition" }.Any(k => evidence.GetProperty(k).ValueKind != JsonValueKind.Number || evidence.GetProperty(k).GetInt32() <= 0);
        }
    }
}

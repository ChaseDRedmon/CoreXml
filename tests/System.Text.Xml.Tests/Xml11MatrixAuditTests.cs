using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;
using XmlConformance;
using static SystemTextXml.Tests.CorpusEditionAuditTests;
using static SystemTextXml.Tests.ProductionDtdCorpusAudit;

namespace SystemTextXml.Tests;

[Collection("Selected diagnostics console")]
public sealed class Xml11MatrixAuditTests(ITestOutputHelper output)
{
    [CorpusFact, Trait("Category", "Corpus")]
    public void Decoded_xml11_original_matrix_preserves_all_eight_bounded_profiles()
    {
        string root = CorpusRepository.CorpusRoot, archivePath = CorpusRepository.ArchivePath;
        string overlay = Path.Combine(CorpusRepository.Root, "tools/XmlConformance/overlays/w3c-20130923-paths.json");
        using var archive = new MatrixArchiveVerification(archivePath, CanonicalCorpusAudit.ArchiveHash); var context = Xml11MatrixAudit.Authenticate(root, overlay, archive);
        string directory = Path.Combine(CorpusRepository.ReportRoot, "xml11-matrix-audit-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        var summaries = new List<JsonElement>();
        for (int mask = 0; mask < 8; mask++)
        {
            string path = Path.Combine(directory, $"xml11-{mask}.json"); string[] args = ["--edition-matrix", Path.Combine(root, "xmlconf.xml"), path, "--engine", "decoded-xml11", "--all-applicable", "--archive", archivePath, "--overlay", overlay];
            if ((mask & 1) != 0) args = [.. args, "--xml11-simple-attributes"];
            if ((mask & 2) != 0) args = [.. args, "--xml11-content-models"];
            if ((mask & 4) != 0) args = [.. args, "--xml11-text-entities"];
            Assert.Equal(0, EditionMatrix.Run(args)); using var document = ReadReport(path, CanonicalCorpusAudit.ReportLimit);
            var report = document.RootElement; summaries.Add(Xml11MatrixAudit.Verify(report, context, mask));
            Xml11AuditContractTests.CheckCurrentReport(report, context, mask);
            if (mask == 0)
            {
                // Valid producer policy or hash claims are not a substitute for
                // the original member and actual reason. Metadata mutations only.
                var changed = JsonNode.Parse(report.GetRawText())!; changed["DecodedPolicy"]!["Xml11TokenizedNames"] = true;
                Assert.ThrowsAny<XunitException>(() => Xml11MatrixAudit.CheckPolicy(JsonSerializer.SerializeToElement(changed), false, false, false));
                changed = JsonNode.Parse(report.GetRawText())!;
                var attempted = changed["Rows"]![6]!["Results"]!.AsArray().Where(c => c!["InputSha256"] is not null).ToArray();
                string firstHash = (string)attempted[0]!["InputSha256"]!; attempted[0]!["InputSha256"] = attempted.First(c => !string.Equals((string)c!["InputSha256"]!, firstHash, StringComparison.Ordinal))!["InputSha256"]!.DeepClone();
                Assert.ThrowsAny<XunitException>(() => Xml11MatrixAudit.Verify(JsonSerializer.SerializeToElement(changed), context, mask));
            }
        }
        using (var file = new FileStream(Path.Combine(directory, "xml11-summary.json"), FileMode.CreateNew)) JsonSerializer.Serialize(file, new { PinsSha256 = Xml11MatrixAudit.PinsHash, Profiles = summaries });
        output.WriteLine($"Eight bounded XML 1.1 configurations, 1632 original case executions with independent source/observation checks: {directory}");
    }
}

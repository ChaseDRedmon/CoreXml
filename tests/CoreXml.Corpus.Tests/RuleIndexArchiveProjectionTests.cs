using System.Text.Json;
using System.Text.Json.Nodes;
using XmlConformance;
using static CoreXml.Tests.ProductionDtdCorpusAudit;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class RuleIndexArchiveProjectionTests
{
    [Test, Category("Corpus")]
    public void Archived_rule_index_preserves_legacy_assertions_and_actual_retained_reports()
    {
        // Mandatory metadata-only legacy admission controls. No provenance
        // assertion is promoted into an authenticated execution or report.
        var header = JsonSerializer.SerializeToNode(new
        {
            Mode = "edition-matrix", Engine = "production", Transport = "Stream", ManifestSha256 = "a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52",
            ProcessingAxes = new { Xml = "XML10-ed5", Namespaces = "NS10-ed3", Validation = "nonvalidating", NamespaceProcessing = "aware", Dtd = "internal-allowed", ExternalResolution = "denied", Source = "retained-local-snapshot-bytes", Transport = "original-byte-stream-bom-and-declaration", CompleteProfile = false },
            Provenance = new { ArchiveSha256 = CanonicalCorpusAudit.ArchiveHash, MatchesPinnedArchive = true, SelectedSnapshotVerified = true, SelectedSnapshot = new { Verified = true, Members = Array.Empty<object>() } },
            Baseline = new { IdentityVerified = true, HistoricalIdentity = new { IdentityVerified = true, OrderedIdsVerified = true, EffectiveTestAttributesVerified = true } },
            EngineIdentity = new { Engine = "production", Tool = new { Sha256 = new string('a', 64), HashStatus = "observed-on-disk-file-not-verified-loaded-image" }, Components = Array.Empty<object>() }
        })!;
        string before = header.ToJsonString(); RuleIndexMetadataAudit.CheckLegacyAdmission(JsonSerializer.SerializeToElement(header)); header.ToJsonString().ShouldBe(before);
        void Refuse(Action<JsonNode> change) { var altered = header.DeepClone(); change(altered); Should.Throw<ShouldAssertException>(() => RuleIndexMetadataAudit.CheckLegacyAdmission(JsonSerializer.SerializeToElement(altered))); }
        Refuse(h => h["Baseline"]!["IdentityVerified"] = false);
        foreach (string field in new[] { "IdentityVerified", "OrderedIdsVerified", "EffectiveTestAttributesVerified" }) Refuse(h => h["Baseline"]!["HistoricalIdentity"]![field] = false);
        Refuse(h => h["Provenance"]!["SelectedSnapshotVerified"] = false); Refuse(h => h["Provenance"]!["MatchesPinnedArchive"] = false); Refuse(h => h["Provenance"]!["SelectedSnapshot"]!["Verified"] = false);
        Refuse(h => h["Transport"] = "other"); Refuse(h => h["Engine"] = "native"); Refuse(h => h["ProcessingAxes"]!["Validation"] = "validating"); Refuse(h => h["EngineLabelSemantics"] = "other");
        Refuse(h => h["EngineIdentity"]!["Tool"]!["Sha256"] = new string('A', 64));
        string? reportPath = Environment.GetEnvironmentVariable("STX_XML_TEST_RULE_INDEX_REPORT");
        if (reportPath is null) { global::NUnit.Framework.TestContext.Out.WriteLine("Archived rule-index report not supplied; legacy header controls only, no historical execution authentication."); return; }
        Path.IsPathFullyQualified(reportPath).ShouldBeTrue();
        byte[] bytes = ReadBounded(reportPath, CanonicalCorpusAudit.ReportLimit); using var document = ReadReportBytes(bytes);
        string root = CorpusRepository.CorpusRoot, repository = CorpusRepository.Root;
        using var archive = new MatrixArchiveVerification(CorpusRepository.ArchivePath, CanonicalCorpusAudit.ArchiveHash);
        var (originals, catalog) = CanonicalCorpusAudit.BindCatalog(Path.Combine(root, "xmlconf.xml"), archive);
        var overlay = CanonicalCorpusAudit.Overlay(Path.Combine(repository, "tools/XmlConformance/overlays/w3c-20130923-paths.json"));
        string directory = Path.Combine(CorpusRepository.ReportRoot, "rule-index-archived-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        RuleIndexMetadataAudit.CheckActual(document.RootElement, Hash(bytes), originals, catalog, overlay, archive, directory, live: false);
        global::NUnit.Framework.TestContext.Out.WriteLine($"Complete retained rule-index projection, raw matrix SHA {Hash(bytes)}, no historical execution authentication: {directory}");
    }
}

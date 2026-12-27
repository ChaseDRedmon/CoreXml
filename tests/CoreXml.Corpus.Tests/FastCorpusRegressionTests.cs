using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using XmlConformance;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

// Original bytes, not decoded string literals: encoding and BOM rules are part of the corpus.
// Frozen outcome and coverage signatures from the independently qualified 9a98880 reports
// (see docs/CONFORMANCE.md). This is the ordinary public nonvalidating reader regression,
// not a replacement for the independent normative, transport, validity or canonical audits.
public sealed class FastCorpusRegressionTests
{
    [CorpusFact, Category("Corpus")]
    public void Fourth_edition_original_corpus() => Check(true, 1652, 1650, 2,
    [
        "c492cb87ad3e467750ca80d8b61e44a1bac43729fcc42ba77a0cd042c02c6405",
        "c492cb87ad3e467750ca80d8b61e44a1bac43729fcc42ba77a0cd042c02c6405",
        "c492cb87ad3e467750ca80d8b61e44a1bac43729fcc42ba77a0cd042c02c6405",
        "ea508a844cfa9240ee3c013e7e40f398a653f67ff8e83ef7a17acf3c2589cdd1",
        "f5b1d405db6a8b37ef313262eff7ce9d245a8aa5dcffc3ab37146f89817673e4",
        "d6328c3822a4744e251b04788d61a87fde35ab02bd0b4b991c243296c9ed8078",
        "d6328c3822a4744e251b04788d61a87fde35ab02bd0b4b991c243296c9ed8078",
        "aa8d539f9de297bc75de06559e8f179c4d1a6d461e6429ecbf62e4a6beb20c60",
        "aa8d539f9de297bc75de06559e8f179c4d1a6d461e6429ecbf62e4a6beb20c60",
        "a91a370521c9b0c421c9ca501ad8bab3f6e95ed1d8d0bb9a4178bdf86c2aa2ba",
        "eb44f4dc0e7f5d6d3efd1c5b3b5f16bca1d7983e306c8bddab7adae0276d0e39",
        "eb44f4dc0e7f5d6d3efd1c5b3b5f16bca1d7983e306c8bddab7adae0276d0e39"
    ]);

    [CorpusFact, Category("Corpus")]
    public void Fifth_edition_original_corpus() => Check(false, 1718, 1717, 1,
    [
        "06a6a1c071d61e49170c45114661cd302981ab036f6dc9baa48b287e87e6d524",
        "06a6a1c071d61e49170c45114661cd302981ab036f6dc9baa48b287e87e6d524",
        "06a6a1c071d61e49170c45114661cd302981ab036f6dc9baa48b287e87e6d524",
        "06a6a1c071d61e49170c45114661cd302981ab036f6dc9baa48b287e87e6d524",
        "41931a2c000ee52b107b108b4a7e2926c338cf96e440d295fe6a412403adfa9f",
        "34f1810734d109a5ca1c15d211d46bc23f2d1a29fb89ee5f4400286426c1a3d5",
        "34f1810734d109a5ca1c15d211d46bc23f2d1a29fb89ee5f4400286426c1a3d5",
        "aa8d539f9de297bc75de06559e8f179c4d1a6d461e6429ecbf62e4a6beb20c60",
        "aa8d539f9de297bc75de06559e8f179c4d1a6d461e6429ecbf62e4a6beb20c60",
        "a91a370521c9b0c421c9ca501ad8bab3f6e95ed1d8d0bb9a4178bdf86c2aa2ba",
        "eb44f4dc0e7f5d6d3efd1c5b3b5f16bca1d7983e306c8bddab7adae0276d0e39",
        "eb44f4dc0e7f5d6d3efd1c5b3b5f16bca1d7983e306c8bddab7adae0276d0e39"
    ]);

    private void Check(bool fourth, int attempts, int passes, int exclusions, string[] signatures)
    {
        string root = CorpusRepository.CorpusRoot;
        string archive = CorpusRepository.ArchivePath;
        string overlay = Path.Combine(CorpusRepository.Root, "tools/XmlConformance/overlays/w3c-20130923-paths.json");
        string directory = CorpusRepository.ReportRoot;
        Directory.CreateDirectory(directory);
        string report = Path.Combine(directory, $"fast-corpus-{(fourth ? "fourth" : "fifth")}-{Guid.NewGuid():N}.json");
        string[] args = ["--edition-matrix", Path.Combine(root, "xmlconf.xml"), report, "--engine", "production",
            "--all-applicable", "--archive", archive, "--overlay", overlay, "--production-structured-outcomes"];
        if (fourth) args = [.. args, "--production-fourth-edition", "--authenticated-historical-editions"];

        // Call the existing runner inside the test process; no Python or per-case process launch.
        int exit = EditionMatrix.Run(args);
        global::NUnit.Framework.TestContext.Out.WriteLine($"Corpus report: {report}");
        File.Exists(report).ShouldBeTrue($"Corpus runner exited {exit} without a report.");
        byte[] reportBytes = ProductionDtdCorpusAudit.ReadBounded(report, CanonicalCorpusAudit.ReportLimit);
        using var document = ProductionDtdCorpusAudit.ReadReportBytes(reportBytes);
        JsonElement result = document.RootElement;
        (exit == 0).ShouldBeTrue($"Corpus mismatch or harness failure; see {report} (exit {exit}).");
        result.GetProperty("Executions").GetInt32().ShouldBe(attempts);
        var provenance = result.GetProperty("Provenance");
        provenance.GetProperty("ArchiveSha256").GetString().ShouldBe("f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb");
        provenance.GetProperty("MatchesPinnedArchive").GetBoolean().ShouldBeTrue();
        provenance.GetProperty("SelectedSnapshotVerified").GetBoolean().ShouldBeTrue();
        result.GetProperty("ProductionPolicy").GetProperty("ReaderBackend").GetString().ShouldBe("owned-core-reader");
        var rows = result.GetProperty("Rows").EnumerateArray().ToArray();
        string[] profiles = ["XML10-ed1", "XML10-ed2", "XML10-ed3", "XML10-ed4", "XML10-ed5", "XML11-ed1", "XML11-ed2",
            "NS10-ed1", "NS10-ed2", "NS10-ed3", "NS11-ed1", "NS11-ed2"];
        (rows.Select(row => row.GetProperty("Profile").GetProperty("Id").GetString())).ToArray().ShouldBe((profiles).ToArray());
        int passed = 0, excluded = 0;
        for (int i = 0; i < rows.Length; i++)
        {
            var cases = rows[i].GetProperty("Results").EnumerateArray().ToArray();
            cases.Length.ShouldBe(2585);
            var signature = new StringBuilder();
            foreach (var test in cases)
            {
                string status = test.GetProperty("Status").GetString()!;
                string? hash = test.GetProperty("InputSha256").GetString();
                var evaluation = test.GetProperty("ProductionEvaluation");
                if (hash is not null)
                {
                    if (string.Equals(status, "pass", StringComparison.Ordinal)) passed++;
                    else if (string.Equals(status, "policy-excluded", StringComparison.Ordinal)) excluded++;
                }
                signature.Append(test.GetProperty("Ordinal").GetInt32().ToString(CultureInfo.InvariantCulture)).Append('\t')
                    .Append(test.GetProperty("Id").GetString()).Append('\t')
                    .Append(status).Append('\t').Append(test.GetProperty("CoverageStatus").GetString()).Append('\t')
                    .Append(test.GetProperty("ExecutionStatus").GetString()).Append('\t').Append(hash).Append('\t')
                    .Append(evaluation.ValueKind == JsonValueKind.Null ? null : evaluation.GetProperty("Outcome").GetString()).Append('\n');
            }
            string actual = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(signature.ToString())));
            string.Equals(signatures[i], actual, StringComparison.Ordinal).ShouldBeTrue($"{profiles[i]} case identity/coverage/outcome changed; expected {signatures[i]}, observed {actual}. See {report}.");
        }
        passed.ShouldBe(passes);
        excluded.ShouldBe(exclusions);
        if (fourth)
        {
            string auditDirectory = Path.Combine(directory, $"fourth-matrix-audit-{Guid.NewGuid():N}"); Directory.CreateDirectory(auditDirectory);
            FourthMatrixAudit.Run(report, args, root, archive, overlay, auditDirectory);
            global::NUnit.Framework.TestContext.Out.WriteLine($"Fourth original/capped matrix and finite positive-rule audit: {auditDirectory}");
        }
        else
        {
            using var originalArchive = new MatrixArchiveVerification(archive, CanonicalCorpusAudit.ArchiveHash);
            var (originals, catalog) = CanonicalCorpusAudit.BindCatalog(Path.Combine(root, "xmlconf.xml"), originalArchive);
            var overlayIdentity = CanonicalCorpusAudit.Overlay(overlay);
            string bindingDirectory = Path.Combine(directory, $"rule-binding-fifth-{Guid.NewGuid():N}"); Directory.CreateDirectory(bindingDirectory);
            RuleIndexMetadataAudit.CheckActual(result, ProductionDtdCorpusAudit.Hash(reportBytes), originals, catalog, overlayIdentity, originalArchive, bindingDirectory);
            RuleIndexFileContractTests.CheckActual(report, archive, bindingDirectory);
            global::NUnit.Framework.TestContext.Out.WriteLine($"Complete rule index and archive binding of existing Fifth report: {bindingDirectory}");
            string transportDirectory = Path.Combine(directory, $"production-owned-transport-{Guid.NewGuid():N}"); Directory.CreateDirectory(transportDirectory);
            ProductionTransportAuditTests.AuditPair(result, report, args, true, originals, catalog, overlayIdentity, originalArchive, transportDirectory);
            global::NUnit.Framework.TestContext.Out.WriteLine($"Owned Fifth ordinary/three-byte transport comparisons: {transportDirectory}");
        }
        global::NUnit.Framework.TestContext.Out.WriteLine($"{attempts} original-byte executions: {passed} passed, {excluded} policy exclusions; all 2585 catalog identities retained per profile.");
    }
}

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using XmlConformance;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

// Catalog identities only, frozen from the independently qualified 9a98880
// canonical OUTPUT batches. The original golden XML bytes remain in the pinned archive.
public sealed class CorpusCanonicalTests
{
    private static readonly string[] Cases =
    [
        "valid-sa-001", "valid-sa-002", "valid-sa-003", "valid-sa-004", "valid-sa-005",
        "valid-sa-006", "valid-sa-007", "valid-sa-008", "valid-sa-009", "valid-sa-010",
        "valid-sa-011", "valid-sa-013", "valid-sa-014", "valid-sa-015", "valid-sa-016",
        "valid-sa-017", "valid-sa-018", "valid-sa-019", "valid-sa-020", "valid-sa-021",
        "valid-sa-022", "valid-sa-023", "valid-sa-024", "valid-sa-025", "valid-sa-026",
        "valid-sa-027", "valid-sa-028", "valid-sa-029", "valid-sa-030", "valid-sa-031",
        "valid-sa-032", "valid-sa-033", "valid-sa-034", "valid-sa-035", "valid-sa-036",
        "valid-sa-017a", "valid-sa-037", "valid-sa-038", "valid-sa-039", "valid-sa-040",
        "valid-sa-041", "valid-sa-042", "valid-sa-043", "valid-sa-044", "valid-sa-045",
        "valid-sa-046", "valid-sa-047", "valid-sa-048", "valid-sa-049", "valid-sa-050",
        "valid-sa-051", "valid-sa-052", "valid-sa-053", "valid-sa-054", "valid-sa-055",
        "valid-sa-056", "valid-sa-057", "valid-sa-058", "valid-sa-059", "valid-sa-060",
        "valid-sa-061", "valid-sa-062", "valid-sa-063", "valid-sa-064", "valid-sa-065",
        "valid-sa-066", "valid-sa-067", "valid-sa-068", "valid-sa-069", "valid-sa-071",
        "valid-sa-072", "valid-sa-073", "valid-sa-074", "valid-sa-075", "valid-sa-076",
        "valid-sa-077", "valid-sa-078", "valid-sa-079", "valid-sa-080", "valid-sa-081",
        "valid-sa-082", "valid-sa-083", "valid-sa-084", "valid-sa-085", "valid-sa-086",
        "valid-sa-087", "valid-sa-088", "valid-sa-089", "valid-sa-090", "valid-sa-091",
        "valid-sa-092", "valid-sa-093", "valid-sa-094", "valid-sa-095", "valid-sa-096",
        "valid-sa-098", "valid-sa-099", "valid-sa-100", "valid-sa-101", "valid-sa-102",
        "valid-sa-103", "valid-sa-104", "valid-sa-105", "valid-sa-106", "valid-sa-107",
        "valid-sa-108", "valid-sa-109", "valid-sa-110", "valid-sa-111", "valid-sa-112",
        "valid-sa-113", "valid-sa-114", "valid-sa-115", "valid-sa-116", "valid-sa-117",
        "valid-sa-118", "valid-sa-119", "dtd00", "dtd01", "element",
        "required00", "sa01", "sa02", "v-sgml01", "v-lang01",
        "v-lang02", "v-lang03", "v-lang04", "v-lang05", "v-lang06",
        "v-pe03", "ibm-valid-P01-ibm01v01.xml", "ibm-valid-P09-ibm09v01.xml", "ibm-valid-P09-ibm09v02.xml", "ibm-valid-P09-ibm09v04.xml",
        "ibm-valid-P10-ibm10v01.xml", "ibm-valid-P10-ibm10v02.xml", "ibm-valid-P10-ibm10v03.xml", "ibm-valid-P10-ibm10v04.xml", "ibm-valid-P10-ibm10v05.xml",
        "ibm-valid-P10-ibm10v06.xml", "ibm-valid-P10-ibm10v07.xml", "ibm-valid-P10-ibm10v08.xml", "ibm-valid-P11-ibm11v01.xml", "ibm-valid-P11-ibm11v02.xml",
        "ibm-valid-P14-ibm14v01.xml", "ibm-valid-P14-ibm14v02.xml", "ibm-valid-P14-ibm14v03.xml", "ibm-valid-P15-ibm15v01.xml", "ibm-valid-P15-ibm15v02.xml",
        "ibm-valid-P15-ibm15v03.xml", "ibm-valid-P15-ibm15v04.xml", "ibm-valid-P16-ibm16v01.xml", "ibm-valid-P16-ibm16v02.xml", "ibm-valid-P16-ibm16v03.xml",
        "ibm-valid-P17-ibm17v01.xml", "ibm-valid-P18-ibm18v01.xml", "ibm-valid-P19-ibm19v01.xml", "ibm-valid-P20-ibm20v01.xml", "ibm-valid-P20-ibm20v02.xml",
        "ibm-valid-P21-ibm21v01.xml", "ibm-valid-P22-ibm22v01.xml", "ibm-valid-P22-ibm22v02.xml", "ibm-valid-P22-ibm22v03.xml", "ibm-valid-P22-ibm22v04.xml",
        "ibm-valid-P22-ibm22v05.xml", "ibm-valid-P22-ibm22v06.xml", "ibm-valid-P22-ibm22v07.xml", "ibm-valid-P23-ibm23v01.xml", "ibm-valid-P23-ibm23v02.xml",
        "ibm-valid-P23-ibm23v03.xml", "ibm-valid-P23-ibm23v04.xml", "ibm-valid-P23-ibm23v05.xml", "ibm-valid-P23-ibm23v06.xml", "ibm-valid-P24-ibm24v01.xml",
        "ibm-valid-P24-ibm24v02.xml", "ibm-valid-P25-ibm25v01.xml", "ibm-valid-P25-ibm25v02.xml", "ibm-valid-P25-ibm25v03.xml", "ibm-valid-P25-ibm25v04.xml",
        "ibm-valid-P26-ibm26v01.xml", "ibm-valid-P27-ibm27v01.xml", "ibm-valid-P27-ibm27v02.xml", "ibm-valid-P27-ibm27v03.xml", "ibm-valid-P28-ibm28v01.xml",
        "ibm-valid-P29-ibm29v01.xml", "ibm-valid-P33-ibm33v01.xml", "ibm-valid-P34-ibm34v01.xml", "ibm-valid-P35-ibm35v01.xml", "ibm-valid-P36-ibm36v01.xml",
        "ibm-valid-P37-ibm37v01.xml", "ibm-valid-P38-ibm38v01.xml", "ibm-valid-P39-ibm39v01.xml", "ibm-valid-P40-ibm40v01.xml", "ibm-valid-P41-ibm41v01.xml",
        "ibm-valid-P42-ibm42v01.xml", "ibm-valid-P43-ibm43v01.xml", "ibm-valid-P44-ibm44v01.xml", "ibm-valid-P45-ibm45v01.xml", "ibm-valid-P47-ibm47v01.xml",
        "ibm-valid-P51-ibm51v01.xml", "ibm-valid-P52-ibm52v01.xml", "ibm-valid-P54-ibm54v02.xml", "ibm-valid-P54-ibm54v03.xml", "ibm-valid-P55-ibm55v01.xml",
        "ibm-valid-P56-ibm56v01.xml", "ibm-valid-P56-ibm56v02.xml", "ibm-valid-P56-ibm56v03.xml", "ibm-valid-P56-ibm56v04.xml", "ibm-valid-P56-ibm56v05.xml",
        "ibm-valid-P56-ibm56v06.xml", "ibm-valid-P56-ibm56v07.xml", "ibm-valid-P56-ibm56v08.xml", "ibm-valid-P56-ibm56v09.xml", "ibm-valid-P56-ibm56v10.xml",
        "ibm-valid-P57-ibm57v01.xml", "ibm-valid-P58-ibm58v01.xml", "ibm-valid-P58-ibm58v02.xml", "ibm-valid-P59-ibm59v01.xml", "ibm-valid-P59-ibm59v02.xml",
        "ibm-valid-P60-ibm60v01.xml", "ibm-valid-P60-ibm60v02.xml", "ibm-valid-P60-ibm60v03.xml", "ibm-valid-P60-ibm60v04.xml", "ibm-valid-P66-ibm66v01.xml",
        "ibm-valid-P67-ibm67v01.xml", "ibm-valid-P82-ibm82v01.xml"
    ];

    [CorpusFact, Category("Corpus")]
    public void Original_second_form_golden_outputs_preserve_exact_known_results()
    {
        Cases.Length.ShouldBe(227);
        Cases.Distinct(StringComparer.Ordinal).Count().ShouldBe(227);
        string root = CorpusRepository.CorpusRoot, manifest = Path.Combine(root, "xmlconf.xml"), archivePath = CorpusRepository.ArchivePath;
        string overlay = Path.Combine(CorpusRepository.Root, "tools/XmlConformance/overlays/w3c-20130923-paths.json");
        string directory = Path.Combine(CorpusRepository.ReportRoot, $"canonical-audit-{Guid.NewGuid():N}"); Directory.CreateDirectory(directory);
        global::NUnit.Framework.TestContext.Out.WriteLine($"Canonical audit: {directory}");
        using var archive = new MatrixArchiveVerification(archivePath, CanonicalCorpusAudit.ArchiveHash);
        var (originals, snapshot) = CanonicalCorpusAudit.BindCatalog(manifest, archive);
        var correction = CanonicalCorpusAudit.Overlay(overlay);
        string? baseline = CanonicalCorpusAudit.HistoricalBaseline();
        string referencePath = Path.Combine(directory, "reference.json");
        string[] referenceArgs = ["--edition-matrix", manifest, referencePath, "--overlay", overlay, "--archive", archivePath];
        if (baseline is not null) referenceArgs = [.. referenceArgs, "--baseline-report", baseline];
        EditionMatrix.Run(referenceArgs).ShouldBe(0);
        long consumed = new FileInfo(referencePath).Length;
        using var reference = ProductionDtdCorpusAudit.ReadReport(referencePath, CanonicalCorpusAudit.ReportLimit);
        var inventory = CanonicalCorpusAudit.CheckReferenceAndSelect(reference.RootElement, manifest, correction, snapshot, originals, baseline is not null);
        var selected = inventory.Where(r => r.Eligible).ToArray(); (selected.Select(r => r.Id)).ToArray().ShouldBe((Cases).ToArray());
        // Persist every excluded disposition before rendering any selected bytes.
        using (var file = new FileStream(Path.Combine(directory, "inventory.json"), FileMode.CreateNew)) JsonSerializer.Serialize(file, inventory);
        RuleIndexArchiveAudit.CheckActual(reference.RootElement, originals, archive, correction, directory, inventory: true);
        int bindingRefusals = RuleIndexArchiveContractTests.Check(originals, archive, correction, directory);
        global::NUnit.Framework.TestContext.Out.WriteLine($"{bindingRefusals} rule archive metadata refusals; nine synthetic overlay receipt controls.");
        global::NUnit.Framework.TestContext.Out.WriteLine(baseline is null ? "Current authenticated reference inventory; historical baseline bytes not supplied. Frozen independent catalog/coverage oracle checked." : "Exact supplied historical baseline identity checked with current authenticated reference inventory.");
        var signature = new StringBuilder();
        int passes = 0;
        var mismatches = new List<string>();
        int batchOrdinal = 0;
        var outcomes = new Dictionary<string, (string Status, string Detail)>(StringComparer.Ordinal);
        foreach (var batch in selected.Chunk(32))
        {
            string path = Path.Combine(directory, $"batch-{batchOrdinal++:0000}.json");
            string[] args = ["--canonical-dtd", manifest, path, "--overlay", overlay,
                .. batch.SelectMany(row => new[] { "--case", row.Id, "OUTPUT" })];
            int exit = CanonicalComparison.Run(args);
            global::NUnit.Framework.TestContext.Out.WriteLine($"Canonical report: {path}");
            (exit is 0 or 1 && File.Exists(path)).ShouldBeTrue();
            consumed += new FileInfo(path).Length; (consumed <= CanonicalCorpusAudit.AggregateLimit).ShouldBeTrue();
            using var document = ProductionDtdCorpusAudit.ReadReport(path, CanonicalCorpusAudit.ReportLimit);
            CanonicalCorpusAudit.CheckBatch(document.RootElement, manifest, correction, batch, archive, exit);
            if (batchOrdinal == 1)
            {
                // The old wire signature alone would not detect a forged path
                // with unchanged reported member identities. Reject that metadata.
                var altered = JsonNode.Parse(document.RootElement.GetRawText())!;
                altered["Results"]![0]!["ExpectedPath"] = Path.Combine(root, "different-report-path");
                Should.Throw<ShouldAssertException>(() => CanonicalCorpusAudit.CheckBatch(JsonSerializer.SerializeToElement(altered), manifest, correction, batch, archive, exit));
            }
            var rows = document.RootElement.GetProperty("Results").EnumerateArray().ToArray();
            (rows.Select(r => r.GetProperty("Id").GetString())).ToArray().ShouldBe((batch.Select(r => r.Id)).ToArray());
            foreach (var row in rows)
            {
                string id = row.GetProperty("Id").GetString()!;
                string status = row.GetProperty("Status").GetString()!;
                row.GetProperty("Attribute").GetString().ShouldBe("OUTPUT");
                (status is "pass" or "mismatch").ShouldBeTrue($"Unexpected {id}: {status}");
                outcomes.Add(id, (status, row.GetProperty("Detail").GetString()!));
                if (string.Equals(status, "pass", StringComparison.Ordinal)) passes++;
                else mismatches.Add(id);
                signature.Append(id).Append('\t').Append("OUTPUT").Append('\t').Append(status);
                foreach (string field in new[] { "Input", "Expected", "Actual" })
                {
                    var identity = row.GetProperty(field);
                    signature.Append('\t').Append(identity.GetProperty("Length").GetInt32().ToString(CultureInfo.InvariantCulture))
                        .Append('\t').Append(identity.GetProperty("Sha256").GetString());
                }
                var difference = row.GetProperty("FirstDifferingByte");
                signature.Append('\t').Append(difference.ValueKind == JsonValueKind.Null ? "" : difference.GetInt32().ToString(CultureInfo.InvariantCulture)).Append('\n');
            }
            exit.ShouldBe(rows.All(r => string.Equals(r.GetProperty("Status").GetString(), "pass", StringComparison.Ordinal)) ? 0 : 1);
        }
        // These historical golden mismatches are known limitations, not conformance passes.
        passes.ShouldBe(225);
        (mismatches).ToArray().ShouldBe((new[] { "sa02", "ibm-valid-P29-ibm29v01.xml" }).ToArray());
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(signature.ToString()))).ShouldBe("bb56ebda85a7bfc6340774119de62a034dcffb4db6960087d0d6c8ea0aad2647");
        var summary = inventory.Select(row => outcomes.TryGetValue(row.Id, out var outcome) ? row with { Status = outcome.Status, Detail = outcome.Detail } : row).ToArray();
        CanonicalCorpusAudit.WriteSummary(Path.Combine(directory, "summary.json"), summary);
        var draft = CanonicalDraftRulesAudit.Bind(originals, archive);
        CanonicalDraftRulesAudit.Run(draft, manifest, overlay, directory);
        CanonicalDraftRulesContractTests.CheckMetadata(draft);
        global::NUnit.Framework.TestContext.Out.WriteLine("227 pinned original OUTPUT comparisons: 225 exact matches, two retained known mismatches; 2358 not evaluated. Both separate DRAFT 1 actual byte projections match without changing the historical mismatches.");
    }
}

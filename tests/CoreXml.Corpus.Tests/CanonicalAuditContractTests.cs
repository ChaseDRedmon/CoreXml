using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using static CoreXml.Tests.CanonicalCorpusAudit;
using static CoreXml.Tests.ProductionDtdCorpusAudit;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// Offline synthetic metadata controls. No XML input, parser or renderer invocation.
public sealed class CanonicalAuditContractTests
{
    [Test, Category("Corpus")]
    public void Inventory_reference_supplementary_evidence_is_refused_before_selection()
    {
        foreach (string? generation in new string?[] { null, "historical-native-reader-source-v1", "consolidated-core-reader-source-v2" })
        {
            var (reference, overlay, snapshot) = Reference(generation);
            int selectionCalls = 0;
            var sentinel = new InvalidOperationException("selection reached");
            InventoryRow[] Selection(JsonElement _, Original[] originals)
            { originals.ShouldBeEmpty(); selectionCalls++; throw sentinel; }
            InventoryRow[] Check(JsonNode report) => CheckReferenceAndSelect(Element(report), "/synthetic/manifest", overlay, snapshot,
                [], historicalBaseline: true, live: false, select: Selection);
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Check(reference)).ShouldBeSameAs(sentinel);
            var explicitNull = reference.DeepClone(); explicitNull["OptionalEncodingProbe"] = null; explicitNull["InternalDtdValidityProbe"] = null;
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Check(explicitNull)).ShouldBeSameAs(sentinel);
            foreach (string field in new[] { "OptionalEncodingProbe", "InternalDtdValidityProbe" })
            foreach (JsonNode value in new JsonNode[] { new JsonObject(), new JsonArray(), false, Node(new { Status = "not-run" }) })
            {
                var changed = reference.DeepClone(); changed[field] = value.DeepClone();
                Should.Throw<ShouldAssertException>(() => Check(changed));
            }
            foreach (Action<JsonNode> change in new Action<JsonNode>[]
            {
                r => r["Executions"] = true, r => r["Executions"] = 1, r => r["Transport"] = "decoded", r => r["BehaviorSelection"] = "selected-ids",
                r => r["SelectedCases"] = new JsonArray("fixture"), r => r["ProcessingAxes"]!["Dtd"] = "internal-allowed",
                r => r["ProcessingAxes"]!["Transport"] = "stream", r => r["Provenance"]!["SelectedSnapshotVerified"] = false,
                r => r["Baseline"]!["IdentityVerified"] = false, r => r["Baseline"]!["HistoricalIdentity"]!["ReportSha256"] = new string('a', 64)
            })
            {
                var changed = reference.DeepClone(); change(changed); Should.Throw<ShouldAssertException>(() => Check(changed));
            }
            foreach (var (field, value) in new (string, JsonNode?)[]
            {
                ("InputSha256", new string('0', 64)), ("ExecutionStatus", "pass"), ("ProductionEvaluation", new JsonObject()), ("EventEvaluation", new JsonObject())
            })
            {
                var changed = reference.DeepClone(); var row = Node(new { InputSha256 = (string?)null, ExecutionStatus = "not-run" });
                row[field] = value?.DeepClone(); changed["Rows"]![0]!["Results"] = new JsonArray(row);
                Should.Throw<ShouldAssertException>(() => Check(changed));
            }
            // Exactly the two positive metadata controls may reach selection.
            selectionCalls.ShouldBe(2);
            if (generation is not null)
            {
                foreach (string? framework in new string?[] { null, "" })
                {
                    var wrong = reference.DeepClone(); wrong["EngineIdentity"]!["Runtime"]!["Framework"] = framework;
                    Should.Throw<ShouldAssertException>(() => Check(wrong));
                }
                // Archived file hashes are metadata only; the same synthetic
                // identity cannot pass the genuine current file assertions.
                Should.Throw<ShouldAssertException>(() => CheckReference(Element(reference), "/synthetic/manifest", overlay, snapshot, historicalBaseline: true, live: true));
            }
            var ordinary = reference.DeepClone(); ordinary["Baseline"]!["IdentityVerified"] = false;
            ordinary["Baseline"]!["HistoricalIdentity"] = null; ordinary["Baseline"]!["TransitionLedger"] = null;
            CheckReference(Element(ordinary), "/synthetic/manifest", overlay, snapshot, historicalBaseline: false, live: false);
            ordinary["Baseline"]!["HistoricalIdentity"] = Node(new { ReportSha256 = BaselineHash });
            Should.Throw<ShouldAssertException>(() => CheckReference(Element(ordinary), "/synthetic/manifest", overlay, snapshot, historicalBaseline: false, live: false));
        }
    }

    [Test, Category("Corpus")]
    public void Canonical_pass_mismatch_and_failed_render_metadata_are_not_interchangeable()
    {
        var expected = Identity("abc"u8.ToArray());
        var different = Identity("abd"u8.ToArray());
        JsonNode Row(string status = "pass", JsonNode? actual = null, int? offset = null) => Node(new { Status = status, Expected = expected, Actual = actual ?? expected, FirstDifferingByte = offset });
        CheckComparison(Element(Row()));
        Reject(Row(actual: different)); Reject(Row(offset: 0));
        CheckComparison(Element(Row("mismatch", different, 2)));
        Reject(Row("mismatch")); Reject(Row("mismatch", different)); Reject(Row("mismatch", different, 3));
        var boolean = Row("mismatch", different, 2); boolean["FirstDifferingByte"] = true; Reject(boolean);
        Reject(Row("unsupported", different, 0));
        foreach (string status in new[] { "unsupported", "resource-limit", "parse-error", "invalid-input", "invalid-selection" })
        {
            var row = Row(status); row["Actual"] = null; CheckComparison(Element(row));
            var changed = row.DeepClone(); changed["Actual"] = expected.DeepClone(); Reject(changed);
            changed = row.DeepClone(); changed["FirstDifferingByte"] = 0; Reject(changed);
        }
        CheckComparison(Element(Row("mismatch", Identity("ab"u8.ToArray()), 2)));
        CheckComparison(Element(Row("mismatch", Identity("abcd"u8.ToArray()), 3)));
        foreach (var (bytes, offset) in new[] { ("ab", 3), ("abcd", 4), ("abd", 3), ("abd", -1) })
            Reject(Row("mismatch", Identity(System.Text.Encoding.UTF8.GetBytes(bytes)), offset));
        foreach (var (field, value) in new (string, JsonNode?)[] { ("Length", true), ("Length", -1), ("Sha256", new string('G', 64)), ("Extra", null) })
        {
            var actual = different.DeepClone(); actual[field] = value?.DeepClone(); Reject(Row("mismatch", actual, 2));
        }
    }

    [Test, Category("Corpus")]
    public void Canonical_selection_requires_the_exact_pinned_order_not_only_counts()
    {
        ArchiveHash.ShouldBe("f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb");
        SelectionHash.ShouldBe("3ab9ed015507911a0f8af59635dbfcfa3a154ed30ba562227f5f7829d295d310");
        BaselineHash.ShouldBe("0054ebf2fd13167a980611c8646d4b26a88a611d5b1d4ca0c9247d0f37953beb");
        var inventory = Enumerable.Range(0, 366).Select(i => new InventoryRow(i.ToString(CultureInfo.InvariantCulture), new Dictionary<string, string>(StringComparer.Ordinal) { ["TYPE"] = "valid", ["OUTPUT"] = "x" }, null, null, true, [])).ToArray();
        foreach (int count in new[] { 0, 227, 226, 366 })
            Should.Throw<ShouldAssertException>(() => ValidateSelection(inventory, inventory.Take(count).Select(r => r.Id).ToArray()));
    }

    private static (JsonNode Report, JsonElement Overlay, JsonElement Snapshot) Reference(string? generation)
    {
        var overlay = Node(new { Correction = new JsonObject(), CaseIds = Enumerable.Range(1, 6).Select(i => $"hst-bh-{i:000}").Concat(Enumerable.Range(7, 3).Select(i => $"hst-lhs-{i:000}")) });
        var snapshot = Node(new { Metadata = "synthetic snapshot identity" });
        var report = Node(new { Mode = "edition-matrix", Manifest = "/synthetic/manifest", ManifestSha256 = "a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52", AppliedOverlay = overlay,
            Engine = "none-inventory-only", Transport = "none", BehaviorSelection = "inventory", SelectedCases = Array.Empty<string>(), Executions = 0, ProcessingAxes = new { Dtd = "not-run", Transport = "none" },
            Baseline = new { HistoricalIdentity = new { ReportSha256 = BaselineHash }, IdentityVerified = true }, Provenance = new { SelectedSnapshotVerified = true, ArchiveSha256 = ArchiveHash, ExtractedCorpusVerified = false, SelectedSnapshot = snapshot },
            Rows = new[] { new { Profile = new { Id = "XML10-ed5", ProcessingCombination = "XML10-ed5/NS10-ed3" }, Results = Array.Empty<object>() } } });
        if (generation is not null)
        {
            var identity = DiagnosticAuditContractTests.Routing(generation)["HistoricalReaderProvenance"]!["Identity"]!.DeepClone();
            identity["Engine"] = "none-inventory-only"; identity["Components"] = new JsonArray();
            report["Runtime"] = identity["Runtime"]!["Framework"]!.DeepClone(); report["RoutingContract"] = generation;
            report["EngineLabelSemantics"] = "Engine is a logical selection key. production with --production-native-reader is the nonshipping historical native control, not the shipping owned factory; EngineIdentity.Components records the actual route. Other engines retain their existing meaning.";
            report["EngineIdentity"] = identity;
        }
        return (report, Element(overlay), Element(snapshot));
    }
    private static JsonNode Identity(byte[] bytes) => Node(new { Length = bytes.Length, Sha256 = Hash(bytes) });
    private static JsonNode Node<T>(T value) => JsonSerializer.SerializeToNode(value)!;
    private static JsonElement Element(JsonNode node) => JsonSerializer.SerializeToElement(node);
    private static void Reject(JsonNode row)
    {
        var failure = TestRecord.Exception(() => CheckComparison(Element(row)));
        (failure is ShouldAssertException or InvalidOperationException or KeyNotFoundException or FormatException or JsonException).ShouldBeTrue(            $"Expected comparison metadata refusal; observed {failure}.");
    }
}

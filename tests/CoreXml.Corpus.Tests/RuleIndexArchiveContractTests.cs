using System.Text.Json;
using System.Text.Json.Nodes;
using XmlConformance;
using static CoreXml.Tests.ProductionDtdCorpusAudit;
using static CoreXml.Tests.CorpusEditionAuditTests;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// Called by the canonical inventory fact after actual reference verification.
// These are synthetic report metadata, not parser or runtime observations.
internal static class RuleIndexArchiveContractTests
{
    internal static int Check(CanonicalCorpusAudit.Original[] originals, MatrixArchiveVerification archive, JsonElement overlay, string directory)
    {
        var matrix = Node(new { AppliedOverlay = overlay, Provenance = new { SelectedSnapshot = new { Members = Array.Empty<object>() } },
            Rows = new[] { "XML10-ed5", "NS10-ed3" }.Select(target => new { Profile = new { Id = target }, Results = originals.Select((o, i) => new { o.Id, o.Attributes, Ordinal = i + 1, Status = "not-run", InputSha256 = (string?)null, ExecutionStatus = "not-run" }) }) });
        string baseline = matrix.ToJsonString(); int rejected = 0;
        JsonElement Bind(JsonNode report, bool outputs = false, IReadOnlyDictionary<string, JsonElement>? overrides = null) =>
            RuleIndexArchiveAudit.Bind(Element(report), originals, archive, overlay, fixtureOutputs: outputs, verifySnapshot: false, pinOverrides: overrides);
        void Refuse(Action action) { Reject(action); rejected++; }
        var bound = Bind(matrix, true); matrix.ToJsonString().ShouldBe(baseline);
        CanonicalHash(bound).ShouldBe("4a1287d00304b4478db797c483cfd4734f36af314f33fb6a07588e980ae65ce6");
        var legacy = Bind(matrix); CanonicalHash(legacy).ShouldBe("93a42dd9dac8889ef8bf64740cb94dd4a32c6ba5f5341b2224312ba423a8a658");
        bound.GetProperty("Profiles").EnumerateArray().ShouldAllMatch(p => p.GetProperty("Bindings").EnumerateArray().ShouldBeEmpty());
        var legacySource = legacy.GetProperty("StaticFixtureSourceVerification"); legacySource.TryGetProperty("HistoricalOutputScope", out _).ShouldBeFalse();
        legacySource.GetProperty("Fixtures").EnumerateArray().ShouldAllMatch(f => f.TryGetProperty("HistoricalOutput", out _).ShouldBeFalse());
        Write("rule-binding-metadata-input.json", Element(matrix)); Write("rule-binding-metadata-outputs.json", bound); Write("rule-binding-metadata-legacy.json", legacy);
        foreach (string id in new[] { "valid-sa-001", "not-wf-sa-001" })
        {
            var pin = JsonNode.Parse(RuleIndexArchiveAudit.ExplicitPins[id].GetRawText())!;
            var fixtures = bound.GetProperty("StaticFixtureSourceVerification").GetProperty("Fixtures");
            var actual = fixtures.EnumerateArray().Where(f => string.Equals(Get(f, "Id"), id, StringComparison.Ordinal)).ShouldHaveSingleItem().GetProperty("HistoricalOutput");
            var alternatives = new List<JsonNode?> { new JsonObject(), new JsonArray(), "OUTPUT" };
            if (actual.ValueKind == JsonValueKind.Null)
            {
                alternatives.Add(Node(new { Member = pin["Member"], Bytes = 0, Sha256 = new string('0', 64) }));
            }
            else
            {
                alternatives.Add(null);
                var actualNode = JsonNode.Parse(actual.GetRawText())!;
                foreach (var (field, value) in new (string, JsonNode?)[]
                {
                    ("Member", pin["Member"]!.DeepClone()), ("Bytes", actual.GetProperty("Bytes").GetInt32() + 1), ("Sha256", new string('0', 64)),
                    ("Extra", "not an identity"), ("Bytes", JsonNode.Parse(actual.GetProperty("Bytes").GetInt32().ToString(System.Globalization.CultureInfo.InvariantCulture) + ".0"))
                }) { var changed = actualNode.DeepClone(); changed[field] = value?.DeepClone(); alternatives.Add(changed); }
            }
            foreach (var wrong in alternatives)
            {
                var changed = pin.DeepClone(); changed["HistoricalOutput"] = wrong?.DeepClone();
                Refuse(() => Bind(matrix, true, new Dictionary<string, JsonElement>(StringComparer.Ordinal) { [id] = Element(changed) }));
            }
            if (string.Equals(id, "valid-sa-001", StringComparison.Ordinal))
            {
                var omitted = pin.DeepClone(); omitted.AsObject().Remove("HistoricalOutput");
                Equal(bound, Bind(matrix, true, new Dictionary<string, JsonElement>(StringComparer.Ordinal) { [id] = Element(omitted) }));
                foreach (Action<JsonNode> change in new Action<JsonNode>[]
                {
                    p => p["Member"] = "xmlconf/xmltest/valid/sa/002.xml", p => p["Sha256"] = new string('0', 64), p => p["CatalogAttributes"]!["OUTPUT"] = "",
                    p => p["RequiredCompanions"] = new JsonArray(Node(new { Member = p["Member"], Bytes = 0, Sha256 = new string('0', 64) }))
                })
                {
                    var changed = pin.DeepClone(); change(changed);
                    Refuse(() => Bind(matrix, true, new Dictionary<string, JsonElement>(StringComparer.Ordinal) { [id] = Element(changed) }));
                }
            }
        }
        var wrongOverlay = matrix.DeepClone(); wrongOverlay["AppliedOverlay"]!["CaseIds"] = new JsonArray(wrongOverlay["AppliedOverlay"]!["CaseIds"]!.AsArray().Reverse().Select(n => n!.DeepClone()).ToArray());
        Refuse(() => Bind(wrongOverlay, true)); wrongOverlay = matrix.DeepClone(); wrongOverlay["AppliedOverlay"]!["Correction"] = new JsonObject(); Refuse(() => Bind(wrongOverlay, true));

        // Exact old nine-case synthetic overlay observation pins. No parser
        // invocation or source reconstruction; only original archive metadata.
        (int Bytes, string Sha256)[] pins =
        [
            (108, "b2ca9dde9200bcdaefa3283086042873e4324c7bfac24f020fef8dc3acafc6fc"),
            (108, "7481b3fc7c50b7adb7ff28a82664ec7293c1453f042a9b7f4da0eb3dcc3a97b5"),
            (108, "1227d4d627648bd055521a734caeb3ee1aee65af27a4f570b23b6433bd56e27a"),
            (108, "e350568ae35e236404b102baf397d754e2750d708e06cf7f289dc1c5315292dd"),
            (90, "c930086b623e842c8ba1ad0463f026b0059a9c301eaef4762a71ea9e9cf698fd"),
            (72, "72e049020e89f3d3aa9557294feff27bc67f4e35f277d772c3e25f41fe055791"),
            (51, "0fcc1fc486096eda1651958a907dfaa8c10c9602ba2c0e506dd4db19853d68ce"),
            (86, "b79f9e33fed1756114406089b89d7dd77edd7d5e10512703c6d35cd1281f8783"),
            (31, "56e5b24929e94ad20dd3c8038391554253fd7a26cd5cb2c14078b939fad09375")
        ];
        var observed = matrix.DeepClone(); var members = observed["Provenance"]!["SelectedSnapshot"]!["Members"]!.AsArray();
        var expected = new List<object>(); int i = 0;
        foreach (var idElement in overlay.GetProperty("CaseIds").EnumerateArray())
        {
            string id = idElement.GetString()!; int ordinal = Array.FindIndex(originals, o => string.Equals(o.Id, id, StringComparison.Ordinal)); (ordinal >= 0).ShouldBeTrue();
            var row = observed["Rows"]![0]!["Results"]![ordinal]!; var pin = pins[i]; string file = FormattableString.Invariant($"{++i:000}.xml");
            string member = "xmlconf/eduni/misc/" + file;
            row["InputSha256"] = pin.Sha256; row["Status"] = "unverified"; row["ExecutionStatus"] = "indeterminate"; row["CoverageStatus"] = "applicable";
            members.Add(Node(new { Member = member, pin.Bytes, pin.Sha256 }));
            expected.Add(new { Ordinal = ordinal + 1, Id = id, CatalogInputMember = "xmlconf/eduni/namespaces/misc/" + file, Member = member, pin.Bytes, pin.Sha256 });
        }
        var overlayBinding = Bind(observed); Equal(JsonSerializer.SerializeToElement(expected), overlayBinding.GetProperty("Profiles")[0].GetProperty("Bindings"));
        overlayBinding.GetProperty("Profiles")[1].GetProperty("Bindings").EnumerateArray().ShouldBeEmpty();
        Write("rule-binding-overlay-input.json", Element(observed)); Write("rule-binding-overlay-metadata.json", overlayBinding);
        foreach (var (field, value) in new (string, JsonNode?)[] { ("Member", "xmlconf/eduni/misc/002.xml"), ("Bytes", 109), ("Sha256", new string('0', 64)) })
        {
            var changed = observed.DeepClone(); changed["Provenance"]!["SelectedSnapshot"]!["Members"]![0]![field] = value?.DeepClone(); Refuse(() => Bind(changed));
        }
        foreach (string status in new[] { "pass", "fail" })
        {
            var changed = observed.DeepClone(); changed["Rows"]![0]!["Results"]![0]!["Status"] = status; Refuse(() => Bind(changed));
        }
        matrix.ToJsonString().ShouldBe(baseline);
        Write("rule-binding-metadata-controls.json", JsonSerializer.SerializeToElement(new { Rejected = rejected, OverlayObservations = 9, Claim = "Synthetic report metadata only; no execution or normative credit." }));
        return rejected;

        void Write(string name, JsonElement value)
        { using var file = new FileStream(Path.Combine(directory, name), FileMode.CreateNew); JsonSerializer.Serialize(file, value); }
    }

    private static JsonNode Node<T>(T value) => JsonSerializer.SerializeToNode(value)!;
    private static JsonElement Element(JsonNode value) => JsonSerializer.SerializeToElement(value);
    private static void Reject(Action action)
    {
        var failure = TestRecord.Exception(action);
        (failure is ShouldAssertException or ArgumentException or InvalidOperationException or KeyNotFoundException).ShouldBeTrue(            $"Expected rule binding metadata refusal; observed {failure}.");
    }
}

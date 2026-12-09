using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;
using static SystemTextXml.Tests.CorpusEditionAuditTests;
using static SystemTextXml.Tests.ProductionDtdCorpusAudit;
using static SystemTextXml.Tests.SealedValidityAudit;

namespace SystemTextXml.Tests;

public sealed class SealedValidityAuditTests(ITestOutputHelper output)
{
    [Fact, Trait("Category", "Corpus")]
    public void Sealed_historical_validity_projection_preserves_literal_dispositions_without_execution()
    {
        string rules = Path.Combine(CorpusRepository.Root, "tools", "XmlConformance", "rules");
        using var artifactDocument = Pinned(ReadBounded(Path.Combine(rules, "sealed-validity-453d668.json"), 4 * 1024 * 1024), ArtifactHash);
        using var registryDocument = ReadReport(Path.Combine(rules, "registry.json"), 4 * 1024 * 1024);
        var artifact = artifactDocument.RootElement; var registry = registryDocument.RootElement;
        var (report, receipt) = Reconstruct(artifact);
        var before = report.DeepClone(); var receiptBefore = receipt.DeepClone();
        JsonElement projection = Project(Element(report), Element(receipt), registry);
        Equal(artifact, projection); Assert.True(JsonNode.DeepEquals(before, report)); Assert.True(JsonNode.DeepEquals(receiptBefore, receipt));
        var rows = projection.GetProperty("Observations").EnumerateArray().ToArray();
        foreach (var profile in projection.GetProperty("Profiles").EnumerateArray())
        {
            var dispositions = profile.GetProperty("Rules").EnumerateArray().ToDictionary(r => Get(r, "Key"), StringComparer.Ordinal);
            int[] Links(string key) => dispositions[key].GetProperty("Rows").EnumerateArray().Select(r => r.GetInt32()).ToArray();
            Assert.Equal(26, dispositions.Count); Assert.Equal(22, dispositions.Values.Count(r => string.Equals(Get(r, "Disposition"), "representative-complete-invalid", StringComparison.Ordinal)));
            var valueType = Links("ValueType"); Assert.Equal(28, valueType.Length); Assert.Equal(4, Links("id").Intersect(valueType).Count());
            Assert.Empty(Links("nmtok").Except(valueType)); Assert.Empty(Links("defattrvalid").Except(valueType));
            foreach (string key in new[] { "vc-PEinGroup", "vc-entdeclared", "condsec-nesting" }) Assert.Empty(Links(key));
            Assert.Equal(4, Links("vc-PEinMarkupDecl").Length);
            var linked = dispositions.Keys.SelectMany(Links).Distinct().ToArray(); Assert.Equal(212, linked.Length);
            Assert.All(linked, i => { Expect(rows[i].GetProperty("Actual"), "IsComplete", true); Assert.NotEqual("pe.empty.yes.incomplete", Get(rows[i], "Fixture"), StringComparer.Ordinal); });
            var determinism = profile.GetProperty("Determinism"); Expect(determinism, "Anchor", "sec-element-content");
            var deterministic = determinism.GetProperty("Rows").EnumerateArray().ToArray(); Assert.Equal(4, deterministic.Length);
            Assert.All(deterministic, i => Expect(rows[i.GetInt32()].GetProperty("Actual"), "Outcome", "Invalid"));
            Assert.Empty(Links("idref").Intersect(Links("vc-check-rmd")));
        }
        CheckMutations(report, receipt, registry);
        foreach (string hash in new[] { ReportHash, ReceiptHash })
        {
            var error = Assert.ThrowsAny<XunitException>(() => Pinned("not a report"u8.ToArray(), hash));
            Assert.Contains(hash, error.Message, StringComparison.Ordinal);
        }
        // The mandatory lane checks the pinned projection and synthetic metadata
        // only. Original archived report/receipt bytes are optional explicit inputs.
        string? historical = Environment.GetEnvironmentVariable("STX_XML_TEST_SEALED_VALIDITY_ROOT");
        if (historical is null)
        {
            output.WriteLine("Historical report/receipt not supplied; reconstructed metadata only, no original witness authentication or execution.");
            return;
        }
        Assert.True(Path.IsPathFullyQualified(historical), "STX_XML_TEST_SEALED_VALIDITY_ROOT must be absolute");
        using var originalReport = Pinned(ReadBounded(Path.Combine(historical, "observations.json"), 4 * 1024 * 1024), ReportHash);
        using var originalReceipt = Pinned(ReadBounded(Path.Combine(historical, "receipt.json"), 64 * 1024), ReceiptHash);
        var original = Project(originalReport.RootElement, originalReceipt.RootElement, registry);
        Equal(artifact, original);
        string directory = Path.Combine(CorpusRepository.ReportRoot, "corpus-reports", "sealed-validity-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        using (var file = new FileStream(Path.Combine(directory, "sealed-validity.json"), FileMode.CreateNew)) JsonSerializer.Serialize(file, original);
        output.WriteLine($"Authenticated original historical report and receipt bytes, 984 projected rows, no historical execution or current runtime qualification: {directory}");
    }

    private static (JsonObject Report, JsonObject Receipt) Reconstruct(JsonElement artifact)
    {
        var report = (JsonObject)JsonSerializer.SerializeToNode(new { qualifiedRevision = Get(artifact, "QualifiedRevision"), fixtureCount = 123, observationCount = 984,
            completeNormativeMatches = 952, nonNormativeMatches = 32, schema = "stx-finite-dual-edition-internal-dtd-v1", mismatches = 0, contractMatched = true })!;
        var receipt = (JsonObject)report.DeepClone(); var observations = new JsonArray();
        foreach (var row in artifact.GetProperty("Observations").EnumerateArray())
        {
            var expected = (JsonObject)JsonNode.Parse(row.GetProperty("Expected").GetRawText())!; expected["DocumentTypeName"] = null; expected["Standalone"] = null;
            var actual = row.GetProperty("Actual"); string outcome = Get(actual, "Outcome"); object? observed = null, exception = null;
            if (string.Equals(outcome, "XmlProcessingException", StringComparison.Ordinal)) exception = new { type = Get(actual, "ExceptionType"), line = actual.GetProperty("Line"), column = actual.GetProperty("Column") };
            else observed = new { Validity = outcome, ReachedEndOfFile = actual.GetProperty("ReachedEndOfFile"), IsComplete = actual.GetProperty("IsComplete"), DocumentTypeName = (string?)null, Standalone = (bool?)null,
                Rule = actual.GetProperty("Rule"), LineNumber = actual.GetProperty("Line"), LinePosition = actual.GetProperty("Column") };
            observations.Add(JsonSerializer.SerializeToNode(new { fixtureId = Get(row, "Fixture"), edition = Get(row, "Edition"), transport = Get(row, "Transport"), readCap = row.GetProperty("ReadCap"), expected,
                actual = observed, exception, matched = true, differences = Array.Empty<string>(), classification = Get(row, "Classification"), citations = row.GetProperty("Citations") }));
        }
        report.Add("observations", observations); return (report, receipt);
    }

    private static void CheckMutations(JsonObject report, JsonObject receipt, JsonElement registry)
    {
        JsonNode First(JsonNode r, Func<JsonNode, bool> predicate) => r["observations"]!.AsArray().Select(x => x!).First(predicate);
        Action<JsonNode, JsonNode>[] mutations =
        [
            (r, _) => r["observations"]![0]!["edition"] = "other",
            (_, g) => g["Profiles"]!.AsArray().Single(p => string.Equals((string?)p!["Id"], "XML10-ed4", StringComparison.Ordinal))!["Rules"]!.AsArray().Single(p => string.Equals((string?)p!["Key"], "id", StringComparison.Ordinal))!["Anchor"] = "idref",
            (r, _) => { var row = First(r, x => string.Equals((string?)x["expected"]!["Rule"], "IDREF", StringComparison.Ordinal)); row["expected"]!["Rule"] = "StandaloneDocumentDeclaration"; row["actual"]!["Rule"] = "StandaloneDocumentDeclaration"; },
            (r, _) => { var a = r["observations"]!.AsArray(); a.RemoveAt(a.Count - 1); },
            (r, _) => { var a = r["observations"]!.AsArray(); a.Add(a[0]!.DeepClone()); },
            (r, _) => First(r, x => string.Equals((string?)x["expected"]!["Outcome"], "Invalid", StringComparison.Ordinal))["actual"]!["IsComplete"] = false,
            (r, _) => First(r, x => string.Equals((string?)x["expected"]!["Outcome"], "Incomplete", StringComparison.Ordinal))["classification"] = "FiniteCompleteLiteralMatch",
            (r, _) => { var row = First(r, x => string.Equals((string?)x["fixtureId"], "pe.entity-origin.idref-missing.yes", StringComparison.Ordinal)); var citations = row["citations"]!.AsArray(); Assert.True(citations.Remove(citations.First(c => ((string)c!).EndsWith("#idref", StringComparison.Ordinal)))); }
        ];
        foreach (var mutate in mutations)
        {
            var changed = report.DeepClone(); var g = JsonNode.Parse(registry.GetRawText())!; mutate(changed, g);
            Assert.ThrowsAny<XunitException>(() => Project(Element(changed), Element(receipt), Element(g)));
        }
    }
    private static JsonElement Element(JsonNode node) => JsonSerializer.SerializeToElement(node);
}

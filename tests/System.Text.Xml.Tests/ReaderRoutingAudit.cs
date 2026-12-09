using System.Text.Json;
using Xunit;
using static SystemTextXml.Tests.CorpusEditionAuditTests;
using static SystemTextXml.Tests.ProductionDtdCorpusAudit;

namespace SystemTextXml.Tests;

// Shared exact routing prefix, separate from each report's observation and
// provenance contract. Historical prefixes validate metadata, not loaded images.
internal static class ReaderRoutingAudit
{
    private static readonly string[] RoutingFields = ["RoutingContract", "EngineLabelSemantics", "ReaderBackend", "HistoricalReaderProvenance"];
    private const string Label = "Engine is a logical selection key. production with --production-native-reader is the nonshipping historical native control, not the shipping owned factory; EngineIdentity.Components records the actual route. Other engines retain their existing meaning.";
    private const string Legacy = "historical-native-reader-source-v1";
    private const string Current = "consolidated-core-reader-source-v2";

    internal static string? Marked(JsonElement report, string field, bool live)
    {
        string[] present = RoutingFields.Where(k => report.TryGetProperty(k, out _)).ToArray();
        if (!report.TryGetProperty("RoutingContract", out var contract))
        { Assert.False(live); Assert.Empty(present); return null; }
        Assert.Equal(new[] { "RoutingContract", field }.Order(StringComparer.Ordinal), present.Order(StringComparer.Ordinal));
        Assert.Equal(JsonValueKind.String, contract.ValueKind); string generation = contract.GetString()!;
        Assert.Contains(generation, new[] { Legacy, Current }, StringComparer.Ordinal); if (live) Assert.Equal(Current, generation);
        return generation;
    }

    internal static string? Matrix(JsonElement report, string route, bool live)
    {
        string? generation = Marked(report, "EngineLabelSemantics", live); bool decoded = route is "decoded" or "decoded-xml11";
        if (generation is not null)
        {
            string engine = route switch { "owned" or "event" or "decoded-public" or "historical" => "production", "inventory" => "none-inventory-only", _ => route };
            Expect(report, "Mode", "edition-matrix"); Expect(report, "Engine", engine); Expect(report, "EngineLabelSemantics", Label);
            string runtime = Get(report, "Runtime"); Assert.False(string.IsNullOrEmpty(runtime));
            CheckIdentity(report.GetProperty("EngineIdentity"), engine, runtime, decoded && string.Equals(generation, Legacy, StringComparison.Ordinal) ? route + "-v1" : route, live);
        }
        else if (report.TryGetProperty("EngineIdentity", out var identity) && identity.ValueKind == JsonValueKind.Object && identity.TryGetProperty("Components", out var components) && components.ValueKind == JsonValueKind.Array)
        {
            foreach (var component in components.EnumerateArray())
            {
                if (component.ValueKind != JsonValueKind.Object || !component.TryGetProperty("Role", out var role) || role.ValueKind != JsonValueKind.String) continue;
                string name = role.GetString()!;
                Assert.DoesNotContain(name, new[] { "nonshipping-historical-native-reader-guard", "historical-owned-reader-base", "decoded-historical-profile", "decoded-xml11-historical-profile" }, StringComparer.Ordinal);
                if (decoded && (name is "decoded-experimental" or "decoded-xml11-experimental") && component.TryGetProperty("Name", out var assembly)) Assert.False(assembly.ValueKind == JsonValueKind.String && string.Equals(assembly.GetString(), "System.Text.Xml", StringComparison.Ordinal));
            }
        }
        bool policyObject = report.TryGetProperty("DecodedPolicy", out var policy) && policy.ValueKind == JsonValueKind.Object;
        if (decoded && string.Equals(generation, Current, StringComparison.Ordinal))
        {
            Assert.True(policyObject); Expect(policy, "Reader", "System.Text.Xml.Internal.Reader.CandidateXmlReader"); Expect(policy, "ReaderContract", "System.Text.Xml.CoreXmlReader"); Expect(policy, "HistoricalExperimentalSemantics", true);
        }
        else if (policyObject)
        {
            Assert.False(policy.TryGetProperty("HistoricalExperimentalSemantics", out _));
            if (policy.TryGetProperty("Reader", out _)) Expect(policy, "Reader", "System.Text.Xml.Experimental.Reader.CandidateXmlReader");
        }
        return generation;
    }
}

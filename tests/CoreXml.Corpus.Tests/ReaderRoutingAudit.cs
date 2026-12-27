using System.Text.Json;
using static CoreXml.Tests.CorpusEditionAuditTests;
using static CoreXml.Tests.ProductionDtdCorpusAudit;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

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
        { live.ShouldBeFalse(); present.ShouldBeEmpty(); return null; }
        present.Order(StringComparer.Ordinal).ShouldBe(new[] { "RoutingContract", field }.Order(StringComparer.Ordinal));
        contract.ValueKind.ShouldBe(JsonValueKind.String); string generation = contract.GetString()!;
        (new[] { Legacy, Current }).Contains(generation, StringComparer.Ordinal).ShouldBeTrue(); if (live) generation.ShouldBe(Current);
        return generation;
    }

    internal static string? Matrix(JsonElement report, string route, bool live)
    {
        string? generation = Marked(report, "EngineLabelSemantics", live); bool decoded = route is "decoded" or "decoded-xml11";
        if (generation is not null)
        {
            string engine = route switch { "owned" or "event" or "decoded-public" or "historical" => "production", "inventory" => "none-inventory-only", _ => route };
            Expect(report, "Mode", "edition-matrix"); Expect(report, "Engine", engine); Expect(report, "EngineLabelSemantics", Label);
            string runtime = Get(report, "Runtime"); string.IsNullOrEmpty(runtime).ShouldBeFalse();
            CheckIdentity(report.GetProperty("EngineIdentity"), engine, runtime, decoded && string.Equals(generation, Legacy, StringComparison.Ordinal) ? route + "-v1" : route, live);
        }
        else if (report.TryGetProperty("EngineIdentity", out var identity) && identity.ValueKind == JsonValueKind.Object && identity.TryGetProperty("Components", out var components) && components.ValueKind == JsonValueKind.Array)
        {
            foreach (var component in components.EnumerateArray())
            {
                if (component.ValueKind != JsonValueKind.Object || !component.TryGetProperty("Role", out var role) || role.ValueKind != JsonValueKind.String) continue;
                string name = role.GetString()!;
                (new[] { "nonshipping-historical-native-reader-guard", "historical-owned-reader-base", "decoded-historical-profile", "decoded-xml11-historical-profile" }).Contains(name, StringComparer.Ordinal).ShouldBeFalse();
                if (decoded && (name is "decoded-experimental" or "decoded-xml11-experimental") && component.TryGetProperty("Name", out var assembly)) (assembly.ValueKind == JsonValueKind.String && string.Equals(assembly.GetString(), "CoreXml", StringComparison.Ordinal)).ShouldBeFalse();
            }
        }
        bool policyObject = report.TryGetProperty("DecodedPolicy", out var policy) && policy.ValueKind == JsonValueKind.Object;
        if (decoded && string.Equals(generation, Current, StringComparison.Ordinal))
        {
            policyObject.ShouldBeTrue(); Expect(policy, "Reader", "CoreXml.Internal.Reader.StandardXmlReader"); Expect(policy, "ReaderContract", "CoreXml.CoreXmlReader"); Expect(policy, "HistoricalExperimentalSemantics", true);
        }
        else if (policyObject)
        {
            policy.TryGetProperty("HistoricalExperimentalSemantics", out _).ShouldBeFalse();
            if (policy.TryGetProperty("Reader", out _)) Expect(policy, "Reader", "CoreXml.Experimental.Reader.CandidateXmlReader");
        }
        return generation;
    }
}

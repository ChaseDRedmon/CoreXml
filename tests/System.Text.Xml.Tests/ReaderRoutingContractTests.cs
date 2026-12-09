using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Xunit.Sdk;
using XmlConformance;
using static SystemTextXml.Tests.CorpusEditionAuditTests;
using static SystemTextXml.Tests.ProductionDtdCorpusAudit;

namespace SystemTextXml.Tests;

// Independent old routing literals. Synthetic identities never authenticate
// execution; a separate capture check observes actual current component files.
public sealed class ReaderRoutingContractTests
{
    private const string Legacy = "historical-native-reader-source-v1", Current = "consolidated-core-reader-source-v2";
    private const string Label = "Engine is a logical selection key. production with --production-native-reader is the nonshipping historical native control, not the shipping owned factory; EngineIdentity.Components records the actual route. Other engines retain their existing meaning.";
    private const string ExceptionType = "System.Text.Xml.XmlProcessingException";
    private const string NameKeys = "When present: ProductionReader/ProductionTextReader and Dom/LinqViaProductionReader in non-public schemas, ProductionOutputReread/ProductionOutputTextReader in non-public schemas; Utf8WriterRoundtrip.ProductionOutputReread in every schema; NativeControls and NativeOutputReread in public schema. These are historical nonshipping controls, not shipping factories. ViaCandidateReader stays experimental in every schema.";
    private const string DiagnosticScope = "Observations, TransportParity and DecodedControls retain their legacy logical engine key; plain reader loops, not serializer binding or a shipping wrapper.";
    private static readonly (string Route, string Engine, (string Role, string Name)[] Components)[] Routes =
    [
        ("owned", "production", [("production-public-candidate-reader", "System.Text.Xml"), ("System.Xml-support-not-production-parser", "System.Private.Xml")]),
        ("event", "production", [("production-public-event-reader", "System.Text.Xml"), ("System.Xml-support-not-production-parser", "System.Private.Xml")]),
        ("decoded-public", "production", [("production-public-decoded-reader", "System.Text.Xml"), ("System.Xml-support-not-production-parser", "System.Private.Xml")]),
        ("historical", "production", [("nonshipping-historical-native-reader-guard", "XmlConformance"), ("System.Xml-parser", "System.Private.Xml"), ("historical-owned-reader-base", "System.Text.Xml")]),
        ("experimental", "experimental", [("public-experimental-UTF8-token", "System.Text.Xml")]),
        ("decoded", "decoded", [("decoded-experimental", "System.Text.Xml.Reader.Experimental"), ("decoded-owned-reader-base", "System.Text.Xml"), ("System.Xml-support-not-production-parser", "System.Private.Xml")]),
        ("decoded-xml11", "decoded-xml11", [("decoded-xml11-experimental", "System.Text.Xml.Reader.Experimental"), ("decoded-owned-reader-base", "System.Text.Xml"), ("System.Xml-support-not-production-parser", "System.Private.Xml")]),
        ("inventory", "none-inventory-only", [])
    ];

    [Fact, Trait("Category", "Corpus")]
    public void Routing_markers_and_matrix_generations_preserve_exact_metadata_contracts()
    {
        foreach (string field in new[] { "EngineLabelSemantics", "HistoricalReaderProvenance", "ReaderBackend" })
        {
            Assert.Null(ReaderRoutingAudit.Marked(Element(new JsonObject()), field, false));
            foreach (string generation in new[] { Legacy, Current })
            {
                var value = new JsonObject { ["RoutingContract"] = generation, [field] = "synthetic" };
                Assert.Equal(generation, ReaderRoutingAudit.Marked(Element(value), field, false));
                void Refuse(Action<JsonNode> change) => Reject(value, change, changed => ReaderRoutingAudit.Marked(changed, field, false));
                foreach (string missing in new[] { "RoutingContract", field }) Refuse(r => r.AsObject().Remove(missing));
                foreach (string extra in new[] { "EngineLabelSemantics", "HistoricalReaderProvenance", "ReaderBackend" }.Where(k => !string.Equals(k, field, StringComparison.Ordinal))) Refuse(r => r[extra] = "mixed");
                foreach (JsonNode? marker in new JsonNode?[] { "unknown", "", null, true, 1 }) Refuse(r => r["RoutingContract"] = marker?.DeepClone());
            }
        }
        foreach (var route in Routes)
        foreach (string generation in new[] { Legacy, Current })
        {
            var report = Matrix(route.Route, generation); string before = report.ToJsonString();
            Assert.Equal(generation, ReaderRoutingAudit.Matrix(Element(report), route.Route, false)); Assert.Equal(before, report.ToJsonString());
            void Refuse(Action<JsonNode> change) => Reject(report, change, changed => ReaderRoutingAudit.Matrix(changed, route.Route, false));
            foreach (var (field, wrong) in new[] { ("Mode", "other-mode"), ("Engine", "wrong-engine"), ("Runtime", "different-runtime"), ("EngineLabelSemantics", "shortened") }) Refuse(r => r[field] = wrong);
            var unmarked = report.DeepClone(); RemoveMarker(unmarked);
            bool decoded = route.Route is "decoded" or "decoded-xml11";
            if (string.Equals(route.Route, "historical", StringComparison.Ordinal) || decoded && string.Equals(generation, Current, StringComparison.Ordinal)) Reject(() => ReaderRoutingAudit.Matrix(Element(unmarked), route.Route, false)); else Assert.Null(ReaderRoutingAudit.Matrix(Element(unmarked), route.Route, false));
            if (!decoded) continue;
            if (string.Equals(generation, Current, StringComparison.Ordinal))
            {
                Refuse(r => r["RoutingContract"] = Legacy); Refuse(RemoveMarker);
                Refuse(r => r["EngineIdentity"]!["Components"]![0]!["Role"] = route.Components[0].Role);
                Refuse(r => r["EngineIdentity"]!["Components"]![0]!["Name"] = "System.Text.Xml.Reader.Experimental");
                Refuse(r => r["DecodedPolicy"]!["Reader"] = "System.Text.Xml.Experimental.Reader.CandidateXmlReader");
                Refuse(r => r["DecodedPolicy"]!.AsObject().Remove("HistoricalExperimentalSemantics"));
                Refuse(r => r["DecodedPolicy"]!["HistoricalExperimentalSemantics"] = false); Refuse(r => r["DecodedPolicy"]!["HistoricalExperimentalSemantics"] = 1);
                Refuse(r => r["DecodedPolicy"]!.AsObject().Remove("ReaderContract")); Refuse(r => r["DecodedPolicy"]!["ReaderContract"] = "other");
                Refuse(r => r["EngineIdentity"]!["Components"]![1]!["Sha256"] = new string('c', 64));
            }
            else
            {
                Refuse(r => r["RoutingContract"] = Current);
                foreach (bool marked in new[] { true, false })
                {
                    var mixed = report.DeepClone(); if (!marked) RemoveMarker(mixed);
                    Reject(mixed, r => r["DecodedPolicy"] = Matrix(route.Route, Current)["DecodedPolicy"]!.DeepClone(), r => ReaderRoutingAudit.Matrix(r, route.Route, false));
                    Reject(mixed, r => r["EngineIdentity"]!["Components"]![0]!["Name"] = "System.Text.Xml", r => ReaderRoutingAudit.Matrix(r, route.Route, false));
                }
            }
        }
        foreach (string role in new[] { "nonshipping-historical-native-reader-guard", "historical-owned-reader-base" })
            Reject(() => ReaderRoutingAudit.Matrix(JsonSerializer.SerializeToElement(new { EngineIdentity = new { Components = new[] { new { Role = role } } } }), "historical", false));
    }

    [Fact, Trait("Category", "Corpus")]
    public void Routing_identity_shapes_and_all_route_literals_validate_without_promoting_provenance()
    {
        foreach (var route in Routes)
        foreach (string generation in new[] { Legacy, Current })
        {
            var value = Identity(route.Route, generation); string before = value.ToJsonString();
            string selected = (route.Route is "decoded" or "decoded-xml11") && string.Equals(generation, Legacy, StringComparison.Ordinal) ? route.Route + "-v1" : route.Route;
            void Check(JsonElement identity) => CheckIdentity(identity, route.Engine, "synthetic-runtime", selected, live: false);
            Check(Element(value)); Assert.Equal(before, value.ToJsonString());
            var roles = ComponentRoles(route.Route, generation);
            Assert.Equal(roles, Element(value).GetProperty("Components").EnumerateArray().Select(c => (Get(c, "Role"), Get(c, "Name"))));
            for (int i = -1; i < roles.Length; i++)
            foreach (string field in new[] { "Role", "Name" })
                Reject(value, r => (i < 0 ? r["Tool"]! : r["Components"]![i]!)[field] = "wrong-literal", Check);
        }
        var owned = Identity("owned", Legacy);
        void Owned(JsonElement value) => CheckIdentity(value, "production", "synthetic-runtime", "owned", live: false);
        foreach (string? parent in new string?[] { null, "BuildAssertion", "Runtime", "Tool" })
        {
            var obj = parent is null ? owned.AsObject() : owned[parent]!.AsObject();
            foreach (string field in obj.Select(p => p.Key).ToArray()) Reject(owned, r => (parent is null ? r : r[parent]!).AsObject().Remove(field), Owned);
            Reject(owned, r => (parent is null ? r : r[parent]!)["Unexpected"] = "extra", Owned);
        }
        foreach (var (field, wrong) in new (string, JsonNode?)[] { ("Engine", "experimental"), ("OwnedExceptionType", "System.Xml.XmlException"), ("VerifiedSourceBinaryProvenance", true), ("VerifiedSourceBinaryProvenance", 0), ("Limitations", ""), ("Components", new JsonObject()) })
            Reject(owned, r => r[field] = wrong?.DeepClone(), Owned);
        foreach (var (parent, field, wrong) in new (string, string, JsonNode?)[] {
            ("BuildAssertion", "Status", "verified"), ("BuildAssertion", "SourceRevisionId", ""), ("BuildAssertion", "NETCoreSdkVersion", null), ("Runtime", "Version", ""), ("Runtime", "Framework", null),
            ("Tool", "Sha256", new string('A', 64)), ("Tool", "Sha256", new string('b', 63)), ("Tool", "Sha256", new string('b', 64) + "\n"), ("Tool", "HashStatus", "verified-loaded-image"),
            ("Tool", "AssemblyVersion", ""), ("Tool", "InformationalVersion", null), ("Tool", "FileVersion", 1), ("Tool", "SourceRevisionBuildAssertion", "") })
            Reject(owned, r => r[parent]![field] = wrong?.DeepClone(), Owned);
        Reject(owned, r => r["Components"] = new JsonArray(), Owned);
        Reject(owned, r => r["Components"] = new JsonArray(r["Components"]!.AsArray().Reverse().Select(c => c!.DeepClone()).ToArray()), Owned);
        Reject(owned, r => r["Components"] = new JsonArray(r["Components"]!.AsArray().Concat(r["Components"]!.AsArray()).Select(c => c!.DeepClone()).ToArray()), Owned);
        Reject(() => CheckIdentity(Element(owned), "production", "different-runtime", "owned", false));
        var historical = Identity("historical", Legacy);
        void Historical(JsonElement value) => CheckIdentity(value, "production", "synthetic-runtime", "historical", false);
        foreach (string field in historical["Tool"]!.AsObject().Select(p => p.Key).Where(k => !string.Equals(k, "Role", StringComparison.Ordinal)))
        foreach (bool guard in new[] { false, true })
            Reject(historical, r => (guard ? r["Components"]![0]! : r["Tool"]!)[field] = string.Equals(field, "Sha256", StringComparison.Ordinal) ? new string('c', 64) : "different", Historical);
        historical["Tool"]!["Sha256"] = new string('c', 64); historical["Components"]![0]!["Sha256"] = new string('c', 64); Historical(Element(historical));
        foreach (var (route, engine, native) in new (string, string?, bool)[] { ("inventory", null, false), ("owned", "production", false), ("historical", "production", true), ("experimental", "experimental", false), ("decoded", "decoded", false), ("decoded-xml11", "decoded-xml11", false) })
            CheckIdentity(JsonSerializer.SerializeToElement(MatrixEngineIdentity.Capture(engine, native)), engine ?? "none-inventory-only", RuntimeInformation.FrameworkDescription, route, live: true);
    }

    [Fact, Trait("Category", "Corpus")]
    public void Routing_policy_provenance_and_namespace_backend_use_exact_generation_and_scope()
    {
        foreach (string? generation in new string?[] { null, Legacy, Current })
        {
            var header = ProductionTransportArchiveTests.Header(true, false, generation); ProductionTransportAudit.CheckPolicy(Element(header), false, true, live: false);
            var policy = header["ProductionPolicy"]!.AsObject(); Assert.Equal(generation is null, policy.ContainsKey("UseNativeReader")); Assert.Equal(generation is not null, policy.ContainsKey("ReaderBackend"));
            if (generation is null) Assert.False((bool)policy["UseNativeReader"]!); else Assert.Equal("owned-core-reader", (string)policy["ReaderBackend"]!);
        }
        foreach (bool diagnostic in new[] { false, true })
        {
            string? Check(JsonElement report) => diagnostic ? DiagnosticCorpusAuditTests.CheckHistoricalRouting(report, false) : NameEventCorpusAudit.CheckProvenance(report, false).Routing;
            Assert.Null(Check(Element(new JsonObject())));
            foreach (string generation in new[] { Legacy, Current })
            {
                var provenance = new JsonObject { ["ReaderBackend"] = "nonshipping-historical-native-reader", ["Identity"] = Identity("historical", generation) };
                if (diagnostic) { provenance["LegacyEngineKey"] = "production-secure"; provenance["Scope"] = DiagnosticScope; } else provenance["LegacyLogicalKeys"] = NameKeys;
                var value = new JsonObject { ["RoutingContract"] = generation, ["OwnedExceptionType"] = ExceptionType, ["Runtime"] = "synthetic-runtime", ["HistoricalReaderProvenance"] = provenance };
                string before = value.ToJsonString(); Assert.Equal(generation, Check(Element(value))); Assert.Equal(before, value.ToJsonString());
                foreach (string field in provenance.Select(p => p.Key).ToArray())
                { Reject(value, r => r["HistoricalReaderProvenance"]!.AsObject().Remove(field), r => Check(r)); Reject(value, r => r["HistoricalReaderProvenance"]![field] = "inconsistent", r => Check(r)); }
                Reject(value, r => r["HistoricalReaderProvenance"]!["Unexpected"] = "extra", r => Check(r));
                Reject(value, r => r["OwnedExceptionType"] = "System.Xml.XmlException", r => Check(r)); Reject(value, r => r["HistoricalReaderProvenance"] = null, r => Check(r));
                Reject(() => { if (diagnostic) NameEventCorpusAudit.CheckProvenance(Element(value), false); else DiagnosticCorpusAuditTests.CheckHistoricalRouting(Element(value), false); });
                if (diagnostic) Reject(value, r => r["Runtime"] = "different-runtime", r => Check(r));
            }
        }
        foreach (bool historical in new[] { false, true })
        {
            Assert.Null(NamespaceCopyCorpusAudit.CheckRouting(Element(new JsonObject()), !historical, false));
            foreach (string generation in new[] { Legacy, Current })
            {
                var value = new JsonObject { ["RoutingContract"] = generation, ["ReaderBackend"] = historical ? "nonshipping-historical-native-reader" : "owned-core-reader", ["Runtime"] = "synthetic-runtime", ["EngineIdentity"] = Identity(historical ? "historical" : "owned", generation) };
                Assert.Equal(generation, NamespaceCopyCorpusAudit.CheckRouting(Element(value), !historical, false));
                Reject(value, r => r["ReaderBackend"] = "unknown", r => NamespaceCopyCorpusAudit.CheckRouting(r, !historical, false)); Reject(value, r => r["Runtime"] = "different-runtime", r => NamespaceCopyCorpusAudit.CheckRouting(r, !historical, false));
                Reject(value, r => r["EngineIdentity"] = Identity("event", generation), r => NamespaceCopyCorpusAudit.CheckRouting(r, !historical, false)); Reject(() => NamespaceCopyCorpusAudit.CheckRouting(Element(value), historical, false));
            }
        }
    }

    private static (string Role, string Name)[] ComponentRoles(string route, string generation)
    {
        var roles = Routes.Single(r => string.Equals(r.Route, route, StringComparison.Ordinal)).Components;
        return string.Equals(generation, Current, StringComparison.Ordinal) && (route is "decoded" or "decoded-xml11") ? [(route + "-historical-profile", "System.Text.Xml"), .. roles[1..]] : roles;
    }
    private static JsonNode Identity(string route, string generation)
    {
        object Component(string role, string name) => new { Role = role, Name = name, AssemblyVersion = "1.0", InformationalVersion = "synthetic-info", FileVersion = "1.0", SourceRevisionBuildAssertion = "synthetic-source", Sha256 = new string('b', 64), HashStatus = "observed-on-disk-file-not-verified-loaded-image" };
        return JsonSerializer.SerializeToNode(new { Engine = Routes.Single(r => string.Equals(r.Route, route, StringComparison.Ordinal)).Engine, OwnedExceptionType = ExceptionType, BuildAssertion = new { SourceRevisionId = "synthetic-source", NETCoreSdkVersion = "synthetic-sdk", Status = "unverified-build-assertion" }, VerifiedSourceBinaryProvenance = false, Runtime = new { Framework = "synthetic-runtime", Version = "synthetic-version" }, Tool = Component("XmlConformance", "XmlConformance"), Components = ComponentRoles(route, generation).Select(c => Component(c.Role, c.Name)), Limitations = "Invented report metadata; no execution or authenticated binary provenance." })!;
    }
    private static JsonNode Matrix(string route, string generation)
    {
        var report = new JsonObject { ["RoutingContract"] = generation, ["EngineLabelSemantics"] = Label, ["Mode"] = "edition-matrix", ["Engine"] = Routes.Single(r => string.Equals(r.Route, route, StringComparison.Ordinal)).Engine, ["Runtime"] = "synthetic-runtime", ["EngineIdentity"] = Identity(route, generation) };
        if (string.Equals(generation, Current, StringComparison.Ordinal) && (route is "decoded" or "decoded-xml11")) report["DecodedPolicy"] = new JsonObject { ["Reader"] = "System.Text.Xml.Internal.Reader.CandidateXmlReader", ["ReaderContract"] = "System.Text.Xml.CoreXmlReader", ["HistoricalExperimentalSemantics"] = true };
        return report;
    }
    private static void RemoveMarker(JsonNode r) { r.AsObject().Remove("RoutingContract"); r.AsObject().Remove("EngineLabelSemantics"); }
    private static JsonElement Element(JsonNode value) => JsonSerializer.SerializeToElement(value);
    private static void Reject(JsonNode original, Action<JsonNode> change, Action<JsonElement> check) { var changed = original.DeepClone(); change(changed); Reject(() => check(Element(changed))); }
    private static void Reject(Action action) { var error = Xunit.Record.Exception(action); Assert.True(error is XunitException or InvalidOperationException or KeyNotFoundException, error?.ToString() ?? "Unexpected routing acceptance"); }
}

using System.Text.Json;
using System.Text.Json.Nodes;
using XmlConformance;
using static CoreXml.Tests.CorpusEditionAuditTests;
using static CoreXml.Tests.ProductionDtdCorpusAudit;
using static CoreXml.Tests.Xml11MatrixAudit;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// Archived metadata and exact old self-test controls. No historical parser
// invocation or synthetic XML is delivered to a parser by these checks.
public sealed class Xml11AuditContractTests
{
    [Test, Category("Corpus")]
    public void Xml11_historical_identity_and_declaration_controls_preserve_generation_boundaries()
    {
        foreach (bool owned in new[] { false, true })
        {
            var original = Prefix(owned, null); CheckIdentityPrefix(Element(original), live: false).ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<KeyNotFoundException>(() => CheckPolicy(Element(original), false, false, false, live: false));
            foreach (string? marker in new string?[] { null, "", "OtherReader" })
                Refuse(original, r => r["DecodedPolicy"]!["ReaderContract"] = marker, Check);
            foreach (string target in new[] { "component", "tool" })
            foreach (var (key, value) in new (string, string? )[] { ("Sha256", null), ("Sha256", new string('A', 64)), ("Sha256", new string('a', 63)), ("HashStatus", "wrong") })
                Refuse(original, r => (string.Equals(target, "tool", StringComparison.Ordinal) ? r["EngineIdentity"]!["Tool"] : r["EngineIdentity"]!["Components"]![0])![key] = value, Check);
            Refuse(original, r => r["EngineIdentity"]!["Engine"] = "other", Check); Refuse(original, r => r["EngineIdentity"]!["VerifiedSourceBinaryProvenance"] = true, Check);
            Refuse(original, r => r["EngineIdentity"]!["BuildAssertion"]!["Status"] = "passed", Check);
        }
        var withBase = Prefix(true, null); var withoutBase = Prefix(false, null); var expected = withBase["EngineIdentity"]!["Components"]!.AsArray();
        foreach (var indexes in new[] { new[] { 0, 2 }, new[] { 0, 1 }, new[] { 0, 1, 2, 2 }, new[] { 0, 0, 2 }, new[] { 2, 1, 0 } })
            Refuse(withBase, r => r["EngineIdentity"]!["Components"] = new JsonArray(indexes.Select(i => expected[i]!.DeepClone()).ToArray()), Check);
        Refuse(withoutBase, r => r["EngineIdentity"]!["Components"] = expected.DeepClone(), Check);
        Refuse(withBase, r => r["EngineIdentity"]!["Components"]![1]!["Name"] = "Other", Check);
        foreach (string generation in new[] { "historical-native-reader-source-v1", "consolidated-core-reader-source-v2" })
        {
            var marked = Prefix(true, generation); CheckIdentityPrefix(Element(marked), live: false).ShouldBe(generation.EndsWith("v2", StringComparison.Ordinal));
            ShouldlyTestExtensions.ShouldThrowExact<KeyNotFoundException>(() => CheckPolicy(Element(marked), false, false, false, live: false));
            Refuse(marked, r => r["DecodedPolicy"]!.AsObject().Remove("ReaderContract"), Check);
            Refuse(marked, r => r["EngineIdentity"]!["Components"]!.AsArray().RemoveAt(1), Check);
            Refuse(marked, r => r["EngineIdentity"]!["Components"]![1]!["Role"] = "historical-owned-reader-base", Check);
            Refuse(marked, r => r["EngineIdentity"]!["Components"]![0]!["Name"] = "CoreXml.Reader", Check);
            Refuse(marked, r => r["EngineIdentity"]!["Components"]!.AsArray().Insert(1, r["EngineIdentity"]!["Components"]![1]!.DeepClone()), Check);
            Refuse(marked, r => r.AsObject().Remove("RoutingContract"), Check);
            if (generation.EndsWith("v2", StringComparison.Ordinal)) Refuse(marked, r => r["EngineIdentity"]!["Components"]![0]!["Sha256"] = new string('b', 64), Check);
        }
        // Exact old declaration self-test samples, lexical check only.
        byte[] sample = "<?xml version=\"1.1\"?><r/>"u8.ToArray(); Declaration(sample).ShouldBeTrue();
        foreach (byte[] data in new[] { "<r/>"u8.ToArray(), "<?xml version=\"1.0\"?><r/>"u8.ToArray(), "<?xml version=\"1.1\""u8.ToArray() }) Declaration(data).ShouldBeFalse();
        const string reasonPrefix = "StandardXmlReader; original bytes; encoding=utf-8; ";
        var source = new Source(sample, Hash(sample));
        var negative = Node(new { Status = "pass", CoverageStatus = "applicable", InputSha256 = source.Sha256, Attributes = new { RECOMMENDATION = "XML1.1", VERSION = "1.1", EDITION = "2", TYPE = "not-wf" }, Reason = reasonPrefix + "UnsupportedDtdProfile: rejected" });
        foreach (var (profile, data) in new[] { ("XML10-ed5", "<?xml version=\"1.1\"?>"u8.ToArray()), ("XML11-ed2", "<r/>"u8.ToArray()), ("XML11-ed2", "<?xml version=\"1.1\"?>"u8.ToArray()) })
        {
            var changed = negative.DeepClone(); var bytes = new Source(data, Hash(data)); changed["InputSha256"] = bytes.Sha256;
            Reject(() => Execution(Element(changed), profile, bytes));
        }
        negative["Attributes"]!.AsObject().Remove("EDITION");
        foreach (string reason in new[] { "Namespace-aware entity or notation declaration NCName constraint: ColonInDtdDeclarationName: observed", "Namespace-aware PI target NCName constraint ([4], §7): ColonInProcessingInstructionTarget: observed", "Parsed Entity WFC (§4.1, #textent): UnparsedEntityReference: observed", "No External Entity References WFC (§3.1, NoExternalRefs): ExternalParsedEntityInAttributeValue: observed" })
        { negative["Reason"] = reasonPrefix + reason; Execution(Element(negative), "XML11-ed2", source); }
        foreach (string code in new[] { "ColonInDtdDeclarationName", "InvalidXmlSpace", "SystemIdentifierFragment", "UnparsedEntityInEntityValue", "MissingPriorParameterEntityBinding" })
        { negative["Reason"] = reasonPrefix + code + ": observed"; Reject(() => Execution(Element(negative), "XML11-ed2", source)); }

        string? archived = Environment.GetEnvironmentVariable("STX_XML_TEST_XML11_REPORT_ROOT");
        if (archived is null) { global::NUnit.Framework.TestContext.Out.WriteLine("XML11 archived reports not supplied; metadata-only controls, no historical execution authentication."); return; }
        Path.IsPathFullyQualified(archived).ShouldBeTrue("STX_XML_TEST_XML11_REPORT_ROOT must be absolute");
        string root = CorpusRepository.CorpusRoot, repository = CorpusRepository.Root;
        using var archive = new MatrixArchiveVerification(CorpusRepository.ArchivePath, CanonicalCorpusAudit.ArchiveHash);
        var context = Authenticate(root, Path.Combine(repository, "tools/XmlConformance/overlays/w3c-20130923-paths.json"), archive);
        var reports = new List<object>();
        for (int mask = 0; mask < 8; mask++)
        {
            string path = Path.Combine(archived, $"xml11-{mask}.json"); using var doc = ReadReport(path, CanonicalCorpusAudit.ReportLimit);
            var summary = Verify(doc.RootElement, context, mask, live: false);
            reports.Add(new { Mask = mask, ReportSha256 = Hash(ReadBounded(path, CanonicalCorpusAudit.ReportLimit)), Summary = summary });
        }
        string directory = Path.Combine(CorpusRepository.ReportRoot, "xml11-archived-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        using (var file = new FileStream(Path.Combine(directory, "xml11-archived-summary.json"), FileMode.CreateNew)) JsonSerializer.Serialize(file, new { PinsSha256 = PinsHash, Reports = reports });
        global::NUnit.Framework.TestContext.Out.WriteLine($"Eight archived XML11 reports verified against original bytes and generation metadata; no historical execution authentication: {directory}");
        static void Check(JsonElement value) => CheckIdentityPrefix(value, live: false);
    }

    private static JsonObject Prefix(bool owned, string? generation)
    {
        bool consolidated = string.Equals(generation, "consolidated-core-reader-source-v2", StringComparison.Ordinal);
        object Component(string role, string name) => new { Role = role, Name = name, AssemblyVersion = "1", InformationalVersion = "fixture", FileVersion = "1", SourceRevisionBuildAssertion = "fixture", Sha256 = new string('a', 64), HashStatus = "observed-on-disk-file-not-verified-loaded-image" };
        var components = new List<object> { Component(consolidated ? "decoded-xml11-historical-profile" : "decoded-xml11-experimental", consolidated ? "CoreXml" : "CoreXml.Reader.Experimental") };
        if (owned) components.Add(Component("decoded-owned-reader-base", "CoreXml")); components.Add(Component("System.Xml-support-not-production-parser", "System.Private.Xml"));
        var report = (JsonObject)Node(new { Mode = "edition-matrix", Engine = "decoded-xml11", BehaviorSelection = "all-applicable", SelectedCases = Array.Empty<string>(), ManifestSha256 = "a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52", HistoricalEditionAdjudication = (object?)null,
            EngineIdentity = new { Engine = "decoded-xml11", OwnedExceptionType = "CoreXml.XmlProcessingException", VerifiedSourceBinaryProvenance = false, BuildAssertion = new { SourceRevisionId = "fixture", NETCoreSdkVersion = "fixture", Status = "unverified-build-assertion" }, Runtime = new { Framework = "fixture", Version = "1" }, Tool = Component("XmlConformance", "XmlConformance"), Components = components, Limitations = "metadata only" }, DecodedPolicy = new JsonObject() });
        if (owned) report["DecodedPolicy"]!["ReaderContract"] = "CoreXml.CoreXmlReader";
        if (generation is not null)
        {
            report["RoutingContract"] = generation; report["Runtime"] = "fixture";
            report["EngineLabelSemantics"] = "Engine is a logical selection key. production with --production-native-reader is the nonshipping historical native control, not the shipping owned factory; EngineIdentity.Components records the actual route. Other engines retain their existing meaning.";
            if (consolidated) { report["DecodedPolicy"]!["Reader"] = "CoreXml.Internal.Reader.StandardXmlReader"; report["DecodedPolicy"]!["HistoricalExperimentalSemantics"] = true; }
        }
        return report;
    }

    // Current reports already produced by the corpus fact supply the actual
    // original row metadata and source identity. Mutations remain report-only.
    internal static void CheckCurrentReport(JsonElement report, Context context, int mask)
    {
        bool attributes = (mask & 1) != 0, models = (mask & 2) != 0, entities = (mask & 4) != 0;
        var header = new JsonObject(); foreach (var property in report.EnumerateObject().Where(p => !string.Equals(p.Name, "Rows", StringComparison.Ordinal) && !string.Equals(p.Name, "Provenance", StringComparison.Ordinal))) header[property.Name] = JsonNode.Parse(property.Value.GetRawText());
        void Policy(JsonElement value) => CheckPolicy(value, attributes, models, entities, live: false);
        foreach (string key in new[] { "Xml11SimpleAttributes", "Xml11TokenizedNames", "Xml11ContentModels", "Xml11TextEntities" })
        {
            bool enabled = key switch { "Xml11SimpleAttributes" or "Xml11TokenizedNames" => attributes, "Xml11ContentModels" => models, _ => entities };
            if (enabled) { Refuse(header, r => r["DecodedPolicy"]!.AsObject().Remove(key), Policy); Refuse(header, r => r["DecodedPolicy"]![key] = false, Policy); Refuse(header, r => r["DecodedPolicy"]![key] = 1, Policy); }
            else Refuse(header, r => r["DecodedPolicy"]![key] = true, Policy);
        }
        if (entities)
        { Refuse(header, r => r["DecodedPolicy"]!.AsObject().Remove("TextEntityReplacementCharacterLimit"), Policy); Refuse(header, r => r["DecodedPolicy"]!["TextEntityReplacementCharacterLimit"] = 1025, Policy); }
        else Refuse(header, r => r["DecodedPolicy"]!["TextEntityReplacementCharacterLimit"] = 1024, Policy);
        if (entities) Refuse(header, r => r["ProcessingAxes"]!["Dtd"] = Get(report.GetProperty("ProcessingAxes"), "Dtd").Split('+')[0], Policy);
        var matrix = report.GetProperty("Rows").EnumerateArray().ToDictionary(r => Get(r.GetProperty("Profile"), "Id"), r => r.GetProperty("Results").EnumerateArray().ToDictionary(c => Get(c, "Id"), StringComparer.Ordinal), StringComparer.Ordinal);
        const string prefix = "StandardXmlReader; original bytes; encoding=utf-8; ";
        foreach (var pin in context.Pins)
        {
            string id = Get(pin, "Id"), group = Get(pin, "Group"); if (string.Equals(group, "physical", StringComparison.Ordinal) || string.Equals(group, "always", StringComparison.Ordinal) && mask != 0) continue;
            string target = id.Contains("ns11", StringComparison.Ordinal) ? "NS11-ed2" : "XML11-ed2"; var actual = matrix[target][id]; var source = Read(context.Archive, Get(pin, "Member"));
            void Check(JsonElement value) => CheckPin(value, target, pin, mask, source);
            var row = JsonNode.Parse(actual.GetRawText())!; Check(Element(row));
            string status = Get(actual, "Status"); Refuse(row, r => r["Status"] = string.Equals(status, "pass", StringComparison.Ordinal) ? "policy-excluded" : "pass", Check);
            Refuse(row, r => r["InputSha256"] = null, Check); Refuse(row, r => r["InputSha256"] = "wrong", Check);
            if (string.Equals(group, "text", StringComparison.Ordinal)) Refuse(row, r => r["Attributes"]!["TYPE"] = "not-wf", Check);
            if (string.Equals(group, "subset-misc", StringComparison.Ordinal)) string.Equals(status, "pass", StringComparison.Ordinal).ShouldBe(id.EndsWith("01.xml", StringComparison.Ordinal) || entities && (id.EndsWith("03.xml", StringComparison.Ordinal) || models));
            if (!string.Equals(group, "always", StringComparison.Ordinal)) continue;
            string other = target.Replace("ed2", "ed1", StringComparison.Ordinal); CheckPin(matrix[other][id], other, pin, mask, null);
            Refuse(row, r => { r["Status"] = "not-evaluated"; r["InputSha256"] = null; }, Check);
            foreach (string reason in new[] { "UnsupportedXml11Profile: rejected", "No complete validated declaration", "EOF reached with unresolved entity references; no normative syntax verdict.", "Unresolved entity reference; no normative syntax verdict. ; MalformedDocument: rejected" }) Refuse(row, r => r["Reason"] = prefix + reason, Check);
        }
    }

    private static void Refuse(JsonNode original, Action<JsonNode> mutate, Action<JsonElement> check)
    { var changed = original.DeepClone(); mutate(changed); Reject(() => check(Element(changed))); }
    private static void Reject(Action action)
    { var error = TestRecord.Exception(action); (error is ShouldAssertException or KeyNotFoundException or InvalidOperationException).ShouldBeTrue(error?.ToString() ?? "Unexpected acceptance"); }
    private static JsonNode Node<T>(T value) => JsonSerializer.SerializeToNode(value)!;
    private static JsonElement Element(JsonNode value) => JsonSerializer.SerializeToElement(value);
}

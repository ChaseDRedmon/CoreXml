using System.Reflection;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using CoreXml;
using XmlConformance;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// In-process replacement for the historical unauthenticated edition smoke.
// The rule-index audit may consume the selected report, but it must not be
// promoted to archive-authenticated or normative evidence.
public sealed class CorpusEditionAuditTests
{
    internal static readonly string[] Profiles = ["XML10-ed1", "XML10-ed2", "XML10-ed3", "XML10-ed4", "XML10-ed5",
        "XML11-ed1", "XML11-ed2", "NS10-ed1", "NS10-ed2", "NS10-ed3", "NS11-ed1", "NS11-ed2"];
    internal static readonly string[] Recommendations = ["1998/REC-xml-19980210", "2000/REC-xml-20001006", "2004/REC-xml-20040204/",
        "2006/REC-xml-20060816/", "2008/REC-xml-20081126/", "2004/REC-xml11-20040204/", "2006/REC-xml11-20060816/",
        "1999/REC-xml-names-19990114/", "2006/REC-xml-names-20060816/", "2009/REC-xml-names-20091208/",
        "2004/REC-xml-names11-20040204/", "2006/REC-xml-names11-20060816/"];
    private static readonly string[] Selected = ["valid-sa-001", "not-wf-sa-001", "rmt-ns-e1.0-13a", "rmt-ns-e1.0-13b",
        "rmt-ns-e1.0-13c", "not-wf-sa-140", "not-wf-sa-081"];

    [CorpusFact, Category("Corpus")]
    public void Historical_edition_inventory_and_native_controls_preserve_metadata_and_scope()
    {
        string directory = Path.Combine(CorpusRepository.ReportRoot, $"edition-matrix-ci-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string manifest = Path.Combine(CorpusRepository.CorpusRoot, "xmlconf.xml");
        string overlay = Path.Combine(CorpusRepository.Root, "tools/XmlConformance/overlays/w3c-20130923-paths.json");
        foreach (bool execute in new[] { false, true })
        {
            string report = Path.Combine(directory, execute ? "selected-production.json" : "inventory.json");
            string[] args = ["--edition-matrix", manifest, report, "--overlay", overlay];
            if (execute) args = [.. args, "--engine", "production", "--production-native-reader", .. Selected.SelectMany(id => new[] { "--case", id })];
            EditionMatrix.Run(args).ShouldBe(0);
            global::NUnit.Framework.TestContext.Out.WriteLine($"Edition audit: {report}");
            using var document = JsonDocument.Parse(File.ReadAllBytes(report));
            Check(document.RootElement, execute);
            if (execute) RuleIndexFileContractTests.CheckSmoke(report, directory);
        }
    }

    private static void Check(JsonElement report, bool execute)
    {
        Get(report, "Mode").ShouldBe("edition-matrix");
        ReaderRoutingAudit.Matrix(report, execute ? "historical" : "inventory", live: true);
        report.GetProperty("Baseline").GetProperty("IdentityVerified").GetBoolean().ShouldBeFalse();
        report.GetProperty("Provenance").GetProperty("SelectedSnapshotVerified").GetBoolean().ShouldBeFalse();
        (report.GetProperty("DecodedPolicy").ValueKind == JsonValueKind.Null).ShouldBeTrue();
        string engine = execute ? "production" : "none-inventory-only";
        Get(report, "Engine").ShouldBe(engine);
        var rows = report.GetProperty("Rows").EnumerateArray().ToArray();
        (rows.Select(r => Get(r.GetProperty("Profile"), "Id"))).ToArray().ShouldBe((Profiles).ToArray());
        (rows.Select(r => Get(r.GetProperty("Profile"), "RecommendationUri"))).ToArray().ShouldBe((Recommendations.Select(uri => "https://www.w3.org/TR/" + uri)).ToArray());
        int executions = 0;
        foreach (var row in rows)
        {
            var profile = row.GetProperty("Profile");
            string id = Get(profile, "Id");
            bool unsupported = id.StartsWith("XML11", StringComparison.Ordinal) || id.StartsWith("NS11", StringComparison.Ordinal);
            bool supported = id is "XML10-ed5" or "NS10-ed3";
            Get(profile, "Status").ShouldBe(unsupported ? "unsupported" : "unverified");
            Get(profile, "Availability").ShouldBe(unsupported ? "unsupported-deferred" : supported ? "supported-processing-combination" : "historical-no-selectable-mode");
            Get(profile, "CompleteConformance").ShouldBe("unverified");
            var results = row.GetProperty("Results").EnumerateArray().ToArray();
            results.Length.ShouldBe(2585);
            row.GetProperty("Total").GetInt32().ShouldBe(2585);
            results.Select(r => r.GetProperty("Ordinal").GetInt32()).ShouldBe(Enumerable.Range(1, 2585));
            MetadataHash(results).ShouldBe("378392b2f3210b545c266c0f45321b945713aaaa721fd8d4f94573b805979da8");
            Selected.ShouldAllMatch(selected => results.Any(r => string.Equals(Get(r, "Id"), selected, StringComparison.Ordinal)).ShouldBeTrue());
            foreach (var test in results)
            {
                string testId = Get(test, "Id");
                string status = Get(test, "Status"), coverage = Get(test, "CoverageStatus");
                (new[] { "harness-error", "fail", "unverified" }).Contains(status, StringComparer.Ordinal).ShouldBeFalse();
                (new[] { "applicable", "not-applicable", "policy-excluded", "optional", "unresolved" }).Contains(coverage, StringComparer.Ordinal).ShouldBeTrue();
                Get(test, "Reason").ShouldNotBeEmpty();
                Get(test, "CoverageReason").ShouldNotBeEmpty();
                int selection = Array.IndexOf(Selected, testId);
                if (selection >= 0) coverage.ShouldBe(Coverage(id, selection));
                bool shouldExecute = execute && ((string.Equals(id, "XML10-ed5", StringComparison.Ordinal) && selection is 0 or 1) || (string.Equals(id, "NS10-ed3", StringComparison.Ordinal) && selection is >= 2 and <= 4));
                if (shouldExecute)
                {
                    status.ShouldBe("pass");
                    Get(test, "ExecutionStatus").ShouldBe("pass");
                    Get(test, "InputSha256").ShouldMatch("^[0-9a-f]{64}$");
                    executions++;
                }
                else
                {
                    test.GetProperty("InputSha256").ValueKind.ShouldBe(JsonValueKind.Null);
                    Get(test, "ExecutionStatus").ShouldBe("not-run");
                    if (selection >= 0) status.ShouldBe(execute && string.Equals(coverage, "applicable", StringComparison.Ordinal) ? "not-evaluated" : coverage);
                }
            }
        }
        executions.ShouldBe(execute ? 5 : 0);
        report.GetProperty("Executions").GetInt32().ShouldBe(executions);
    }

    private static string Coverage(string profile, int selection)
    {
        bool ns = profile.StartsWith("NS", StringComparison.Ordinal);
        if (selection is >= 2 and <= 4) return ns ? "applicable" : "not-applicable";
        if (ns) return "not-applicable";
        return selection switch { 5 => "unresolved", 6 => "policy-excluded", _ => "applicable" };
    }

    // Preserve the original sorted compact JSON fingerprint of ASCII catalog metadata.
    private static string MetadataHash(JsonElement[] rows)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            writer.WriteStartArray();
            foreach (var row in rows)
            {
                writer.WriteStartObject();
                writer.WriteStartObject("Attributes");
                foreach (var attribute in row.GetProperty("Attributes").EnumerateObject().OrderBy(a => a.Name, StringComparer.Ordinal))
                {
                    string value = attribute.Value.GetString()!;
                    (attribute.Name.All(char.IsAscii) && value.All(char.IsAscii)).ShouldBeTrue();
                    writer.WriteString(attribute.Name, value);
                }
                writer.WriteEndObject();
                writer.WriteString("Id", Get(row, "Id"));
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        return Convert.ToHexStringLower(SHA256.HashData(stream.ToArray()));
    }

    internal static void CheckIdentity(JsonElement identity, string engine, string runtime, string route, bool live = true)
    {
        Fields(identity, "Engine", "OwnedExceptionType", "BuildAssertion", "VerifiedSourceBinaryProvenance", "Runtime", "Tool", "Components", "Limitations");
        Get(identity, "Engine").ShouldBe(engine);
        Get(identity, "OwnedExceptionType").ShouldBe("CoreXml.XmlProcessingException");
        identity.GetProperty("VerifiedSourceBinaryProvenance").GetBoolean().ShouldBeFalse();
        var build = identity.GetProperty("BuildAssertion");
        Fields(build, "SourceRevisionId", "NETCoreSdkVersion", "Status");
        Get(build, "Status").ShouldBe("unverified-build-assertion");
        string.IsNullOrEmpty(Get(build, "SourceRevisionId")).ShouldBeFalse();
        string.IsNullOrEmpty(Get(build, "NETCoreSdkVersion")).ShouldBeFalse();
        var actualRuntime = identity.GetProperty("Runtime");
        Fields(actualRuntime, "Framework", "Version");
        string.IsNullOrEmpty(Get(actualRuntime, "Framework")).ShouldBeFalse();
        Get(actualRuntime, "Framework").ShouldBe(runtime);
        string.IsNullOrEmpty(Get(actualRuntime, "Version")).ShouldBeFalse();
        string.IsNullOrEmpty(Get(identity, "Limitations")).ShouldBeFalse();
        Assembly tool = typeof(EditionMatrix).Assembly;
        CheckComponent(identity.GetProperty("Tool"), "XmlConformance", "XmlConformance", tool, live);
        var components = identity.GetProperty("Components").EnumerateArray().ToArray();
        components.Length.ShouldBe(route switch { "historical" or "decoded" or "decoded-v1" or "decoded-xml11" or "decoded-xml11-v1" => 3, "inventory" => 0, "owned" or "event" or "decoded-public" => 2, "experimental" => 1, _ => throw new ArgumentOutOfRangeException(nameof(route)) });
        if (string.Equals(route, "historical", StringComparison.Ordinal))
        {
            CheckComponent(components[0], "nonshipping-historical-native-reader-guard", "XmlConformance", tool, live);
            CheckComponent(components[1], "System.Xml-parser", "System.Private.Xml", typeof(System.Xml.XmlReader).Assembly, live);
            CheckComponent(components[2], "historical-owned-reader-base", "CoreXml", typeof(CoreXmlReader).Assembly, live);
            var toolFields = identity.GetProperty("Tool").EnumerateObject().Where(p => !string.Equals(p.Name, "Role", StringComparison.Ordinal)).OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => (p.Name, p.Value.GetString()));
            components[0].EnumerateObject().Where(p => !string.Equals(p.Name, "Role", StringComparison.Ordinal)).OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => (p.Name, p.Value.GetString())).ShouldBe(toolFields);
        }
        else if (route is "decoded" or "decoded-v1" or "decoded-xml11" or "decoded-xml11-v1")
        {
            bool consolidated = !route.EndsWith("-v1", StringComparison.Ordinal); (consolidated || !live).ShouldBeTrue();
            string prefix = route.StartsWith("decoded-xml11", StringComparison.Ordinal) ? "decoded-xml11" : "decoded";
            CheckComponent(components[0], prefix + (consolidated ? "-historical-profile" : "-experimental"), consolidated ? "CoreXml" : "CoreXml.Reader.Experimental", typeof(CoreXmlReader).Assembly, live);
            CheckComponent(components[1], "decoded-owned-reader-base", "CoreXml", typeof(CoreXmlReader).Assembly, live);
            CheckComponent(components[2], "System.Xml-support-not-production-parser", "System.Private.Xml", typeof(System.Xml.XmlReader).Assembly, live);
            if (consolidated)
            {
                var first = components[0].EnumerateObject().Where(p => !string.Equals(p.Name, "Role", StringComparison.Ordinal)).OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => (p.Name, p.Value.GetString()));
                components[1].EnumerateObject().Where(p => !string.Equals(p.Name, "Role", StringComparison.Ordinal)).OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => (p.Name, p.Value.GetString())).ShouldBe(first);
            }
        }
        else if (route is "owned" or "event" or "decoded-public")
        {
            CheckComponent(components[0], route switch { "event" => "production-public-event-reader", "decoded-public" => "production-public-decoded-reader", _ => "production-public-candidate-reader" }, "CoreXml", typeof(CoreXmlReader).Assembly, live);
            CheckComponent(components[1], "System.Xml-support-not-production-parser", "System.Private.Xml", typeof(System.Xml.XmlReader).Assembly, live);
        }
        else if (string.Equals(route, "experimental", StringComparison.Ordinal)) CheckComponent(components[0], "public-experimental-UTF8-token", "CoreXml", typeof(Utf8XmlReader).Assembly, live);
    }

    private static void CheckComponent(JsonElement component, string role, string name, Assembly assembly, bool live)
    {
        Fields(component, "Role", "Name", "AssemblyVersion", "InformationalVersion", "FileVersion", "SourceRevisionBuildAssertion", "Sha256", "HashStatus");
        Get(component, "Role").ShouldBe(role);
        Get(component, "Name").ShouldBe(name);
        foreach (string field in new[] { "AssemblyVersion", "InformationalVersion", "FileVersion", "SourceRevisionBuildAssertion" }) string.IsNullOrEmpty(Get(component, field)).ShouldBeFalse(field);
        Get(component, "HashStatus").ShouldBe("observed-on-disk-file-not-verified-loaded-image");
        Get(component, "Sha256").ShouldMatch(@"\A[0-9a-f]{64}\z");
        if (live)
        {
            using var file = File.OpenRead(assembly.Location);
            Get(component, "Sha256").ShouldBe(Convert.ToHexStringLower(SHA256.HashData(file)));
        }
    }

    internal static void Fields(JsonElement value, params string[] names) => value.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ShouldBe(names.Order(StringComparer.Ordinal));
    internal static string Get(JsonElement value, string property) => value.GetProperty(property).GetString()!;
}

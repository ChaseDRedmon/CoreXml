using System.Security.Cryptography;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using XmlConformance;
using Xunit;

namespace SystemTextXml.Tests;

[Collection("Selected diagnostics console")]
public sealed class FourthEditionMatrixTests
{
    [Theory]
    [InlineData("ordinary", "valid", "XML1.0", "", "", "yes", "none", false, null)]
    [InlineData("invalid", "invalid", "XML1.0", "1.0", "4", "yes", "none", false, null)]
    [InlineData("xml11-provenance", "not-wf", "XML1.1", "1.0", "1 2 3 4", "yes", "none", false, null)]
    [InlineData("namespace", "not-wf", "NS1.0", "", "", "yes", "none", false, null)]
    [InlineData("fifth-only", "valid", "XML1.0", "1.0", "5", "yes", "none", true, "different specification edition")]
    [InlineData("xml11", "valid", "XML1.1", "1.1", "", "yes", "none", true, "unsupported XML/namespace version")]
    [InlineData("xml11-unattributed", "valid", "XML1.1", "", "", "yes", "none", true, "unsupported XML/namespace version")]
    [InlineData("ns11", "valid", "NS1.1", "1.0", "4", "yes", "none", true, "unsupported XML/namespace version")]
    [InlineData("unattributed", "valid", "XML1.0", "", "1 2 3 4", "yes", "none", false, "unresolved XML edition attribution")]
    [InlineData("authenticated-gate", "valid", "XML1.0", "", "1 2 3 4", "yes", "none", true, null)]
    [InlineData("mixed-versions", "valid", "XML1.0", "1.0 1.1", "4", "yes", "none", false, "unresolved XML edition attribution")]
    [InlineData("namespace-disabled", "valid", "XML1.0", "1.0", "4", "no", "none", true, "namespace-disabled profile")]
    [InlineData("external", "valid", "XML1.0", "1.0", "4", "yes", "general", true, "external entities required by manifest")]
    [InlineData("optional", "error", "XML1.0", "1.0", "4", "yes", "none", true, "optional-error case")]
    [InlineData("unknown-category", "ordinary", "XML1.0", "1.0", "4", "yes", "none", true, "unknown expected category")]
    public void Selector_uses_declared_metadata_not_case_labels(string label, string kind, string recommendation,
        string version, string edition, string namespaces, string entities, bool authenticated, string? expected)
    {
        // The Boolean is the exact authenticated-cohort selection gate, not parser or version authority.
        Assert.False(string.IsNullOrWhiteSpace(label));
        Assert.Equal(expected, Selection.FourthSkipReason(kind, recommendation, version, edition,
            namespaces, entities, authenticated));
    }

    [Fact]
    public void Authentication_requires_the_exact_cohort_and_never_changes_original_attributes()
    {
        var test = new XElement("TEST", new XAttribute("ID", "ordinary-unattributed"),
            new XAttribute("TYPE", "valid"), new XAttribute("RECOMMENDATION", "XML1.0"),
            new XAttribute("EDITION", "1 2 3 4"));
        string original = test.ToString(SaveOptions.DisableFormatting);
        var fourth = EditionProfiles.All.Single(p => string.Equals(p.Id, "XML10-ed4", StringComparison.Ordinal));
        Assert.Equal("unresolved", EditionProfiles.Classify(fourth, test).Status);
        Assert.Throws<InvalidDataException>(() => HistoricalEditionAdjudication.Verify([test]));
        Assert.Equal(original, test.ToString(SaveOptions.DisableFormatting));
        Assert.Null(test.Attribute("VERSION"));

        test.SetAttributeValue("RECOMMENDATION", "XML1.1");
        test.SetAttributeValue("VERSION", "1.0");
        Assert.Equal("applicable", EditionProfiles.Classify(fourth, test).Status);
        Assert.Equal("not-applicable", EditionProfiles.Classify(
            EditionProfiles.All.Single(p => string.Equals(p.Id, "XML10-ed5", StringComparison.Ordinal)), test).Status);
        Assert.Null(Selection.FourthSkipReason("valid", "XML1.1", "1.0", "1 2 3 4", "yes", "none", false));
        Assert.Equal("unsupported XML/namespace version",
            Selection.SkipReason("valid", "XML1.1", "1.0", "1 2 3 4", "yes", "none"));
    }

    [Fact]
    public void Fourth_projection_is_invocation_local_and_preserves_the_registry_and_default_policy()
    {
        string before = JsonSerializer.Serialize(EditionProfiles.All);
        string policy = JsonSerializer.Serialize(EditionMatrix.CandidateProductionPolicy());
        Assert.Equal(new[] { "XML10-ed1", "XML10-ed2", "XML10-ed3", "XML10-ed4", "XML10-ed5",
            "XML11-ed1", "XML11-ed2", "NS10-ed1", "NS10-ed2", "NS10-ed3", "NS11-ed1", "NS11-ed2" },
            EditionProfiles.All.Select(p => p.Id), StringComparer.Ordinal);
        foreach (var profile in EditionProfiles.All)
        {
            var projected = profile.ForFourthExecution();
            bool target = profile.Id is "XML10-ed4" or "NS10-ed3";
            Assert.NotSame(profile, projected);
            Assert.Equal(profile.Id, projected.Id);
            Assert.Equal(profile.RecommendationUri, projected.RecommendationUri);
            Assert.Equal(profile.Status, projected.Status);
            Assert.Equal(profile.NormativeXmlReferences, projected.NormativeXmlReferences);
            Assert.Equal(target ? "supported-processing-combination" : "inventory-only-in-fourth-mode", projected.Availability);
            Assert.Equal(target ? "explicit-selection-and-fourth-policy-only" : "inventory-only", projected.ExecutionPolicy);
            Assert.Equal(target ? "XML10-ed4/NS10-ed3" : null, projected.ProcessingCombination);
            Assert.Equal("harness-choice-not-w3c-required", projected.PairingAuthority);
            Assert.Equal("unverified", projected.CompleteConformance);
            Assert.Equal("unverified", projected.HistoricalBinarySupport);
        }
        Assert.Equal("historical-no-selectable-mode", EditionProfiles.All.Single(p => string.Equals(p.Id, "XML10-ed4", StringComparison.Ordinal)).Availability);
        Assert.Equal("XML10-ed5/NS10-ed3", EditionProfiles.All.Single(p => string.Equals(p.Id, "NS10-ed3", StringComparison.Ordinal)).ProcessingCombination);
        Assert.Equal(before, JsonSerializer.Serialize(EditionProfiles.All));
        using var fourth = JsonDocument.Parse(JsonSerializer.Serialize(EditionMatrix.CandidateProductionPolicy(true)));
        Assert.Equal("Fourth", fourth.RootElement.GetProperty("XmlEdition").GetString());
        Assert.Equal("XML10-ed4/NS10-ed3", fourth.RootElement.GetProperty("ProcessingCombination").GetString());
        Assert.False(fourth.RootElement.GetProperty("CompleteProfile").GetBoolean());
        Assert.Equal(policy, JsonSerializer.Serialize(EditionMatrix.CandidateProductionPolicy()));
        using var legacy = JsonDocument.Parse(policy);
        Assert.False(legacy.RootElement.TryGetProperty("XmlEdition", out _));
        Assert.False(legacy.RootElement.TryGetProperty("ProcessingCombination", out _));
    }

    public static TheoryData<string[]> IncompatibleArguments => new()
    {
        new[] { "--production-native-reader" },
        new[] { "--production-decoded-text-reader" },
        new[] { "--production-event-reader" },
        new[] { "--baseline-report", "missing-baseline.json" },
        new[] { "--probe-optional-encodings" },
        new[] { "--probe-internal-dtd-validity" },
        new[] { "--token-xml10-version-numbers" },
        new[] { "--xml11-simple-attributes" },
        new[] { "--xml11-content-models" },
        new[] { "--xml11-text-entities" }
    };

    [Theory]
    [MemberData(nameof(IncompatibleArguments))]
    public void Actual_cli_rejects_incompatible_flags_before_opening_any_input(string[] incompatible)
    {
        AssertEarlyRejection("production", includeArchive: true, incompatible);
    }

    [Theory]
    [InlineData("production", false)]
    [InlineData("experimental", true)]
    [InlineData("decoded", true)]
    [InlineData("decoded-xml11", true)]
    public void Actual_cli_requires_production_and_archive_before_opening_any_input(string engine, bool includeArchive)
    {
        AssertEarlyRejection(engine, includeArchive, []);
    }

    private static void AssertEarlyRejection(string engine, bool includeArchive, string[] extra)
    {
        string directory = Path.Combine(Path.GetTempPath(), "stx-fourth-arguments-" + Guid.NewGuid().ToString("N"));
        string report = Path.Combine(directory, "report.json");
        string manifest = Path.Combine(directory, "missing.xml");
        string archive = Path.Combine(directory, "missing.zip");
        string[] args = ["--edition-matrix", manifest, report, "--engine", engine,
            "--case", "ordinary", "--production-fourth-edition",
            .. (includeArchive ? new[] { "--archive", archive } : Array.Empty<string>()), .. extra];
        TextWriter previous = Console.Error;
        try
        {
            using var error = new StringWriter();
            Console.SetError(error);
            Assert.Equal(2, RunCli(args));
            Assert.StartsWith("Edition matrix input/report error: --production-fourth-edition requires", error.ToString());
            Assert.False(File.Exists(manifest));
            Assert.False(File.Exists(archive));
            Assert.False(File.Exists(report));
            Assert.False(Directory.Exists(directory));
        }
        finally { Console.SetError(previous); }
    }

    [CorpusFact, Trait("Category", "Corpus")]
    public void Selected_originals_execute_only_in_Fourth_and_NS3_targets_without_rewriting_metadata()
    {
        string registry = JsonSerializer.Serialize(EditionProfiles.All);
        string defaultPolicy = JsonSerializer.Serialize(EditionMatrix.CandidateProductionPolicy());
        string root = CorpusRepository.CorpusRoot;
        string manifest = Path.Combine(root, "xmlconf.xml");
        string archive = CorpusRepository.ArchivePath;
        string overlay = Path.Combine(CorpusRepository.Root, "tools/XmlConformance/overlays/w3c-20130923-paths.json");
        string report = Path.Combine(Path.GetTempPath(), "stx-fourth-selected-" + Guid.NewGuid().ToString("N") + ".json");
        string[] ids = ["rmt-014", "rmt-016", "rmt-019", "x-rmt-008b", "rmt-ns10-012", "rmt-e3e-13", "valid-sa-001"];
        // Existing ordinary NS original and effective attributes are documented in CONFORMANCE.md.
        // No input is reconstructed, copied, decoded or changed for this invocation.
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, XmlResolver = new LocalCatalogResolver(root) };
        using var reader = XmlReader.Create(manifest, settings);
        var catalog = Catalog.Validate(XDocument.Load(reader));
        var originals = ids.ToDictionary(id => id, id => catalog.Single(t => string.Equals((string?)t.Attribute("ID"), id, StringComparison.Ordinal)), StringComparer.Ordinal);
        try
        {
            Assert.Equal(0, RunCli(["--edition-matrix", manifest, report, "--engine", "production",
                "--production-fourth-edition", "--archive", archive, "--overlay", overlay,
                .. ids.SelectMany(id => new[] { "--case", id })]));
            using var document = JsonDocument.Parse(File.ReadAllBytes(report));
            var result = document.RootElement;
            Assert.Equal("consolidated-core-reader-source-v2", result.GetProperty("RoutingContract").GetString());
            Assert.True(result.GetProperty("ProductionFourthEdition").GetBoolean());
            Assert.True(result.GetProperty("ProductionStructuredOutcomes").GetBoolean());
            Assert.Equal("selected-ids", result.GetProperty("BehaviorSelection").GetString());
            Assert.Equal(ids.OrderBy(id => id, StringComparer.Ordinal),
                result.GetProperty("SelectedCases").EnumerateArray().Select(v => v.GetString()!), StringComparer.Ordinal);
            Assert.Equal(6, result.GetProperty("Executions").GetInt32());
            Assert.Equal(JsonValueKind.Null, result.GetProperty("HistoricalEditionAdjudication").ValueKind);
            var axes = result.GetProperty("ProcessingAxes");
            Assert.Equal("XML10-ed4", axes.GetProperty("Xml").GetString());
            Assert.Equal("NS10-ed3", axes.GetProperty("Namespaces").GetString());
            Assert.Equal("denied", axes.GetProperty("ExternalResolution").GetString());
            Assert.False(axes.GetProperty("CompleteProfile").GetBoolean());
            var policy = result.GetProperty("ProductionPolicy");
            Assert.Equal("Fourth", policy.GetProperty("XmlEdition").GetString());
            Assert.Equal("XML10-ed4/NS10-ed3", policy.GetProperty("ProcessingCombination").GetString());
            Assert.Equal("XmlSerializerOptions.CreateReader(Stream)", policy.GetProperty("Reader").GetString());
            Assert.Equal("owned-core-reader", policy.GetProperty("ReaderBackend").GetString());
            Assert.False(policy.TryGetProperty("UseNativeReader", out _));
            Assert.False(policy.GetProperty("CompleteProfile").GetBoolean());
            Assert.Contains(result.GetProperty("EngineIdentity").GetProperty("Components").EnumerateArray(),
                component => string.Equals(component.GetProperty("Role").GetString(), "production-public-candidate-reader", StringComparison.Ordinal));
            var provenance = result.GetProperty("Provenance");
            Assert.Equal(archive, provenance.GetProperty("Archive").GetString());
            Assert.Equal("f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb",
                provenance.GetProperty("ArchiveSha256").GetString());
            Assert.True(provenance.GetProperty("MatchesPinnedArchive").GetBoolean());
            Assert.True(provenance.GetProperty("SelectedSnapshotVerified").GetBoolean());
            Assert.False(provenance.GetProperty("ExtractedCorpusVerified").GetBoolean());
            Assert.NotEqual(JsonValueKind.Null, result.GetProperty("AppliedOverlay").ValueKind);
            var rows = result.GetProperty("Rows").EnumerateArray().ToArray();
            Assert.Equal(EditionProfiles.All.Select(p => p.Id), rows.Select(r => r.GetProperty("Profile").GetProperty("Id").GetString()!), StringComparer.Ordinal);
            foreach (var row in rows)
            {
                string profile = row.GetProperty("Profile").GetProperty("Id").GetString()!;
                bool target = profile is "XML10-ed4" or "NS10-ed3";
                Assert.Equal(target ? "XML10-ed4/NS10-ed3" : null,
                    row.GetProperty("Profile").GetProperty("ProcessingCombination").GetString());
                foreach (string id in ids)
                {
                    var observed = row.GetProperty("Results").EnumerateArray().Single(r => string.Equals(r.GetProperty("Id").GetString(), id, StringComparison.Ordinal));
                    var attributes = observed.GetProperty("Attributes");
                    Assert.Equal(originals[id].Attributes().OrderBy(a => a.Name.ToString(), StringComparer.Ordinal).Select(a => (a.Name.ToString(), a.Value)),
                        attributes.EnumerateObject().OrderBy(a => a.Name, StringComparer.Ordinal).Select(a => (a.Name, a.Value.GetString()!)));
                    bool executed = string.Equals(profile, "XML10-ed4", StringComparison.Ordinal) && (id is "rmt-014" or "rmt-016" or "rmt-019" or "rmt-e3e-13" or "valid-sa-001")
                        || string.Equals(profile, "NS10-ed3", StringComparison.Ordinal) && string.Equals(id, "rmt-ns10-012", StringComparison.Ordinal);
                    if (string.Equals(profile, "XML10-ed4", StringComparison.Ordinal) && string.Equals(id, "x-rmt-008b", StringComparison.Ordinal))
                        Assert.Equal("not-applicable", observed.GetProperty("CoverageStatus").GetString());
                    if (!target || !executed)
                    {
                        Assert.Equal("not-run", observed.GetProperty("ExecutionStatus").GetString());
                        Assert.Equal(JsonValueKind.Null, observed.GetProperty("InputSha256").ValueKind);
                        Assert.Equal(JsonValueKind.Null, observed.GetProperty("ProductionEvaluation").ValueKind);
                        continue;
                    }
                    Assert.Equal("applicable", observed.GetProperty("CoverageStatus").GetString());
                    Uri basis = Catalog.ResolveBaseUri(manifest, originals[id].AncestorsAndSelf().Reverse());
                    string input = LocalCatalogResolver.CheckedPath(root, new Uri(basis, (string)originals[id].Attribute("URI")!));
                    Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(input))).ToLowerInvariant(),
                        observed.GetProperty("InputSha256").GetString());
                    bool e13 = string.Equals(id, "rmt-e3e-13", StringComparison.Ordinal);
                    // This Fourth-applicable original requires an unsupported encoding. Its
                    // policy refusal is an attempted observation, not a syntax rejection/pass.
                    bool encodingExcluded = string.Equals(id, "rmt-014", StringComparison.Ordinal);
                    bool excluded = e13 || encodingExcluded;
                    Assert.Equal(excluded ? "policy-excluded" : "pass", observed.GetProperty("Status").GetString());
                    Assert.Equal(excluded ? "policy-excluded" : "pass", observed.GetProperty("ExecutionStatus").GetString());
                    var outcome = observed.GetProperty("ProductionEvaluation");
                    if (string.Equals(id, "valid-sa-001", StringComparison.Ordinal))
                    {
                        Assert.Equal("accepted-to-eof", outcome.GetProperty("Outcome").GetString());
                        Assert.Equal(JsonValueKind.Null, outcome.GetProperty("ExceptionType").ValueKind);
                        Assert.Equal(JsonValueKind.Null, outcome.GetProperty("LineNumber").ValueKind);
                        Assert.Equal(JsonValueKind.Null, outcome.GetProperty("LinePosition").ValueKind);
                        Assert.Equal("valid", attributes.GetProperty("TYPE").GetString());
                    }
                    else
                    {
                        Assert.Equal(excluded ? "policy-excluded" : "rejected", outcome.GetProperty("Outcome").GetString());
                        Assert.Equal("System.Text.Xml.XmlProcessingException", outcome.GetProperty("ExceptionType").GetString());
                        Assert.True(outcome.GetProperty("LineNumber").GetInt32() > 0);
                        Assert.True(outcome.GetProperty("LinePosition").GetInt32() > 0);
                        if (e13) Assert.StartsWith("unresolved-entity-policy:", observed.GetProperty("Reason").GetString());
                        if (encodingExcluded) Assert.StartsWith("encoding-profile-policy:", observed.GetProperty("Reason").GetString());
                        Assert.Equal(e13 ? "invalid" : "not-wf", attributes.GetProperty("TYPE").GetString());
                    }
                }
            }
            foreach (string id in new[] { "rmt-014", "rmt-016", "rmt-019" })
            {
                Assert.Equal("XML1.1", (string?)originals[id].Attribute("RECOMMENDATION"));
                Assert.Equal("1.0", (string?)originals[id].Attribute("VERSION"));
                Assert.Equal("1 2 3 4", (string?)originals[id].Attribute("EDITION"));
            }
            Assert.Equal("5", (string?)originals["x-rmt-008b"].Attribute("EDITION"));
            Assert.Equal("1.0", (string?)originals["x-rmt-008b"].Attribute("VERSION"));
            Assert.Equal("valid", (string?)originals["x-rmt-008b"].Attribute("TYPE"));
            Assert.Equal("NS1.0", (string?)originals["rmt-ns10-012"].Attribute("RECOMMENDATION"));
            Assert.Equal("012.xml", (string?)originals["rmt-ns10-012"].Attribute("URI"));
            Assert.Equal("1", (string?)originals["rmt-ns10-012"].Attribute("SECTIONS"));
            foreach (string id in new[] { "rmt-ns10-012", "rmt-e3e-13" })
            {
                Assert.Null(originals[id].Attribute("VERSION"));
                Assert.Null(originals[id].Attribute("EDITION"));
            }
            Assert.Equal(registry, JsonSerializer.Serialize(EditionProfiles.All));
            Assert.Equal(defaultPolicy, JsonSerializer.Serialize(EditionMatrix.CandidateProductionPolicy()));
        }
        finally { File.Delete(report); }
    }

    private static int RunCli(string[] args) => (int)typeof(Catalog).Assembly.EntryPoint!.Invoke(null, [args])!;
}

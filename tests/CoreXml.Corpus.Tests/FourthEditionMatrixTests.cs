using System.Security.Cryptography;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using XmlConformance;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class FourthEditionMatrixTests
{
    [TestCase("ordinary","valid","XML1.0","","","yes","none",false,null)]
    [TestCase("invalid","invalid","XML1.0","1.0","4","yes","none",false,null)]
    [TestCase("xml11-provenance","not-wf","XML1.1","1.0","1 2 3 4","yes","none",false,null)]
    [TestCase("namespace","not-wf","NS1.0","","","yes","none",false,null)]
    [TestCase("fifth-only","valid","XML1.0","1.0","5","yes","none",true,"different specification edition")]
    [TestCase("xml11","valid","XML1.1","1.1","","yes","none",true,"unsupported XML/namespace version")]
    [TestCase("xml11-unattributed","valid","XML1.1","","","yes","none",true,"unsupported XML/namespace version")]
    [TestCase("ns11","valid","NS1.1","1.0","4","yes","none",true,"unsupported XML/namespace version")]
    [TestCase("unattributed","valid","XML1.0","","1 2 3 4","yes","none",false,"unresolved XML edition attribution")]
    [TestCase("authenticated-gate","valid","XML1.0","","1 2 3 4","yes","none",true,null)]
    [TestCase("mixed-versions","valid","XML1.0","1.0 1.1","4","yes","none",false,"unresolved XML edition attribution")]
    [TestCase("namespace-disabled","valid","XML1.0","1.0","4","no","none",true,"namespace-disabled profile")]
    [TestCase("external","valid","XML1.0","1.0","4","yes","general",true,"external entities required by manifest")]
    [TestCase("optional","error","XML1.0","1.0","4","yes","none",true,"optional-error case")]
    [TestCase("unknown-category","ordinary","XML1.0","1.0","4","yes","none",true,"unknown expected category")]
    public void Selector_uses_declared_metadata_not_case_labels(string label, string kind, string recommendation,
        string version, string edition, string namespaces, string entities, bool authenticated, string? expected)
    {
        // The Boolean is the exact authenticated-cohort selection gate, not parser or version authority.
        string.IsNullOrWhiteSpace(label).ShouldBeFalse();
        Selection.FourthSkipReason(kind, recommendation, version, edition,
            namespaces, entities, authenticated).ShouldBe(expected);
    }

    [Test]
    public void Authentication_requires_the_exact_cohort_and_never_changes_original_attributes()
    {
        var test = new XElement("TEST", new XAttribute("ID", "ordinary-unattributed"),
            new XAttribute("TYPE", "valid"), new XAttribute("RECOMMENDATION", "XML1.0"),
            new XAttribute("EDITION", "1 2 3 4"));
        string original = test.ToString(SaveOptions.DisableFormatting);
        var fourth = EditionProfiles.All.Single(p => string.Equals(p.Id, "XML10-ed4", StringComparison.Ordinal));
        EditionProfiles.Classify(fourth, test).Status.ShouldBe("unresolved");
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => HistoricalEditionAdjudication.Verify([test]));
        test.ToString(SaveOptions.DisableFormatting).ShouldBe(original);
        test.Attribute("VERSION").ShouldBeNull();

        test.SetAttributeValue("RECOMMENDATION", "XML1.1");
        test.SetAttributeValue("VERSION", "1.0");
        EditionProfiles.Classify(fourth, test).Status.ShouldBe("applicable");
        EditionProfiles.Classify(
            EditionProfiles.All.Single(p => string.Equals(p.Id, "XML10-ed5", StringComparison.Ordinal)), test).Status.ShouldBe("not-applicable");
        Selection.FourthSkipReason("valid", "XML1.1", "1.0", "1 2 3 4", "yes", "none", false).ShouldBeNull();
        Selection.SkipReason("valid", "XML1.1", "1.0", "1 2 3 4", "yes", "none").ShouldBe("unsupported XML/namespace version");
    }

    [Test]
    public void Fourth_projection_is_invocation_local_and_preserves_the_registry_and_default_policy()
    {
        string before = JsonSerializer.Serialize(EditionProfiles.All);
        string policy = JsonSerializer.Serialize(EditionMatrix.CandidateProductionPolicy());
        (EditionProfiles.All.Select(p => p.Id)).ToArray().ShouldBe((new[] { "XML10-ed1", "XML10-ed2", "XML10-ed3", "XML10-ed4", "XML10-ed5",
            "XML11-ed1", "XML11-ed2", "NS10-ed1", "NS10-ed2", "NS10-ed3", "NS11-ed1", "NS11-ed2" }).ToArray());
        foreach (var profile in EditionProfiles.All)
        {
            var projected = profile.ForFourthExecution();
            bool target = profile.Id is "XML10-ed4" or "NS10-ed3";
            projected.ShouldNotBeSameAs(profile);
            projected.Id.ShouldBe(profile.Id);
            projected.RecommendationUri.ShouldBe(profile.RecommendationUri);
            projected.Status.ShouldBe(profile.Status);
            projected.NormativeXmlReferences.ShouldBe(profile.NormativeXmlReferences);
            projected.Availability.ShouldBe(target ? "supported-processing-combination" : "inventory-only-in-fourth-mode");
            projected.ExecutionPolicy.ShouldBe(target ? "explicit-selection-and-fourth-policy-only" : "inventory-only");
            projected.ProcessingCombination.ShouldBe(target ? "XML10-ed4/NS10-ed3" : null);
            projected.PairingAuthority.ShouldBe("harness-choice-not-w3c-required");
            projected.CompleteConformance.ShouldBe("unverified");
            projected.HistoricalBinarySupport.ShouldBe("unverified");
        }
        EditionProfiles.All.Single(p => string.Equals(p.Id, "XML10-ed4", StringComparison.Ordinal)).Availability.ShouldBe("historical-no-selectable-mode");
        EditionProfiles.All.Single(p => string.Equals(p.Id, "NS10-ed3", StringComparison.Ordinal)).ProcessingCombination.ShouldBe("XML10-ed5/NS10-ed3");
        JsonSerializer.Serialize(EditionProfiles.All).ShouldBe(before);
        using var fourth = JsonDocument.Parse(JsonSerializer.Serialize(EditionMatrix.CandidateProductionPolicy(true)));
        fourth.RootElement.GetProperty("XmlEdition").GetString().ShouldBe("Fourth");
        fourth.RootElement.GetProperty("ProcessingCombination").GetString().ShouldBe("XML10-ed4/NS10-ed3");
        fourth.RootElement.GetProperty("CompleteProfile").GetBoolean().ShouldBeFalse();
        JsonSerializer.Serialize(EditionMatrix.CandidateProductionPolicy()).ShouldBe(policy);
        using var legacy = JsonDocument.Parse(policy);
        legacy.RootElement.TryGetProperty("XmlEdition", out _).ShouldBeFalse();
        legacy.RootElement.TryGetProperty("ProcessingCombination", out _).ShouldBeFalse();
    }

    public static IEnumerable<TestCaseData> IncompatibleArguments =>
    [
        new((object)new[] { "--production-native-reader" }),
        new((object)new[] { "--production-decoded-text-reader" }),
        new((object)new[] { "--production-event-reader" }),
        new((object)new[] { "--baseline-report", "missing-baseline.json" }),
        new((object)new[] { "--probe-optional-encodings" }),
        new((object)new[] { "--probe-internal-dtd-validity" }),
        new((object)new[] { "--token-xml10-version-numbers" }),
        new((object)new[] { "--xml11-simple-attributes" }),
        new((object)new[] { "--xml11-content-models" }),
        new((object)new[] { "--xml11-text-entities" })
    ];
    [TestCaseSource(nameof(IncompatibleArguments))]
    public void Actual_cli_rejects_incompatible_flags_before_opening_any_input(string[] incompatible)
    {
        AssertEarlyRejection("production", includeArchive: true, incompatible);
    }
    [TestCase("production",false)]
    [TestCase("experimental",true)]
    [TestCase("decoded",true)]
    [TestCase("decoded-xml11",true)]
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
        using var error = new StringWriter();
        EditionMatrix.Run(args, error).ShouldBe(2);
        error.ToString().ShouldStartWith("Edition matrix input/report error: --production-fourth-edition requires",Shouldly.Case.Sensitive);
        File.Exists(manifest).ShouldBeFalse();
        File.Exists(archive).ShouldBeFalse();
        File.Exists(report).ShouldBeFalse();
        Directory.Exists(directory).ShouldBeFalse();
    }

    [CorpusFact, Category("Corpus")]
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
            RunCli(["--edition-matrix", manifest, report, "--engine", "production",
                "--production-fourth-edition", "--archive", archive, "--overlay", overlay,
                .. ids.SelectMany(id => new[] { "--case", id })]).ShouldBe(0);
            using var document = JsonDocument.Parse(File.ReadAllBytes(report));
            var result = document.RootElement;
            result.GetProperty("RoutingContract").GetString().ShouldBe("consolidated-core-reader-source-v2");
            result.GetProperty("ProductionFourthEdition").GetBoolean().ShouldBeTrue();
            result.GetProperty("ProductionStructuredOutcomes").GetBoolean().ShouldBeTrue();
            result.GetProperty("BehaviorSelection").GetString().ShouldBe("selected-ids");
            (result.GetProperty("SelectedCases").EnumerateArray().Select(v => v.GetString()!)).ToArray().ShouldBe((ids.OrderBy(id => id, StringComparer.Ordinal)).ToArray());
            result.GetProperty("Executions").GetInt32().ShouldBe(6);
            result.GetProperty("HistoricalEditionAdjudication").ValueKind.ShouldBe(JsonValueKind.Null);
            var axes = result.GetProperty("ProcessingAxes");
            axes.GetProperty("Xml").GetString().ShouldBe("XML10-ed4");
            axes.GetProperty("Namespaces").GetString().ShouldBe("NS10-ed3");
            axes.GetProperty("ExternalResolution").GetString().ShouldBe("denied");
            axes.GetProperty("CompleteProfile").GetBoolean().ShouldBeFalse();
            var policy = result.GetProperty("ProductionPolicy");
            policy.GetProperty("XmlEdition").GetString().ShouldBe("Fourth");
            policy.GetProperty("ProcessingCombination").GetString().ShouldBe("XML10-ed4/NS10-ed3");
            policy.GetProperty("Reader").GetString().ShouldBe("XmlSerializerOptions.CreateReader(Stream)");
            policy.GetProperty("ReaderBackend").GetString().ShouldBe("owned-core-reader");
            policy.TryGetProperty("UseNativeReader", out _).ShouldBeFalse();
            policy.GetProperty("CompleteProfile").GetBoolean().ShouldBeFalse();
            result.GetProperty("EngineIdentity").GetProperty("Components").EnumerateArray().Any(component => string.Equals(component.GetProperty("Role").GetString(), "production-public-candidate-reader", StringComparison.Ordinal)).ShouldBeTrue();
            var provenance = result.GetProperty("Provenance");
            provenance.GetProperty("Archive").GetString().ShouldBe(archive);
            provenance.GetProperty("ArchiveSha256").GetString().ShouldBe("f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb");
            provenance.GetProperty("MatchesPinnedArchive").GetBoolean().ShouldBeTrue();
            provenance.GetProperty("SelectedSnapshotVerified").GetBoolean().ShouldBeTrue();
            provenance.GetProperty("ExtractedCorpusVerified").GetBoolean().ShouldBeFalse();
            result.GetProperty("AppliedOverlay").ValueKind.ShouldNotBe(JsonValueKind.Null);
            var rows = result.GetProperty("Rows").EnumerateArray().ToArray();
            (rows.Select(r => r.GetProperty("Profile").GetProperty("Id").GetString()!)).ToArray().ShouldBe((EditionProfiles.All.Select(p => p.Id)).ToArray());
            foreach (var row in rows)
            {
                string profile = row.GetProperty("Profile").GetProperty("Id").GetString()!;
                bool target = profile is "XML10-ed4" or "NS10-ed3";
                row.GetProperty("Profile").GetProperty("ProcessingCombination").GetString().ShouldBe(target ? "XML10-ed4/NS10-ed3" : null);
                foreach (string id in ids)
                {
                    var observed = row.GetProperty("Results").EnumerateArray().Single(r => string.Equals(r.GetProperty("Id").GetString(), id, StringComparison.Ordinal));
                    var attributes = observed.GetProperty("Attributes");
                    attributes.EnumerateObject().OrderBy(a => a.Name, StringComparer.Ordinal).Select(a => (a.Name, a.Value.GetString()!)).ShouldBe(originals[id].Attributes().OrderBy(a => a.Name.ToString(), StringComparer.Ordinal).Select(a => (a.Name.ToString(), a.Value)));
                    bool executed = string.Equals(profile, "XML10-ed4", StringComparison.Ordinal) && (id is "rmt-014" or "rmt-016" or "rmt-019" or "rmt-e3e-13" or "valid-sa-001")
                        || string.Equals(profile, "NS10-ed3", StringComparison.Ordinal) && string.Equals(id, "rmt-ns10-012", StringComparison.Ordinal);
                    if (string.Equals(profile, "XML10-ed4", StringComparison.Ordinal) && string.Equals(id, "x-rmt-008b", StringComparison.Ordinal))
                        observed.GetProperty("CoverageStatus").GetString().ShouldBe("not-applicable");
                    if (!target || !executed)
                    {
                        observed.GetProperty("ExecutionStatus").GetString().ShouldBe("not-run");
                        observed.GetProperty("InputSha256").ValueKind.ShouldBe(JsonValueKind.Null);
                        observed.GetProperty("ProductionEvaluation").ValueKind.ShouldBe(JsonValueKind.Null);
                        continue;
                    }
                    observed.GetProperty("CoverageStatus").GetString().ShouldBe("applicable");
                    Uri basis = Catalog.ResolveBaseUri(manifest, originals[id].AncestorsAndSelf().Reverse());
                    string input = LocalCatalogResolver.CheckedPath(root, new Uri(basis, (string)originals[id].Attribute("URI")!));
                    observed.GetProperty("InputSha256").GetString().ShouldBe(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(input))).ToLowerInvariant());
                    bool e13 = string.Equals(id, "rmt-e3e-13", StringComparison.Ordinal);
                    // This Fourth-applicable original requires an unsupported encoding. Its
                    // policy refusal is an attempted observation, not a syntax rejection/pass.
                    bool encodingExcluded = string.Equals(id, "rmt-014", StringComparison.Ordinal);
                    bool excluded = e13 || encodingExcluded;
                    observed.GetProperty("Status").GetString().ShouldBe(excluded ? "policy-excluded" : "pass");
                    observed.GetProperty("ExecutionStatus").GetString().ShouldBe(excluded ? "policy-excluded" : "pass");
                    var outcome = observed.GetProperty("ProductionEvaluation");
                    if (string.Equals(id, "valid-sa-001", StringComparison.Ordinal))
                    {
                        outcome.GetProperty("Outcome").GetString().ShouldBe("accepted-to-eof");
                        outcome.GetProperty("ExceptionType").ValueKind.ShouldBe(JsonValueKind.Null);
                        outcome.GetProperty("LineNumber").ValueKind.ShouldBe(JsonValueKind.Null);
                        outcome.GetProperty("LinePosition").ValueKind.ShouldBe(JsonValueKind.Null);
                        attributes.GetProperty("TYPE").GetString().ShouldBe("valid");
                    }
                    else
                    {
                        outcome.GetProperty("Outcome").GetString().ShouldBe(excluded ? "policy-excluded" : "rejected");
                        outcome.GetProperty("ExceptionType").GetString().ShouldBe("CoreXml.XmlProcessingException");
                        (outcome.GetProperty("LineNumber").GetInt32() > 0).ShouldBeTrue();
                        (outcome.GetProperty("LinePosition").GetInt32() > 0).ShouldBeTrue();
                        if (e13) observed.GetProperty("Reason").GetString().ShouldStartWith("unresolved-entity-policy:",Shouldly.Case.Sensitive);
                        if (encodingExcluded) observed.GetProperty("Reason").GetString().ShouldStartWith("encoding-profile-policy:",Shouldly.Case.Sensitive);
                        attributes.GetProperty("TYPE").GetString().ShouldBe(e13 ? "invalid" : "not-wf");
                    }
                }
            }
            foreach (string id in new[] { "rmt-014", "rmt-016", "rmt-019" })
            {
                ((string?)originals[id].Attribute("RECOMMENDATION")).ShouldBe("XML1.1");
                ((string?)originals[id].Attribute("VERSION")).ShouldBe("1.0");
                ((string?)originals[id].Attribute("EDITION")).ShouldBe("1 2 3 4");
            }
            ((string?)originals["x-rmt-008b"].Attribute("EDITION")).ShouldBe("5");
            ((string?)originals["x-rmt-008b"].Attribute("VERSION")).ShouldBe("1.0");
            ((string?)originals["x-rmt-008b"].Attribute("TYPE")).ShouldBe("valid");
            ((string?)originals["rmt-ns10-012"].Attribute("RECOMMENDATION")).ShouldBe("NS1.0");
            ((string?)originals["rmt-ns10-012"].Attribute("URI")).ShouldBe("012.xml");
            ((string?)originals["rmt-ns10-012"].Attribute("SECTIONS")).ShouldBe("1");
            foreach (string id in new[] { "rmt-ns10-012", "rmt-e3e-13" })
            {
                originals[id].Attribute("VERSION").ShouldBeNull();
                originals[id].Attribute("EDITION").ShouldBeNull();
            }
            JsonSerializer.Serialize(EditionProfiles.All).ShouldBe(registry);
            JsonSerializer.Serialize(EditionMatrix.CandidateProductionPolicy()).ShouldBe(defaultPolicy);
        }
        finally { File.Delete(report); }
    }

    private static int RunCli(string[] args) => (int)typeof(Catalog).Assembly.EntryPoint!.Invoke(null, [args])!;
}

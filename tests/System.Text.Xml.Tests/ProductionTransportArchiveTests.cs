using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;
using XmlConformance;
using static SystemTextXml.Tests.CorpusEditionAuditTests;
using static SystemTextXml.Tests.ProductionDtdCorpusAudit;
using static SystemTextXml.Tests.ProductionTransportAudit;

namespace SystemTextXml.Tests;

[Collection("Selected diagnostics console")]
public sealed class ProductionTransportArchiveTests(ITestOutputHelper output)
{
    [CorpusFact, Trait("Category", "Corpus")]
    public void Selected_production_reports_keep_strict_unbound_and_structured_contracts_distinct()
    {
        string root = CorpusRepository.CorpusRoot, archivePath = CorpusRepository.ArchivePath;
        string overlayPath = Path.Combine(CorpusRepository.Root, "tools/XmlConformance/overlays/w3c-20130923-paths.json");
        using var archive = new MatrixArchiveVerification(archivePath, CanonicalCorpusAudit.ArchiveHash); var (originals, catalog) = CanonicalCorpusAudit.BindCatalog(Path.Combine(root, "xmlconf.xml"), archive); var overlay = CanonicalCorpusAudit.Overlay(overlayPath);
        string[] selected = ["not-wf-sa-001", "not-wf-sa-081", "rmt-ns-e1.0-13a", "valid-sa-001"];
        foreach (bool structured in new[] { false, true })
        {
            string directory = Path.Combine(CorpusRepository.ReportRoot, $"production-selected-{(structured ? "structured" : "legacy")}-{Guid.NewGuid():N}"); Directory.CreateDirectory(directory);
            string ordinary = Path.Combine(directory, "ordinary.json"), capped = Path.Combine(directory, "capped.json");
            string[] args = ["--edition-matrix", Path.Combine(root, "xmlconf.xml"), ordinary, "--engine", "production", "--archive", archivePath, "--overlay", overlayPath, .. selected.SelectMany(s => new[] { "--case", s })];
            if (structured) args = [.. args, "--production-structured-outcomes"];
            Assert.Equal(0, EditionMatrix.Run(args)); args[2] = capped; Assert.Equal(0, EditionMatrix.Run([.. args, "--production-short-read"]));
            RuleIndexFileContractTests.CheckRefusal(ordinary, archivePath, Path.Combine(directory, "rule-index-refused-ordinary.json"));
            RuleIndexFileContractTests.CheckRefusal(capped, archivePath, Path.Combine(directory, "rule-index-refused-capped.json"));
            using var a = ReadReport(ordinary, CanonicalCorpusAudit.ReportLimit); using var b = ReadReport(capped, CanonicalCorpusAudit.ReportLimit);
            foreach (var report in new[] { a.RootElement, b.RootElement }) { Expect(report, "SelectedCases", selected); Expect(report, "Executions", 3); Expect(report, "BehaviorSelection", "selected-ids"); }
            var results = CheckPair(a.RootElement, b.RootElement, ordinary, capped, originals, catalog, overlay, archive, directory, live: true, structured);
            Assert.All(results, r => Expect(r, "Agreement", true));
            if (structured)
            {
                Expect(results[^1], "OutcomeAgreementCounts", new Dictionary<string, int>(StringComparer.Ordinal) { ["accepted-to-eof"] = 1, ["rejected"] = 2, ["policy-excluded"] = 0 });
                ProductionTransportContractTests.CheckPreflight(a.RootElement, b.RootElement, ordinary, capped, originals, catalog, overlay, archive, directory);
            }
            output.WriteLine($"Selected original transport reports ({(structured ? "structured" : "unstructured")}) and comparisons: {directory}");
        }
    }

    [Fact, Trait("Category", "Corpus")]
    public void Archived_production_transport_metadata_preserves_legacy_routes_and_actual_report_pairs()
    {
        // Mandatory metadata controls, no original reports required. These
        // reconstructed headers never claim an actual historical execution.
        foreach (bool candidate in new[] { false, true })
        foreach (bool shortRead in new[] { false, true })
        foreach (string? generation in new string?[] { null, "historical-native-reader-source-v1", "consolidated-core-reader-source-v2" })
        {
            var header = Header(candidate, shortRead, generation);
            string? expected = candidate ? "System.Text.Xml.XmlProcessingException" : "System.Xml.XmlException";
            Assert.Equal(expected, CheckPolicy(Element(header), shortRead, candidate, live: false));
            if (generation is null)
            {
                var unmarked = header.DeepClone(); unmarked["EngineIdentity"]!.AsObject().Remove("OwnedExceptionType"); Assert.Null(CheckPolicy(Element(unmarked), shortRead, candidate, live: false));
            }
            void Refuse(Action<JsonNode> mutate) { var changed = header.DeepClone(); mutate(changed); Reject(() => CheckPolicy(Element(changed), shortRead, candidate, live: false)); }
            Refuse(r => r["EngineIdentity"]!["OwnedExceptionType"] = "System.Xml.XmlException");
            Refuse(r => r["EngineIdentity"]!["VerifiedSourceBinaryProvenance"] = true);
            Refuse(r => r["EngineIdentity"]!["Engine"] = "native"); Refuse(r => r["EngineIdentity"]!["Tool"]!["Role"] = "other-tool");
            Refuse(r => r["EngineIdentity"]!["Runtime"]!["Framework"] = "different-runtime"); Refuse(r => r["ReaderBackend"] = "owned-core-reader");
            if (generation is not null)
            {
                Refuse(r => r["RoutingContract"] = "unknown"); Refuse(r => r["EngineLabelSemantics"] = "shortened"); Refuse(r => r["EngineIdentity"]!["Components"]![0]!["Name"] = "wrong-assembly");
                Refuse(r => r["EngineIdentity"]!["Unexpected"] = "extra");
                if (!candidate) Refuse(r => r["EngineIdentity"]!["Tool"]!["Sha256"] = new string('c', 64));
            }
            Refuse(r => r["EngineIdentity"]!["Components"]![0]!["Role"] = "production-public-event-reader");
            Refuse(r => r["EngineIdentity"]!["Tool"]!["Sha256"] = new string('A', 64));
            Refuse(r => r["ProductionDecodedPolicy"] = new JsonObject());
            if (candidate)
            {
                Refuse(r => { var policy = r["ProductionPolicy"]!.AsObject(); if (generation is null) policy["ReaderBackend"] = "owned-core-reader"; else policy["UseNativeReader"] = false; });
                if (generation is not null) { Refuse(r => r["ProductionPolicy"]!.AsObject().Remove("ReaderBackend")); Refuse(r => r["ProductionPolicy"]!["ReaderBackend"] = "nonshipping-historical-native-reader"); }
            }
            if (generation is not null) Refuse(r => r.AsObject().Remove("RoutingContract"));
        }
        string? ordinaryPath = Environment.GetEnvironmentVariable("STX_XML_TEST_TRANSPORT_ORDINARY"), cappedPath = Environment.GetEnvironmentVariable("STX_XML_TEST_TRANSPORT_CAPPED");
        if (ordinaryPath is null && cappedPath is null) { output.WriteLine("Archived transport reports not supplied; metadata controls only, no historical execution authentication."); return; }
        Assert.NotNull(ordinaryPath); Assert.NotNull(cappedPath); Assert.True(Path.IsPathFullyQualified(ordinaryPath)); Assert.True(Path.IsPathFullyQualified(cappedPath));
        using var ordinary = ReadReport(ordinaryPath, CanonicalCorpusAudit.ReportLimit); using var capped = ReadReport(cappedPath, CanonicalCorpusAudit.ReportLimit);
        bool structured = ordinary.RootElement.TryGetProperty("ProductionStructuredOutcomes", out var flag) && flag.ValueKind == JsonValueKind.True;
        string root = CorpusRepository.CorpusRoot, repository = CorpusRepository.Root;
        using var archive = new MatrixArchiveVerification(CorpusRepository.ArchivePath, CanonicalCorpusAudit.ArchiveHash);
        var (originals, catalog) = CanonicalCorpusAudit.BindCatalog(Path.Combine(root, "xmlconf.xml"), archive);
        var overlay = CanonicalCorpusAudit.Overlay(Path.Combine(repository, "tools/XmlConformance/overlays/w3c-20130923-paths.json"));
        string directory = Path.Combine(CorpusRepository.ReportRoot, "production-archived-transport-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        _ = CheckPair(ordinary.RootElement, capped.RootElement, ordinaryPath, cappedPath, originals, catalog, overlay, archive, directory, live: false, structured);
        output.WriteLine($"Archived production transport report metadata and comparison outputs verified, no historical execution authentication: {directory}");
    }

    internal static JsonElement[] CheckPair(JsonElement ordinary, JsonElement capped, string ordinaryPath, string cappedPath, CanonicalCorpusAudit.Original[] originals, JsonElement catalog, JsonElement overlay, MatrixArchiveVerification archive, string directory, bool live, bool structured)
    {
        bool candidate = ordinary.TryGetProperty("ProductionPolicy", out _);
        var metadataFirst = ValidateMetadata(ordinary, false, candidate, live); var metadataSecond = ValidateMetadata(capped, true, candidate, live);
        var unbound = Compare(ordinary, capped, metadataFirst, metadataSecond, false); Assert.False(unbound.TryGetProperty("ArchiveBinding", out _));
        Reject(() => Compare(ordinary, capped, metadataFirst, metadataSecond, true));
        var first = Validate(ordinary, false, candidate, originals, catalog, overlay, archive, live, structured);
        var second = Validate(capped, true, candidate, originals, catalog, overlay, archive, live, structured);
        var strict = Compare(ordinary, capped, first, second, false);
        var metadataFields = strict.EnumerateObject().Where(p => !string.Equals(p.Name, "ArchiveBinding", StringComparison.Ordinal)).ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal);
        Equal(unbound, JsonSerializer.SerializeToElement(metadataFields));
        var inputs = new { Ordinary = Hash(ReadBounded(ordinaryPath, CanonicalCorpusAudit.ReportLimit)), ShortRead = Hash(ReadBounded(cappedPath, CanonicalCorpusAudit.ReportLimit)) };
        if (!structured)
        {
            Reject(() => Validate(ordinary, false, candidate, originals, catalog, overlay, archive, live, true)); Reject(() => Compare(ordinary, capped, first, second, true));
            WriteComparison(Path.Combine(directory, "strict-unbound.json"), unbound, inputs); WriteComparison(Path.Combine(directory, "strict.json"), strict, inputs); return [unbound, strict];
        }
        var location = Compare(ordinary, capped, first, second, true);
        WriteComparison(Path.Combine(directory, "strict-unbound.json"), unbound, inputs); WriteComparison(Path.Combine(directory, "strict.json"), strict, inputs); WriteComparison(Path.Combine(directory, "status-location.json"), location, inputs); return [unbound, strict, location];
    }

    internal static void WriteComparison(string path, JsonElement value, object inputs)
    {
        var result = value.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value, StringComparer.Ordinal); result.Add("InputReportSha256", inputs);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(result); Assert.InRange(bytes.Length, 1, 32 * 1024 * 1024); using var file = new FileStream(path, FileMode.CreateNew); file.Write(bytes);
    }

    internal static JsonObject Header(bool candidate, bool shortRead, string? generation)
    {
        object Component(string role, string name) => new { Role = role, Name = name, AssemblyVersion = "1", InformationalVersion = "fixture", FileVersion = "1", SourceRevisionBuildAssertion = "fixture", Sha256 = new string('a', 64), HashStatus = "observed-on-disk-file-not-verified-loaded-image" };
        var components = candidate ? new[] { Component("production-public-candidate-reader", "System.Text.Xml"), Component("System.Xml-support-not-production-parser", "System.Private.Xml") } : generation is null ? new[] { Component("production-secure-wrapper", "XmlConformance"), Component("System.Xml-parser", "System.Private.Xml") } : new[] { Component("nonshipping-historical-native-reader-guard", "XmlConformance"), Component("System.Xml-parser", "System.Private.Xml"), Component("historical-owned-reader-base", "System.Text.Xml") };
        var header = (JsonObject)Node(new { Mode = "edition-matrix", Engine = "production", Runtime = "fixture", ProductionStructuredOutcomes = true,
            EngineIdentity = new { Engine = "production", OwnedExceptionType = "System.Text.Xml.XmlProcessingException", VerifiedSourceBinaryProvenance = false, BuildAssertion = new { SourceRevisionId = "fixture", NETCoreSdkVersion = "fixture", Status = "unverified-build-assertion" }, Runtime = new { Framework = "fixture", Version = "1" }, Tool = Component("XmlConformance", "XmlConformance"), Components = components, Limitations = "metadata only" },
            Transport = candidate ? shortRead ? "Public candidate original-byte nonseekable Stream (maximum 3 bytes/read); strict UTF8/UTF16" : "Public candidate original-byte Stream; strict UTF8/UTF16" : shortRead ? "Original-byte nonseekable Stream (maximum 3 bytes/read)" : "Stream",
            ProcessingAxes = new { Xml = "XML10-ed5", Namespaces = "NS10-ed3", PairingAuthority = "harness-choice-not-w3c-required", NamespaceProcessing = "aware", NamespaceDisabled = "not-implemented", Validation = "nonvalidating", Validating = "not-implemented", Dtd = candidate ? "bounded-internal-public-candidate" : "internal-allowed", ExternalResolution = "denied", Source = "retained-local-snapshot-bytes", Transport = candidate ? shortRead ? "public-candidate-original-byte-nonseekable-stream-max-3-bytes-per-read-strict-utf8-utf16" : "public-candidate-original-byte-stream-strict-utf8-utf16" : shortRead ? "original-byte-nonseekable-stream-max-3-bytes-per-read-bom-and-declaration" : "original-byte-stream-bom-and-declaration",
                SourceByteLimit = 4194304, DocumentCharacterLimit = 16777216, OutputCharacterLimit = (int?)null, ElementDepthLimit = 1024, EntityCharacterLimit = 1048576, EntityDepthLimit = candidate ? 64 : (int?)null, ContentModelDepthLimit = candidate ? 64 : (int?)null, CompleteProfile = false },
            DecodedPolicy = (object?)null, OptionalEncodingProbe = (object?)null, InternalDtdValidityProbe = (object?)null, HistoricalEditionAdjudication = (object?)null,
            CaseCharacters = 16777216, ExecutionLimit = 10000, WorkLimit = 167772160000L, FileLimit = 4194304, TotalLimit = 67108864, AttributeLimit = 1048576, ReportLimit = 67108864 });
        if (candidate)
        {
            var policy = (JsonObject)Node(new { Reader = "XmlSerializerOptions.CreateReader(Stream)", AllowDtd = true, Parser = "Core candidate behind public production facade; not System.Xml byte parser", Encoding = "strict-utf8-utf16-bom-and-declaration", Dtd = "bounded-internal-only", ExternalResolution = "denied", UnresolvedValues = "denied", EntityDepthLimit = 64, ContentModelDepthLimit = 64, BufferSize = 4096, CompleteProfile = false });
            if (generation is null) policy["UseNativeReader"] = false; else policy["ReaderBackend"] = "owned-core-reader"; header["ProductionPolicy"] = policy;
        }
        if (generation is not null)
        {
            header["RoutingContract"] = generation; header["EngineLabelSemantics"] = "Engine is a logical selection key. production with --production-native-reader is the nonshipping historical native control, not the shipping owned factory; EngineIdentity.Components records the actual route. Other engines retain their existing meaning.";
        }
        return header;
    }
    private static void Reject(Action action) { var error = Xunit.Record.Exception(action); Assert.True(error is XunitException or KeyNotFoundException or InvalidOperationException, error?.ToString() ?? "Unexpected acceptance"); }
    private static JsonNode Node<T>(T value) => JsonSerializer.SerializeToNode(value)!;
    private static JsonElement Element(JsonNode value) => JsonSerializer.SerializeToElement(value);
}

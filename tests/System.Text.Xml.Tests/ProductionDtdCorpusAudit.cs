using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using Xunit;
using Xunit.Abstractions;
using XmlConformance;
using static SystemTextXml.Tests.CorpusEditionAuditTests;

namespace SystemTextXml.Tests;

// Independent report assertions for the finite public validator and E13 event route.
// Fingerprints are from the historical independent Python oracle metadata, not a
// newly executed producer report. No corpus inputs are reconstructed or normalized.
internal static class ProductionDtdCorpusAudit
{
    private const string ArchiveHash = "f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb";
    private const string ManifestHash = "a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52";
    private const int Limit = 4194304;
    private static readonly string[] Excluded = ["valid-ext-sa-001", "valid-not-sa-007", "valid-not-sa-005", "ibm-invalid-P32-ibm32i01.xml",
        "ibm-invalid-P32-ibm32i03.xml", "ibm-invalid-P32-ibm32i04.xml", "ibm-invalid-P49-ibm49i01.xml"];

    internal static void Run(ITestOutputHelper output)
    {
        string directory = Path.Combine(CorpusRepository.ReportRoot, $"production-dtd-audit-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        output.WriteLine($"Production DTD and event reports: {directory}");
        string archivePath = CorpusRepository.ArchivePath;
        string manifest = Path.Combine(CorpusRepository.CorpusRoot, "xmlconf.xml");
        string overlay = Path.Combine(CorpusRepository.Root, "tools/XmlConformance/overlays/w3c-20130923-paths.json");
        byte[] archiveBytes = ReadBounded(archivePath, 1574648);
        Assert.Equal(1574648, archiveBytes.Length);
        Assert.Equal(ArchiveHash, Hash(archiveBytes));
        Assert.Equal(ManifestHash, Hash(ReadBounded(manifest, Limit)));
        byte[] overlayBytes = ReadBounded(overlay, Limit);
        Assert.Equal("c541968b9b80dbc2619cfc2daf6bb550b0d0fecfe7e11d9db136fe25f97df53f", Hash(overlayBytes));
        using var zip = new ZipArchive(new MemoryStream(archiveBytes, false), ZipArchiveMode.Read);
        Assert.Equal(3697, zip.Entries.Count);
        var names = zip.Entries.Select(e => e.FullName).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(3697, names.Count);
        Assert.InRange(zip.Entries.Sum(e => e.Length), 1, 268435456);
        foreach (var entry in zip.Entries)
        {
            bool directoryEntry = entry.FullName.EndsWith('/');
            string name = entry.FullName.TrimEnd('/');
            Assert.NotEmpty(name);
            Assert.DoesNotContain('\\', name); Assert.DoesNotContain(':', name);
            var parts = name.Split('/');
            Assert.All(parts, part => { Assert.DoesNotContain(part, new[] { "", ".", ".." }, StringComparer.Ordinal); Assert.All(part, c => Assert.True(c >= 32)); });
            int kind = entry.ExternalAttributes >> 16 & 0xf000;
            Assert.Contains(kind, new[] { 0, directoryEntry ? 0x4000 : 0x8000 });
            if (directoryEntry) { Assert.Equal(0, entry.Length); Assert.DoesNotContain(name, names); }
            for (int i = 1; i < parts.Length; i++) Assert.DoesNotContain(string.Join('/', parts.Take(i)), names);
        }
        var oracle = Oracle();
        var authentication = Authenticate(zip, oracle);
        string validationPath = Path.Combine(directory, "production-validation.json");
        Assert.Equal(0, DtdValidationComparison.Run(["--validate-production-dtd", archivePath, validationPath]));
        using var validation = ReadReport(validationPath, Limit);
        Assert.True(CheckValidation(validation.RootElement, oracle, authentication, live: true));

        JsonElement? previous = null;
        foreach (bool capped in new[] { false, true })
        {
            string path = Path.Combine(directory, capped ? "e13-capped.json" : "e13-ordinary.json");
            string[] args = ["--edition-matrix", manifest, path, "--engine", "production", "--archive", archivePath,
                "--overlay", overlay, "--case", "rmt-e3e-13", "--production-event-reader", "--production-structured-outcomes"];
            if (capped) args = [.. args, "--production-short-read"];
            Assert.Equal(0, EditionMatrix.Run(args));
            using var events = ReadReport(path, 67108864);
            JsonElement observed = CheckEvent(events.RootElement, capped, zip, validation.RootElement, oracle[^1].Input, live: true);
            if (previous is { } earlier) Equal(earlier, observed);
            previous = observed.Clone();

            // Recheck the archived schema branches against metadata copies of these
            // reports, never changing the retained actual artifacts or rerunning XML.
            string? archivedGeneration = capped ? null : "historical-native-reader-source-v1";
            var archivedValidation = ArchivedMetadata(validation.RootElement, archivedGeneration, eventReader: false);
            var archivedEvent = ArchivedMetadata(events.RootElement, archivedGeneration, eventReader: true);
            Assert.True(CheckValidation(archivedValidation, oracle, authentication));
            Equal(observed, CheckEvent(archivedEvent, capped, zip, archivedValidation, oracle[^1].Input));
        }
        output.WriteLine("35 original validity cases / 70 calls and two exact E13 event observations; 28 supported passes, seven policy exclusions with denial agreement.");
    }

    private static JsonElement ArchivedMetadata(JsonElement report, string? generation, bool eventReader)
    {
        var copy = report.EnumerateObject().ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal);
        if (generation is null)
        {
            copy.Remove("RoutingContract");
            if (eventReader) copy.Remove("EngineLabelSemantics");
            else
            {
                var policy = copy["Policy"].EnumerateObject().ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal);
                policy.Remove("ReaderBackend"); policy.Add("UseNativeReader", JsonSerializer.SerializeToElement(false));
                copy["Policy"] = JsonSerializer.SerializeToElement(policy);
            }
        }
        else copy["RoutingContract"] = JsonSerializer.SerializeToElement(generation);
        return JsonSerializer.SerializeToElement(copy);
    }

    internal static DtdCasePin[] Oracle()
    {
        var rows = DtdValidationOracle.Cases.Concat(DtdValidationOracle.RequiredAttributeCases.Select(p => p.Original))
            .Append(DtdValidationOracle.ProductionEntityDeclaredCase).ToArray();
        Assert.Equal(35, rows.Length);
        Assert.Equal(Excluded.Order(StringComparer.Ordinal), rows.Where(p => p.Dependencies.Length != 0).Select(p => p.Id).Order(StringComparer.Ordinal));
        Assert.Equal("8c6b65417b0aa17b15b56536a81036dc1a60fbe6e301380ff94e6de786a0efe9",
            CanonicalHash(JsonSerializer.SerializeToElement(rows.Select(p => new { p.Id, p.Expected, p.Input, p.Dependencies }))));
        return rows;
    }

    private static JsonElement Authenticate(ZipArchive zip, DtdCasePin[] rows)
    {
        var authentication = AuthenticationOracle(rows);
        foreach (var pin in authentication.EnumerateArray()) VerifyMember(zip, Get(pin, "Member"), pin.GetProperty("Bytes").GetInt32(), Get(pin, "Sha256"));
        return authentication;
    }

    internal static JsonElement AuthenticationOracle(DtdCasePin[] rows)
    {
        var pins = rows.SelectMany(row => new[] { row.Input }.Concat(row.Dependencies).Select(pin => new { Case = row.Id, Member = pin.Path, Bytes = pin.Length, pin.Sha256 })).ToArray();
        Assert.Equal(43, pins.Length);
        var authentication = JsonSerializer.SerializeToElement(pins);
        Assert.Equal("b2ab3af6ddcd67c9f536c8b90b410d0886999162e8323fa5d8f0834b2d3bed05", CanonicalHash(authentication));
        return authentication;
    }

    internal static bool CheckValidation(JsonElement report, DtdCasePin[] oracle, JsonElement authentication, bool live = false)
    {
        string? generation = RoutingGeneration(report, eventReader: false);
        if (live) Assert.Equal("consolidated-core-reader-source-v2", generation);
        string[] fields = ["Mode", "Stage", "Failure", "FailureClassification", "Scope", "Runtime", "EngineIdentity", "Route", "Policy", "ArchiveSha256", "Authenticated", "Limits", "Authentication", "Results", "Summary"];
        Fields(report, generation is null ? fields : [.. fields, "RoutingContract"]);
        Expect(report, "Mode", "finite-pinned-production-internal-dtd-validation");
        Expect(report, "Stage", "complete");
        Null(report, "Failure", "FailureClassification");
        Nonempty(report, "Scope", "Runtime");
        Expect(report, "Route", "System.Text.Xml.XmlSerializerOptions.ValidateInternalDtd(Stream)");
        Expect(report, "ArchiveSha256", ArchiveHash);
        Expect(report, "Authenticated", true);
        Equal(authentication, report.GetProperty("Authentication"));
        var identity = report.GetProperty("EngineIdentity");
        CheckProductionIdentity(identity, Get(report, "Runtime"), eventReader: false, generation, live);
        bool owned = identity.TryGetProperty("OwnedExceptionType", out _);
        var policy = new Dictionary<string, object>(StringComparer.Ordinal)
        { ["AllowDtd"] = true, ["ExternalResolution"] = "denied", ["SuppliedDependencies"] = 0,
            ["SuppliedResolver"] = false, ["OrdinaryTransport"] = "original-byte-readonly-MemoryStream", ["CappedTransport"] = "original-byte-nonseekable-ShortReadStream", ["MaximumBytesPerRead"] = 3 };
        if (generation is null) policy["UseNativeReader"] = false;
        else policy["ReaderBackend"] = "owned-core-reader";
        Expect(report, "Policy", policy);
        Expect(report, "Limits", new { FileLimit = Limit, TotalLimit = 33554432, Cases = 35, SupportedCases = 28, PolicyExcludedCases = 7,
            DependencyLimit = 128, DocumentLimit = Limit, EntityLimit = 1048576, DepthLimit = 128, OutputLimit = Limit,
            CandidateEntityDepthLimit = 64, CandidateContentModelDepthLimit = 64,
            DiagnosticScope = "First actual public validity diagnostic; raw exceptions are separate and untruncated",
            ArchiveLimit = 67108864, ArchiveMemberLimit = 100000, ArchiveExpandedLimit = 268435456 });
        var rows = report.GetProperty("Results").EnumerateArray().ToArray();
        Assert.Equal(oracle.Length, rows.Length);
        int passed = 0, failed = 0, excluded = 0, denialAgreed = 0, denialFailed = 0;
        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i]; var pin = oracle[i];
            Fields(row, "Ordinal", "Cohort", "Id", "Expected", "Rule", "Input", "Dependencies", "Classification", "Status", "Ordinary", "Capped", "TransportAgreement", "Qualified", "ExpectedAgreement", "DenialAgreement");
            Expect(row, "Ordinal", i); Expect(row, "Cohort", i < 32 ? "historical32" : i < 34 ? "required2" : "e13");
            Expect(row, "Id", pin.Id); Expect(row, "Expected", pin.Expected); Nonempty(row, "Rule");
            Expect(row, "Input", pin.Input); Expect(row, "Dependencies", pin.Dependencies);
            var ordinary = Observation(row.GetProperty("Ordinary")); var capped = Observation(row.GetProperty("Capped"));
            bool parity = Equivalent(ordinary, capped);
            bool isExcluded = Excluded.Contains(pin.Id, StringComparer.Ordinal);
            bool qualified = !isExcluded && parity && Qualified(ordinary, i == 34) && Qualified(capped, i == 34);
            bool? agreement = isExcluded ? null : qualified && Get(ordinary.GetProperty("Validation"), "Validity").Equals(pin.Expected, StringComparison.OrdinalIgnoreCase);
            bool? denial = isExcluded ? parity && Denial(ordinary, owned) && Denial(capped, owned) : null;
            Expect(row, "TransportAgreement", parity); Expect(row, "Qualified", qualified);
            Expect(row, "ExpectedAgreement", agreement); Expect(row, "DenialAgreement", denial);
            Expect(row, "Classification", isExcluded ? "policy-excluded" : "supported-internal");
            Expect(row, "Status", isExcluded ? "policy-excluded" : agreement == true ? "pass" : "fail");
            if (isExcluded) excluded++;
            if (agreement == true) passed++; else if (agreement == false) failed++;
            if (denial == true) denialAgreed++; else if (denial == false) denialFailed++;
        }
        Assert.Equal(7, excluded);
        Expect(report, "Summary", new { Passed = passed, Failed = failed, Excluded = excluded, DenialAgreed = denialAgreed, DenialFailed = denialFailed });
        return passed == 28 && failed == 0 && denialAgreed == 7 && denialFailed == 0;
    }

    // Compare actual exceptions without stack-trace text, as the previous independent verifier did.
    // Raw text must still be present and nonempty; every structured field is checked.
    internal static JsonElement Observation(JsonElement value)
    {
        Fields(value, "Status", "Validation", "Exception");
        if (string.Equals(Get(value, "Status"), "threw", StringComparison.Ordinal))
        {
            Null(value, "Validation");
            return JsonSerializer.SerializeToElement(new { Status = "threw", Validation = (object?)null, Exception = ExceptionWithoutRaw(value.GetProperty("Exception"), 0) });
        }
        Expect(value, "Status", "returned"); Null(value, "Exception");
        var verdict = value.GetProperty("Validation");
        Fields(verdict, "Validity", "ReachedEndOfFile", "IsComplete", "DocumentTypeName", "Standalone", "Rule", "Message", "BaseUri", "LineNumber", "LinePosition");
        Assert.Contains(Get(verdict, "Validity"), new[] { "Valid", "Invalid", "Incomplete" }, StringComparer.Ordinal);
        _ = verdict.GetProperty("ReachedEndOfFile").GetBoolean(); _ = verdict.GetProperty("IsComplete").GetBoolean();
        Assert.Contains(verdict.GetProperty("Standalone").ValueKind, new[] { JsonValueKind.Null, JsonValueKind.True, JsonValueKind.False });
        NullableStrings(verdict, "DocumentTypeName", "Rule", "Message", "BaseUri"); NullableInts(verdict, "LineNumber", "LinePosition");
        return value;
    }

    private static Dictionary<string, object?> ExceptionWithoutRaw(JsonElement error, int depth)
    {
        Assert.True(depth < 64);
        Fields(error, "Type", "Message", "HResult", "SourceUri", "LineNumber", "LinePosition", "ParserCode", "Raw", "Inner");
        Nonempty(error, "Type", "Raw"); Assert.Equal(JsonValueKind.String, error.GetProperty("Message").ValueKind);
        _ = error.GetProperty("HResult").GetInt32();
        NullableStrings(error, "SourceUri", "ParserCode"); NullableInts(error, "LineNumber", "LinePosition");
        var result = error.EnumerateObject().Where(p => p.Name is not ("Raw" or "Inner")).ToDictionary(p => p.Name, p => (object?)p.Value, StringComparer.Ordinal);
        var inner = error.GetProperty("Inner"); result.Add("Inner", inner.ValueKind == JsonValueKind.Null ? null : ExceptionWithoutRaw(inner, depth + 1));
        return result;
    }

    internal static bool Denial(JsonElement value, bool owned)
    {
        if (!string.Equals(Get(value, "Status"), "threw", StringComparison.Ordinal)) return false;
        var error = value.GetProperty("Exception"); var inner = error.GetProperty("Inner");
        return string.Equals(Get(error, "Type"), owned ? "System.Text.Xml.XmlProcessingException" : "System.Xml.XmlException", StringComparison.Ordinal) && inner.ValueKind != JsonValueKind.Null && string.Equals(Get(inner, "Type"), "System.Text.Xml.Internal.Reader.ParserFailure"
, StringComparison.Ordinal) && string.Equals(Get(inner, "ParserCode"), "ExternalResource"
, StringComparison.Ordinal) && (!owned || (error.GetProperty("ParserCode").ValueKind == JsonValueKind.Null
                && new[] { "LineNumber", "LinePosition" }.All(field => Positive(error, field) && Equivalent(error.GetProperty(field), inner.GetProperty(field)))));
    }

    internal static bool Qualified(JsonElement value, bool e13)
    {
        if (!string.Equals(Get(value, "Status"), "returned", StringComparison.Ordinal)) return false;
        var verdict = value.GetProperty("Validation");
        if (!verdict.GetProperty("ReachedEndOfFile").GetBoolean() || string.IsNullOrWhiteSpace(Get(verdict, "DocumentTypeName"))) return false;
        bool located = Get(verdict, "BaseUri") == "" && Positive(verdict, "LineNumber") && Positive(verdict, "LinePosition")
            && !string.IsNullOrWhiteSpace(Get(verdict, "Rule")) && !string.IsNullOrWhiteSpace(Get(verdict, "Message"));
        string validity = Get(verdict, "Validity");
        bool complete = verdict.GetProperty("IsComplete").GetBoolean();
        if (e13) return string.Equals(validity, "Invalid", StringComparison.Ordinal) && !complete && string.Equals(Get(verdict, "Rule"), "EntityDeclared", StringComparison.Ordinal) && located && verdict.GetProperty("Standalone").ValueKind == JsonValueKind.Null;
        if (!complete) return false;
        return string.Equals(validity, "Valid", StringComparison.Ordinal) ? new[] { "Rule", "Message", "BaseUri", "LineNumber", "LinePosition" }.All(field => verdict.GetProperty(field).ValueKind == JsonValueKind.Null)
            : string.Equals(validity, "Invalid", StringComparison.Ordinal) && located;
    }

    private static bool Positive(JsonElement value, string field) => value.GetProperty(field).ValueKind == JsonValueKind.Number && value.GetProperty(field).TryGetInt32(out int number) && number > 0;

    // Legacy reports are offline metadata only. Never compare their historical hashes
    // against the currently loaded files or claim current producer provenance.
    private static string? RoutingGeneration(JsonElement report, bool eventReader)
    {
        Assert.False(report.TryGetProperty("ReaderBackend", out _)); Assert.False(report.TryGetProperty("HistoricalReaderProvenance", out _));
        if (!report.TryGetProperty("RoutingContract", out var contract))
        {
            Assert.False(report.TryGetProperty("EngineLabelSemantics", out _));
            return null;
        }
        string generation = contract.GetString()!;
        Assert.Contains(generation, new[] { "historical-native-reader-source-v1", "consolidated-core-reader-source-v2" }, StringComparer.Ordinal);
        if (eventReader) Expect(report, "EngineLabelSemantics", "Engine is a logical selection key. production with --production-native-reader is the nonshipping historical native control, not the shipping owned factory; EngineIdentity.Components records the actual route. Other engines retain their existing meaning.");
        else Assert.False(report.TryGetProperty("EngineLabelSemantics", out _));
        return generation;
    }

    private static void CheckProductionIdentity(JsonElement identity, string runtime, bool eventReader, string? generation, bool live)
    {
        string role = eventReader ? "production-public-event-reader" : "production-public-candidate-reader";
        if (generation is not null)
        {
            CheckIdentity(identity, "production", runtime, eventReader ? "event" : "owned", live);
            return;
        }
        Assert.False(live);
        string[] fields = ["Engine", "BuildAssertion", "VerifiedSourceBinaryProvenance", "Runtime", "Tool", "Components", "Limitations"];
        bool owned = identity.TryGetProperty("OwnedExceptionType", out _);
        Fields(identity, owned ? [.. fields, "OwnedExceptionType"] : fields);
        if (owned) Expect(identity, "OwnedExceptionType", "System.Text.Xml.XmlProcessingException");
        Expect(identity, "Engine", "production"); Expect(identity, "VerifiedSourceBinaryProvenance", false);
        Expect(identity.GetProperty("BuildAssertion"), "Status", "unverified-build-assertion");
        var actualRuntime = identity.GetProperty("Runtime"); Expect(actualRuntime, "Framework", runtime); Nonempty(actualRuntime, "Version"); Nonempty(identity, "Limitations");
        var components = new[] { identity.GetProperty("Tool") }.Concat(identity.GetProperty("Components").EnumerateArray()).ToArray();
        Assert.Equal(new[] { "XmlConformance", role, "System.Xml-support-not-production-parser" }, components.Select(c => Get(c, "Role")), StringComparer.Ordinal);
        foreach (var component in components)
        {
            Nonempty(component, "Name", "AssemblyVersion", "InformationalVersion", "FileVersion", "SourceRevisionBuildAssertion");
            Assert.Matches("^[0-9a-f]{64}$", Get(component, "Sha256"));
            Expect(component, "HashStatus", "observed-on-disk-file-not-verified-loaded-image");
        }
    }

    internal static void CheckEventRouting(JsonElement report, JsonElement production, bool live = false)
    {
        string? generation = RoutingGeneration(report, eventReader: true);
        if (live) Assert.Equal("consolidated-core-reader-source-v2", generation);
        Assert.Equal(RoutingGeneration(production, eventReader: false), generation);
        Expect(report, "Mode", "edition-matrix"); Expect(report, "Engine", "production");
        Assert.False(report.TryGetProperty("ProductionPolicy", out _)); Assert.False(report.TryGetProperty("ProductionDecodedPolicy", out _));
        if (live) Null(report, "DecodedPolicy");
        else if (report.TryGetProperty("DecodedPolicy", out var decoded) && decoded.ValueKind == JsonValueKind.Object)
        {
            Assert.False(decoded.TryGetProperty("HistoricalExperimentalSemantics", out _));
            if (decoded.TryGetProperty("Reader", out var reader)) Assert.Equal("System.Text.Xml.Experimental.Reader.CandidateXmlReader", reader.GetString());
        }
        var identity = report.GetProperty("EngineIdentity"); CheckProductionIdentity(identity, Get(report, "Runtime"), eventReader: true, generation, live);
        CheckProductionIdentity(production.GetProperty("EngineIdentity"), Get(production, "Runtime"), eventReader: false, generation, live);
        var normalized = System.Text.Json.Nodes.JsonNode.Parse(identity.GetRawText())!;
        normalized["Components"]![0]!["Role"] = "production-public-candidate-reader";
        Equal(production.GetProperty("EngineIdentity"), JsonSerializer.SerializeToElement(normalized));
    }

    internal static JsonElement CheckEvent(JsonElement report, bool capped, ZipArchive zip, JsonElement production, DtdFilePin input, bool live = false)
    {
        CheckEventRouting(report, production, live);
        Expect(report, "SelectedCases", new[] { "rmt-e3e-13" }); Expect(report, "BehaviorSelection", "selected-ids");
        Expect(report, "ProductionStructuredOutcomes", true); Expect(report, "ManifestSha256", ManifestHash);
        Assert.Equal("0056bf85c9238644f77c04b127cc7a6d99b06701bd11f4f80b3824c9f2bdbefa", CanonicalHash(report.GetProperty("AppliedOverlay")));
        Expect(report, "Transport", "Public event-reader original-byte " + (capped ? "nonseekable Stream (maximum 3 bytes/read); strict UTF8/UTF16" : "Stream; strict UTF8/UTF16"));
        var policy = report.GetProperty("ProductionEventPolicy");
        Expect(policy, "Reader", "XmlSerializerOptions.CreateEventReader(Stream)"); Expect(policy, "ReferenceLimit", 1024);
        Expect(policy, "AttributeSegmentLimit", 1024); Expect(policy, "NameCharacterLimit", 4096);
        Expect(policy, "ReplacementText", "not supplied"); Expect(policy, "Validity", "unverified"); Expect(policy, "EncodingConformance", "unverified");
        var axes = report.GetProperty("ProcessingAxes");
        Expect(axes, "Xml", "XML10-ed5"); Expect(axes, "Namespaces", "NS10-ed3"); Expect(axes, "Validation", "nonvalidating");
        Expect(axes, "ExternalResolution", "denied"); Expect(axes, "Source", "retained-local-snapshot-bytes"); Expect(axes, "Dtd", "bounded-internal-public-candidate");
        Expect(axes, "ElementDepthLimit", 1024); Expect(axes, "Transport", "public-event-reader-original-byte-" + (capped ? "nonseekable-stream-max-3-bytes-per-read-strict-utf8-utf16" : "stream-strict-utf8-utf16"));
        Expect(axes, "SourceByteLimit", Limit); Null(axes, "OutputCharacterLimit"); Expect(axes, "DocumentCharacterLimit", 16777216);
        Expect(axes, "EntityCharacterLimit", 1048576); Expect(axes, "EntityDepthLimit", 64); Expect(axes, "ContentModelDepthLimit", 64); Expect(axes, "CompleteProfile", false);
        CheckSnapshot(report.GetProperty("Provenance"), zip, input);
        var rows = report.GetProperty("Rows").EnumerateArray().ToArray();
        Assert.Equal(Profiles, rows.Select(r => Get(r.GetProperty("Profile"), "Id")), StringComparer.Ordinal);
        var observed = new List<JsonElement>();
        foreach (var row in rows)
        {
            var profile = Get(row.GetProperty("Profile"), "Id");
            var cases = row.GetProperty("Results").EnumerateArray().ToArray();
            Assert.Equal(2585, cases.Length);
            Assert.Equal("453325fe5af7eb5bc53498a75b1c7d77655cf22bccfd2455196f73ecbd7fdf77",
                CanonicalHash(JsonSerializer.SerializeToElement(cases.Select(c => new object[] { Get(c, "Id"), c.GetProperty("Attributes") }))));
            Assert.Equal(Enumerable.Range(1, 2585), cases.Select(c => c.GetProperty("Ordinal").GetInt32()));
            foreach (var test in cases)
            {
                bool e13 = string.Equals(Get(test, "Id"), "rmt-e3e-13", StringComparison.Ordinal);
                if (!e13 || !string.Equals(profile, "XML10-ed5", StringComparison.Ordinal))
                {
                    Expect(test, "ExecutionStatus", "not-run"); Null(test, "InputSha256", "EventEvaluation", "ProductionEvaluation");
                    Assert.DoesNotContain(Get(test, "Status"), new[] { "pass", "fail", "harness-error" }, StringComparer.Ordinal); Assert.NotEqual("harness-error", Get(test, "CoverageStatus"), StringComparer.Ordinal);
                    if (e13) { bool ns = profile.StartsWith("NS", StringComparison.Ordinal); Expect(test, "CoverageStatus", ns ? "not-applicable" : "applicable"); Expect(test, "Status", ns ? "not-applicable" : "not-evaluated"); }
                    continue;
                }
                Expect(test, "InputSha256", input.Sha256); Expect(test.GetProperty("Attributes"), "TYPE", "invalid");
                Expect(test, "Status", "pass"); Expect(test, "ExecutionStatus", "pass"); Expect(test, "CoverageStatus", "applicable"); Null(test, "OriginalCoverageStatus", "OriginalCoverageReason");
                Expect(test, "ProductionEvaluation", new { Outcome = "accepted-to-eof", ExceptionType = (string?)null, LineNumber = (int?)null, LinePosition = (int?)null, SourceUri = (string?)null });
                var e = test.GetProperty("EventEvaluation"); Fields(e, "ReachedEof", "ReadState", "ReferenceCount", "References", "AttributeSegments", "Attribution");
                Expect(e, "ReachedEof", true); Expect(e, "ReadState", "EndOfFile"); Expect(e, "ReferenceCount", 1);
                var reference = Assert.Single(e.GetProperty("References").EnumerateArray());
                Fields(reference, "NodeType", "Name", "Context", "AttributeName", "LineNumber", "LinePosition");
                Expect(reference, "NodeType", "EntityReference"); Expect(reference, "Name", "ent2"); Expect(reference, "Context", "content"); Null(reference, "AttributeName");
                Assert.True(reference.GetProperty("LineNumber").GetInt32() > 0); Assert.True(reference.GetProperty("LinePosition").GetInt32() > 0);
                Assert.Empty(e.GetProperty("AttributeSegments").EnumerateArray()); Nonempty(e, "Attribution"); observed.Add(e);
            }
        }
        Expect(report, "Executions", 1);
        return Assert.Single(observed);
    }

    private static void CheckSnapshot(JsonElement provenance, ZipArchive zip, DtdFilePin input)
    {
        Expect(provenance, "ArchiveSha256", ArchiveHash); Expect(provenance, "MatchesPinnedArchive", true);
        Expect(provenance, "SelectedSnapshotVerified", true); Expect(provenance, "ExtractedCorpusVerified", false);
        var snapshot = provenance.GetProperty("SelectedSnapshot");
        Expect(snapshot, "Verified", true); Expect(snapshot, "ArchiveMemberPrefix", "xmlconf/"); Expect(snapshot, "OverlayControlExcluded", true);
        Expect(snapshot, "ArchiveMembers", 3697); Expect(snapshot, "ArchiveLimit", 67108864); Expect(snapshot, "MemberLimit", 100000); Expect(snapshot, "ExpandedLimit", 268435456);
        var members = snapshot.GetProperty("Members").EnumerateArray().ToArray(); Assert.InRange(members.Length, 1, 10000);
        var names = members.Select(m => Get(m, "Member")).ToArray(); Assert.Equal(names.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal), names, StringComparer.Ordinal);
        Expect(snapshot, "Files", members.Length); Expect(snapshot, "Bytes", members.Sum(m => m.GetProperty("Bytes").GetInt64()));
        foreach (var member in members)
        {
            Fields(member, "Member", "Bytes", "Sha256"); VerifyMember(zip, Get(member, "Member"), member.GetProperty("Bytes").GetInt32(), Get(member, "Sha256"));
        }
        Assert.Contains(members, m => string.Equals(Get(m, "Member"), "xmlconf/xmlconf.xml", StringComparison.Ordinal) && string.Equals(Get(m, "Sha256"), ManifestHash, StringComparison.Ordinal));
        Assert.Contains(members, m => string.Equals(Get(m, "Member"), input.Path, StringComparison.Ordinal) && string.Equals(Get(m, "Sha256"), input.Sha256, StringComparison.Ordinal) && m.GetProperty("Bytes").GetInt32() == input.Length);
    }

    internal static void VerifyMember(ZipArchive zip, string name, int length, string hash)
    {
        Assert.StartsWith("xmlconf/", name); Assert.InRange(length, 0, Limit);
        var entry = zip.GetEntry(name); Assert.NotNull(entry); Assert.Equal(length, entry.Length);
        using var stream = entry.Open(); byte[] bytes = new byte[length]; stream.ReadExactly(bytes); Assert.Equal(-1, stream.ReadByte()); Assert.Equal(hash, Hash(bytes));
    }

    internal static byte[] ReadBounded(string path, int limit)
    {
        using var stream = File.OpenRead(path); Assert.InRange(stream.Length, 0, limit); byte[] bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes); Assert.Equal(-1, stream.ReadByte()); return bytes;
    }

    internal static JsonDocument ReadReport(string path, int limit) => ReadReportBytes(ReadBounded(path, limit));

    internal static JsonDocument ReadReportBytes(byte[] bytes)
    {
        var doc = JsonDocument.Parse(bytes);
        try { Assert.Equal(JsonValueKind.Object, doc.RootElement.ValueKind); UniqueKeys(doc.RootElement); return doc; }
        catch { doc.Dispose(); throw; }
    }

    private static void UniqueKeys(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject()) { Assert.True(keys.Add(property.Name), property.Name); UniqueKeys(property.Value); }
        }
        else if (value.ValueKind == JsonValueKind.Array) foreach (var item in value.EnumerateArray()) UniqueKeys(item);
    }

    internal static string CanonicalHash(JsonElement element)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping })) Write(element, writer);
        return Hash(stream.ToArray());
        static void Write(JsonElement value, Utf8JsonWriter writer)
        {
            switch (value.ValueKind)
            {
                case JsonValueKind.Object:
                    writer.WriteStartObject(); foreach (var property in value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                    { writer.WritePropertyName(property.Name); Write(property.Value, writer); } writer.WriteEndObject(); break;
                case JsonValueKind.Array:
                    writer.WriteStartArray(); foreach (var item in value.EnumerateArray()) Write(item, writer); writer.WriteEndArray(); break;
                default: value.WriteTo(writer); break;
            }
        }
    }

    internal static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    internal static void Equal(JsonElement expected, JsonElement actual)
    {
        if (!Equivalent(expected, actual)) Assert.Fail($"Expected {expected}; observed {actual}.");
    }

    internal static bool Equivalent(JsonElement expected, JsonElement actual)
    {
        return JsonElement.DeepEquals(expected, actual) && ExactNumbers(expected, actual);
        // The former Python audit distinguishes integer and floating JSON values.
        static bool ExactNumbers(JsonElement left, JsonElement right) => left.ValueKind switch
        {
            JsonValueKind.Number => string.Equals(left.GetRawText(), right.GetRawText(), StringComparison.Ordinal),
            JsonValueKind.Object => left.EnumerateObject().All(p => ExactNumbers(p.Value, right.GetProperty(p.Name))),
            JsonValueKind.Array => left.EnumerateArray().Zip(right.EnumerateArray()).All(p => ExactNumbers(p.First, p.Second)),
            _ => true
        };
    }
    internal static void Expect<T>(JsonElement value, string key, T expected) => Equal(JsonSerializer.SerializeToElement(expected), value.GetProperty(key));
    internal static void Null(JsonElement value, params string[] keys) { foreach (string key in keys) Assert.Equal(JsonValueKind.Null, value.GetProperty(key).ValueKind); }
    internal static void Nonempty(JsonElement value, params string[] keys) { foreach (string key in keys) Assert.False(string.IsNullOrWhiteSpace(Get(value, key)), key); }
    private static void NullableStrings(JsonElement value, params string[] keys) { foreach (string key in keys) Assert.Contains(value.GetProperty(key).ValueKind, new[] { JsonValueKind.Null, JsonValueKind.String }); }
    private static void NullableInts(JsonElement value, params string[] keys) { foreach (string key in keys) { var item = value.GetProperty(key); if (item.ValueKind != JsonValueKind.Null) _ = item.GetInt32(); } }
}

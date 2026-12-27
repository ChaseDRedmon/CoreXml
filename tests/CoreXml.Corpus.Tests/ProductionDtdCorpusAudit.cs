using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using XmlConformance;
using static CoreXml.Tests.CorpusEditionAuditTests;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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

    internal static void Run()
    {
        string directory = Path.Combine(CorpusRepository.ReportRoot, $"production-dtd-audit-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        global::NUnit.Framework.TestContext.Out.WriteLine($"Production DTD and event reports: {directory}");
        string archivePath = CorpusRepository.ArchivePath;
        string manifest = Path.Combine(CorpusRepository.CorpusRoot, "xmlconf.xml");
        string overlay = Path.Combine(CorpusRepository.Root, "tools/XmlConformance/overlays/w3c-20130923-paths.json");
        byte[] archiveBytes = ReadBounded(archivePath, 1574648);
        archiveBytes.Length.ShouldBe(1574648);
        Hash(archiveBytes).ShouldBe(ArchiveHash);
        Hash(ReadBounded(manifest, Limit)).ShouldBe(ManifestHash);
        byte[] overlayBytes = ReadBounded(overlay, Limit);
        Hash(overlayBytes).ShouldBe("c541968b9b80dbc2619cfc2daf6bb550b0d0fecfe7e11d9db136fe25f97df53f");
        using var zip = new ZipArchive(new MemoryStream(archiveBytes, false), ZipArchiveMode.Read);
        zip.Entries.Count.ShouldBe(3697);
        var names = zip.Entries.Select(e => e.FullName).ToHashSet(StringComparer.Ordinal);
        names.Count.ShouldBe(3697);
        zip.Entries.Sum(e => e.Length).ShouldBeInRange(1,268435456);
        foreach (var entry in zip.Entries)
        {
            bool directoryEntry = entry.FullName.EndsWith('/');
            string name = entry.FullName.TrimEnd('/');
            name.ShouldNotBeEmpty();
            name.ShouldNotContain('\\'); name.ShouldNotContain(':');
            var parts = name.Split('/');
            parts.ShouldAllMatch(part => { (new[] { "", ".", ".." }).Contains(part, StringComparer.Ordinal).ShouldBeFalse(); part.ShouldAllMatch(c => (c >= 32).ShouldBeTrue()); });
            int kind = entry.ExternalAttributes >> 16 & 0xf000;
            (new[] { 0, directoryEntry ? 0x4000 : 0x8000 }).ShouldContain(kind);
            if (directoryEntry) { entry.Length.ShouldBe(0); names.ShouldNotContain(name, StringComparer.Ordinal); }
            for (int i = 1; i < parts.Length; i++) names.ShouldNotContain(string.Join('/', parts.Take(i)), StringComparer.Ordinal);
        }
        var oracle = Oracle();
        var authentication = Authenticate(zip, oracle);
        string validationPath = Path.Combine(directory, "production-validation.json");
        DtdValidationComparison.Run(["--validate-production-dtd", archivePath, validationPath]).ShouldBe(0);
        using var validation = ReadReport(validationPath, Limit);
        CheckValidation(validation.RootElement, oracle, authentication, live: true).ShouldBeTrue();

        JsonElement? previous = null;
        foreach (bool capped in new[] { false, true })
        {
            string path = Path.Combine(directory, capped ? "e13-capped.json" : "e13-ordinary.json");
            string[] args = ["--edition-matrix", manifest, path, "--engine", "production", "--archive", archivePath,
                "--overlay", overlay, "--case", "rmt-e3e-13", "--production-event-reader", "--production-structured-outcomes"];
            if (capped) args = [.. args, "--production-short-read"];
            EditionMatrix.Run(args).ShouldBe(0);
            using var events = ReadReport(path, 67108864);
            JsonElement observed = CheckEvent(events.RootElement, capped, zip, validation.RootElement, oracle[^1].Input, live: true);
            if (previous is { } earlier) Equal(earlier, observed);
            previous = observed.Clone();

            // Recheck the archived schema branches against metadata copies of these
            // reports, never changing the retained actual artifacts or rerunning XML.
            string? archivedGeneration = capped ? null : "historical-native-reader-source-v1";
            var archivedValidation = ArchivedMetadata(validation.RootElement, archivedGeneration, eventReader: false);
            var archivedEvent = ArchivedMetadata(events.RootElement, archivedGeneration, eventReader: true);
            CheckValidation(archivedValidation, oracle, authentication).ShouldBeTrue();
            Equal(observed, CheckEvent(archivedEvent, capped, zip, archivedValidation, oracle[^1].Input));
        }
        global::NUnit.Framework.TestContext.Out.WriteLine("35 original validity cases / 70 calls and two exact E13 event observations; 28 supported passes, seven policy exclusions with denial agreement.");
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
        rows.Length.ShouldBe(35);
        rows.Where(p => p.Dependencies.Length != 0).Select(p => p.Id).Order(StringComparer.Ordinal).ShouldBe(Excluded.Order(StringComparer.Ordinal));
        CanonicalHash(JsonSerializer.SerializeToElement(rows.Select(p => new { p.Id, p.Expected, p.Input, p.Dependencies }))).ShouldBe("8c6b65417b0aa17b15b56536a81036dc1a60fbe6e301380ff94e6de786a0efe9");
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
        pins.Length.ShouldBe(43);
        var authentication = JsonSerializer.SerializeToElement(pins);
        CanonicalHash(authentication).ShouldBe("b2ab3af6ddcd67c9f536c8b90b410d0886999162e8323fa5d8f0834b2d3bed05");
        return authentication;
    }

    internal static bool CheckValidation(JsonElement report, DtdCasePin[] oracle, JsonElement authentication, bool live = false)
    {
        string? generation = RoutingGeneration(report, eventReader: false);
        if (live) generation.ShouldBe("consolidated-core-reader-source-v2");
        string[] fields = ["Mode", "Stage", "Failure", "FailureClassification", "Scope", "Runtime", "EngineIdentity", "Route", "Policy", "ArchiveSha256", "Authenticated", "Limits", "Authentication", "Results", "Summary"];
        Fields(report, generation is null ? fields : [.. fields, "RoutingContract"]);
        Expect(report, "Mode", "finite-pinned-production-internal-dtd-validation");
        Expect(report, "Stage", "complete");
        Null(report, "Failure", "FailureClassification");
        Nonempty(report, "Scope", "Runtime");
        Expect(report, "Route", "CoreXml.XmlSerializerOptions.ValidateInternalDtd(Stream)");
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
        rows.Length.ShouldBe(oracle.Length);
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
        excluded.ShouldBe(7);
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
        (new[] { "Valid", "Invalid", "Incomplete" }).Contains(Get(verdict, "Validity"), StringComparer.Ordinal).ShouldBeTrue();
        _ = verdict.GetProperty("ReachedEndOfFile").GetBoolean(); _ = verdict.GetProperty("IsComplete").GetBoolean();
        (new[] { JsonValueKind.Null, JsonValueKind.True, JsonValueKind.False }).ShouldContain(verdict.GetProperty("Standalone").ValueKind);
        NullableStrings(verdict, "DocumentTypeName", "Rule", "Message", "BaseUri"); NullableInts(verdict, "LineNumber", "LinePosition");
        return value;
    }

    private static Dictionary<string, object?> ExceptionWithoutRaw(JsonElement error, int depth)
    {
        (depth < 64).ShouldBeTrue();
        Fields(error, "Type", "Message", "HResult", "SourceUri", "LineNumber", "LinePosition", "ParserCode", "Raw", "Inner");
        Nonempty(error, "Type", "Raw"); error.GetProperty("Message").ValueKind.ShouldBe(JsonValueKind.String);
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
        return string.Equals(Get(error, "Type"), owned ? "CoreXml.XmlProcessingException" : "System.Xml.XmlException", StringComparison.Ordinal) && inner.ValueKind != JsonValueKind.Null && string.Equals(Get(inner, "Type"), "CoreXml.Internal.Reader.ParserFailure"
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
        report.TryGetProperty("ReaderBackend", out _).ShouldBeFalse(); report.TryGetProperty("HistoricalReaderProvenance", out _).ShouldBeFalse();
        if (!report.TryGetProperty("RoutingContract", out var contract))
        {
            report.TryGetProperty("EngineLabelSemantics", out _).ShouldBeFalse();
            return null;
        }
        string generation = contract.GetString()!;
        (new[] { "historical-native-reader-source-v1", "consolidated-core-reader-source-v2" }).Contains(generation, StringComparer.Ordinal).ShouldBeTrue();
        if (eventReader) Expect(report, "EngineLabelSemantics", "Engine is a logical selection key. production with --production-native-reader is the nonshipping historical native control, not the shipping owned factory; EngineIdentity.Components records the actual route. Other engines retain their existing meaning.");
        else report.TryGetProperty("EngineLabelSemantics", out _).ShouldBeFalse();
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
        live.ShouldBeFalse();
        string[] fields = ["Engine", "BuildAssertion", "VerifiedSourceBinaryProvenance", "Runtime", "Tool", "Components", "Limitations"];
        bool owned = identity.TryGetProperty("OwnedExceptionType", out _);
        Fields(identity, owned ? [.. fields, "OwnedExceptionType"] : fields);
        if (owned) Expect(identity, "OwnedExceptionType", "CoreXml.XmlProcessingException");
        Expect(identity, "Engine", "production"); Expect(identity, "VerifiedSourceBinaryProvenance", false);
        Expect(identity.GetProperty("BuildAssertion"), "Status", "unverified-build-assertion");
        var actualRuntime = identity.GetProperty("Runtime"); Expect(actualRuntime, "Framework", runtime); Nonempty(actualRuntime, "Version"); Nonempty(identity, "Limitations");
        var components = new[] { identity.GetProperty("Tool") }.Concat(identity.GetProperty("Components").EnumerateArray()).ToArray();
        (components.Select(c => Get(c, "Role"))).ToArray().ShouldBe((new[] { "XmlConformance", role, "System.Xml-support-not-production-parser" }).ToArray());
        foreach (var component in components)
        {
            Nonempty(component, "Name", "AssemblyVersion", "InformationalVersion", "FileVersion", "SourceRevisionBuildAssertion");
            Get(component, "Sha256").ShouldMatch("^[0-9a-f]{64}$");
            Expect(component, "HashStatus", "observed-on-disk-file-not-verified-loaded-image");
        }
    }

    internal static void CheckEventRouting(JsonElement report, JsonElement production, bool live = false)
    {
        string? generation = RoutingGeneration(report, eventReader: true);
        if (live) generation.ShouldBe("consolidated-core-reader-source-v2");
        generation.ShouldBe(RoutingGeneration(production, eventReader: false));
        Expect(report, "Mode", "edition-matrix"); Expect(report, "Engine", "production");
        report.TryGetProperty("ProductionPolicy", out _).ShouldBeFalse(); report.TryGetProperty("ProductionDecodedPolicy", out _).ShouldBeFalse();
        if (live) Null(report, "DecodedPolicy");
        else if (report.TryGetProperty("DecodedPolicy", out var decoded) && decoded.ValueKind == JsonValueKind.Object)
        {
            decoded.TryGetProperty("HistoricalExperimentalSemantics", out _).ShouldBeFalse();
            if (decoded.TryGetProperty("Reader", out var reader)) reader.GetString().ShouldBe("CoreXml.Experimental.Reader.CandidateXmlReader");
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
        CanonicalHash(report.GetProperty("AppliedOverlay")).ShouldBe("0056bf85c9238644f77c04b127cc7a6d99b06701bd11f4f80b3824c9f2bdbefa");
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
        (rows.Select(r => Get(r.GetProperty("Profile"), "Id"))).ToArray().ShouldBe((Profiles).ToArray());
        var observed = new List<JsonElement>();
        foreach (var row in rows)
        {
            var profile = Get(row.GetProperty("Profile"), "Id");
            var cases = row.GetProperty("Results").EnumerateArray().ToArray();
            cases.Length.ShouldBe(2585);
            CanonicalHash(JsonSerializer.SerializeToElement(cases.Select(c => new object[] { Get(c, "Id"), c.GetProperty("Attributes") }))).ShouldBe("453325fe5af7eb5bc53498a75b1c7d77655cf22bccfd2455196f73ecbd7fdf77");
            cases.Select(c => c.GetProperty("Ordinal").GetInt32()).ShouldBe(Enumerable.Range(1, 2585));
            foreach (var test in cases)
            {
                bool e13 = string.Equals(Get(test, "Id"), "rmt-e3e-13", StringComparison.Ordinal);
                if (!e13 || !string.Equals(profile, "XML10-ed5", StringComparison.Ordinal))
                {
                    Expect(test, "ExecutionStatus", "not-run"); Null(test, "InputSha256", "EventEvaluation", "ProductionEvaluation");
                    (new[] { "pass", "fail", "harness-error" }).Contains(Get(test, "Status"), StringComparer.Ordinal).ShouldBeFalse(); string.Equals("harness-error", Get(test, "CoverageStatus"), StringComparison.Ordinal).ShouldBeFalse();
                    if (e13) { bool ns = profile.StartsWith("NS", StringComparison.Ordinal); Expect(test, "CoverageStatus", ns ? "not-applicable" : "applicable"); Expect(test, "Status", ns ? "not-applicable" : "not-evaluated"); }
                    continue;
                }
                Expect(test, "InputSha256", input.Sha256); Expect(test.GetProperty("Attributes"), "TYPE", "invalid");
                Expect(test, "Status", "pass"); Expect(test, "ExecutionStatus", "pass"); Expect(test, "CoverageStatus", "applicable"); Null(test, "OriginalCoverageStatus", "OriginalCoverageReason");
                Expect(test, "ProductionEvaluation", new { Outcome = "accepted-to-eof", ExceptionType = (string?)null, LineNumber = (int?)null, LinePosition = (int?)null, SourceUri = (string?)null });
                var e = test.GetProperty("EventEvaluation"); Fields(e, "ReachedEof", "ReadState", "ReferenceCount", "References", "AttributeSegments", "Attribution");
                Expect(e, "ReachedEof", true); Expect(e, "ReadState", "EndOfFile"); Expect(e, "ReferenceCount", 1);
                var reference = e.GetProperty("References").EnumerateArray().ShouldHaveSingleItem();
                Fields(reference, "NodeType", "Name", "Context", "AttributeName", "LineNumber", "LinePosition");
                Expect(reference, "NodeType", "EntityReference"); Expect(reference, "Name", "ent2"); Expect(reference, "Context", "content"); Null(reference, "AttributeName");
                (reference.GetProperty("LineNumber").GetInt32() > 0).ShouldBeTrue(); (reference.GetProperty("LinePosition").GetInt32() > 0).ShouldBeTrue();
                e.GetProperty("AttributeSegments").EnumerateArray().ShouldBeEmpty(); Nonempty(e, "Attribution"); observed.Add(e);
            }
        }
        Expect(report, "Executions", 1);
        return observed.ShouldHaveSingleItem();
    }

    private static void CheckSnapshot(JsonElement provenance, ZipArchive zip, DtdFilePin input)
    {
        Expect(provenance, "ArchiveSha256", ArchiveHash); Expect(provenance, "MatchesPinnedArchive", true);
        Expect(provenance, "SelectedSnapshotVerified", true); Expect(provenance, "ExtractedCorpusVerified", false);
        var snapshot = provenance.GetProperty("SelectedSnapshot");
        Expect(snapshot, "Verified", true); Expect(snapshot, "ArchiveMemberPrefix", "xmlconf/"); Expect(snapshot, "OverlayControlExcluded", true);
        Expect(snapshot, "ArchiveMembers", 3697); Expect(snapshot, "ArchiveLimit", 67108864); Expect(snapshot, "MemberLimit", 100000); Expect(snapshot, "ExpandedLimit", 268435456);
        var members = snapshot.GetProperty("Members").EnumerateArray().ToArray(); members.Length.ShouldBeInRange(1,10000);
        var names = members.Select(m => Get(m, "Member")).ToArray(); (names).ToArray().ShouldBe((names.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)).ToArray());
        Expect(snapshot, "Files", members.Length); Expect(snapshot, "Bytes", members.Sum(m => m.GetProperty("Bytes").GetInt64()));
        foreach (var member in members)
        {
            Fields(member, "Member", "Bytes", "Sha256"); VerifyMember(zip, Get(member, "Member"), member.GetProperty("Bytes").GetInt32(), Get(member, "Sha256"));
        }
        members.Any(m => string.Equals(Get(m, "Member"), "xmlconf/xmlconf.xml", StringComparison.Ordinal) && string.Equals(Get(m, "Sha256"), ManifestHash, StringComparison.Ordinal)).ShouldBeTrue();
        members.Any(m => string.Equals(Get(m, "Member"), input.Path, StringComparison.Ordinal) && string.Equals(Get(m, "Sha256"), input.Sha256, StringComparison.Ordinal) && m.GetProperty("Bytes").GetInt32() == input.Length).ShouldBeTrue();
    }

    internal static void VerifyMember(ZipArchive zip, string name, int length, string hash)
    {
        name.ShouldStartWith("xmlconf/",Shouldly.Case.Sensitive); length.ShouldBeInRange(0,Limit);
        var entry = zip.GetEntry(name); entry.ShouldNotBeNull(); entry.Length.ShouldBe(length);
        using var stream = entry.Open(); byte[] bytes = new byte[length]; stream.ReadExactly(bytes); stream.ReadByte().ShouldBe(-1); Hash(bytes).ShouldBe(hash);
    }

    internal static byte[] ReadBounded(string path, int limit)
    {
        using var stream = File.OpenRead(path); stream.Length.ShouldBeInRange(0,limit); byte[] bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes); stream.ReadByte().ShouldBe(-1); return bytes;
    }

    internal static JsonDocument ReadReport(string path, int limit) => ReadReportBytes(ReadBounded(path, limit));

    internal static JsonDocument ReadReportBytes(byte[] bytes)
    {
        var doc = JsonDocument.Parse(bytes);
        try { doc.RootElement.ValueKind.ShouldBe(JsonValueKind.Object); UniqueKeys(doc.RootElement); return doc; }
        catch { doc.Dispose(); throw; }
    }

    private static void UniqueKeys(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject()) { keys.Add(property.Name).ShouldBeTrue(property.Name); UniqueKeys(property.Value); }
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
        if (!Equivalent(expected, actual)) throw new ShouldAssertException($"Expected {expected}; observed {actual}.");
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
    internal static void Null(JsonElement value, params string[] keys) { foreach (string key in keys) value.GetProperty(key).ValueKind.ShouldBe(JsonValueKind.Null); }
    internal static void Nonempty(JsonElement value, params string[] keys) { foreach (string key in keys) string.IsNullOrWhiteSpace(Get(value, key)).ShouldBeFalse(key); }
    private static void NullableStrings(JsonElement value, params string[] keys) { foreach (string key in keys) (new[] { JsonValueKind.Null, JsonValueKind.String }).ShouldContain(value.GetProperty(key).ValueKind); }
    private static void NullableInts(JsonElement value, params string[] keys) { foreach (string key in keys) { var item = value.GetProperty(key); if (item.ValueKind != JsonValueKind.Null) _ = item.GetInt32(); } }
}

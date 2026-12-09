using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Xunit.Sdk;
using static SystemTextXml.Tests.ProductionDtdCorpusAudit;

namespace SystemTextXml.Tests;

// Synthetic report metadata only. No XML input or producer execution in these facts.
public sealed class ProductionDtdAuditContractTests
{
    [Fact, Trait("Category", "Corpus")]
    public void Owned_and_archived_denial_require_exact_type_cause_and_coordinates()
    {
        var owned = Denied(true);
        Assert.True(Denial(Observation(Element(owned)), true));
        Assert.False(Denial(Observation(Element(owned)), false));
        Assert.True(Denial(Observation(Element(Denied(false))), false));
        Assert.False(Denial(Observation(Element(Denied(false))), true));
        foreach (Action<JsonNode> change in new Action<JsonNode>[]
        {
            e => e["Type"] = "System.Xml.XmlException", e => e["ParserCode"] = "ExternalResource",
            e => e["LineNumber"] = 0, e => e["LinePosition"] = 4,
            e => e["Inner"]!["Type"] = "OtherException", e => e["Inner"]!["ParserCode"] = "OtherCode"
        })
        {
            var changed = owned.DeepClone(); change(changed["Exception"]!);
            Assert.False(Denial(Observation(Element(changed)), true));
        }
        Assert.False(Denial(Observation(Element(Returned())), false));
    }

    [Fact, Trait("Category", "Corpus")]
    public void Validity_qualification_and_expected_verdict_are_distinct()
    {
        Assert.True(Qualified(Observation(Element(Returned())), false));
        var invalid = Observation(Element(Returned("Invalid", rule: "ID")));
        Assert.True(Qualified(invalid, false));
        Assert.NotEqual("valid", invalid.GetProperty("Validation").GetProperty("Validity").GetString()!.ToLowerInvariant(), StringComparer.Ordinal);
        Assert.False(Qualified(Observation(Element(Returned("Incomplete", complete: false))), false));
        Assert.False(Qualified(Observation(Element(Returned(eof: false))), false));
        var e13 = Returned("Invalid", complete: false, rule: "EntityDeclared");
        Assert.True(Qualified(Observation(Element(e13)), true));
        foreach (Action<JsonNode> change in new Action<JsonNode>[]
        {
            v => v["Validity"] = "Valid", v => v["IsComplete"] = true,
            v => v["ReachedEndOfFile"] = false, v => v["Rule"] = "Other",
            v => v["Standalone"] = false
        })
        {
            var altered = e13.DeepClone(); change(altered["Validation"]!);
            Assert.False(Qualified(Observation(Element(altered)), true));
        }
        var ordinary = Observation(Element(Returned("Invalid", rule: "ID")));
        var capped = Returned("Invalid", rule: "ID");
        Assert.True(Equivalent(ordinary, Observation(Element(capped))));
        capped["Validation"]!["Validity"] = "Valid";
        Assert.False(Equivalent(ordinary, Observation(Element(capped))));
    }

    [Fact, Trait("Category", "Corpus")]
    public void Full_current_and_archived_report_metadata_preserves_independent_scoring()
    {
        var oracle = Oracle(); var authentication = AuthenticationOracle(oracle);
        foreach ((string? generation, bool owned) in new (string?, bool)[]
        {
            (null, false), (null, true), ("historical-native-reader-source-v1", true), ("consolidated-core-reader-source-v2", true)
        })
        {
            var report = Fixture(generation, owned, oracle, authentication);
            string original = report.ToJsonString();
            Assert.True(CheckValidation(Element(report), oracle, authentication));
            Assert.Equal(original, report.ToJsonString());
            foreach (Action<JsonNode> change in new Action<JsonNode>[]
            {
                r => r["EngineIdentity"]!["Engine"] = "native",
                r => r["EngineIdentity"]!["Components"]![0]!["Role"] = "production-public-event-reader",
                r => r["Results"]![0]!["ExpectedAgreement"] = false,
                r => r["Results"]![0]!["TransportAgreement"] = false,
                r => r["Results"]![0]!["Status"] = "fail",
                r => r["Results"]!.AsArray().First(row => row!["Dependencies"]!.AsArray().Count != 0)!["DenialAgreement"] = false
            }) Reject(report, change, oracle, authentication);
            if (owned) Reject(report, r => r["EngineIdentity"]!["OwnedExceptionType"] = "System.Xml.XmlException", oracle, authentication);
            if (generation is not null)
            {
                foreach (Action<JsonNode> change in new Action<JsonNode>[]
                {
                    r => r["Policy"]!["UseNativeReader"] = false,
                    r => r["Policy"]!["ReaderBackend"] = "nonshipping-historical-native-reader",
                    r => r["EngineIdentity"]!["Components"]![0]!["Name"] = "production-public-candidate-reader",
                    r => { r["Policy"]!.AsObject().Remove("ReaderBackend"); r["Policy"]!["UseNativeReader"] = false; },
                    r => r.AsObject().Remove("RoutingContract")
                }) Reject(report, change, oracle, authentication);
                var archived = report.DeepClone(); archived.AsObject().Remove("RoutingContract");
                archived["Policy"]!.AsObject().Remove("ReaderBackend"); archived["Policy"]!["UseNativeReader"] = false;
                Assert.True(CheckValidation(Element(archived), oracle, authentication));
            }
            // A genuinely unfavorable observation with honestly recomputed flags is a
            // negative comparison, not an invalid report or a falsely accepted pass.
            var failed = report.DeepClone(); var row = failed["Results"]![0]!;
            row["Ordinary"] = Returned("Incomplete", complete: false); row["Capped"] = Returned("Incomplete", complete: false);
            row["Qualified"] = false; row["ExpectedAgreement"] = false; row["Status"] = "fail";
            failed["Summary"]!["Passed"] = 27; failed["Summary"]!["Failed"] = 1;
            Assert.False(CheckValidation(Element(failed), oracle, authentication));
        }
    }

    [Fact, Trait("Category", "Corpus")]
    public void Event_and_validator_require_the_same_generation_and_exact_identity()
    {
        var oracle = Oracle(); var authentication = AuthenticationOracle(oracle);
        foreach (string generation in new[] { "historical-native-reader-source-v1", "consolidated-core-reader-source-v2" })
        {
            var validator = Fixture(generation, true, oracle, authentication);
            var eventReport = EventMetadata(validator, generation);
            string original = eventReport.ToJsonString();
            CheckEventRouting(Element(eventReport), Element(validator));
            Assert.Equal(original, eventReport.ToJsonString());
            var archived = validator.DeepClone(); archived.AsObject().Remove("RoutingContract");
            archived["Policy"]!.AsObject().Remove("ReaderBackend"); archived["Policy"]!["UseNativeReader"] = false;
            var archivedEvent = EventMetadata(archived, null);
            Assert.True(CheckValidation(Element(archived), oracle, authentication));
            CheckEventRouting(Element(archivedEvent), Element(archived));
            Assert.ThrowsAny<XunitException>(() => CheckEventRouting(Element(eventReport), Element(archived)));
            Assert.ThrowsAny<XunitException>(() => CheckEventRouting(Element(archivedEvent), Element(validator)));
            foreach (Action<JsonNode> change in new Action<JsonNode>[]
            {
                e => e["Components"]![0]!["Role"] = "production-public-candidate-reader",
                e => e["Components"]![0]!["Name"] = "production-public-event-reader",
                e => e["Engine"] = "native", e => e["Runtime"]!["Version"] = "other-version",
                e => e["Tool"]!["Sha256"] = new string('a', 64)
            })
            {
                var altered = eventReport.DeepClone(); change(altered["EngineIdentity"]!);
                Assert.ThrowsAny<XunitException>(() => CheckEventRouting(Element(altered), Element(validator)));
            }
            var wrongValidator = validator.DeepClone(); wrongValidator["EngineIdentity"]!["Components"]![0]!["Role"] = "production-public-event-reader";
            Assert.ThrowsAny<XunitException>(() => CheckEventRouting(Element(eventReport), Element(wrongValidator)));
        }
    }

    [Fact, Trait("Category", "Corpus")]
    public void Canonical_overlay_matches_the_tracked_control()
    {
        string path = Path.Combine(CorpusRepository.Root, "tools/XmlConformance/overlays/w3c-20130923-paths.json");
        byte[] bytes = File.ReadAllBytes(path);
        Assert.Equal("c541968b9b80dbc2619cfc2daf6bb550b0d0fecfe7e11d9db136fe25f97df53f", Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)));
        using var document = JsonDocument.Parse(bytes);
        Assert.True(Equivalent(document.RootElement, JsonSerializer.SerializeToElement(new
        {
            ManifestSha256 = "a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52",
            FromBaseUri = "eduni/namespaces/misc/", ToBaseUri = "eduni/misc/",
            Reason = "The 20130923 root catalog points its misc TESTCASES at eduni/namespaces/misc/, but the eduni-misc entity and all nine inputs reside in eduni/misc/. Change only xml:base in memory."
        })));
    }

    private static JsonNode EventMetadata(JsonNode validator, string? generation)
    {
        var identity = validator["EngineIdentity"]!.DeepClone(); identity["Components"]![0]!["Role"] = "production-public-event-reader";
        var report = new JsonObject { ["Mode"] = "edition-matrix", ["Engine"] = "production", ["Runtime"] = validator["Runtime"]!.DeepClone(), ["EngineIdentity"] = identity };
        if (generation is not null)
        {
            report["RoutingContract"] = generation;
            report["EngineLabelSemantics"] = "Engine is a logical selection key. production with --production-native-reader is the nonshipping historical native control, not the shipping owned factory; EngineIdentity.Components records the actual route. Other engines retain their existing meaning.";
        }
        return report;
    }

    private static void Reject(JsonNode original, Action<JsonNode> change, XmlConformance.DtdCasePin[] oracle, JsonElement authentication)
    {
        var altered = original.DeepClone(); change(altered);
        Assert.ThrowsAny<XunitException>(() => CheckValidation(Element(altered), oracle, authentication));
    }

    private static JsonNode Returned(string validity = "Valid", bool complete = true, bool eof = true, string? rule = null) =>
        JsonSerializer.SerializeToNode(new { Status = "returned", Exception = (object?)null,
            Validation = new { Validity = validity, ReachedEndOfFile = eof, IsComplete = complete, DocumentTypeName = "doc", Standalone = (bool?)null, Rule = rule,
                Message = rule is null ? null : "actual diagnostic", BaseUri = rule is null ? null : "", LineNumber = rule is null ? (int?)null : 1, LinePosition = rule is null ? (int?)null : 1 } })!;

    private static JsonNode Denied(bool owned)
    {
        object Inner(string type, string? code, object? inner) => new { Type = type, Message = "fixture diagnostic", HResult = -2146232000, SourceUri = (string?)null,
            LineNumber = owned ? (int?)2 : null, LinePosition = owned ? (int?)3 : null, ParserCode = code, Raw = "fixture exception", Inner = inner };
        return JsonSerializer.SerializeToNode(new { Status = "threw", Validation = (object?)null,
            Exception = Inner(owned ? "System.Text.Xml.XmlProcessingException" : "System.Xml.XmlException", null, Inner("System.Text.Xml.Internal.Reader.ParserFailure", "ExternalResource", null)) })!;
    }

    private static JsonNode Fixture(string? generation, bool owned, XmlConformance.DtdCasePin[] oracle, JsonElement authentication)
    {
        object Component(string role, string name) => new { Role = role, Name = name, AssemblyVersion = "1", InformationalVersion = "fixture",
            FileVersion = "1", SourceRevisionBuildAssertion = "fixture", Sha256 = new string('0', 64), HashStatus = "observed-on-disk-file-not-verified-loaded-image" };
        var identity = JsonSerializer.SerializeToNode(new { Engine = "production", BuildAssertion = new { SourceRevisionId = "fixture", NETCoreSdkVersion = "fixture", Status = "unverified-build-assertion" },
            VerifiedSourceBinaryProvenance = false, Runtime = new { Framework = "fixture", Version = "1" }, Tool = Component("XmlConformance", "XmlConformance"),
            Components = new[] { Component("production-public-candidate-reader", "System.Text.Xml"), Component("System.Xml-support-not-production-parser", "System.Private.Xml") }, Limitations = "fixture" })!;
        if (owned) identity["OwnedExceptionType"] = "System.Text.Xml.XmlProcessingException";
        if (generation is null)
            foreach (var component in identity["Components"]!.AsArray()) component!["Name"] = component["Role"]!.DeepClone();
        var policy = JsonSerializer.SerializeToNode(new { AllowDtd = true, ExternalResolution = "denied", SuppliedDependencies = 0, SuppliedResolver = false,
            OrdinaryTransport = "original-byte-readonly-MemoryStream", CappedTransport = "original-byte-nonseekable-ShortReadStream", MaximumBytesPerRead = 3 })!;
        if (generation is null) policy["UseNativeReader"] = false; else policy["ReaderBackend"] = "owned-core-reader";
        var rows = oracle.Select((pin, ordinal) =>
        {
            bool excluded = pin.Dependencies.Length != 0;
            var observation = excluded ? Denied(owned) : ordinal == 34 ? Returned("Invalid", complete: false, rule: "EntityDeclared") : string.Equals(pin.Expected, "invalid", StringComparison.Ordinal) ? Returned("Invalid", rule: "ID") : Returned();
            return new { Ordinal = ordinal, Cohort = ordinal < 32 ? "historical32" : ordinal < 34 ? "required2" : "e13", pin.Id, pin.Expected, Rule = "fixture rule", pin.Input, pin.Dependencies,
                Classification = excluded ? "policy-excluded" : "supported-internal", Status = excluded ? "policy-excluded" : "pass", Ordinary = observation, Capped = observation.DeepClone(),
                TransportAgreement = true, Qualified = !excluded, ExpectedAgreement = excluded ? (bool?)null : true, DenialAgreement = excluded ? (bool?)true : null };
        });
        var report = JsonSerializer.SerializeToNode(new { Mode = "finite-pinned-production-internal-dtd-validation", Stage = "complete", Failure = (string?)null, FailureClassification = (string?)null,
            Scope = "finite fixture", Runtime = "fixture", EngineIdentity = identity, Route = "System.Text.Xml.XmlSerializerOptions.ValidateInternalDtd(Stream)", Policy = policy,
            ArchiveSha256 = "f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb", Authenticated = true,
            Limits = new { FileLimit = 4194304, TotalLimit = 33554432, Cases = 35, SupportedCases = 28, PolicyExcludedCases = 7, DependencyLimit = 128, DocumentLimit = 4194304, EntityLimit = 1048576,
                DepthLimit = 128, OutputLimit = 4194304, CandidateEntityDepthLimit = 64, CandidateContentModelDepthLimit = 64,
                DiagnosticScope = "First actual public validity diagnostic; raw exceptions are separate and untruncated", ArchiveLimit = 67108864, ArchiveMemberLimit = 100000, ArchiveExpandedLimit = 268435456 },
            Authentication = authentication, Results = rows, Summary = new { Passed = 28, Failed = 0, Excluded = 7, DenialAgreed = 7, DenialFailed = 0 } })!;
        if (generation is not null) report["RoutingContract"] = generation;
        return report;
    }

    internal static JsonElement Element(JsonNode node) => JsonSerializer.SerializeToElement(node);
}

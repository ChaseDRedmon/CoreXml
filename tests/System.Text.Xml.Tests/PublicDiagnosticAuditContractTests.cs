using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Xunit;
using Xunit.Sdk;
using XmlConformance;
using static SystemTextXml.Tests.PublicDiagnosticCorpusAudit;
using static SystemTextXml.Tests.ProductionDtdCorpusAudit;

namespace SystemTextXml.Tests;

// Synthetic report metadata and inert archive markers only. No XML processing.
public sealed class PublicDiagnosticAuditContractTests
{
    private const string MissingRule = "No accessible exact rule diagnostic evidence; expected category is not observation evidence.";
    private const string MissingPolicy = "Policy exclusion, including unresolved DTD policy or unsupported encoding families (#249/#250), is not syntax credit.";
    private static readonly byte[] MemberBytes = "ordinary member identity marker"u8.ToArray();
    private static readonly byte[] ManifestBytes = "ordinary manifest identity marker"u8.ToArray();
    private static readonly DiagnosticCase Pin = new("ordinary-control", "ordinary-control", Hash(MemberBytes), MemberBytes.Length,
        Hash("ID=ordinary-control\nTYPE=not-wf\n"u8.ToArray()), "ordinary-rule", "invalid-version-number", 0, 0, "Synthetic report binding, not execution.");
    private static readonly DiagnosticCase ErrorPin = Pin with { Length = 38 };

    [Fact, Trait("Category", "Corpus")]
    public void Exact_public_policy_and_owned_error_schema_distinguish_generations()
    {
        foreach (string raw in new[] { "Standalone entity reference origin is outside the supported profile.", "Undeclared raw entity references within parameter entities are outside the supported standalone profile." })
        {
            Assert.Equal("unsupported-dtd-profile-policy", PublicPolicy(Element(Node(new { Message = raw + " Line 2, position 3.", Line = 2, Column = 3 }))));
            Assert.Null(PublicPolicy(Element(Node(new { Message = raw + " Line 2, position 4.", Line = 2, Column = 3 }))));
            Assert.Null(PublicPolicy(Element(Node(new { Message = raw + " extra", Line = 2, Column = 3 }))));
        }
        Assert.Null(PublicPolicy(Element(Node(new { Message = "Standalone entity reference 'word' requires a declaration outside a parameter entity.", Line = 1, Column = 2 }))));
        Assert.False(DiagnosticCorpusAuditTests.OwnedContract(Element(new JsonObject())));
        Assert.True(DiagnosticCorpusAuditTests.OwnedContract(Element(new JsonObject { ["OwnedExceptionType"] = "System.Text.Xml.XmlProcessingException" })));
        foreach (JsonNode? marker in new JsonNode?[] { null, "System.Xml.XmlException", "OtherException" })
            Reject(() => DiagnosticCorpusAuditTests.OwnedContract(Element(new JsonObject { ["OwnedExceptionType"] = marker?.DeepClone() })));
        foreach (bool owned in new[] { false, true })
        {
            var value = PublicObservation(owned, includeCause: false);
            Observation(Element(value), owned);
            var wrong = value.DeepClone(); wrong["Error"]!["ExceptionType"] = owned ? "System.Xml.XmlException" : "System.Text.Xml.XmlProcessingException";
            Reject(() => Observation(Element(wrong), owned));
            var caller = value.DeepClone(); caller["Outcome"] = "harness-error"; var rawError = caller["Error"]!;
            rawError["ExceptionType"] = "System.IO.IOException"; rawError["Line"] = null; rawError["Column"] = null; rawError["SourceUri"] = null;
            Observation(Element(caller), owned);
            rawError["ExceptionType"] = "OtherDerivedIOException"; Reject(() => Observation(Element(caller), owned));
            if (!owned) continue;
            value = PublicObservation(true, includeCause: true); Observation(Element(value), true);
            foreach (Action<JsonNode> change in new Action<JsonNode>[]
            {
                e => e["Cause"]!["Line"] = 4, e => e["Cause"]!["ParserCode"] = null,
                e => { e["Cause"]!["ExceptionType"] = "OtherException"; e["Cause"]!["ParserCode"] = null; },
                e => e["ParserCode"] = "OrdinaryCode"
            })
            {
                var altered = value.DeepClone(); change(altered["Error"]!); Reject(() => Observation(Element(altered), true));
            }
            var outer = value["Error"]!; Assert.True(SameError(Element(outer), Element(outer.DeepClone()), false, true));
            var alteredUri = outer.DeepClone(); alteredUri["SourceUri"] = "other-source"; Assert.False(SameError(Element(outer), Element(alteredUri), false, true));
            var alteredWording = outer.DeepClone(); alteredWording["Message"] = "other diagnostic"; Assert.False(SameError(Element(outer), Element(alteredWording), true, true));
        }
    }

    [Fact, Trait("Category", "Corpus")]
    public void Public_candidates_retain_raw_causes_and_recompute_rule_and_match_flags()
    {
        foreach (bool capped in new[] { false, true })
        {
            var value = CandidateFixture(capped); string before = value.ToJsonString();
            Candidate(Element(value), ErrorPin, capped, false); Assert.Equal(before, value.ToJsonString());
            Assert.Equal("raw inner cause", Text(value["Observation"]!["Error"]!["Cause"]!, "Message")); Assert.Equal("report-only-missing-rule-evidence", Text(value, "Gate"));
            foreach (var item in Observations(value))
            {
                item["Category"] = "invalid-version-number"; item["DiagnosticBasis"] = "exact-owned-public-diagnostic: Invalid XML version.";
                item["Error"]!["Message"] = "Invalid XML version. Line 2, position 3.";
            }
            value["Gate"] = "report-only-rule-corroborated"; value["MissingEvidence"]!.AsArray().RemoveAt(1);
            Candidate(Element(value), ErrorPin, capped, false);
            foreach (Action<JsonNode> change in new Action<JsonNode>[]
            {
                o => o["Category"] = "invented-rule", o => o["DiagnosticBasis"] = "invented-basis", o => o["Error"]!["Message"] = "different raw wording",
                o => o["Error"]!["Message"] = "Invalid XML version. Line 9, position 3.",
                o => { o["Error"]!["Message"] = "unclassified outer"; o["Error"]!["Cause"]!["Message"] = "Invalid XML version."; }
            })
            {
                var changed = value.DeepClone(); change(changed["Observation"]!); Reject(() => Candidate(Element(changed), ErrorPin, capped, false));
            }
            foreach (string outcome in new[] { "policy-excluded", "harness-error" })
            {
                var excluded = OutcomeFixture(capped, outcome); Candidate(Element(excluded), ErrorPin, capped, false);
                excluded["Observation"]!["Category"] = "invalid-version-number"; excluded["Observation"]!["DiagnosticBasis"] = "arbitrary";
                Reject(() => Candidate(Element(excluded), ErrorPin, capped, false));
            }
        }
        var raw = CandidateFixture(true); var route = raw["Transports"]![0]!;
        route["Observation"]!["Error"]!["Cause"]!["Message"] = "different raw cause"; route["MatchesWording"] = false;
        Candidate(Element(raw), ErrorPin, true, false);
        route["MatchesWording"] = true; Reject(() => Candidate(Element(raw), ErrorPin, true, false)); route["MatchesWording"] = false;
        route["Observation"]!["Error"]!["Cause"]!["ExceptionType"] = "Synthetic.OtherFailure"; route["MatchesOutcomeLocation"] = false;
        raw["Gate"] = "report-only-transport-outcome-location-mismatch"; Candidate(Element(raw), ErrorPin, true, false);
        var badPolicy = OutcomeFixture(false, "policy-excluded"); badPolicy["Observation"]!["PolicyReason"] = "invented-policy";
        Reject(() => Observation(Element(badPolicy["Observation"]!), false));
        foreach (Action<JsonNode> mutation in new Action<JsonNode>[]
        {
            r => r["Gate"] = "accepted", r => r["Transports"] = null, r => r["Transports"]![0]!["MaxReadSize"] = true,
            r => r["Transports"]![0]!["BytesDelivered"] = 39, r => r["Transports"]![0]!["ReadCalls"] = 0,
            r => r["Observation"]!["Engine"] = "decoded-experimental", r => r["Observation"]!["Error"]!["Line"] = true,
            r => r["Observation"]!["Error"]!["Cause"]!.AsObject().Remove("Cause"), r => r["MissingEvidence"] = new JsonArray()
        })
        {
            var changed = CandidateFixture(true); mutation(changed); Reject(() => Candidate(Element(changed), ErrorPin, true, false));
        }
    }

    [Fact, Trait("Category", "Corpus")]
    public void Complete_report_binding_retains_null_uri_and_indeterminate_status()
    {
        var (ordinary, capped) = Reports(); var result = Compare(ordinary, capped);
        CheckComparison(result, "unverified");
        foreach (string outcome in new[] { "policy-excluded", "harness-error" })
        foreach (bool right in new[] { false, true })
        {
            var pair = Reports(); (right ? pair.Capped : pair.Ordinary)["Results"]![0]!["PublicCandidate"] = OutcomeFixture(right, outcome);
            CheckComparison(Compare(pair.Ordinary, pair.Capped), string.Equals(outcome, "harness-error", StringComparison.Ordinal) ? "indeterminate" : "unverified");
        }
        var pair2 = Reports(); var candidate = pair2.Capped["Results"]![0]!["PublicCandidate"]!; var route = candidate["Transports"]![0]!;
        route["Observation"] = OutcomeFixture(false, "harness-error")["Observation"]!.DeepClone(); route["Observation"]!["Error"]!["Message"] = "different harness wording";
        route["MatchesOutcomeLocation"] = false; route["MatchesWording"] = false; candidate["Gate"] = "report-only-transport-outcome-location-mismatch";
        CheckComparison(Compare(pair2.Ordinary, pair2.Capped), "indeterminate");
        foreach (string outcome in new[] { "rejected", "policy-excluded", "harness-error" })
        foreach (int? coordinate in new int?[] { null, 0, int.MaxValue })
        {
            var pair = Reports();
            foreach (bool right in new[] { false, true })
            {
                var value = string.Equals(outcome, "rejected", StringComparison.Ordinal) ? CandidateFixture(right) : OutcomeFixture(right, outcome);
                (right ? pair.Capped : pair.Ordinary)["Results"]![0]!["PublicCandidate"] = value;
                foreach (var observation in Observations(value))
                {
                    observation["Error"]!["SourceUri"] = null;
                    var cause = observation["Error"]!["Cause"]!; cause["Line"] = coordinate; cause["Column"] = coordinate; cause["SourceUri"] = null;
                }
            }
            result = Compare(pair.Ordinary, pair.Capped); var row = CheckComparison(result, string.Equals(outcome, "harness-error", StringComparison.Ordinal) ? "indeterminate" : "unverified");
            Expect(row, "OrdinaryBaselineRawAgreement", true); Equal(Element(pair.Ordinary["Results"]![0]!["PublicCandidate"]!), row.GetProperty("Ordinary"));
            Equal(Element(pair.Capped["Results"]![0]!["PublicCandidate"]!), row.GetProperty("Capped"));
            var original = row.GetProperty("Ordinary").GetProperty("Observation"); Null(original, "Category", "DiagnosticBasis");
            Null(original.GetProperty("Error"), "SourceUri");
            Expect(original.GetProperty("Error"), "Cause", new { ExceptionType = "Synthetic.ParserFailure", HResult = -1, Message = "raw inner cause", Line = coordinate, Column = coordinate, SourceUri = (string?)null, Cause = (object?)null });
            Expect(row.GetProperty("Ordinary"), "Gate", string.Equals(outcome, "rejected", StringComparison.Ordinal) ? "report-only-missing-rule-evidence" : string.Equals(outcome, "policy-excluded", StringComparison.Ordinal) ? "report-only-policy-excluded" : "report-only-noncorroborating-outcome");
        }
    }

    [Fact, Trait("Category", "Corpus")]
    public void Raw_report_coordinates_and_uri_differences_are_not_normalized()
    {
        foreach ((bool right, int? routeIndex) in new (bool, int?)[] { (false, null), (true, null), (true, 0), (true, 1) })
        foreach (bool cause in new[] { false, true })
        {
            var mutations = new List<Action<JsonNode>>();
            foreach (string field in new[] { "Line", "Column" })
            foreach (JsonNode bad in new JsonNode[] { true, -1, 2147483648L, 1.5, "2" }) mutations.Add(e => e[field] = bad.DeepClone());
            mutations.Add(e => { e["Line"] = null; e["Column"] = 3; }); mutations.Add(e => { e["Line"] = 2; e["Column"] = null; });
            mutations.Add(e => e["SourceUri"] = 7); mutations.Add(e => e.AsObject().Remove("SourceUri"));
            if (!cause) mutations.Add(e => { e["Line"] = null; e["Column"] = null; });
            foreach (var mutate in mutations)
            {
                var pair = Reports(); var value = (right ? pair.Capped : pair.Ordinary)["Results"]![0]!["PublicCandidate"]!;
                var item = routeIndex is null ? value["Observation"]! : value["Transports"]![routeIndex.Value]!["Observation"]!;
                item["Error"]!["SourceUri"] = null;
                var error = cause ? item["Error"]!["Cause"]! : item["Error"]!; error["Line"] = 2; error["Column"] = 3; error["SourceUri"] = null;
                mutate(error); Reject(() => Compare(pair.Ordinary, pair.Capped));
            }
        }
        foreach (bool cause in new[] { false, true })
        foreach ((string? baselineUri, string? routeUri) in new (string?, string?)[] { (null, ""), ("", null) })
        {
            var pair = Reports();
            foreach (var report in new[] { pair.Ordinary, pair.Capped })
            foreach (var item in Observations(report["Results"]![0]!["PublicCandidate"]!))
            {
                item["Error"]!["SourceUri"] = null; (cause ? item["Error"]!["Cause"]! : item["Error"]!)["SourceUri"] = baselineUri;
            }
            var candidate = pair.Capped["Results"]![0]!["PublicCandidate"]!; var route = candidate["Transports"]![0]!; var error = route["Observation"]!["Error"]!;
            (cause ? error["Cause"]! : error)["SourceUri"] = routeUri;
            Reject(() => Compare(pair.Ordinary, pair.Capped)); route["MatchesOutcomeLocation"] = false; candidate["Gate"] = "report-only-transport-outcome-location-mismatch";
            var row = CheckComparison(Compare(pair.Ordinary, pair.Capped), "unverified"); Equal(Element(candidate), row.GetProperty("Capped"));
            Expect(row.GetProperty("Capped").GetProperty("Transports")[0], "MatchesOutcomeLocation", false); Expect(row.GetProperty("Capped").GetProperty("Transports")[0], "MatchesWording", true);
            route["MatchesWording"] = false; Reject(() => Compare(pair.Ordinary, pair.Capped)); route["MatchesWording"] = true;
            var original = pair.Ordinary["Results"]![0]!["PublicCandidate"]!["Observation"]!["Error"]!;
            (cause ? original["Cause"]! : original)["SourceUri"] = routeUri;
            row = CheckComparison(Compare(pair.Ordinary, pair.Capped), "unverified"); Expect(row, "OrdinaryBaselineRawAgreement", false);
        }
    }

    [Fact, Trait("Category", "Corpus")]
    public void Report_source_and_archive_identity_checks_are_independent()
    {
        foreach (Action<JsonNode> change in new Action<JsonNode>[]
        {
            r => r["ManifestSha256"] = new string('0', 64), r => r["Results"]![0]!["InputSha256"] = new string('0', 64),
            r => r["Results"]![0]!["Oracle"]!["Length"] = 999, r => r["Results"]![0]!["Attributes"]!["TYPE"] = "valid",
            r => r["Results"]![0]!.AsObject().Remove("Observations"), r => r["Results"]![0]!["Observations"] = new JsonArray(),
            r => r["Results"]![0]!["Observations"]![0]!.AsObject().Remove("Outcome"), r => r["Results"]![0]!["Observations"]![0]!["Line"] = true
        })
        {
            var pair = Reports(); change(pair.Ordinary); Reject(() => Compare(pair.Ordinary, pair.Capped));
        }
        var (a, b) = Reports(); b["Results"]![0]!["Observations"]![0]!["Message"] = "different historical raw text"; Reject(() => Compare(a, b));
        (a, b) = Reports();
        var pair2 = (a, b);
        Reject(() => Compare(pair2.a, pair2.b, member: null, count: 1));
        Reject(() => Compare(pair2.a, pair2.b, member: "different identity marker"u8.ToArray()));
        Reject(() => Compare(pair2.a, pair2.b, member: new byte[MemberBytes.Length]));
        Reject(() => Compare(pair2.a, pair2.b, MemberBytes, count: 0));
        Reject(() => Compare(pair2.a, pair2.b, MemberBytes, manifest: "different catalog identity marker"u8.ToArray()));
        // A benign temporary marker is not the approved original archive, even if
        // a synthetically consistent report accompanies it.
        string directory = Directory.CreateTempSubdirectory("stx-public-metadata-").FullName;
        string path = Path.Combine(directory, "marker.zip");
        try { File.WriteAllBytes(path, "ordinary archive identity marker"u8.ToArray()); Reject(() => Verify(Element(pair2.a), Element(pair2.b), path)); }
        finally { File.Delete(path); Directory.Delete(directory); }
    }

    [Fact, Trait("Category", "Corpus")]
    public void Report_json_and_source_definition_shape_controls_are_retained()
    {
        string directory = Directory.CreateTempSubdirectory("stx-public-report-").FullName;
        string path = Path.Combine(directory, "metadata.json");
        try
        {
            foreach (string invalid in new[] { "{\"ordinary\":1,\"ordinary\":2}", "{\"ordinary\":NaN}", "{\"ordinary\":Infinity}" })
            { File.WriteAllText(path, invalid); Reject(() => { using var _ = ReadReport(path, 1024); }); }
            byte[] raw = "{\"ordinary\":\"metadata\"}"u8.ToArray(); File.WriteAllBytes(path, raw);
            using var document = ReadReport(path, 1024); Expect(document.RootElement, "ordinary", "metadata"); Assert.Equal(Hash(raw), Hash(ReadBounded(path, 1024)));
        }
        finally { File.Delete(path); Directory.Delete(directory); }
        var (pins, sha) = Definitions(); Assert.Equal(16, pins.Count);
        string root = CorpusRepository.Root; byte[] definitionBytes = File.ReadAllBytes(Path.Combine(root, "tools/XmlConformance/DiagnosticOracle.cs"));
        Assert.Equal(sha, Hash(definitionBytes));
        string producer = File.ReadAllText(Path.Combine(root, "tools/XmlConformance/SelectedDiagnostics.cs"));
        const string header = "foreach (var rule in new (string Message, string Category)[] {";
        int start = producer.IndexOf(header, StringComparison.Ordinal); Assert.True(start >= 0);
        int end = producer.IndexOf("})", start, StringComparison.Ordinal); Assert.True(end > start);
        var ordered = Regex.Matches(producer[start..end], "\\(\"(?<msg>[^\"]+)\", \"(?<cat>[^\"]+)\"\\)", RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(1)).Select(m => (m.Groups["msg"].Value, m.Groups["cat"].Value));
        Assert.Equal(Rules, ordered);
        // The C# oracle is compiled, not parsed by a Python source-text grammar.
        // Exact source and compiled-pin hashes reject empty/drifted definitions.
        Reject(() => CheckDefinitions([], pins.Values));
        Reject(() => CheckDefinitions(definitionBytes, []));
        Reject(() => CheckDefinitions(definitionBytes, pins.Values.Append(pins.Values.First())));
        Reject(() => CheckDefinitions(definitionBytes, pins.Values.Skip(1)));
        Reject(() => CheckDefinitions("ordinary synthetic metadata source"u8.ToArray(), pins.Values));
    }

    [Fact, Trait("Category", "Corpus")]
    public void Public_routing_generation_and_identity_precede_definitions_and_archive()
    {
        JsonNode[] generations = [DiagnosticAuditContractTests.Routing(null), DiagnosticAuditContractTests.Routing("historical-native-reader-source-v1"),
            DiagnosticAuditContractTests.Routing("consolidated-core-reader-source-v2")];
        string directory = Directory.CreateTempSubdirectory("stx-public-routing-").FullName;
        string nonexistent = Path.Combine(directory, "missing.zip");
        int definitionCalls = 0;
        var sentinel = new InvalidOperationException("definitions reached");
        (Dictionary<string, DiagnosticCase>, string) DefinitionsSentinel() { definitionCalls++; throw sentinel; }
        JsonElement Check(JsonNode a, JsonNode b) => Verify(Element(a), Element(b), nonexistent, definitions: DefinitionsSentinel);
        try
        {
            foreach (var a in generations)
            {
                Assert.Same(sentinel, Assert.Throws<InvalidOperationException>(() => Check(a, a.DeepClone())));
                Assert.Throws<FileNotFoundException>(() => Verify(Element(a), Element(a.DeepClone()), nonexistent));
                foreach (var b in generations.Where(b => !ReferenceEquals(a, b))) Assert.ThrowsAny<XunitException>(() => Check(a, b));
            }
            Assert.Equal(3, definitionCalls);
            foreach (string field in new[] { "Sha256", "InformationalVersion", "SourceRevisionBuildAssertion" })
            {
                var altered = generations[1].DeepClone(); var identity = altered["HistoricalReaderProvenance"]!["Identity"]!;
                string value = string.Equals(field, "Sha256", StringComparison.Ordinal) ? new string('c', 64) : "other-fixture-assertion";
                identity["Tool"]![field] = value; identity["Components"]![0]![field] = value;
                Assert.ThrowsAny<XunitException>(() => Check(generations[1], altered));
            }
            var wrong = generations[1].DeepClone(); wrong["HistoricalReaderProvenance"]!["Scope"] = "name-event metadata";
            Assert.ThrowsAny<XunitException>(() => Validate(Element(wrong), new Dictionary<string, DiagnosticCase>(StringComparer.Ordinal), null!, false));
            Assert.ThrowsAny<XunitException>(() => Check(wrong, wrong));
            Assert.Equal(3, definitionCalls);
        }
        finally { Directory.Delete(directory); }
    }

    private static JsonNode PublicObservation(bool owned = false, bool includeCause = true)
    {
        var cause = includeCause ? Node(new { ExceptionType = owned ? "System.Text.Xml.Internal.Reader.ParserFailure" : "Synthetic.ParserFailure", HResult = -1, Message = "raw inner cause",
            Line = owned ? (int?)2 : null, Column = owned ? (int?)3 : null, SourceUri = (string?)null, Cause = (object?)null }) : null;
        if (owned && cause is not null) cause["ParserCode"] = "OrdinaryCode";
        var error = Node(new { ExceptionType = owned ? "System.Text.Xml.XmlProcessingException" : "System.Xml.XmlException", HResult = -2, Message = "raw outer message", Line = 2, Column = 3, SourceUri = "ordinary-source", Cause = cause });
        if (owned) error["ParserCode"] = null;
        return Node(new { Engine, Outcome = "rejected", PolicyReason = (string?)null, Category = (string?)null, DiagnosticBasis = (string?)null, Error = error });
    }
    private static JsonNode CandidateFixture(bool capped)
    {
        var observation = PublicObservation(); var missing = new List<string> { "Fresh independent review and coordinator-authorized runtime qualification.", MissingRule };
        if (!capped) missing.Add("Capped public-candidate transports were not requested.");
        return Node(new { Observation = observation, Transports = capped ? new[] { 1, 7 }.Select(cap => new { MaxReadSize = cap, BytesDelivered = 7, ReadCalls = 7, Observation = observation.DeepClone(), MatchesOutcomeLocation = true, MatchesWording = true }).ToArray() : null,
            Gate = "report-only-missing-rule-evidence", MissingEvidence = missing });
    }
    private static JsonNode OutcomeFixture(bool capped, string outcome)
    {
        var value = CandidateFixture(capped);
        foreach (var observation in Observations(value))
        {
            observation["Outcome"] = outcome; var error = observation["Error"]!;
            if (string.Equals(outcome, "policy-excluded", StringComparison.Ordinal)) { observation["PolicyReason"] = "dtd-prohibited-policy"; error["Message"] = "DTD processing is prohibited."; }
            else { error["ExceptionType"] = "System.IO.IOException"; error["Line"] = null; error["Column"] = null; error["SourceUri"] = null; }
        }
        value["Gate"] = string.Equals(outcome, "policy-excluded", StringComparison.Ordinal) ? "report-only-policy-excluded" : "report-only-noncorroborating-outcome";
        if (string.Equals(outcome, "policy-excluded", StringComparison.Ordinal)) value["MissingEvidence"]!.AsArray().Add(MissingPolicy);
        return value;
    }
    private static IEnumerable<JsonNode> Observations(JsonNode candidate)
    {
        yield return candidate["Observation"]!;
        if (candidate["Transports"] is JsonArray routes) foreach (var route in routes) yield return route!["Observation"]!;
    }
    private static (JsonNode Ordinary, JsonNode Capped) Reports()
    {
        var historical = new[] { "production-secure", "decoded-experimental" }.Select(engine => new { Engine = engine, Outcome = "opaque-historical-outcome", Category = (string?)null,
            ExceptionType = (string?)null, Code = (string?)null, HResult = (int?)null, Message = (string?)null, Line = (int?)null, Column = (int?)null, SourceUri = (string?)null, EntityId = (int?)null });
        var ordinary = Node(new { Mode = "selected-original-diagnostics-with-public-candidate", Manifest = "ordinary metadata", ManifestSha256 = Hash(ManifestBytes), Overlay = (object?)null, OverlaySha256 = (string?)null,
            Runtime = "synthetic-runtime", ExtractedCorpusVerified = false, Limitations = "Report control only.", Results = new[] { new { Oracle = Pin, InputPath = "ordinary-control", InputSha256 = Pin.Sha256,
                Attributes = new { ID = "ordinary-control", TYPE = "not-wf" }, Observations = historical, PublicCandidate = CandidateFixture(false) } } });
        var capped = ordinary.DeepClone(); capped["Results"]![0]!["PublicCandidate"] = CandidateFixture(true); return (ordinary, capped);
    }
    private static JsonElement Compare(JsonNode ordinary, JsonNode capped) => Compare(ordinary, capped, MemberBytes);
    private static JsonElement Compare(JsonNode ordinary, JsonNode capped, byte[]? member, int count = 2, byte[]? manifest = null)
    {
        string oldOrdinary = ordinary.ToJsonString(), oldCapped = capped.ToJsonString();
        using var stream = new MemoryStream();
        using (var writer = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var entry = writer.CreateEntry("xmlconf/xmlconf.xml").Open()) entry.Write(manifest ?? ManifestBytes);
            if (member is not null) { using var entry = writer.CreateEntry("xmlconf/ordinary-control").Open(); entry.Write(member); }
        }
        using var archive = new ZipArchive(new MemoryStream(stream.ToArray(), false), ZipArchiveMode.Read);
        // Metadata-only synthetic manifest binding. Actual Verify always uses the
        // pinned original archive/manifest and all 16 trusted definitions.
        CheckArchiveLayout(archive, count, Hash(ManifestBytes));
        var result = CompareAuthenticated(Element(ordinary), Element(capped), new Dictionary<string, DiagnosticCase>(StringComparer.Ordinal) { [Pin.Id] = Pin }, archive, new string('d', 64), Hash(stream.ToArray()), Hash(ManifestBytes));
        Assert.Equal(oldOrdinary, ordinary.ToJsonString()); Assert.Equal(oldCapped, capped.ToJsonString()); return result;
    }
    private static JsonElement CheckComparison(JsonElement value, string status)
    {
        Expect(value, "Status", "report-consistency-only"); Expect(value, "Acceptance", "unverified"); Expect(value, "NormativeAcceptance", "not-assessed-separate-gate");
        var row = Assert.Single(value.GetProperty("Results").EnumerateArray()); Expect(row, "ObservationStatus", status); return row;
    }
    private static string Text(JsonNode node, string name) => node[name]!.GetValue<string>();
    private static JsonNode Node<T>(T value) => JsonSerializer.SerializeToNode(value)!;
    private static JsonElement Element(JsonNode node) => JsonSerializer.SerializeToElement(node);
    private static void Reject(Action action)
    {
        var error = Xunit.Record.Exception(action);
        Assert.True(error is XunitException or KeyNotFoundException or InvalidOperationException or JsonException or FormatException or ArgumentException, $"Expected report metadata refusal; observed {error}.");
    }
}

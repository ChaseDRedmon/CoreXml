using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Xunit;
using XmlConformance;
using static SystemTextXml.Tests.CorpusEditionAuditTests;
using static SystemTextXml.Tests.ProductionDtdCorpusAudit;
using static SystemTextXml.Tests.DiagnosticCorpusAuditTests;

namespace SystemTextXml.Tests;

// Report-only consistency: never convert rule labels, equal rejections or producer
// counters into normative credit or authenticate execution from report strings.
internal static class PublicDiagnosticCorpusAudit
{
    internal const string ArchiveHash = "f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb";
    private const string ManifestHash = "a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52";
    internal const string Engine = "public-candidate-original-byte-stream-strict-utf8-utf16";
    private static readonly string[] ErrorFields = ["ExceptionType", "HResult", "Message", "Line", "Column", "SourceUri", "Cause"];
    // Independent ordered table retained from the former report checker; only the
    // exact outer diagnostic can qualify a category, not the expected oracle label.
    internal static readonly (string Message, string Category)[] Rules =
    [
        ("']]>' is forbidden in character data.", "raw-cdata-close-in-character-data"),
        ("Invalid XML version.", "invalid-version-number"),
        ("An XML version must match '1.' followed by ASCII digits.", "invalid-version-number"),
        ("Processing-instruction targets must not contain a colon.", "colon-in-pi-target"),
        ("DTD entity and notation declaration names must not contain a colon.", "colon-in-dtd-declaration-name"),
        ("The xmlns prefix cannot name an element.", "reserved-xmlns-element-prefix"),
        ("Element names must not have the reserved 'xmlns' prefix.", "reserved-xmlns-element-prefix"),
        ("Duplicate expanded attribute name.", "duplicate-expanded-attribute"),
        ("Duplicate expanded XML attribute name.", "duplicate-expanded-attribute"),
        ("Generic UTF-16 requires a matching byte-order mark.", "encoding-declaration-byte-mismatch"),
        ("XML encoding declaration contradicts the byte-order mark or signature.", "encoding-bom-conflict")
    ];
    private static readonly (string Policy, string[] Messages)[] Policies =
    [
        ("dtd-prohibited-policy", ["DTD processing is prohibited."]),
        ("unresolved-entity-policy", ["Unexpanded XML entity references cannot be consumed as complete values."]),
        ("unsupported-dtd-profile-policy", ["Unresolved references in namespace or XML context attributes are unsupported.",
            "Standalone entity reference origin is outside the supported profile.", "Undeclared raw entity references within parameter entities are outside the supported standalone profile."]),
        ("encoding-profile-policy", ["The public byte reader supports only UTF-8 and UTF-16 encoding declarations.", "Unsupported XML byte signature/order."]),
        ("resource-limit-policy", ["XML document character limit exceeded.", "XML expanded entity character limit exceeded.", "XML element nesting limit exceeded.",
            "XML entity nesting limit exceeded.", "XML entity invocation identifier limit exceeded.", "XML content-model nesting limit exceeded.", "XML line/column counter exceeds the supported range."])
    ];

    internal static (Dictionary<string, DiagnosticCase> Pins, string SourceHash) Definitions()
    {
        string source = Path.Combine(CorpusRepository.Root, "tools/XmlConformance/DiagnosticOracle.cs");
        return CheckDefinitions(ReadBounded(source, 67108864), DiagnosticOracle.Cases);
    }

    internal static (Dictionary<string, DiagnosticCase> Pins, string SourceHash) CheckDefinitions(byte[] raw, IEnumerable<DiagnosticCase> cases)
    {
        string sourceHash = Hash(raw);
        // Pin the trusted source-only oracle and the exact old independent extraction
        // of its 16 definitions, rather than using producer report-derived metadata.
        Assert.Equal("b1193f78e718c5cd3710a0b9e3362ee502371ec19ed616b58e182ff8c6f6631e", sourceHash);
        var pins = cases.ToDictionary(p => p.Id, StringComparer.Ordinal);
        Assert.Equal(16, pins.Count);
        Assert.Equal("ff021c7cc9e1f467a83db5a337514b0a533120b98ba9e8a958a79c36352380c0", CanonicalHash(JsonSerializer.SerializeToElement(pins)));
        return (pins, sourceHash);
    }

    internal static JsonElement Verify(JsonElement ordinary, JsonElement capped, string archivePath, bool live = false,
        Func<(Dictionary<string, DiagnosticCase> Pins, string SourceHash)>? definitions = null)
    {
        CheckRoutingPair(ordinary, capped, live);
        var (pins, definitionSha) = (definitions ?? Definitions)();
        byte[] raw = ReadBounded(archivePath, 67108864);
        Assert.Equal(ArchiveHash, Hash(raw));
        using var source = new ZipArchive(new MemoryStream(raw, false), ZipArchiveMode.Read);
        CheckArchiveLayout(source, 3697, ManifestHash);
        return CompareAuthenticated(ordinary, capped, pins, source, definitionSha, ArchiveHash, ManifestHash, live);
    }

    internal static void CheckRoutingPair(JsonElement ordinary, JsonElement capped, bool live = false)
    {
        string? generation = CheckHistoricalRouting(ordinary, live);
        Assert.Equal(generation, CheckHistoricalRouting(capped, live));
        foreach (string key in new[] { "RoutingContract", "HistoricalReaderProvenance" })
            SameOptional(ordinary, capped, key);
        Assert.Equal(OwnedContract(ordinary), OwnedContract(capped));
    }

    internal static void CheckArchiveLayout(ZipArchive source, int count, string manifestHash)
    {
        Assert.Equal(count, source.Entries.Count);
        Assert.Equal(manifestHash, Hash(Member(source, "xmlconf/xmlconf.xml")));
    }

    // Verify is the original-fixture entry point. This test-only seam also lets
    // the metadata contract facts compare inert members without a real XML corpus.
    internal static JsonElement CompareAuthenticated(JsonElement ordinary, JsonElement capped,
        IReadOnlyDictionary<string, DiagnosticCase> pins, ZipArchive source, string definitionSha,
        string archiveHash, string manifestHash, bool live = false)
    {
        CheckRoutingPair(ordinary, capped, live);
        string[] ids = Validate(ordinary, pins, source, false, live, manifestHash);
        Assert.Equal(ids, Validate(capped, pins, source, true, live, manifestHash));
        foreach (string key in new[] { "Manifest", "ManifestSha256", "Overlay", "OverlaySha256", "Runtime", "ExtractedCorpusVerified", "Limitations" })
            Equal(ordinary.GetProperty(key), capped.GetProperty(key));
        var records = ordinary.GetProperty("Results").EnumerateArray().Zip(capped.GetProperty("Results").EnumerateArray()).Select(pair =>
        {
            var left = pair.First; var right = pair.Second;
            static JsonElement Strip(JsonElement row) => JsonSerializer.SerializeToElement(row.EnumerateObject()
                .Where(p => p.Name is not ("PublicCandidate" or "TransportParity" or "Utf8FeedSplits" or "Utf8Sequence")).ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal));
            // Historical data are opaque, shape-validated in each report, not scored.
            Equal(Strip(left), Strip(right));
            var a = left.GetProperty("PublicCandidate"); var b = right.GetProperty("PublicCandidate");
            var baseline = a.GetProperty("Observation"); var actual = b.GetProperty("Observation");
            bool indeterminate = new[] { baseline, actual }.Concat(b.GetProperty("Transports").EnumerateArray().Select(t => t.GetProperty("Observation")))
                .Any(o => string.Equals(Get(o, "Outcome"), "harness-error", StringComparison.Ordinal));
            return new { Id = Get(left.GetProperty("Oracle"), "Id"), InputSha256 = Get(left, "InputSha256"), Ordinary = a, Capped = b,
                OrdinaryBaselineRawAgreement = Equivalent(baseline, actual), ObservationStatus = indeterminate ? "indeterminate" : "unverified" };
        }).ToArray();
        return JsonSerializer.SerializeToElement(new { SchemaVersion = 1, Status = "report-consistency-only", Acceptance = "unverified",
            NormativeAcceptance = "not-assessed-separate-gate", ExecutionAuthenticity = "unverified", SourceBinaryProvenance = "unverified", OverlayHash = "report-assertion-only",
            ArchiveSha256 = archiveHash, ManifestSha256 = manifestHash, SelectedDefinitionsSha256 = definitionSha,
            Claim = "Raw report observations only; equal rejection, rule labels and match flags are not normative acceptance or proof of execution.", Results = records });
    }

    internal static string[] Validate(JsonElement report, IReadOnlyDictionary<string, DiagnosticCase> pins, ZipArchive source, bool capped, bool live = false, string manifestHash = ManifestHash)
    {
        CheckHistoricalRouting(report, live); bool owned = OwnedContract(report);
        Expect(report, "Mode", "selected-original-diagnostics-with-public-candidate"); Expect(report, "ManifestSha256", manifestHash); Expect(report, "ExtractedCorpusVerified", false);
        Nonempty(report, "Runtime"); Assert.Equal(JsonValueKind.String, report.GetProperty("Manifest").ValueKind); Assert.Equal(JsonValueKind.String, report.GetProperty("Limitations").ValueKind);
        var rows = report.GetProperty("Results").EnumerateArray().ToArray(); Assert.InRange(rows.Length, 1, 32);
        var overlay = report.GetProperty("Overlay");
        if (overlay.ValueKind == JsonValueKind.Null) Null(report, "OverlaySha256");
        else
        {
            Fields(overlay, "ManifestSha256", "FromBaseUri", "ToBaseUri", "Reason"); Expect(overlay, "ManifestSha256", manifestHash);
            Expect(overlay, "FromBaseUri", "eduni/namespaces/misc/"); Expect(overlay, "ToBaseUri", "eduni/misc/"); Nonempty(overlay, "Reason");
            Assert.Matches("^[0-9a-f]{64}$", Get(report, "OverlaySha256"));
        }
        string[] ids = rows.Select(row => Get(row.GetProperty("Oracle"), "Id")).ToArray();
        Assert.Equal(ids.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal), ids, StringComparer.Ordinal); Assert.All(ids, id => Assert.True(pins.ContainsKey(id), id));
        if (ids.Any(id => id is "hst-lhs-007" or "hst-lhs-008")) Assert.NotEqual(JsonValueKind.Null, overlay.ValueKind);
        foreach (var row in rows)
        {
            var pin = pins[Get(row.GetProperty("Oracle"), "Id")]; Expect(row, "Oracle", pin);
            Assert.Equal(JsonValueKind.String, row.GetProperty("InputPath").ValueKind); Historical(row.GetProperty("Observations"));
            var attrs = row.GetProperty("Attributes"); Assert.Equal(JsonValueKind.Object, attrs.ValueKind);
            Assert.All(attrs.EnumerateObject(), p => Assert.Equal(JsonValueKind.String, p.Value.ValueKind));
            Assert.Equal(pin.AttributesSha256, Hash(Encoding.UTF8.GetBytes(string.Concat(attrs.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => $"{p.Name}={p.Value.GetString()}\n")))));
            Expect(attrs, "ID", pin.Id); Expect(row, "InputSha256", pin.Sha256);
            byte[] original = Member(source, "xmlconf/" + pin.RelativePath); Assert.Equal(pin.Length, original.Length); Assert.Equal(pin.Sha256, Hash(original));
            Candidate(row.GetProperty("PublicCandidate"), pin, capped, owned);
        }
        return ids;
    }

    internal static void Candidate(JsonElement value, DiagnosticCase pin, bool capped, bool owned)
    {
        Fields(value, "Observation", "Transports", "Gate", "MissingEvidence"); var baseline = value.GetProperty("Observation"); Observation(baseline, owned);
        var missing = new List<string> { "Fresh independent review and coordinator-authorized runtime qualification." };
        string? category = Get(baseline, "Category"), policy = Get(baseline, "PolicyReason"), outcome = Get(baseline, "Outcome");
        if (category is null) missing.Add("No accessible exact rule diagnostic evidence; expected category is not observation evidence.");
        if (!capped) missing.Add("Capped public-candidate transports were not requested.");
        if (policy is not null) missing.Add("Policy exclusion, including unresolved DTD policy or unsupported encoding families (#249/#250), is not syntax credit.");
        Expect(value, "MissingEvidence", missing);
        string gate = string.Equals(outcome, "policy-excluded", StringComparison.Ordinal) ? "report-only-policy-excluded" : !string.Equals(outcome, "rejected", StringComparison.Ordinal) ? "report-only-noncorroborating-outcome"
            : category is null ? "report-only-missing-rule-evidence" : string.Equals(category, pin.Category, StringComparison.Ordinal) ? "report-only-rule-corroborated" : "report-only-wrong-category";
        if (!capped) Null(value, "Transports");
        else
        {
            var routes = value.GetProperty("Transports").EnumerateArray().ToArray(); Assert.Equal(2, routes.Length);
            for (int i = 0; i < routes.Length; i++)
            {
                var route = routes[i]; int cap = i == 0 ? 1 : 7;
                Fields(route, "MaxReadSize", "BytesDelivered", "ReadCalls", "Observation", "MatchesOutcomeLocation", "MatchesWording"); Expect(route, "MaxReadSize", cap);
                int delivered = route.GetProperty("BytesDelivered").GetInt32(); long calls = route.GetProperty("ReadCalls").GetInt64();
                Assert.InRange(delivered, 0, pin.Length); Assert.True(calls >= 0 && calls >= (delivered + cap - 1) / cap);
                var actual = route.GetProperty("Observation"); Observation(actual, owned);
                if (string.Equals(Get(actual, "Outcome"), "accepted-to-eof", StringComparison.Ordinal)) Assert.Equal(pin.Length, delivered);
                bool located = string.Equals(outcome, Get(actual, "Outcome"), StringComparison.Ordinal) && string.Equals(policy, Get(actual, "PolicyReason"), StringComparison.Ordinal) && SameError(baseline.GetProperty("Error"), actual.GetProperty("Error"), false, owned);
                bool wording = SameError(baseline.GetProperty("Error"), actual.GetProperty("Error"), true, owned);
                Expect(route, "MatchesOutcomeLocation", located); Expect(route, "MatchesWording", wording);
                if (!located) gate = "report-only-transport-outcome-location-mismatch";
            }
        }
        Expect(value, "Gate", gate);
    }

    internal static void Observation(JsonElement value, bool owned)
    {
        Fields(value, "Engine", "Outcome", "PolicyReason", "Category", "DiagnosticBasis", "Error"); Expect(value, "Engine", Engine);
        string outcome = Get(value, "Outcome"); Assert.Contains(outcome, new[] { "accepted-to-eof", "rejected", "policy-excluded", "harness-error" }, StringComparer.Ordinal);
        foreach (string field in new[] { "PolicyReason", "Category", "DiagnosticBasis" }) if (value.GetProperty(field).ValueKind != JsonValueKind.Null) Assert.NotEmpty(Get(value, field));
        string? claimedPolicy = Get(value, "PolicyReason"), claimedCategory = Get(value, "Category"), claimedBasis = Get(value, "DiagnosticBasis");
        Assert.Equal(claimedCategory is null, claimedBasis is null); Assert.Equal(string.Equals(outcome, "policy-excluded", StringComparison.Ordinal), claimedPolicy is not null);
        var raw = value.GetProperty("Error");
        if (string.Equals(outcome, "accepted-to-eof", StringComparison.Ordinal)) Null(value, "Error", "Category", "DiagnosticBasis");
        if (outcome is "rejected" or "harness-error") Assert.NotEqual(JsonValueKind.Null, raw.ValueKind);
        Error(raw, 0, owned);
        string? category = null, basis = null, policy = null;
        if (raw.ValueKind == JsonValueKind.Null)
        {
            Assert.Contains(outcome, new[] { "accepted-to-eof", "policy-excluded" }, StringComparer.Ordinal);
            if (string.Equals(outcome, "policy-excluded", StringComparison.Ordinal)) policy = "unresolved-entity-policy";
        }
        else if (string.Equals(Get(raw, "ExceptionType"), owned ? "System.Text.Xml.XmlProcessingException" : "System.Xml.XmlException", StringComparison.Ordinal))
        {
            Assert.NotEqual(JsonValueKind.Null, raw.GetProperty("Line").ValueKind);
            var cause = raw.GetProperty("Cause");
            if (owned && cause.ValueKind != JsonValueKind.Null)
            {
                Expect(cause, "ExceptionType", "System.Text.Xml.Internal.Reader.ParserFailure");
                foreach (string field in new[] { "Line", "Column" }) Equal(raw.GetProperty(field), cause.GetProperty(field));
            }
            policy = PublicPolicy(raw); Assert.Equal(policy is null ? "rejected" : "policy-excluded", outcome);
            if (policy is null)
                foreach (var rule in Rules) if (ExactDiagnostic(raw, rule.Message)) { category = rule.Category; basis = "exact-owned-public-diagnostic: " + rule.Message; break; }
        }
        else
        {
            string type = Get(raw, "ExceptionType");
            Assert.Contains(type, new[] { "System.IO.IOException", "System.ArgumentException", "System.ArgumentNullException", "System.ArgumentOutOfRangeException", "System.NotSupportedException", "System.InvalidOperationException", "System.ObjectDisposedException" }, StringComparer.Ordinal);
            Null(raw, "Line", "SourceUri"); if (string.Equals(type, "System.NotSupportedException", StringComparison.Ordinal)) policy = "unsupported-operation-policy";
            Assert.Equal(policy is null ? "harness-error" : "policy-excluded", outcome);
        }
        Assert.Equal(policy, claimedPolicy); Assert.Equal(category, claimedCategory); Assert.Equal(basis, claimedBasis);
    }

    internal static void Error(JsonElement value, int depth, bool owned)
    {
        if (value.ValueKind == JsonValueKind.Null) return;
        Assert.True(depth < 32); Fields(value, owned ? [.. ErrorFields, "ParserCode"] : ErrorFields);
        Assert.NotEmpty(Get(value, "ExceptionType")); _ = value.GetProperty("HResult").GetInt32(); Assert.Equal(JsonValueKind.String, value.GetProperty("Message").ValueKind);
        foreach (string field in new[] { "Line", "Column" })
        {
            var item = value.GetProperty(field); if (item.ValueKind != JsonValueKind.Null) Assert.True(item.GetInt32() >= 0);
        }
        Assert.Equal(value.GetProperty("Line").ValueKind == JsonValueKind.Null, value.GetProperty("Column").ValueKind == JsonValueKind.Null);
        NullableString(value, "SourceUri");
        if (owned)
        {
            bool privateCause = string.Equals(Get(value, "ExceptionType"), "System.Text.Xml.Internal.Reader.ParserFailure", StringComparison.Ordinal);
            if (privateCause) { Assert.NotEmpty(Get(value, "ParserCode")); Assert.True(depth > 0); Assert.NotEqual(JsonValueKind.Null, value.GetProperty("Line").ValueKind); }
            else Null(value, "ParserCode");
        }
        Error(value.GetProperty("Cause"), depth + 1, owned);
    }

    internal static bool ExactDiagnostic(JsonElement value, string message)
    {
        string observed = Get(value, "Message"); var line = value.GetProperty("Line");
        return string.Equals(observed, message, StringComparison.Ordinal) || (line.ValueKind != JsonValueKind.Null && line.GetInt32() > 0 &&
string.Equals(observed, FormattableString.Invariant($"{message} Line {line.GetInt32()}, position {value.GetProperty("Column").GetInt32()}."), StringComparison.Ordinal));
    }

    internal static string? PublicPolicy(JsonElement value)
    {
        foreach (var (policy, messages) in Policies) if (messages.Any(raw => ExactDiagnostic(value, raw))) return policy;
        string message = Get(value, "Message");
        foreach (string kind in new[] { "external", "nonempty internal" })
        {
            string prefix = $"Standalone documents with parameter entity references exclude the {kind} parameter binding '";
            if (!message.StartsWith(prefix, StringComparison.Ordinal)) continue;
            int end = message.IndexOf("'.", prefix.Length, StringComparison.Ordinal);
            if (end <= prefix.Length) continue;
            var label = message.AsSpan(prefix.Length, end - prefix.Length);
            if (label.Length <= 65 && label.IndexOfAny('\r', '\n', '\'') < 0 && ExactDiagnostic(value, message[..(end + 2)])) return "unsupported-dtd-profile-policy";
        }
        if (message.Contains("External XML entities and DTDs are not permitted.", StringComparison.Ordinal)) return "external-resource-policy";
        if (new[] { "MaxCharactersInDocument", "MaxCharactersFromEntities", "XML namespace comparison resource limit exceeded.", "XML depth exceeds the limit of" }.Any(raw => message.Contains(raw, StringComparison.Ordinal))) return "resource-limit-policy";
        return null;
    }

    internal static bool SameError(JsonElement left, JsonElement right, bool wording, bool owned)
    {
        if (left.ValueKind == JsonValueKind.Null || right.ValueKind == JsonValueKind.Null) return left.ValueKind == right.ValueKind;
        string[] fields = wording ? ["Message"] : owned ? ["ExceptionType", "HResult", "Line", "Column", "SourceUri", "ParserCode"] : ["ExceptionType", "HResult", "Line", "Column", "SourceUri"];
        return fields.All(field => Equivalent(left.GetProperty(field), right.GetProperty(field))) && SameError(left.GetProperty("Cause"), right.GetProperty("Cause"), wording, owned);
    }

    private static void Historical(JsonElement values)
    {
        string[] strings = ["Engine", "Outcome", "Category", "ExceptionType", "Code", "Message", "SourceUri"];
        string[] integers = ["HResult", "Line", "Column", "EntityId"];
        string[] optionalStrings = ["NativeResourceTextMatch", "DiagnosticBasis", "ImmediateInnerExceptionType"];
        string[] optional = [.. optionalStrings, "PublishedElements", "IsInGeneralEntityReplacement"];
        var rows = values.EnumerateArray().ToArray(); Assert.Equal(2, rows.Length);
        for (int i = 0; i < rows.Length; i++)
        {
            var value = rows[i]; Fields(value, [.. strings, .. integers, .. optional.Where(field => value.TryGetProperty(field, out _))]);
            Expect(value, "Engine", i == 0 ? "production-secure" : "decoded-experimental"); Assert.Equal(JsonValueKind.String, value.GetProperty("Outcome").ValueKind);
            foreach (string field in strings.Concat(optionalStrings.Where(field => value.TryGetProperty(field, out _)))) NullableString(value, field);
            foreach (string field in integers) NullableInteger(value, field);
            if (value.TryGetProperty("IsInGeneralEntityReplacement", out var replacement)) _ = replacement.GetBoolean();
            if (value.TryGetProperty("PublishedElements", out var published))
            {
                Fields(published, "Count", "LastName", "RootNamespaceA", "RootNamespaceB"); Assert.True(Integer(published.GetProperty("Count")));
                foreach (string field in new[] { "LastName", "RootNamespaceA", "RootNamespaceB" }) NullableString(published, field);
            }
        }
    }

    private static byte[] Member(ZipArchive source, string member)
    {
        var entry = Assert.Single(source.Entries, e => string.Equals(e.FullName, member, StringComparison.Ordinal)); Assert.InRange(entry.Length, 0, 67108864);
        using var stream = entry.Open(); byte[] bytes = new byte[checked((int)entry.Length)]; stream.ReadExactly(bytes); Assert.Equal(-1, stream.ReadByte()); return bytes;
    }
    private static void SameOptional(JsonElement left, JsonElement right, string field)
    {
        bool a = left.TryGetProperty(field, out var first), b = right.TryGetProperty(field, out var second);
        Assert.Equal(a, b); if (a) Equal(first, second);
    }
    private static void NullableString(JsonElement value, string field) => Assert.Contains(value.GetProperty(field).ValueKind, new[] { JsonValueKind.Null, JsonValueKind.String });
    private static void NullableInteger(JsonElement value, string field) { var item = value.GetProperty(field); Assert.True(item.ValueKind == JsonValueKind.Null || Integer(item)); }
    private static bool Integer(JsonElement item) => item.ValueKind == JsonValueKind.Number && item.GetRawText().IndexOfAny(['.', 'e', 'E']) < 0;
}

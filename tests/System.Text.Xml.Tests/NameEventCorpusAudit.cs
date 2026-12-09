using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;
using XmlConformance;
using static SystemTextXml.Tests.CorpusEditionAuditTests;
using static SystemTextXml.Tests.ProductionDtdCorpusAudit;

namespace SystemTextXml.Tests;

// Frozen independent projection of the five finite, hash-qualified original
// templates, not a general parser or a projection copied from producer reports.
internal static class NameEventCorpusAudit
{
    internal const string ArchiveHash = "f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb";
    internal const string PinsHash = "9285c904addeaf708a3c595d39dd54458b67768815ca4f676176d422bec0000c";
    internal const string OracleHash = "cbd54bc61e693be35f6b00b30c93bc6ce9bf01d811be47cc957f0473ca1c356a";
    internal const string PublicSchema = "name-event-roundtrip-public-v1";
    private const int FileLimit = 1024 * 1024;
    private const int WireLimit = 4 * FileLimit;
    internal const int ReportLimit = 32 * FileLimit;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly string[] PublicFields = ["DependencyPaths", "MetadataPaths", "RootMetadata", "ScalarRoundtrip", "MemberRoundtrip", "ProductionOutputReread", "ProductionOutputTextReader", "NativeOutputReread", "NativeNameControls"];
    private static readonly string[] Routes = ["ProductionReader", "DomViaProductionReader", "DomViaCandidateReader", "LinqViaProductionReader", "LinqViaCandidateReader", "ProductionTextReader"];
    internal sealed record Profile(string Schema, string[] Flags, string[] Fields);
    internal static readonly Profile[] LegacyProfiles =
    [
        new("name-event-roundtrip-v1", [], []),
        new("name-event-roundtrip-v2", ["--dependency-paths"], ["DependencyPaths"]),
        new("name-event-roundtrip-v3", ["--dependency-paths", "--linq-paths"], ["DependencyPaths"]),
        new("name-event-roundtrip-v4", ["--dependency-paths", "--text-reader"], ["DependencyPaths"]),
        new("name-event-roundtrip-metadata-v1", ["--metadata-paths"], ["MetadataPaths"]),
        new("name-event-roundtrip-metadata-v2", ["--metadata-paths", "--root-metadata"], ["MetadataPaths", "RootMetadata"]),
        new("name-event-roundtrip-scalar-v1", ["--metadata-paths", "--root-metadata", "--scalar-roundtrip"], ["MetadataPaths", "RootMetadata", "ScalarRoundtrip"]),
        new("name-event-roundtrip-member-v1", ["--metadata-paths", "--member-roundtrip"], ["MetadataPaths", "MemberRoundtrip"]),
        new("name-event-roundtrip-production-output-v1", ["--production-output-reread"], ["ProductionOutputReread"]),
        new("name-event-roundtrip-production-output-v2", ["--production-output-reread", "--text-reader"], ["ProductionOutputReread", "ProductionOutputTextReader"]),
        new("name-event-roundtrip-utf8-writer-v1", ["--utf8-writer-roundtrip"], ["Utf8WriterRoundtrip"]),
        new("name-event-roundtrip-utf8-writer-v2", ["--utf8-writer-roundtrip", "--stream-writer"], ["Utf8WriterRoundtrip", "StreamWriterRoundtrip"])
    ];

    internal static JsonElement[] Authenticate(string repository, string archive, string pinsPath)
    {
        byte[] pins = ReadBounded(pinsPath, FileLimit), oracle = ReadBounded(Path.Combine(repository, "tools/XmlConformance/rules/original-name-events.json"), FileLimit);
        Assert.Equal(PinsHash, Hash(pins)); Assert.Equal(OracleHash, Hash(oracle));
        using var pinsDocument = JsonDocument.Parse(pins); using var oracleDocument = JsonDocument.Parse(oracle);
        var header = oracleDocument.RootElement;
        Expect(header, "Schema", "stx-original-name-event-projection-v1"); Expect(header, "ArchiveSha256", ArchiveHash); Expect(header, "PinsSha256", PinsHash);
        Expect(header, "OracleSha256", "a4600bafaffe7de45b32fb5eccbcffe03c24892a13d7056b93f422997dd83093"); Expect(header, "CaseCount", 313);
        Expect(header, "Cohorts", new Dictionary<string, int>(StringComparer.Ordinal) { ["dtd-element"] = 1, ["element"] = 3, ["entity-element"] = 2, ["prolog-pi-element"] = 7, ["subset-pi"] = 300 });
        var rows = header.GetProperty("Cases").EnumerateArray().Select(r => r.Clone()).ToArray(); var pinRows = pinsDocument.RootElement.GetProperty("Cases").EnumerateArray().ToArray();
        Assert.Equal(313, rows.Length); Assert.Equal(313, pinRows.Length);
        Assert.Equal(rows.Select(r => Get(r, "Id")).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal), rows.Select(r => Get(r, "Id")), StringComparer.Ordinal);
        Assert.Equal(313, rows.Select(r => Get(r, "Path")).Distinct(StringComparer.Ordinal).Count());
        Expect(header, "DuplicateByteIds", new[] { new[] { "ibm-valid-P85-ibm85n14.xml", "ibm-valid-P85-ibm85n15.xml" } });
        Equal(header.GetProperty("DuplicateByteIds"), JsonSerializer.SerializeToElement(rows.GroupBy(r => Get(r, "Sha256"), StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Select(r => Get(r, "Id")).ToArray()).ToArray()));
        Equal(header.GetProperty("Cohorts"), JsonSerializer.SerializeToElement(rows.GroupBy(r => Get(r, "Cohort"), StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal)));
        Assert.Equal(407, rows.Sum(r => r.GetProperty("ExpectedNameEvents").GetArrayLength())); Assert.Equal(1070, rows.Sum(r => r.GetProperty("Events").GetArrayLength()));
        Assert.Equal(351, rows.Sum(r => r.GetProperty("ObservedLocations").GetArrayLength())); Assert.Equal(23186, rows.Sum(r => r.GetProperty("WireLength").GetInt32()));
        Assert.Equal(23175, rows.Sum(r => r.GetProperty("ShippingWireLength").GetInt32()));
        Assert.Equal(new[] { "invalid-sa-140", "invalid-sa-141" }, rows.Where(r => !string.Equals(Get(r, "WireSha256"), Get(r, "ShippingWireSha256"), StringComparison.Ordinal)).Select(r => Get(r, "Id")), StringComparer.Ordinal);
        using var snapshot = new MatrixArchiveVerification(archive, ArchiveHash);
        foreach (var (row, pin) in rows.Zip(pinRows))
        {
            foreach (string field in new[] { "Id", "Path", "Sha256" }) Equal(pin.GetProperty(field), row.GetProperty(field));
            var entry = snapshot.GetFile("xmlconf/" + Get(row, "Path")); Assert.InRange(entry.Length, 0, FileLimit); Expect(row, "Length", entry.Length);
            using var stream = entry.Open(); byte[] raw = new byte[checked((int)entry.Length)]; stream.ReadExactly(raw); Assert.Equal(-1, stream.ReadByte());
            Assert.Equal(Get(row, "Sha256"), Hash(raw)); Assert.False(raw.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }));
            var projected = ProjectFiniteWire(Utf8.GetString(raw)); Expect(row, "Cohort", projected.Cohort); Expect(row, "WireLength", projected.Wire.Length); Expect(row, "WireSha256", Hash(projected.Wire));
        }
        return rows;
    }

    // Exact five original lexical templates from the old source-only self-test.
    // Operates on authenticated text (or the old metadata-only samples), never
    // submits XML to a parser or resolves anything outside the source string.
    internal static (string Cohort, byte[] Wire) ProjectFiniteWire(string text)
    {
        Match Full(string pattern, RegexOptions options = RegexOptions.None) => Regex.Match(text, "\\A" + pattern + "\\z", options | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        static string Pi(string target, string data) { data = data.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'); return "<?" + target + (data.Length == 0 ? "" : " " + data) + "?>"; }
        static (string, byte[]) Result(string cohort, string wire) => (cohort, Utf8.GetBytes(wire));
        var match = Full(@"<!DOCTYPE animal \[\r\n<!ELEMENT animal ANY>\r\n<\?([^\s<>?]+) ([^<>]*)\?>\r\n\]>\r\n<animal/>\r\n");
        if (match.Success) return Result("subset-pi", Pi(match.Groups[1].Value, match.Groups[2].Value) + "<animal/>");
        match = Full(@"<\?([^\s<>?]+) ([^<>]*)\?>\r\n<([^\s<>/]+)/>\r\n");
        if (match.Success) return Result("prolog-pi-element", Pi(match.Groups[1].Value, match.Groups[2].Value) + "<" + match.Groups[3].Value + "/>");
        match = Full("<!DOCTYPE doc \\[\\r\\n<!ENTITY e \"<([^<>]+)></\\1>\">\\r\\n\\]>\\r\\n<doc>&e;</doc>\\r\\n");
        if (match.Success)
        {
            string target = match.Groups[1].Value switch { "&#x309a;" => "\u309a", "X&#xe5c;" => "X\u0e5c", _ => throw new Xunit.Sdk.XunitException("Unknown finite replacement text") };
            return Result("entity-element", "<doc><" + target + "></" + target + "></doc>");
        }
        match = Full(@"<!--[^<>]*-->\n<([^\s<>/]+)/>\n\n?");
        if (match.Success) return Result("element", "<" + match.Groups[1].Value + "/>");
        match = Full(@"<!DOCTYPE LegalNameChar \[\n(.*?)\]>\n<!--[^<>]*-->\n<LegalNameChar>\t\n(.*?)</LegalNameChar>", RegexOptions.Singleline);
        Assert.True(match.Success, "Unrecognized finite source template");
        string declarations = match.Groups[1].Value; Assert.EndsWith("\n", declarations, StringComparison.Ordinal); string[] lines = declarations[..^1].Split('\n');
        Assert.Equal("<!ELEMENT LegalNameChar ANY>", lines[0]); var names = new List<string>();
        foreach (string line in lines.Skip(1))
        {
            var declaration = Regex.Match(line, @"\A<!ELEMENT (?<name>LegalNameChar[^\s<>]*) ANY>\z", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(1)); Assert.True(declaration.Success); names.Add(declaration.Groups["name"].Value);
        }
        Assert.Equal(string.Concat(names.Select(n => "\t<" + n + "/>\n")), match.Groups[2].Value);
        return Result("dtd-element", "<LegalNameChar>\t\n" + match.Groups[2].Value + "</LegalNameChar>");
    }

    internal static void VerifyPublic(JsonElement report, JsonElement[] oracle) => Verify(report, oracle, PublicSchema);

    internal const string CurrentRouting = "consolidated-core-reader-source-v2";
    internal const string LegacyRouting = "historical-native-reader-source-v1";

    internal static void Verify(JsonElement report, JsonElement[] oracle, string schema)
    {
        Expect(report, "Schema", schema); CheckHeader(report, live: true);
        CheckRows(report, oracle, schema, owned: true, CurrentRouting);
    }

    // Archive verification is metadata-only. Validate the report header before
    // opening the archive; never compare an archived identity to current PEs.
    internal static void BindArchived(JsonElement report, Func<JsonElement[]> authenticate)
    {
        var (owned, routing) = CheckHeader(report, live: false);
        CheckRows(report, authenticate(), Get(report, "Schema"), owned, routing);
    }

    private static (bool Owned, string? Routing) CheckHeader(JsonElement report, bool live)
    {
        var provenance = CheckProvenance(report, live);
        string schema = Get(report, "Schema"); Assert.True(string.Equals(schema, PublicSchema, StringComparison.Ordinal) || LegacyProfiles.Any(p => string.Equals(p.Schema, schema, StringComparison.Ordinal)));
        Expect(report, "ArchiveSha256", ArchiveHash); Expect(report, "PinsSha256", PinsHash);
        Assert.Equal(JsonValueKind.Array, report.GetProperty("Results").ValueKind); Assert.Equal(313, report.GetProperty("Results").GetArrayLength());
        return provenance;
    }

    private static void CheckRows(JsonElement report, JsonElement[] oracle, string schema, bool owned, string? routing)
    {
        var results = report.GetProperty("Results").EnumerateArray().ToArray(); Assert.Equal(oracle.Length, results.Length);
        foreach (var (row, expected) in results.Zip(oracle)) VerifyRow(row, expected, schema, owned, routing);
    }

    internal static (bool Owned, string? Routing) CheckProvenance(JsonElement report, bool live = true)
    {
        bool owned = report.TryGetProperty("OwnedExceptionType", out _);
        if (owned) Expect(report, "OwnedExceptionType", "System.Text.Xml.XmlProcessingException");
        string? routing = ReaderRoutingAudit.Marked(report, "HistoricalReaderProvenance", live);
        if (routing is null) return (owned, null);
        Assert.True(owned);
        var historical = report.GetProperty("HistoricalReaderProvenance"); Fields(historical, "ReaderBackend", "Identity", "LegacyLogicalKeys");
        Expect(historical, "ReaderBackend", "nonshipping-historical-native-reader");
        Expect(historical, "LegacyLogicalKeys", "When present: ProductionReader/ProductionTextReader and Dom/LinqViaProductionReader in non-public schemas, ProductionOutputReread/ProductionOutputTextReader in non-public schemas; Utf8WriterRoundtrip.ProductionOutputReread in every schema; NativeControls and NativeOutputReread in public schema. These are historical nonshipping controls, not shipping factories. ViaCandidateReader stays experimental in every schema.");
        var identity = historical.GetProperty("Identity"); string runtime = live ? RuntimeInformation.FrameworkDescription : Get(identity.GetProperty("Runtime"), "Framework"); Assert.False(string.IsNullOrEmpty(runtime));
        CheckIdentity(identity, "production", runtime, "historical", live);
        return (owned, routing);
    }

    internal static void VerifyPublicRow(JsonElement actual, JsonElement oracle) => VerifyRow(actual, oracle, PublicSchema);

    internal static void VerifyRow(JsonElement actual, JsonElement oracle, string schema, bool owned = true, string? routing = CurrentRouting)
    {
        bool current = string.Equals(schema, PublicSchema, StringComparison.Ordinal);
        string[] fields = current ? PublicFields : Assert.Single(LegacyProfiles, p => string.Equals(p.Schema, schema, StringComparison.Ordinal)).Fields;
        Fields(actual, ["Id", "Path", "InputSha256", "Status", "Detail", "ObservedLocations", "SourceEvents", "OutputEvents", "OutputSha256", "OutputBase64", .. fields]);
        Expect(actual, "Id", Get(oracle, "Id")); Expect(actual, "Path", Get(oracle, "Path")); Expect(actual, "InputSha256", Get(oracle, "Sha256"));
        Expect(actual, "Status", "pass"); Assert.NotEmpty(oracle.GetProperty("ObservedLocations").EnumerateArray());
        Equal(oracle.GetProperty("ObservedLocations"), actual.GetProperty("ObservedLocations"));
        var events = oracle.GetProperty("Events"); Equal(events, actual.GetProperty("SourceEvents")); Equal(events, actual.GetProperty("OutputEvents"));
        VerifyWire(actual, Get(oracle, "WireSha256"), oracle.GetProperty("WireLength").GetInt32());
        var root = Assert.Single(events.EnumerateArray(), e => string.Equals(Get(e, "Kind"), "element", StringComparison.Ordinal) && e.GetProperty("Depth").GetInt32() == 0);
        if (fields.Contains("DependencyPaths")) Dependencies(actual.GetProperty("DependencyPaths"), root, schema, owned, routing);
        var members = events.EnumerateArray().Where(e => string.Equals(Get(e, "Kind"), "element", StringComparison.Ordinal)).Select(e => (Kind: Get(e, "Kind"), LocalName: Get(e, "LocalName"), Namespace: Get(e, "Namespace"))).Distinct().ToArray();
        foreach (string field in new[] { "MetadataPaths", "MemberRoundtrip" })
        {
            if (!fields.Contains(field)) continue;
            Assert.Equal(JsonValueKind.Array, actual.GetProperty(field).ValueKind);
            var observations = actual.GetProperty(field).EnumerateArray().ToArray();
            Assert.Equal(members, observations.Select(o => (Get(o, "Kind"), Get(o, "LocalName"), Get(o, "NamespaceUri"))));
            foreach (var observation in observations)
            {
                if (string.Equals(field, "MetadataPaths", StringComparison.Ordinal)) Metadata(observation, requireAccepted: current, owned);
                else Scalar(observation.GetProperty("Roundtrip"), Get(observation, "LocalName"), Get(observation, "NamespaceUri"), member: true, current, owned);
            }
        }
        string name = Get(root, "LocalName"), ns = Get(root, "Namespace");
        if (fields.Contains("RootMetadata"))
        {
            var rootMetadata = actual.GetProperty("RootMetadata");
            Expect(rootMetadata, "InputLocalName", name); Expect(rootMetadata, "InputNamespaceUri", ns); Metadata(rootMetadata, current, owned);
            if (string.Equals(Get(rootMetadata, "Classification"), "accepted", StringComparison.Ordinal)) { Expect(rootMetadata, "ObservedLocalName", name); Expect(rootMetadata, "ObservedNamespaceUri", ns); }
            else Null(rootMetadata, "ObservedLocalName", "ObservedNamespaceUri");
        }
        if (fields.Contains("ScalarRoundtrip")) Scalar(actual.GetProperty("ScalarRoundtrip"), name, ns, member: false, current, owned);
        foreach (string field in new[] { "ProductionOutputReread", "ProductionOutputTextReader", "NativeOutputReread" })
            if (fields.Contains(field)) Production(actual.GetProperty(field), oracle, requireMatched: current && !string.Equals(field, "NativeOutputReread", StringComparison.Ordinal));
        if (fields.Contains("ProductionOutputTextReader")) Expect(actual.GetProperty("ProductionOutputTextReader"), "Classification", Get(actual.GetProperty("ProductionOutputReread"), "Classification"));
        if (fields.Contains("Utf8WriterRoundtrip")) Shipping(actual, oracle, fields.Contains("StreamWriterRoundtrip"));
        if (!current) return;
        var names = events.EnumerateArray().Where(e => Get(e, "Kind") is "PI" or "element" or "attribute").Select(e => (Get(e, "Kind"), Get(e, "Name"))).Distinct();
        var controls = actual.GetProperty("NativeNameControls").EnumerateArray().ToArray(); Assert.Equal(names, controls.Select(c => (Get(c, "Kind"), Get(c, "Name"))));
        var rejected = oracle.GetProperty("ObservedLocations").EnumerateArray().Select(w => Get(w, "Name")).ToHashSet(StringComparer.Ordinal);
        foreach (var control in controls)
        {
            string target = Get(control, "Name"); bool nativeRejected = rejected.Contains(target);
            Expect(control, "XmlConvertRejected", nativeRejected); var writer = control.GetProperty("Writer");
            Expect(writer, "Kind", Get(control, "Kind")); Expect(writer, "LocalName", target); Expect(writer, "NamespaceUri", "");
            Metadata(writer, requireAccepted: !nativeRejected, owned: false); Assert.Equal(!nativeRejected, string.Equals(Get(writer, "Classification"), "accepted", StringComparison.Ordinal));
        }
    }

    internal static void VerifyWire(JsonElement actual, string digest, int length)
    {
        Expect(actual, "OutputSha256", digest); byte[] wire = Decode(actual.GetProperty("OutputBase64"), WireLimit);
        Assert.Equal(length, wire.Length); Assert.Equal(digest, Hash(wire));
    }

    internal static byte[] Decode(JsonElement value, int limit)
    {
        Assert.Equal(JsonValueKind.String, value.ValueKind); string encoded = value.GetString()!; Assert.InRange(encoded.Length, 0, 4 * ((limit + 2) / 3));
        byte[] bytes = Convert.FromBase64String(encoded); Assert.Equal(encoded, Convert.ToBase64String(bytes)); Assert.InRange(bytes.Length, 0, limit); _ = Utf8.GetCharCount(bytes); return bytes;
    }

    internal static void Metadata(JsonElement value, bool requireAccepted, bool owned)
    {
        string classification = Get(value, "Classification");
        if (requireAccepted) Assert.Equal("accepted", classification);
        if (string.Equals(classification, "accepted", StringComparison.Ordinal)) Null(value, "ExceptionType", "Detail");
        else Rejection(value, owned);
    }

    internal static void Rejection(JsonElement value, bool owned)
    {
        string classification = Get(value, "Classification"); Assert.Contains(classification, new[] { "xml-exception-rejection", "argument-exception-rejection" }, StringComparer.Ordinal);
        Expect(value, "ExceptionType", string.Equals(classification, "argument-exception-rejection", StringComparison.Ordinal) ? "System.ArgumentException" : owned ? "System.Text.Xml.XmlProcessingException" : "System.Xml.XmlException");
        Assert.InRange(Get(value, "Detail").Length, 1, 512);
    }

    internal static void Scalar(JsonElement actual, string name, string ns, bool member, bool current, bool owned = true)
    {
        if (current) Expect(actual, "Classification", "matched");
        if (!string.Equals(Get(actual, "Classification"), "matched", StringComparison.Ordinal))
        {
            Rejection(actual, owned); Expect(actual, "Stage", member ? "construct-member" : "construct-metadata"); Null(actual, "WireLength", "WireSha256");
            Expect(actual, "WireReachedEof", false); Expect(actual, "ValueMatched", false); Expect(actual, "WireClassification", "not-reached"); Expect(actual, "DeserializeClassification", "not-reached"); return;
        }
        Expect(actual, "Stage", "complete"); Expect(actual, "WireReachedEof", true); Expect(actual, "ValueMatched", true);
        Expect(actual, "WireClassification", "matched"); Expect(actual, "DeserializeClassification", "matched"); Null(actual, "ExceptionType", "Detail");
        Assert.Empty(ns);
        // Independent finite output-only literal sentinel used by the old audit.
        string text = "<" + name + ">scalar &lt;&amp;&gt; \"quoted\" 'apostrophe' — Ω</" + name + ">";
        byte[] expected = Utf8.GetBytes(member ? "<probe>" + text + "</probe>" : text);
        Assert.InRange(expected.Length, 1, 65536); Expect(actual, "WireLength", expected.Length); Expect(actual, "WireSha256", Hash(expected));
        if (current) Assert.Equal(expected, Decode(actual.GetProperty("WireBase64"), 65536));
    }

    internal static void Production(JsonElement actual, JsonElement oracle, bool requireMatched, bool shipping = false)
    {
        Expect(actual, "OutputSha256", Get(oracle, shipping ? "ShippingWireSha256" : "WireSha256")); var expected = oracle.GetProperty("Events").EnumerateArray().ToArray();
        var observed = actual.GetProperty("ObservedEvents").EnumerateArray().ToArray(); Assert.InRange(observed.Length, 0, expected.Length);
        Expect(actual, "ObservedEventCount", observed.Length); Equal(JsonSerializer.SerializeToElement(expected.Take(observed.Length).ToArray()), actual.GetProperty("ObservedEvents"));
        var boundaries = oracle.GetProperty(shipping ? "ShippingCaptureBoundaries" : "CaptureBoundaries").EnumerateArray().Select(b => b.GetInt32()).ToArray(); int captures = Array.IndexOf(boundaries, observed.Length); Assert.True(captures >= 0);
        int reads = actual.GetProperty("SuccessfulReads").GetInt32(); Assert.InRange(reads, 0, WireLimit);
        string classification = Get(actual, "Classification"); if (requireMatched) Assert.Equal("matched", classification);
        if (string.Equals(classification, "matched", StringComparison.Ordinal))
        {
            Assert.Equal(boundaries.Length - 1, reads); Expect(actual, "ReachedEof", true); Assert.Equal(expected.Length, observed.Length); Expect(actual, "Stage", "compare"); Null(actual, "ExceptionType", "Detail");
        }
        else
        {
            Assert.Equal("xml-exception-rejection", classification); Expect(actual, "ReachedEof", false); Expect(actual, "ExceptionType", "System.Xml.XmlException"); Assert.InRange(Get(actual, "Detail").Length, 1, 512);
            string stage = Get(actual, "Stage"); Assert.True(stage switch { "create-reader" => reads == 0 && captures == 0, "read" => reads == captures, "capture" => reads == captures + 1 && reads < boundaries.Length, _ => false });
        }
    }

    internal static void Shipping(JsonElement actual, JsonElement oracle, bool stream)
    {
        var writer = actual.GetProperty("Utf8WriterRoundtrip"); string digest = Get(oracle, "ShippingWireSha256"); int length = oracle.GetProperty("ShippingWireLength").GetInt32();
        int events = oracle.GetProperty("Events").GetArrayLength();
        Expect(writer, "Classification", "matched"); Expect(writer, "Stage", "candidate-compare"); Expect(writer, "CandidateReachedEof", true); Expect(writer, "CandidateEventCount", events);
        Null(writer, "ExceptionType", "Detail"); Expect(writer, "BytesWritten", length); Expect(writer, "WrittenCount", length); Expect(writer, "OutputSha256", digest);
        Production(writer.GetProperty("ProductionOutputReread"), oracle, requireMatched: false, shipping: true);
        if (!stream) return;
        var streamed = actual.GetProperty("StreamWriterRoundtrip"); Expect(streamed, "Classification", "matched"); Expect(streamed, "Stage", "compare-bytes");
        Expect(streamed, "Completed", true); Expect(streamed, "Flushed", true); Expect(streamed, "ExactBytesEqual", true); Null(streamed, "ExceptionType", "Detail");
        foreach (string key in new[] { "BytesWritten", "CompletedWriteBytes", "ActualLength" }) Expect(streamed, key, length);
        foreach (string key in new[] { "WrittenEventCount", "SourceEventCount" }) Expect(streamed, key, events);
        Expect(streamed, "OutputSha256", digest);
    }

    internal static void Dependencies(JsonElement actual, JsonElement root, string schema, bool owned = true, string? routing = CurrentRouting)
    {
        bool current = string.Equals(schema, PublicSchema, StringComparison.Ordinal);
        string[] routes = schema switch { PublicSchema => Routes, "name-event-roundtrip-v3" => Routes[..5], "name-event-roundtrip-v4" => [.. Routes[..3], Routes[5]], "name-event-roundtrip-v2" => Routes[..3], _ => throw new ArgumentOutOfRangeException(nameof(schema)) };
        CheckRoutes(actual, root, routes, current, owned, routing);
    }

    private static void CheckRoutes(JsonElement actual, JsonElement root, string[] routes, bool current, bool owned, string? routing)
    {
        Fields(actual, current ? [.. routes, "NativeControls"] : routes);
        if (current) CheckRoutes(actual.GetProperty("NativeControls"), root, routes, false, false, routing);
        foreach (string route in routes)
        {
            var value = actual.GetProperty(route); string classification = Get(value, "Classification"); var observed = value.GetProperty("Root"); bool linq = route.StartsWith("Linq", StringComparison.Ordinal);
            bool direct = route is "ProductionReader" or "ProductionTextReader";
            if (current && direct) Assert.Equal("accepted", classification);
            if (observed.ValueKind != JsonValueKind.Null)
            {
                Fields(observed, "Name", "LocalName", "Prefix", "NamespaceUri"); Expect(observed, "Name", linq ? null : Get(root, "Name")); Expect(observed, "Prefix", linq ? null : Get(root, "Prefix"));
                Expect(observed, "LocalName", Get(root, "LocalName")); Expect(observed, "NamespaceUri", Get(root, "Namespace"));
            }
            if (string.Equals(classification, "accepted", StringComparison.Ordinal))
            {
                Expect(value, "ReaderEOF", true); Assert.Equal(JsonValueKind.Object, observed.ValueKind); Expect(value, "Stage", direct ? "read-production-reader" : "read-after-root-subtree"); Null(value, "Exception", "PolicyReason");
            }
            else
            {
                Assert.Contains(classification, new[] { "rejected", "policy-excluded" }, StringComparer.Ordinal);
                Assert.Contains(value.GetProperty("ReaderEOF").ValueKind, new[] { JsonValueKind.Null, JsonValueKind.True, JsonValueKind.False });
                var error = value.GetProperty("Exception"); Nonempty(error, "Type"); Assert.InRange(Get(error, "Message").Length, 1, 1024);
                Assert.Contains(Get(value, "Stage"), new[] { "create-reader", "read-to-document-element", "load-root-subtree-dom-pipeline", "load-root-subtree-linq-pipeline", "read-after-root-subtree", "read-production-reader" }, StringComparer.Ordinal);
                if (string.Equals(classification, "rejected", StringComparison.Ordinal))
                {
                    string raw = string.Equals(routing, CurrentRouting, StringComparison.Ordinal) ? "System.Text.Xml.Internal.Reader.ParserFailure" : "System.Text.Xml.Experimental.Reader.ParserFailure";
                    string[] types = current && owned && direct ? ["System.Text.Xml.XmlProcessingException"] : current && owned && route.Contains("ViaProductionReader", StringComparison.Ordinal) ? ["System.Text.Xml.XmlProcessingException", "System.Xml.XmlException"] : ["System.Xml.XmlException", raw];
                    Assert.Contains(Get(error, "Type"), types, StringComparer.Ordinal); Null(value, "PolicyReason");
                }
                else Assert.Contains(Get(value, "PolicyReason"), new[] { "external-resource-policy", "resource-limit-policy", "unsupported-profile-policy" }, StringComparer.Ordinal);
                foreach (string coordinate in new[] { "Line", "Column" }) if (error.GetProperty(coordinate).ValueKind != JsonValueKind.Null) Assert.True(error.GetProperty(coordinate).GetInt32() > 0);
            }
        }
        if (!routes.Contains("ProductionTextReader")) return;
        var stream = actual.GetProperty("ProductionReader"); var text = actual.GetProperty("ProductionTextReader"); Expect(text, "Classification", Get(stream, "Classification"));
        if (string.Equals(Get(stream, "Classification"), "policy-excluded", StringComparison.Ordinal)) Equal(stream.GetProperty("PolicyReason"), text.GetProperty("PolicyReason"));
    }
}

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;
using static SystemTextXml.Tests.CorpusEditionAuditTests;
using static SystemTextXml.Tests.ProductionDtdCorpusAudit;
using static SystemTextXml.Tests.NameEventCorpusAudit;

namespace SystemTextXml.Tests;

// Metadata-only contracts from the former verifier/selftests. None of the
// changed observations or output payload claims is delivered to an XML reader.
public sealed class NameEventAuditContractTests(ITestOutputHelper output)
{
    private static readonly string[] Schemas = [PublicSchema, .. LegacyProfiles.Select(p => p.Schema)];
    private const string NameKeys = "When present: ProductionReader/ProductionTextReader and Dom/LinqViaProductionReader in non-public schemas, ProductionOutputReread/ProductionOutputTextReader in non-public schemas; Utf8WriterRoundtrip.ProductionOutputReread in every schema; NativeControls and NativeOutputReread in public schema. These are historical nonshipping controls, not shipping factories. ViaCandidateReader stays experimental in every schema.";
    private sealed class ArchivePhase : Exception { }

    [Fact, Trait("Category", "Corpus")]
    public void Historical_name_report_headers_and_constructor_observations_preserve_generation_boundaries()
    {
        foreach (string schema in Schemas)
        foreach (string? routing in new string?[] { null, LegacyRouting, CurrentRouting })
        {
            var report = Header(schema, routing); int calls = 0;
            JsonElement[] Archive() { calls++; throw new ArchivePhase(); }
            Assert.Throws<ArchivePhase>(() => BindArchived(Element(report), Archive)); Assert.Equal(1, calls);
            void Refuse(Action<JsonNode> mutate)
            {
                var changed = report.DeepClone(); mutate(changed); int before = calls;
                Reject(() => BindArchived(Element(changed), Archive)); Assert.Equal(before, calls);
            }
            foreach (string? wrong in new string?[] { null, "System.Xml.XmlException", "OtherException" }) Refuse(r => r["OwnedExceptionType"] = wrong);
            Refuse(r => r["ArchiveSha256"] = new string('0', 64)); Refuse(r => r["PinsSha256"] = new string('0', 64));
            Refuse(r => r["Schema"] = "other"); Refuse(r => r["Results"] = new JsonArray());
            Refuse(r => r["ReaderBackend"] = "owned-core-reader"); Refuse(r => r["EngineLabelSemantics"] = "misleading");
            if (routing is null) { Refuse(r => r["HistoricalReaderProvenance"] = new JsonObject()); continue; }
            Refuse(r => r["HistoricalReaderProvenance"]!["ReaderBackend"] = "owned-core-reader");
            Refuse(r => r["HistoricalReaderProvenance"]!["LegacyLogicalKeys"] = "other routes");
            Refuse(r => r["HistoricalReaderProvenance"]!["Identity"]!["VerifiedSourceBinaryProvenance"] = true);
            foreach (string route in new[] { "owned", "event", "decoded" }) Refuse(r =>
            {
                var identity = r["HistoricalReaderProvenance"]!["Identity"]!;
                // Exact nonhistorical component roles/engine cannot be substituted
                // for the historical guard, native parser and Core components.
                identity["Engine"] = string.Equals(route, "decoded", StringComparison.Ordinal) ? "decoded" : "production";
                identity["Components"] = Node(new[] { new { Role = string.Equals(route, "event", StringComparison.Ordinal) ? "production-public-event-reader" : string.Equals(route, "decoded", StringComparison.Ordinal) ? "decoded-experimental" : "production-public-candidate-reader", Name = "System.Text.Xml" }, new { Role = "System.Xml-support-not-production-parser", Name = "System.Private.Xml" } });
            });
            Refuse(r => r["HistoricalReaderProvenance"]!["Identity"]!["Components"]![0]!["Sha256"] = new string('a', 64));
        }
        foreach (bool owned in new[] { false, true })
        {
            string type = owned ? "System.Text.Xml.XmlProcessingException" : "System.Xml.XmlException";
            var value = Node(new { Classification = "xml-exception-rejection", ExceptionType = type, Detail = "ordinary diagnostic" }); Metadata(Element(value), false, owned);
            foreach (string wrong in new[] { "OtherException", "System.ArgumentException", owned ? "System.Xml.XmlException" : "System.Text.Xml.XmlProcessingException" })
            { var changed = value.DeepClone(); changed["ExceptionType"] = wrong; Reject(() => Metadata(Element(changed), false, owned)); }
            value["Classification"] = "argument-exception-rejection"; value["ExceptionType"] = "System.ArgumentException"; Rejection(Element(value), owned);
            foreach (bool member in new[] { false, true })
            {
                var rejected = Node(new { Classification = "argument-exception-rejection", Stage = member ? "construct-member" : "construct-metadata", WireLength = (int?)null, WireSha256 = (string?)null,
                    WireReachedEof = false, ValueMatched = false, WireClassification = "not-reached", DeserializeClassification = "not-reached", ExceptionType = "System.ArgumentException", Detail = "constructor observation" });
                Scalar(Element(rejected), "root", "", member, false, owned);
                foreach (var (key, wrong) in new (string, object)[] { ("Stage", "serialize"), ("WireLength", 10), ("ExceptionType", "System.ArgumentNullException"), ("ValueMatched", true) })
                { var changed = rejected.DeepClone(); changed[key] = Node(wrong); Reject(() => Scalar(Element(changed), "root", "", member, false, owned)); }
                Reject(() => Scalar(Element(rejected), "root", "", member, true, owned));
            }
        }
        // Exact five samples of the former source-only --self-test. They are
        // string arithmetic inputs to the finite oracle, not parser workloads.
        foreach (var (cohort, source, literal) in new[]
        {
            ("subset-pi", "<!DOCTYPE animal [\r\n<!ELEMENT animal ANY>\r\n<?\u037f data\r\nnext?>\r\n]>\r\n<animal/>\r\n", "<?\u037f data\nnext?><animal/>"),
            ("prolog-pi-element", "<?\u037f ?>\r\n<\u037f/>\r\n", "<?\u037f?><\u037f/>"),
            ("entity-element", "<!DOCTYPE doc [\r\n<!ENTITY e \"<&#x309a;></&#x309a;>\">\r\n]>\r\n<doc>&e;</doc>\r\n", "<doc><\u309a></\u309a></doc>"),
            ("element", "<!--control-->\n<\u037f/>\n", "<\u037f/>"),
            ("dtd-element", "<!DOCTYPE LegalNameChar [\n<!ELEMENT LegalNameChar ANY>\n<!ELEMENT LegalNameCharA ANY>\n]>\n<!--control-->\n<LegalNameChar>\t\n\t<LegalNameCharA/>\n</LegalNameChar>", "<LegalNameChar>\t\n\t<LegalNameCharA/>\n</LegalNameChar>")
        })
        {
            var projected = ProjectFiniteWire(source); byte[] expected = Encoding.UTF8.GetBytes(literal); Assert.Equal(cohort, projected.Cohort); Assert.Equal(expected, projected.Wire);
            CheckWireClaims(expected);
        }
        var marker = Header(PublicSchema, null); marker["OwnedExceptionType"] = "System.Text.Xml.XmlProcessingException";
        Assert.Equal((true, (string?)null), CheckProvenance(Element(marker), live: false));
        marker.Remove("OwnedExceptionType"); Assert.Equal((false, (string?)null), CheckProvenance(Element(marker), live: false));
        // Real archived report metadata is optional, never claimed present by
        // the reconstructed header controls above.
        string? archived = Environment.GetEnvironmentVariable("STX_XML_TEST_NAME_EVENT_REPORT_ROOT");
        if (archived is null) { output.WriteLine("Archived reports not supplied; metadata-only controls, no historical execution authentication."); return; }
        Assert.True(Path.IsPathFullyQualified(archived), "STX_XML_TEST_NAME_EVENT_REPORT_ROOT must be absolute");
        string repository = CorpusRepository.Root; var oracle = new Lazy<JsonElement[]>(() => Authenticate(repository, CorpusRepository.ArchivePath, Path.Combine(repository, "tools/XmlConformance/overlays/candidate-name-corpus-pins.json")));
        string[] files = ["public-v1", "v1", "dependency-v2", "dependency-v3-linq", "dependency-v4-text", "metadata-v1", "metadata-v2-root", "scalar-v1", "member-v1", "production-output-v1", "production-output-v2-text", "utf8-writer-v1", "utf8-writer-v2-stream"];
        foreach (var (file, schema) in files.Zip(Schemas))
        {
            string path = Path.Combine(archived, file + ".json"); using var report = ReadReport(path, ReportLimit); Expect(report.RootElement, "Schema", schema);
            BindArchived(report.RootElement, () => oracle.Value);
            output.WriteLine($"Archived metadata verified {file}.json {Hash(ReadBounded(path, ReportLimit))}, no historical execution authentication.");
        }
    }

    private static JsonObject Header(string schema, string? routing)
    {
        var header = (JsonObject)DiagnosticAuditContractTests.Routing(routing);
        header.Remove("Runtime");
        if (routing is not null)
        {
            var historical = header["HistoricalReaderProvenance"]!.AsObject(); historical.Remove("LegacyEngineKey"); historical.Remove("Scope"); historical.Add("LegacyLogicalKeys", NameKeys);
        }
        header["Schema"] = schema; header["ArchiveSha256"] = ArchiveHash; header["PinsSha256"] = PinsHash;
        header["Results"] = new JsonArray(Enumerable.Range(0, 313).Select(_ => (JsonNode?)new JsonObject()).ToArray()); return header;
    }

    // Reuse real current report rows already generated by each corpus profile;
    // run every old metadata mutation family without repeating parser work.
    internal static void CheckCurrentReport(JsonElement report, JsonElement[] oracle)
    {
        string schema = Get(report, "Schema"); var rows = report.GetProperty("Results").EnumerateArray().ToArray(); bool current = string.Equals(schema, PublicSchema, StringComparison.Ordinal);
        string[] fields = current ? ["DependencyPaths", "MetadataPaths", "RootMetadata", "ScalarRoundtrip", "MemberRoundtrip", "ProductionOutputReread", "ProductionOutputTextReader", "NativeOutputReread", "NativeNameControls"] : Assert.Single(LegacyProfiles, p => string.Equals(p.Schema, schema, StringComparison.Ordinal)).Fields;
        void Refuse(Action<JsonNode> mutate, int i = 0)
        { var changed = Parse(rows[i]); mutate(changed); Reject(() => VerifyRow(Element(changed), oracle[i], schema)); }
        foreach (string field in fields) Refuse(r => r.AsObject().Remove(field));
        Refuse(r => r[fields.Contains("StreamWriterRoundtrip") ? "RootMetadata" : "StreamWriterRoundtrip"] = null);
        foreach (int mode in new[] { 0, 1, 2 })
        {
            var row = Parse(rows[0]); var expected = Parse(oracle[0]); var events = expected["Events"]!.AsArray();
            var roots = events.Where(e => string.Equals((string?)e!["Kind"], "element", StringComparison.Ordinal) && (int)e["Depth"]! == 0).ToArray(); Assert.Single(roots);
            if (mode == 0) events.Clear(); else if (mode == 1) roots[0]!["Depth"] = 1; else events.Add(roots[0]!.DeepClone());
            row["SourceEvents"] = events.DeepClone(); row["OutputEvents"] = events.DeepClone(); Reject(() => VerifyRow(Element(row), Element(expected), schema));
        }
        if (fields.Contains("RootMetadata"))
        {
            Refuse(r => r["RootMetadata"]!["ObservedNamespaceUri"] = "other"); Refuse(r => r["RootMetadata"]!["InputLocalName"] = "other");
        }
        foreach (string field in new[] { "MetadataPaths", "MemberRoundtrip" }.Where(fields.Contains))
        {
            Refuse(r => r[field]![0]!["LocalName"] = "other"); Refuse(r => r[field] = new JsonArray());
            Refuse(r => r[field]!.AsArray().Add(r[field]![0]!.DeepClone())); Refuse(r => r[field] = r[field]![0]!.DeepClone());
        }
        if (fields.Contains("DependencyPaths")) CheckDependencies(rows, oracle, schema, Refuse);
        if (current)
        {
            foreach (string field in new[] { "ScalarRoundtrip", "MemberRoundtrip" })
            foreach (object value in new object[] { "", "d3Jvbmc=", 1 }) Refuse(r => (string.Equals(field, "ScalarRoundtrip", StringComparison.Ordinal) ? r[field] : r[field]![0]!["Roundtrip"])!["WireBase64"] = Node(value));
            Refuse(r => r["DependencyPaths"]!["NativeControls"]!["NativeControls"] = new JsonObject());
            Refuse(r => r["DependencyPaths"]!["ProductionReader"]!["Classification"] = "rejected");
            Refuse(r => r["NativeNameControls"]![0]!["Writer"]!["LocalName"] = "other");
            Refuse(r => r["NativeOutputReread"]!["OutputSha256"] = new string('b', 64));
            // Existing immutable real rows cover modern names and unmodified native
            // controls. Choose a native positive and a native negative independently.
            int positive = Array.FindIndex(rows, r => r.GetProperty("NativeNameControls").EnumerateArray().Any(c => !c.GetProperty("XmlConvertRejected").GetBoolean())); Assert.True(positive >= 0);
            Refuse(r => r["NativeNameControls"]!.AsArray().First(c => !(bool)c!["XmlConvertRejected"]!)!["XmlConvertRejected"] = true, positive);
        }
        if (fields.Contains("StreamWriterRoundtrip"))
        {
            foreach (var (key, value) in new (string, object)[] { ("Classification", "partial"), ("Flushed", false), ("Completed", false), ("BytesWritten", 0), ("CompletedWriteBytes", true), ("ActualLength", 0), ("SourceEventCount", 0), ("WrittenEventCount", 0), ("OutputSha256", new string('b', 64)), ("ExactBytesEqual", false) })
                Refuse(r => r["StreamWriterRoundtrip"]![key] = Node(value));
            Refuse(r => r["Utf8WriterRoundtrip"]!["CandidateReachedEof"] = false);
        }
        if (string.Equals(schema, "name-event-roundtrip-v1", StringComparison.Ordinal)) CheckWireControls(rows, oracle);
        if (string.Equals(schema, "name-event-roundtrip-production-output-v1", StringComparison.Ordinal)) CheckPartialNative(rows, oracle);
    }

    private static void CheckDependencies(JsonElement[] rows, JsonElement[] oracle, string schema, Action<Action<JsonNode>, int> refuse)
    {
        var root = Assert.Single(oracle[0].GetProperty("Events").EnumerateArray(), e => string.Equals(Get(e, "Kind"), "element", StringComparison.Ordinal) && e.GetProperty("Depth").GetInt32() == 0);
        var paths = Parse(rows[0].GetProperty("DependencyPaths"));
        if (string.Equals(schema, "name-event-roundtrip-v3", StringComparison.Ordinal))
        {
            foreach (string? routing in new string?[] { null, LegacyRouting, CurrentRouting })
            {
                string raw = string.Equals(routing, CurrentRouting, StringComparison.Ordinal) ? "System.Text.Xml.Internal.Reader.ParserFailure" : "System.Text.Xml.Experimental.Reader.ParserFailure";
                var changed = paths.DeepClone(); ChangeRoute(changed["DomViaCandidateReader"]!, raw, "load-root-subtree-dom-pipeline");
                Dependencies(Element(changed), root, schema, routing: routing);
                changed["DomViaCandidateReader"]!["Exception"]!["Type"] = string.Equals(routing, CurrentRouting, StringComparison.Ordinal) ? "System.Text.Xml.Experimental.Reader.ParserFailure" : "System.Text.Xml.Internal.Reader.ParserFailure";
                Reject(() => Dependencies(Element(changed), root, schema, routing: routing));
            }
            int accepted = Array.FindIndex(rows, r => string.Equals(Get(r.GetProperty("DependencyPaths").GetProperty("LinqViaCandidateReader"), "Classification"), "accepted", StringComparison.Ordinal)); Assert.True(accepted >= 0);
            refuse(r => r["DependencyPaths"]!["LinqViaCandidateReader"]!["Root"]!["Name"] = "other", accepted);
        }
        if (string.Equals(schema, "name-event-roundtrip-v4", StringComparison.Ordinal))
        {
            // The candidate DOM route has an actual accepted root; the native
            // direct routes are actual rejects. Test accepted-root and EOF
            // metadata using the observed candidate root, without execution.
            refuse(r => r["DependencyPaths"]!["UnexpectedReader"] = r["DependencyPaths"]!["ProductionReader"]!.DeepClone(), 0);
            refuse(r => r["DependencyPaths"]!.AsObject().Remove("ProductionTextReader"), 0);
            foreach (var (key, value) in new[] { ("Name", "other"), ("LocalName", "other"), ("Prefix", "p"), ("NamespaceUri", "urn:other") })
                refuse(r => r["DependencyPaths"]!["DomViaCandidateReader"]!["Root"]![key] = value, 0);
            refuse(r => r["DependencyPaths"]!["DomViaCandidateReader"]!["Root"]!["Unexpected"] = "", 0);
            refuse(r => r["DependencyPaths"]!["DomViaCandidateReader"]!["Root"]!.AsObject().Remove("Prefix"), 0);
            var accepted = paths["DomViaCandidateReader"]!.DeepClone(); accepted["Stage"] = "read-production-reader";
            var pair = paths.DeepClone(); pair["ProductionReader"] = accepted.DeepClone(); pair["ProductionTextReader"] = accepted.DeepClone(); Dependencies(Element(pair), root, schema);
            foreach (var (key, value) in new (string, object? )[] { ("ReaderEOF", false), ("Root", null), ("Classification", "harness-error") })
            { var changed = pair.DeepClone(); changed["ProductionTextReader"]![key] = Node(value); Reject(() => Dependencies(Element(changed), root, schema)); }
            var disagreement = pair.DeepClone(); disagreement["ProductionTextReader"] = paths["ProductionTextReader"]!.DeepClone(); Reject(() => Dependencies(Element(disagreement), root, schema));
        }
        if (string.Equals(schema, PublicSchema, StringComparison.Ordinal))
        {
            foreach (string type in new[] { "System.Text.Xml.XmlProcessingException", "System.Xml.XmlException" })
            {
                var changed = paths.DeepClone(); ChangeRoute(changed["DomViaProductionReader"]!, type, "load-root-subtree-dom-pipeline"); Dependencies(Element(changed), root, schema);
            }
            foreach (string wrong in new[] { "OtherException", "System.Text.Xml.XmlProcessingException" })
            {
                var changed = paths.DeepClone(); ChangeRoute(changed["NativeControls"]!["DomViaProductionReader"]!, wrong, "load-root-subtree-dom-pipeline"); Reject(() => Dependencies(Element(changed), root, schema));
            }
            var forged = paths.DeepClone(); forged["NativeControls"]!["ProductionReader"] = paths["ProductionReader"]!.DeepClone(); forged["NativeControls"]!["ProductionReader"]!["ReaderEOF"] = false;
            Reject(() => Dependencies(Element(forged), root, schema));
        }
    }

    private static void ChangeRoute(JsonNode route, string type, string stage)
    {
        route["Classification"] = "rejected"; route["ReaderEOF"] = false; route["Root"] = null; route["Stage"] = stage;
        route["PolicyReason"] = null; route["Exception"] = Node(new { Type = type, Message = "ordinary diagnostic", Line = 2, Column = 3 });
    }

    private static void CheckPartialNative(JsonElement[] rows, JsonElement[] oracle)
    {
        // The first original's independent PI + empty element projection has
        // native capture boundaries 0,1,3. Observational claims only.
        int i = Array.FindIndex(oracle, r => r.GetProperty("CaptureBoundaries").EnumerateArray().Select(b => b.GetInt32()).SequenceEqual(new[] { 0, 1, 3 })); Assert.True(i >= 0);
        var expected = oracle[i]; var events = expected.GetProperty("Events").EnumerateArray().ToArray();
        var refusal = Parse(rows[i].GetProperty("ProductionOutputReread")); refusal["Classification"] = "xml-exception-rejection"; refusal["ReachedEof"] = false;
        refusal["ExceptionType"] = "System.Xml.XmlException"; refusal["Detail"] = "native observation";
        void Prefix(JsonNode value, int count, int reads, string stage) { value["ObservedEvents"] = Node(events.Take(count).ToArray()); value["ObservedEventCount"] = count; value["SuccessfulReads"] = reads; value["Stage"] = stage; }
        foreach (var (count, reads, stage) in new[] { (1, 1, "read"), (1, 2, "capture"), (0, 0, "create-reader") })
        { Prefix(refusal, count, reads, stage); Production(Element(refusal), expected, false); }
        Prefix(refusal, 1, 1, "read");
        foreach (var (key, wrong) in new (string, object)[] { ("Stage", "decode-utf8"), ("Classification", "harness-error"), ("ReachedEof", true), ("OutputSha256", new string('b', 64)), ("ObservedEventCount", 2), ("SuccessfulReads", 2), ("Stage", "create-reader"), ("Stage", "capture") })
        { var changed = refusal.DeepClone(); changed[key] = Node(wrong); Reject(() => Production(Element(changed), expected, false)); }
        Prefix(refusal, 2, 2, "read"); Reject(() => Production(Element(refusal), expected, false));
    }

    private static void CheckWireControls(JsonElement[] rows, JsonElement[] oracle)
    {
        // All five original finite cohorts, exact approved output bytes. Test
        // altered output claims only; there is no synthetic input XML or parser call.
        foreach (var cohort in oracle.Select((r, i) => (Row: r, Index: i)).GroupBy(p => Get(p.Row, "Cohort"), StringComparer.Ordinal))
        {
            int i = cohort.First().Index; byte[] wire = Decode(rows[i].GetProperty("OutputBase64"), 4 * 1024 * 1024);
            Assert.Equal(Get(oracle[i], "WireSha256"), Hash(wire));
            CheckWireClaims(wire);
        }
    }

    private static void CheckWireClaims(byte[] wire)
    {
        string digest = Hash(wire), text = Encoding.UTF8.GetString(wire);
        void Check(string encoded, string claimedHash) => VerifyWire(JsonSerializer.SerializeToElement(new { OutputBase64 = encoded, OutputSha256 = claimedHash }), digest, wire.Length);
        Check(Convert.ToBase64String(wire), digest);
        byte[][] alterations = [ [.. wire, (byte)' '], .. new[] { ("/>", "></wrong>"), ("<?", "<!--"), ("data", "edit"), ("\t", " "), ("next", "lost") }.Select(p => Encoding.UTF8.GetBytes(text.Replace(p.Item1, p.Item2, StringComparison.Ordinal))), [(byte)0xff] ];
        foreach (byte[] changed in alterations.Where(b => !b.AsSpan().SequenceEqual(wire)))
        {
            string encoded = Convert.ToBase64String(changed); Reject(() => Check(encoded, digest)); // approved digest, changed payload
            Reject(() => Check(encoded, Hash(changed))); // recomputed digest does not authenticate a different wire
        }
        foreach (string encoded in new[] { "!", "Zg===", "Zh==", "/w==" }) Reject(() => Check(encoded, digest));
        Reject(() => Check(Convert.ToBase64String(wire), new string('0', 64)));
    }

    private static void Reject(Action action)
    {
        var error = Xunit.Record.Exception(action); Assert.True(error is XunitException or InvalidOperationException or KeyNotFoundException or FormatException or DecoderFallbackException, error?.ToString() ?? "Unexpected acceptance");
    }
    private static JsonNode Parse(JsonElement value) => JsonNode.Parse(value.GetRawText())!;
    private static JsonNode Node<T>(T value) => JsonSerializer.SerializeToNode(value)!;
    private static JsonElement Element(JsonNode value) => JsonSerializer.SerializeToElement(value);
}

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Xunit.Sdk;
using XmlConformance;
using static SystemTextXml.Tests.DiagnosticCorpusAuditTests;
using static SystemTextXml.Tests.ProductionDtdCorpusAudit;

namespace SystemTextXml.Tests;

// Synthetic report metadata only; no parser operations or new XML inputs.
public sealed class DiagnosticAuditContractTests
{
    private static readonly string[] Engines = ["decoded-experimental", "production-secure"];
    private static readonly DiagnosticCase[] Pins = HistoricalPins();
    private static JsonNode Publication() => Node(new { Count = 1, LastName = "foo", RootNamespaceA = "urn:xyzzy", RootNamespaceB = "urn:xyzzy" });

    [Fact, Trait("Category", "Corpus")]
    public void Legacy_historical_report_requires_independent_diagnostic_facts()
    {
        var (ordinary, capped) = Pair(Pins.Take(7));
        Check(ordinary, capped); // Observed coordinates are not oracle byte offsets.
        Reject(Node(new { Results = Array.Empty<object>() }), Node(new { Results = Array.Empty<object>() }));
        const int dtd = 5, expanded = 6;
        foreach ((string field, JsonNode? value) in new (string, JsonNode?)[]
        {
            ("Category", "wrong-category"), ("Category", null), ("Outcome", "rejection-unclassified"),
            ("Message", ""), ("Code", "MalformedDocument")
        }) MutateObservations(ordinary, capped, dtd, o => o[field] = value?.DeepClone());
        var changed = capped.DeepClone(); changed["Results"]![expanded]!["TransportParity"]![0]!["Observation"]!["Column"] = 3;
        Reject(ordinary, changed);
        foreach ((string field, int value) in new[] { ("Offset", 98), ("SpanLength", 2) })
            MutateRows(ordinary, capped, expanded, row => row["Oracle"]![field] = value);
        foreach ((string field, JsonNode? value) in new (string, JsonNode?)[]
        {
            ("Category", "colon-in-dtd-declaration-name"), ("Code", "MalformedSubset"), ("Message", "Unrelated diagnostic."),
            ("PublishedElements", Node(new { Count = 2, LastName = "bar", RootNamespaceA = "urn:xyzzy", RootNamespaceB = "urn:xyzzy" })),
            ("PublishedElements", Node(new { Count = 1, LastName = "foo", RootNamespaceA = "urn:xyzzy", RootNamespaceB = " urn:xyzzy " })),
            ("PublishedElements", null)
        }) MutateObservations(ordinary, capped, expanded, o => o[field] = value?.DeepClone());
        for (int i = 0; i < 4; i++)
        {
            changed = capped.DeepClone(); changed["Results"]![expanded]!["TransportParity"]![i]!["Observation"]!["PublishedElements"]!["Count"] = 2;
            Reject(ordinary, changed);
        }
        MutateObservations(ordinary, capped, expanded, o => o.AsObject().Remove("PublishedElements"));
        MutateRows(ordinary, capped, expanded, row =>
        {
            row["Attributes"]!["SECTIONS"] = "NE08"; row["Oracle"]!["AttributesSha256"] = AttributesHash(row["Attributes"]!);
        });
        MutateRows(ordinary, capped, expanded, row => row["Oracle"]!["Offset"] = 318);
        for (int i = 0; i < expanded; i++) MutateObservations(ordinary, capped, i, o => o["PublishedElements"] = Publication());
    }

    [Fact, Trait("Category", "Corpus")]
    public void Encoding_diagnostic_metadata_cannot_gain_credit_from_agreement_alone()
    {
        var (ordinary, capped) = Pair(Pins.Take(9)); Check(ordinary, capped);
        const int bom = 7, wide = 8;
        MutateObservations(ordinary, capped, bom, o => { if (string.Equals(Text(o, "Engine"), "decoded-experimental", StringComparison.Ordinal)) o["Message"] = "Invalid or truncated XML byte sequence."; });
        foreach ((string field, JsonNode? value) in new (string, JsonNode?)[]
        {
            ("DeclaredEncoding", "utf-8"), ("RootName", "wrong"), ("Eof", false), ("Eof", 1), ("Outcome", "accepted"), ("Engine", "fake")
        }) MutateRows(ordinary, capped, bom, row => { foreach (var control in row["DecodedControls"]!.AsArray()) control![field] = value?.DeepClone(); });
        foreach ((string field, string value) in new[]
        {
            ("Code", "MalformedDocument"), ("Code", "UnsupportedEncoding"), ("Category", "invalid-version-number"),
            ("Outcome", "rejection-unclassified"), ("Outcome", "accepted-decoded-control"), ("Message", "Unrelated rejection.")
        }) MutateObservations(ordinary, capped, bom, o => o[field] = value);
        MutateRows(ordinary, capped, bom, row => row.AsObject().Remove("DecodedControls"));
        foreach ((string field, int value) in new[] { ("Offset", 3), ("SpanLength", 3) }) MutateRows(ordinary, capped, bom, row => row["Oracle"]![field] = value);
        foreach (int count in new[] { 0, 1, 4 }) MutateRows(ordinary, capped, bom, row =>
        {
            var original = row["DecodedControls"]!.AsArray(); row["DecodedControls"] = new JsonArray(Enumerable.Range(0, count).Select(i => original[i % 2]!.DeepClone()).ToArray());
        });
        MutateObservations(ordinary, capped, wide, o => { if (string.Equals(Text(o, "Engine"), "production-secure", StringComparison.Ordinal)) o["Message"] = NarrowGuard; });
        MutateObservations(ordinary, capped, bom, o => { if (string.Equals(Text(o, "Engine"), "production-secure", StringComparison.Ordinal)) o["Message"] = WideGuard; });
        foreach ((string field, string value) in new[]
        {
            ("Code", "MalformedDocument"), ("Code", "UnsupportedEncoding"), ("Message", "Invalid or truncated XML byte sequence."),
            ("Category", "invalid-version-number"), ("Outcome", "accepted-decoded-control")
        }) MutateObservations(ordinary, capped, wide, o => { if (string.Equals(Text(o, "Engine"), "decoded-experimental", StringComparison.Ordinal)) o[field] = value; });
        foreach ((string field, int value) in new[] { ("Offset", 30), ("Offset", 31), ("SpanLength", 5) }) MutateRows(ordinary, capped, wide, row => row["Oracle"]![field] = value);
        foreach (string field in new[] { "Observations", "DecodedControls" })
        {
            var a = ordinary.DeepClone(); var b = capped.DeepClone(); Swap(a, field); Swap(b, field);
            if (string.Equals(field, "Observations", StringComparison.Ordinal)) Swap(b, "TransportParity"); Reject(a, b);
        }
        foreach ((string field, JsonNode value) in new (string, JsonNode)[] { ("DeclaredEncoding", "iso-8859-1"), ("RootName", "wrong"), ("Eof", false), ("Outcome", "accepted") })
            MutateRows(ordinary, capped, wide, row => { foreach (var control in row["DecodedControls"]!.AsArray()) control![field] = value.DeepClone(); });

        static void Swap(JsonNode report, string field)
        {
            var a = report["Results"]![bom]!; var b = report["Results"]![wide]!; var value = a[field]!.DeepClone();
            a[field] = b[field]!.DeepClone(); b[field] = value;
        }
    }

    [Fact, Trait("Category", "Corpus")]
    public void Extra_diagnostic_metadata_and_exception_generations_remain_distinct()
    {
        foreach (var pin in Pins.Skip(9))
        {
            var legacy = Observation(pin, "decoded-experimental"); legacy["ExceptionType"] = "System.Text.Xml.Experimental.Reader.ParserFailure";
            CheckObservation(Element(legacy), pin, false, false);
            var current = legacy.DeepClone(); current["ExceptionType"] = "System.Text.Xml.Internal.Reader.ParserFailure";
            CheckObservation(Element(current), pin, false, true);
            Assert.ThrowsAny<XunitException>(() => CheckObservation(Element(legacy), pin, false, true));
            Assert.ThrowsAny<XunitException>(() => CheckObservation(Element(current), pin, false, false));
            foreach ((string field, JsonNode? value) in new (string, JsonNode?)[] { ("Code", "MalformedSubset"), ("Outcome", "rejection-unclassified"), ("Category", null), ("Message", "Unrelated rejection") })
            {
                var altered = legacy.DeepClone(); altered[field] = value?.DeepClone();
                Assert.ThrowsAny<XunitException>(() => CheckObservation(Element(altered), pin, false, false));
            }
        }
        var e61 = Pins[^1]; var native = Observation(e61, "production-secure");
        CheckObservation(Element(native), e61, false, false);
        foreach ((string field, JsonNode value) in new (string, JsonNode)[] { ("Line", 1), ("Message", "translated"), ("NativeResourceTextMatch", "other"), ("Outcome", "normative-rejection-corroborated") })
        {
            var altered = native.DeepClone(); altered[field] = value.DeepClone(); Assert.ThrowsAny<XunitException>(() => CheckObservation(Element(altered), e61, false, false));
        }
        Assert.False(OwnedContract(Element(new JsonObject())));
        Assert.True(OwnedContract(Element(new JsonObject { ["OwnedExceptionType"] = "System.Text.Xml.XmlProcessingException" })));
        foreach (JsonNode? wrong in new JsonNode?[] { null, "System.Xml.XmlException", "OtherException" })
            Assert.ThrowsAny<XunitException>(() => OwnedContract(Element(new JsonObject { ["OwnedExceptionType"] = wrong?.DeepClone() })));
        var first = Pins[0];
        foreach (string engine in Engines)
        {
            var observed = Observation(first, engine); CheckObservation(Element(observed), first, false, false);
            observed["ExceptionType"] = string.Equals(engine, "production-secure", StringComparison.Ordinal) ? "System.Xml.XmlException" : "System.Text.Xml.Experimental.Reader.ParserFailure";
            CheckObservation(Element(observed), first, true, false);
            foreach (string wrong in new[] { "System.Text.Xml.XmlProcessingException", "OtherException" })
            {
                var altered = observed.DeepClone(); altered["ExceptionType"] = wrong;
                Assert.ThrowsAny<XunitException>(() => CheckObservation(Element(altered), first, true, false));
            }
            observed["ExceptionType"] = string.Equals(engine, "production-secure", StringComparison.Ordinal) ? "System.Xml.XmlException" : "System.Text.Xml.Internal.Reader.ParserFailure";
            CheckObservation(Element(observed), first, true, true);
            if (string.Equals(engine, "decoded-experimental", StringComparison.Ordinal)) foreach (string wrong in new[] { "System.Text.Xml.Experimental.Reader.ParserFailure", "System.Text.Xml.XmlProcessingException", "OtherException" })
            {
                var altered = observed.DeepClone(); altered["ExceptionType"] = wrong;
                Assert.ThrowsAny<XunitException>(() => CheckObservation(Element(altered), first, true, true));
            }
        }
    }

    [Fact, Trait("Category", "Corpus")]
    public void Historical_routing_generation_and_identity_are_checked_before_rows()
    {
        var legacy = Routing(null); var marked = Routing("historical-native-reader-source-v1"); var current = Routing("consolidated-core-reader-source-v2");
        JsonNode[] generations = [legacy, marked, current];
        foreach (var a in generations)
        {
            // No Results property. Valid equal routing reaches row access; mixed or
            // inconsistent routing is rejected before it can obtain any row evidence.
            Assert.Throws<KeyNotFoundException>(() => Check(a, a.DeepClone()));
            foreach (var b in generations.Where(b => !ReferenceEquals(a, b))) Reject(a, b);
        }
        foreach (string field in new[] { "Sha256", "InformationalVersion", "SourceRevisionBuildAssertion" })
        {
            var altered = marked.DeepClone(); var identity = altered["HistoricalReaderProvenance"]!["Identity"]!;
            string value = string.Equals(field, "Sha256", StringComparison.Ordinal) ? new string('c', 64) : "other-fixture-assertion";
            identity["Tool"]![field] = value; identity["Components"]![0]![field] = value;
            Reject(marked, altered);
        }
        var wrong = marked.DeepClone(); wrong["HistoricalReaderProvenance"]!["Scope"] = "name-event metadata";
        Reject(wrong, wrong);
    }

    internal static JsonNode Routing(string? generation)
    {
        var report = new JsonObject { ["OwnedExceptionType"] = "System.Text.Xml.XmlProcessingException" };
        if (generation is null) return report;
        object Component(string role, string name) => new { Role = role, Name = name, AssemblyVersion = "1", InformationalVersion = "fixture", FileVersion = "1",
            SourceRevisionBuildAssertion = "fixture", Sha256 = new string('0', 64), HashStatus = "observed-on-disk-file-not-verified-loaded-image" };
        report["RoutingContract"] = generation; report["Runtime"] = "fixture";
        report["HistoricalReaderProvenance"] = Node(new { LegacyEngineKey = "production-secure", ReaderBackend = "nonshipping-historical-native-reader",
            Scope = "Observations, TransportParity and DecodedControls retain their legacy logical engine key; plain reader loops, not serializer binding or a shipping wrapper.",
            Identity = new { Engine = "production", OwnedExceptionType = "System.Text.Xml.XmlProcessingException",
                BuildAssertion = new { SourceRevisionId = "fixture", NETCoreSdkVersion = "fixture", Status = "unverified-build-assertion" }, VerifiedSourceBinaryProvenance = false,
                Runtime = new { Framework = "fixture", Version = "1" }, Tool = Component("XmlConformance", "XmlConformance"),
                Components = new[] { Component("nonshipping-historical-native-reader-guard", "XmlConformance"), Component("System.Xml-parser", "System.Private.Xml"), Component("historical-owned-reader-base", "System.Text.Xml") }, Limitations = "fixture" } });
        return report;
    }

    private static (JsonNode Ordinary, JsonNode Capped) Pair(IEnumerable<DiagnosticCase> pins)
    {
        var rows = new JsonArray();
        foreach (var pin in pins)
        {
            var attributes = Attributes(pin.Id);
            var row = new JsonObject { ["Oracle"] = Node(new { pin.Id, pin.RelativePath, pin.Length, pin.Sha256, pin.Offset, pin.SpanLength, pin.Category, AttributesSha256 = AttributesHash(attributes) }),
                ["InputSha256"] = pin.Sha256, ["Attributes"] = attributes,
                ["Observations"] = new JsonArray(Engines.Select(engine => Observation(pin, engine)).ToArray()) };
            if (pin.Id is "hst-lhs-007" or "hst-lhs-008") row["DecodedControls"] = Node(Engines.Select(engine => new { Engine = engine,
                DeclaredEncoding = string.Equals(pin.Id, "hst-lhs-008", StringComparison.Ordinal) ? "utf-8" : "iso-8859-1", RootName = "x", Eof = true, Outcome = "accepted-decoded-control" }));
            rows.Add(row);
        }
        var ordinary = new JsonObject { ["Results"] = rows }; var capped = ordinary.DeepClone();
        foreach (var row in capped["Results"]!.AsArray()) row!["TransportParity"] = Node(row["Observations"]!.AsArray().SelectMany(o => new[] { 1, 7 }.Select(cap => new
        { Engine = Text(o!, "Engine"), MaxReadSize = cap, BytesDelivered = 7, ReadCalls = 7, Observation = o!.DeepClone(), MatchesBaseline = true })));
        return (ordinary, capped);
    }

    private static JsonNode Attributes(string id)
    {
        if (id is "hst-lhs-007" or "hst-lhs-008") return Node(new { ID = id, SECTIONS = "4.3.3", URI = id[^3..] + ".xml", TYPE = "not-wf", ENTITIES = "none", NAMESPACE = "yes", RECOMMENDATION = "XML1.0" });
        if (id is "rmt-ns10-012" or "rmt-ns10-043" or "rmt-ns10-044") return Node(new { ENTITIES = "none", ID = id, NAMESPACE = "yes", RECOMMENDATION = "NS1.0", SECTIONS = string.Equals(id, "rmt-ns10-012", StringComparison.Ordinal) ? "1" : "NE08", TYPE = "not-wf", URI = id[^3..] + ".xml" });
        return new JsonObject();
    }

    private const string NarrowGuard = "The XML encoding declaration conflicts with the UTF-8 byte order mark.";
    private const string WideGuard = "The XML encoding declaration conflicts with the byte order mark.";
    private static JsonNode Observation(DiagnosticCase pin, string engine)
    {
        bool decoded = string.Equals(engine, "decoded-experimental", StringComparison.Ordinal);
        string type = "synthetic", code = "MalformedSubset", message = "DTD entity and notation declaration names must not contain a colon.";
        if (pin.Id is "rmt-ns10-043" or "rmt-ns10-044" && decoded) code = "ColonInDtdDeclarationName";
        if (string.Equals(pin.Id, "rmt-ns10-012", StringComparison.Ordinal)) { code = "MalformedDocument"; message = decoded ? "Duplicate expanded attribute name." : "Duplicate expanded XML attribute name."; }
        if (pin.Id is "hst-lhs-007" or "hst-lhs-008") { code = "InvalidEncoding"; message = decoded ? "XML encoding declaration contradicts the byte-order mark or signature." : string.Equals(pin.Id, "hst-lhs-008", StringComparison.Ordinal) ? WideGuard : NarrowGuard; }
        bool extra = Pins.Skip(9).Any(p => string.Equals(p.Id, pin.Id, StringComparison.Ordinal));
        if (extra && decoded)
        {
            type = "System.Text.Xml.Experimental.Reader.ParserFailure";
            code = pin.Id.StartsWith("not-wf-sa-", StringComparison.Ordinal) ? "MalformedDocument" : "InvalidEncoding";
            message = pin.Id.StartsWith("not-wf-sa-", StringComparison.Ordinal) ? "']]>' is forbidden in character data." : string.Equals(pin.Id, "rmt-e2e-27", StringComparison.Ordinal) ? "Invalid or truncated XML byte sequence." : "Generic UTF-16 requires a matching byte-order mark.";
        }
        if (extra && !decoded) { type = "System.Xml.XmlException"; message = "There is no Unicode byte order mark. Cannot switch to Unicode."; }
        var value = Node(new { Engine = engine, Outcome = extra && !decoded ? "rejection-unclassified" : "normative-rejection-corroborated", Category = extra && !decoded ? null : pin.Category,
            ExceptionType = type, Code = extra && !decoded ? null : code, HResult = (int?)null, Message = message, Line = extra && !decoded ? 0 : 3, Column = extra && !decoded ? 0 : 2, SourceUri = (string?)null, EntityId = (string?)null });
        if (string.Equals(pin.Id, "rmt-ns10-012", StringComparison.Ordinal)) value["PublishedElements"] = Publication();
        if (string.Equals(pin.Id, "rmt-e2e-27", StringComparison.Ordinal) && decoded)
        {
            value["DiagnosticBasis"] = "experimental-owned-decoder: InvalidEncoding + Invalid or truncated XML byte sequence. + immediate System.Text.DecoderFallbackException";
            value["ImmediateInnerExceptionType"] = "System.Text.DecoderFallbackException";
        }
        if (string.Equals(pin.Id, "rmt-e2e-61", StringComparison.Ordinal) && !decoded) value["NativeResourceTextMatch"] = "Xml_MissingByteOrderMark";
        return value;
    }

    private static string AttributesHash(JsonNode attributes) => Hash(Encoding.UTF8.GetBytes(string.Concat(attributes.AsObject().OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value!.GetValue<string>()}\n"))));
    private static string Text(JsonNode value, string field) => value[field]!.GetValue<string>();
    private static JsonNode Node<T>(T value) => JsonSerializer.SerializeToNode(value)!;
    private static JsonElement Element(JsonNode value) => JsonSerializer.SerializeToElement(value);
    private static void Check(JsonNode ordinary, JsonNode capped) => CheckArchivedParity(Element(ordinary), Element(capped));
    private static void Reject(JsonNode ordinary, JsonNode capped) => Assert.ThrowsAny<XunitException>(() => Check(ordinary, capped));
    private static void MutateRows(JsonNode ordinary, JsonNode capped, int index, Action<JsonNode> change)
    {
        var a = ordinary.DeepClone(); var b = capped.DeepClone(); change(a["Results"]![index]!); change(b["Results"]![index]!); Reject(a, b);
    }
    private static void MutateObservations(JsonNode ordinary, JsonNode capped, int index, Action<JsonNode> change)
    {
        MutateRows(ordinary, capped, index, row =>
        {
            foreach (var observation in row["Observations"]!.AsArray()) change(observation!);
            if (row["TransportParity"] is JsonArray transports) foreach (var route in transports) change(route!["Observation"]!);
        });
    }
}

using System.IO.Compression;
using System.Text;
using System.Text.Json;
using static CoreXml.Tests.CorpusEditionAuditTests;
using static CoreXml.Tests.ProductionDtdCorpusAudit;
using FrameworkReader = global::System.Xml.XmlReader;
using FrameworkSettings = global::System.Xml.XmlReaderSettings;
using NodeType = global::System.Xml.XmlNodeType;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

// Test-only oracle. Event fingerprints were extracted from the retained Python
// Expat root_events(named=True) over the authenticated originals, not from any
// current producer report. Framework output parsing is independently compared
// to those fixed source fingerprints, including on the historical native route.
internal static class NamespaceCopyCorpusAudit
{
    private const string ArchiveHash = "f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb";
    private const string CatalogHash = "c853f87e10180879e95bd1f924e91c9abd3d277acb654259d4479094dcb4d54e";
    private const string Relative = "eduni/namespaces/1.0/";
    private const string Xml = "http://www.w3.org/XML/1998/namespace", Xmlns = "http://www.w3.org/2000/xmlns/";
    private const int WireLimit = 1048576;
    internal const int ReportLimit = 20 * 1024 * 1024;
    internal static readonly string[] Routes = ["stream", "nonseekable-short-read", "text-reader-strict-utf8"];
    internal sealed record Pin(string Id, string Number, int Length, string InputHash, int Events, string EventHash);
    internal static readonly Pin[] Pins =
    [
        new("rmt-ns10-020", "020", 126, "4e2a874b1f498459612513f9f2df2786d5cd1965b39ee255fd744e3b1558ef06", 4, "18a958ed64a79f906f744fba6fcf3fda947ae5fd375c61ef19719f63cb535fea"),
        new("rmt-ns10-021", "021", 150, "2640a64e246c774fbeebb4988cb73614e2585096b08c88c2687ac73ec7c1254e", 8, "77f00455a5507908dba82865c04ced1ca270366415f29ec153fc9bd58e46a94a"),
        new("rmt-ns10-022", "022", 184, "eb1608f45edbe1e891d56ef8d5ed295024003fe58da43cdb3f6c98df4e93b003", 8, "7ea074c050c349ac314461ee1c72cb6a0747450ee42887592cd6bd55bc08376e"),
        new("rmt-ns10-024", "024", 179, "b132e36f940d41123d5588acde29ab7c0bb4a733a0941f71b6527eec3b207cfe", 8, "93900ddd7d249e52ab59edcfe423d98960e807e3bff2f6563c0c97bb9114fe4a"),
        new("rmt-ns10-027", "027", 118, "37201b398a41bef883c8f058b924a71b0c885f8648d8f78703d97acd78d85ca4", 3, "dfab811ec93fef3194acb46a85d3533efb5dd0a294c37c058691bac8c4eccaaa"),
        new("rmt-ns10-040", "040", 290, "051d767fc95489601c86cb04589070859a2c55a157b88f02518597d9787a1eb5", 10, "ba1f110dceaf8bc40af7392e708041413baa7c3052331836303f307bbd2994ef"),
        new("rmt-ns10-028", "028", 156, "7ab821f1f5505bb4b177ce3185b4eadb54255f8ca66a0bbba3869c4eaeb42814", 3, "051eb713c966bbb7cf4b730e3f1c75a881929dec42c4be8ce599982fa55bcfe1"),
        new("rmt-ns10-034", "034", 140, "f8d035695aeba297ac17252602989eb2f3756b4364ee23d5e9715abf4da80719", 3, "db5819275e5627db33c74b6d1b0085d9f9951a0ab6b46b463a2a9eebf4b39e80"),
        new("ht-ns10-047", "047", 59, "9a4ca77085652c81087d1b05b279d23aa68e75e92b38cee53b458a717567d119", 2, "261027455d99d463bbdf7e7a5c742f5a0b3b154b937820b7bd9bc7550d7d40a0"),
        new("ht-ns10-048", "048", 88, "6f5ef7f5b2dcf696d84749898c3e523cfd4f9e96fc8a1d95a73022ae56dd2986", 3, "34546d915d30607d28a46df1465ce87eccbc40800d767548cddebe9dfcd399a2")
    ];

    internal static void Authenticate(string archive, string corpus) =>
        Authenticate(archive, relative => Path.Combine(corpus, relative));

    internal static void Authenticate(string archive, Func<string, string> resolvePath)
    {
        byte[] bytes = ReadBounded(archive, 1574648); bytes.Length.ShouldBe(1574648); Hash(bytes).ShouldBe(ArchiveHash);
        using var zip = new ZipArchive(new MemoryStream(bytes, false), ZipArchiveMode.Read);
        zip.Entries.Select(e => e.FullName).Distinct(StringComparer.Ordinal).Count().ShouldBe(zip.Entries.Count);
        void Original(string file, int length, string sha)
        {
            string relative = Relative + file; var entry = zip.Entries.Where(e => string.Equals(e.FullName, "xmlconf/" + relative, StringComparison.Ordinal)).ShouldHaveSingleItem();
            entry.Length.ShouldBe(length); using var stream = entry.Open(); var original = new byte[length]; stream.ReadExactly(original); stream.ReadByte().ShouldBe(-1);
            Hash(original).ShouldBe(sha); ReadBounded(resolvePath(relative), length).ShouldBe(original);
        }
        Original("rmt-ns10.xml", 7383, CatalogHash);
        foreach (var pin in Pins) Original(pin.Number + ".xml", pin.Length, pin.InputHash);
    }

    internal static string? CheckRouting(JsonElement report, bool publicReader, bool live)
    {
        string? generation = ReaderRoutingAudit.Marked(report, "ReaderBackend", live);
        if (generation is null)
        {
            report.TryGetProperty("EngineIdentity", out _).ShouldBeFalse(); return null;
        }
        Expect(report, "ReaderBackend", publicReader ? "owned-core-reader" : "nonshipping-historical-native-reader");
        var identity = report.GetProperty("EngineIdentity");
        Nonempty(identity.GetProperty("Runtime"), "Framework");
        string runtime = report.TryGetProperty("Runtime", out var r) && r.ValueKind != JsonValueKind.Null ? r.GetString()! : Get(identity.GetProperty("Runtime"), "Framework");
        CheckIdentity(identity, "production", runtime, publicReader ? "owned" : "historical", live);
        return generation;
    }

    internal static void Verify(JsonElement report, bool publicReader, bool streamOutput, bool syncTokenReread, bool live = true) =>
        VerifyWithPins(report, Pins, publicReader, streamOutput, syncTokenReread, live);

    // Only the metadata-contract facts use explicit synthetic/empty pins. Actual
    // corpus callers always bind the ten independently pinned originals.
    internal static void VerifyWithPins(JsonElement report, IReadOnlyList<Pin> pins, bool publicReader, bool streamOutput, bool syncTokenReread, bool live = false)
    {
        _ = CheckRouting(report, publicReader, live);
        (!syncTokenReread || streamOutput).ShouldBeTrue();
        Expect(report, "Mode", "namespace-copy"); Expect(report, "Schema", publicReader ? "namespace-copy-public-v1" : "namespace-copy-v1"); Expect(report, "CatalogSha256", CatalogHash);
        if (publicReader) CheckPublicShape(report, streamOutput, syncTokenReread);
        else report.TryGetProperty("Profile", out _).ShouldBeFalse();
        var rows = report.GetProperty("Results").EnumerateArray().ToArray(); (rows.Select(r => Get(r, "Id"))).ToArray().ShouldBe((pins.Select(p => p.Id)).ToArray());
        for (int i = 0; i < pins.Count; i++)
        {
            var row = rows[i]; var pin = pins[i];
            Expect(row, "InputSha256", pin.InputHash);
            var routes = row.GetProperty("Routes").EnumerateArray().ToArray(); (routes.Select(r => Get(r, "Route"))).ToArray().ShouldBe((Routes).ToArray());
            foreach (var route in routes)
            {
                VerifyEvents(route.GetProperty("SourceEvents"), pin);
                VerifyEvents(route.GetProperty("OutputEvents"), pin);
                Expect(route, "Matched", true);
                var wire = DecodeWire(route.GetProperty("OutputBase64"));
                VerifyEvents(ReadWire(wire), pin);
                route.TryGetProperty("StreamOutput", out var stream).ShouldBe(streamOutput);
                if (!streamOutput) continue;
                Expect(stream, "Matched", true); VerifyEvents(stream.GetProperty("OutputEvents"), pin);
                byte[] streamed = DecodeWire(stream.GetProperty("OutputBase64"));
                var events = ReadWire(streamed); VerifyEvents(events, pin);
                streamed.Length.ShouldBeInRange(0,4096);
                foreach (string field in new[] { "BytesWritten", "CompletedWriteBytes", "DestinationLength" }) Expect(stream, field, streamed.Length);
                VerifyTokens(stream.GetProperty("TokenReread"), events, streamed.Length, publicReader);
                stream.TryGetProperty("SyncTokenReread", out var sync).ShouldBe(syncTokenReread);
                if (syncTokenReread) VerifyTokens(sync, events, streamed.Length, publicReader);
            }
        }
    }

    internal static void CheckPublicShape(JsonElement report, bool streamOutput, bool syncTokenReread)
    {
        string[] fields = ["Mode", "Schema", "Profile", "CatalogSha256", "Projection", "Limitations", "Results"];
        Fields(report, report.TryGetProperty("RoutingContract", out _) ? [.. fields, "RoutingContract", "ReaderBackend", "EngineIdentity"] : fields);
        Expect(report, "Profile", "public-default-reader");
        foreach (var row in report.GetProperty("Results").EnumerateArray())
        {
            Fields(row, "Id", "InputSha256", "Routes");
            foreach (var route in row.GetProperty("Routes").EnumerateArray())
            {
                string[] routeFields = ["Route", "OutputBase64", "Matched", "Detail", "SourceEvents", "OutputEvents"];
                Fields(route, streamOutput ? [.. routeFields, "StreamOutput"] : routeFields);
                if (!streamOutput) continue;
                var stream = route.GetProperty("StreamOutput");
                string[] streamFields = ["OutputBase64", "Matched", "Detail", "OutputEvents", "BytesWritten", "CompletedWriteBytes", "DestinationLength", "TokenReread"];
                Fields(stream, syncTokenReread ? [.. streamFields, "SyncTokenReread"] : streamFields);
                TokenShape(stream.GetProperty("TokenReread"));
                if (syncTokenReread) TokenShape(stream.GetProperty("SyncTokenReread"));
            }
        }
    }

    private static void TokenShape(JsonElement report) => Fields(report, "Matched", "Detail", "EOF", "Tokens", "BytesProcessed", "CompletedReadBytes", "HasUtf8Preamble");

    internal static byte[] DecodeWire(JsonElement encoded, Func<string, byte[]>? decode = null)
    {
        encoded.ValueKind.ShouldBe(JsonValueKind.String); string text = encoded.GetString()!; text.Length.ShouldBeInRange(0,1400000);
        byte[] wire = (decode ?? Convert.FromBase64String)(text); Convert.ToBase64String(wire).ShouldBe(text); wire.Length.ShouldBeInRange(0,WireLimit); return wire;
    }

    private sealed record Event(string Kind, string Name, string LocalName, string Prefix, string Namespace, string Value,
        int Depth, string DefaultBinding, string? ABinding, string XmlBinding, string XmlnsBinding);

    internal static JsonElement ReadWire(byte[] wire)
    {
        wire.Length.ShouldBeInRange(1,WireLimit);
        string text = new UTF8Encoding(false, true).GetString(wire);
        text.ShouldStartWith("<",Shouldly.Case.Sensitive); text.ShouldEndWith(">",Shouldly.Case.Sensitive);
        (text.StartsWith("<?", StringComparison.Ordinal) || text.StartsWith("<!", StringComparison.Ordinal)).ShouldBeFalse();
        using var input = new StringReader(text);
        using var reader = FrameworkReader.Create(input, new FrameworkSettings { DtdProcessing = global::System.Xml.DtdProcessing.Prohibit,
            XmlResolver = null, MaxCharactersInDocument = WireLimit, ConformanceLevel = global::System.Xml.ConformanceLevel.Document });
        var events = new List<Event>(); int roots = 0;
        Event Named(string kind, string value, string defaultBinding, string? a) => new(kind, reader.Name, reader.LocalName, reader.Prefix, reader.NamespaceURI, value, reader.Depth, defaultBinding, a, Xml, Xmlns);
        while (reader.Read())
        {
            string defaultBinding = reader.LookupNamespace("") ?? ""; string? a = reader.LookupNamespace("a");
            switch (reader.NodeType)
            {
                case NodeType.Element:
                    if (reader.Depth == 0) roots++;
                    bool empty = reader.IsEmptyElement;
                    events.Add(Named("element", "", defaultBinding, a));
                    if (reader.MoveToFirstAttribute())
                    {
                        do { events.Add(Named("attribute", reader.Value, defaultBinding, a)); } while (reader.MoveToNextAttribute());
                        reader.MoveToElement().ShouldBeTrue();
                    }
                    if (empty) events.Add(Named("end", "", defaultBinding, a));
                    break;
                case NodeType.EndElement:
                    events.Add(Named("end", "", defaultBinding, a)); break;
                case NodeType.Text or NodeType.CDATA or NodeType.Whitespace or NodeType.SignificantWhitespace:
                    (reader.Depth > 0).ShouldBeTrue("Outside-root text/whitespace.");
                    if (events.Count != 0 && string.Equals(events[^1].Kind, "text", StringComparison.Ordinal)) events[^1] = events[^1] with { Value = events[^1].Value + reader.Value };
                    else events.Add(new("text", "", "", "", "", reader.Value, reader.Depth, defaultBinding, a, Xml, Xmlns));
                    break;
                default: throw new ShouldAssertException($"Unexpected root-only output node: {reader.NodeType}.");
            }
        }
        reader.EOF.ShouldBeTrue(); roots.ShouldBe(1);
        return JsonSerializer.SerializeToElement(events);
    }

    internal static void VerifyEvents(JsonElement events, Pin pin)
    {
        events.GetArrayLength().ShouldBe(pin.Events); CanonicalHash(events).ShouldBe(pin.EventHash);
    }

    internal static void VerifyTokens(JsonElement report, JsonElement expectedEvents, int length, bool publicReader)
    {
        if (publicReader) TokenShape(report);
        Expect(report, "Matched", true); Expect(report, "EOF", true); Expect(report, "HasUtf8Preamble", false);
        length.ShouldBeInRange(0,4096);
        Expect(report, "BytesProcessed", length); Expect(report, "CompletedReadBytes", length);
        var tokens = expectedEvents.EnumerateArray().Select(e => new
        {
            Kind = Get(e, "Kind") switch { "element" => "StartElement", "end" => "EndElement", "attribute" => string.Equals(Get(e, "Namespace"), Xmlns, StringComparison.Ordinal) ? "NamespaceDeclaration" : "Attribute", "text" => "Text", _ => throw new InvalidOperationException("Unknown event kind.") },
            Name = Get(e, "Name"), Value = Get(e, "Value"), NamespaceUri = Get(e, "Namespace"), HasExpandedName = string.Equals(Get(e, "Kind"), "text", StringComparison.Ordinal) ? (bool?)null : true
        });
        Expect(report, "Tokens", tokens);
    }
}

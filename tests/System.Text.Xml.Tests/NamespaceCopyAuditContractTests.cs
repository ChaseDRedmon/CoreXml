using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;
using XmlConformance;
using static SystemTextXml.Tests.NamespaceCopyCorpusAudit;
using static SystemTextXml.Tests.ProductionDtdCorpusAudit;

namespace SystemTextXml.Tests;

[Collection("Selected diagnostics console")]
public sealed class NamespaceCopyAuditContractTests(ITestOutputHelper output)
{
    private const string CatalogHash = "c853f87e10180879e95bd1f924e91c9abd3d277acb654259d4479094dcb4d54e";
    private const string Relative = "eduni/namespaces/1.0/";

    [CorpusFact, Trait("Category", "Corpus")]
    public void Legacy_namespace_root_slices_and_report_mutations_keep_independent_expectations()
    {
        Authenticate(CorpusRepository.ArchivePath, CorpusRepository.CorpusRoot);
        // Same independent finite root slices as the former Python oracle. The
        // named event fingerprints are pinned from the old source oracle, not
        // generated from the report's claimed events.
        var rows = new JsonArray(); var wires = new List<string>();
        foreach (var pin in Pins)
        {
            string source = Encoding.Latin1.GetString(ReadBounded(Path.Combine(CorpusRepository.CorpusRoot, Relative + pin.Number + ".xml"), pin.Length));
            var start = Regex.Match(source, @"<(?:foo|a:foo|xml:foo|x)(?=[\s/>])", RegexOptions.None, TimeSpan.FromSeconds(1)); Assert.True(start.Success, pin.Id);
            string root = source[start.Index..].TrimEnd('\r', '\n'); wires.Add(root);
            byte[] wire = Encoding.Latin1.GetBytes(root); var events = ReadWire(wire); VerifyEvents(events, pin);
            rows.Add(Node(new { pin.Id, InputSha256 = pin.InputHash, Routes = Routes.Select(route => new { Route = route, OutputBase64 = Convert.ToBase64String(wire), Matched = true, SourceEvents = events, OutputEvents = events }) }));
        }
        var legacy = new JsonObject { ["Mode"] = "namespace-copy", ["Schema"] = "namespace-copy-v1", ["CatalogSha256"] = CatalogHash, ["Results"] = rows };
        Verify(Element(legacy), false, false, false, live: false);
        void Bad(Action<JsonNode> change)
        {
            var report = legacy.DeepClone(); change(report); Reject(() => Verify(Element(report), false, false, false, live: false));
        }
        // Exact previously established defensive root-output mutations, not
        // additional corpus inputs or shipping-parser runs. They exercise the
        // report verifier only, retaining Matched=true and original event data.
        Func<string, string>[] changes =
        [
            s => s.Replace(" a:attr=\"1\"", "", StringComparison.Ordinal), s => s.Replace("a:attr=\"1\"", "a:attr=\"2\"", StringComparison.Ordinal),
            s => s.Replace("xmlns:a=", "xmlns:b=", StringComparison.Ordinal), s => s.Replace("http://example.org/namespace", "http://example.org/wrong", StringComparison.Ordinal),
            s => "\n" + s, s => s + "\n", s => s + "<extra/>", s => "<!--extra-->" + s
        ];
        for (int i = 0; i < 3; i++)
        foreach (var change in changes)
        {
            int route = i; string changed = change(wires[0]); Assert.NotEqual(wires[0], changed, StringComparer.Ordinal);
            Bad(r => Route(r, 0, route)["OutputBase64"] = Convert.ToBase64String(Encoding.Latin1.GetBytes(changed)));
        }
        foreach (int ordinal in new[] { 1, 2, 3 })
        {
            string raw = wires[ordinal]; int end = raw.IndexOf("</", StringComparison.Ordinal); Assert.True(end >= 0);
            foreach (string changed in new[] { raw.Replace("\n ", "\n", StringComparison.Ordinal), raw.Insert(end + 2, "wrong"),
                raw.Replace("xmlns=\"\"", "xmlns=\"urn:wrong\"", StringComparison.Ordinal).Replace("other-namespace", "wrong", StringComparison.Ordinal) })
            {
                if (string.Equals(changed, raw, StringComparison.Ordinal)) continue;
                Bad(r => Route(r, ordinal, 0)["OutputBase64"] = Convert.ToBase64String(Encoding.Latin1.GetBytes(changed)));
            }
        }
        Reject(() => Verify(Element(legacy), false, true, false, live: false));
        Bad(r => Route(r)["StreamOutput"] = null); Bad(r => Route(r)["SourceEvents"] = new JsonArray());
        Assert.Equal(new[] { "stream", "nonseekable-short-read", "text-reader-strict-utf8" }, Routes);
        foreach (string name in new[] { "synthetic-one", "STREAM", "text-reader" }) Bad(r => Route(r)["Route"] = name);
        Bad(r => r["Mode"] = "wrong"); Bad(r => r["Results"]!.AsArray().RemoveAt(9)); Bad(r => r["Results"]![0]!["InputSha256"] = new string('0', 64));

        var streaming = legacy.DeepClone();
        foreach (var row in streaming["Results"]!.AsArray())
        foreach (var route in row!["Routes"]!.AsArray())
        {
            var events = route!["OutputEvents"]!; int length = Convert.FromBase64String(Text(route, "OutputBase64")).Length;
            route["StreamOutput"] = Stream(Text(route, "OutputBase64"), events, length, sync: true);
        }
        Verify(Element(streaming), false, true, true, live: false);
        foreach (var (field, wrong) in new (string, JsonNode?)[] { ("EOF", false), ("Tokens", new JsonArray()), ("HasUtf8Preamble", true), ("BytesProcessed", 0), ("CompletedReadBytes", true), ("Matched", false) })
        {
            var changed = streaming.DeepClone(); Route(changed)["StreamOutput"]!["SyncTokenReread"]![field] = wrong?.DeepClone();
            Reject(() => Verify(Element(changed), false, true, true, live: false));
        }
        foreach (var (field, wrong) in new (string, JsonNode?)[] { ("BytesWritten", 0), ("CompletedWriteBytes", true), ("DestinationLength", 4097), ("OutputEvents", new JsonArray()), ("Matched", false) })
        {
            var changed = streaming.DeepClone(); Route(changed)["StreamOutput"]![field] = wrong?.DeepClone();
            Reject(() => Verify(Element(changed), false, true, true, live: false));
        }
        Reject(() => Verify(Element(streaming), false, true, false, live: false));
    }

    [Fact, Trait("Category", "Corpus")]
    public void Synthetic_public_namespace_shapes_and_optional_fields_are_exact()
    {
        // Prior one-root metadata control only. This is not an authenticated
        // corpus fixture or a claimed producer observation.
        var events = Node(new[] { "element", "end" }.Select(kind => new { Kind = kind, Name = "root", LocalName = "root", Prefix = "", Namespace = "", Value = "", Depth = 0,
            DefaultBinding = "", ABinding = (string?)null, XmlBinding = "http://www.w3.org/XML/1998/namespace", XmlnsBinding = "http://www.w3.org/2000/xmlns/" }));
        byte[] wire = "<root/>"u8.ToArray(); var pin = new Pin("fixture", "", wire.Length, Hash(wire), 2, CanonicalHash(Element(events)));
        foreach (var (stream, sync) in new[] { (false, false), (true, false), (true, true) })
        {
            var route = Node(new { Route = "stream", OutputBase64 = Convert.ToBase64String(wire), Matched = true, Detail = (string?)null, SourceEvents = events, OutputEvents = events });
            if (stream) route["StreamOutput"] = Stream(Text(route, "OutputBase64"), events, wire.Length, sync);
            var row = new JsonObject { ["Id"] = pin.Id, ["InputSha256"] = pin.InputHash, ["Routes"] = new JsonArray(Routes.Select(name => { var copy = route.DeepClone(); copy["Route"] = name; return copy; }).ToArray()) };
            var report = new JsonObject { ["Mode"] = "namespace-copy", ["Schema"] = "namespace-copy-public-v1", ["Profile"] = "public-default-reader", ["CatalogSha256"] = CatalogHash,
                ["Projection"] = "finite fixture", ["Limitations"] = new JsonArray("not execution evidence"), ["Results"] = new JsonArray(row) };
            VerifyWithPins(Element(report), [pin], true, stream, sync);
            var changed = report.DeepClone(); Route(changed)["SourceEvents"]![0]!["LocalName"] = "wrong";
            Reject(() => VerifyWithPins(Element(changed), [pin], true, stream, sync));
            if (stream) Reject(() => VerifyWithPins(Element(report), [pin], true, false, false));
            CheckPublicShape(Element(report), stream, sync);
            var shapes = new List<JsonObject> { report, row, Route(report).AsObject() };
            if (stream)
            {
                var streamOutput = Route(report)["StreamOutput"]!;
                shapes.Add(streamOutput.AsObject()); shapes.Add(streamOutput["TokenReread"]!.AsObject());
                if (sync) shapes.Add(streamOutput["SyncTokenReread"]!.AsObject());
            }
            foreach (var target in shapes)
            {
                foreach (string name in target.Select(p => p.Key).ToArray())
                {
                    var value = target[name]; target.Remove(name);
                    Reject(() => CheckPublicShape(Element(report), stream, sync)); target[name] = value;
                }
                target["Unexpected"] = null; Reject(() => CheckPublicShape(Element(report), stream, sync)); target.Remove("Unexpected");
            }
            report["Profile"] = "native-reader"; Reject(() => CheckPublicShape(Element(report), stream, sync));
            report["Profile"] = "public-default-reader"; Reject(() => VerifyWithPins(Element(report), [], false, stream, sync));
        }
    }

    // Invoked for each real current report, exercising archived metadata copies
    // without rewriting the raw report or comparing historical hashes to today's PE.
    internal static void CheckArchived(JsonElement actual, bool publicReader, bool stream, bool sync)
    {
        var unmarked = JsonNode.Parse(actual.GetRawText())!;
        foreach (string key in new[] { "RoutingContract", "ReaderBackend", "EngineIdentity" }) unmarked.AsObject().Remove(key);
        Verify(Element(unmarked), publicReader, stream, sync, live: false);
        var marked = JsonNode.Parse(actual.GetRawText())!;
        foreach (string generation in new[] { "historical-native-reader-source-v1", "consolidated-core-reader-source-v2" })
        {
            marked["RoutingContract"] = generation;
            var identity = marked["EngineIdentity"]!;
            foreach (var component in new[] { identity["Tool"]! }.Concat(identity["Components"]!.AsArray().Select(n => n!))) component["Sha256"] = new string('0', 64);
            Verify(Element(marked), publicReader, stream, sync, live: false);
            Reject(() => Verify(Element(marked), publicReader, stream, sync, live: true));
            // Empty-pin metadata-only path in the old marked routing selftest.
            var empty = marked.DeepClone(); empty["Results"] = new JsonArray();
            VerifyWithPins(Element(empty), [], publicReader, stream, sync);
            if (publicReader)
            {
                CheckPublicShape(Element(empty), stream, sync);
                var extra = marked.DeepClone(); Route(extra)["Unexpected"] = null; Reject(() => CheckPublicShape(Element(extra), stream, sync));
                extra = empty.DeepClone(); extra["Runtime"] = "synthetic-runtime"; Reject(() => VerifyWithPins(Element(extra), [], true, stream, sync));
            }
            var wrong = empty.DeepClone(); wrong["ReaderBackend"] = publicReader ? "nonshipping-historical-native-reader" : "owned-core-reader";
            Reject(() => VerifyWithPins(Element(wrong), [], publicReader, stream, sync));
            wrong = empty.DeepClone(); wrong["EngineIdentity"]!["Components"]![0]!["Role"] = "production-public-event-reader";
            Reject(() => VerifyWithPins(Element(wrong), [], publicReader, stream, sync));
            wrong = empty.DeepClone(); wrong.AsObject().Remove("RoutingContract"); wrong.AsObject().Remove("ReaderBackend");
            Reject(() => VerifyWithPins(Element(wrong), [], publicReader, stream, sync));
        }
    }

    [CorpusFact, Trait("Category", "Corpus")]
    public void Namespace_original_drift_is_refused_without_mutating_corpus()
    {
        string archive = CorpusRepository.ArchivePath, source = CorpusRepository.CorpusRoot;
        Authenticate(archive, source);
        string root = Path.Combine(CorpusRepository.ReportRoot, $"namespace-original-drift-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(root, Relative)); output.WriteLine($"Retained private namespace drift copy: {root}");
        foreach (string file in Pins.Select(p => p.Number + ".xml").Append("rmt-ns10.xml")) File.Copy(Path.Combine(source, Relative, file), Path.Combine(root, Relative, file));
        Authenticate(archive, root);
        string drift = Path.Combine(root, Relative, "020.xml");
        // File.Copy preserves the read-only corpus mode. Only the private mutation target is writable.
        File.SetAttributes(drift, File.GetAttributes(drift) & ~FileAttributes.ReadOnly);
        using (var stream = new FileStream(drift, FileMode.Append)) stream.WriteByte((byte)' ');
        Assert.ThrowsAny<XunitException>(() => Authenticate(archive, root));
        Authenticate(archive, source); // original remains exact
    }

    [Fact, Trait("Category", "Corpus")]
    public void Namespace_report_boundaries_and_producer_option_refusals_precede_input()
    {
        int decodes = 0;
        byte[] Decode(string text) { decodes++; return Convert.FromBase64String(text); }
        Assert.ThrowsAny<XunitException>(() => DecodeWire(JsonSerializer.SerializeToElement(new string('A', 1400001)), Decode)); Assert.Equal(0, decodes);
        byte[] marker = "ordinary report bytes"u8.ToArray(); Assert.Equal(marker, DecodeWire(JsonSerializer.SerializeToElement(Convert.ToBase64String(marker)), Decode)); Assert.Equal(1, decodes);
        string directory = Path.Combine(CorpusRepository.ReportRoot, $"namespace-boundary-{Guid.NewGuid():N}"); Directory.CreateDirectory(directory);
        string report = Path.Combine(directory, "report.json"), root = Path.Combine(directory, "missing-corpus");
        File.WriteAllBytes(report, new byte[33]);
        Assert.ThrowsAny<XunitException>(() => { using var _ = ReadReport(report, 32); });
        File.WriteAllText(report, "{\"Mode\":\"namespace-copy\"}"); using (var parsed = ReadReport(report, 32)) Expect(parsed.RootElement, "Mode", "namespace-copy");
        File.WriteAllText(report, "{\"Mode\":1,\"Mode\":2}"); Reject(() => { using var _ = ReadReport(report, 32); });
        string refused = Path.Combine(directory, "refused.json");
        List<string[]> args = [["--namespace-copy"], ["--namespace-copy", root]];
        foreach (string[] flags in new string[][]
        {
            ["--sync-token-reread"], ["--stream-output", "--stream-output"], ["--sync-token-reread", "--stream-output"], ["--stream-output", "--sync-token-reread", "--sync-token-reread"],
            ["--public-reader", "--public-reader"], ["--stream-output", "--public-reader"], ["--public-reader", "--sync-token-reread"], ["--public-reader", "--sync-token-reread", "--stream-output"],
            ["--public-reader", "--stream-output", "--stream-output"], ["--public-reader", "--stream-output", "--sync-token-reread", "--sync-token-reread"]
        }) args.Add(["--namespace-copy", root, refused, .. flags]);
        var receipts = new List<object>();
        foreach (var arguments in args)
        {
            using var error = new StringWriter(); var previous = Console.Error; int exit;
            try { Console.SetError(error); exit = NamespaceCopy.Run(arguments); }
            finally { Console.SetError(previous); }
            string message = error.ToString(); receipts.Add(new { Arguments = arguments, ExitCode = exit, Message = message });
            Assert.Equal(2, exit); Assert.StartsWith("Usage: XmlConformance --namespace-copy", message, StringComparison.Ordinal);
            Assert.False(File.Exists(refused)); Assert.False(Directory.Exists(root));
        }
        File.WriteAllText(Path.Combine(directory, "refusals.json"), JsonSerializer.Serialize(receipts)); output.WriteLine($"Namespace boundary evidence: {directory}");
    }

    private static JsonNode Stream(string wire, JsonNode events, int length, bool sync)
    {
        var tokens = events.AsArray().Select(e => new { Kind = Text(e!, "Kind") switch { "element" => "StartElement", "end" => "EndElement", "text" => "Text", "attribute" when string.Equals(Text(e!, "Namespace"), "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal) => "NamespaceDeclaration", _ => "Attribute" },
            Name = Text(e!, "Name"), Value = Text(e!, "Value"), NamespaceUri = Text(e!, "Namespace"), HasExpandedName = string.Equals(Text(e!, "Kind"), "text", StringComparison.Ordinal) ? (bool?)null : true });
        var token = Node(new { Matched = true, Detail = "control", EOF = true, Tokens = tokens, BytesProcessed = length, CompletedReadBytes = length, HasUtf8Preamble = false });
        var stream = Node(new { OutputBase64 = wire, Matched = true, Detail = "control", OutputEvents = events, BytesWritten = length, CompletedWriteBytes = length, DestinationLength = length, TokenReread = token });
        if (sync) stream["SyncTokenReread"] = token.DeepClone(); return stream;
    }
    private static JsonNode Route(JsonNode report, int row = 0, int route = 0) => report["Results"]![row]!["Routes"]![route]!;
    private static string Text(JsonNode node, string name) => node[name]!.GetValue<string>();
    private static JsonNode Node<T>(T value) => JsonSerializer.SerializeToNode(value)!;
    private static JsonElement Element(JsonNode node) => JsonSerializer.SerializeToElement(node);
    private static void Reject(Action action)
    {
        var failure = Xunit.Record.Exception(action);
        Assert.True(failure is XunitException or KeyNotFoundException or InvalidOperationException or JsonException or FormatException or ArgumentException or global::System.Xml.XmlException,
            $"Expected namespace report refusal; observed {failure}.");
    }
}

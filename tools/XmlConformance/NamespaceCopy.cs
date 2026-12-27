using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CoreXml;
using System.Xml;
using XmlTools.Shared.HistoricalNativeReader;

namespace XmlConformance;

// Deliberately finite: these expected events are transcribed from the pinned originals,
// not obtained from either reader or from the copy writer.
internal static class NamespaceCopy
{
    private const string Ns = "http://example.org/namespace";
    private const string Other = "http://example.org/other-namespace";
    private const string Xmlns = "http://www.w3.org/2000/xmlns/";
    private const string Xml = "http://www.w3.org/XML/1998/namespace";
    private const string Relative = "eduni/namespaces/1.0/";
    private static readonly JsonSerializerOptions s_indentedJson = new() { WriteIndented = true };
    private sealed record Pin(string Id, int Length, string Sha256, string? DocumentType = null)
    {
        internal string CatalogId => (DocumentType is null ? "rmt-ns10-" : "ht-ns10-") + Id;
    }
    private static readonly Pin[] Pins =
    [
        new("020", 126, "4e2a874b1f498459612513f9f2df2786d5cd1965b39ee255fd744e3b1558ef06"),
        new("021", 150, "2640a64e246c774fbeebb4988cb73614e2585096b08c88c2687ac73ec7c1254e"),
        new("022", 184, "eb1608f45edbe1e891d56ef8d5ed295024003fe58da43cdb3f6c98df4e93b003"),
        new("024", 179, "b132e36f940d41123d5588acde29ab7c0bb4a733a0941f71b6527eec3b207cfe"),
        new("027", 118, "37201b398a41bef883c8f058b924a71b0c885f8648d8f78703d97acd78d85ca4"),
        new("040", 290, "051d767fc95489601c86cb04589070859a2c55a157b88f02518597d9787a1eb5"),
        new("028", 156, "7ab821f1f5505bb4b177ce3185b4eadb54255f8ca66a0bbba3869c4eaeb42814"),
        new("034", 140, "f8d035695aeba297ac17252602989eb2f3756b4364ee23d5e9715abf4da80719"),
        new("047", 59, "9a4ca77085652c81087d1b05b279d23aa68e75e92b38cee53b458a717567d119", "xml:foo"),
        new("048", 88, "6f5ef7f5b2dcf696d84749898c3e523cfd4f9e96fc8a1d95a73022ae56dd2986", "x")
    ];
    private sealed record Event(string Kind, string Name, string LocalName, string Prefix,
        string Namespace, string Value, int Depth, string? DefaultBinding, string? ABinding,
        string? XmlBinding, string? XmlnsBinding);
    private sealed record RouteResult(string Route, string? OutputBase64, bool Matched,
        string Detail, Event[] SourceEvents, Event[] OutputEvents,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StreamOutputResult? StreamOutput = null);
    private sealed record StreamOutputResult(string OutputBase64, bool Matched, string Detail,
        Event[] OutputEvents, long BytesWritten, long CompletedWriteBytes, long DestinationLength,
        TokenRereadResult TokenReread,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TokenRereadResult? SyncTokenReread = null);
    private sealed record TokenObservation(string Kind, string Name, string Value, string NamespaceUri,
        bool? HasExpandedName);
    private sealed record TokenRereadResult(bool Matched, string Detail, bool EOF,
        TokenObservation[] Tokens, long BytesProcessed, ulong CompletedReadBytes, bool? HasUtf8Preamble);
    private static TokenRereadResult TokenRereadNotReached(bool synchronous = false) =>
        new(false, (synchronous ? "Sync token" : "Token") + " reread not reached: stream writer must complete successfully.", false, [], 0, 0, null);

    internal static int Run(string[] args) => Run(args, Console.Error);

    internal static int Run(string[] args, TextWriter errorOutput)
    {
        ArgumentNullException.ThrowIfNull(errorOutput);
        bool publicReader = args.Length > 3 && string.Equals(args[3], "--public-reader", StringComparison.Ordinal);
        int optionStart = publicReader ? 4 : 3;
        if (args.Length < 3 || args.Length > optionStart + 2
            || (args.Length > optionStart && !string.Equals(args[optionStart], "--stream-output", StringComparison.Ordinal))
            || (args.Length > optionStart + 1 && !string.Equals(args[optionStart + 1], "--sync-token-reread", StringComparison.Ordinal)))
        {
            errorOutput.WriteLine("Usage: XmlConformance --namespace-copy <absolute-corpus-xmlconf-root> <new-report.json> [--public-reader] [--stream-output [--sync-token-reread]]");
            return 2;
        }
        bool streamOutput = args.Length > optionStart;
        bool syncTokenReread = args.Length > optionStart + 1;
        try
        {
            Require(Path.IsPathFullyQualified(args[1]), "Corpus root must be absolute.");
            Require(!File.Exists(args[2]) && !Directory.Exists(args[2]), "Report already exists.");
            string root = Path.GetFullPath(args[1]);
            var snapshot = new MatrixSnapshot(root);
            byte[] Read(string file, int length, string hash)
            {
                byte[] bytes = snapshot.Read(new Uri(Path.Combine(root, Relative, file)));
                Require(bytes.Length == length && string.Equals(Hash(bytes), hash, StringComparison.Ordinal), "Length/SHA-256 mismatch: " + file);
                return bytes;
            }
            Read("rmt-ns10.xml", 7383, "c853f87e10180879e95bd1f924e91c9abd3d277acb654259d4479094dcb4d54e");
            // Finish authentication of ALL retained bytes before any parsing or decoding.
            var inputs = Pins.Select(p => (Pin: p, Bytes: Read(p.Id + ".xml", p.Length, p.Sha256))).ToArray();
            var results = inputs.Select(x => new
            {
                Id = x.Pin.CatalogId, InputSha256 = x.Pin.Sha256,
                Routes = new[] { "stream", "nonseekable-short-read", "text-reader-strict-utf8" }
                    .Select(route => Execute(x.Pin, x.Bytes, route, streamOutput, syncTokenReread, publicReader)).ToArray()
            }).ToArray();
            var report = new
            {
                Mode = "namespace-copy", Schema = "namespace-copy-v1",
                RoutingContract = MatrixEngineIdentity.RoutingContract,
                ReaderBackend = publicReader ? MatrixEngineIdentity.OwnedBackend : MatrixEngineIdentity.HistoricalBackend,
                EngineIdentity = MatrixEngineIdentity.Capture("production", productionNativeReader: !publicReader),
                CatalogSha256 = "c853f87e10180879e95bd1f924e91c9abd3d277acb654259d4479094dcb4d54e",
                Projection = "Root subtree only, including explicit xmlns, attributes and whitespace; empty elements normalized to start/end. Prolog, outside-root comments and whitespace omitted.",
                Limitations = "Ten pinned originals, two with source-only internal subsets omitted from projection; syntax and namespace semantics only, not DTD validity; not a generic translator, experimental writer adoption, backend readiness or certification.",
                Results = results
            };
            object selectedReport = report;
            if (publicReader) selectedReport = new
            {
                report.Mode, Schema = "namespace-copy-public-v1", Profile = "public-default-reader",
                report.RoutingContract, report.ReaderBackend, report.EngineIdentity,
                report.CatalogSha256, report.Projection, report.Limitations, report.Results
            };
            using var bounded = new MatrixSnapshot.BoundedReport();
            JsonSerializer.Serialize(bounded, selectedReport, s_indentedJson);
            using var output = new FileStream(args[2], FileMode.CreateNew, FileAccess.Write, FileShare.None);
            bounded.Position = 0;
            bounded.CopyTo(output);
            return results.Any(r => r.Routes.Any(route => !route.Matched || (streamOutput
                && (route.StreamOutput?.Matched != true || route.StreamOutput?.TokenReread.Matched != true))
                || (syncTokenReread && route.StreamOutput?.SyncTokenReread?.Matched != true))) ? 1 : 0;
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            errorOutput.WriteLine(e.Message);
            return 2;
        }
    }

    private static XmlSerializerOptions ReaderOptions(bool allowDtd) => new() { AllowDtd = allowDtd, MaxDepth = 8 };

    private static RouteResult Execute(Pin pin, byte[] bytes, string route, bool streamOutput, bool syncTokenReread, bool publicReader)
    {
        var source = new List<Event>();
        var emitted = new List<Event>();
        byte[]? output = null;
        StreamOutputResult? streamed = streamOutput
            ? new("", false, "Stream replay not reached: source Capture must succeed through EOF.", [], 0, 0, 0, TokenRereadNotReached(), syncTokenReread ? TokenRereadNotReached(true) : null)
            : null;
        try
        {
            // CreateReader uses the production rejecting resolver and unchanged bounded defaults.
            var options = ReaderOptions(pin.DocumentType is not null);
            using Stream input = string.Equals(route, "nonseekable-short-read", StringComparison.Ordinal) ? new ShortReadStream(bytes, 3) : new MemoryStream(bytes, false);
            using var text = new StringReader(new UTF8Encoding(false, true).GetString(bytes));
            using var reader = publicReader
                ? string.Equals(route, "text-reader-strict-utf8", StringComparison.Ordinal) ? options.CreateReader(text) : options.CreateReader(input)
                : string.Equals(route, "text-reader-strict-utf8", StringComparison.Ordinal) ? HistoricalNativeReaderFactory.CreateReader(text, options) : HistoricalNativeReaderFactory.CreateReader(input, options);
            var sink = new Sink();
            var writer = new Utf8XmlWriter(sink, 8, 128, 8, 4096, namespaceMode: true);
            Capture(reader, source, writer, pin.DocumentType);
            var expected = Expected(pin.Id);
            if (streamOutput) streamed = ReplayAsync(source, expected, syncTokenReread, publicReader).GetAwaiter().GetResult();
            writer.Complete();
            output = sink.Bytes();
            var outputOptions = ReaderOptions(false);
            using var outputInput = new MemoryStream(output, false);
            using var reread = publicReader ? outputOptions.CreateReader(outputInput) : HistoricalNativeReaderFactory.CreateReader(outputInput, outputOptions);
            Capture(reread, emitted, null);
            bool matched = source.SequenceEqual(expected) && emitted.SequenceEqual(expected);
            return new(route, Convert.ToBase64String(output), matched,
                matched ? "Independent source and output oracle matched through EOF." : "Independent semantic oracle mismatch.", source.ToArray(), emitted.ToArray(), streamed);
        }
        catch (Exception e) when (e is XmlProcessingException or XmlException or InvalidOperationException or ArgumentException or IOException or InvalidDataException)
        {
            return new(route, output is null ? null : Convert.ToBase64String(output), false, e.Message, source.ToArray(), emitted.ToArray(), streamed);
        }
    }

    private static async Task<StreamOutputResult> ReplayAsync(List<Event> source, Event[] expected, bool syncTokenReread, bool publicReader)
    {
        // Fixed, non-expandable destination, independent of the baseline sink.
        using var destination = new MemoryStream(new byte[4096], 0, 4096, true, true);
        destination.SetLength(0);
        var writer = new Utf8XmlStreamWriter(destination, 8, 128, 8, 4096, 4096, namespaceMode: true);
        var emitted = new List<Event>();
        bool matched = false;
        var tokenReread = TokenRereadNotReached();
        TokenRereadResult? synchronousReread = syncTokenReread ? TokenRereadNotReached(true) : null;
        string detail;
        try
        {
            // Replay actual captured events only after successful Capture EOF.
            foreach (var item in source)
            {
                switch (item.Kind)
                {
                    case "element": await writer.StartElementAsync(item.Name); break;
                    case "attribute": await writer.AttributeAsync(item.Name, item.Value); break;
                    case "text": await writer.TextAsync(item.Value); break;
                    case "end": await writer.EndElementAsync(); break;
                    default: throw new InvalidDataException("Unexpected captured event: " + item.Kind);
                }
            }
            await writer.CompleteAsync();
            tokenReread = await RereadTokensAsync(destination, expected);
            if (syncTokenReread) synchronousReread = await RereadTokensAsync(destination, expected, synchronous: true);
            // Selected-profile reread and writer counters remain mandatory even if token reread failed.
            var options = ReaderOptions(false);
            destination.Position = 0;
            using var reader = publicReader ? options.CreateReader(destination) : HistoricalNativeReaderFactory.CreateReader(destination, options);
            Capture(reader, emitted, null);
            matched = source.SequenceEqual(expected) && emitted.SequenceEqual(expected)
                && writer.BytesWritten == writer.CompletedWriteBytes
                && writer.CompletedWriteBytes == destination.Length;
            detail = matched ? "Independent stream output oracle and byte counters matched through EOF."
                : "Independent stream output oracle or byte counter mismatch.";
        }
        catch (Exception e) when (e is XmlProcessingException or XmlException or InvalidOperationException or ArgumentException or IOException or InvalidDataException or NotSupportedException or FormatException)
        {
            detail = e.Message;
        }
        return new(Convert.ToBase64String(destination.ToArray()), matched, detail, emitted.ToArray(),
            writer.BytesWritten, writer.CompletedWriteBytes, destination.Length, tokenReread, synchronousReread);
    }

    private static Task<TokenRereadResult> RereadTokensAsync(MemoryStream destination, Event[] expected, bool synchronous = false)
    {
        destination.Position = 0;
        byte[] bytes = destination.ToArray();
        var tokens = new List<(CanonicalTokenKind Kind, string Name, string LocalName, string Value, string NamespaceUri)>();
        var bindings = new List<(int Depth, string Prefix, string Uri)>();
        var pendingAttrs = new List<(string Name, string LocalName, string Prefix, string Value, bool IsNs)>();
        string? pendingElemName = null;
        string? pendingElemLocal = null;
        string? pendingElemPrefix = null;
        int pendingDepth = 0;

        string ResolveNs(string prefix, bool isAttr)
        {
            if (isAttr && prefix.Length == 0) return "";
            if (string.Equals(prefix, "xml", StringComparison.Ordinal)) return "http://www.w3.org/XML/1998/namespace";
            for (int i = bindings.Count - 1; i >= 0; i--)
                if (string.Equals(bindings[i].Prefix, prefix, StringComparison.Ordinal))
                    return bindings[i].Uri;
            return "";
        }

        void FlushStart()
        {
            if (pendingElemName is null) return;
            tokens.Add((CanonicalTokenKind.StartElement, pendingElemName, pendingElemLocal!, "", ResolveNs(pendingElemPrefix!, isAttr: false)));
            foreach (var attr in pendingAttrs)
            {
                tokens.Add(attr.IsNs
                    ? (CanonicalTokenKind.NamespaceDeclaration, attr.Name, attr.LocalName, attr.Value, Xmlns)
                    : (CanonicalTokenKind.Attribute, attr.Name, attr.LocalName, attr.Value, ResolveNs(attr.Prefix, isAttr: true)));
            }
            pendingElemName = null;
            pendingElemLocal = null;
            pendingElemPrefix = null;
            pendingAttrs.Clear();
        }

        bool eof = false;
        string? fault = null;
        long bytesProcessed = 0;
        bool hasPreamble = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        try
        {
            var opts = new Utf8XmlReaderOptions { MaxDepth = 8, MaxAttributes = 8, MaxNameLength = 128 };
            var state = new Utf8XmlReaderState(opts);
            var buf = new byte[Math.Max(bytes.Length, 3)];
            int buffered = 0;
            int offset = 0;
            while (true)
            {
                int take = Math.Min(3, bytes.Length - offset);
                if (take > 0)
                {
                    bytes.AsSpan(offset, take).CopyTo(buf.AsSpan(buffered));
                    offset += take;
                    buffered += take;
                }
                bool final = offset == bytes.Length;
                var reader = new Utf8XmlReader(buf.AsSpan(0, buffered), isFinalBlock: final, state);
                while (reader.Read())
                {
                    switch (reader.TokenType)
                    {
                        case XmlTokenType.StartElement:
                            FlushStart();
                            pendingElemName = reader.GetName();
                            pendingElemLocal = reader.GetLocalName();
                            pendingElemPrefix = reader.GetPrefix();
                            pendingDepth = reader.CurrentDepth;
                            pendingAttrs.Clear();
                            break;
                        case XmlTokenType.Attribute:
                            string attrName = reader.GetName();
                            string attrLocal = reader.GetLocalName();
                            string attrPrefix = reader.GetPrefix();
                            string attrVal = reader.GetString();
                            bool isNs = string.Equals(attrName, "xmlns", StringComparison.Ordinal) ||
                                string.Equals(attrPrefix, "xmlns", StringComparison.Ordinal);
                            if (isNs)
                            {
                                string declPrefix = string.Equals(attrName, "xmlns", StringComparison.Ordinal) ? "" : attrLocal;
                                bindings.Add((pendingDepth, declPrefix, attrVal));
                            }
                            pendingAttrs.Add((attrName, attrLocal, attrPrefix, attrVal, isNs));
                            break;
                        case XmlTokenType.EndElement:
                            FlushStart();
                            string endName = reader.GetName();
                            string endLocal = reader.GetLocalName();
                            string endPrefix = reader.GetPrefix();
                            tokens.Add((CanonicalTokenKind.EndElement, endName, endLocal, "", ResolveNs(endPrefix, isAttr: false)));
                            int poppedDepth = reader.CurrentDepth + 1;
                            while (bindings.Count > 0 && bindings[^1].Depth >= poppedDepth)
                                bindings.RemoveAt(bindings.Count - 1);
                            break;
                        case XmlTokenType.Text:
                        case XmlTokenType.Whitespace when reader.CurrentDepth > 0:
                            FlushStart();
                            string text = reader.GetString();
                            if (tokens.Count > 0 && tokens[^1].Kind == CanonicalTokenKind.Text)
                                tokens[^1] = tokens[^1] with { Value = tokens[^1].Value + text };
                            else
                                tokens.Add((CanonicalTokenKind.Text, "", "", text, ""));
                            break;
                    }
                }
                if (final) FlushStart();
                int consumed = (int)reader.BytesConsumed;
                bytesProcessed += consumed;
                state = reader.CurrentState;
                int leftover = buffered - consumed;
                if (leftover > 0 && consumed > 0) buf.AsSpan(consumed, leftover).CopyTo(buf);
                buffered = leftover;
                if (final) break;
            }
            eof = true;
        }
        catch (Exception e) when (e is XmlProcessingException or XmlException or InvalidOperationException or ArgumentException or IOException or InvalidDataException or NotSupportedException or FormatException)
        {
            fault = e.Message;
        }
        var projection = expected.Select(item => (item.Kind switch
        {
            "element" => CanonicalTokenKind.StartElement,
            "end" => CanonicalTokenKind.EndElement,
            "text" => CanonicalTokenKind.Text,
            "attribute" when string.Equals(item.Namespace, Xmlns, StringComparison.Ordinal) => CanonicalTokenKind.NamespaceDeclaration,
            "attribute" => CanonicalTokenKind.Attribute,
            _ => throw new InvalidDataException("Unexpected expected event: " + item.Kind)
        }, item.Name, item.LocalName, item.Value, item.Namespace)).ToArray();
        var observations = tokens.Select((token, index) => new TokenObservation(
            token.Kind.ToString(), token.Name, token.Value, token.NamespaceUri,
            token.Kind is CanonicalTokenKind.StartElement or CanonicalTokenKind.EndElement
                or CanonicalTokenKind.Attribute or CanonicalTokenKind.NamespaceDeclaration
                ? index < expected.Length && string.Equals(token.LocalName, expected[index].LocalName, StringComparison.Ordinal) &&
                  string.Equals(token.NamespaceUri, expected[index].Namespace, StringComparison.Ordinal)
                : (bool?)null)).ToArray();
        bool matched = eof && tokens.SequenceEqual(projection)
            && observations.All(token => token.HasExpandedName is not false)
            && bytesProcessed == destination.Length
            && !hasPreamble;
        _ = synchronous;
        return Task.FromResult(new TokenRereadResult(matched, fault ?? (matched ? "Independent token oracle, expanded names and byte counters matched through terminal null."
            : "Independent token oracle, expanded name, byte counter or preamble mismatch."), eof,
            observations, bytesProcessed, (ulong)bytesProcessed, hasPreamble));
    }

    private static void Capture(CoreXmlReader r, List<Event> events, Utf8XmlWriter? writer, string? documentType = null)
    {
        bool sawDocumentType = false;
        bool sawRoot = false;
        void Add(string kind) => events.Add(new(kind, r.Name, r.LocalName, r.Prefix, r.NamespaceURI,
            r.Value, r.Depth, r.LookupNamespace(""), r.LookupNamespace("a"), r.LookupNamespace("xml"), r.LookupNamespace("xmlns")));
        while (r.Read())
        {
            switch (r.NodeType)
            {
                case CoreXmlNodeType.DocumentType:
                    Require(documentType is not null && !sawDocumentType && !sawRoot && r.Depth == 0
                        && string.Equals(r.Name, documentType, StringComparison.Ordinal), "Unexpected DocumentType.");
                    Require(r.GetAttribute("PUBLIC") is null && r.GetAttribute("SYSTEM") is null,
                        "External DocumentType identifiers are prohibited.");
                    sawDocumentType = true;
                    break; // The authenticated internal subset is not part of the root projection.
                case CoreXmlNodeType.Element:
                    if (r.Depth == 0)
                    {
                        Require(!sawRoot && (documentType is null || sawDocumentType), "Missing or misplaced DocumentType/root.");
                        sawRoot = true;
                    }
                    Add("element");
                    writer?.StartElement(r.Name);
                    bool empty = r.IsEmptyElement;
                    if (r.MoveToFirstAttribute())
                    {
                        do { Add("attribute"); writer?.Attribute(r.Name, r.Value); } while (r.MoveToNextAttribute());
                        r.MoveToElement();
                    }
                    if (empty) { Add("end"); writer?.EndElement(); }
                    break;
                case CoreXmlNodeType.EndElement:
                    Add("end"); writer?.EndElement(); break;
                case CoreXmlNodeType.Text:
                case CoreXmlNodeType.Whitespace:
                case CoreXmlNodeType.SignificantWhitespace:
                    if (r.Depth > 0)
                    {
                        events.Add(new("text", "", "", "", "", r.Value, r.Depth,
                            r.LookupNamespace(""), r.LookupNamespace("a"), r.LookupNamespace("xml"), r.LookupNamespace("xmlns")));
                        writer?.Text(r.Value);
                    }
                    break;
                case CoreXmlNodeType.XmlDeclaration:
                case CoreXmlNodeType.Comment:
                    Require(r.Depth == 0, "Unexpected in-root lexical node."); break;
                default: throw new InvalidDataException("Unexpected node: " + r.NodeType);
            }
        }
        Require(r.EOF, "Reader failed to reach EOF.");
        Require(documentType is null || sawDocumentType, "Required DocumentType missing.");
    }

    private static Event[] Expected(string id)
    {
        var events = new List<Event>();
        bool prefixed = string.Equals(id, "024", StringComparison.Ordinal);
        string name = prefixed ? "a:foo" : "foo";
        string prefix = prefixed ? "a" : "";
        string rootNs = id is "020" or "027" ? "" : Ns;
        string defaultNs = id is "021" or "022" ? Ns : "";
        string? a = id is "020" or "024" ? Ns : null;
        void Add(string kind, string n, string local, string p, string ns, string value, int depth, string d, string? binding)
            => events.Add(new(kind, n, local, p, ns, value, depth, d, binding, Xml, Xmlns));
        void Element(string kind, int depth, string ns, string d, string? binding)
            => Add(kind, name, "foo", prefix, ns, "", depth, d, binding);
        void Declaration(int depth, string value, string d, string? binding)
            => Add("attribute", id is "020" or "024" ? "xmlns:a" : "xmlns",
                id is "020" or "024" ? "a" : "xmlns", id is "020" or "024" ? "xmlns" : "", Xmlns, value, depth, d, binding);
        if (string.Equals(id, "047", StringComparison.Ordinal))
        {
            Add("element", "xml:foo", "foo", "xml", Xml, "", 0, "", null);
            Add("end", "xml:foo", "foo", "xml", Xml, "", 0, "", null);
            return events.ToArray();
        }
        if (string.Equals(id, "048", StringComparison.Ordinal))
        {
            Add("element", "x", "x", "", "", "", 0, "", null);
            Add("attribute", "xml:foo", "foo", "xml", Xml, "", 1, "", null);
            Add("end", "x", "x", "", "", "", 0, "", null);
            return events.ToArray();
        }
        if (string.Equals(id, "028", StringComparison.Ordinal))
        {
            Add("element", "foo", "foo", "", "", "", 0, "", null);
            Add("attribute", "xmlns:xml", "xml", "xmlns", Xmlns, Xml, 1, "", null);
            Add("end", "foo", "foo", "", "", "", 0, "", null);
            return events.ToArray();
        }
        if (string.Equals(id, "034", StringComparison.Ordinal))
        {
            Add("element", "foo", "foo", "", "", "", 0, "", null);
            Add("attribute", "xmlns:xml2", "xml2", "xmlns", Xmlns, Ns, 1, "", null);
            Add("end", "foo", "foo", "", "", "", 0, "", null);
            return events.ToArray();
        }
        if (string.Equals(id, "040", StringComparison.Ordinal))
        {
            const string uri = "http://example.org/~wilbur";
            Add("element", "foo", "foo", "", uri, "", 0, uri, uri);
            Add("attribute", "xmlns:a", "a", "xmlns", Xmlns, uri, 1, uri, uri);
            Add("attribute", "xmlns", "xmlns", "", Xmlns, uri, 1, uri, uri);
            Add("text", "", "", "", "", "\n\n", 1, uri, uri);
            Add("element", "bar", "bar", "", uri, "", 1, uri, uri);
            Add("attribute", "a:attr", "attr", "a", uri, "1", 2, uri, uri);
            Add("attribute", "attr", "attr", "", "", "2", 2, uri, uri);
            Add("end", "bar", "bar", "", uri, "", 1, uri, uri);
            Add("text", "", "", "", "", "\n\n", 1, uri, uri);
            Add("end", "foo", "foo", "", uri, "", 0, uri, uri);
            return events.ToArray();
        }
        Element("element", 0, rootNs, defaultNs, a);
        if (string.Equals(id, "027", StringComparison.Ordinal))
        {
            Add("attribute", "xml:lang", "lang", "xml", Xml, "en", 1, "", null);
            Element("end", 0, rootNs, defaultNs, a);
            return events.ToArray();
        }
        Declaration(1, Ns, defaultNs, a);
        if (string.Equals(id, "020", StringComparison.Ordinal)) Add("attribute", "a:attr", "attr", "a", Ns, "1", 1, defaultNs, a);
        else
        {
            Add("text", "", "", "", "", "\n ", 1, defaultNs, a);
            string childNs = string.Equals(id, "021", StringComparison.Ordinal) ? "" : Other;
            string childDefault = prefixed ? "" : childNs;
            string? childA = prefixed ? Other : null;
            Element("element", 1, childNs, childDefault, childA);
            Declaration(2, childNs, childDefault, childA);
            Element("end", 1, childNs, childDefault, childA);
            Add("text", "", "", "", "", "\n", 1, defaultNs, a);
        }
        Element("end", 0, rootNs, defaultNs, a);
        return events.ToArray();
    }

    private sealed class Sink : IBufferWriter<byte>
    {
        private readonly byte[] buffer = new byte[4096];
        private int count;
        public void Advance(int n) { Require(n >= 0 && n <= buffer.Length - count, "Sink quota exceeded."); count += n; }
        public Memory<byte> GetMemory(int sizeHint = 0) { Require(Math.Max(1, sizeHint) <= buffer.Length - count, "Sink quota exceeded."); return buffer.AsMemory(count); }
        public Span<byte> GetSpan(int sizeHint = 0) => GetMemory(sizeHint).Span;
        internal byte[] Bytes() => buffer.AsSpan(0, count).ToArray();
    }
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidDataException(message); }
}

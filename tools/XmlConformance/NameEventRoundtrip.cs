using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Xml;
using System.Text.Xml.Serialization.Metadata;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml.Internal.Writer;
using System.Xml;
using XmlTools.Shared.HistoricalNativeReader;

namespace XmlConformance;

internal static class NameEventRoundtrip
{
    private const string ArchiveHash = "f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb";
    private const string PinsHash = "9285c904addeaf708a3c595d39dd54458b67768815ca4f676176d422bec0000c";
    private const int FileLimit = 1024 * 1024;
    private static readonly JsonSerializerOptions s_indentedJson = new() { WriteIndented = true };
    private sealed record Pin(string Id, string Path, string Sha256);
    private sealed record Event(string Kind, string Name, string LocalName, string Prefix,
        string Namespace, string Value, int Depth);
    private sealed record Witness(string Placement, string Name);

    internal static int Run(string[] args)
    {
        // Options are positional and opt-in: never interpret an option as a file path.
        bool publicEvidence = args.Length == 5 && string.Equals(args[4], "--public-name-evidence", StringComparison.Ordinal);
        bool streamWriter = args.Length == 6 && string.Equals(args[4], "--utf8-writer-roundtrip", StringComparison.Ordinal) && string.Equals(args[5], "--stream-writer", StringComparison.Ordinal);
        bool utf8WriterRoundtrip = (args.Length == 5 && string.Equals(args[4], "--utf8-writer-roundtrip", StringComparison.Ordinal)) || streamWriter;
        bool textReader = publicEvidence || (args.Length == 6 && string.Equals(args[4], "--production-output-reread", StringComparison.Ordinal) && string.Equals(args[5], "--text-reader", StringComparison.Ordinal));
        bool productionOutputReread = (args.Length == 5 && string.Equals(args[4], "--production-output-reread", StringComparison.Ordinal)) || textReader;
        bool linqPaths = publicEvidence || (args.Length == 6 && string.Equals(args[4], "--dependency-paths", StringComparison.Ordinal) && string.Equals(args[5], "--linq-paths", StringComparison.Ordinal));
        bool dependencyTextReader = publicEvidence || (args.Length == 6 && string.Equals(args[4], "--dependency-paths", StringComparison.Ordinal) && string.Equals(args[5], "--text-reader", StringComparison.Ordinal));
        bool dependencyPaths = (args.Length == 5 && string.Equals(args[4], "--dependency-paths", StringComparison.Ordinal)) || linqPaths || dependencyTextReader;
        bool memberRoundtrip = publicEvidence || (args.Length == 6 && string.Equals(args[4], "--metadata-paths", StringComparison.Ordinal) && string.Equals(args[5], "--member-roundtrip", StringComparison.Ordinal));
        bool scalarRoundtrip = publicEvidence || (args.Length == 7 && string.Equals(args[4], "--metadata-paths", StringComparison.Ordinal) && string.Equals(args[5], "--root-metadata", StringComparison.Ordinal) && string.Equals(args[6], "--scalar-roundtrip", StringComparison.Ordinal));
        bool rootMetadata = (args.Length == 6 && string.Equals(args[4], "--metadata-paths", StringComparison.Ordinal) && string.Equals(args[5], "--root-metadata", StringComparison.Ordinal)) || scalarRoundtrip;
        bool metadataPaths = (args.Length == 5 && string.Equals(args[4], "--metadata-paths", StringComparison.Ordinal)) || rootMetadata || memberRoundtrip;
        if ((args.Length != 4 && !dependencyPaths && !metadataPaths && !productionOutputReread && !utf8WriterRoundtrip) || !string.Equals(args[0], "--name-event-roundtrip"
, StringComparison.Ordinal) || args.Skip(1).Take(3).Any(a => string.IsNullOrWhiteSpace(a) || a.StartsWith('-')))
        {
            Console.Error.WriteLine("Usage: XmlConformance --name-event-roundtrip <original.zip> <pins.json> <new-report.json> [--public-name-evidence | --dependency-paths [--linq-paths | --text-reader] | --metadata-paths [--root-metadata [--scalar-roundtrip] | --member-roundtrip] | --production-output-reread [--text-reader] | --utf8-writer-roundtrip [--stream-writer]]");
            return 2;
        }
        try
        {
            // Refuse an existing report before parsing XML; CreateNew below also closes the race.
            Require(!File.Exists(args[3]) && !Directory.Exists(args[3]), "Report destination already exists.");
            byte[] pinsBytes = Snapshot(args[2], FileLimit);
            Require(string.Equals(Hash(pinsBytes), PinsHash, StringComparison.Ordinal), "Pins SHA-256 mismatch.");
            using var pinsDocument = JsonDocument.Parse(pinsBytes);
            var pins = pinsDocument.RootElement.GetProperty("Cases").EnumerateArray()
                .Select(p => new Pin(p.GetProperty("Id").GetString()!, p.GetProperty("Path").GetString()!,
                    p.GetProperty("Sha256").GetString()!)).ToArray();
            Require(pins.Length == 313, "Expected exactly 313 pins.");
            Require(pins.Select(p => p.Id).Distinct(StringComparer.Ordinal).Count() == pins.Length
                && pins.Select(p => p.Path).Distinct(StringComparer.Ordinal).Count() == pins.Length,
                "Duplicate pin ID or path.");
            foreach (var pin in pins) Require(SafePath(pin.Path) && pin.Id.Length != 0, "Unsafe pin.");
            // Reuse the complete bounded ZIP layout and exact archive authentication checks.
            using var authenticated = new MatrixArchiveVerification(args[1], ArchiveHash);
            var inputs = new List<(Pin Pin, byte[] Bytes)>();
            long total = 0;
            foreach (var pin in pins)
            {
                var entry = authenticated.GetFile("xmlconf/" + pin.Path);
                Require(entry.Length <= FileLimit, "Member exceeds limit.");
                using var stream = entry.Open();
                byte[] bytes = new byte[checked((int)entry.Length)];
                stream.ReadExactly(bytes);
                Require(stream.ReadByte() == -1 && string.Equals(Hash(bytes), pin.Sha256, StringComparison.Ordinal), "Member size/SHA mismatch: " + pin.Id);
                total += bytes.Length;
                Require(total <= 32 * FileLimit, "Selected inputs exceed aggregate limit.");
                inputs.Add((pin, bytes));
            }
            // Authenticate and bound every selected input before any XML processing.
            var results = inputs.Select(x =>
            {
                // Observe the authenticated original, even when the writer projection fails.
                var paths = dependencyPaths ? NameDependencyPaths.Observe(x.Bytes, linqPaths, dependencyTextReader, publicEvidence) : null;
                return Execute(x.Pin, x.Bytes, metadataPaths, rootMetadata, productionOutputReread, utf8WriterRoundtrip, scalarRoundtrip, memberRoundtrip, textReader, streamWriter, publicEvidence) with { DependencyPaths = paths };
            }).ToArray();
            var report = new
            {
                Schema = publicEvidence ? "name-event-roundtrip-public-v1" : streamWriter ? "name-event-roundtrip-utf8-writer-v2" : memberRoundtrip ? "name-event-roundtrip-member-v1" : scalarRoundtrip ? "name-event-roundtrip-scalar-v1" : utf8WriterRoundtrip ? "name-event-roundtrip-utf8-writer-v1" : textReader ? "name-event-roundtrip-production-output-v2" : productionOutputReread ? "name-event-roundtrip-production-output-v1" : rootMetadata ? "name-event-roundtrip-metadata-v2" : metadataPaths ? "name-event-roundtrip-metadata-v1" : dependencyTextReader ? "name-event-roundtrip-v4" : linqPaths ? "name-event-roundtrip-v3" : dependencyPaths ? "name-event-roundtrip-v2" : "name-event-roundtrip-v1", ArchiveSha256 = ArchiveHash, PinsSha256 = PinsHash,
                RoutingContract = MatrixEngineIdentity.RoutingContract,
                HistoricalReaderProvenance = new {
                    ReaderBackend = MatrixEngineIdentity.HistoricalBackend,
                    Identity = MatrixEngineIdentity.Capture("production", productionNativeReader: true),
                    LegacyLogicalKeys = "When present: ProductionReader/ProductionTextReader and Dom/LinqViaProductionReader in non-public schemas, ProductionOutputReread/ProductionOutputTextReader in non-public schemas; Utf8WriterRoundtrip.ProductionOutputReread in every schema; NativeControls and NativeOutputReread in public schema. These are historical nonshipping controls, not shipping factories. ViaCandidateReader stays experimental in every schema."
                },
                OwnedExceptionType = typeof(XmlProcessingException).FullName,
                Projection = "Actual reader root copied directly by the Core-owned CoreUtf8XmlWriter direct-constructor profile through CoreXmlWriter.WriteNode; internal-subset PIs lifted into prolog and document PIs emitted with structured WriteProcessingInstruction. No DTD copy, raw emission, or input rewriting. Framework tree loaders retain a nonshipping synchronous framework-reader bridge over Core root subtrees; it adds no parser, fallback, schema metadata or async support, and the existing Core using scopes own disposal.",
                StatusSemantics = publicEvidence
                    ? "Current public evidence requires the unchanged direct-constructor baseline and experimental source-reader controls plus actual public default Stream/TextReader literal admission and output projection through EOF, accepted root/member metadata and matched typed scalar/member roundtrips. NativeControls, NativeOutputReread and NativeNameControls are independently executed residual controls, never public pass credit. Framework tree routes are pipeline observations; rejection is not parser-only attribution. Missing evidence, harness errors or any current public rejection force exit 1. No execution provenance or backend readiness is implied."
                    : "pass requires source/copy/output EOF, equal projected events, and at least one actual non-native PI/element/attribute witness. no target witness requires the same EOF/event checks but is not writer success. fail means processing or comparison failed; partial observations are not success. Exit 0 means no failed rows, not that every row passed; exit 1 means failed rows; exit 2 means bounded validation/I/O refusal."
                    + (dependencyPaths ? " A dependency route classified as harness-error also forces exit 1; route rejection is observation only and earns no pass credit." : "")
                    + (dependencyTextReader ? " Missing, harness-error or unequal direct stream/TextReader classifications force exit 1. Paired accepted requires exact Root and both EOF; paired policy-excluded requires equal nonnull policy reasons. Paired rejected is observational only." : "")
                    + (metadataPaths ? " Missing metadata evidence or a metadata harness-error forces exit 1. Metadata acceptance/rejection is observation only, not writer credit." : "")
                    + (rootMetadata ? " Missing root metadata evidence or a root metadata harness-error also forces exit 1." : "")
                    + (memberRoundtrip ? " Missing member evidence or any failure after exact member construction forces exit 1; constructor exact XmlProcessingException/exact ArgumentException rejection is observational only." : "")
                    + (scalarRoundtrip ? " ScalarRoundtrip requires both independent checks to match or an actual scalar metadata constructor exact XmlProcessingException/exact ArgumentException rejection; missing, not-reached and all subsequent failures force exit 1." : "")
                    + (productionOutputReread ? " Missing, not-reached, projection-mismatch or harness-error output observations force exit 1. Native XmlException rejection is observation only, not pass/closure; exit 0 can include rejections." : "")
                    + (textReader ? " Paired mode also requires independent TextReader evidence classified matched or xml-exception-rejection and identical route classifications; disagreement forces exit 1 without suppressing baseline failures." : "")
                    + (streamWriter ? " StreamWriterRoundtrip requires completion, flush, both counters equal actual length, exact bytes and qualified baseline candidate semantics; missing, partial, mismatch or failed pairs force exit 1." : "")
                    + (utf8WriterRoundtrip ? " Shipping writer completion and exact candidate projection are mandatory in addition to the baseline. Missing, not-reached, writer-failure, candidate-failure, mismatch or harness-error forces exit 1. Native XML rejection is observational, not name attribution or pass credit." : ""),
                Limitations = publicEvidence
                    ? "Finite authenticated 313 originals only. ProductionReader and ProductionTextReader mean current owned public defaults; NativeControls explicitly use the nonshipping HistoricalNativeReaderFactory with identical options. Dom/Linq ViaCandidateReader remain raw experimental reader subtree pipelines, including inside NativeControls. Native name controls invoke actual XmlConvert.VerifyName and System.Xml.XmlWriter, not public metadata rejection. Scalar/member wires are fresh bounded sentinel documents with explicit metadata, not source-document fidelity. No generator, DOM fidelity, async transport, certification or backend adoption claim. Historical schemas and direct-constructor/token output routes remain separate."
                    : "Finite original XML 1.0 name fixtures only. Source and output use StandardXmlReader through EOF without external I/O. Non-native means rejected by System.Xml name validation, not a native parser comparison. The independent Python verifier owns the lexical oracle; C# reports only actual semantic witnesses, with no expected-location guesses. DTD declarations/comments are not projected witnesses. Not production/backend readiness or certification."
                    + (dependencyPaths ? " DependencyPaths observes each authenticated original byte array, not projected writer output: direct production reader, System.Xml.XmlDocument over the production-reader root subtree, and System.Xml.XmlDocument over the candidate-reader root subtree. Only source readers process the document type; DOM routes require subtree and source EOF. These independent route outcomes do not identify the cause of native or DOM rejection, prove DOM fidelity, or expand writer pass criteria." : "")
                    + (dependencyTextReader ? " ProductionTextReader strictly UTF-8 decodes the authenticated original with no BOM removal or declaration guessing, then uses a fresh selected-profile reader (historical nonshipping control in legacy schemas, owned public factory in public schema) with the direct stream route's DTD, rejecting resolver and limits. This is decoded-character observation, not stream encoding credit or a tree route." : "")
                    + (linqPaths ? " Two additional independent routes load XDocument with PreserveWhitespace from fresh production/candidate root subtrees, never a DocumentType. Each requires subtree EOF, a nonnull XElement root and source EOF. LINQ root names report only expanded LocalName/NamespaceUri; lexical Name/Prefix are null. Rejection is observational, not whole-document fidelity or backend promotion." : "")
                    + (memberRoundtrip ? " MemberRoundtrip exercises real getter/setter members with explicit neutral-root metadata, bounded serialization, strict independent wire inspection and fresh deserialization. No prefix fidelity or readiness is claimed." : "")
                    + (metadataPaths ? " MetadataPaths probes public XmlPropertyInfo element/attribute members only after authenticated candidate source EOF and before copying. The root is an element-member probe, not root metadata. MetadataPaths itself exercises no getters, serialization or generator adoption." : "")
                    + (rootMetadata ? " RootMetadata separately probes the public XmlTypeInfo constructor for the single observed depth-zero element, with typeof(object), null activation and no properties. This is constructor identity observation only." : "")
                    + (scalarRoundtrip ? " ScalarRoundtrip separately serializes a fixed escaped string using explicit string metadata and the actual root expanded identity into at most 64 KiB. Production reader inspection through document EOF and fresh explicit-metadata deserialization independently examine the same bytes. Only wire length/hash are retained, not bytes. This is not original-document or namespace-prefix fidelity, generator credit or readiness." : "")
                    + (productionOutputReread ? " ProductionOutputReread uses the selected-profile reader (historical nonshipping control in legacy schemas, owned public factory in public schema) on exact bounded emitted bytes, DTD prohibited and no resolution. Full source-event equality is checked only after native EOF. XML rejection is not name attribution or backend readiness." : "")
                    + (textReader ? " ProductionOutputTextReader uses strict UTF-8 decoding of the same completed output array and a fresh selected-profile TextReader factory, not stream decoding. The writer emits no transport preamble, so no BOM removal or encoding heuristics are used. Independent rejection observations do not assert identical causes." : "")
                    + (utf8WriterRoundtrip ? " Utf8WriterRoundtrip independently replays only captured source events through shipping Utf8XmlWriter before direct-constructor copying, using lexical QNames and explicit xmlns attributes. Its exact completed bytes are reread independently by candidate and production readers. No full-document fidelity or backend readiness is established." : ""),
                Results = results
            };
            using var output = new FileStream(args[3], FileMode.CreateNew, FileAccess.Write, FileShare.None);
            JsonSerializer.Serialize(output, report, s_indentedJson);
            return results.Any(r => string.Equals(r.Status, "fail"
, StringComparison.Ordinal) || (publicEvidence && !PublicMatched(r))
                || (dependencyPaths && (r.DependencyPaths is not { } paths || HasHarnessFailure(paths, linqPaths)))
                || (dependencyTextReader && (r.DependencyPaths is not { } paired || HasTextReaderFailure(paired)))
                || (metadataPaths && (r.MetadataPaths is not { Length: > 0 } metadata
                    || metadata.Any(m => string.Equals(m.Classification, "harness-error", StringComparison.Ordinal))))
                || (memberRoundtrip && (r.MemberRoundtrip is not { Length: > 0 } members || members.Any(m => m.Roundtrip.Classification is not ("matched" or "xml-exception-rejection" or "argument-exception-rejection"))))
                || (rootMetadata && (r.RootMetadata is null || string.Equals(r.RootMetadata.Classification, "harness-error", StringComparison.Ordinal)))
                || (scalarRoundtrip && (r.ScalarRoundtrip is null || r.ScalarRoundtrip.Classification
                    is not ("matched" or "xml-exception-rejection" or "argument-exception-rejection")))
                || (streamWriter && r.StreamWriterRoundtrip is not { Classification: "matched" })
                || (utf8WriterRoundtrip && (r.Utf8WriterRoundtrip is not { Classification: "matched", ProductionOutputReread: { } native }
                    || native.Classification is not ("matched" or "xml-exception-rejection")))
                || (textReader && (r.ProductionOutputTextReader is null
                    || r.ProductionOutputTextReader.Classification is not ("matched" or "xml-exception-rejection")
                    || !string.Equals(r.ProductionOutputTextReader.Classification, r.ProductionOutputReread?.Classification, StringComparison.Ordinal)))
                || (productionOutputReread && (r.ProductionOutputReread is null
                    || r.ProductionOutputReread.Classification is not ("matched" or "xml-exception-rejection")))) ? 1 : 0;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or JsonException or XmlException)
        {
            Console.Error.WriteLine(e.Message);
            return 2;
        }
    }

    private sealed record Result(string Id, string Path, string InputSha256, string Status,
        string Detail, Witness[] ObservedLocations,
        Event[] SourceEvents, Event[] OutputEvents, string? OutputSha256, string? OutputBase64)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public NameDependencyPaths.Report? DependencyPaths { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public MetadataObservation[]? MetadataPaths { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public RootMetadataObservation? RootMetadata { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ScalarObservation? ScalarRoundtrip { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public MemberObservation[]? MemberRoundtrip { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ProductionOutputObservation? ProductionOutputReread { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ProductionOutputObservation? ProductionOutputTextReader { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ProductionOutputObservation? NativeOutputReread { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public NativeNameObservation[]? NativeNameControls { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Utf8WriterObservation? Utf8WriterRoundtrip { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public StreamWriterObservation? StreamWriterRoundtrip { get; init; }
    }

    private static bool PublicMatched(Result r) =>
        r.DependencyPaths is { ProductionReader.Classification: "accepted", ProductionTextReader.Classification: "accepted",
            NativeControls: { } native } && !HasHarnessFailure(native, true) && !HasTextReaderFailure(native)
        && r.MetadataPaths is { Length: > 0 } metadata && metadata.All(m => string.Equals(m.Classification, "accepted", StringComparison.Ordinal))
        && string.Equals(r.RootMetadata?.Classification, "accepted", StringComparison.Ordinal) && string.Equals(r.ScalarRoundtrip?.Classification, "matched"
, StringComparison.Ordinal) && r.MemberRoundtrip is { Length: > 0 } members && members.All(m => string.Equals(m.Roundtrip.Classification, "matched", StringComparison.Ordinal))
        && string.Equals(r.ProductionOutputReread?.Classification, "matched", StringComparison.Ordinal) && string.Equals(r.ProductionOutputTextReader?.Classification, "matched"
, StringComparison.Ordinal) && r.NativeNameControls is { Length: > 0 } controls && controls.All(c => c.XmlConvertRejected
            ? c.Writer.Classification is "xml-exception-rejection" or "argument-exception-rejection"
            : string.Equals(c.Writer.Classification, "accepted", StringComparison.Ordinal))
        && r.NativeOutputReread?.Classification is "matched" or "xml-exception-rejection";

    private static bool HasHarnessFailure(NameDependencyPaths.Report paths, bool linqPaths) => string.Equals(paths.ProductionReader.Classification, "harness-error", StringComparison.Ordinal) || string.Equals(paths.DomViaProductionReader.Classification, "harness-error"
, StringComparison.Ordinal) || string.Equals(paths.DomViaCandidateReader.Classification, "harness-error"
, StringComparison.Ordinal) || (linqPaths && (paths.LinqViaProductionReader is null || paths.LinqViaCandidateReader is null
            || string.Equals(paths.LinqViaProductionReader.Classification, "harness-error"
, StringComparison.Ordinal) || string.Equals(paths.LinqViaCandidateReader.Classification, "harness-error", StringComparison.Ordinal)));

    private static bool HasTextReaderFailure(NameDependencyPaths.Report paths)
    {
        var stream = paths.ProductionReader;
        var text = paths.ProductionTextReader;
        if (text is null || !string.Equals(text.Classification, stream.Classification, StringComparison.Ordinal)) return true;
        return text.Classification switch
        {
            "accepted" => stream.ReaderEOF != true || text.ReaderEOF != true
                || stream.Root is null || text.Root is null || stream.Root != text.Root,
            "policy-excluded" => stream.PolicyReason is null || !string.Equals(text.PolicyReason, stream.PolicyReason, StringComparison.Ordinal),
            "rejected" => false,
            _ => true
        };
    }

    private sealed record MetadataObservation(string Kind, string LocalName, string NamespaceUri,
        string Classification, string? ExceptionType, string? Detail);

    private static IEnumerable<Event> DistinctMembers(List<Event> source)
    {
        var seen = new HashSet<(string Kind, string LocalName, string Namespace)>();
        foreach (var item in source)
        {
            if (item.Kind is not ("element" or "attribute")
                || (string.Equals(item.Kind, "attribute", StringComparison.Ordinal) && string.Equals(item.Namespace, "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal))
                || !seen.Add((item.Kind, item.LocalName, item.Namespace))) continue;
            yield return item;
        }
    }

    private static MetadataObservation[] ObserveMetadata(List<Event> source)
    {
        var observations = new List<MetadataObservation>();
        foreach (var item in DistinctMembers(source))
        {
            string classification;
            string? exceptionType = null, detail = null;
            try
            {
                var kind = string.Equals(item.Kind, "element", StringComparison.Ordinal) ? XmlMemberKind.Element : XmlMemberKind.Attribute;
                var member = new XmlPropertyInfo(item.LocalName, typeof(string), static _ => null, null,
                    kind, item.Namespace);
                classification = string.Equals(member.Name, item.LocalName, StringComparison.Ordinal) && member.Kind == kind
                    && string.Equals(member.NamespaceUri, item.Namespace, StringComparison.Ordinal) ? "accepted" : "harness-error";
                if (string.Equals(classification, "harness-error", StringComparison.Ordinal)) detail = "Constructed member identity mismatch.";
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                (classification, exceptionType, detail) = MetadataFailure(e);
            }
            observations.Add(new(item.Kind, item.LocalName, item.Namespace, classification, exceptionType, detail));
        }
        return observations.ToArray();
    }

    private static (string Classification, string? ExceptionType, string Detail) MetadataFailure(Exception e, bool native = false) =>
        ((native ? e is XmlException : e.GetType() == typeof(XmlProcessingException))
            ? "xml-exception-rejection" : e.GetType() == typeof(ArgumentException)
            ? "argument-exception-rejection" : "harness-error", e.GetType().FullName,
            e.Message.Length <= 512 ? e.Message : e.Message[..512]);

    private sealed record RootMetadataObservation(string InputLocalName, string InputNamespaceUri,
        string? ObservedLocalName, string? ObservedNamespaceUri,
        string Classification, string? ExceptionType, string? Detail);

    private static RootMetadataObservation ObserveRootMetadata(Event root)
    {
        string? localName = null, namespaceUri = null;
        string classification;
        string? exceptionType = null, detail = null;
        try
        {
            var info = new XmlTypeInfo(typeof(object), root.LocalName, null,
                Array.Empty<XmlPropertyInfo>(), root.Namespace);
            localName = info.RootName.Name;
            namespaceUri = info.RootName.Namespace;
            classification = info.Type == typeof(object) && string.Equals(localName, root.LocalName
, StringComparison.Ordinal) && string.Equals(namespaceUri, root.Namespace, StringComparison.Ordinal) ? "accepted" : "harness-error";
            if (string.Equals(classification, "harness-error", StringComparison.Ordinal)) detail = "Constructed root identity mismatch.";
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            (classification, exceptionType, detail) = MetadataFailure(e);
        }
        return new(root.LocalName, root.Namespace, localName, namespaceUri, classification, exceptionType, detail);
    }

    private static System.Text.Xml.XmlSerializerOptions ScalarOptions() => new()
    {
        AllowDtd = false, MaxDepth = 128, MaxCharactersInDocument = 4 * FileLimit,
        MaxCharactersFromEntities = FileLimit
    };

    private const string ScalarSentinel = "scalar <&> \"quoted\" 'apostrophe' — Ω";
    private sealed record ScalarObservation(string Classification, string Stage, long? WireLength,
        string? WireSha256, bool WireReachedEof, bool ValueMatched, string? ExceptionType, string? Detail)
    {
        public string WireClassification { get; init; } = "not-reached";
        public string DeserializeClassification { get; init; } = "not-reached";
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? WireBase64 { get; init; }
    }

    private static ScalarObservation ObserveScalar(Event root, bool retainWire = false)
    {
        string stage = "construct-metadata";
        long? length = null;
        string? hash = null;
        bool eof = false, valueMatched = false;
        string wire = "not-reached", deserialize = "not-reached";
        string? wireBase64 = null;
        ScalarObservation Result(string classification, Exception? error = null) =>
            new(classification, stage, length, hash, eof, valueMatched, error?.GetType().FullName,
                error is null ? null : error.Message.Length <= 512 ? error.Message : error.Message[..512])
            { WireClassification = wire, DeserializeClassification = deserialize, WireBase64 = wireBase64 };
        XmlTypeInfo info;
        try
        {
            info = new XmlTypeInfo(typeof(string), root.LocalName, null,
                Array.Empty<XmlPropertyInfo>(), root.Namespace);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return Result(MetadataFailure(e).Classification, e);
        }
        // A fixed non-expandable writable buffer bounds even partial serialization output.
        byte[] buffer = new byte[64 * 1024];
        using var output = new MemoryStream(buffer, 0, buffer.Length, writable: true);
        output.SetLength(0);
        var options = ScalarOptions();
        try
        {
            stage = "metadata-identity";
            Require(info.Type == typeof(string) && string.Equals(info.RootName.Name, root.LocalName
, StringComparison.Ordinal) && string.Equals(info.RootName.Namespace, root.Namespace, StringComparison.Ordinal), "Scalar metadata identity mismatch.");
            stage = "serialize";
            try
            {
                System.Text.Xml.XmlSerializer.Serialize(output, (object)ScalarSentinel, options, info);
            }
            finally
            {
                length = output.Length;
                hash = Hash(buffer.AsSpan(0, checked((int)output.Length)));
                if (retainWire) wireBase64 = Convert.ToBase64String(buffer, 0, checked((int)output.Length));
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return Result("harness-error", e);
        }
        Exception? failure = null;
        string? failureStage = null;
        try
        {
            stage = "inspect-wire";
            output.Position = 0;
            using var reader = options.CreateReader(output);
            string? scalarText = null;
            if (retainWire) InspectScalarWire(reader, root);
            else
            {
                Require(reader.MoveToContent() == CoreXmlNodeType.Element && reader.Depth == 0
                    && string.Equals(reader.LocalName, root.LocalName, StringComparison.Ordinal) && string.Equals(reader.NamespaceURI, root.Namespace, StringComparison.Ordinal),
                    "Scalar wire root expanded identity mismatch.");
                scalarText = reader.ReadElementContentAsString();
                while (reader.Read()) { }
            }
            eof = reader.EOF;
            Require(eof, "Scalar wire reader did not reach document EOF.");
            Require(retainWire || string.Equals(scalarText, ScalarSentinel, StringComparison.Ordinal), "Scalar wire text mismatch.");
            wire = "matched";
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            wire = "harness-error";
            failure = e;
            failureStage = stage;
        }
        // Independently rewind the same bytes, even after a handled wire inspection failure.
        try
        {
            stage = "deserialize";
            output.Position = 0;
            object? value = System.Text.Xml.XmlSerializer.Deserialize(output, options, info);
            valueMatched = value is string text && string.Equals(text, ScalarSentinel, StringComparison.Ordinal);
            Require(valueMatched, "Scalar deserialized value mismatch.");
            deserialize = "matched";
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            deserialize = "harness-error";
            if (failure is null) { failure = e; failureStage = stage; }
        }
        stage = failureStage ?? "complete";
        return Result(failure is null ? "matched" : "harness-error", failure);
    }


    private static void InspectScalarWire(CoreXmlReader reader, Event root)
    {
        int roots = 0;
        var text = new System.Text.StringBuilder();
        while (reader.Read())
        {
            switch (reader.NodeType)
            {
                case CoreXmlNodeType.Element:
                    Require(++roots == 1 && reader.Depth == 0 && string.Equals(reader.LocalName, root.LocalName
, StringComparison.Ordinal) && string.Equals(reader.NamespaceURI, root.Namespace, StringComparison.Ordinal) && !reader.IsEmptyElement,
                        "Scalar wire root expanded identity mismatch.");
                    if (reader.MoveToFirstAttribute())
                    {
                        do { Require(string.Equals(reader.NamespaceURI, "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal), "Unexpected scalar attribute."); }
                        while (reader.MoveToNextAttribute());
                        reader.MoveToElement();
                    }
                    break;
                case CoreXmlNodeType.Text:
                case CoreXmlNodeType.CDATA:
                case CoreXmlNodeType.Whitespace:
                case CoreXmlNodeType.SignificantWhitespace:
                    Require(reader.Depth == 1 && roots == 1, "Unexpected scalar text placement.");
                    text.Append(reader.Value);
                    break;
                case CoreXmlNodeType.EndElement:
                    Require(reader.Depth == 0, "Unexpected scalar end element.");
                    break;
                default: throw new InvalidDataException("Unexpected scalar wire node.");
            }
        }
        Require(reader.EOF && roots == 1 && string.Equals(text.ToString(), ScalarSentinel, StringComparison.Ordinal), "Scalar wire mismatch.");
    }

    private sealed class MemberProbe { public string? Value { get; set; } }
    private sealed record MemberObservation(string Kind, string LocalName, string NamespaceUri, ScalarObservation Roundtrip);

    private static MemberObservation[] ObserveMembers(List<Event> source, bool retainWire = false)
    {
        var results = new List<MemberObservation>();
        byte[] buffer = new byte[64 * 1024];
        foreach (var item in DistinctMembers(source))
            results.Add(new(item.Kind, item.LocalName, item.Namespace, ObserveMember(item, buffer, retainWire)));
        return results.ToArray();
    }

    private static ScalarObservation ObserveMember(Event item, byte[] buffer, bool retainWire)
    {
        string stage = "construct-member", wire = "not-reached", deserialize = "not-reached";
        long? length = null;
        string? hash = null;
        bool eof = false, matched = false;
        string? wireBase64 = null;
        ScalarObservation Result(string classification, Exception? e = null) =>
            new(classification, stage, length, hash, eof, matched, e?.GetType().FullName,
                e is null ? null : e.Message.Length <= 512 ? e.Message : e.Message[..512])
            { WireClassification = wire, DeserializeClassification = deserialize, WireBase64 = wireBase64 };
        XmlPropertyInfo member;
        var kind = string.Equals(item.Kind, "element", StringComparison.Ordinal) ? XmlMemberKind.Element : XmlMemberKind.Attribute;
        try
        {
            member = new XmlPropertyInfo(item.LocalName, typeof(string),
                static o => ((MemberProbe)o).Value, static (o, v) => ((MemberProbe)o).Value = (string?)v,
                kind, item.Namespace);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return Result(MetadataFailure(e).Classification, e); }
        using var output = new MemoryStream(buffer, 0, buffer.Length, writable: true);
        output.SetLength(0);
        var options = ScalarOptions();
        XmlTypeInfo info;
        try
        {
            stage = "construct-type";
            info = new XmlTypeInfo(typeof(MemberProbe), "probe", static () => new MemberProbe(), new[] { member }, "");
            stage = "metadata-identity";
            Require(string.Equals(member.Name, item.LocalName, StringComparison.Ordinal) && string.Equals(member.NamespaceUri, item.Namespace, StringComparison.Ordinal) && member.Kind == kind
                && info.Type == typeof(MemberProbe) && string.Equals(info.RootName.Name, "probe", StringComparison.Ordinal) && info.RootName.Namespace == "",
                "Member metadata identity mismatch.");
            stage = "serialize";
            try { System.Text.Xml.XmlSerializer.Serialize(output, new MemberProbe { Value = ScalarSentinel }, options, info); }
            finally
            {
                length = output.Length;
                hash = Hash(buffer.AsSpan(0, checked((int)output.Length)));
                if (retainWire) wireBase64 = Convert.ToBase64String(buffer, 0, checked((int)output.Length));
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return Result("harness-error", e); }
        Exception? failure = null;
        string? failedStage = null;
        try
        {
            stage = "inspect-wire";
            output.Position = 0;
            using var reader = options.CreateReader(output);
            InspectMemberWire(reader, item);
            eof = reader.EOF;
            Require(eof, "Member wire EOF missing.");
            wire = "matched";
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        { wire = "harness-error"; failure = e; failedStage = stage; }
        try
        {
            stage = "deserialize";
            output.Position = 0;
            object? value = System.Text.Xml.XmlSerializer.Deserialize(output, options, info);
            matched = value is MemberProbe probe && string.Equals(probe.Value, ScalarSentinel, StringComparison.Ordinal);
            Require(matched, "Member deserialized value mismatch.");
            deserialize = "matched";
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        { deserialize = "harness-error"; if (failure is null) { failure = e; failedStage = stage; } }
        stage = failedStage ?? "complete";
        return Result(failure is null ? "matched" : "harness-error", failure);
    }

    private static void InspectMemberWire(CoreXmlReader reader, Event item)
    {
        int roots = 0, members = 0;
        bool inMember = false;
        var text = new System.Text.StringBuilder();
        while (reader.Read())
        {
            switch (reader.NodeType)
            {
                case CoreXmlNodeType.Element:
                    if (reader.Depth == 0)
                    {
                        Require(++roots == 1 && string.Equals(reader.LocalName, "probe", StringComparison.Ordinal) && reader.NamespaceURI == "", "Nonneutral root.");
                    }
                    else
                    {
                        Require(string.Equals(item.Kind, "element", StringComparison.Ordinal) && reader.Depth == 1 && ++members == 1
                            && string.Equals(reader.LocalName, item.LocalName, StringComparison.Ordinal) && string.Equals(reader.NamespaceURI, item.Namespace
, StringComparison.Ordinal) && !reader.IsEmptyElement, "Unexpected member element.");
                        inMember = true;
                    }
                    if (reader.MoveToFirstAttribute())
                    {
                        do
                        {
                            if (string.Equals(reader.NamespaceURI, "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal)) continue;
                            Require(string.Equals(item.Kind, "attribute", StringComparison.Ordinal) && reader.Depth == 1 && ++members == 1
                                && string.Equals(reader.LocalName, item.LocalName, StringComparison.Ordinal) && string.Equals(reader.NamespaceURI, item.Namespace
, StringComparison.Ordinal) && string.Equals(reader.Value, ScalarSentinel, StringComparison.Ordinal), "Unexpected member attribute.");
                        } while (reader.MoveToNextAttribute());
                        reader.MoveToElement();
                    }
                    break;
                case CoreXmlNodeType.EndElement:
                    if (reader.Depth == 1) inMember = false;
                    break;
                case CoreXmlNodeType.Text:
                case CoreXmlNodeType.CDATA:
                case CoreXmlNodeType.Whitespace:
                case CoreXmlNodeType.SignificantWhitespace:
                    if (reader.Depth == 0 && reader.NodeType == CoreXmlNodeType.Whitespace) break;
                    Require(string.Equals(item.Kind, "element", StringComparison.Ordinal) && inMember && reader.Depth == 2, "Unexpected wire text.");
                    text.Append(reader.Value);
                    break;
                case CoreXmlNodeType.XmlDeclaration:
                case CoreXmlNodeType.Comment:
                case CoreXmlNodeType.ProcessingInstruction:
                    break; // Grammar-extraneous nodes carry no scalar member value.
                default: throw new InvalidDataException("Unexpected wire node.");
            }
        }
        Require(reader.EOF && roots == 1 && members == 1
            && (string.Equals(item.Kind, "attribute", StringComparison.Ordinal) || string.Equals(text.ToString(), ScalarSentinel, StringComparison.Ordinal)), "Member wire mismatch.");
    }

    private sealed record ProductionOutputObservation(string Classification, string? OutputSha256,
        bool ReachedEof, int ObservedEventCount, Event[] ObservedEvents, int SuccessfulReads,
        string Stage, string? ExceptionType, string? Detail);

    private static ProductionOutputObservation ObserveProductionOutput(byte[] bytes, List<Event> source, bool textReader = false, bool native = true)
    {
        var events = new List<Event>();
        int reads = 0;
        bool eof = false;
        string stage = "create-reader", classification;
        string? exceptionType = null, detail = null;
        string hash = Hash(bytes);
        try
        {
            using var input = textReader ? null : new MemoryStream(bytes, false);
            // This writer emits UTF-8 without a transport preamble: do not strip content
            // or guess UTF-16. Decoder failures are harness errors, never XML rejection.
            stage = textReader ? "decode-utf8" : "create-reader";
            using var text = textReader
                ? new StringReader(new System.Text.UTF8Encoding(false, true).GetString(bytes)) : null;
            stage = "create-reader";
            var options = new System.Text.Xml.XmlSerializerOptions
            {
                AllowDtd = false, MaxDepth = 128, MaxCharactersInDocument = 4 * FileLimit,
                MaxCharactersFromEntities = FileLimit
            };
            using var reader = native
                ? text is not null ? HistoricalNativeReaderFactory.CreateReader(text, options) : HistoricalNativeReaderFactory.CreateReader(input!, options)
                : text is not null ? options.CreateReader(text) : options.CreateReader(input!);
            stage = "read";
            while (reader.Read())
            {
                reads++;
                stage = "capture";
                Capture(reader, events, null);
                stage = "read";
            }
            eof = reader.EOF;
            Require(eof, "Production output reader did not reach EOF.");
            stage = "compare";
            classification = source.SequenceEqual(events) ? "matched" : "projection-mismatch";
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            classification = (native ? e is XmlException : e is XmlProcessingException or XmlException)
                ? "xml-exception-rejection" : "harness-error";
            exceptionType = e.GetType().FullName;
            detail = e.Message.Length <= 512 ? e.Message : e.Message[..512];
        }
        return new(classification, hash, eof, events.Count, events.ToArray(), reads, stage, exceptionType, detail);
    }

    private sealed record Utf8WriterObservation(string Classification, string? OutputSha256,
        long BytesWritten, int WrittenCount, bool CandidateReachedEof, int CandidateEventCount,
        string Stage, string? ExceptionType, string? Detail, ProductionOutputObservation? ProductionOutputReread);

    private static Utf8WriterObservation ObserveUtf8Writer(List<Event> source, out byte[]? completedOutput)
    {
        completedOutput = null;
        var sink = new ArrayBufferWriter<byte>();
        var writer = new System.Text.Xml.Utf8XmlWriter(sink, maxDepth: 128, maxNameLength: 4096,
            maxAttributes: 256, maxDocumentBytes: 4 * FileLimit, namespaceMode: true, lexicalMode: true);
        var events = new List<Event>();
        string stage = "write", classification;
        string? hash = null, exceptionType = null, detail = null;
        bool eof = false;
        ProductionOutputObservation? production = null;
        try
        {
            foreach (var item in source)
            {
                switch (item.Kind)
                {
                    case "element": writer.StartElement(item.Name); break;
                    case "attribute": writer.Attribute(item.Name, item.Value); break;
                    case "text": writer.Text(item.Value); break;
                    case "PI": writer.ProcessingInstruction(item.Name, item.Value); break;
                    case "end": writer.EndElement(); break;
                    default: throw new InvalidDataException("Unknown source event kind.");
                }
            }
            stage = "complete";
            writer.Complete();
            stage = "verify-output";
            Require(writer.BytesWritten == sink.WrittenCount && sink.WrittenCount <= 4 * FileLimit,
                "Shipping writer byte count/limit mismatch.");
            byte[] output = sink.WrittenSpan.ToArray();
            completedOutput = output;
            hash = Hash(output);
            // Retain native evidence even if the independent candidate reread subsequently fails.
            stage = "production-reread";
            production = ObserveProductionOutput(output, source);
            stage = "candidate-reread";
            using (var input = new MemoryStream(output, false))
            using (var reader = Reader(input, allowDtd: false))
            {
                while (reader.Read()) Capture(reader, events, null);
                eof = reader.EOF;
                Require(eof, "Shipping output candidate reader did not reach EOF.");
            }
            stage = "candidate-compare";
            classification = source.SequenceEqual(events) ? "matched" : "candidate-projection-mismatch";
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            classification = e is InvalidDataException ? "harness-error"
                : stage is "write" or "complete" ? "writer-failure"
                : string.Equals(stage, "candidate-reread", StringComparison.Ordinal) ? "candidate-failure" : "harness-error";
            exceptionType = e.GetType().FullName;
            detail = e.Message.Length <= 512 ? e.Message : e.Message[..512];
        }
        return new(classification, hash, writer.BytesWritten, sink.WrittenCount, eof, events.Count,
            stage, exceptionType, detail, production);
    }

    private sealed record StreamWriterObservation(string Classification, string Stage,
        long BytesWritten, long CompletedWriteBytes, long ActualLength, string? OutputSha256,
        int WrittenEventCount, int SourceEventCount, bool Completed, bool Flushed,
        bool? ExactBytesEqual, string? ExceptionType, string? Detail);

    private static async Task<StreamWriterObservation> ObserveStreamWriterAsync(List<Event> source,
        Utf8WriterObservation baseline, byte[]? baselineOutput)
    {
        // Fixed backing storage cannot grow beyond the document budget.
        using var sink = new MemoryStream(new byte[4 * FileLimit], 0, 4 * FileLimit, true, true);
        sink.SetLength(0);
        var writer = new System.Text.Xml.Utf8XmlStreamWriter(sink, maxDepth: 128,
            maxNameLength: 4096, maxAttributes: 256, maxDocumentBytes: 4 * FileLimit,
            stagingBudget: FileLimit, namespaceMode: true, lexicalMode: true);
        string stage = "write", classification;
        string? exceptionType = null, detail = null;
        int count = 0;
        bool completed = false, flushed = false;
        bool? equal = null;
        try
        {
            foreach (var item in source)
            {
                switch (item.Kind)
                {
                    case "element": await writer.StartElementAsync(item.Name); break;
                    case "attribute": await writer.AttributeAsync(item.Name, item.Value); break;
                    case "text": await writer.TextAsync(item.Value); break;
                    case "PI": await writer.ProcessingInstructionAsync(item.Name, item.Value); break;
                    case "end": await writer.EndElementAsync(); break;
                    default: throw new InvalidDataException("Unknown source event kind.");
                }
                count++;
            }
            stage = "complete";
            await writer.CompleteAsync();
            completed = true;
            stage = "flush";
            await writer.FlushAsync();
            flushed = true;
            stage = "verify-counts";
            Require(writer.BytesWritten == sink.Length && writer.CompletedWriteBytes == sink.Length,
                "Stream writer modeled/completed/actual byte counts differ.");
            stage = "compare-bytes";
            if (baselineOutput is not null)
                equal = sink.ToArray().AsSpan().SequenceEqual(baselineOutput);
            classification = baselineOutput is null ? "missing" : equal != true ? "mismatch"
                : !string.Equals(baseline.Classification, "matched", StringComparison.Ordinal) || !baseline.CandidateReachedEof
                    || baseline.ProductionOutputReread?.Classification is not ("matched" or "xml-exception-rejection")
                    ? "failed" : "matched";
            if (!string.Equals(classification, "matched", StringComparison.Ordinal)) detail = "Pair lacks completed equal bytes and qualified baseline semantics.";
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            classification = !completed || !flushed ? "partial" : "failed";
            exceptionType = e.GetType().FullName;
            detail = e.Message.Length <= 512 ? e.Message : e.Message[..512];
        }
        return new(classification, stage, writer.BytesWritten, writer.CompletedWriteBytes,
            sink.Length, Hash(sink.ToArray()), count, source.Count, completed, flushed, equal, exceptionType, detail);
    }

    private static Result Execute(Pin pin, byte[] bytes, bool metadataPaths, bool rootMetadata, bool productionOutputReread, bool utf8WriterRoundtrip, bool scalarRoundtrip, bool memberRoundtrip, bool textReader, bool streamWriter, bool publicEvidence)
    {
        var source = new List<Event>();
        var observed = new List<Witness>();
        var emitted = new List<Event>();
        MetadataObservation[]? metadata = null;
        MemberObservation[]? members = null;
        NativeNameObservation[]? nativeNames = null;
        ProductionOutputObservation? nativeObservation = null;
        RootMetadataObservation? rootObservation = null;
        ScalarObservation? scalar = scalarRoundtrip
            ? new("not-reached", "awaiting-source-eof", null, null, false, false, null, null) : null;
        ProductionOutputObservation? productionObservation = productionOutputReread
            ? new("not-reached", null, false, 0, Array.Empty<Event>(), 0, "awaiting-bounded-output", null,
                "Source EOF and bounded copier output required.") : null;
        ProductionOutputObservation? textObservation = textReader ? productionObservation : null;
        Utf8WriterObservation? shipping = utf8WriterRoundtrip
            ? new("not-reached", null, 0, 0, false, 0, "awaiting-source-eof", null, null, null) : null;
        StreamWriterObservation? transport = streamWriter
            ? new("missing", "awaiting-source-eof", 0, 0, 0, null, 0, source.Count, false, false, null, null, null) : null;
        try
        {
            // Independent observation pass, not events manufactured from writer calls.
            using (var input = new MemoryStream(bytes, false))
            using (var reader = Reader(input, allowDtd: true))
            {
                reader.InternalSubsetProcessingInstruction = (name, value) =>
                {
                    source.Add(new("PI", name, name, "", "", value, 0));
                    if (NonNative(name)) observed.Add(new("internal-subset-pi", name));
                };
                while (reader.Read()) Capture(reader, source, observed);
                Require(reader.EOF, "Source did not reach EOF.");
            }
            if (utf8WriterRoundtrip)
            {
                shipping = ObserveUtf8Writer(source, out var completedOutput);
                if (streamWriter) transport = ObserveStreamWriterAsync(source, shipping, completedOutput).GetAwaiter().GetResult();
            }
            if (rootMetadata)
            {
                var roots = source.Where(e => string.Equals(e.Kind, "element", StringComparison.Ordinal) && e.Depth == 0).ToArray();
                Require(roots.Length == 1, "Root metadata requires exactly one observed depth-zero element.");
                rootObservation = ObserveRootMetadata(roots[0]);
                if (scalarRoundtrip) scalar = ObserveScalar(roots[0], publicEvidence);
            }
            if (publicEvidence) nativeNames = ObserveNativeNames(source);
            if (metadataPaths) metadata = ObserveMetadata(source);
            if (memberRoundtrip) members = ObserveMembers(source, publicEvidence);
            var sink = new ArrayBufferWriter<byte>();
            using (var writer = new CoreUtf8XmlWriter(sink, maxDepth: 128, maxNameLength: 4096,
                maxAttributes: 256, maxDocumentBytes: 4 * FileLimit, namespaceAware: true,
                documentOperations: true, explicitNamespaceDeclarations: true))
            using (var input = new MemoryStream(bytes, false))
            using (var reader = Reader(input, allowDtd: true))
            {
                reader.InternalSubsetProcessingInstruction = writer.WriteProcessingInstruction;
                bool current = reader.Read();
                while (current)
                {
                    if (reader.NodeType == CoreXmlNodeType.Element)
                    {
                        writer.WriteNode(reader, true);
                        current = !reader.EOF;
                    }
                    else
                    {
                        if (reader.NodeType == CoreXmlNodeType.ProcessingInstruction)
                            writer.WriteProcessingInstruction(reader.Name, reader.Value);
                        current = reader.Read();
                    }
                }
                Require(reader.EOF, "Copy source did not reach EOF.");
                writer.Flush();
            }
            byte[] outputBytes = sink.WrittenSpan.ToArray();
            Require(outputBytes.Length <= 4 * FileLimit, "Output exceeds limit.");
            if (productionOutputReread) productionObservation = ObserveProductionOutput(outputBytes, source, native: !publicEvidence);
            if (textReader) textObservation = ObserveProductionOutput(outputBytes, source, textReader: true, native: !publicEvidence);
            if (publicEvidence) nativeObservation = ObserveProductionOutput(outputBytes, source);
            using (var output = new MemoryStream(outputBytes, false))
            using (var reader = Reader(output, allowDtd: false))
            {
                while (reader.Read()) Capture(reader, emitted, null);
                Require(reader.EOF, "Output did not reach EOF.");
            }
            Require(source.SequenceEqual(emitted), "Projected source/output events differ.");
            return new(pin.Id, pin.Path, pin.Sha256, observed.Count == 0 ? "no target witness" : "pass",
                observed.Count == 0 ? "No non-native PI/element/attribute name in the projected events; not a writer success."
                    : "Projected events and actual non-native names preserved.", observed.ToArray(),
                source.ToArray(), emitted.ToArray(), Hash(outputBytes), Convert.ToBase64String(outputBytes))
                { NativeNameControls = nativeNames, NativeOutputReread = nativeObservation, MemberRoundtrip = members, MetadataPaths = metadata, ScalarRoundtrip = scalar, RootMetadata = rootObservation, ProductionOutputReread = productionObservation, ProductionOutputTextReader = textObservation, Utf8WriterRoundtrip = shipping, StreamWriterRoundtrip = transport };
        }
        catch (Exception e) when (e is XmlProcessingException or XmlException or InvalidOperationException or ArgumentException or IOException or InvalidDataException)
        {
            return new(pin.Id, pin.Path, pin.Sha256, "fail", e.Message, observed.ToArray(),
                source.ToArray(), emitted.ToArray(), null, null)
                { NativeNameControls = nativeNames, NativeOutputReread = nativeObservation, MemberRoundtrip = members, MetadataPaths = metadata, ScalarRoundtrip = scalar, RootMetadata = rootObservation, ProductionOutputReread = productionObservation, ProductionOutputTextReader = textObservation, Utf8WriterRoundtrip = shipping,
                    StreamWriterRoundtrip = transport is { Stage: "awaiting-source-eof" } ? transport with { SourceEventCount = source.Count } : transport };
        }
    }

    private static StandardXmlReader Reader(Stream stream, bool allowDtd) => new(stream, historicalExperimentalSemantics: true, allowDtd: allowDtd,
        documentLimit: FileLimit, entityLimit: FileLimit, elementDepthLimit: 128, entityDepthLimit: 32);

    private static void Capture(CoreXmlReader reader, List<Event> events, List<Witness>? witnesses)
    {
        void Add(string kind)
        {
            events.Add(new(kind, reader.Name, reader.LocalName, reader.Prefix, reader.NamespaceURI,
                reader.Value, reader.Depth));
            if (witnesses is not null && (kind is "PI" or "element" or "attribute") && NonNative(reader.Name))
                witnesses.Add(new(string.Equals(kind, "PI", StringComparison.Ordinal) ? "document-pi" : kind, reader.Name));
        }
        switch (reader.NodeType)
        {
            case CoreXmlNodeType.ProcessingInstruction: Add("PI"); break;
            case CoreXmlNodeType.Element:
                Add("element");
                bool empty = reader.IsEmptyElement;
                if (reader.MoveToFirstAttribute())
                {
                    do { Add("attribute"); } while (reader.MoveToNextAttribute());
                    reader.MoveToElement();
                }
                if (empty) events.Add(new("end", reader.Name, reader.LocalName, reader.Prefix, reader.NamespaceURI, "", reader.Depth));
                break;
            case CoreXmlNodeType.EndElement: Add("end"); break;
            case CoreXmlNodeType.Text:
            case CoreXmlNodeType.CDATA:
            case CoreXmlNodeType.SignificantWhitespace:
            case CoreXmlNodeType.Whitespace:
                // Outside-root whitespace is intentionally not in this projection.
                if (reader.Depth > 0) events.Add(new("text", "", "", "", "", reader.Value, reader.Depth));
                break;
            case CoreXmlNodeType.EntityReference:
                reader.ResolveEntity();
                break;
        }
    }

    private sealed record NativeNameObservation(string Kind, string Name, bool XmlConvertRejected, MetadataObservation Writer);

    private static NativeNameObservation[] ObserveNativeNames(List<Event> source) => source
        .Where(e => e.Kind is "PI" or "element" or "attribute")
        .DistinctBy(e => (e.Kind, e.Name)).Select(item =>
        {
            string classification = "accepted";
            string? exception = null, detail = null;
            try
            {
                using var output = new MemoryStream(new byte[64 * 1024], writable: true);
                output.SetLength(0);
                using var writer = XmlWriter.Create(output, new XmlWriterSettings
                {
                    Encoding = new System.Text.UTF8Encoding(false, true), OmitXmlDeclaration = true,
                    ConformanceLevel = ConformanceLevel.Fragment, CheckCharacters = true, CloseOutput = false
                });
                if (string.Equals(item.Kind, "PI", StringComparison.Ordinal)) writer.WriteProcessingInstruction(item.Name, "control");
                else
                {
                    writer.WriteStartElement(string.Equals(item.Kind, "attribute", StringComparison.Ordinal) ? "probe" : item.Name);
                    if (string.Equals(item.Kind, "attribute", StringComparison.Ordinal)) writer.WriteAttributeString(item.Name, "control");
                    writer.WriteEndElement();
                }
                writer.Flush();
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            { (classification, exception, detail) = MetadataFailure(e, native: true); }
            return new NativeNameObservation(item.Kind, item.Name, NonNative(item.Name),
                new(item.Kind, item.LocalName, item.Namespace, classification, exception, detail));
        }).ToArray();

    private static bool NonNative(string name)
    {
        try { XmlConvert.VerifyName(name); return false; }
        catch (XmlException) { return true; }
    }
    private static bool SafePath(string path)
    {
        if (path.Length == 0 || path.AsSpan().IndexOfAny('\\', ':') >= 0) return false;
        ReadOnlySpan<char> span = path.AsSpan();
        foreach (Range range in span.Split('/'))
        {
            ReadOnlySpan<char> segment = span[range];
            if (segment.IsEmpty || segment is "." or "..") return false;
            foreach (char c in segment)
                if (char.IsControl(c)) return false;
        }
        return true;
    }
    private static byte[] Snapshot(string path, int limit)
    {
        using var input = File.OpenRead(path);
        Require(input.Length <= limit, "Input exceeds snapshot limit.");
        byte[] bytes = new byte[checked((int)input.Length)];
        input.ReadExactly(bytes);
        Require(input.ReadByte() == -1, "Input changed while snapshotting.");
        return bytes;
    }
    private static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }
}

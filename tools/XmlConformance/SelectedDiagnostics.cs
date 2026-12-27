using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CoreXml;
using CoreXml.Internal.Reader;
using System.Xml;
using System.Xml.Linq;
using XmlTools.Shared.HistoricalNativeReader;

namespace XmlConformance;

// Original bytes only. No rewritten probes or inferred W3C diagnostic coordinates.
internal static class SelectedDiagnostics
{
    private static readonly JsonSerializerOptions s_indentedJson = new() { WriteIndented = true };
    private static readonly JsonSerializerOptions s_strictJson = new() { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false };
    private sealed record PublishedElements(int Count, string? LastName, string? RootNamespaceA, string? RootNamespaceB);

    private sealed record Observation(string Engine, string Outcome, string? Category,
        string? ExceptionType, string? Code, int? HResult, string? Message,
        int? Line, int? Column, string? SourceUri, long? EntityId,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PublishedElements? PublishedElements = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? IsInGeneralEntityReplacement = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? NativeResourceTextMatch = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DiagnosticBasis = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ImmediateInnerExceptionType = null);

    private sealed record PublicError(string ExceptionType, int HResult, string Message,
        int? Line, int? Column, string? SourceUri, string? ParserCode, PublicError? Cause);

    private sealed record PublicObservation(string Engine, string Outcome, string? PolicyReason,
        string? Category, string? DiagnosticBasis, PublicError? Error);

    private sealed record PublicTransport(int MaxReadSize, long BytesDelivered, long ReadCalls,
        PublicObservation Observation, bool MatchesOutcomeLocation, bool MatchesWording);

    private sealed record PublicCandidateResult(PublicObservation Observation, PublicTransport[]? Transports,
        string Gate, string[] MissingEvidence);

    private sealed record TransportObservation(string Engine, int MaxReadSize, long BytesDelivered,
        long ReadCalls, Observation Observation, bool MatchesBaseline);

    private sealed record Utf8SpanObservation(string Engine, string Outcome,
        string? ExceptionType, string? Message, int Consumed, long BytesProcessed);

    private sealed record Utf8SequenceObservation(string Engine, long Length, int SegmentCount,
        long? Consumed, long BytesProcessed, string? ExceptionType, string? Message, string Outcome);

    private sealed record Utf8FeedSplitObservation(int Split, string FeedPhase, int FirstConsumed,
        int? SecondConsumed, long TotalConsumed, long BytesProcessed, string? ExceptionType,
        string? Message, string Outcome);

    private sealed record DecodedControl(string Engine, string? DeclaredEncoding, string? RootName,
        bool Eof, string Outcome);

    private sealed record CaseResult(DiagnosticCase Oracle, string InputPath, string InputSha256,
        Dictionary<string, string> Attributes, Observation[] Observations,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TransportObservation[]? TransportParity,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DecodedControl[]? DecodedControls = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Utf8SpanObservation? Utf8Span = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Utf8FeedSplitObservation[]? Utf8FeedSplits = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Utf8SequenceObservation? Utf8Sequence = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PublicCandidateResult? PublicCandidate = null);

    internal static int Run(string[] args) => Run(args, Console.Error);

    internal static int Run(string[] args, TextWriter errorOutput)
    {
        ArgumentNullException.ThrowIfNull(errorOutput);
        try
        {
            if (args.Length < 5) throw new ArgumentException(Usage);
            string manifest = Path.GetFullPath(args[1]);
            string root = Path.GetDirectoryName(manifest)!;
            string? overlayPath = null;
            var ids = new HashSet<string>(StringComparer.Ordinal);
            bool transportParity = false, publicCandidate = false, canonicalOverlay = false;
            for (int i = 3; i < args.Length; i += 2)
            {
                if (string.Equals(args[i], "--canonical-overlay", StringComparison.Ordinal) && !canonicalOverlay && overlayPath is null)
                { canonicalOverlay = true; i--; continue; }
                if (string.Equals(args[i], "--public-candidate", StringComparison.Ordinal) && !publicCandidate)
                { publicCandidate = true; i--; continue; }
                if (string.Equals(args[i], "--transport-parity", StringComparison.Ordinal) && !transportParity)
                { transportParity = true; i--; continue; }
                if (i + 1 == args.Length) throw new ArgumentException(Usage);
                if (string.Equals(args[i], "--overlay", StringComparison.Ordinal) && overlayPath is null && !canonicalOverlay) overlayPath = Path.GetFullPath(args[i + 1]);
                else if (!string.Equals(args[i], "--case", StringComparison.Ordinal) || args[i + 1].Length is < 1 or > 128
                    || ids.Count == 32 || !ids.Add(args[i + 1])) throw new ArgumentException(Usage);
            }
            if (ids.Count == 0 || ids.Any(id => ExpectedCategory(id) is null)) throw new ArgumentException(Usage);
            var snapshot = new MatrixSnapshot(root);
            byte[] manifestBytes = snapshot.Read(new Uri(manifest));
            if (!Hash(manifestBytes).Equals(DiagnosticOracle.ManifestSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Diagnostic oracle manifest identity mismatch.");
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, XmlResolver = snapshot,
                MaxCharactersInDocument = MatrixSnapshot.TotalLimit, MaxCharactersFromEntities = MatrixSnapshot.TotalLimit };
            // Streaming preflight bounds expanded metadata before retaining the tree.
            using (var input = new MemoryStream(manifestBytes, false))
            using (var reader = XmlReader.Create(input, settings, manifest))
            {
                int count = 0;
                long attributes = 0;
                while (reader.Read())
                {
                    if (reader.NodeType != XmlNodeType.Element) continue;
                    if (string.Equals(reader.Name, "TEST", StringComparison.Ordinal) && ++count > 10000) throw new InvalidDataException("Catalog case limit.");
                    if (!reader.MoveToFirstAttribute()) continue;
                    do { attributes += reader.Name.Length + reader.Value.Length;
                        if (attributes > MatrixSnapshot.AttributeLimit) throw new InvalidDataException("Catalog attribute limit.");
                    } while (reader.MoveToNextAttribute());
                    reader.MoveToElement();
                }
            }
            XDocument document;
            using (var input = new MemoryStream(manifestBytes, false))
            using (var reader = XmlReader.Create(input, settings, manifest)) document = XDocument.Load(reader);
            var cases = Catalog.Validate(document);
            // Snapshot overlay too: do not reopen an unbounded or mutable JSON input.
            CatalogOverlay? overlay = null;
            string? overlayHash = null;
            if (canonicalOverlay || overlayPath is not null)
            {
                byte[] bytes = canonicalOverlay ? ReadCanonicalOverlay(snapshot) : snapshot.Read(new Uri(overlayPath!));
                overlayHash = Hash(bytes);
                overlay = JsonSerializer.Deserialize<CatalogOverlay>(bytes, s_strictJson)
                    ?? throw new InvalidDataException("Missing overlay.");
                if (!string.Equals(overlay.ManifestSha256, Hash(manifestBytes), StringComparison.OrdinalIgnoreCase)
                    || string.IsNullOrWhiteSpace(overlay.Reason)) throw new InvalidDataException("Overlay identity/reason mismatch.");
                CheckDirectory(overlay.FromBaseUri); CheckDirectory(overlay.ToBaseUri);
                var targets = document.Descendants("TESTCASES").Where(e => string.Equals((string?)e.Attribute(XNamespace.Xml + "base"), overlay.FromBaseUri, StringComparison.Ordinal)).ToArray();
                if (targets.Length != 1 || string.Equals(overlay.FromBaseUri, overlay.ToBaseUri, StringComparison.Ordinal))
                    throw new InvalidDataException("Overlay must change one catalog base.");
                Uri basis = Resolve(snapshot, manifest, targets[0].Ancestors().Reverse());
                string destination = snapshot.Check(new Uri(basis, overlay.ToBaseUri));
                if (!Directory.Exists(destination)) throw new InvalidDataException("Overlay directory missing.");
                targets[0].SetAttributeValue(XNamespace.Xml + "base", overlay.ToBaseUri);
            }
            // Authenticate every selected input before either parser executes.
            var selected = new List<(DiagnosticCase Oracle, byte[] Bytes, string Path, Dictionary<string, string> Attributes)>();
            foreach (string id in ids.OrderBy(x => x, StringComparer.Ordinal))
            {
                var pins = DiagnosticOracle.Cases.Where(c => string.Equals(c.Id, id, StringComparison.Ordinal)).ToArray();
                var tests = cases.Where(c => string.Equals((string?)c.Attribute("ID"), id, StringComparison.Ordinal)).ToArray();
                if (pins.Length != 1 || tests.Length != 1) throw new InvalidDataException("Selection is not unique in oracle/catalog: " + id);
                var pin = pins[0]; var test = tests[0];
                // XDocument contains expanded/defaulted metadata. Hash expanded names, not prefixes.
                string attributes = string.Concat(test.Attributes()
                    .OrderBy(a => a.Name.ToString(), StringComparer.Ordinal)
                    .Select(a => a.Name.ToString() + "=" + a.Value + "\n"));
                if (!string.Equals(pin.Category, ExpectedCategory(id)
, StringComparison.Ordinal) || !Hash(Encoding.UTF8.GetBytes(attributes)).Equals(pin.AttributesSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Oracle category/attribute hash mismatch: " + id);
                string Get(string name) => (string?)test.Attribute(name) ?? "";
                if (!string.Equals(Get("TYPE"), "not-wf", StringComparison.Ordinal) || Selection.SkipReason(Get("TYPE"), Get("RECOMMENDATION"),
                    Get("VERSION"), Get("EDITION"), Get("NAMESPACE"), Get("ENTITIES")) is not null)
                    throw new InvalidDataException("Selected attributes outside original negative profile: " + id);
                if (id is "hst-lhs-007" or "hst-lhs-008" && (overlay is null
                    || !string.Equals(overlay.FromBaseUri, "eduni/namespaces/misc/", StringComparison.Ordinal) || !string.Equals(overlay.ToBaseUri, "eduni/misc/", StringComparison.Ordinal)))
                    throw new InvalidDataException(id + " requires an explicit correct catalog-base overlay.");
                Uri basis = Resolve(snapshot, manifest, test.AncestorsAndSelf().Reverse());
                var uri = new Uri(basis, Get("URI"));
                string path = snapshot.Check(uri);
                if (!string.Equals(Path.GetRelativePath(root, path).Replace('\\', '/'), pin.RelativePath, StringComparison.Ordinal))
                    throw new InvalidDataException("Oracle input path mismatch: " + id);
                byte[] bytes = snapshot.Read(uri);
                if (bytes.Length != pin.Length || !Hash(bytes).Equals(pin.Sha256, StringComparison.OrdinalIgnoreCase)
                    || pin.Offset < 0 || pin.SpanLength < 0 || pin.Offset > bytes.Length - pin.SpanLength)
                    throw new InvalidDataException("Oracle input hash/length/span mismatch: " + id);
                if (string.Equals(id, "hst-lhs-007", StringComparison.Ordinal) && (!HasUtf8Bom(bytes)
                    || pin.Offset != 33 || pin.SpanLength != 10
                    || !bytes.AsSpan(pin.Offset, pin.SpanLength).SequenceEqual("iso-8859-1"u8)))
                    throw new InvalidDataException("007 BOM/declaration span mismatch.");
                if (string.Equals(id, "hst-lhs-008", StringComparison.Ordinal) && (!HasUtf16BeBom(bytes)
                    || pin.Offset != 62 || pin.SpanLength != 10
                    || !bytes.AsSpan(pin.Offset, pin.SpanLength).SequenceEqual(new byte[] { 0, 0x75, 0, 0x74, 0, 0x66, 0, 0x2d, 0, 0x38 })))
                    throw new InvalidDataException("008 BOM/declaration span mismatch.");
                if (string.Equals(id, "rmt-e2e-61", StringComparison.Ordinal) && (!bytes.AsSpan().StartsWith("<?xml"u8)
                    || pin.Offset != 30 || pin.SpanLength != 6
                    || !bytes.AsSpan(pin.Offset, pin.SpanLength).SequenceEqual("UTF-16"u8)))
                    throw new InvalidDataException("E61 ASCII prefix/declaration span mismatch.");
                if (string.Equals(id, "rmt-e2e-27", StringComparison.Ordinal) && (pin.Offset != 43 || pin.SpanLength != 6
                    || !bytes.AsSpan(pin.Offset, pin.SpanLength).SequenceEqual(new byte[] { 0xed, 0xa0, 0x80, 0xed, 0xb0, 0x80 })))
                    throw new InvalidDataException("E27 raw surrogate-octet span mismatch.");
                if (IsRawCharData(id) && (pin.Offset != (string.Equals(id, "not-wf-sa-025", StringComparison.Ordinal) ? 5 : string.Equals(id, "not-wf-sa-026", StringComparison.Ordinal) ? 6 : 9)
                    || pin.SpanLength != 3 || !bytes.AsSpan(pin.Offset, pin.SpanLength).SequenceEqual("]]>"u8)))
                    throw new InvalidDataException("Raw character-data close span mismatch: " + id);
                selected.Add((pin, bytes, path, test.Attributes().ToDictionary(a => a.Name.ToString(), a => a.Value, StringComparer.Ordinal)));
            }
            var results = selected.Select(s => {
                var baseline = new[] { Observe(s.Bytes, s.Oracle, false), Observe(s.Bytes, s.Oracle, true) };
                var transports = transportParity ? new[] { false, true }.SelectMany(experimental =>
                    new[] { 1, 7 }.Select(cap => {
                        using var input = new ShortReadStream(s.Bytes, cap);
                        var observation = Observe(input, s.Oracle, experimental);
                        return new TransportObservation(observation.Engine, cap, input.BytesDelivered,
                            input.ReadCalls, observation, Matches(baseline[experimental ? 1 : 0], observation));
                    })).ToArray() : null;
                var controls = s.Oracle.Id is "hst-lhs-007" or "hst-lhs-008"
                    ? new[] { ObserveDecodedControl(s.Bytes, s.Oracle.Id, false), ObserveDecodedControl(s.Bytes, s.Oracle.Id, true) } : null;
                return new CaseResult(s.Oracle, s.Path, Hash(s.Bytes), s.Attributes, baseline, transports, controls,
                    IsRawCharData(s.Oracle.Id) ? ObserveUtf8Span(s.Bytes) : null,
                    transportParity && IsRawCharData(s.Oracle.Id)
                        ? Enumerable.Range(0, s.Bytes.Length + 1).Select(split => ObserveUtf8FeedSplit(s.Bytes, split)).ToArray()
                        : null,
                    transportParity && IsRawCharData(s.Oracle.Id) ? ObserveUtf8Sequence(s.Bytes, s.Oracle) : null,
                    publicCandidate ? ObservePublicCandidate(s.Bytes, s.Oracle, transportParity) : null);
            }).ToArray();
            using var buffer = new MatrixSnapshot.BoundedReport();
            JsonSerializer.Serialize(buffer, new { Mode = publicCandidate ? "selected-original-diagnostics-with-public-candidate" : "selected-original-diagnostics", Manifest = manifest,
                ManifestSha256 = Hash(manifestBytes), Overlay = overlay, OverlaySha256 = overlayHash,
                Runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
                RoutingContract = MatrixEngineIdentity.RoutingContract,
                HistoricalReaderProvenance = new {
                    LegacyEngineKey = "production-secure", ReaderBackend = MatrixEngineIdentity.HistoricalBackend,
                    Scope = "Observations, TransportParity and DecodedControls retain their legacy logical engine key; plain reader loops, not serializer binding or a shipping wrapper.",
                    Identity = MatrixEngineIdentity.Capture("production", productionNativeReader: true)
                },
                OwnedExceptionType = typeof(XmlProcessingException).FullName,
                ExtractedCorpusVerified = false, Results = results,
                Limitations = "Finite original-byte observations; normative spans are oracle byte offsets, not parser coordinates. No certification, rewrite probes, validity checking or backend adoption." },
                s_indentedJson);
            buffer.Position = 0;
            using var output = new FileStream(args[2], FileMode.CreateNew, FileAccess.Write);
            buffer.CopyTo(output);
            return results.All(r => r.Observations.All(o => string.Equals(o.Outcome, "normative-rejection-corroborated", StringComparison.Ordinal))
                && (r.TransportParity is null || r.TransportParity.All(t => t.MatchesBaseline
                    && string.Equals(t.Observation.Outcome, "normative-rejection-corroborated", StringComparison.Ordinal)))
                && (r.DecodedControls is null || r.DecodedControls.All(c => string.Equals(c.Outcome, "accepted-decoded-control"
, StringComparison.Ordinal) && string.Equals(c.DeclaredEncoding, ControlEncoding(r.Oracle.Id), StringComparison.Ordinal) && string.Equals(c.RootName, "x", StringComparison.Ordinal) && c.Eof))
                && (!IsRawCharData(r.Oracle.Id) || string.Equals(r.Utf8Span?.Outcome, "normative-rejection-corroborated", StringComparison.Ordinal))
                && (!(transportParity && IsRawCharData(r.Oracle.Id))
                    || string.Equals(r.Utf8Sequence?.Outcome, "normative-rejection-corroborated"
, StringComparison.Ordinal) && r.Utf8FeedSplits is { } splits && splits.Length == r.Oracle.Length + 1
                        && splits.Select((s, i) => s.Split == i
                            && string.Equals(s.Outcome, "normative-rejection-corroborated", StringComparison.Ordinal)).All(matches => matches))) ? 0 : 1;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or XmlException or JsonException or NotSupportedException or UriFormatException)
        { errorOutput.WriteLine("Selected diagnostics input/report error: " + e.Message); return 2; }
    }

    private static PublicCandidateResult ObservePublicCandidate(byte[] bytes, DiagnosticCase oracle, bool transportParity)
    {
        using var ordinary = new MemoryStream(bytes, false);
        var baseline = ObservePublic(ordinary);
        var transports = transportParity ? new[] { 1, 7 }.Select(cap => {
            using var input = new ShortReadStream(bytes, cap);
            var actual = ObservePublic(input);
            return new PublicTransport(cap, input.BytesDelivered, input.ReadCalls, actual,
string.Equals(baseline.Outcome, actual.Outcome, StringComparison.Ordinal) && string.Equals(baseline.PolicyReason, actual.PolicyReason
, StringComparison.Ordinal) && SamePublicError(baseline.Error, actual.Error, wording: false),
                SamePublicError(baseline.Error, actual.Error, wording: true));
        }).ToArray() : null;
        var missing = new List<string> { "Fresh independent review and coordinator-authorized runtime qualification." };
        if (baseline.Category is null)
            missing.Add("No accessible exact rule diagnostic evidence; expected category is not observation evidence.");
        if (!transportParity) missing.Add("Capped public-candidate transports were not requested.");
        if (baseline.PolicyReason is not null)
            missing.Add("Policy exclusion, including unresolved DTD policy or unsupported encoding families (#249/#250), is not syntax credit.");
        string gate = string.Equals(baseline.Outcome, "policy-excluded", StringComparison.Ordinal) ? "report-only-policy-excluded"
            : !string.Equals(baseline.Outcome, "rejected", StringComparison.Ordinal) ? "report-only-noncorroborating-outcome"
            : baseline.Category is null ? "report-only-missing-rule-evidence"
            : string.Equals(baseline.Category, oracle.Category, StringComparison.Ordinal) ? "report-only-rule-corroborated" : "report-only-wrong-category";
        if (transports?.Any(t => !t.MatchesOutcomeLocation) == true)
            gate = "report-only-transport-outcome-location-mismatch";
        return new(baseline, transports, gate, missing.ToArray());
    }

    private static PublicObservation ObservePublic(Stream input)
    {
        const string engine = "public-candidate-original-byte-stream-strict-utf8-utf16";
        try
        {
            // Actual owned public factory; the historical control below is separate.
            using var reader = new XmlSerializerOptions { AllowDtd = true, MaxDepth = 64,
                MaxCharactersInDocument = 16 * 1024 * 1024,
                MaxCharactersFromEntities = 1024 * 1024 }.CreateReader(input);
            while (reader.Read())
                if (reader.NodeType == CoreXmlNodeType.EntityReference)
                    return new(engine, "policy-excluded", "unresolved-entity-policy", null, null, null);
            return new(engine, "accepted-to-eof", null, null, null, null);
        }
        catch (Exception error) when (error is XmlProcessingException or XmlException)
        {
            // Retain actual public properties/cause chain and the shared parser's actual code.
            string? policy = Selection.PolicyReason(error);
            string? category = null, basis = null;
            if (policy is null)
            {
                foreach (var rule in new (string Message, string Category)[] {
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
                    ("XML encoding declaration contradicts the byte-order mark or signature.", "encoding-bom-conflict") })
                {
                    if (!Selection.MatchesXmlDiagnostic(error, rule.Message)) continue;
                    category = rule.Category;
                    basis = "exact-owned-public-diagnostic: " + rule.Message;
                    break;
                }
            }
            return new(engine, policy is null ? "rejected" : "policy-excluded", policy,
                category, basis, CapturePublicError(error));
        }
        catch (Exception error) when (error is IOException or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            return new(engine, error is NotSupportedException ? "policy-excluded" : "harness-error",
                error is NotSupportedException ? "unsupported-operation-policy" : null,
                null, null, CapturePublicError(error));
        }
    }

    private static PublicError CapturePublicError(Exception error)
    {
        var location = Selection.XmlLocation(error);
        var type = error.GetType();
        string? code = error is ParserFailure failure ? failure.Code.ToString() : null;
        return new(type.FullName!, error.HResult, error.Message,
            location.Line, location.Position, location.SourceUri, code,
            error.InnerException is { } cause ? CapturePublicError(cause) : null);
    }

    private static bool SamePublicError(PublicError? baseline, PublicError? actual, bool wording) =>
        baseline is null || actual is null ? baseline is null && actual is null
        : (wording ? string.Equals(baseline.Message, actual.Message
, StringComparison.Ordinal) : string.Equals(baseline.ExceptionType, actual.ExceptionType, StringComparison.Ordinal) && baseline.HResult == actual.HResult
                && baseline.Line == actual.Line && baseline.Column == actual.Column
                && string.Equals(baseline.SourceUri, actual.SourceUri, StringComparison.Ordinal) && string.Equals(baseline.ParserCode, actual.ParserCode, StringComparison.Ordinal))
            && SamePublicError(baseline.Cause, actual.Cause, wording);

    private static bool HasUtf8Bom(byte[] bytes) => bytes.Length >= 3
        && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf;

    private static bool HasUtf16BeBom(byte[] bytes) => bytes.Length >= 2
        && bytes[0] == 0xfe && bytes[1] == 0xff;

    private static string ControlEncoding(string id) => string.Equals(id, "hst-lhs-008", StringComparison.Ordinal) ? "utf-8" : "iso-8859-1";

    private static DecodedControl ObserveDecodedControl(byte[] bytes, string id, bool experimental)
    {
        string engine = experimental ? "decoded-experimental" : "production-secure";
        string? declaration = null, root = null;
        bool eof = false;
        try
        {
            bool wide = string.Equals(id, "hst-lhs-008", StringComparison.Ordinal);
            if (wide ? !HasUtf16BeBom(bytes) : !HasUtf8Bom(bytes))
                throw new InvalidDataException("Decoded control requires exact fixture BOM.");
            Encoding encoding = wide ? new UnicodeEncoding(true, false, true) : new UTF8Encoding(false, true);
            int skip = wide ? 2 : 3;
            using var input = new StringReader(encoding.GetString(bytes, skip, bytes.Length - skip));
            using CoreXmlReader reader = experimental
                ? new Utf16ConformanceXmlReader(input, historicalExperimentalSemantics: true, allowDtd: true)
                : HistoricalNativeReaderFactory.CreateReader(input, new XmlSerializerOptions { AllowDtd = true, MaxDepth = 64,
                    MaxCharactersInDocument = 16 * 1024 * 1024, MaxCharactersFromEntities = 1024 * 1024 });
            while (reader.Read())
            {
                if (reader.NodeType == CoreXmlNodeType.XmlDeclaration) declaration = reader.GetAttribute("encoding");
                if (reader.NodeType == CoreXmlNodeType.Element && reader.Depth == 0) root = reader.Name;
            }
            eof = reader.EOF;
            return new(engine, declaration, root, eof,
string.Equals(declaration, ControlEncoding(id), StringComparison.Ordinal) && string.Equals(root, "x", StringComparison.Ordinal) && eof ? "accepted-decoded-control" : "decoded-control-mismatch");
        }
        catch (Exception e) when (e is XmlProcessingException or XmlException or IOException or ArgumentException or NotSupportedException or InvalidOperationException)
        { return new(engine, declaration, root, eof, "decoded-control-error"); }
    }

    private static Observation Observe(byte[] bytes, DiagnosticCase oracle, bool experimental)
    {
        using var input = new MemoryStream(bytes, false);
        return Observe(input, oracle, experimental);
    }

    private static Observation Observe(Stream input, DiagnosticCase oracle, bool experimental)
    {
        string engine = experimental ? "decoded-experimental" : "production-secure";
        PublishedElements? published = string.Equals(oracle.Id, "rmt-ns10-012", StringComparison.Ordinal) ? new(0, null, null, null) : null;
        try
        {
            using CoreXmlReader reader = experimental
                ? new Utf16ConformanceXmlReader(input, historicalExperimentalSemantics: true, allowDtd: true)
                : HistoricalNativeReaderFactory.CreateReader(input, new XmlSerializerOptions { AllowDtd = true, MaxDepth = 64,
                    MaxCharactersInDocument = 16 * 1024 * 1024, MaxCharactersFromEntities = 1024 * 1024 });
            while (reader.Read())
            {
                if (published is not null && reader.NodeType == CoreXmlNodeType.Element)
                {
                    published = published with { Count = published.Count + 1, LastName = reader.Name };
                    if (published.Count == 1 && reader.Depth == 0)
                        published = published with { RootNamespaceA = reader.GetAttribute("xmlns:a"),
                            RootNamespaceB = reader.GetAttribute("xmlns:b") };
                }
                // Candidate unresolved references are observations, never successful EOF acceptance.
                if (reader.NodeType == CoreXmlNodeType.EntityReference)
                    return new(engine, "unadjudicated-unresolved-reference", null, null, null, null, null, null, null, null, null, published);
            }
            return new(engine, "accepted", null, null, null, null, null, null, null, null, null, published);
        }
        catch (Exception e) when (e is XmlProcessingException or XmlException)
        {
            var failure = e as ParserFailure;
            var location = Selection.XmlLocation(e);
            string? category = null;
            string? diagnosticBasis = null;
            string outcome = "rejection-unclassified";
            if (failure is not null)
            {
                // Utf16ConformanceXmlReader.Error uses MalformedDocument for many unrelated causes.
                // Require its owned guard phrase too; the code alone proves no category.
                if (failure.Code == ParserErrorCode.MalformedDocument)
                {
                    if (experimental && IsRawCharData(oracle.Id)
                        && HasGuardMessage(e, "']]>' is forbidden in character data."))
                        category = "raw-cdata-close-in-character-data";
                    else if (HasGuardMessage(e, "Invalid XML version.")) category = "invalid-version-number";
                    else if (HasGuardMessage(e, "The xmlns prefix cannot name an element.")) category = "reserved-xmlns-element-prefix";
                    else if (HasGuardMessage(e, "Duplicate expanded attribute name.")) category = "duplicate-expanded-attribute";
                }
                if (string.Equals(oracle.Id, "not-wf-sa-074", StringComparison.Ordinal) && failure.Code == ParserErrorCode.EntityBoundaryMismatch
                    && failure.EntityBoundaryReason == EntityBoundaryFailureReason.MatchingEndTagCrossesEntity
                    && failure.IsInGeneralEntityReplacement == true && failure.Location.EntityId > 0)
                    category = "parsed-entity-content";
                if (experimental && string.Equals(oracle.Id, "rmt-e2e-27", StringComparison.Ordinal) && failure.Code == ParserErrorCode.InvalidEncoding
                    && HasGuardMessage(e, "Invalid or truncated XML byte sequence.")
                    && e.InnerException?.GetType() == typeof(DecoderFallbackException))
                {
                    category = "malformed-utf8";
                    diagnosticBasis = "experimental-owned-decoder: InvalidEncoding + Invalid or truncated XML byte sequence. + immediate System.Text.DecoderFallbackException";
                }
                if (string.Equals(oracle.Id, "rmt-e2e-61", StringComparison.Ordinal) && failure.Code == ParserErrorCode.InvalidEncoding
                    && HasGuardMessage(e, "Generic UTF-16 requires a matching byte-order mark."))
                    category = "encoding-declaration-byte-mismatch";
                if (failure.Code == ParserErrorCode.InvalidEncoding
                    && HasGuardMessage(e, "XML encoding declaration contradicts the byte-order mark or signature."))
                    category = "encoding-bom-conflict";
                if (failure.Code == ParserErrorCode.ColonInProcessingInstructionTarget)
                    category = "colon-in-pi-target";
                if (failure.Code == ParserErrorCode.ColonInDtdDeclarationName)
                    category = "colon-in-dtd-declaration-name";
                outcome = failure.Code switch {
                    ParserErrorCode.DocumentLimit or ParserErrorCode.EntityLimit or ParserErrorCode.EntityNestingLimit
                        or ParserErrorCode.ElementNestingLimit or ParserErrorCode.ContentModelNestingLimit
                        or ParserErrorCode.LocationLimit or ParserErrorCode.ValueChunkCapacity => "quota-error",
                    ParserErrorCode.ExternalResource or ParserErrorCode.DtdProhibited or ParserErrorCode.UnsupportedEncoding
                        or ParserErrorCode.UnsupportedDtdProfile => "policy-error",
                    ParserErrorCode.ReentrantOperation => "harness-error",
                    _ => outcome };
            }
            // DepthLimitedXmlReader owns these fixed, nonlocalized guard messages.
            // Native/localized XmlException messages are not category evidence.
            else if (HasGuardMessage(e, "An XML version must match '1.' followed by ASCII digits."))
                category = "invalid-version-number";
            else if (HasGuardMessage(e, "Element names must not have the reserved 'xmlns' prefix."))
                category = "reserved-xmlns-element-prefix";
            else if (HasGuardMessage(e, "DTD entity and notation declaration names must not contain a colon."))
                category = "colon-in-dtd-declaration-name";
            else if (HasGuardMessage(e, "Duplicate expanded XML attribute name."))
                category = "duplicate-expanded-attribute";
            else if ((!string.Equals(oracle.Id, "hst-lhs-008"
, StringComparison.Ordinal) && HasGuardMessage(e, "The XML encoding declaration conflicts with the UTF-8 byte order mark."))
                || (string.Equals(oracle.Id, "hst-lhs-008"
, StringComparison.Ordinal) && HasGuardMessage(e, "The XML encoding declaration conflicts with the byte order mark.")))
                category = "encoding-bom-conflict";
            else if (Selection.PolicyReason(e) is { } policy)
                outcome = string.Equals(policy, "resource-limit-policy", StringComparison.Ordinal) ? "quota-error" : "policy-error";
            if (category is not null) outcome = string.Equals(category, oracle.Category
, StringComparison.Ordinal) ? "normative-rejection-corroborated" : "rejection-wrong-category";
            if (string.Equals(outcome, "normative-rejection-corroborated", StringComparison.Ordinal) && published is not null
                && published is not { Count: 1, LastName: "foo", RootNamespaceA: "urn:xyzzy", RootNamespaceB: "urn:xyzzy" })
                outcome = "rejection-publication-mismatch";
            return new(engine, outcome, category, e.GetType().FullName, failure?.Code.ToString(), e.HResult,
                e.Message, location.Line, location.Position, failure?.Location.BaseUri ?? location.SourceUri, failure?.Location.EntityId, published,
string.Equals(oracle.Id, "not-wf-sa-074", StringComparison.Ordinal) ? failure?.IsInGeneralEntityReplacement : null,
                !experimental && string.Equals(oracle.Id, "rmt-e2e-61", StringComparison.Ordinal) && e.GetType() == typeof(XmlException)
                    && location.Line == 0 && location.Position == 0
                    && string.Equals(e.Message, "There is no Unicode byte order mark. Cannot switch to Unicode."
, StringComparison.Ordinal) ? "Xml_MissingByteOrderMark" : null,
                diagnosticBasis,
string.Equals(oracle.Id, "rmt-e2e-27", StringComparison.Ordinal) ? e.InnerException?.GetType().FullName : null);
        }
        catch (Exception e) when (e is IOException or ArgumentException or NotSupportedException or InvalidOperationException)
        { return new(engine, e is NotSupportedException ? "policy-error" : "harness-error", null,
            e.GetType().FullName, null, e.HResult, e.Message, null, null, null, null, published); }
    }

    private static bool Matches(Observation baseline, Observation actual) => string.Equals(baseline.Outcome, actual.Outcome, StringComparison.Ordinal) && string.Equals(baseline.Category, actual.Category
, StringComparison.Ordinal) && string.Equals(baseline.Code, actual.Code, StringComparison.Ordinal) && string.Equals(baseline.ExceptionType, actual.ExceptionType
, StringComparison.Ordinal) && baseline.Line == actual.Line && baseline.Column == actual.Column
        && (baseline.IsInGeneralEntityReplacement is null && actual.IsInGeneralEntityReplacement is null
            || string.Equals(baseline.SourceUri, actual.SourceUri, StringComparison.Ordinal) && baseline.EntityId == actual.EntityId
                && baseline.IsInGeneralEntityReplacement == actual.IsInGeneralEntityReplacement)
        && baseline.PublishedElements == actual.PublishedElements
        && string.Equals(baseline.NativeResourceTextMatch, actual.NativeResourceTextMatch
, StringComparison.Ordinal) && string.Equals(baseline.DiagnosticBasis, actual.DiagnosticBasis
, StringComparison.Ordinal) && string.Equals(baseline.ImmediateInnerExceptionType, actual.ImmediateInnerExceptionType, StringComparison.Ordinal);

    private static bool HasGuardMessage(Exception error, string phrase) =>
        Selection.MatchesXmlDiagnostic(error, phrase);

    private static bool IsRawCharData(string id) =>
        id is "not-wf-sa-025" or "not-wf-sa-026" or "not-wf-sa-029";

    private static Utf8SpanObservation ObserveUtf8Span(byte[] bytes)
    {
        var reader = new Utf8XmlReader(bytes.AsSpan(), isFinalBlock: true, new Utf8XmlReaderState());
        try
        {
            while (reader.Read()) { }
            int consumed = (int)reader.BytesConsumed;
            return new("shipping-utf8-span", "unexpected-success", null, null, consumed, consumed);
        }
        catch (Exception e) when (e is FormatException or ArgumentException or InvalidOperationException)
        {
            int consumed = (int)reader.BytesConsumed;
            bool matches = IsRawCloseException(e);
            return new("shipping-utf8-span", matches ? "normative-rejection-corroborated" : "rejection-mismatch",
                e.GetType().FullName, e.Message, consumed, consumed);
        }
    }

    private static Utf8FeedSplitObservation ObserveUtf8FeedSplit(byte[] bytes, int split)
    {
        var state = new Utf8XmlReaderState();
        int first = 0, second = 0;
        bool secondAttempted = false;
        string phase = "first-nonfinal";
        Utf8FeedSplitObservation Result(string outcome, Exception? error = null) => new(split, phase, first,
            secondAttempted ? second : null, (long)first + second, (long)first + second,
            error?.GetType().FullName, error?.Message, outcome);
        var r1 = new Utf8XmlReader(bytes.AsSpan(0, split), isFinalBlock: false, state);
        try
        {
            while (r1.Read()) { }
            first = (int)r1.BytesConsumed;
            state = r1.CurrentState;
        }
        catch (Exception e) when (e is FormatException or ArgumentException or InvalidOperationException)
        {
            first = (int)r1.BytesConsumed;
            bool matches = IsRawCloseException(e);
            return Result(matches ? "normative-rejection-corroborated" : "rejection-mismatch", e);
        }
        secondAttempted = true;
        phase = "second-final";
        var r2 = new Utf8XmlReader(bytes.AsSpan(first), isFinalBlock: true, state);
        try
        {
            while (r2.Read()) { }
            second = (int)r2.BytesConsumed;
            return Result("unexpected-success");
        }
        catch (Exception e) when (e is FormatException or ArgumentException or InvalidOperationException)
        {
            second = (int)r2.BytesConsumed;
            bool matches = IsRawCloseException(e);
            return Result(matches ? "normative-rejection-corroborated" : "rejection-mismatch", e);
        }
    }

    private static bool IsRawCloseException(Exception error) =>
        error.GetType() == typeof(FormatException) && error.Message.Contains("]]>", StringComparison.Ordinal);

    private sealed class ByteSegment : ReadOnlySequenceSegment<byte>
    {
        internal ByteSegment(ReadOnlyMemory<byte> memory) => Memory = memory;

        internal ByteSegment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new ByteSegment(memory) { RunningIndex = RunningIndex + Memory.Length };
            Next = next;
            return next;
        }
    }

    private static Utf8SequenceObservation ObserveUtf8Sequence(byte[] bytes, DiagnosticCase oracle)
    {
        var first = new ByteSegment(bytes.AsMemory(0, 0));
        var last = first;
        for (int i = 0; i < bytes.Length; i++)
        {
            last = last.Append(bytes.AsMemory(i, 1));
            last = last.Append(bytes.AsMemory(i + 1, 0));
        }
        var sequence = new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
        int segmentCount = 0;
        for (ReadOnlySequenceSegment<byte>? segment = first; segment is not null; segment = segment.Next)
            segmentCount++;
        var reader = new Utf8XmlReader(sequence, isFinalBlock: true, new Utf8XmlReaderState());
        SequencePosition position = default;
        Exception? error = null;
        try
        {
            while (reader.Read()) { }
            position = reader.Position;
        }
        catch (Exception e) when (e is FormatException or ArgumentException or InvalidOperationException)
        {
            position = reader.Position;
            error = e;
        }
        // Validate object identity and the local index before deriving any offset.
        // Slice alone can accept a foreign segment with a coincident RunningIndex.
        long? consumed = null;
        long offset = 0;
        for (ReadOnlySequenceSegment<byte>? segment = first; segment is not null; segment = segment.Next)
        {
            if (ReferenceEquals(position.GetObject(), segment))
            {
                int index = position.GetInteger();
                if (index >= 0 && index <= segment.Memory.Length) consumed = offset + index;
                break;
            }
            offset += segment.Memory.Length;
        }
        long bytesProcessed = reader.BytesConsumed;
        string outcome = consumed is null ? "invalid-position-mismatch"
            : error is null ? "unexpected-success"
            : IsRawCloseException(error) && sequence.Length == oracle.Length
                && segmentCount == 2 * oracle.Length + 1
                ? "normative-rejection-corroborated" : "rejection-mismatch";
        return new("shipping-utf8-sequence", sequence.Length, segmentCount, consumed, bytesProcessed,
            error?.GetType().FullName, error?.Message, outcome);
    }

    private static string? ExpectedCategory(string id) => id switch {
        "not-wf-sa-025" or "not-wf-sa-026" or "not-wf-sa-029" => "raw-cdata-close-in-character-data",
        "not-wf-sa-074" => "parsed-entity-content",
        "not-wf-sa-102" or "o-p26fail1" or "o-p26fail2" => "invalid-version-number",
        "rmt-ns-e1.0-13c" => "reserved-xmlns-element-prefix",
        "rmt-ns10-043" or "rmt-ns10-044" => "colon-in-dtd-declaration-name",
        "rmt-ns10-012" => "duplicate-expanded-attribute",
        "rmt-ns10-042" => "colon-in-pi-target",
        "hst-lhs-007" or "hst-lhs-008" => "encoding-bom-conflict",
        "rmt-e2e-61" => "encoding-declaration-byte-mismatch",
        "rmt-e2e-27" => "malformed-utf8",
        _ => null };

    private static Uri Resolve(MatrixSnapshot snapshot, string manifest, IEnumerable<XElement> ancestors)
    {
        Uri basis = new(manifest); snapshot.Check(basis);
        foreach (var ancestor in ancestors)
            if (ancestor.Attribute(XNamespace.Xml + "base") is { } value)
            { basis = new Uri(basis, value.Value); snapshot.Check(basis); }
        return basis;
    }
    private static void CheckDirectory(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || !value.EndsWith('/') || value.StartsWith('/')
            || value.IndexOfAny(['\\', '%', ':', '?', '#']) >= 0 || HasDotSegment(value))
            throw new InvalidDataException("Overlay requires plain relative directories.");
    }
    private static bool HasDotSegment(ReadOnlySpan<char> value)
    {
        foreach (Range range in value.Split('/'))
            if (value[range] is "." or "..") return true;
        return false;
    }
    private static byte[] ReadCanonicalOverlay(MatrixSnapshot snapshot)
    {
        using var input = typeof(SelectedDiagnostics).Assembly.GetManifestResourceStream(
            "XmlConformance.overlays.w3c-20130923-paths.json")
            ?? throw new InvalidDataException("Missing canonical overlay resource.");
        snapshot.Charge(359);
        byte[] bytes = new byte[359];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1
            || !string.Equals(Hash(bytes), "c541968b9b80dbc2619cfc2daf6bb550b0d0fecfe7e11d9db136fe25f97df53f", StringComparison.Ordinal))
            throw new InvalidDataException("Canonical overlay resource identity mismatch.");
        return bytes;
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private const string Usage = "--diagnostics <manifest> <new-report.json> [--overlay <local-json> | --canonical-overlay] [--transport-parity] [--public-candidate] --case <exact-original-id> (maximum 32)";
}

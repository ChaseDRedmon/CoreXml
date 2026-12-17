using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml;
using System.Xml;
using System.Xml.Linq;

namespace XmlConformance;

// Separate opt-in evaluator. Expected output is always raw bytes, never an XML oracle.
internal sealed class CanonicalResourceLimitException(string message) : IOException(message) { }

internal static class CanonicalComparison
{
    private const int FileLimit = 4 * 1024 * 1024;
    private const int TotalLimit = 64 * 1024 * 1024;
    private static readonly JsonSerializerOptions s_indentedJson = new() { WriteIndented = true };

    internal static int Run(string[] args)
    {
        bool dtdAware = args.Length > 0 && string.Equals(args[0], "--canonical-dtd", StringComparison.Ordinal);
        var rows = new List<object>();
        try
        {
            if (args.Length < 6) throw new ArgumentException("Expected --canonical or --canonical-dtd <manifest> <report> [--overlay <json>] --case <exact-id> <OUTPUT|OUTPUT3> (maximum 32).");
            string manifest = Path.GetFullPath(args[1]);
            string root = Path.GetDirectoryName(manifest)!;
            string? overlayPath = null, actualBytesPath = null;
            var captured = new List<object>();
            var selections = new List<(string Id, string Attribute)>();
            for (int i = 3; i < args.Length;)
            {
                if (string.Equals(args[i], "--overlay", StringComparison.Ordinal) && overlayPath is null && i + 1 < args.Length)
                { overlayPath = args[i + 1]; i += 2; }
                else if (string.Equals(args[i], "--actual-bytes", StringComparison.Ordinal) && actualBytesPath is null && i + 1 < args.Length && dtdAware)
                { actualBytesPath = args[i + 1]; i += 2; }
                else if (string.Equals(args[i], "--case", StringComparison.Ordinal) && i + 2 < args.Length)
                {
                    string id = args[i + 1], attribute = args[i + 2];
                    if (string.IsNullOrWhiteSpace(id) || attribute is not ("OUTPUT" or "OUTPUT3")
                        || selections.Contains((id, attribute)) || selections.Count == 32)
                        throw new ArgumentException("Selections must be 1–32 unique exact ID/OUTPUT-or-OUTPUT3 pairs.");
                    selections.Add((id, attribute)); i += 3;
                }
                else throw new ArgumentException("Unknown, duplicate or incomplete canonical option.");
            }
            if (selections.Count == 0) throw new ArgumentException("Explicit selections are required.");
            if (actualBytesPath is not null && selections.Any(s => !string.Equals(s.Attribute, "OUTPUT"
, StringComparison.Ordinal) || s.Id is not ("ibm-valid-P29-ibm29v01.xml" or "sa02")))
                throw new ArgumentException("Actual-byte capture is limited to P29 and sa02 original OUTPUT selections.");
            var snapshot = new Snapshot(root);
            byte[] manifestBytes = snapshot.Read(new Uri(manifest));
            using var source = new MemoryStream(manifestBytes, writable: false);
            using var reader = XmlReader.Create(source, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Parse, XmlResolver = snapshot,
                MaxCharactersInDocument = TotalLimit, MaxCharactersFromEntities = TotalLimit
            }, manifest);
            var catalog = XDocument.Load(reader);
            var cases = Catalog.Validate(catalog);
            if (overlayPath is not null)
            {
                long length = new FileInfo(overlayPath).Length;
                if (length > FileLimit) throw new CanonicalResourceLimitException("Overlay exceeds byte limit.");
                snapshot.Charge(checked((int)length));
            }
            var overlay = overlayPath is null ? null : CatalogOverlay.Apply(catalog, manifest, overlayPath);
            bool success = true;
            foreach (var selection in selections)
            {
                string status = "invalid-selection", detail = "";
                string? inputPath = null, expectedPath = null;
                byte[]? input = null, expected = null, actual = null;
                int? difference = null;
                Dictionary<string, string>? attributes = null;
                try
                {
                    var matches = cases.Where(t => string.Equals((string?)t.Attribute("ID"), selection.Id, StringComparison.Ordinal)).ToArray();
                    if (matches.Length != 1) throw new ArgumentException("ID must match exactly one catalog TEST.");
                    var test = matches[0];
                    attributes = test.Attributes().ToDictionary(a => a.Name.ToString(), a => a.Value, StringComparer.Ordinal);
                    string Get(string name) => (string?)test.Attribute(name) ?? "";
                    if (string.IsNullOrWhiteSpace(Get(selection.Attribute)))
                        throw new ArgumentException("Selected output attribute is absent or empty; no fallback.");
                    if (string.IsNullOrWhiteSpace(Get("URI")))
                        throw new ArgumentException("Input URI is absent or empty; no fallback.");
                    // Check every intermediate xml:base, not only its final resolved target.
                    Uri basis = new(manifest);
                    snapshot.Check(basis);
                    foreach (var ancestor in test.AncestorsAndSelf().Reverse())
                        if (ancestor.Attribute(XNamespace.Xml + "base") is { } value)
                        { basis = new Uri(basis, value.Value); snapshot.Check(basis); }
                    Uri inputUri = new(basis, Get("URI"));
                    Uri expectedUri = new(basis, Get(selection.Attribute));
                    inputPath = snapshot.Check(inputUri);
                    expectedPath = snapshot.Check(expectedUri);
                    input = snapshot.Read(inputUri);
                    expected = snapshot.Read(expectedUri);
                    if (string.Equals(selection.Attribute, "OUTPUT3", StringComparison.Ordinal))
                    { status = "output3-not-evaluated"; detail = "Validating Third Canonical Form is unsupported."; }
                    else if (!string.Equals(Get("TYPE"), "valid", StringComparison.Ordinal))
                    { status = "unsupported"; detail = "Only catalog TYPE=valid cases are eligible; invalid or missing TYPE is not valid."; }
                    else if (Selection.SkipReason(Get("TYPE"), Get("RECOMMENDATION"), Get("VERSION"), Get("EDITION"), Get("NAMESPACE"), Get("ENTITIES")) is { } reason)
                    { status = "unsupported"; detail = reason; }
                    else
                    {
                        int outputLimit = Math.Min(FileLimit, TotalLimit - snapshot.Total);
                        if (outputLimit == 0) throw new CanonicalResourceLimitException("Aggregate snapshot/output byte limit exceeded.");
                        actual = CandidateCanonicalOutput.Render(input, outputLimit, dtdAware,
                            Path.GetFileName(inputPath), inputUri);
                        if (actual.Length > FileLimit) throw new CanonicalResourceLimitException("Output exceeds byte limit.");
                        snapshot.Charge(actual.Length);
                        int common = Math.Min(actual.Length, expected.Length), index = 0;
                        while (index < common && actual[index] == expected[index]) index++;
                        difference = index == common && actual.Length == expected.Length ? null : index;
                        status = difference is null ? "pass" : "mismatch";
                    }
                }
                catch (CanonicalResourceLimitException e) { status = "resource-limit"; detail = e.Message; }
                catch (InvalidOperationException e) { status = "resource-limit"; detail = e.Message; }
                catch (ParserFailure e)
                {
                    status = e.Code switch
                    {
                        ParserErrorCode.DocumentLimit or ParserErrorCode.EntityLimit or ParserErrorCode.EntityNestingLimit
                            or ParserErrorCode.ElementNestingLimit or ParserErrorCode.ContentModelNestingLimit
                            or ParserErrorCode.LocationLimit => "resource-limit",
                        ParserErrorCode.ExternalResource or ParserErrorCode.UnsupportedDtdProfile
                            or ParserErrorCode.UnsupportedEncoding => "unsupported",
                        _ => "parse-error"
                    };
                    detail = $"{e.Code}: {e.Message}";
                }
                catch (NotSupportedException e) { status = "unsupported"; detail = e.Message; }
                catch (XmlProcessingException e) when (e.FailureKind == XmlProcessingFailureKind.DtdProhibited) { status = "unsupported"; detail = e.Message; }
                catch (XmlProcessingException e) when (e.FailureKind is
                    XmlProcessingFailureKind.MaxDepthExceeded or
                    XmlProcessingFailureKind.MaxAttributesExceeded or
                    XmlProcessingFailureKind.MaxNameLengthExceeded or
                    XmlProcessingFailureKind.MaxSizeExceeded or
                    XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded)
                { status = "resource-limit"; detail = e.Message; }
                catch (Exception e) when (e is XmlProcessingException or XmlException) { status = IsResourceLimit(e) ? "resource-limit" : "parse-error"; detail = e.Message; }
                catch (FormatException e) { status = "parse-error"; detail = e.Message; }
                catch (ArgumentException e) { status = "invalid-selection"; detail = e.Message; }
                catch (JsonException e) { status = "invalid-input"; detail = e.Message; }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
                { status = "invalid-input"; detail = e.Message; }
                success &= string.Equals(status, "pass", StringComparison.Ordinal);
                if (actualBytesPath is not null)
                    captured.Add(new { selection.Id, selection.Attribute,
                        OutputBase64 = (status is "pass" or "mismatch") && actual is not null
                            ? Convert.ToBase64String(actual) : null });
                rows.Add(new { selection.Id, selection.Attribute, Status = status, Detail = detail,
                    Attributes = attributes, InputPath = inputPath, ExpectedPath = expectedPath,
                    Input = Identity(input), Expected = Identity(expected), Actual = Identity(actual), FirstDifferingByte = difference });
            }
            using var report = new FileStream(args[2], FileMode.CreateNew, FileAccess.Write);
            JsonSerializer.Serialize(report, new
            {
                Profile = dtdAware
                    ? "Experimental decoded Stream XML1.0 internal-DTD Second Canonical Form subset; finite notation identifiers, no parameter references/external IO; not certification"
                    : "Experimental XML1.0 DTD-free UTF8 Second Canonical Form; not certification",
                Manifest = manifest, ManifestIdentity = Identity(manifestBytes), AppliedOverlay = overlay,
                FileLimit, TotalLimit, SnapshotAndOutputBytes = snapshot.Total, Results = rows
            }, s_indentedJson);
            // The ordinary report and exit still describe comparison to immutable OUTPUT.
            // Capture only the actual successful renderer return, never reconstructed bytes.
            if (actualBytesPath is not null)
            {
                report.Dispose();
                using var comparison = File.OpenRead(args[2]);
                var comparisonIdentity = new { Length = comparison.Length,
                    Sha256 = Convert.ToHexString(SHA256.HashData(comparison)).ToLowerInvariant() };
                using var capture = new FileStream(actualBytesPath, FileMode.CreateNew, FileAccess.Write);
                JsonSerializer.Serialize(capture, new { ComparisonReport = comparisonIdentity, Results = captured },
                    s_indentedJson);
            }
            return success ? 0 : 1;
        }
        catch (CanonicalResourceLimitException e)
        { Console.Error.WriteLine("Canonical resource-limit: " + e.Message); return 2; }
        catch (Exception e) when (e is (XmlProcessingException or XmlException) && IsResourceLimit(e))
        { Console.Error.WriteLine("Canonical resource-limit: " + e.Message); return 2; }
        catch (Exception e) when (e is ArgumentException or IOException or InvalidDataException or UnauthorizedAccessException or XmlProcessingException or XmlException or JsonException)
        { Console.Error.WriteLine("Canonical selection/input error: " + e.Message); return 2; }
    }

    private static bool IsResourceLimit(Exception error)
    {
        if (string.Equals(Selection.PolicyReason(error), "resource-limit-policy", StringComparison.Ordinal)) return true;
        for (Exception? cause = error.InnerException; cause is not null; cause = cause.InnerException)
            if (cause is CanonicalResourceLimitException) return true;
        return false;
    }

    private static object? Identity(byte[]? bytes) => bytes is null ? null : new
    { Length = bytes.Length, Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() };

    private sealed class Snapshot(string root) : XmlResolver
    {
        private readonly Dictionary<string, byte[]> files = new(StringComparer.Ordinal);
        internal int Total { get; private set; }
        public override ICredentials? Credentials { set { } }
        internal string Check(Uri uri)
        {
            // Include ancestors of the corpus root, which the shared resolver does not inspect.
            for (string? parent = Path.GetFullPath(root); parent is not null; parent = Path.GetDirectoryName(parent))
                if ((File.GetAttributes(parent) & FileAttributes.ReparsePoint) != FileAttributes.None)
                    throw new IOException("Linked corpus ancestors are not allowed.");
            return LocalCatalogResolver.CheckedPath(root, uri);
        }
        internal void Charge(int count)
        {
            if (count > TotalLimit - Total) throw new CanonicalResourceLimitException("Aggregate snapshot/output byte limit exceeded.");
            Total += count;
        }
        internal byte[] Read(Uri uri)
        {
            string path = Check(uri);
            if (files.TryGetValue(path, out var bytes)) return bytes;
            using var stream = File.OpenRead(path);
            if (stream.Length > FileLimit || stream.Length > TotalLimit - Total)
                throw new CanonicalResourceLimitException("File or aggregate snapshot byte limit exceeded.");
            bytes = new byte[checked((int)stream.Length)];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1) throw new IOException("File changed while snapshotting.");
            Charge(bytes.Length); files.Add(path, bytes); return bytes;
        }
        public override Uri ResolveUri(Uri? baseUri, string? relativeUri)
        {
            if (baseUri is not null) Check(baseUri);
            Uri resolved = base.ResolveUri(baseUri, relativeUri);
            Check(resolved);
            return resolved;
        }
        public override object GetEntity(Uri absoluteUri, string? role, Type? ofObjectToReturn) =>
            new MemoryStream(Read(absoluteUri), writable: false);
    }
}

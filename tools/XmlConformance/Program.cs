using System.Text.Json;
using System.Text.Xml;
using System.Xml;
using System.Xml.Linq;
using XmlConformance;
using XmlTools.Shared.HistoricalNativeReader;

if (args.Length > 0 && args[0] is "--canonical" or "--canonical-dtd") return CanonicalComparison.Run(args);
if (args.Length > 0 && string.Equals(args[0], "--name-event-roundtrip", StringComparison.Ordinal)) return NameEventRoundtrip.Run(args);
if (args.Length > 0 && string.Equals(args[0], "--namespace-copy", StringComparison.Ordinal)) return NamespaceCopy.Run(args);
if (args.Length > 0 && string.Equals(args[0], "--edition-matrix", StringComparison.Ordinal)) return EditionMatrix.Run(args);
if (args.Length > 0 && string.Equals(args[0], "--schema-matrix", StringComparison.Ordinal)) return SchemaValidationMatrix.Run(args);
if (args.Length > 0 && string.Equals(args[0], "--diagnostics", StringComparison.Ordinal)) return SelectedDiagnostics.Run(args);
if (args.Length > 0 && args[0] is "--validate-dtd" or "--probe-children-content-rule" or "--validate-production-dtd") return DtdValidationComparison.Run(args);

// The ordinary corpus runner uses the same public default route as the matrix.
// Retain the historical whole-native control explicitly; never infer it from AllowDtd.
int nativeFlags = args.Count(a => string.Equals(a, "--production-native-reader", StringComparison.Ordinal));
bool productionNativeReader = nativeFlags == 1;
if (productionNativeReader) args = args.Where(a => !string.Equals(a, "--production-native-reader", StringComparison.Ordinal)).ToArray();
if (nativeFlags > 1 || (args.Length != 2 && (args.Length != 4 || !string.Equals(args[2], "--overlay", StringComparison.Ordinal))))
{
    Console.Error.WriteLine("Usage: XmlConformance <path/to/xmlconf.xml> <report.json> [--overlay <paths.json>] [--production-native-reader]");
    return 2;
}
string manifest = Path.GetFullPath(args[0]);
string root = Path.GetDirectoryName(manifest)!;
var catalogSettings = new XmlReaderSettings
{
    DtdProcessing = DtdProcessing.Parse,
    XmlResolver = new LocalCatalogResolver(root),
    MaxCharactersInDocument = 32 * 1024 * 1024,
    MaxCharactersFromEntities = 16 * 1024 * 1024
};
using var catalogReader = XmlReader.Create(manifest, catalogSettings);
var catalog = XDocument.Load(catalogReader);
var cases = Catalog.Validate(catalog);
var overlay = args.Length == 4 ? CatalogOverlay.Apply(catalog, manifest, args[3]) : null;
var options = new XmlSerializerOptions { AllowDtd = true, MaxDepth = 1024 };
var results = new List<CaseResult>();
foreach (var test in cases)
{
    var attributes = test.Attributes().ToDictionary(a => a.Name.ToString(), a => a.Value, StringComparer.Ordinal);
    string Get(string name) => (string?)test.Attribute(name) ?? "";
    string id = Get("ID");
    string kind = Get("TYPE");
    string recommendation = Get("RECOMMENDATION");
    string? skipped = Selection.SkipReason(kind, recommendation, Get("VERSION"), Get("EDITION"), Get("NAMESPACE"), Get("ENTITIES"));
    if (skipped is not null) { results.Add(new(id, "not-run", skipped, attributes)); continue; }
    try
    {
        Uri baseUri = Catalog.ResolveBaseUri(manifest, test.AncestorsAndSelf().Reverse());
        string path = LocalCatalogResolver.CheckedPath(root, new Uri(baseUri, Get("URI")));
        using var input = File.OpenRead(path);
        bool accepted = true;
        string message = "";
        try { using var reader = productionNativeReader ? HistoricalNativeReaderFactory.CreateReader(input, options) : options.CreateReader(input); while (reader.Read()) { } }
        catch (Exception e) when (e is XmlException or XmlProcessingException)
        {
            accepted = false;
            message = e.Message;
            if (Selection.PolicyReason(e) is { } policy)
            { results.Add(new(id, "not-run", policy + ": " + message, attributes)); continue; }
        }
        // A nonvalidating processor must accept validity errors in well-formed documents.
        bool expected = kind is "valid" or "invalid";
        results.Add(new(id, accepted == expected ? "pass" : "fail", message, attributes));
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
    {
        // Harness failures (missing files, paths, encodings) are never parser passes.
        results.Add(new(id, "harness-error", e.Message, attributes));
    }
}
var counts = results.GroupBy(r => r.Status, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
var report = new
{
    Runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
    Profile = productionNativeReader
        ? "XML1.0 edition5 / NS1.0 edition3; namespace-aware nonvalidating; internal DTD only"
        : "XML1.0 edition5 / NS1.0 edition3; public candidate; namespace-aware nonvalidating; bounded internal DTD; strict UTF8/UTF16",
    Manifest = manifest,
    Counts = counts,
    AppliedOverlay = overlay,
    Limitations = "No canonical output/DTD validity check; not-run is not pass; rejection reason not certified. No XML1.1, external resources, or namespace-disabled profile.",
    Results = results
};
var reportNode = JsonSerializer.SerializeToNode(report)!;
reportNode["RoutingContract"] = MatrixEngineIdentity.RoutingContract;
reportNode["ReaderBackend"] = productionNativeReader ? MatrixEngineIdentity.HistoricalBackend : MatrixEngineIdentity.OwnedBackend;
reportNode["EngineIdentity"] = JsonSerializer.SerializeToNode(MatrixEngineIdentity.Capture("production", productionNativeReader));
if (!productionNativeReader)
{
    reportNode["ProductionPolicy"] = JsonSerializer.SerializeToNode(EditionMatrix.CandidateProductionPolicy());
    reportNode["Transport"] = "Public candidate original-byte Stream; strict UTF8/UTF16";
}
File.WriteAllText(args[1], reportNode.ToJsonString(XmlConformanceJson.Indented));
Console.WriteLine(JsonSerializer.Serialize(counts));
Console.WriteLine("Report: " + Path.GetFullPath(args[1]));
return results.Any(r => r.Status is "fail" or "harness-error") ? 1 : 0;

namespace XmlConformance
{
    internal static class XmlConformanceJson
    {
        internal static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    }

    public sealed record CaseResult(string Id, string Status, string Detail, Dictionary<string, string> Attributes);

    public static class Selection
    {
        internal static (int? Line, int? Position, string? SourceUri) XmlLocation(Exception? error) => error switch
        {
            XmlProcessingException owned => (owned.LineNumber, owned.LinePosition, owned.SourceUri),
            XmlException native => (native.LineNumber, native.LinePosition, native.SourceUri),
            _ => (null, null, null)
        };

        internal static bool MatchesXmlDiagnostic(Exception error, string raw) => error switch
        {
            XmlProcessingException owned => string.Equals(owned.Message, raw, StringComparison.Ordinal) ||
                string.Equals(owned.Message, new XmlProcessingException(raw, null, owned.LineNumber, owned.LinePosition).Message, StringComparison.Ordinal),
            XmlException native => string.Equals(native.Message, raw, StringComparison.Ordinal) ||
                string.Equals(native.Message, new XmlException(raw, null, native.LineNumber, native.LinePosition).Message, StringComparison.Ordinal),
            _ => false
        };

        public static string? PolicyReason(Exception error)
        {
            if (error is not (XmlException or XmlProcessingException)) return null;
            string message = error.Message;
            // Match known owned and native diagnostics using their actual location rendering,
            // without parsing/inventing coordinates or classifying arbitrary user exceptions.
            bool KnownDiagnostic(string raw) => MatchesXmlDiagnostic(error, raw);
            if (KnownDiagnostic("DTD processing is prohibited.")) return "dtd-prohibited-policy";
            if (KnownDiagnostic("Unexpanded XML entity references cannot be consumed as complete values."))
                return "unresolved-entity-policy";
            if (KnownDiagnostic("Unresolved references in namespace or XML context attributes are unsupported.") ||
                KnownDiagnostic("Standalone entity reference origin is outside the supported profile.") ||
                KnownDiagnostic("Undeclared raw entity references within parameter entities are outside the supported standalone profile."))
                return "unsupported-dtd-profile-policy";
            // Only the XML 1.0 candidate's known standalone/PE profile diagnostic.
            // Binding labels are bounded by Core; compare the whole raw/rendered diagnostic,
            // not a broad 'unsupported', 'DTD' or malformed-syntax substring.
            foreach (string kind in new[] { "external", "nonempty internal" })
            {
                string prefix = $"Standalone documents with parameter entity references exclude the {kind} parameter binding '";
                if (!message.StartsWith(prefix, StringComparison.Ordinal)) continue;
                int end = message.IndexOf("'.", prefix.Length, StringComparison.Ordinal);
                if (end > prefix.Length && end - prefix.Length <= 65
                    && message.AsSpan(prefix.Length, end - prefix.Length).IndexOfAny('\r', '\n', '\'') < 0
                    && KnownDiagnostic(message[..(end + 2)]))
                    return "unsupported-dtd-profile-policy";
            }
            if (KnownDiagnostic("The public byte reader supports only UTF-8 and UTF-16 encoding declarations.")
                || KnownDiagnostic("Unsupported XML byte signature/order.")) return "encoding-profile-policy";
            if (KnownDiagnostic("XML document character limit exceeded.")
                || KnownDiagnostic("XML expanded entity character limit exceeded.")
                || KnownDiagnostic("XML element nesting limit exceeded.")
                || KnownDiagnostic("XML entity nesting limit exceeded.")
                || KnownDiagnostic("XML entity invocation identifier limit exceeded.")
                || KnownDiagnostic("XML content-model nesting limit exceeded.")
                || KnownDiagnostic("XML line/column counter exceeds the supported range.")) return "resource-limit-policy";
            if (KnownDiagnostic("External XML entities and DTDs are not permitted.")) return "external-resource-policy";
            if (KnownDiagnostic("XML namespace comparison resource limit exceeded.")) return "resource-limit-policy";
            // Preserve existing native-reader policy matching, including localized quota diagnostics.
            if (error is not XmlException) return null;
            if (message.Contains("External XML entities and DTDs are not permitted.", StringComparison.Ordinal)) return "external-resource-policy";
            // System.Xml quota errors name their setting even in localized messages.
            if (message.Contains("MaxCharactersInDocument", StringComparison.Ordinal)
                || message.Contains("MaxCharactersFromEntities", StringComparison.Ordinal)
                || message.Contains("XML namespace comparison resource limit exceeded.", StringComparison.Ordinal)
                || message.Contains("XML depth exceeds the limit of", StringComparison.Ordinal)) return "resource-limit-policy";
            return null;
        }

        // Explicit Fourth execution only; the legacy Fifth selector and catalog remain unchanged.
        internal static string? FourthSkipReason(string kind, string recommendation, string version,
            string edition, string namespaces, string entities, bool authenticatedHistorical)
        {
            string[] Tokens(string value) => value.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            var versions = Tokens(version);
            var editions = Tokens(edition);
            if (recommendation.StartsWith("NS1.1", StringComparison.Ordinal)
                || (versions.Length != 0 && !versions.Contains("1.0"))
                || (versions.Length == 0 && string.Equals(recommendation, "XML1.1", StringComparison.Ordinal)))
                return "unsupported XML/namespace version";
            if (editions.Length != 0 && !editions.Contains("4")) return "different specification edition";
            if (editions.Length != 0 && versions.Length != 1 && !authenticatedHistorical)
                return "unresolved XML edition attribution";
            if (string.Equals(namespaces, "no", StringComparison.Ordinal)) return "namespace-disabled profile";
            if (entities.Length != 0 && !string.Equals(entities, "none", StringComparison.Ordinal)) return "external entities required by manifest";
            if (string.Equals(kind, "error", StringComparison.Ordinal)) return "optional-error case";
            if (kind is not ("valid" or "invalid" or "not-wf")) return "unknown expected category";
            return null;
        }

        public static string? SkipReason(string kind, string recommendation, string version, string edition, string namespaces, string entities)
        {
            if (recommendation.Contains("1.1", StringComparison.Ordinal) || (version.Length != 0 && !ContainsWhitespaceToken(version, "1.0"))) return "unsupported XML/namespace version";
            // EDITION denotes the XML edition even for namespace recommendations (testcases.dtd).
            if (edition.Length != 0 && !ContainsWhitespaceToken(edition, "5")) return "different specification edition";
            if (string.Equals(namespaces, "no", StringComparison.Ordinal)) return "namespace-disabled profile";
            if (entities.Length != 0 && !string.Equals(entities, "none", StringComparison.Ordinal)) return "external entities required by manifest";
            if (string.Equals(kind, "error", StringComparison.Ordinal)) return "optional-error case";
            if (kind is not ("valid" or "invalid" or "not-wf")) return "unknown expected category";
            return null;
        }

        private static bool ContainsWhitespaceToken(ReadOnlySpan<char> value, ReadOnlySpan<char> target)
        {
            int i = 0;
            while (i < value.Length)
            {
                while (i < value.Length && char.IsWhiteSpace(value[i])) i++;
                if (i >= value.Length) break;
                int start = i;
                while (i < value.Length && !char.IsWhiteSpace(value[i])) i++;
                if (value[start..i].SequenceEqual(target)) return true;
            }
            return false;
        }
    }
}

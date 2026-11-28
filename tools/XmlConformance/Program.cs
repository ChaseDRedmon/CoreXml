using System.Text.Json;
using System.Text.Xml;
using System.Xml;
using System.Xml.Linq;
using XmlConformance;

if (args.Length > 0 && args[0] is "--canonical" or "--canonical-dtd") return CanonicalComparison.Run(args);
if (args.Length > 0 && args[0] == "--name-event-roundtrip") return NameEventRoundtrip.Run(args);
if (args.Length > 0 && args[0] == "--namespace-copy") return NamespaceCopy.Run(args);
if (args.Length > 0 && args[0] == "--edition-matrix") return EditionMatrix.Run(args);
if (args.Length > 0 && args[0] == "--schema-matrix") return SchemaValidationMatrix.Run(args);
if (args.Length > 0 && args[0] == "--diagnostics") return SelectedDiagnostics.Run(args);
if (args.Length > 0 && args[0] is "--validate-dtd" or "--probe-children-content-rule") return DtdValidationComparison.Run(args);

if (args.Length != 2 && (args.Length != 4 || args[2] != "--overlay"))
{
    Console.Error.WriteLine("Usage: XmlConformance <path/to/xmlconf.xml> <report.json> [--overlay <paths.json>]");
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
    var attributes = test.Attributes().ToDictionary(a => a.Name.ToString(), a => a.Value);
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
        try { using var reader = options.CreateReader(input); while (reader.Read()) { } }
        catch (XmlException e)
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
var counts = results.GroupBy(r => r.Status).ToDictionary(g => g.Key, g => g.Count());
var report = new
{
    Runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
    Profile = "XML1.0 edition5 / NS1.0 edition3; namespace-aware nonvalidating; internal DTD only",
    Manifest = manifest,
    Counts = counts,
    AppliedOverlay = overlay,
    Limitations = "No canonical output/DTD validity check; not-run is not pass; rejection reason not certified. No XML1.1, external resources, or namespace-disabled profile.",
    Results = results
};
File.WriteAllText(args[1], JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine(JsonSerializer.Serialize(counts));
Console.WriteLine("Report: " + Path.GetFullPath(args[1]));
return results.Any(r => r.Status is "fail" or "harness-error") ? 1 : 0;

namespace XmlConformance
{
    public sealed record CaseResult(string Id, string Status, string Detail, Dictionary<string, string> Attributes);

    public static class Selection
    {
        public static string? PolicyReason(XmlException error)
        {
            string message = error.Message;
            // The public candidate facade normalizes Core's private ParserFailure to XmlException.
            // Match only known raw diagnostics (or their standard XmlException location rendering),
            // without referencing the inaccessible Core type or parsing/inventing coordinates.
            bool KnownDiagnostic(string raw) => string.Equals(message, raw, StringComparison.Ordinal)
                || string.Equals(message, new XmlException(raw, null, error.LineNumber, error.LinePosition).Message,
                    StringComparison.Ordinal);
            if (KnownDiagnostic("DTD processing is prohibited.")) return "dtd-prohibited-policy";
            if (KnownDiagnostic("The public byte reader supports only UTF-8 and UTF-16 encoding declarations.")
                || KnownDiagnostic("Unsupported XML byte signature/order.")) return "encoding-profile-policy";
            if (KnownDiagnostic("XML document character limit exceeded.")
                || KnownDiagnostic("XML expanded entity character limit exceeded.")
                || KnownDiagnostic("XML element nesting limit exceeded.")
                || KnownDiagnostic("XML entity nesting limit exceeded.")
                || KnownDiagnostic("XML entity invocation identifier limit exceeded.")
                || KnownDiagnostic("XML content-model nesting limit exceeded.")
                || KnownDiagnostic("XML line/column counter exceeds the supported range.")) return "resource-limit-policy";
            // Preserve existing native-reader policy matching, including localized quota diagnostics.
            if (message.Contains("External XML entities and DTDs are not permitted.", StringComparison.Ordinal)) return "external-resource-policy";
            // System.Xml quota errors name their setting even in localized messages.
            if (message.Contains("MaxCharactersInDocument", StringComparison.Ordinal)
                || message.Contains("MaxCharactersFromEntities", StringComparison.Ordinal)
                || message.Contains("XML namespace comparison resource limit exceeded.", StringComparison.Ordinal)
                || message.Contains("XML depth exceeds the limit of", StringComparison.Ordinal)) return "resource-limit-policy";
            return null;
        }

        public static string? SkipReason(string kind, string recommendation, string version, string edition, string namespaces, string entities)
        {
            if (recommendation.Contains("1.1", StringComparison.Ordinal) || (version.Length != 0 && !version.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Contains("1.0"))) return "unsupported XML/namespace version";
            // EDITION denotes the XML edition even for namespace recommendations (testcases.dtd).
            if (edition.Length != 0 && !edition.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Contains("5")) return "different specification edition";
            if (namespaces == "no") return "namespace-disabled profile";
            if (entities.Length != 0 && entities != "none") return "external entities required by manifest";
            if (kind == "error") return "optional-error case";
            if (kind is not ("valid" or "invalid" or "not-wf")) return "unknown expected category";
            return null;
        }
    }
}

using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Schema;
using System.Text.Xml.Serialization;
using ManagedSerializer = System.Text.Xml.XmlSerializer;

internal static class Program
{
    private const string Ns = "urn:stx:msxml:order";
    private const int Cap = 16384;
    private static readonly Dictionary<string, string> Pins = new()
    {
        ["order.xsd"] = "f53adf37c2fa6023cb37ff7a520fda7d204cccfaf64f2342c89fb79339c4cdd8",
        ["valid.xml"] = "b13daf90892c6b17a6aa248ec1afe66c30fcbd49b69b7710b5ef14c15d944b20",
        ["invalid-order.xml"] = "e4ece243c6f3178d661577db526f8876a5bcbbb15feb5dc2bf83968fec237450",
        ["invalid-value.xml"] = "a9624afb5d0d35f15487cacc41461a068efff64f15aababdac01a2ef6b642716",
        ["bad-schema.xsd"] = "739d6eb22cb5644569e8d273c636bb774933c68b5126a96df6295cf018f3bd5b"
    };

    public static int Main(string[] args)
    {
        // No arbitrary documents, schemas, switches, or fallback fixture discovery.
        if (args.Length != 3 || args[2].Length != 40 || !args[2].All(Uri.IsHexDigit))
        {
            Console.Error.WriteLine("Usage: MsxmlManagedControls <fixture-directory> <new-report.json> <40-hex-source-revision>");
            return 2;
        }
        var start = DateTimeOffset.UtcNow;
        var rows = new List<object>();
        var authenticated = new Dictionary<string, byte[]>();
        var passed = false;
        string? failure = null;
        string? fixture = null;
        var route = "authentication";
        var stage = "read-and-authenticate";
        var rowStart = start;
        void Begin(string name, string currentRoute, string currentStage)
        {
            fixture = name;
            route = currentRoute;
            stage = currentStage;
            rowStart = DateTimeOffset.UtcNow;
        }
        try
        {
            foreach (var pin in Pins)
            {
                Begin(pin.Key, "authentication", "read-and-authenticate");
                using var input = File.OpenRead(Path.Combine(args[0], pin.Key));
                Require(input.Length <= Cap, "Raw input limit");
                using var buffer = new MemoryStream();
                var chunk = new byte[1024];
                int count;
                while ((count = input.Read(chunk)) != 0)
                {
                    Require(buffer.Length + count <= Cap, "Raw input limit");
                    buffer.Write(chunk, 0, count);
                }
                var bytes = buffer.ToArray();
                Require(Hash(bytes) == pin.Value, "Fixture authentication: " + pin.Key);
                authenticated.Add(pin.Key, bytes);
            }
            foreach (var name in new[] { "valid.xml", "invalid-order.xml", "invalid-value.xml" })
            {
                var began = DateTimeOffset.UtcNow;
                Begin(name, "grammar-no-schema", "read-and-assert");
                var nodes = new List<object>();
                var names = new List<string>();
                var texts = new List<string>();
                using var reader = Reader(authenticated[name]);
                while (reader.Read())
                {
                    GuardDepth(reader);
                    if (reader.NodeType == XmlNodeType.Element)
                        names.Add("{" + reader.NamespaceURI + "}" + reader.LocalName);
                    if (reader.NodeType == XmlNodeType.Text) texts.Add(reader.Value);
                    if (reader.NodeType is XmlNodeType.Element or XmlNodeType.EndElement or XmlNodeType.Text
                        or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace or XmlNodeType.CDATA)
                        nodes.Add(new { kind = reader.NodeType.ToString(), reader.Depth,
                            name = reader.NodeType is XmlNodeType.Element or XmlNodeType.EndElement
                                ? "{" + reader.NamespaceURI + "}" + reader.LocalName : null,
                            text = reader.HasValue ? reader.Value : null });
                }
                rows.Add(new { route = "grammar-no-schema", name, began, end = DateTimeOffset.UtcNow, nodes });
                var reversed = name == "invalid-order.xml";
                Require(names.SequenceEqual(new[] { "{" + Ns + "}order",
                    "{" + Ns + "}" + (reversed ? "quantity" : "code"),
                    "{" + Ns + "}" + (reversed ? "code" : "quantity") }), "Grammar expanded-name/order mismatch");
                Require(texts.SequenceEqual(reversed ? new[] { "2", "A1" } :
                    new[] { "A1", name == "invalid-value.xml" ? "0" : "2" }), "Grammar text/order mismatch");
            }
            Begin("order.xsd", "good-schema-compilation", "add");
            var good = GoodSet(authenticated, rows, s => stage = s);
            foreach (var name in new[] { "valid.xml", "invalid-order.xml", "invalid-value.xml" })
            {
                var began = DateTimeOffset.UtcNow;
                Begin(name, "System.Xml-XSD", "validate-and-assert");
                var events = Validate(authenticated[name], good);
                rows.Add(new { route = "System.Xml-XSD", name, began, end = DateTimeOffset.UtcNow,
                    valid = events.Count == 0, events });
                Require(name == "valid.xml" ? events.Count == 0 : events.Any(e => e.Severity == "Error"),
                    "Unexpected XSD outcome: " + name);
            }
            Begin("bad-schema.xsd", "failed-schema", "snapshot-before");
            var before = Snapshot(good);
            var badEvents = new List<ValidationDiagnostic>();
            stage = "add";
            var badStart = DateTimeOffset.UtcNow;
            Exception? rejected = null;
            good.ValidationEventHandler += (_, e) => AddEvent(badEvents, e);
            try
            {
                using var reader = Reader(authenticated["bad-schema.xsd"]);
                good.Add("urn:stx:msxml:bad", reader);
                stage = "compile";
                good.Compile();
            }
            catch (XmlSchemaException ex) { rejected = ex; }
            var rejectionStage = stage;
            stage = "snapshot-and-assert";
            rows.Add(new { route = "failed-schema", fixture = "bad-schema.xsd",
                start = badStart, end = DateTimeOffset.UtcNow,
                stage = rejectionStage, exception = Diagnostic(rejected),
                error = rejected == null ? null : Error(rejected), events = badEvents, before, after = Snapshot(good) });
            Require(rejected != null || badEvents.Any(e => e.Severity == "Error"), "Bad schema was not rejected");
            // System.Xml set mutation is deliberately NOT treated as atomic.
            Begin("order.xsd", "good-schema-compilation", "add");
            var fresh = GoodSet(authenticated, rows, s => stage = s);
            Begin("valid.xml", "fresh-good-set-revalidation", "validate-and-assert");
            var freshEvents = Validate(authenticated["valid.xml"], fresh);
            rows.Add(new { route = "fresh-good-set-revalidation", events = freshEvents, cache = Snapshot(fresh) });
            Require(freshEvents.Count == 0, "Fresh good set failed");

            Begin("valid.xml", "System.Text.Xml-reflection-typed-binding-not-XSD", "configure");
            var options = new System.Text.Xml.XmlSerializerOptions
            {
                AllowDtd = false, MaxDepth = 32, MaxCharactersInDocument = Cap,
                MaxCharactersFromEntities = 1024
            };
            foreach (var name in new[] { "valid.xml", "invalid-order.xml", "invalid-value.xml" })
            {
                var began = DateTimeOffset.UtcNow;
                Begin(name, "System.Text.Xml-reflection-typed-binding-not-XSD", "deserialize-and-assert");
                var value = ManagedSerializer.Deserialize<Order>(new UTF8Encoding(false, true).GetString(authenticated[name]), options);
                rows.Add(new { route = "System.Text.Xml-reflection-typed-binding-not-XSD", name,
                    began, end = DateTimeOffset.UtcNow, Code = value?.Code, Quantity = value?.Quantity });
                Require(value?.Code == "A1" && value.Quantity == (name == "invalid-value.xml" ? 0 : 2),
                    "Unexpected typed binding outcome: " + name);
            }
            passed = true;
        }
        catch (Exception ex)
        {
            failure = Diagnostic(ex);
            rows.Add(new { fixture, route, stage, start = rowStart, end = DateTimeOffset.UtcNow,
                error = Error(ex) });
        }

        object CaptureEvidence(string component, Func<object> read)
        {
            var began = DateTimeOffset.UtcNow;
            try { return new { available = true, value = read() }; }
            catch (Exception ex)
            {
                passed = false;
                failure ??= Diagnostic(ex);
                rows.Add(new { fixture = (string?)null, route = "metadata", stage = component,
                    start = began, end = DateTimeOffset.UtcNow, error = Error(ex) });
                return new { available = false, error = Error(ex) };
            }
        }
        var runtime = CaptureEvidence("runtime", () => new
        {
            framework = RuntimeInformation.FrameworkDescription, Environment.Version,
            os = RuntimeInformation.OSDescription, architecture = RuntimeInformation.ProcessArchitecture.ToString()
        });
        var systemXml = CaptureEvidence("systemXml", () => AssemblyEvidence(typeof(XmlReader).Assembly));
        var core = CaptureEvidence("core", () => AssemblyEvidence(typeof(ManagedSerializer).Assembly));
        var runner = CaptureEvidence("runner", () => AssemblyEvidence(typeof(Program).Assembly));

        var report = new
        {
            format = "stx-managed-controls-1", start, end = DateTimeOffset.UtcNow, passed, failure,
            fixturePins = Pins, authenticatedFixtures = authenticated.Keys.ToArray(), rows,
            evidence = new
            {
                runtime, systemXml, core, runner,
                suppliedSourceRevision = args[2],
#if DEBUG
                configuration = "Debug",
#else
                configuration = "Release-or-other-non-DEBUG",
#endif
                limits = new { rawBytes = Cap, documentCharacters = Cap, entityCharacters = 1024,
                    maxElementDepth = 32, dtdProcessing = "Prohibit", resolver = "null",
                    schemaResolver = "null", validationFlags = "ReportValidationWarnings only",
                    typedRoute = "reflection; AllowDtd=false; same finite quotas" },
                limitations = "No Windows/MSXML observations. No generated, trimmed or AOT evidence. " +
                    "Revision is caller assertion, not Git/source-to-binary authentication. Assembly hashes identify loaded files only. " +
                    "No enforced per-case deadline or 128 MiB process quota; external authorized harness required. " +
                    "No inline, XDR, quota-boundary, conformance or compatibility claim. Compile symbols are not MSBuild configuration attestation."
            }
        };
        try
        {
            var output = JsonSerializer.SerializeToUtf8Bytes(report, new JsonSerializerOptions { WriteIndented = true });
            Require(output.Length <= 131072, "Report limit");
            using var file = new FileStream(args[1], FileMode.CreateNew, FileAccess.Write, FileShare.None);
            file.Write(output);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Report write failed: " + ex.GetType().Name);
            return 2;
        }
        return passed ? 0 : 1;
    }

    private static XmlReader Reader(byte[] bytes, XmlSchemaSet? set = null, List<ValidationDiagnostic>? events = null)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
            MaxCharactersInDocument = Cap, MaxCharactersFromEntities = 1024,
            CloseInput = true, IgnoreWhitespace = false, ValidationType = set == null ? ValidationType.None : ValidationType.Schema,
            ValidationFlags = XmlSchemaValidationFlags.ReportValidationWarnings
        };
        if (set != null) settings.Schemas = set;
        if (events != null) settings.ValidationEventHandler += (_, e) => AddEvent(events, e);
        return XmlReader.Create(new MemoryStream(bytes, writable: false), settings);
    }

    private static XmlSchemaSet GoodSet(Dictionary<string, byte[]> fixtures, List<object> rows, Action<string> stage)
    {
        var began = DateTimeOffset.UtcNow;
        var set = new XmlSchemaSet { XmlResolver = null };
        using var reader = Reader(fixtures["order.xsd"]);
        set.Add(Ns, reader);
        stage("compile");
        set.Compile();
        stage("snapshot-and-assert");
        rows.Add(new { route = "good-schema-compilation", began, end = DateTimeOffset.UtcNow, cache = Snapshot(set) });
        Require(set.IsCompiled && set.Count == 1, "Good schema not compiled");
        return set;
    }

    private static List<ValidationDiagnostic> Validate(byte[] bytes, XmlSchemaSet set)
    {
        var events = new List<ValidationDiagnostic>();
        using var reader = Reader(bytes, set, events);
        while (reader.Read()) GuardDepth(reader);
        return events;
    }

    private static object Snapshot(XmlSchemaSet set) => new { set.Count, set.IsCompiled,
        namespaces = set.Schemas().Cast<XmlSchema>().Select(s => s.TargetNamespace).OrderBy(s => s).ToArray() };
    private static void GuardDepth(XmlReader reader) => Require(reader.NodeType != XmlNodeType.Element || reader.Depth < 32, "Harness depth limit");
    private sealed record ValidationDiagnostic(string Severity, string? Message, int LineNumber, int LinePosition);
    private static void AddEvent(List<ValidationDiagnostic> events, ValidationEventArgs e)
    {
        Require(events.Count < 32, "Diagnostic count limit");
        events.Add(new ValidationDiagnostic(e.Severity.ToString(), Diagnostic(e.Exception),
            e.Exception.LineNumber, e.Exception.LinePosition));
    }
    private static object Error(Exception ex) => new { type = ex.GetType().FullName,
        message = ex.Message[..Math.Min(ex.Message.Length, 512)] };
    private static string? Diagnostic(Exception? ex) => ex == null ? null :
        ex.GetType().FullName + ": " + ex.Message[..Math.Min(ex.Message.Length, 512)];
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static object AssemblyEvidence(Assembly assembly)
    {
        var identity = assembly.FullName;
        var version = assembly.GetName().Version?.ToString();
        Require(!string.IsNullOrEmpty(identity) && !string.IsNullOrEmpty(version) &&
            !string.IsNullOrEmpty(assembly.Location), "Assembly metadata unavailable");
        return new { identity, version, sha256 = Hash(File.ReadAllBytes(assembly.Location)) };
    }
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

[XmlRoot("order", Namespace = "urn:stx:msxml:order")]
public sealed class Order
{
    [XmlElement("code", Namespace = "urn:stx:msxml:order")]
    public string? Code { get; set; }
    [XmlElement("quantity", Namespace = "urn:stx:msxml:order")]
    public int Quantity { get; set; }
}

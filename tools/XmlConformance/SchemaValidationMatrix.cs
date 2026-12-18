using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;

namespace XmlConformance;

// Deliberately finite: System.Xml schema compilation has no reliable in-process CPU quota.
internal static class SchemaValidationMatrix
{
    private const string Pin = "7bc3365c652a322f3d762021b3879eb92dae7e30";
    private const string MsMetadata = "msMeta/Additional_w3c.xml";
    private const string SunMetadata = "sunMeta/ElemDecl.testSet";
    private static readonly FrozenDictionary<string, string> ReviewedGroups = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["addA003"] = MsMetadata, ["addA005"] = MsMetadata,
        ["abstract00101m"] = SunMetadata
    }.ToFrozenDictionary(StringComparer.Ordinal);
    private static readonly XNamespace Ts = "http://www.w3.org/XML/2004/xml-schema-test-suite/";
    private static readonly XNamespace Link = "http://www.w3.org/1999/xlink";
    // All identities come from the same embedded acquisition inventory.
    private sealed class Policy(string message) : Exception(message) { }
    private sealed record Result(string Group, string Kind, string Test, string Status, string Phase, string? Expected, string Detail);

    internal static int Run(string[] args)
    {
        try
        {
            if (args.Length < 10 || !string.Equals(args[3], "--version", StringComparison.Ordinal) || !string.Equals(args[5], "--edition"
, StringComparison.Ordinal) || (args.Length - 7) % 3 != 0 || (args.Length - 7) / 3 > 16)
                throw new ArgumentException("Usage: --schema-matrix <suite-root> <new-report.json> --version <1.0|1.1> --edition <edition> (--schema|--instance) <group> <test> [...]; at most 16 selections.");
            string version = args[4], edition = args[6];
            if (!((string.Equals(version, "1.0", StringComparison.Ordinal) && edition is "1" or "2") || (string.Equals(version, "1.1", StringComparison.Ordinal) && string.Equals(edition, "1", StringComparison.Ordinal))))
                throw new ArgumentException("Invalid XSD version/edition: use 1.0 with edition 1 or 2, or 1.1 with edition 1.");
            var approved = new Dictionary<string, string>(StringComparer.Ordinal);
            using (var pinsStream = typeof(SchemaValidationMatrix).Assembly.GetManifestResourceStream("XmlConformance.schema-suite-provenance.json")
                ?? throw new Policy("Missing embedded schema provenance."))
            using (var pins = JsonDocument.Parse(pinsStream))
            {
                if (!string.Equals(pins.RootElement.GetProperty("upstream").GetProperty("commit").GetString(), Pin, StringComparison.Ordinal))
                    throw new Policy("Schema provenance commit mismatch.");
                string prefix = "https://raw.githubusercontent.com/w3c/xsdtests/" + Pin + "/";
                string[] paths = [MsMetadata,
                    "msData/additional/adhocAddA003e.xsd",
                    "msData/additional/adhocAddB001.xsd",
                    "msData/additional/adhocAddB001.xml", SunMetadata,
                    "sunData/ElemDecl/abstract/abstract00101m/abstract00101m.xsd",
                    "sunData/ElemDecl/abstract/abstract00101m/abstract00101m1_p.xml",
                    "sunData/ElemDecl/abstract/abstract00101m/abstract00101m1_n.xml"];
                foreach (string path in paths)
                {
                    var entries = pins.RootElement.GetProperty("artifacts").EnumerateArray()
                        .Where(e => string.Equals(e.GetProperty("url").GetString(), prefix + path, StringComparison.Ordinal)).ToArray();
                    if (entries.Length != 1) throw new Policy("Missing or duplicate provenance identity: " + path);
                    string digest = entries[0].GetProperty("sha256").GetString() ?? "";
                    if (digest.Length != 64 || !digest.All(Uri.IsHexDigit)) throw new Policy("Invalid provenance digest: " + path);
                    approved.Add(path, digest);
                }
            }
            string root = Path.GetFullPath(args[1]);
            var snapshot = new MatrixSnapshot(root);
            byte[] Read(string relative)
            {
                if (!approved.TryGetValue(relative, out string? digest)) throw new Policy("Unapproved fixture: " + relative);
                byte[] bytes = snapshot.Read(new Uri(Path.Combine(root, relative)));
                if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(digest, StringComparison.OrdinalIgnoreCase))
                    throw new Policy("Pinned fixture digest mismatch: " + relative);
                return bytes;
            }
            var metadataCache = new Dictionary<string, XDocument>(StringComparer.Ordinal);
            var results = new List<Result>();
            var selected = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 7; i < args.Length; i += 3)
            {
                string mode = args[i], group = args[i + 1], name = args[i + 2];
                if (mode is not ("--schema" or "--instance") || group.Length > 128 || name.Length > 128
                    || !selected.Add(mode + ":" + group + ":" + name)) throw new ArgumentException("Invalid or duplicate selection.");
                string kind = string.Equals(mode, "--schema", StringComparison.Ordinal) ? "schemaTest" : "instanceTest";
                string phase = "selection";
                string? expected = null;
                try
                {
                    if (!string.Equals(version, "1.0", StringComparison.Ordinal) || !string.Equals(edition, "2", StringComparison.Ordinal))
                    { results.Add(new(group, kind, name, "unsupported", phase, null, "Only XSD 1.0 Second Edition executes.")); continue; }
                    if (!ReviewedGroups.TryGetValue(group, out string? metadataPath))
                        throw new Policy("Test group is not a reviewed finite fixture.");
                    if (!metadataCache.TryGetValue(metadataPath, out var metadata))
                    {
                        using var metadataStream = new MemoryStream(Read(metadataPath), false);
                        using var metadataReader = XmlReader.Create(metadataStream, Settings());
                        metadata = XDocument.Load(metadataReader);
                        if (metadata.Root?.Name != Ts + "testSet") throw new Policy("Expected explicit testSet metadata.");
                        metadataCache.Add(metadataPath, metadata);
                    }
                    var groups = metadata.Root!.Elements(Ts + "testGroup").Where(e => string.Equals((string?)e.Attribute("name"), group, StringComparison.Ordinal)).ToArray();
                    if (groups.Length != 1) throw new ArgumentException("Group must resolve uniquely.");
                    var tests = groups[0].Elements(Ts + (string.Equals(mode, "--schema", StringComparison.Ordinal) ? "schemaTest" : "instanceTest"))
                        .Where(e => string.Equals((string?)e.Attribute("name"), name, StringComparison.Ordinal)).ToArray();
                    if (tests.Length != 1) throw new ArgumentException("Test must resolve uniquely.");
                    // No suite-wide inference from an absent expected version/edition: only unqualified
                    // expectations or exact qualified matches, with exactly one applicable record.
                    expected = Expect(tests[0], version, edition);
                    var schemas = groups[0].Elements(Ts + "schemaTest").ToArray();
                    if (schemas.Length != 1) throw new Policy("Exactly one explicit schemaTest is required; no inferred schema association.");
                    string schemaExpected = Expect(schemas[0], version, edition);
                    phase = "schema";
                    var set = new XmlSchemaSet { XmlResolver = null };
                    bool invalid = false;
                    set.ValidationEventHandler += (_, e) =>
                    {
                        if (e.Severity == XmlSeverityType.Warning) throw new Policy("Schema warning; dependency or unsupported processing cannot be a negative pass.");
                        invalid = true;
                    };
                    var schemaBytes = schemas[0].Elements(Ts + "schemaDocument").Select(Document).ToArray();
                    if (schemaBytes.Length == 0) throw new Policy("Missing explicit schema document.");
                    foreach (byte[] bytes in schemaBytes)
                    {
                        // Preflight before compilation; external resolution is never attempted.
                        using var preflight = XmlReader.Create(new MemoryStream(bytes, false), Settings());
                        var tree = XDocument.Load(preflight);
                        XNamespace xs = "http://www.w3.org/2001/XMLSchema";
                        if (tree.Descendants().Any(e => e.Name == xs + "include" || e.Name == xs + "import" || e.Name == xs + "redefine"))
                            throw new Policy("Dependency graphs are not approved in this finite profile.");
                    }
                    // Admit the complete authenticated, dependency-free input before compilation.
                    foreach (byte[] bytes in schemaBytes)
                    {
                        using var reader = XmlReader.Create(new MemoryStream(bytes, false), Settings());
                        try { set.Add(null, reader); }
                        catch (XmlSchemaException) { invalid = true; }
                    }
                    try { set.Compile(); } catch (XmlSchemaException) { invalid = true; }
                    if (string.Equals(mode, "--schema", StringComparison.Ordinal))
                    {
                        results.Add(new(group, kind, name, invalid == (string.Equals(expected, "invalid", StringComparison.Ordinal)) ? "pass" : "fail", phase, expected, invalid ? "schema-invalid" : "schema-valid"));
                        continue;
                    }
                    if (invalid || !string.Equals(schemaExpected, "valid", StringComparison.Ordinal))
                    { results.Add(new(group, kind, name, "unsupported", phase, expected, "Instance not evaluated: schema is invalid or expected-invalid.")); continue; }
                    phase = "instance";
                    var documents = tests[0].Elements(Ts + "instanceDocument").ToArray();
                    if (documents.Length != 1) throw new Policy("Exactly one instance document required.");
                    byte[] instance = Document(documents[0]);
                    // Well-formedness failures are not XSD-invalid witnesses. Also rejects DTDs before validation.
                    using (var preflight = XmlReader.Create(new MemoryStream(instance, false), Settings())) while (preflight.Read()) { }
                    var validation = Settings();
                    validation.ValidationType = ValidationType.Schema;
                    validation.Schemas = set;
                    validation.ValidationFlags = XmlSchemaValidationFlags.ProcessIdentityConstraints | XmlSchemaValidationFlags.ReportValidationWarnings;
                    bool instanceInvalid = false;
                    validation.ValidationEventHandler += (_, e) =>
                    {
                        if (e.Severity == XmlSeverityType.Warning) throw new Policy("Instance warning; missing schema coverage is not invalidity.");
                        instanceInvalid = true;
                    };
                    using (var reader = XmlReader.Create(new MemoryStream(instance, false), validation)) while (reader.Read()) { }
                    results.Add(new(group, kind, name, instanceInvalid == (string.Equals(expected, "invalid", StringComparison.Ordinal)) ? "pass" : "fail", phase, expected, instanceInvalid ? "instance-invalid" : "instance-valid"));

                    byte[] Document(XElement element)
                    {
                        string href = (string?)element.Attribute(Link + "href") ?? throw new Policy("Missing document href.");
                        var uri = new Uri(new Uri(Path.Combine(root, metadataPath)), href);
                        string path = snapshot.Check(uri);
                        return Read(Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/'));
                    }
                }
                catch (Policy e) { results.Add(new(group, kind, name, "policy", phase, expected, e.Message)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or XmlException or XmlSchemaException)
                { results.Add(new(group, kind, name, "harness-error", phase, expected, e is FileNotFoundException or DirectoryNotFoundException ? "missing-dependency: " + e.Message : e.Message)); }
            }
            using var report = new MatrixSnapshot.BoundedReport();
            JsonSerializer.Serialize(report, new { Pin, ReviewedGroups, Version = version, Edition = edition, Profile = "trusted-reviewed-finite-XSD10; identity constraints; no DTD/inline/schemaLocation/dependencies", Results = results });
            using (var output = new FileStream(args[2], FileMode.CreateNew, FileAccess.Write)) { report.Position = 0; report.CopyTo(output); }
            return results.All(r => string.Equals(r.Status, "pass", StringComparison.Ordinal)) ? 0 : 1;
        }
        catch (Exception e) when (e is Policy or IOException or UnauthorizedAccessException or ArgumentException or XmlException or JsonException or KeyNotFoundException or InvalidOperationException)
        { Console.Error.WriteLine(e.Message); return 2; }
    }

    private static XmlReaderSettings Settings() => new()
    {
        DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
        MaxCharactersInDocument = MatrixSnapshot.FileLimit, MaxCharactersFromEntities = 1024
    };

    private static string Expect(XElement test, string version, string edition)
    {
        var matches = test.Elements(Ts + "expected").Where(e =>
            (e.Attribute("version") is null || string.Equals((string?)e.Attribute("version"), version, StringComparison.Ordinal))
            && (e.Attribute("edition") is null || string.Equals((string?)e.Attribute("edition"), edition, StringComparison.Ordinal))).ToArray();
        if (matches.Length != 1 || (string?)matches[0].Attribute("validity") is not ("valid" or "invalid"))
            throw new Policy("Missing, ambiguous or unsupported expected outcome for selected version/edition.");
        return (string)matches[0].Attribute("validity")!;
    }
}

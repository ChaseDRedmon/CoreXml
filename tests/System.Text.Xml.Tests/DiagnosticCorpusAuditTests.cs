using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Xunit;
using Xunit.Abstractions;
using XmlConformance;
using static SystemTextXml.Tests.CorpusEditionAuditTests;
using static SystemTextXml.Tests.ProductionDtdCorpusAudit;

namespace SystemTextXml.Tests;

// Existing authenticated original corpus selections only. The independent source
// facts were established by the retained diagnostic oracle before this migration:
// exact original hashes bind their catalog, source spans and semantic observations.
[Collection("Selected diagnostics console")]
public sealed class DiagnosticCorpusAuditTests(ITestOutputHelper output)
{
    private static readonly string[] Selected = ["not-wf-sa-102", "o-p26fail1", "o-p26fail2", "rmt-ns-e1.0-13c",
        "rmt-ns10-043", "rmt-ns10-044", "rmt-ns10-012", "hst-lhs-007", "hst-lhs-008"];
    private static readonly string[] Extra = ["not-wf-sa-025", "not-wf-sa-026", "not-wf-sa-029", "rmt-e2e-27", "rmt-e2e-61"];
    private static readonly string[] CatalogMembers = ["xmlconf.xml", "testcases.dtd", "sun/sun-valid.xml", "sun/sun-invalid.xml", "sun/sun-not-wf.xml", "sun/sun-error.xml",
        "xmltest/xmltest.xml", "japanese/japanese.xml", "oasis/oasis.xml", "ibm/ibm_oasis_invalid.xml", "ibm/ibm_oasis_not-wf.xml", "ibm/ibm_oasis_valid.xml",
        "ibm/xml-1.1/ibm_invalid.xml", "ibm/xml-1.1/ibm_not-wf.xml", "ibm/xml-1.1/ibm_valid.xml", "eduni/errata-2e/errata2e.xml", "eduni/xml-1.1/xml11.xml",
        "eduni/namespaces/1.0/rmt-ns10.xml", "eduni/namespaces/1.1/rmt-ns11.xml", "eduni/errata-3e/errata3e.xml", "eduni/namespaces/errata-1e/errata1e.xml",
        "eduni/errata-4e/errata4e.xml", "eduni/misc/ht-bh.xml"];
    private static readonly string[] ObservationFields = ["Engine", "Outcome", "Category", "ExceptionType", "Code", "HResult", "Message", "Line", "Column", "SourceUri", "EntityId"];
    private static readonly string[] Engines = ["production-secure", "decoded-experimental"];
    private static readonly string[] MatchFields = ["Outcome", "Category", "Code", "ExceptionType", "Line", "Column"];
    private const string Manifest = "a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52";
    private const string OverlaySha = "c541968b9b80dbc2619cfc2daf6bb550b0d0fecfe7e11d9db136fe25f97df53f";

    [CorpusFact, Trait("Category", "Corpus")]
    public void Historical_diagnostic_originals_preserve_transport_parity()
    {
        string evidence = Path.Combine(CorpusRepository.ReportRoot, $"diagnostic-audit-{Guid.NewGuid():N}");
        string corpus = Path.Combine(evidence, "xmlconf"); Directory.CreateDirectory(corpus);
        var pins = Selected.Concat(Extra).Select(id => DiagnosticOracle.Cases.Single(p => string.Equals(p.Id, id, StringComparison.Ordinal))).ToArray();
        Assert.Equal("29dd3b2d800767218dd4152355e3dcd07260249eb755c583bd7b6d15a6435959",
            CanonicalHash(JsonSerializer.SerializeToElement(pins.Select(p => new { p.Id, p.RelativePath, p.Length, p.Sha256, p.Offset, p.SpanLength, p.Category }))));
        Assert.Equal("33206abc531dabfec8d89adedb68e2f6fa7024f618f20c20a484f9c3db867665",
            CanonicalHash(JsonSerializer.SerializeToElement(pins.Where(p => Extra.Contains(p.Id)).ToDictionary(p => p.Id, p => p.AttributesSha256, StringComparer.Ordinal))));
        try
        {
            PrepareOriginals(corpus, pins);
            string overlay = Path.Combine(corpus, "diagnostic-overlay.json");
            byte[] overlayBytes = ReadBounded(Path.Combine(CorpusRepository.Root, "tools/XmlConformance/overlays/w3c-20130923-paths.json"), 4194304);
            Assert.Equal(OverlaySha, Hash(overlayBytes)); File.WriteAllBytes(overlay, overlayBytes);
            string manifest = Path.Combine(corpus, "xmlconf.xml");
            int launches = 0, comparisons = 0, observations = 0;
            foreach (string id in Selected)
            {
                foreach (bool useOverlay in new[] { false, true })
                    Pair([id], useOverlay, IsBom(id) && !useOverlay ? 2 : 0, $"{id}-{(useOverlay ? "overlay" : "plain")}");
            }
            foreach (string id in Extra) Pair([id], false, 1, id);
            Pair(Selected, false, 2, "all-raw");
            Pair(Selected.Where(id => !IsBom(id)).ToArray(), false, 0, "previous-all");
            Pair(Selected.Where(id => !string.Equals(id, "hst-lhs-008", StringComparison.Ordinal)).ToArray(), true, 0, "eight-overlay");
            Pair(Selected, true, 0, "all");
            Assert.Equal(54, launches); Assert.Equal(24, comparisons); Assert.Equal(45, observations);
            CheckIntegrity(corpus, evidence, pins, manifest, overlay);
            output.WriteLine($"54 in-process selections, 24 report pairs, 45 selected original rows and 27 input/report integrity refusals; retained reports: {evidence}");

            void Pair(string[] ids, bool useOverlay, int expected, string label)
            {
                string ordinary = Run(ids, useOverlay, false, expected, label + "-baseline");
                string capped = Run(ids, useOverlay, true, expected, label + "-parity");
                if (expected == 2) return;
                using var a = ReadReport(ordinary, 4194304); using var b = ReadReport(capped, 4194304);
                CheckParity(a.RootElement, b.RootElement, ids, pins, useOverlay, corpus);
                comparisons++; observations += ids.Length;
            }
            string Run(string[] ids, bool useOverlay, bool parity, int expected, string label)
            {
                string path = Path.Combine(evidence, label + ".json");
                string[] args = ["--diagnostics", manifest, path, .. (useOverlay ? new[] { "--overlay", overlay } : Array.Empty<string>()),
                    .. (parity ? new[] { "--transport-parity" } : Array.Empty<string>()), .. ids.SelectMany(id => new[] { "--case", id })];
                int actual = SelectedDiagnostics.Run(args); launches++;
                Assert.True(actual == expected, $"{label}: expected exit {expected}, actual {actual}");
                Assert.Equal(expected != 2, File.Exists(path));
                return path;
            }
        }
        finally { CleanupOriginals(corpus, pins); }
    }

    private static void CheckIntegrity(string corpus, string evidence, DiagnosticCase[] pins, string manifest, string overlay)
    {
        int refusals = 0;
        string sentinelPath = Path.Combine(evidence, "existing-report.json");
        byte[] sentinel = "Existing report sentinel\n"u8.ToArray();
        File.WriteAllBytes(sentinelPath, sentinel);
        // Reuse the exact original private selection and no new malformed XML.
        string first = Selected[0];
        Refuse("repeated-option", manifest, ["--case", first, "--transport-parity", "--transport-parity"]);
        foreach (bool parity in new[] { false, true })
        {
            string suffix = parity ? "parity" : "baseline";
            string[] options = ["--case", first, .. (parity ? new[] { "--transport-parity" } : Array.Empty<string>())];
            Refuse("missing-manifest-" + suffix, Path.Combine(corpus, "missing.xml"), options);
            Refuse("missing-overlay-" + suffix, manifest, [.. options, "--overlay", Path.Combine(corpus, "missing-overlay.json")]);
            string invalidOverlay = Path.Combine(corpus, "invalid-overlay.json");
            // A known original catalog is not JSON; it exercises the existing config
            // syntax refusal without constructing XML input or modifying the original.
            File.Copy(manifest, invalidOverlay);
            try { Refuse("invalid-overlay-" + suffix, manifest, [.. options, "--overlay", invalidOverlay]); }
            finally { File.Delete(invalidOverlay); }
            byte[] originalManifest = File.ReadAllBytes(manifest);
            try
            {
                File.Copy(Path.Combine(corpus, "testcases.dtd"), manifest, overwrite: true);
                Refuse("manifest-identity-" + suffix, manifest, options, expectedMessage: "Diagnostic oracle manifest identity mismatch.");
            }
            finally { File.WriteAllBytes(manifest, originalManifest); }
            // No existing accepted 38-byte document was available in the pinned Fifth
            // cohort; use an ordinary, well-formed positive 38-byte literal solely as
            // a hash mismatch. Neither replacement reaches an XML reader.
            InputControls(first, options, suffix, Encoding.UTF8.GetBytes("<root>" + new string('a', 25) + "</root>"));
            Refuse("overwrite-" + suffix, manifest, options, sentinelPath);
        }
        foreach (string id in new[] { "hst-lhs-007", "hst-lhs-008" })
        {
            // Existing independent ordinary valid corpus originals of matching length.
            string positive = string.Equals(id, "hst-lhs-007", StringComparison.Ordinal) ? "ibm/valid/P22/ibm22v02.xml" : "xmltest/valid/sa/117.xml";
            byte[] replacement = ReadBounded(Path.Combine(CorpusRepository.CorpusRoot, positive), 4194304);
            Assert.Equal(string.Equals(id, "hst-lhs-007", StringComparison.Ordinal) ? "f6f036fd8b997f44a3ef64f684fa1c19aa7addeb1873f21f3f18c0346fff5d56" : "298b129881b69782c2767d085029e7585dd34f57ec3250f47cf073d8d1ed5627", Hash(replacement));
            foreach (bool parity in new[] { false, true })
            {
                string suffix = id + "-" + (parity ? "parity" : "baseline");
                string[] options = ["--overlay", overlay, "--case", id, .. (parity ? new[] { "--transport-parity" } : Array.Empty<string>())];
                InputControls(id, options, suffix, replacement);
                Refuse("overwrite-" + suffix, manifest, options, sentinelPath);
            }
        }
        Assert.Equal(27, refusals);

        void InputControls(string id, string[] options, string suffix, byte[] replacement)
        {
            var pin = pins.Single(p => string.Equals(p.Id, id, StringComparison.Ordinal));
            string path = Path.Combine(corpus, pin.RelativePath);
            byte[] original = File.ReadAllBytes(path);
            Assert.Equal(pin.Sha256, Hash(original)); Assert.Equal(pin.Length, replacement.Length); Assert.NotEqual(pin.Sha256, Hash(replacement), StringComparer.Ordinal);
            // The independent positive document is only used to check rejection by the
            // immutable input identity fence, not as a new parser negative case.
            try
            {
                File.Delete(path);
                Refuse("missing-input-" + suffix, manifest, options);
                File.WriteAllBytes(path, replacement);
                Refuse("input-identity-" + suffix, manifest, options, expectedMessage: "Oracle input hash/length/span mismatch: " + id);
            }
            finally { File.WriteAllBytes(path, original); }
        }
        void Refuse(string label, string source, string[] options, string? target = null, string? expectedMessage = null)
        {
            string path = target ?? Path.Combine(evidence, label + ".json");
            using var error = new StringWriter(); var previous = Console.Error;
            int exit;
            try { Console.SetError(error); exit = SelectedDiagnostics.Run(["--diagnostics", source, path, .. options]); }
            finally { Console.SetError(previous); }
            Assert.Equal(2, exit); refusals++;
            Assert.StartsWith("Selected diagnostics input/report error: ", error.ToString());
            if (expectedMessage is not null) Assert.Contains(expectedMessage, error.ToString());
            if (target is null) Assert.False(File.Exists(path)); else Assert.Equal(sentinel, File.ReadAllBytes(target));
            File.WriteAllText(Path.Combine(evidence, label + ".refusal.txt"), error.ToString());
        }
    }

    private static void CleanupOriginals(string corpus, DiagnosticCase[] pins)
    {
        var files = CatalogMembers.Concat(pins.Select(p => p.RelativePath)).Append("diagnostic-overlay.json")
            .Distinct(StringComparer.Ordinal).Select(relative => Path.Combine(corpus, relative)).ToArray();
        var directories = new HashSet<string>(StringComparer.Ordinal) { corpus };
        foreach (string file in files)
        {
            for (var parent = Path.GetDirectoryName(file); parent is not null && !string.Equals(parent, corpus, StringComparison.Ordinal); parent = Path.GetDirectoryName(parent))
                directories.Add(parent);
            File.Delete(file);
        }
        // Only known private staged originals and empty directories are removed.
        // The actual reports, source fixture and unexpected files remain untouched.
        foreach (string directory in directories.OrderByDescending(p => p.Length))
            if (Directory.Exists(directory)) Directory.Delete(directory);
    }

    private static void PrepareOriginals(string corpus, DiagnosticCase[] pins)
    {
        byte[] bytes = ReadBounded(CorpusRepository.ArchivePath, 1574648);
        Assert.Equal(1574648, bytes.Length); Assert.Equal("f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb", Hash(bytes));
        using var zip = new ZipArchive(new MemoryStream(bytes, false), ZipArchiveMode.Read);
        Assert.Equal(3697, zip.Entries.Count); Assert.Equal(3697, zip.Entries.Select(x => x.FullName).Distinct(StringComparer.Ordinal).Count());
        var catalog = CatalogMembers.Select(path => { byte[] data = Copy(path); return new { Path = path, Length = data.Length, Sha256 = Hash(data) }; }).ToArray();
        Assert.Equal("9e5e0d3f0eb92ca97cdf6548f207aeec20b86b190bbfd9eb2374c03df58dda02", CanonicalHash(JsonSerializer.SerializeToElement(catalog)));
        // The original independent checker verified the catalog dependencies and source
        // semantic predicates on these exact bytes. Retain all their identities and spans.
        var spans = pins.Select(pin =>
        {
            byte[] data = Copy(pin.RelativePath);
            Assert.Equal(pin.Length, data.Length); Assert.Equal(pin.Sha256, Hash(data));
            return new { pin.Id, SpanSha256 = Hash(data.AsSpan(pin.Offset, pin.SpanLength).ToArray()) };
        }).ToArray();
        Assert.Equal("ddb20208cfd5686a471f8cfc099d8762ee831184367a32f5e6c9e1167386e6e0", CanonicalHash(JsonSerializer.SerializeToElement(spans)));
        byte[] Copy(string relative)
        {
            var entry = zip.GetEntry("xmlconf/" + relative); Assert.NotNull(entry); Assert.InRange(entry.Length, 1, 4194304);
            using var stream = entry.Open(); byte[] data = new byte[(int)entry.Length]; stream.ReadExactly(data); Assert.Equal(-1, stream.ReadByte());
            Assert.Equal(data, ReadBounded(Path.Combine(CorpusRepository.CorpusRoot, relative), 4194304));
            string path = Path.Combine(corpus, relative); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write); file.Write(data);
            return data;
        }
    }

    internal static DiagnosticCase[] HistoricalPins() => Selected.Concat(Extra).Select(id => DiagnosticOracle.Cases.Single(p => string.Equals(p.Id, id, StringComparison.Ordinal))).ToArray();

    internal static void CheckArchivedParity(JsonElement baseline, JsonElement report) => CheckParity(baseline, report, null, HistoricalPins(), false, null);

    private static void CheckParity(JsonElement baseline, JsonElement report, string[]? ids, DiagnosticCase[] pins, bool overlay, string? corpus)
    {
        bool live = corpus is not null;
        string? generation = CheckHistoricalRouting(baseline, live), observedGeneration = CheckHistoricalRouting(report, live);
        Assert.Equal(generation, observedGeneration);
        foreach (string key in new[] { "RoutingContract", "HistoricalReaderProvenance" })
        {
            bool has = baseline.TryGetProperty(key, out var value); Assert.Equal(has, report.TryGetProperty(key, out var actual)); if (has) Equal(value, actual);
        }
        bool owned = OwnedContract(baseline); Assert.Equal(owned, OwnedContract(report));
        bool consolidated = string.Equals(generation, "consolidated-core-reader-source-v2", StringComparison.Ordinal);
        if (live) { CheckIdentityAndScope(baseline, overlay, corpus!); CheckIdentityAndScope(report, overlay, corpus!); }
        var oldRows = baseline.GetProperty("Results").EnumerateArray().ToArray();
        var rows = report.GetProperty("Results").EnumerateArray().ToArray();
        Assert.NotEmpty(oldRows); Assert.Equal(oldRows.Length, rows.Length);
        if (ids is not null) { Assert.Equal(ids.Order(StringComparer.Ordinal), oldRows.Select(Id), StringComparer.Ordinal); Assert.Equal(ids.Order(StringComparer.Ordinal), rows.Select(Id), StringComparer.Ordinal); }
        // Only explicitly opted-in transport rows may change the baseline report.
        var stripped = report.EnumerateObject().ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal);
        stripped["Results"] = JsonSerializer.SerializeToElement(rows.Select(row => row.EnumerateObject()
            .Where(p => !string.Equals(p.Name, "TransportParity", StringComparison.Ordinal) && !(IsRaw(Id(row)) && p.Name is "Utf8FeedSplits" or "Utf8Sequence"))
            .ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal)));
        Equal(baseline, JsonSerializer.SerializeToElement(stripped));
        foreach (var row in oldRows)
        {
            Assert.False(row.TryGetProperty("TransportParity", out _));
            CheckRaw(row, pins.Single(p => string.Equals(p.Id, Id(row), StringComparison.Ordinal)), false);
        }
        foreach (var row in rows)
        {
            var pin = pins.Single(p => string.Equals(p.Id, Id(row), StringComparison.Ordinal)); CheckOracle(row, pin, corpus); CheckDecoded(row, pin.Id); CheckRaw(row, pin, true);
            var observations = row.GetProperty("Observations").EnumerateArray().ToArray();
            Assert.Equal(2, observations.Length); Assert.Equal(Engines.Order(StringComparer.Ordinal), observations.Select(o => Get(o, "Engine")).Order(StringComparer.Ordinal));
            foreach (var observation in observations) CheckObservation(observation, pin, owned, consolidated);
            var parity = row.GetProperty("TransportParity").EnumerateArray().ToArray(); Assert.Equal(4, parity.Length);
            Assert.Equal(Engines.SelectMany(e => new[] { (e, 1), (e, 7) }).Order(), parity.Select(p => (Get(p, "Engine"), p.GetProperty("MaxReadSize").GetInt32())).Order());
            foreach (var p in parity)
            {
                Fields(p, "Engine", "MaxReadSize", "BytesDelivered", "ReadCalls", "Observation", "MatchesBaseline");
                int cap = p.GetProperty("MaxReadSize").GetInt32(), delivered = p.GetProperty("BytesDelivered").GetInt32(); long calls = p.GetProperty("ReadCalls").GetInt64();
                Assert.InRange(delivered, 1, pin.Length); Assert.True(calls > 0 && calls * cap >= delivered);
                if (cap == 1) Assert.True(delivered > 1 && calls >= delivered);
                var actual = p.GetProperty("Observation"); CheckObservation(actual, pin, owned, consolidated);
                string engine = Get(p, "Engine"); Expect(actual, "Engine", engine);
                var expected = observations.Single(o => string.Equals(Get(o, "Engine"), engine, StringComparison.Ordinal));
                foreach (string field in IsExpanded(pin.Id) ? [.. MatchFields, "PublishedElements"] : MatchFields) Equal(expected.GetProperty(field), actual.GetProperty(field));
                foreach (string field in new[] { "NativeResourceTextMatch", "DiagnosticBasis", "ImmediateInnerExceptionType" })
                {
                    bool has = expected.TryGetProperty(field, out var value), other = actual.TryGetProperty(field, out var current);
                    if (live) Assert.Equal(has, other);
                    if (has && other) Equal(value, current);
                    else if (has) Assert.Equal(JsonValueKind.Null, value.ValueKind);
                    else if (other) Assert.Equal(JsonValueKind.Null, current.ValueKind);
                }
                Expect(p, "MatchesBaseline", true);
            }
        }
    }

    internal static bool OwnedContract(JsonElement report)
    {
        if (!report.TryGetProperty("OwnedExceptionType", out var marker)) return false;
        Expect(report, "OwnedExceptionType", "System.Text.Xml.XmlProcessingException");
        return true;
    }

    internal static string? CheckHistoricalRouting(JsonElement report, bool live = false)
    {
        string? generation = ReaderRoutingAudit.Marked(report, "HistoricalReaderProvenance", live);
        if (generation is null) return null;
        Assert.True(OwnedContract(report));
        var provenance = report.GetProperty("HistoricalReaderProvenance"); Fields(provenance, "LegacyEngineKey", "ReaderBackend", "Scope", "Identity");
        Expect(provenance, "LegacyEngineKey", "production-secure"); Expect(provenance, "ReaderBackend", "nonshipping-historical-native-reader");
        Expect(provenance, "Scope", "Observations, TransportParity and DecodedControls retain their legacy logical engine key; plain reader loops, not serializer binding or a shipping wrapper.");
        CheckIdentity(provenance.GetProperty("Identity"), "production", Get(report, "Runtime"), "historical", live);
        return generation;
    }

    private static void CheckIdentityAndScope(JsonElement report, bool overlay, string corpus)
    {
        Expect(report, "Mode", "selected-original-diagnostics");
        Expect(report, "Manifest", Path.Combine(corpus, "xmlconf.xml")); Expect(report, "ManifestSha256", Manifest);
        Expect(report, "ExtractedCorpusVerified", false);
        if (overlay)
        {
            Expect(report, "OverlaySha256", OverlaySha);
            using var expected = JsonDocument.Parse(ReadBounded(Path.Combine(corpus, "diagnostic-overlay.json"), 4194304));
            Equal(expected.RootElement, report.GetProperty("Overlay"));
        }
        else Null(report, "Overlay", "OverlaySha256");
    }

    private static void CheckOracle(JsonElement row, DiagnosticCase pin, string? corpus)
    {
        var oracle = row.GetProperty("Oracle");
        if (corpus is not null) { Expect(row, "Oracle", pin); Expect(row, "InputPath", Path.GetFullPath(Path.Combine(corpus, pin.RelativePath))); }
        Expect(oracle, "Id", pin.Id); Expect(oracle, "RelativePath", pin.RelativePath); Expect(oracle, "Length", pin.Length); Expect(oracle, "Sha256", pin.Sha256);
        Expect(oracle, "Offset", pin.Offset); Expect(oracle, "SpanLength", pin.SpanLength); Expect(oracle, "Category", pin.Category); Expect(row, "InputSha256", pin.Sha256);
        if (Extra.Contains(pin.Id)) Expect(oracle, "AttributesSha256", pin.AttributesSha256);
        var attributes = row.GetProperty("Attributes");
        Assert.Equal(Get(oracle, "AttributesSha256"), Hash(Encoding.UTF8.GetBytes(string.Concat(attributes.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => $"{p.Name}={p.Value.GetString()}\n")))));
        if (IsBom(pin.Id)) Expect(row, "Attributes", new { ID = pin.Id, SECTIONS = "4.3.3", URI = pin.Id[^3..] + ".xml", TYPE = "not-wf", ENTITIES = "none", NAMESPACE = "yes", RECOMMENDATION = "XML1.0" });
        if (IsExpanded(pin.Id) || IsDtd(pin.Id)) Expect(row, "Attributes", new { ENTITIES = "none", ID = pin.Id, NAMESPACE = "yes", RECOMMENDATION = "NS1.0", SECTIONS = IsExpanded(pin.Id) ? "1" : "NE08", TYPE = "not-wf", URI = pin.Id[^3..] + ".xml" });
    }

    private static void CheckDecoded(JsonElement row, string id)
    {
        if (!IsBom(id)) { Assert.False(row.TryGetProperty("DecodedControls", out _)); return; }
        Assert.True(row.TryGetProperty("DecodedControls", out var controlRows));
        var controls = controlRows.EnumerateArray().ToArray(); Assert.Equal(2, controls.Length);
        Assert.Equal(Engines.Order(StringComparer.Ordinal), controls.Select(c => Get(c, "Engine")).Order(StringComparer.Ordinal));
        foreach (var c in controls)
        {
            Fields(c, "Engine", "DeclaredEncoding", "RootName", "Eof", "Outcome");
            Expect(c, "DeclaredEncoding", string.Equals(id, "hst-lhs-008", StringComparison.Ordinal) ? "utf-8" : "iso-8859-1"); Expect(c, "RootName", "x"); Expect(c, "Eof", true); Expect(c, "Outcome", "accepted-decoded-control");
        }
    }

    internal static void CheckObservation(JsonElement observation, DiagnosticCase pin, bool owned, bool consolidated)
    {
        string id = pin.Id, engine = Get(observation, "Engine"); Assert.Contains(engine, Engines, StringComparer.Ordinal);
        bool decoded = string.Equals(engine, "decoded-experimental", StringComparison.Ordinal);
        if (owned || Extra.Contains(id)) Expect(observation, "ExceptionType", decoded ? consolidated ? "System.Text.Xml.Internal.Reader.ParserFailure" : "System.Text.Xml.Experimental.Reader.ParserFailure" : "System.Xml.XmlException");
        Nonempty(observation, "Message", "ExceptionType"); Assert.True(observation.GetProperty("Line").GetInt32() >= 0); Assert.True(observation.GetProperty("Column").GetInt32() >= 0);
        string message = Get(observation, "Message");
        if (Extra.Contains(id))
        {
            string[] optional = string.Equals(id, "rmt-e2e-61", StringComparison.Ordinal) ? ["NativeResourceTextMatch"] : string.Equals(id, "rmt-e2e-27", global::System.StringComparison.Ordinal) ? ["DiagnosticBasis", "ImmediateInnerExceptionType"] : [];
            Fields(observation, [.. ObservationFields, .. optional.Where(n => observation.TryGetProperty(n, out _))]);
            if (decoded)
            {
                Expect(observation, "Outcome", "normative-rejection-corroborated"); Expect(observation, "Category", pin.Category);
                Expect(observation, "Code", IsRaw(id) ? "MalformedDocument" : "InvalidEncoding");
                Phrase(message, IsRaw(id) ? "']]>' is forbidden in character data." : string.Equals(id, "rmt-e2e-27", StringComparison.Ordinal) ? "Invalid or truncated XML byte sequence." : "Generic UTF-16 requires a matching byte-order mark.");
                if (string.Equals(id, "rmt-e2e-27", StringComparison.Ordinal))
                {
                    Expect(observation, "DiagnosticBasis", "experimental-owned-decoder: InvalidEncoding + Invalid or truncated XML byte sequence. + immediate System.Text.DecoderFallbackException"); Expect(observation, "ImmediateInnerExceptionType", "System.Text.DecoderFallbackException");
                }
                else Assert.All(optional, key => Assert.False(observation.TryGetProperty(key, out _)));
            }
            else
            {
                Expect(observation, "Outcome", "rejection-unclassified"); Null(observation, "Category", "Code"); Assert.False(observation.TryGetProperty("DiagnosticBasis", out _));
                if (string.Equals(id, "rmt-e2e-61", StringComparison.Ordinal))
                {
                    bool marker = observation.GetProperty("Line").GetInt32() == 0 && observation.GetProperty("Column").GetInt32() == 0 && string.Equals(message, "There is no Unicode byte order mark. Cannot switch to Unicode.", StringComparison.Ordinal);
                    Assert.Equal(marker, observation.TryGetProperty("NativeResourceTextMatch", out _)); if (marker) Expect(observation, "NativeResourceTextMatch", "Xml_MissingByteOrderMark");
                }
            }
            return;
        }
        Fields(observation, IsExpanded(id) ? [.. ObservationFields, "PublishedElements"] : ObservationFields);
        Expect(observation, "Outcome", "normative-rejection-corroborated"); Expect(observation, "Category", pin.Category);
        if (IsExpanded(id))
        {
            Expect(observation, "PublishedElements", new { Count = 1, LastName = "foo", RootNamespaceA = "urn:xyzzy", RootNamespaceB = "urn:xyzzy" });
            Phrase(message, decoded ? "Duplicate expanded attribute name." : "Duplicate expanded XML attribute name.");
            if (decoded) Expect(observation, "Code", "MalformedDocument");
        }
        if (IsBom(id))
        {
            Phrase(message, decoded ? "XML encoding declaration contradicts the byte-order mark or signature." : string.Equals(id, "hst-lhs-008", StringComparison.Ordinal) ? "The XML encoding declaration conflicts with the byte order mark." : "The XML encoding declaration conflicts with the UTF-8 byte order mark.");
            if (decoded) Expect(observation, "Code", "InvalidEncoding");
        }
        if (IsDtd(id))
        {
            Assert.Contains("DTD entity and notation declaration names must not contain a colon.", message);
            if (decoded) Expect(observation, "Code", "ColonInDtdDeclarationName");
        }
    }

    private static void CheckRaw(JsonElement row, DiagnosticCase pin, bool parity)
    {
        if (!IsRaw(pin.Id)) { Assert.All(new[] { "Utf8Span", "Utf8FeedSplits", "Utf8Sequence" }, key => Assert.False(row.TryGetProperty(key, out _))); return; }
        int end = pin.Offset + pin.SpanLength;
        var span = row.GetProperty("Utf8Span"); Expect(span, "Engine", "shipping-utf8-span");
        int spanConsumed = span.GetProperty("Consumed").GetInt32();
        Assert.InRange(spanConsumed, 1, end);
        CheckTokenFailure(span, spanConsumed);
        if (!parity) { Assert.False(row.TryGetProperty("Utf8FeedSplits", out _)); Assert.False(row.TryGetProperty("Utf8Sequence", out _)); return; }
        var sequence = row.GetProperty("Utf8Sequence"); Expect(sequence, "Engine", "shipping-utf8-sequence"); CheckTokenFailure(sequence, spanConsumed);
        Expect(sequence, "Length", pin.Length); Expect(sequence, "SegmentCount", 2 * pin.Length + 1); Expect(sequence, "Consumed", spanConsumed);
        var splits = row.GetProperty("Utf8FeedSplits").EnumerateArray().ToArray(); Assert.Equal(pin.Length + 1, splits.Length);
        for (int i = 0; i < splits.Length; i++)
        {
            var split = splits[i]; Expect(split, "Split", i);
            int totalConsumed = split.GetProperty("TotalConsumed").GetInt32();
            Assert.InRange(totalConsumed, spanConsumed, end);
            CheckTokenFailure(split, totalConsumed);
        }
        static void CheckTokenFailure(JsonElement value, int consumed)
        {
            Expect(value, "Outcome", "normative-rejection-corroborated"); Expect(value, "BytesProcessed", consumed);
            Expect(value, "ExceptionType", "System.FormatException"); Expect(value, "Message", "Text content cannot contain ']]>'.");
        }
    }

    private static string Id(JsonElement row) => Get(row.GetProperty("Oracle"), "Id");
    private static bool IsBom(string id) => id is "hst-lhs-007" or "hst-lhs-008";
    private static bool IsRaw(string id) => id is "not-wf-sa-025" or "not-wf-sa-026" or "not-wf-sa-029";
    private static bool IsExpanded(string id) => string.Equals(id, "rmt-ns10-012", StringComparison.Ordinal);
    private static bool IsDtd(string id) => id is "rmt-ns10-043" or "rmt-ns10-044";
    private static void Phrase(string message, string phrase) => Assert.True(string.Equals(message, phrase, StringComparison.Ordinal) || message.StartsWith(phrase + " ", StringComparison.Ordinal));
}

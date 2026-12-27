using System.Text;
using System.Text.Json;
using XmlConformance;
using static CoreXml.Tests.CorpusEditionAuditTests;
using static CoreXml.Tests.ProductionDtdCorpusAudit;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// The two independently reviewed finite DRAFT 1 output observations. These
// are output expectations, never additional source XML or normative C14N credit.
internal static class CanonicalDraftRulesAudit
{
    internal const string P29 = "ibm-valid-P29-ibm29v01.xml";
    internal const string Sa02 = "sa02";
    private const int FileLimit = 4 * 1024 * 1024;
    private const int ReportLimit = 64 * 1024 * 1024;
    private const string Source = "xmlconf/sun/cxml.html";
    private const string Scope = "Bounded DRAFT 1 observations only; not W3C C14N, certification or #148/#4 closure.";
    internal sealed record DraftOriginal(CanonicalCorpusAudit.Original Original, byte[] Input, byte[] Golden);
    internal sealed record Context(DraftOriginal[] Cases, JsonElement ManifestIdentity, JsonElement RuleSource);

    internal static Context Bind(CanonicalCorpusAudit.Original[] originals, MatrixArchiveVerification archive)
    {
        var pins = new[]
        {
            (P29, 627, "417a596e70993bc47a427a9104345b4ab2c4ee08ae4710a850a00b2e404f36a4", 326, "d0b12b8b1d1813f4fe901abad6c90e2e81050a6eae1681dc675e5236bd4ef4b9"),
            (Sa02, 1310, "c20fd51bcdf156016b201686e0857ca0cea3599cc3764f6a128ce6942d6cb98b", 454, "41ce20200a223450f8b016aa71a424b4539d9bc0e97b26c7cc754817b592f8cb")
        };
        byte[] ReadMember(string member)
        {
            var entry = archive.GetFile(member); entry.Length.ShouldBeInRange(0,FileLimit);
            using var stream = entry.Open(); byte[] bytes = new byte[checked((int)entry.Length)]; stream.ReadExactly(bytes); stream.ReadByte().ShouldBe(-1); return bytes;
        }
        var cases = pins.Select(pin =>
        {
            var original = originals.Where(o => string.Equals(o.Id, pin.Item1, StringComparison.Ordinal)).ShouldHaveSingleItem();
            original.InputMember.ShouldNotBeNull(); original.ExpectedMember.ShouldNotBeNull();
            byte[] input = ReadMember(original.InputMember), golden = ReadMember(original.ExpectedMember);
            input.Length.ShouldBe(pin.Item2); Hash(input).ShouldBe(pin.Item3); golden.Length.ShouldBe(pin.Item4); Hash(golden).ShouldBe(pin.Item5);
            return new DraftOriginal(original, input, golden);
        }).ToArray();
        byte[] ruleSource = ReadMember(Source); ruleSource.Length.ShouldBe(5683); Hash(ruleSource).ShouldBe("a75352767f0b5725b8586dff2939f795cb221ffa199398b17693e56e5d7bb8fc");
        byte[] manifest = ReadMember("xmlconf/xmlconf.xml"); manifest.Length.ShouldBe(3505); Hash(manifest).ShouldBe("a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52");
        return new Context(cases, Identity(manifest), JsonSerializer.SerializeToElement(new { Member = Source, Length = ruleSource.Length, Sha256 = Hash(ruleSource) }));
    }

    internal static JsonElement Identity(byte[] bytes) => JsonSerializer.SerializeToElement(new { Length = bytes.Length, Sha256 = Hash(bytes) });

    internal static int? Difference(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
    {
        int common = Math.Min(left.Length, right.Length);
        for (int i = 0; i < common; i++) if (left[i] != right[i]) return i;
        return left.Length == right.Length ? null : common;
    }

    internal static byte[] RuleExpected(string id, string inputUri)
    {
        if (string.Equals(id, P29, StringComparison.Ordinal))
            return Encoding.UTF8.GetBytes("<!DOCTYPE animal [\n<!NOTATION animal_class SYSTEM 'ibm29v01.txt'>\n]>\n" +
                "<?sound \"This is a PI\" ?><animal>&#10;   <cat>This is a small cat</cat>&#10;   " +
                "<tiger color=\"white\">This is a white tiger in Mirage!!</tiger>&#10;   " +
                "<cat></cat>&#10;   <leopard>&#10;      <small></small>&#10;      " +
                "<big></big>&#10;   </leopard>&#10;</animal>");
        id.ShouldBe(Sa02);
        string Shortest(string target)
        {
            const string prefix = "file:///";
            if (!inputUri.StartsWith(prefix, StringComparison.Ordinal) || inputUri.Length > 4096) throw new InvalidOperationException("unsupported sa02 input URI spelling");
            string[] parts = inputUri[prefix.Length..].Split('/');
            if (parts.Any(p => p.Length == 0 || p is "." or ".." || p.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '.' or '_' or '~'))))
                throw new InvalidOperationException("unsupported sa02 input URI spelling");
            string[] from = parts[..^1], to = target[1..].Split('/'); int shared = 0;
            while (shared < Math.Min(from.Length, to.Length) && string.Equals(from[shared], to[shared], StringComparison.Ordinal)) shared++;
            string relative = string.Join('/', Enumerable.Repeat("..", from.Length - shared).Concat(to.Skip(shared)));
            if (relative.Length == 0) relative = ".";
            string value = relative.Length <= target.Length ? relative : target;
            // URI spelling arithmetic only. No filesystem or notation access.
            if (!string.Equals(new Uri(new Uri(inputUri), value).AbsoluteUri, "file://" + target, StringComparison.Ordinal)) throw new InvalidOperationException("URI arithmetic disagreement");
            return value;
        }
        string tty = Shortest("/dev/tty"), none = Shortest("/dev/null");
        return Encoding.UTF8.GetBytes("<!DOCTYPE attributes [\n<!NOTATION bar SYSTEM '" + tty + "'>\n" +
            "<!NOTATION foo PUBLIC '-//public id//foo' '" + none + "'>\n<!NOTATION nonce SYSTEM '" + none + "'>\n]>\n" +
            "<attributes cdata=\"nothing happens to this one!\" entities=\"unparsed-1 unparsed-2\" entity=\"unparsed-1\" id=\"internal42\" idref=\"internal42\" " +
            "idrefs=\"internal42 internal42 internal42\" nmtoken=\"this-gets-normalized\" nmtokens=\"this also gets normalized\" notation=\"nonce\" token=\"a\"></attributes>");
    }

    internal static (JsonElement Observation, int ExitCode) Observe(Context context, byte[] reportBytes, byte[]? captureBytes)
    {
        reportBytes.Length.ShouldBeInRange(0,ReportLimit); using var reportDocument = JsonDocument.Parse(reportBytes); var report = reportDocument.RootElement;
        Expect(report, "Profile", CanonicalCorpusAudit.Profile); Expect(report, "FileLimit", FileLimit); Expect(report, "TotalLimit", ReportLimit);
        Equal(context.ManifestIdentity, report.GetProperty("ManifestIdentity"));
        string manifest = Get(report, "Manifest"); Path.IsPathFullyQualified(manifest).ShouldBeTrue(); Path.GetFileName(manifest).ShouldBe("xmlconf.xml");
        string root = Path.GetDirectoryName(manifest)!;
        var results = report.GetProperty("Results").EnumerateArray().ToArray(); results.Length.ShouldBeInRange(0,2);
        results.Select(r => Get(r, "Id")).Distinct(StringComparer.Ordinal).Count().ShouldBe(results.Length);
        results.ShouldAllMatch(r => { (new[] { P29, Sa02 }).Contains(Get(r, "Id"), StringComparer.Ordinal).ShouldBeTrue(); Expect(r, "Attribute", "OUTPUT"); });
        var captures = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (captureBytes is not null)
        {
            captureBytes.Length.ShouldBeInRange(0,ReportLimit); using var document = JsonDocument.Parse(captureBytes); var capture = document.RootElement;
            Equal(Identity(reportBytes), capture.GetProperty("ComparisonReport"));
            var captured = capture.GetProperty("Results").EnumerateArray().ToArray();
            captured.Select(r => (Get(r, "Id"), Get(r, "Attribute"))).ShouldBe(results.Select(r => (Get(r, "Id"), Get(r, "Attribute"))));
            foreach (var row in captured) captures.Add(Get(row, "Id"), row.GetProperty("OutputBase64").Clone());
        }
        var rows = new List<Dictionary<string, object?>>();
        foreach (var item in context.Cases)
        {
            var original = item.Original; string inputPath = Path.Combine(root, original.InputMember!["xmlconf/".Length..]), expectedPath = Path.Combine(root, original.ExpectedMember!["xmlconf/".Length..]);
            string inputUri = new Uri(inputPath).AbsoluteUri;
            var row = new Dictionary<string, object?>(StringComparer.Ordinal)
            { ["Id"] = original.Id, ["InputMember"] = original.InputMember, ["ExpectedMember"] = original.ExpectedMember,
                ["Input"] = Identity(item.Input), ["OriginalOutput"] = Identity(item.Golden), ["InputUri"] = inputUri, ["HistoricalStatus"] = "missing-evidence", ["RuleStatus"] = "missing-evidence",
                ["Detail"] = "No comparison row or actual rendered bytes; historical hashes are not payloads." };
            var matches = results.Where(r => string.Equals(Get(r, "Id"), original.Id, StringComparison.Ordinal)).ToArray();
            if (matches.Length != 0)
            {
                var result = matches.ShouldHaveSingleItem(); Equal(Identity(item.Input), result.GetProperty("Input")); Equal(Identity(item.Golden), result.GetProperty("Expected"));
                Expect(result, "InputPath", inputPath); Expect(result, "ExpectedPath", expectedPath); Expect(result, "Attributes", original.Attributes);
                CanonicalCorpusAudit.CheckComparison(result); string status = Get(result, "Status");
                row["HistoricalStatus"] = status; row["HistoricalDetail"] = result.GetProperty("Detail"); row["HistoricalFirstDifferingByte"] = result.GetProperty("FirstDifferingByte"); row["Actual"] = result.GetProperty("Actual");
                bool hasPayload = captures.TryGetValue(original.Id, out var payload) && payload.ValueKind != JsonValueKind.Null;
                if (status is not ("pass" or "mismatch"))
                {
                    hasPayload.ShouldBeFalse(); row["RuleStatus"] = string.Equals(status, "unsupported", StringComparison.Ordinal) ? "unsupported" : "not-evaluated";
                    row["Detail"] = "Actual renderer did not return bytes: " + status;
                }
                else if (hasPayload)
                {
                    payload.ValueKind.ShouldBe(JsonValueKind.String); string encoded = payload.GetString()!;
                    encoded.Length.ShouldBeInRange(0,4 * ((FileLimit + 2) / 3)); byte[] actual = Convert.FromBase64String(encoded);
                    Convert.ToBase64String(actual).ShouldBe(encoded); actual.Length.ShouldBeInRange(0,FileLimit); Equal(Identity(actual), result.GetProperty("Actual"));
                    int? historicalDifference = Difference(actual, item.Golden); Expect(result, "FirstDifferingByte", historicalDifference);
                    status.ShouldBe(historicalDifference is null ? "pass" : "mismatch");
                    try
                    {
                        byte[] expected = RuleExpected(original.Id, inputUri); int? offset = Difference(actual, expected);
                        row["RuleStatus"] = offset is null ? "match" : "mismatch"; row["RuleExpected"] = Identity(expected); row["RuleExpectedBase64"] = Convert.ToBase64String(expected);
                        row["RuleFirstDifferingByte"] = offset; row["Detail"] = "Exact bytes against finite source-authored draft projection; not original OUTPUT acceptance.";
                    }
                    catch (InvalidOperationException error) { row["RuleStatus"] = "unsupported"; row["Detail"] = error.Message; }
                }
            }
            rows.Add(row);
        }
        var observation = JsonSerializer.SerializeToElement(new { Scope, ArchiveSha256 = CanonicalCorpusAudit.ArchiveHash, RuleSource = context.RuleSource,
            Rules = new[] { "CanonXML2 ::= DTD2? CanonXML; subset PI retained after synthesized DTD2 (P29).", "All declared notations sorted, single-quoted identifiers; shortest relative URI (sa02).", "CanonXML UTF-8, lexicographic attributes, explicit end tags, Datachar escaping; XML entity/default/attribute normalization." },
            ComparisonReport = Identity(reportBytes), ActualBytesReport = captureBytes is null ? (JsonElement?)null : Identity(captureBytes), Results = rows });
        return (observation, rows.All(r => string.Equals((string?)r["RuleStatus"], "match", StringComparison.Ordinal)) ? 0 : 1);
    }

    internal static void Run(Context context, string manifest, string overlay, string directory)
    {
        string comparison = Path.Combine(directory, "draft-comparison.json"), capture = Path.Combine(directory, "draft-actual.json");
        CanonicalComparison.Run(["--canonical-dtd", manifest, comparison, "--overlay", overlay, "--actual-bytes", capture, "--case", P29, "OUTPUT", "--case", Sa02, "OUTPUT"]).ShouldBe(1);
        byte[] reportBytes = ReadBounded(comparison, ReportLimit), captureBytes = ReadBounded(capture, ReportLimit);
        var (observation, exit) = Observe(context, reportBytes, captureBytes); exit.ShouldBe(0);
        var rows = observation.GetProperty("Results").EnumerateArray().ToArray(); (rows.Select(r => Get(r, "Id"))).ToArray().ShouldBe((new[] { P29, Sa02 }).ToArray());
        foreach (var row in rows) { Expect(row, "HistoricalStatus", "mismatch"); Expect(row, "RuleStatus", "match"); Null(row, "RuleFirstDifferingByte"); }
        Expect(rows[0], "HistoricalFirstDifferingByte", 1); Expect(rows[1], "HistoricalFirstDifferingByte", 46);
        Expect(rows[0].GetProperty("Actual"), "Sha256", "70bb1d8fccce8f9a32a0697775d3763f80a28a045081af2d0f44717a9b31c57b");
        Expect(rows[1].GetProperty("Actual"), "Sha256", "64d3358312a240c31565208a6c38823c661dc4fdb851e56d96d43630c5e6dc2b");
        Write("draft-observations.json", observation);
        var missing = Observe(context, reportBytes, null); missing.ExitCode.ShouldBe(1);
        Null(missing.Observation, "ActualBytesReport"); missing.Observation.GetProperty("Results").EnumerateArray().ShouldAllMatch(r => { Expect(r, "RuleStatus", "missing-evidence"); Expect(r, "HistoricalStatus", "mismatch"); });
        Write("draft-missing-evidence.json", missing.Observation);
        void Write(string name, JsonElement value) { using var file = new FileStream(Path.Combine(directory, name), FileMode.CreateNew); JsonSerializer.Serialize(file, value); }
    }
}

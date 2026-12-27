using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using XmlConformance;
using static CoreXml.Tests.CorpusEditionAuditTests;
using static CoreXml.Tests.ProductionDtdCorpusAudit;
using static CoreXml.Tests.NativeDtdCorpusAuditTests;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class NativeDtdAuditContractTests
{
    [CorpusFact, Category("Corpus")]
    public void Native_DTD_launcher_refuses_untrusted_archive_and_preserves_existing_report()
    {
        string directory = Path.Combine(CorpusRepository.ReportRoot, $"native-dtd-refusals-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory); global::NUnit.Framework.TestContext.Out.WriteLine($"Native DTD refusal evidence: {directory}");
        string archive = CorpusRepository.ArchivePath, drift = Path.Combine(directory, "drift.zip");
        byte[] bytes = ReadBounded(archive, 1574648); bytes.Length.ShouldBe(1574648);
        Hash(bytes).ShouldBe("f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb");
        // Existing authentication-only archive drift control, not a new XML input.
        bytes[^1] ^= 1;
        using (var stream = new FileStream(drift, FileMode.CreateNew)) stream.Write(bytes);
        string driftReport = Path.Combine(directory, "drift.json");
        var receipts = new List<object>();
        void Run(string label, string[] args, int expected)
        {
            int actual = DtdValidationComparison.Run(args);
            receipts.Add(new { Label = label, Arguments = args, ExitCode = actual });
            actual.ShouldBe(expected);
        }
        try
        {
            Run("drift", ["--validate-dtd", drift, driftReport], 1);
            using (var report = ReadReport(driftReport, 4194304))
            {
                var value = report.RootElement; Expect(value, "Mode", "finite-pinned-dtd-validation"); Expect(value, "Stage", "archive-authentication");
                Expect(value, "Failure", "Archive SHA-256 mismatch."); Expect(value, "FailureClassification", "harness"); Expect(value, "Authenticated", false);
                Expect(value, "Authentication", Array.Empty<object>()); Expect(value, "Results", Array.Empty<object>());
            }
            string existing = Path.Combine(directory, "existing-report.json");
            byte[] sentinel = "Existing report sentinel: must not be overwritten.\n"u8.ToArray();
            using (var stream = new FileStream(existing, FileMode.CreateNew)) stream.Write(sentinel);
            Run("existing-report", ["--validate-dtd", archive, existing], 2); File.ReadAllBytes(existing).ShouldBe(sentinel);
            Run("paired-existing-report", ["--validate-dtd", "--paired-originals", archive, existing], 2); File.ReadAllBytes(existing).ShouldBe(sentinel);
            string refused = Path.Combine(directory, "refused-report.json");
            Run("paired-missing-report", ["--validate-dtd", "--paired-originals", archive], 2); File.Exists(refused).ShouldBeFalse();
            Run("paired-duplicate-option", ["--validate-dtd", "--paired-originals", "--paired-originals", archive, refused], 2); File.Exists(refused).ShouldBeFalse();
            Run("paired-trailing-option", ["--validate-dtd", archive, refused, "--paired-originals"], 2); File.Exists(refused).ShouldBeFalse();
        }
        finally
        {
            using var stream = new FileStream(Path.Combine(directory, "refusals.json"), FileMode.CreateNew);
            JsonSerializer.Serialize(stream, receipts);
        }
    }

    // Called by the existing actual native DTD corpus fact, on private metadata
    // copies only. The strict-positive baseline is synthetic; it never claims a
    // native execution that did not happen. Raw original reports stay unchanged.
    internal static int CheckComparisonAndPairedMetadata(JsonElement ordinary, JsonElement paired, DtdCasePin[] pins, JsonElement authentication)
    {
        var strict = JsonNode.Parse(ordinary.GetRawText())!;
        foreach (int i in new[] { 28, 29 })
        {
            var row = strict["Results"]![i]!; row["Status"] = "pass"; row["ValidityErrors"] = 1;
            row["Diagnostics"] = new JsonArray(Node(new { Severity = "Error", Message = "validity error", Line = 1, Position = 1 }));
        }
        var e9b = strict["Results"]![31]!;
        e9b["Diagnostics"] = new JsonArray(Node(new { Severity = "Error", Message = "validity error", Line = 1, Position = 1 }));
        void Verify(JsonNode report, bool comparison)
        {
            var value = Element(report); CheckOriginals(value, pins, authentication, comparison); NativeDtdDerivedAudit.CheckControls(value, pins);
        }
        Verify(strict, false); Verify(strict, true);
        // Historical first22/30 pins: preserve the independent original tuple
        // fingerprint as well as the current 32/40 authentication fingerprint.
        var historical = pins.Take(22).SelectMany(p => new[] { p.Input }.Concat(p.Dependencies).Select(f => new object[] { p.Id, f.Path, f.Length, f.Sha256 })).ToArray();
        historical.Length.ShouldBe(30); historical.Select(p => (string)p[0]).Distinct(StringComparer.Ordinal).Count().ShouldBe(22);
        byte[] wire = JsonSerializer.SerializeToUtf8Bytes(historical);
        wire.Length.ShouldBe(3963); Hash(wire).ShouldBe("5cbadbcaef857adc66039bbb0d23d94a8eaf3895c3259daced44bcd2d3599cc2");
        var strictPaired = JsonNode.Parse(paired.GetRawText())!;
        for (int i = 0; i < 32; i++)
        {
            var replacement = strict["Results"]![i]!.DeepClone();
            replacement["NonvalidatingOriginal"] = strictPaired["Results"]![i]!["NonvalidatingOriginal"]!.DeepClone();
            strictPaired["Results"]![i] = replacement;
        }
        CheckPaired(Element(strictPaired), Element(strict), pins);
        foreach (int[] ids in new[] { new[] { 28 }, new[] { 29 }, new[] { 28, 29 } })
        {
            var result = strict.DeepClone();
            foreach (int i in ids)
            {
                var row = result["Results"]![i]!; row["Status"] = "fail"; row["ValidityErrors"] = 0; row["Diagnostics"] = new JsonArray();
            }
            Verify(result, true); Reject(() => Verify(result, false));
            (CheckOriginals(Element(result), pins, authentication, true)).ToArray().ShouldBe((ids.Select(i => pins[i].Id)).ToArray());
        }
        var missing = strict.DeepClone(); var diagnostics = missing["Results"]![31]!["Diagnostics"]!.AsArray();
        diagnostics[0] = Node(new { Severity = "Error", Message = "The default value of 'bar' attribute is invalid according to its datatype.", Line = 0, Position = 0 });
        Reject(() => Verify(missing, false)); Verify(missing, true);
        diagnostics[0]!["Position"] = 1; Reject(() => Verify(missing, true)); diagnostics[0]!["Position"] = 0;
        diagnostics[0]!["Message"] = "different"; Reject(() => Verify(missing, true));
        diagnostics[0]!["Message"] = "The default value of 'bar' attribute is invalid according to its datatype.";
        diagnostics.Add(diagnostics[0]!.DeepClone()); Reject(() => Verify(missing, true));

        // Exact paired shape and projection, independent of validity equivalence.
        var template = JsonNode.Parse(paired.GetRawText())!;
        CheckPaired(Element(template), ordinary, pins);
        for (int ordinal = 0; ordinal < 32; ordinal++)
        foreach (var (field, value) in new (string, JsonNode?)[]
        {
            ("Mode", "derived"), ("Expected", "not-wf"), ("Id", "wrong"), ("Input", new JsonObject()),
            ("DependenciesComplete", false), ("Requests", new JsonArray(new JsonObject())), ("ValidityErrors", 1), ("Eof", false), ("Controls", new JsonObject())
        })
        {
            var altered = template.DeepClone(); altered["Results"]![ordinal]!["NonvalidatingOriginal"]![field] = value?.DeepClone();
            Reject(() => CheckPaired(Element(altered), ordinary, pins));
        }
        var length = template.DeepClone(); var input = length["Results"]![23]!["NonvalidatingOriginal"]!["Input"]!;
        // JSON numeric kind/lexical integer identity, not 96.0 or another altered value.
        input["Length"] = JsonNode.Parse(pins[23].Input.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".0");
        Reject(() => CheckPaired(Element(length), ordinary, pins));
        var shortened = template.DeepClone(); shortened["Results"]!.AsArray().RemoveAt(31); Reject(() => CheckPaired(Element(shortened), ordinary, pins));
        var reversed = template.DeepClone(); reversed["Results"] = new JsonArray(template["Results"]!.AsArray().Reverse().Select(n => n!.DeepClone()).ToArray());
        Reject(() => CheckPaired(Element(reversed), ordinary, pins));
        return NativeDtdMetadataMutations.Check(strict, pins, authentication);
    }

    [Test, Category("Corpus")]
    public void Separate_local_DTD_rule_metadata_retains_historical_cohort_boundaries()
    {
        string source = File.ReadAllText(Path.Combine(CorpusRepository.Root, "tools/XmlConformance/DtdValidationComparison.cs"));
        var shapes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["RequiredAttributeCheck"] = "ElementName AttributeName Line Position Present IsDefault",
            ["RequiredAttributeObservation"] = "Status Stage Eof ReadState HasExternalSubset DeclarationsComplete UnresolvedReferenceObserved EvidenceIncomplete Checks FirstLocalViolation ExpectedLocalObservation RuleAgreement Detail",
            ["RequiredAttributeResult"] = "Id Expected Rule Input LocalRule NativeValidation NonvalidatingOriginal",
            ["ChildrenViolation"] = "ParentName ParentLocation Location Kind",
            ["ChildrenObservation"] = "Status Stage Eof ReadState RootName RootContentKind DtdDeclaredChildren HasExternalSubset UnresolvedReferenceObserved EvidenceIncomplete FirstLocalViolation ExpectedLocalObservation RuleAgreement Qualified Detail",
            ["ChildrenAdjudication"] = "Qualified Outcome NativeOutcome Basis ExpectedAgreement Detail",
            ["ChildrenResult"] = "Id Expected Rule Input LocalRule NativeValidation NonvalidatingOriginal Adjudication"
        };
        foreach (var (name, fields) in shapes)
        {
            var match = Regex.Match(source, "private sealed record " + name + @"\((.*?)\);", RegexOptions.Singleline, TimeSpan.FromSeconds(1));
            match.Success.ShouldBeTrue(name); (match.Groups[1].Value.Split(',').Select(p => p.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[^1])).ToArray().ShouldBe((fields.Split(' ')).ToArray());
        }
        foreach (string marker in new[] { "Mode = \"finite-pinned-required-attribute-rule\"", "Mode = \"finite-pinned-children-content-rule\"", "Cases = 2", "Cases = 4", "FileMode.CreateNew" }) source.ShouldContain(marker,Shouldly.Case.Sensitive);
        var local = DtdValidationOracle.RequiredAttributeCases; local.Count.ShouldBe(2);
        var expected = new[]
        {
            ("ibm-valid-P60-ibm60v02.xml", "c8f0eaa33995ef9e52d21e71189f11541f39b9689493bdc590488a517b5357e5", 477, "no-local-violation"),
            ("ibm-invalid-P60-ibm60i01.xml", "49ec141156e8cd5dd11374cb044d90412994bd9af3ffd1792045e60121e667fe", 472, "missing:two.chapter")
        };
        local.Select(p => (p.Original.Id, p.Original.Input.Sha256, p.Original.Input.Length, p.ExpectedLocalObservation)).ShouldBe(expected);
        DtdValidationOracle.Cases.Count.ShouldBe(32);
        foreach (var pin in local) DtdValidationOracle.Cases.Any(p => string.Equals(p.Id, pin.Original.Id, StringComparison.Ordinal)).ShouldBeFalse();
    }

    internal static JsonNode Node<T>(T value) => JsonSerializer.SerializeToNode(value)!;
    internal static JsonElement Element(JsonNode node) => JsonSerializer.SerializeToElement(node);
    internal static void Reject(Action action)
    {
        var failure = TestRecord.Exception(action);
        (failure is ShouldAssertException or KeyNotFoundException or InvalidOperationException or JsonException or FormatException or ArgumentException).ShouldBeTrue(            $"Expected report metadata refusal; observed {failure}.");
    }
}

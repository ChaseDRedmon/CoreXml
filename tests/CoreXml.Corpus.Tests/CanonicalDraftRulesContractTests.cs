using System.Text.Json;
using System.Text.Json.Nodes;
using static CoreXml.Tests.CanonicalDraftRulesAudit;
using static CoreXml.Tests.CorpusEditionAuditTests;
using static CoreXml.Tests.ProductionDtdCorpusAudit;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class CanonicalDraftRulesContractTests
{
    [Test, Category("Corpus")]
    public void Independent_draft_literals_and_first_difference_boundaries_are_exact()
    {
        byte[] p29 = RuleExpected(P29, "file:///fixture/input.xml"), sa02 = RuleExpected(Sa02, "file:///fixture/input.xml");
        // Hashes transcribed from the independent old test's literal expected
        // wires, not from a renderer or the historical OUTPUT.
        p29.Length.ShouldBe(326); Hash(p29).ShouldBe("70bb1d8fccce8f9a32a0697775d3763f80a28a045081af2d0f44717a9b31c57b");
        sa02.Length.ShouldBe(439); Hash(sa02).ShouldBe("64d3358312a240c31565208a6c38823c661dc4fdb851e56d96d43630c5e6dc2b");
        string.Equals("d0b12b8b1d1813f4fe901abad6c90e2e81050a6eae1681dc675e5236bd4ef4b9", Hash(p29), StringComparison.Ordinal).ShouldBeFalse();
        string.Equals("41ce20200a223450f8b016aa71a424b4539d9bc0e97b26c7cc754817b592f8cb", Hash(sa02), StringComparison.Ordinal).ShouldBeFalse();
        byte[] relative = RuleExpected(Sa02, "file:///dev/input.xml"); relative.Length.ShouldBe(424);
        Hash(relative).ShouldBe("1b4fbe628a35b420cf870c5bf9d3ee928b2e357d47f739f40d73f8e08c427195");
        foreach (string uri in new[] { "https://example.invalid/input.xml", "file:///fixture/a%20b.xml", "file:///a/../input.xml" })
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => RuleExpected(Sa02, uri));
        foreach (var (left, right, offset) in new (string, string, int?)[] { ("", "", null), ("a", "a", null), ("ab", "ac", 1), ("a", "ab", 1), ("ab", "a", 1), ("", "a", 0) })
            Difference(System.Text.Encoding.UTF8.GetBytes(left), System.Text.Encoding.UTF8.GetBytes(right)).ShouldBe(offset);
    }

    // Previous four synthetic report tests, now using the authenticated original
    // identity context. Payloads are metadata-only expected output wires, not
    // native/owned execution evidence and never passed to a parser.
    internal static void CheckMetadata(Context context)
    {
        var original = context.Cases[0]; original.Original.Id.ShouldBe(P29);
        byte[] expected = RuleExpected(P29, "file:///fixture/input.xml");
        (JsonNode Report, JsonNode Capture) Pair(byte[] payload)
        {
            string input = "/fixture/" + original.Original.InputMember!["xmlconf/".Length..], output = "/fixture/" + original.Original.ExpectedMember!["xmlconf/".Length..];
            int? difference = Difference(payload, original.Golden); difference.ShouldNotBeNull();
            var result = new { Id = P29, Attribute = "OUTPUT", Input = Identity(original.Input), Expected = Identity(original.Golden), InputPath = input, ExpectedPath = output,
                Attributes = original.Original.Attributes, Status = "mismatch", Detail = "historical mismatch", Actual = Identity(payload), FirstDifferingByte = difference };
            var report = Node(new { Profile = CanonicalCorpusAudit.Profile, FileLimit = 4194304, TotalLimit = CanonicalCorpusAudit.ReportLimit,
                Manifest = "/fixture/xmlconf.xml", ManifestIdentity = context.ManifestIdentity, Results = new[] { result } });
            var captureNode = Node(new { ComparisonReport = Identity(Bytes(report)), Results = new[] { new { Id = P29, Attribute = "OUTPUT", OutputBase64 = Convert.ToBase64String(payload) } } });
            return (report, captureNode);
        }
        var pair = Pair(expected); var matched = Observe(context, Bytes(pair.Report), Bytes(pair.Capture)); matched.ExitCode.ShouldBe(1);
        var rows = matched.Observation.GetProperty("Results"); var first = rows[0]; var second = rows[1];
        Expect(first, "HistoricalStatus", "mismatch"); Expect(first, "RuleStatus", "match"); Equal(Identity(expected), first.GetProperty("RuleExpected"));
        Convert.FromBase64String(Get(first, "RuleExpectedBase64")).ShouldBe(expected); Null(first, "RuleFirstDifferingByte");
        Expect(second, "RuleStatus", "missing-evidence"); matched.Observation.GetProperty("ActualBytesReport").ValueKind.ShouldNotBe(JsonValueKind.Null);
        Get(matched.Observation, "Scope").ShouldContain("not W3C C14N",Shouldly.Case.Sensitive);
        var missing = Observe(context, Bytes(pair.Report), null); missing.ExitCode.ShouldBe(1); Null(missing.Observation, "ActualBytesReport");
        Expect(missing.Observation.GetProperty("Results")[0], "RuleStatus", "missing-evidence");
        var withExtra = Pair([.. expected, (byte)'\n']); var changed = Observe(context, Bytes(withExtra.Report), Bytes(withExtra.Capture));
        Expect(changed.Observation.GetProperty("Results")[0], "RuleStatus", "mismatch"); Expect(changed.Observation.GetProperty("Results")[0], "RuleFirstDifferingByte", expected.Length);
        foreach (Action<JsonNode> mutate in new Action<JsonNode>[]
        {
            c => c["ComparisonReport"] = Node(Identity("other report"u8.ToArray())), c => c["Results"]![0]!["Id"] = Sa02,
            c => c["Results"]![0]!["OutputBase64"] = Convert.ToBase64String("other report bytes"u8.ToArray())
        })
        {
            var altered = pair.Capture.DeepClone(); mutate(altered); Should.Throw<ShouldAssertException>(() => Observe(context, Bytes(pair.Report), Bytes(altered)));
        }
        var forged = pair.Report.DeepClone(); forged["Results"]![0]!["Status"] = "pass"; forged["Results"]![0]!["FirstDifferingByte"] = null;
        var capture = pair.Capture.DeepClone(); capture["ComparisonReport"] = Node(Identity(Bytes(forged)));
        Should.Throw<ShouldAssertException>(() => Observe(context, Bytes(forged), Bytes(capture)));
        // An actual byte identity alone is not evidence of the reported offset.
        forged = pair.Report.DeepClone(); forged["Results"]![0]!["FirstDifferingByte"] = 0;
        capture["ComparisonReport"] = Node(Identity(Bytes(forged)));
        Should.Throw<ShouldAssertException>(() => Observe(context, Bytes(forged), Bytes(capture)));
        foreach (string status in new[] { "unsupported", "resource-limit", "parse-error", "invalid-input", "invalid-selection" })
        {
            var failed = pair.Report.DeepClone(); var result = failed["Results"]![0]!;
            result["Status"] = status; result["Actual"] = null; result["FirstDifferingByte"] = null;
            capture = pair.Capture.DeepClone(); capture["ComparisonReport"] = Node(Identity(Bytes(failed)));
            Should.Throw<ShouldAssertException>(() => Observe(context, Bytes(failed), Bytes(capture)));
            capture["Results"]![0]!["OutputBase64"] = null;
            var observation = Observe(context, Bytes(failed), Bytes(capture)); observation.ExitCode.ShouldBe(1);
            Expect(observation.Observation.GetProperty("Results")[0], "RuleStatus", string.Equals(status, "unsupported", StringComparison.Ordinal) ? "unsupported" : "not-evaluated");
        }
    }
    private static JsonNode Node<T>(T value) => JsonSerializer.SerializeToNode(value)!;
    private static byte[] Bytes(JsonNode value) => JsonSerializer.SerializeToUtf8Bytes(value);
}

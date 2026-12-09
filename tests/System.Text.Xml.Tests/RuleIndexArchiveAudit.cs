using System.Text.Json;
using Xunit;
using XmlConformance;
using static SystemTextXml.Tests.CorpusEditionAuditTests;
using static SystemTextXml.Tests.ProductionDtdCorpusAudit;

namespace SystemTextXml.Tests;

// Binding only: neither selected-snapshot assertions nor static fixture source
// identities establish execution, retrieval, validation or normative acceptance.
internal static class RuleIndexArchiveAudit
{
    private static readonly string[] Targets = ["XML10-ed5", "NS10-ed3"];
    private const string ManifestHash = "a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52";
    private const string MetadataHash = "37bcc3de4a7d2a21f88350938da519a94e5f6e637963b63b83defa3e76d75bd5";
    private const string BindingScope = "Ordered original catalog identities and non-null input member bytes/hash/length matched to the same selected snapshot record; canonical nine-case overlay only. Null inputs remain not-run. No execution or binary authentication.";
    private const string SnapshotScope = "Every supplied selected-snapshot member length/hash matched the pinned archive bytes; no consumed-file or execution authenticity is established.";
    private const string FixtureScope = "Reviewed original XML and required companion bytes/hash/length only, including null inputs. This does not establish parser retrieval, snapshot membership or execution. Only archive member names pinned in source are used for these checks.";
    private const string OutputScope = "Historical catalog OUTPUT member bytes/hash/length or explicit null when absent, for these fixtures only, independent of observed input/hash including null. No snapshot membership, execution, output comparison, validation or retrieval is established.";
    private static readonly string[] OverlayIds = ["hst-bh-001", "hst-bh-002", "hst-bh-003", "hst-bh-004", "hst-bh-005", "hst-bh-006", "hst-lhs-007", "hst-lhs-008", "hst-lhs-009"];
    private sealed record FileIdentity(string Member, int Bytes, string Sha256);
    private sealed record Binding(int Ordinal, string Id, string CatalogInputMember, string Member, int Bytes, string Sha256);

    // The former explicit-pin mutation oracle uses these two independent
    // declarations. The full static binding digest still pins every fixture.
    internal static readonly IReadOnlyDictionary<string, JsonElement> ExplicitPins = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
    {
        ["valid-sa-001"] = JsonSerializer.SerializeToElement(new { Member = "xmlconf/xmltest/valid/sa/001.xml", Sha256 = "de65b0aef0514bd49ec2b2a415b0cc77c5af509ae0292111bb539f008a71fa0b",
            CatalogAttributes = new { ENTITIES = "none", RECOMMENDATION = "XML1.0", NAMESPACE = "yes", TYPE = "valid", ID = "valid-sa-001", URI = "valid/sa/001.xml", SECTIONS = "3.2.2 [51]", OUTPUT = "valid/sa/out/001.xml" },
            RequiredCompanions = Array.Empty<object>(), HistoricalOutput = new FileIdentity("xmlconf/xmltest/valid/sa/out/001.xml", 11, "cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191") }),
        ["not-wf-sa-001"] = JsonSerializer.SerializeToElement(new { Member = "xmlconf/xmltest/not-wf/sa/001.xml", Sha256 = "91449388ec72aaf02b1a115d1f07cc560fe22e0a5e0de22dc791e77cf1a6d7ee",
            CatalogAttributes = new { ENTITIES = "none", RECOMMENDATION = "XML1.0", NAMESPACE = "yes", TYPE = "not-wf", ID = "not-wf-sa-001", URI = "not-wf/sa/001.xml", SECTIONS = "3.1 [41]" },
            RequiredCompanions = Array.Empty<object>(), HistoricalOutput = (object?)null })
    };

    internal static JsonElement Bind(JsonElement matrix, CanonicalCorpusAudit.Original[] originals, MatrixArchiveVerification archive,
        JsonElement overlay, bool fixtureOutputs, bool verifySnapshot, IReadOnlyDictionary<string, JsonElement>? pinOverrides = null)
    {
        Assert.Equal(2585, originals.Length);
        Equal(overlay, matrix.GetProperty("AppliedOverlay"));
        Expect(overlay, "CaseIds", OverlayIds);
        var snapshot = matrix.GetProperty("Provenance").GetProperty("SelectedSnapshot");
        var members = snapshot.GetProperty("Members").EnumerateArray().ToDictionary(m => Get(m, "Member"), StringComparer.Ordinal);
        var identities = new Dictionary<string, FileIdentity>(StringComparer.Ordinal);
        FileIdentity Identity(string name)
        {
            if (identities.TryGetValue(name, out var identity)) return identity;
            var entry = archive.GetFile(name); Assert.InRange(entry.Length, 0, 4194304);
            using var source = entry.Open(); byte[] bytes = new byte[checked((int)entry.Length)]; source.ReadExactly(bytes); Assert.Equal(-1, source.ReadByte());
            identity = new(name, bytes.Length, Hash(bytes)); identities.Add(name, identity); return identity;
        }
        if (verifySnapshot)
        {
            Expect(snapshot, "ArchiveMembers", 3697);
            foreach (var (name, supplied) in members) Equal(JsonSerializer.SerializeToElement(Identity(name)), supplied);
            Assert.Equal(ManifestHash, Get(members["xmlconf/xmlconf.xml"], "Sha256"));
        }
        // Compact independent source-table mapping; no XML payloads or reported
        // paths. The full static output digest below independently fixes every
        // original, companion, and optional OUTPUT member's bytes and hash.
        string path = Path.Combine(CorpusRepository.Root, "tools/XmlConformance/rules/original-fixture-members.json");
        byte[] raw = ReadBounded(path, 1048576); Assert.Equal(MetadataHash, Hash(raw));
        using var metadata = JsonDocument.Parse(raw); var map = metadata.RootElement;
        var masks = map.GetProperty("Profiles").EnumerateObject().ToDictionary(p => p.Name, p => Convert.FromBase64String(p.Value.GetString()!), StringComparer.Ordinal);
        byte[] explicitOutputs = Convert.FromBase64String(Get(map, "ExplicitHistoricalOutputMask"));
        Assert.All(masks.Values.Append(explicitOutputs), mask => Assert.Equal((originals.Length + 7) / 8, mask.Length));
        static bool Selected(byte[] mask, int ordinal) => (mask[ordinal / 8] & (1 << (ordinal % 8))) != 0;
        var companions = map.GetProperty("CompanionMembers");
        var fixtures = new List<JsonElement>(); var profiles = new List<object>();
        var outputCohorts = new List<(bool Chapter2, string Id, FileIdentity? Output)>();
        foreach (string target in Targets)
        {
            var profile = Assert.Single(matrix.GetProperty("Rows").EnumerateArray(), r => string.Equals(Get(r.GetProperty("Profile"), "Id"), target, StringComparison.Ordinal));
            var cases = profile.GetProperty("Results").EnumerateArray().ToArray(); Assert.Equal(originals.Length, cases.Length);
            var verified = new List<Binding>(); int fixtureCount = 0;
            for (int i = 0; i < cases.Length; i++)
            {
                var original = originals[i]; var row = cases[i]; Expect(row, "Id", original.Id); Expect(row, "Attributes", original.Attributes); Expect(row, "Ordinal", i + 1);
                string rawName = original.InputMember!, name = rawName;
                int correction = Array.IndexOf(OverlayIds, original.Id);
                if (correction >= 0)
                {
                    string file = FormattableString.Invariant($"{correction + 1:000}.xml");
                    Assert.Equal("xmlconf/eduni/namespaces/misc/" + file, name); Assert.Equal(file, original.Attributes["URI"]);
                    name = "xmlconf/eduni/misc/" + file;
                }
                if (Selected(masks[target], i))
                {
                    var input = Identity(name);
                    FileIdentity[] required = companions.TryGetProperty(original.Id, out var values) ? values.EnumerateArray().Select(v => Identity(v.GetString()!)).ToArray() : [];
                    JsonElement fixture;
                    if (fixtureOutputs)
                    {
                        bool hasOutput = original.Attributes.TryGetValue("OUTPUT", out string? outputAttribute);
                        Assert.True(!hasOutput && original.ExpectedMember is null || hasOutput && !string.IsNullOrEmpty(outputAttribute) && original.ExpectedMember is not null);
                        FileIdentity? expected = original.ExpectedMember is { } member ? Identity(member) : null;
                        fixture = JsonSerializer.SerializeToElement(new { Profile = target, original.Id, Original = input, RequiredCompanions = required, HistoricalOutput = expected });
                        if (Selected(explicitOutputs, i) && rawName.StartsWith("xmlconf/xmltest/", StringComparison.Ordinal))
                        {
                            Assert.Empty(required);
                            outputCohorts.Add((original.Attributes["SECTIONS"].StartsWith("2.", StringComparison.Ordinal), original.Id, expected));
                        }
                    }
                    else fixture = JsonSerializer.SerializeToElement(new { Profile = target, original.Id, Original = input, RequiredCompanions = required });
                    if (pinOverrides is not null && pinOverrides.TryGetValue(original.Id, out var pin) || ExplicitPins.TryGetValue(original.Id, out pin))
                        CheckFixturePin(fixture, original, pin, fixtureOutputs);
                    fixtures.Add(fixture); fixtureCount++;
                }
                string? sha = row.GetProperty("InputSha256").GetString();
                if (sha is null) { Assert.DoesNotContain(Get(row, "Status"), new[] { "pass", "fail" }, StringComparer.Ordinal); continue; }
                var actual = Identity(name); Assert.True(string.Equals(actual.Sha256, sha, StringComparison.Ordinal), "input does not match exact archive/snapshot member: " + original.Id);
                Assert.True(members.TryGetValue(name, out var supplied), $"Missing same named snapshot member: {name}");
                Equal(JsonSerializer.SerializeToElement(actual), supplied);
                verified.Add(new(i + 1, original.Id, rawName, actual.Member, actual.Bytes, actual.Sha256));
            }
            Assert.Equal(string.Equals(target, "XML10-ed5", StringComparison.Ordinal) ? 1126 : 5, fixtureCount);
            profiles.Add(new { Id = target, Bindings = verified });
        }
        Assert.Equal(1131, fixtures.Count);
        var staticSource = new Dictionary<string, object?>(StringComparer.Ordinal) { ["Claim"] = FixtureScope, ["Fixtures"] = fixtures };
        if (fixtureOutputs)
        {
            staticSource["HistoricalOutputScope"] = OutputScope;
            Assert.Equal(277, fixtures.Count(f => f.GetProperty("HistoricalOutput").ValueKind != JsonValueKind.Null));
            foreach (var (chapter2, total, selected, bytes, sha) in new[]
            {
                (true, 100, 34, 726, "a736460469a25333f8dd88b61a0619b17abed92ac701e96ee7b69ccf5da55ece"),
                (false, 120, 62, 1523, "896db8a5f0e2e3045c05fcb75023b7c52a571392f61e6fdfdbf558b3ebaa369f")
            })
            {
                var cohort = outputCohorts.Where(c => c.Chapter2 == chapter2).ToArray(); Assert.Equal(total, cohort.Length);
                var outputs = cohort.Where(c => c.Output is not null).OrderBy(c => c.Id, StringComparer.Ordinal).ToArray();
                Assert.Equal(selected, outputs.Length); Assert.Equal(bytes, outputs.Sum(p => p.Output!.Bytes));
                Assert.Equal(sha, CanonicalHash(JsonSerializer.SerializeToElement(outputs.Select(p => new object[] { p.Id, p.Output!.Member, p.Output.Bytes, p.Output.Sha256 }))));
            }
        }
        Assert.Equal(fixtureOutputs ? "fc76c12b2c3d527dc399b22eea6d72a944c274da929759befb2b939d06e52be2" : "22f1354445665d4a7415ae374897a9ed2dc6f06fe9c1edbe61fb4bc12dfdda1f",
            CanonicalHash(JsonSerializer.SerializeToElement(staticSource)));
        var report = new Dictionary<string, object?>(StringComparer.Ordinal)
        { ["ArchiveSha256"] = CanonicalCorpusAudit.ArchiveHash, ["ArchiveBytes"] = 1574648,
            ["Scope"] = BindingScope, ["Profiles"] = profiles, ["StaticFixtureSourceVerification"] = staticSource };
        if (verifySnapshot) { report["SelectedSnapshot"] = snapshot; report["SelectedSnapshotBinding"] = SnapshotScope; }
        return JsonSerializer.SerializeToElement(report);
    }

    private static void CheckFixturePin(JsonElement fixture, CanonicalCorpusAudit.Original original, JsonElement pin, bool fixtureOutputs)
    {
        var source = fixture.GetProperty("Original"); Equal(pin.GetProperty("Member"), source.GetProperty("Member"));
        Equal(pin.GetProperty("Sha256"), source.GetProperty("Sha256"));
        Equal(pin.GetProperty("RequiredCompanions"), fixture.GetProperty("RequiredCompanions"));
        if (!fixtureOutputs) return;
        var effective = new Dictionary<string, JsonElement>(StringComparer.Ordinal) { ["ENTITIES"] = JsonSerializer.SerializeToElement("none"), ["RECOMMENDATION"] = JsonSerializer.SerializeToElement("XML1.0"), ["NAMESPACE"] = JsonSerializer.SerializeToElement("yes") };
        foreach (var property in pin.GetProperty("CatalogAttributes").EnumerateObject()) effective[property.Name] = property.Value;
        Equal(JsonSerializer.SerializeToElement(original.Attributes), JsonSerializer.SerializeToElement(effective));
        if (pin.TryGetProperty("HistoricalOutput", out var expected)) Equal(expected, fixture.GetProperty("HistoricalOutput"));
    }

    internal static JsonElement[] CheckActual(JsonElement matrix, CanonicalCorpusAudit.Original[] originals, MatrixArchiveVerification archive,
        JsonElement overlay, string directory, bool inventory, JsonElement? firstBinding = null)
    {
        var bindings = new List<JsonElement>();
        foreach (bool outputs in new[] { false, true })
        {
            var report = !outputs && firstBinding is { } first ? first : Bind(matrix, originals, archive, overlay, fixtureOutputs: outputs, verifySnapshot: true);
            string expected = (inventory, outputs) switch
            {
                (false, false) => "f2704f41a7e67e49741a3135484898884c34fa9ea32c0195d62146209c42c385",
                (false, true) => "45927dab077b4a9af3b317f2877fc347b00ae84096a91fe31218db7fde2f4724",
                (true, false) => "2ed1932419076921812e023bab1160aa9e7d5628c95e5e6e587308bd85e64456",
                (true, true) => "2df6c55eac56db4ff337e9b349141299f849b73fa43d54e61a5d3a4f4c2db807"
            };
            using (var file = new FileStream(Path.Combine(directory, outputs ? "rule-archive-binding-outputs.json" : "rule-archive-binding.json"), FileMode.CreateNew)) JsonSerializer.Serialize(file, report);
            Assert.Equal(expected, CanonicalHash(report)); bindings.Add(report);
            if (!inventory && !outputs)
            {
                // A hash still present in an unrelated report record must not
                // substitute for the same named snapshot member. Refusal must
                // occur even when complete snapshot verification is disabled.
                string name = Get(report.GetProperty("Profiles")[0].GetProperty("Bindings")[0], "Member");
                var members = matrix.GetProperty("Provenance").GetProperty("SelectedSnapshot").GetProperty("Members").EnumerateArray().Select(m => string.Equals(Get(m, "Member"), name, StringComparison.Ordinal) ? JsonSerializer.SerializeToElement(new { Member = "xmlconf/ordinary-report-substitution", Bytes = m.GetProperty("Bytes"), Sha256 = m.GetProperty("Sha256") }) : m);
                var altered = JsonSerializer.SerializeToElement(new { AppliedOverlay = overlay, Provenance = new { SelectedSnapshot = new { Members = members } }, Rows = matrix.GetProperty("Rows") });
                Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Bind(altered, originals, archive, overlay, fixtureOutputs: false, verifySnapshot: false));
            }
        }
        return bindings.ToArray();
    }
}

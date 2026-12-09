using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;
using Xunit.Abstractions;
using XmlConformance;
using static SystemTextXml.Tests.CorpusEditionAuditTests;
using static SystemTextXml.Tests.ProductionDtdCorpusAudit;
using static SystemTextXml.Tests.RuleIndexCoverageAudit;
using static SystemTextXml.Tests.RuleIndexOriginalCorpusTests;

namespace SystemTextXml.Tests;

// Reviewed source relevance, never an execution or validity verdict. Reuse the
// separately authenticated original identities, ordered rule graph and fixture
// companion inventory; the new data supplies only non-derivable source details.
internal static class RuleIndexCuratedAudit
{
    internal sealed record Pin(string Id, string Profile, string Sha256, Dictionary<string, string>? Attributes, bool Named, Rule[] Links, JsonElement[] Evidence);
    private const string EvidenceKind = "curated-fixture-level-not-original-exact-SECTIONS";
    private const string SyntaxClaim = "Reviewed fixture relevance only; not general rule conformance or an execution verdict.";

    internal static Dictionary<string, Pin> Load(CanonicalCorpusAudit.Original[] originals, MatrixArchiveVerification archive, OriginalIdentity[] identities, LinkRow[] graph)
    {
        byte[] raw = ReadBounded(Path.Combine(CorpusRepository.Root, "tools/XmlConformance/rules/original-curated-details.json"), 4 * 1024 * 1024);
        Assert.Equal("cfee299f1a35831987ed952bc17c1515d2e2cfa456ce8caa2bd84bf2eff598c7", Hash(raw));
        using var doc = ReadReportBytes(raw); Expect(doc.RootElement, "Schema", "stx-original-curated-details-v1");
        var details = doc.RootElement.GetProperty("Cases"); Assert.Equal(1592, details.EnumerateObject().Count());
        byte[] fixtureRaw = ReadBounded(Path.Combine(CorpusRepository.Root, "tools/XmlConformance/rules/original-fixture-members.json"), 1048576);
        Assert.Equal("37bcc3de4a7d2a21f88350938da519a94e5f6e637963b63b83defa3e76d75bd5", Hash(fixtureRaw));
        using var fixtures = ReadReportBytes(fixtureRaw); var masks = fixtures.RootElement.GetProperty("Profiles").EnumerateObject().ToDictionary(p => p.Name, p => Convert.FromBase64String(p.Value.GetString()!), StringComparer.Ordinal);
        var companions = fixtures.RootElement.GetProperty("CompanionMembers"); var originalById = originals.Select((o, i) => (o, i)).ToDictionary(p => p.o.Id, StringComparer.Ordinal);
        var byId = identities.ToDictionary(p => p.Id, StringComparer.Ordinal); var pins = new Dictionary<string, Pin>(StringComparer.Ordinal);
        var companionCache = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        JsonElement Companion(string member)
        {
            if (!companionCache.TryGetValue(member, out var identity))
            {
                byte[] bytes = ReadMember(archive, member); identity = JsonSerializer.SerializeToElement(new { Member = member, Sha256 = Hash(bytes), Bytes = bytes.Length }); companionCache.Add(member, identity);
            }
            return identity;
        }
        foreach (var row in graph)
        {
            var detail = details.GetProperty(row.Id); var links = detail.GetProperty("Links").EnumerateArray().ToArray(); Assert.Equal(row.Links.Length, links.Length);
            if (string.Equals(row.Source, "transport", StringComparison.Ordinal))
            {
                var original = originalById[row.Id].o; string member = FourthMatrixAudit.Member(original); string sha = Hash(ReadMember(archive, member));
                var link = Assert.Single(row.Links); var source = Assert.Single(links); Fields(source, "Rationale");
                var evidence = JsonSerializer.SerializeToElement(new { EvidenceKind, Profile = row.Profile, link.Kind, link.Key, PinnedInputSha256 = sha, InputHashMatched = false, Rationale = Get(source, "Rationale"), SourceTest = "tests/System.Text.Xml.Tests/CorpusTransportAgreementTests.cs", Claim = SyntaxClaim });
                pins.Add(row.Id, new(row.Id, row.Profile, sha, null, false, row.Links, [evidence])); continue;
            }
            var pin = byId[row.Id]; var attrs = new Dictionary<string, string>(pin.CatalogAttributes, StringComparer.Ordinal);
            foreach (var value in detail.GetProperty("OmittedDefaults").EnumerateArray()) { string key = value.GetString()!; Assert.Contains(key, new[] { "ENTITIES", "NAMESPACE", "RECOMMENDATION" }, StringComparer.Ordinal); Assert.True(attrs.Remove(key)); }
            int ordinal = originalById[row.Id].i; var mask = masks[row.Profile]; bool hasCompanions = (mask[ordinal / 8] & (1 << (ordinal % 8))) != 0;
            JsonElement[]? required = hasCompanions ? companions.TryGetProperty(row.Id, out var names) ? names.EnumerateArray().Select(v => Companion(v.GetString()!)).ToArray() : [] : null;
            var evidenceRows = row.Links.Select((link, i) =>
            {
                var source = links[i]; string kind = link.Kind; bool validation = source.TryGetProperty("RequiresValidation", out var flag);
                if (validation) { Assert.Equal("production", kind); Assert.True(flag.GetBoolean()); }
                var fields = new Dictionary<string, object?>(StringComparer.Ordinal)
                { ["EvidenceKind"] = EvidenceKind, ["Profile"] = row.Profile, ["Member"] = pin.Member, ["Catalog"] = pin.Catalog, ["CatalogAttributes"] = attrs,
                    ["Kind"] = kind, ["Key"] = link.Key, ["Expectation"] = Get(source, "Expectation"), ["Rationale"] = Get(source, "Rationale"), ["PinnedInputSha256"] = pin.Sha256, ["InputHashMatched"] = false };
                if (required is not null) fields.Add("RequiredCompanions", required);
                if (detail.TryGetProperty("RecommendationLinks", out var recommendations)) fields.Add("RecommendationLinks", recommendations);
                if (!string.Equals(kind, "production", StringComparison.Ordinal) || validation) fields.Add("RequiresValidation", string.Equals(kind, "VC", StringComparison.Ordinal) || validation);
                fields.Add("Claim", string.Equals(kind, "production", StringComparison.Ordinal) ? validation ? string.Equals(row.Profile, "NS10-ed3", StringComparison.Ordinal) ? "Reviewed fixture relevance only; nonvalidating observations cannot prove namespace validity." : "Reviewed fixture relevance only; nonvalidating observations cannot prove validity." : SyntaxClaim : "Reviewed fixture relevance only; nonvalidating observations do not prove validity expectations.");
                return JsonSerializer.SerializeToElement(fields);
            }).ToArray();
            pins.Add(row.Id, new(row.Id, row.Profile, pin.Sha256, attrs, detail.GetProperty("Named").GetBoolean(), row.Links, evidenceRows));
        }
        Assert.Equal(1592, pins.Count); Assert.Equal(176, pins.Values.Count(p => p.Named)); Assert.Equal(5, pins.Values.Count(p => p.Attributes is null));
        Assert.Equal(1131, pins.Values.Count(p => p.Evidence[0].TryGetProperty("RequiredCompanions", out _))); Assert.Equal(97, pins.Values.Count(p => p.Evidence[0].TryGetProperty("RecommendationLinks", out _)));
        return pins;
    }

    internal static JsonElement[] Project(IReadOnlyDictionary<string, Pin> pins, JsonElement observation, string target, IReadOnlySet<Rule> rules)
    {
        if (!pins.TryGetValue(Get(observation, "Id"), out var pin) || !string.Equals(pin.Profile, target, StringComparison.Ordinal)) return [];
        string? sha = observation.GetProperty("InputSha256").GetString(); Assert.True(sha is null || string.Equals(sha, pin.Sha256, StringComparison.Ordinal), "curated fixture input hash mismatch: " + pin.Id);
        if (pin.Attributes is { } attributes)
        {
            var supplied = observation.GetProperty("Attributes");
            foreach (var (key, value) in attributes) Assert.True(supplied.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && string.Equals(v.GetString(), value, StringComparison.Ordinal), "curated fixture catalog metadata mismatch: " + pin.Id);
        }
        Assert.True(pin.Links.Distinct().Count() == pin.Links.Length, "duplicate curated fixture rule");
        Assert.All(pin.Links, link => Assert.True(rules.Contains(link), "curated fixture rule missing"));
        if (sha is null) return pin.Evidence;
        return pin.Evidence.Select(e =>
        {
            var fields = e.EnumerateObject().ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal); fields["InputHashMatched"] = JsonSerializer.SerializeToElement(true); return JsonSerializer.SerializeToElement(fields);
        }).ToArray();
    }

    internal static void CheckSource(CanonicalCorpusAudit.Original[] originals, MatrixArchiveVerification archive, OriginalIdentity[] identities, string directory, ITestOutputHelper output)
    {
        var (_, _, graph) = LoadLinks(originals); var pins = Load(originals, archive, identities, graph);
        var rows = graph.Select(row =>
        {
            var pin = pins[row.Id]; var rules = pin.Links.ToHashSet();
            var observation = JsonSerializer.SerializeToElement(new { pin.Id, Attributes = pin.Attributes, InputSha256 = (string?)null, Status = "not-run" });
            return new { pin.Id, pin.Profile, Evidence = Project(pins, observation, pin.Profile, rules) };
        }).ToArray();
        Assert.Equal(2494, rows.Sum(r => r.Evidence.Length)); Assert.All(rows.SelectMany(r => r.Evidence), e => Expect(e, "InputHashMatched", false));
        var projection = JsonSerializer.SerializeToElement(rows);
        // Canonical UTF-8 (non-ASCII source rationale preserved verbatim) digest
        // independently computed from the exact old no-execution projection.
        Assert.Equal("111d64fb7d8498eb6e721d7fcfb62974d339b8c5962ebfd7851041f6927b711c", CanonicalHash(projection));
        RuleIndexCuratedContractTests.CheckControls(pins);
        CheckRecommendations(pins, output);
        using var file = new FileStream(Path.Combine(directory, "full-curated-source-evidence.json"), FileMode.CreateNew); JsonSerializer.Serialize(file, projection);
    }

    private static void CheckRecommendations(IReadOnlyDictionary<string, Pin> pins, ITestOutputHelper output)
    {
        string? root = Environment.GetEnvironmentVariable("STX_XML_TEST_REC_ROOT");
        if (string.IsNullOrEmpty(root)) { output.WriteLine("Full named-rule dated REC byte witness not supplied; source-link metadata only."); return; }
        Assert.True(Path.IsPathFullyQualified(root));
        foreach (var (profile, filename, hash, uri) in new[]
        {
            ("XML10-ed5", "xml.html", "f58a4b9e1e5b8bac13fb55c4e5c7c8c5e2c176aa45ee68e2f1ab2498511927ec", "https://www.w3.org/TR/2008/REC-xml-20081126/"),
            ("NS10-ed3", "ns.html", "b4a649e5fdab9852d68eca21442481599164949bcdee5549f2ec7e38fb3cd3a8", "https://www.w3.org/TR/2009/REC-xml-names-20091208/")
        })
        {
            byte[] bytes = ReadBounded(Path.Combine(root, filename), 64 * 1024 * 1024); Assert.Equal(hash, Hash(bytes)); string text = new UTF8Encoding(false, true).GetString(bytes); string plain = Regex.Replace(text, "<[^>]*>", "", RegexOptions.None, TimeSpan.FromSeconds(1));
            var named = pins.Values.Where(p => p.Named && string.Equals(p.Profile, profile, StringComparison.Ordinal)).ToArray();
            foreach (var link in named.SelectMany(p => p.Links).Distinct())
                if (string.Equals(link.Kind, "production", StringComparison.Ordinal)) Assert.Matches(@"\[\s*" + Regex.Escape(link.Key) + @"\s*\]", plain); else Assert.Contains($"id=\"{link.Key}\"", text, StringComparison.Ordinal);
            foreach (var recommendation in named.SelectMany(p => p.Evidence[0].TryGetProperty("RecommendationLinks", out var field) ? field.EnumerateArray().Select(v => v.GetString()!) : []).Distinct(StringComparer.Ordinal))
            { Assert.StartsWith(uri + "#", recommendation, StringComparison.Ordinal); Assert.Contains($"id=\"{recommendation[(uri.Length + 1)..]}\"", text, StringComparison.Ordinal); }
            output.WriteLine($"Exact dated REC {profile} bytes and all named rule/related recommendation anchors checked for {named.Length} source pins.");
        }
    }
}

using System.Text.Json;
using Xunit;
using XmlConformance;
using static SystemTextXml.Tests.CorpusEditionAuditTests;
using static SystemTextXml.Tests.ProductionDtdCorpusAudit;

namespace SystemTextXml.Tests;

// Static source coverage only, not the rule-index CLI or a parser outcome.
// Compact link graph from the old reviewed source tables; independent full
// projected report fingerprint from the old synthetic no-execution index.
internal static class RuleIndexCoverageAudit
{
    internal sealed record Rule(string Kind, string Key);
    internal sealed record LinkRow(string Id, string Profile, string Source, Rule[] Links);
    private sealed record Evidence(string Kind, string Key, string PinnedInputSha256, bool InputHashMatched);
    private sealed record Observation(string Status, string ExecutionStatus, string? InputSha256);
    private sealed record Case(string Id, Observation Observation, Evidence[] CuratedFixtureEvidence);

    internal static (string[] Targets, Rule[][] Rules, LinkRow[] Links) LoadLinks(CanonicalCorpusAudit.Original[] originals)
    {
        byte[] raw = ReadBounded(Path.Combine(CorpusRepository.Root, "tools/XmlConformance/rules/original-rule-links.json"), 1048576);
        Assert.Equal("3a0b835cda9188d0b5cc37ba301a0f06131afb247f6c8cc8dd33fd0eb9dafd41", Hash(raw));
        using var metadata = JsonDocument.Parse(raw); var root = metadata.RootElement;
        string[] targets = root.GetProperty("Targets").EnumerateArray().Select(v => v.GetString()!).ToArray(); Assert.Equal(new[] { "XML10-ed5", "NS10-ed3" }, targets);
        Rule[][] rules = root.GetProperty("Rules").EnumerateArray().Select(profile => profile.EnumerateArray().Select(v => new Rule(v[0].GetString()!, v[1].GetString()!)).ToArray()).ToArray();
        Assert.Equal(new[] { 116, 9 }, rules.Select(r => r.Length));
        var links = root.GetProperty("Cases").EnumerateArray().Select(row =>
        {
            Assert.Equal(4, row.GetArrayLength()); int ordinal = row[0].GetInt32(), target = row[1].GetInt32();
            Assert.InRange(ordinal, 0, originals.Length - 1); Assert.InRange(target, 0, targets.Length - 1);
            return new LinkRow(originals[ordinal].Id, targets[target], row[2].GetBoolean() ? "transport" : "curated", row[3].EnumerateArray().Select(i => rules[target][i.GetInt32()]).ToArray());
        }).ToArray();
        Assert.Equal(1592, links.Length); Assert.Equal(1592, links.Select(r => r.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(2494, links.Sum(r => r.Links.Length)); Assert.All(links, r => Assert.Equal(r.Links.Length, r.Links.Distinct().Count()));
        Assert.Equal("b549eadb3b77865837cdb62cff1c5d2dfade5e47cdb9ed226a158efbe3e4311a", CanonicalHash(JsonSerializer.SerializeToElement(links.Select(r => new { r.Id, r.Profile, r.Source, Links = r.Links.Select(l => new[] { l.Kind, l.Key }) }))));
        return (targets, rules, links);
    }

    internal static void Check(CanonicalCorpusAudit.Original[] originals, MatrixArchiveVerification archive,
        IReadOnlyDictionary<string, string> curatedHashes, string directory)
    {
        var (targets, rules, links) = LoadLinks(originals);
        var byId = links.ToDictionary(r => r.Id, StringComparer.Ordinal);
        var mandatory = targets.ToDictionary(t => t, _ => new HashSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);
        foreach (var o in originals)
        {
            var a = o.Attributes; bool ns = a["RECOMMENDATION"].StartsWith("NS", StringComparison.Ordinal);
            static string[] Parts(string value) => value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (ns) { if (string.Equals(a["RECOMMENDATION"], "NS1.1", StringComparison.Ordinal)) continue; }
            else
            {
                if (a.ContainsKey("EDITION") && !a.ContainsKey("VERSION") || a.TryGetValue("VERSION", out var version) && !Parts(version).Contains("1.0", StringComparer.Ordinal)) continue;
                if (a.TryGetValue("EDITION", out var edition) && !Parts(edition).Contains("5", StringComparer.Ordinal)) continue;
            }
            if (string.Equals(a["NAMESPACE"], "no", StringComparison.Ordinal) || !string.Equals(a["ENTITIES"], "none", StringComparison.Ordinal) || string.Equals(a["TYPE"], "error", StringComparison.Ordinal)) continue;
            mandatory[ns ? targets[1] : targets[0]].Add(o.Id);
        }
        Assert.Equal(1670, mandatory[targets[0]].Count); Assert.Equal(48, mandatory[targets[1]].Count);
        byte[] namesRaw = ReadBounded(Path.Combine(CorpusRepository.Root, "tools/XmlConformance/overlays/candidate-name-corpus-pins.json"), 4194304);
        Assert.Equal("9285c904addeaf708a3c595d39dd54458b67768815ca4f676176d422bec0000c", Hash(namesRaw));
        using var namesDocument = JsonDocument.Parse(namesRaw); var names = namesDocument.RootElement.GetProperty("Cases").EnumerateArray().ToArray();
        var nameIds = names.Select(p => Get(p, "Id")).ToHashSet(StringComparer.Ordinal); Assert.Equal(313, names.Length); Assert.Equal(313, nameIds.Count);
        foreach (var name in names) Assert.Equal(Get(name, "Sha256"), MemberHash(archive, "xmlconf/" + Get(name, "Path")));
        var curatedXml = mandatory[targets[0]].Where(i => byId.TryGetValue(i, out var row) && string.Equals(row.Source, "curated", StringComparison.Ordinal) && string.Equals(row.Profile, targets[0], StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);
        var transport = mandatory[targets[0]].Where(i => byId.TryGetValue(i, out var row) && string.Equals(row.Source, "transport", StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(1352, curatedXml.Count); Assert.Equal(5, transport.Count);
        Assert.False(curatedXml.Overlaps(nameIds) || transport.Overlaps(nameIds) || transport.Overlaps(curatedXml));
        Assert.True(mandatory[targets[0]].SetEquals(curatedXml.Concat(transport).Concat(nameIds)));
        Assert.True(mandatory[targets[1]].SetEquals(mandatory[targets[1]].Where(i => byId.TryGetValue(i, out var row) && string.Equals(row.Source, "curated", StringComparison.Ordinal) && string.Equals(row.Profile, targets[1], StringComparison.Ordinal))));
        // Actual source digest from the independent archive-pin audit, not a
        // runtime observation. Transport-only sources bind exact original bytes.
        var hashes = new Dictionary<string, string>(curatedHashes, StringComparer.Ordinal);
        foreach (var row in links.Where(r => string.Equals(r.Source, "transport", StringComparison.Ordinal)))
        {
            var original = Assert.Single(originals, o => string.Equals(o.Id, row.Id, StringComparison.Ordinal)); string member = original.InputMember!;
            if (string.Equals(row.Id, "hst-lhs-007", StringComparison.Ordinal)) { Assert.Equal("xmlconf/eduni/namespaces/misc/007.xml", member); member = "xmlconf/eduni/misc/007.xml"; }
            hashes.Add(row.Id, MemberHash(archive, member));
        }
        Assert.Equal(1592, hashes.Count);
        // The former test builds a synthetic no-execution inventory. Preserve
        // those observation fields exactly; no provenance assertion is promoted.
        var input = JsonSerializer.SerializeToElement(new { Profiles = targets.Select(target => new { Id = target, Cases = originals.Select(o => new { o.Id, Observation = new Observation("not-run", "not-run", null) }) }) });
        var projections = new List<object>();
        for (int i = 0; i < targets.Length; i++)
        {
            string target = targets[i]; var source = input.GetProperty("Profiles")[i].GetProperty("Cases").EnumerateArray().ToArray(); Assert.Equal(2585, source.Length);
            var cases = source.Select((c, ordinal) =>
            {
                string id = Get(c, "Id"); Assert.Equal(originals[ordinal].Id, id);
                var observation = c.GetProperty("Observation").Deserialize<Observation>()!;
                Assert.Equal("not-run", observation.Status); Assert.Equal("not-run", observation.ExecutionStatus); Assert.Null(observation.InputSha256);
                Evidence[] evidence = byId.TryGetValue(id, out var row) && string.Equals(row.Profile, target
, StringComparison.Ordinal) ? row.Links.Select(l => new Evidence(l.Kind, l.Key, hashes[id], string.Equals(observation.InputSha256, hashes[id], StringComparison.Ordinal))).ToArray() : [];
                Assert.All(evidence, e => Assert.False(e.InputHashMatched));
                return new Case(id, observation, evidence);
            }).ToArray();
            var reverse = rules[i].Select(r => new { r.Kind, r.Key, CuratedFixtureIds = cases.Where(c => c.CuratedFixtureEvidence.Any(e => string.Equals(e.Kind, r.Kind, StringComparison.Ordinal) && string.Equals(e.Key, r.Key, StringComparison.Ordinal))).Select(c => c.Id).ToArray() }).ToArray();
            // Check each forward link has a corresponding reverse record, and
            // each reverse identity has the corresponding forward link. The
            // independent complete projection pin below also fixes the order.
            foreach (var c in cases)
            foreach (var e in c.CuratedFixtureEvidence)
                Assert.Contains(c.Id, Assert.Single(reverse, r => string.Equals(r.Kind, e.Kind, StringComparison.Ordinal) && string.Equals(r.Key, e.Key, StringComparison.Ordinal)).CuratedFixtureIds, StringComparer.Ordinal);
            int withEvidence = cases.Count(c => c.CuratedFixtureEvidence.Length != 0); Assert.Equal(i == 0 ? 1541 : 51, withEvidence);
            Assert.Equal(i == 0 ? 2443 : 51, cases.Sum(c => c.CuratedFixtureEvidence.Length));
            var summary = RuleIndexMetadataAudit.EvidenceSummary(JsonSerializer.SerializeToElement(new { Cases = cases, Rules = reverse }));
            if (i == 1)
            {
                var reserved = Assert.Single(reverse, r => string.Equals(r.Kind, "NSC", StringComparison.Ordinal) && string.Equals(r.Key, "xmlReserved", StringComparison.Ordinal));
                foreach (string id in new[] { "rmt-ns10-027", "rmt-ns10-029", "rmt-ns10-034", "ht-ns10-047", "ht-ns10-048" }) Assert.Contains(id, reserved.CuratedFixtureIds, StringComparer.Ordinal);
            }
            projections.Add(new { Id = target, Cases = cases, Rules = reverse, Summary = summary });
        }
        var projection = JsonSerializer.SerializeToElement(new { Profiles = projections });
        Assert.Equal("4eafe41f189b953c6f4eb5790bcb14403a220b20c3b80733a83e70636d4e941a", CanonicalHash(projection));
        using var file = new FileStream(Path.Combine(directory, "source-coverage-projection.json"), FileMode.CreateNew); JsonSerializer.Serialize(file, projection);
    }

    private static string MemberHash(MatrixArchiveVerification archive, string member)
    {
        var entry = archive.GetFile(member); Assert.InRange(entry.Length, 0, 4194304);
        using var stream = entry.Open(); var bytes = new byte[checked((int)entry.Length)]; stream.ReadExactly(bytes); Assert.Equal(-1, stream.ReadByte()); return Hash(bytes);
    }
}

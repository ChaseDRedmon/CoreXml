using System.Text.Json;
using XmlConformance;
using static CoreXml.Tests.CorpusEditionAuditTests;
using static CoreXml.Tests.ProductionDtdCorpusAudit;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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
        Hash(raw).ShouldBe("3a0b835cda9188d0b5cc37ba301a0f06131afb247f6c8cc8dd33fd0eb9dafd41");
        using var metadata = JsonDocument.Parse(raw); var root = metadata.RootElement;
        string[] targets = root.GetProperty("Targets").EnumerateArray().Select(v => v.GetString()!).ToArray(); targets.ShouldBe(new[] { "XML10-ed5", "NS10-ed3" });
        Rule[][] rules = root.GetProperty("Rules").EnumerateArray().Select(profile => profile.EnumerateArray().Select(v => new Rule(v[0].GetString()!, v[1].GetString()!)).ToArray()).ToArray();
        rules.Select(r => r.Length).ShouldBe(new[] { 116, 9 });
        var links = root.GetProperty("Cases").EnumerateArray().Select(row =>
        {
            row.GetArrayLength().ShouldBe(4); int ordinal = row[0].GetInt32(), target = row[1].GetInt32();
            ordinal.ShouldBeInRange(0,originals.Length - 1); target.ShouldBeInRange(0,targets.Length - 1);
            return new LinkRow(originals[ordinal].Id, targets[target], row[2].GetBoolean() ? "transport" : "curated", row[3].EnumerateArray().Select(i => rules[target][i.GetInt32()]).ToArray());
        }).ToArray();
        links.Length.ShouldBe(1592); links.Select(r => r.Id).Distinct(StringComparer.Ordinal).Count().ShouldBe(1592);
        links.Sum(r => r.Links.Length).ShouldBe(2494); links.ShouldAllMatch(r => r.Links.Distinct().Count().ShouldBe(r.Links.Length));
        CanonicalHash(JsonSerializer.SerializeToElement(links.Select(r => new { r.Id, r.Profile, r.Source, Links = r.Links.Select(l => new[] { l.Kind, l.Key }) }))).ShouldBe("b549eadb3b77865837cdb62cff1c5d2dfade5e47cdb9ed226a158efbe3e4311a");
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
        mandatory[targets[0]].Count.ShouldBe(1670); mandatory[targets[1]].Count.ShouldBe(48);
        byte[] namesRaw = ReadBounded(Path.Combine(CorpusRepository.Root, "tools/XmlConformance/overlays/candidate-name-corpus-pins.json"), 4194304);
        Hash(namesRaw).ShouldBe("9285c904addeaf708a3c595d39dd54458b67768815ca4f676176d422bec0000c");
        using var namesDocument = JsonDocument.Parse(namesRaw); var names = namesDocument.RootElement.GetProperty("Cases").EnumerateArray().ToArray();
        var nameIds = names.Select(p => Get(p, "Id")).ToHashSet(StringComparer.Ordinal); names.Length.ShouldBe(313); nameIds.Count.ShouldBe(313);
        foreach (var name in names) MemberHash(archive, "xmlconf/" + Get(name, "Path")).ShouldBe(Get(name, "Sha256"));
        var curatedXml = mandatory[targets[0]].Where(i => byId.TryGetValue(i, out var row) && string.Equals(row.Source, "curated", StringComparison.Ordinal) && string.Equals(row.Profile, targets[0], StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);
        var transport = mandatory[targets[0]].Where(i => byId.TryGetValue(i, out var row) && string.Equals(row.Source, "transport", StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);
        curatedXml.Count.ShouldBe(1352); transport.Count.ShouldBe(5);
        (curatedXml.Overlaps(nameIds) || transport.Overlaps(nameIds) || transport.Overlaps(curatedXml)).ShouldBeFalse();
        mandatory[targets[0]].SetEquals(curatedXml.Concat(transport).Concat(nameIds)).ShouldBeTrue();
        mandatory[targets[1]].SetEquals(mandatory[targets[1]].Where(i => byId.TryGetValue(i, out var row) && string.Equals(row.Source, "curated", StringComparison.Ordinal) && string.Equals(row.Profile, targets[1], StringComparison.Ordinal))).ShouldBeTrue();
        // Actual source digest from the independent archive-pin audit, not a
        // runtime observation. Transport-only sources bind exact original bytes.
        var hashes = new Dictionary<string, string>(curatedHashes, StringComparer.Ordinal);
        foreach (var row in links.Where(r => string.Equals(r.Source, "transport", StringComparison.Ordinal)))
        {
            var original = originals.Where(o => string.Equals(o.Id, row.Id, StringComparison.Ordinal)).ShouldHaveSingleItem(); string member = original.InputMember!;
            if (string.Equals(row.Id, "hst-lhs-007", StringComparison.Ordinal)) { member.ShouldBe("xmlconf/eduni/namespaces/misc/007.xml"); member = "xmlconf/eduni/misc/007.xml"; }
            hashes.Add(row.Id, MemberHash(archive, member));
        }
        hashes.Count.ShouldBe(1592);
        // The former test builds a synthetic no-execution inventory. Preserve
        // those observation fields exactly; no provenance assertion is promoted.
        var input = JsonSerializer.SerializeToElement(new { Profiles = targets.Select(target => new { Id = target, Cases = originals.Select(o => new { o.Id, Observation = new Observation("not-run", "not-run", null) }) }) });
        var projections = new List<object>();
        for (int i = 0; i < targets.Length; i++)
        {
            string target = targets[i]; var source = input.GetProperty("Profiles")[i].GetProperty("Cases").EnumerateArray().ToArray(); source.Length.ShouldBe(2585);
            var cases = source.Select((c, ordinal) =>
            {
                string id = Get(c, "Id"); id.ShouldBe(originals[ordinal].Id);
                var observation = c.GetProperty("Observation").Deserialize<Observation>()!;
                observation.Status.ShouldBe("not-run"); observation.ExecutionStatus.ShouldBe("not-run"); observation.InputSha256.ShouldBeNull();
                Evidence[] evidence = byId.TryGetValue(id, out var row) && string.Equals(row.Profile, target
, StringComparison.Ordinal) ? row.Links.Select(l => new Evidence(l.Kind, l.Key, hashes[id], string.Equals(observation.InputSha256, hashes[id], StringComparison.Ordinal))).ToArray() : [];
                evidence.ShouldAllMatch(e => e.InputHashMatched.ShouldBeFalse());
                return new Case(id, observation, evidence);
            }).ToArray();
            var reverse = rules[i].Select(r => new { r.Kind, r.Key, CuratedFixtureIds = cases.Where(c => c.CuratedFixtureEvidence.Any(e => string.Equals(e.Kind, r.Kind, StringComparison.Ordinal) && string.Equals(e.Key, r.Key, StringComparison.Ordinal))).Select(c => c.Id).ToArray() }).ToArray();
            // Check each forward link has a corresponding reverse record, and
            // each reverse identity has the corresponding forward link. The
            // independent complete projection pin below also fixes the order.
            foreach (var c in cases)
            foreach (var e in c.CuratedFixtureEvidence)
                reverse.Where(r => string.Equals(r.Kind, e.Kind, StringComparison.Ordinal) && string.Equals(r.Key, e.Key, StringComparison.Ordinal)).ShouldHaveSingleItem().CuratedFixtureIds.Contains(c.Id, StringComparer.Ordinal).ShouldBeTrue();
            int withEvidence = cases.Count(c => c.CuratedFixtureEvidence.Length != 0); withEvidence.ShouldBe(i == 0 ? 1541 : 51);
            cases.Sum(c => c.CuratedFixtureEvidence.Length).ShouldBe(i == 0 ? 2443 : 51);
            var summary = RuleIndexMetadataAudit.EvidenceSummary(JsonSerializer.SerializeToElement(new { Cases = cases, Rules = reverse }));
            if (i == 1)
            {
                var reserved = reverse.Where(r => string.Equals(r.Kind, "NSC", StringComparison.Ordinal) && string.Equals(r.Key, "xmlReserved", StringComparison.Ordinal)).ShouldHaveSingleItem();
                foreach (string id in new[] { "rmt-ns10-027", "rmt-ns10-029", "rmt-ns10-034", "ht-ns10-047", "ht-ns10-048" }) reserved.CuratedFixtureIds.Contains(id, StringComparer.Ordinal).ShouldBeTrue();
            }
            projections.Add(new { Id = target, Cases = cases, Rules = reverse, Summary = summary });
        }
        var projection = JsonSerializer.SerializeToElement(new { Profiles = projections });
        CanonicalHash(projection).ShouldBe("4eafe41f189b953c6f4eb5790bcb14403a220b20c3b80733a83e70636d4e941a");
        using var file = new FileStream(Path.Combine(directory, "source-coverage-projection.json"), FileMode.CreateNew); JsonSerializer.Serialize(file, projection);
    }

    private static string MemberHash(MatrixArchiveVerification archive, string member)
    {
        var entry = archive.GetFile(member); entry.Length.ShouldBeInRange(0,4194304);
        using var stream = entry.Open(); var bytes = new byte[checked((int)entry.Length)]; stream.ReadExactly(bytes); stream.ReadByte().ShouldBe(-1); return Hash(bytes);
    }
}

using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;
using Xunit.Abstractions;
using XmlConformance;
using static SystemTextXml.Tests.ProductionDtdCorpusAudit;

namespace SystemTextXml.Tests;

// Independent compact projections of the former Python curated-source oracle.
// These are metadata fingerprints, not normative verdicts or parser execution.
public sealed class RuleIndexOriginalCorpusTests(ITestOutputHelper output)
{
    // Bit i is membership of the original ordered catalog's i-th TEST in
    // CURATED_PRODUCTIONS | CURATED_NAMED, independently extracted from the
    // retained old source tables. Avoid duplicating 1,587 full pin rows.
    private const string CuratedMask = "///////////////////////n///////+P/7f//////////7///f//4PIA3b/HwAc8Pjr//////////9//+d+3P///+cj/P+Hvvn//////////////////+f/////f/7///////////8f8P/////3//////////////////////////////v//////////////////////////////////////////////wAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAMAAYgP///////////////////////w8AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA8P6fny0AAAAAAACA//////9/gP//H+X/////////gwIAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA4L8B";
    private static readonly string[] CatalogMembers =
    [
        "xmlconf/eduni/errata-2e/errata2e.xml", "xmlconf/eduni/errata-3e/errata3e.xml", "xmlconf/eduni/errata-4e/errata4e.xml", "xmlconf/eduni/misc/ht-bh.xml",
        "xmlconf/eduni/namespaces/1.0/rmt-ns10.xml", "xmlconf/eduni/namespaces/errata-1e/errata1e.xml", "xmlconf/ibm/ibm_oasis_invalid.xml", "xmlconf/ibm/ibm_oasis_not-wf.xml",
        "xmlconf/ibm/ibm_oasis_valid.xml", "xmlconf/oasis/oasis.xml", "xmlconf/sun/sun-error.xml", "xmlconf/sun/sun-invalid.xml", "xmlconf/sun/sun-not-wf.xml", "xmlconf/sun/sun-valid.xml", "xmlconf/xmltest/xmltest.xml"
    ];
    private sealed record RawEntry(string Catalog, Dictionary<string, string> Attributes);
    internal sealed record OriginalIdentity(string Id, string Member, string Catalog, string Sha256, Dictionary<string, string> CatalogAttributes);

    [CorpusFact, Trait("Category", "Corpus")]
    public void Curated_original_members_and_raw_catalog_attributes_match_the_independent_pin_inventory()
    {
        using var archive = Open();
        string manifest = Path.Combine(CorpusRepository.CorpusRoot, "xmlconf.xml");
        var (originals, _) = CanonicalCorpusAudit.BindCatalog(manifest, archive);
        var rows = LoadOriginalIdentities(originals, archive);
        string directory = Path.Combine(CorpusRepository.ReportRoot, $"rule-original-pins-{Guid.NewGuid():N}"); Directory.CreateDirectory(directory);
        using (var file = new FileStream(Path.Combine(directory, "curated-original-identities.json"), FileMode.CreateNew)) JsonSerializer.Serialize(file, rows);
        RuleIndexCoverageAudit.Check(originals, archive, rows.ToDictionary(r => r.Id, r => r.Sha256, StringComparer.Ordinal), directory);
        RuleIndexCuratedAudit.CheckSource(originals, archive, rows, directory, output);
        output.WriteLine($"1,587 independently pinned original identities and raw catalog attributes; full reviewed source-coverage projection (no runtime credit): {directory}");
    }

    internal static OriginalIdentity[] LoadOriginalIdentities(CanonicalCorpusAudit.Original[] originals, MatrixArchiveVerification archive)
    {
        // Existing rule-index's ordered ID/effective-attribute tuple identity.
        Assert.Equal("453325fe5af7eb5bc53498a75b1c7d77655cf22bccfd2455196f73ecbd7fdf77",
            CanonicalHash(JsonSerializer.SerializeToElement(originals.Select(r => new object[] { r.Id, r.Attributes }))));
        byte[] mask = Convert.FromBase64String(CuratedMask); Assert.Equal((2585 + 7) / 8, mask.Length);
        Assert.Equal("6ad4be48dab31b558079816fd0bddb636313112f5f83de6c82bd9bdb0c83274c", Hash(mask));
        var rawEntries = ReadRawEntries(archive, CatalogMembers);
        var selected = originals.Where((_, i) => (mask[i / 8] & (1 << (i % 8))) != 0).OrderBy(r => r.Id, StringComparer.Ordinal).ToArray();
        Assert.Equal(1587, selected.Length);
        var rows = selected.Select(r =>
        {
            var entry = Assert.Single(rawEntries[r.Id]);
            string member = r.InputMember!;
            const string originalMisc = "xmlconf/eduni/namespaces/misc/";
            // Only the approved nine-case catalog correction; the old table
            // contains eight of those identities. Original metadata is retained.
            if (member.StartsWith(originalMisc, StringComparison.Ordinal))
            {
                Assert.Contains(r.Id, new[] { "hst-bh-001", "hst-bh-002", "hst-bh-003", "hst-bh-004", "hst-bh-005", "hst-bh-006", "hst-lhs-007", "hst-lhs-008", "hst-lhs-009" }, StringComparer.Ordinal);
                member = "xmlconf/eduni/misc/" + member[originalMisc.Length..];
            }
            var attributes = new Dictionary<string, string>(StringComparer.Ordinal) { ["ENTITIES"] = "none", ["RECOMMENDATION"] = "XML1.0", ["NAMESPACE"] = "yes" };
            foreach (var (name, value) in entry.Attributes) attributes[name] = value;
            return new OriginalIdentity(r.Id, member, entry.Catalog, Hash(ReadMember(archive, member)), attributes);
        }).ToArray();
        Assert.Equal("fd4366ba01482f6dbd07b988717b7213b00399c8883f0d3808410358e602bdde", CanonicalHash(JsonSerializer.SerializeToElement(rows)));
        return rows;
    }

    [CorpusFact, Trait("Category", "Corpus")]
    public void Validity_control_original_bytes_and_raw_catalog_entries_preserve_independent_oracle()
    {
        using var archive = Open();
        var fixtures = new (string Id, string Hash)[]
        {
            ("id04", "dd0762f3dfc0be4c98368cdd5a5b3ad00b8bbfafe75ebd3238f9bdac9247527d"),
            ("id05", "64fd94120f0f5a1551a6f06ea2bcfdde543c2dcc35ef7383b04e93d5fc36165a"),
            ("id08", "3ab56a1a41817eda6dc7cd277b6c5961a1b46efb23e02281dae4ea1f6d81301a"),
            ("id09", "dda7506ded4bb02835af6d8ea62a2536dda271f9af9212d3024f6b7f0a4f1c8f"),
            ("ibm-invalid-P60-ibm60i02.xml", "b97e39541df86a9492bf34816b889dd597549f630f6d860540f6e0a19adb8cb9")
        };
        var raw = ReadRawEntries(archive, ["xmlconf/sun/sun-invalid.xml", "xmlconf/ibm/ibm_oasis_invalid.xml"]);
        foreach (var (id, hash) in fixtures)
        {
            bool ibm = id.StartsWith("ibm-", StringComparison.Ordinal);
            // These literal raw TEST attributes are independent of DTD default
            // expansion (id09 omits its defaults in the actual catalog entry).
            var expected = new Dictionary<string, string>(StringComparer.Ordinal) { ["ID"] = id, ["TYPE"] = "invalid" };
            expected["URI"] = ibm ? "invalid/P60/ibm60i02.xml" : $"invalid/{id}.xml";
            expected["SECTIONS"] = ibm ? "3.3.2" : "3.3.1";
            if (ibm) { expected["ENTITIES"] = "none"; expected["OUTPUT"] = "invalid/P60/out/ibm60i02.xml"; }
            var entry = Assert.Single(raw[id]);
            Assert.Equal(ibm ? "xmlconf/ibm/ibm_oasis_invalid.xml" : "xmlconf/sun/sun-invalid.xml", entry.Catalog);
            Equal(JsonSerializer.SerializeToElement(expected), JsonSerializer.SerializeToElement(entry.Attributes));
            string member = ibm ? "xmlconf/ibm/invalid/P60/ibm60i02.xml" : $"xmlconf/sun/invalid/{id}.xml";
            Assert.Equal(hash, Hash(ReadMember(archive, member)));
        }
        // Dated REC bytes were optional in the old test. Normal corpus tests do
        // not claim their execution; an explicit archived source can be checked.
        string? recRoot = Environment.GetEnvironmentVariable("STX_XML_TEST_REC_ROOT");
        if (string.IsNullOrEmpty(recRoot)) { output.WriteLine("Dated REC byte witness not supplied; all original ZIP checks completed."); return; }
        Assert.True(Path.IsPathFullyQualified(recRoot)); byte[] rec = ReadBounded(Path.Combine(recRoot, "xml.html"), 64 * 1024 * 1024);
        Assert.Equal("f58a4b9e1e5b8bac13fb55c4e5c7c8c5e2c176aa45ee68e2f1ab2498511927ec", Hash(rec));
        string text = Encoding.UTF8.GetString(rec);
        foreach (string key in new[] { "id-default", "elementvalid", "FixedAttr", "idref" }) Assert.Contains($"id=\"{key}\"", text, StringComparison.Ordinal);
        output.WriteLine("Exact supplied dated XML REC and four validity anchors checked.");
    }

    private static MatrixArchiveVerification Open() => new(CorpusRepository.ArchivePath, CanonicalCorpusAudit.ArchiveHash);

    internal static byte[] ReadMember(MatrixArchiveVerification archive, string member)
    {
        var entry = archive.GetFile(member); Assert.InRange(entry.Length, 0, 4194304);
        using var stream = entry.Open(); byte[] bytes = new byte[checked((int)entry.Length)]; stream.ReadExactly(bytes); Assert.Equal(-1, stream.ReadByte()); return bytes;
    }

    private static Dictionary<string, List<RawEntry>> ReadRawEntries(MatrixArchiveVerification archive, IEnumerable<string> catalogs)
    {
        var result = new Dictionary<string, List<RawEntry>>(StringComparer.Ordinal);
        foreach (string catalog in catalogs)
        {
            string source = new UTF8Encoding(false, true).GetString(ReadMember(archive, catalog));
            // Exact retained Python raw-entry grammar, not a new XML parser.
            foreach (Match tag in Regex.Matches(source, @"<TEST\b(?<attrs>[^>]+)>", RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(1)))
            {
                var attributes = Regex.Matches(tag.Groups["attrs"].Value, "(?<name>[A-Z]+)\\s*=\\s*(?<q>[\"'])(?<val>.*?)\\k<q>", RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(1)).ToDictionary(m => m.Groups["name"].Value, m => m.Groups["val"].Value, StringComparer.Ordinal);
                if (!attributes.TryGetValue("ID", out string? id)) continue;
                if (!result.TryGetValue(id, out var entries)) result.Add(id, entries = []);
                entries.Add(new RawEntry(catalog, attributes));
            }
        }
        return result;
    }
}

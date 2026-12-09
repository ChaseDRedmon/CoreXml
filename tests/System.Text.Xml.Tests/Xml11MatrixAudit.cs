using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;
using XmlConformance;
using static SystemTextXml.Tests.CorpusEditionAuditTests;
using static SystemTextXml.Tests.ProductionDtdCorpusAudit;

namespace SystemTextXml.Tests;

// Bounded historical decoded-reader report audit, not a shipping XML 1.1
// profile or evidence of complete validity/namespace/encoding conformance.
internal static class Xml11MatrixAudit
{
    internal const string PinsHash = "c5dda913d78df45d26b9466f81af0253b9a06e8486f0f3a5c209f90344e6db08";
    private const string ManifestHash = "a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52";
    private const int FileLimit = 4 * 1024 * 1024;
    internal sealed record Source(byte[] Bytes, string Sha256);
    internal sealed record Context(CanonicalCorpusAudit.Original[] Originals, JsonElement Catalog, JsonElement Overlay, JsonElement[] Pins, MatrixArchiveVerification Archive);
    // Separate historical observation signatures from the independent source pins.
    // These preserve the eight accepted 9a98880 report outcome/coverage identities;
    // exact reasons and physical declarations are checked independently below.
    private static readonly string[] Signatures = [
        "cd96b641d5eabdd5122c30a98cfd0f337056b06081680f604bb49866f75dc0ec",
        "6cd9c3678cc55f9c8aad63a40eea763ef315883776e20e2af437005d009061dc",
        "b216d963771f5a33975bee60383d9fe4594e6af5df0ff51af5cfb6ba7cb9ee30",
        "7c0b424396336e5709011e9547a1b3a4cae7c9ff28a83d6fb36e795541d01309",
        "c6907b6f1d363d3f4b050457213b410964d68d80e74cda938bc658e13887e287",
        "ca369e90f38525cc86bf60e7e3bb742d44c5d90e8e28036eb4309d3d8f6581c7",
        "bc8d644df47fd804b4f45ed46a1b96ef1f03572711b7dfa828b07732621b3bf8",
        "2868658fd4b1c34687869e395c7f44c07c767de3169d7d8817e1480258c5b279"];

    internal static Context Authenticate(string root, string overlay, MatrixArchiveVerification archive)
    {
        var (originals, catalog) = CanonicalCorpusAudit.BindCatalog(Path.Combine(root, "xmlconf.xml"), archive);
        foreach (var (member, length, sha) in new[] { ("xmlconf/eduni/xml-1.1/xml11.xml", 13748, "b37e310e974b07b0084215932dfe591b969035da84787af122a9877a85923d96"), ("xmlconf/eduni/namespaces/1.1/rmt-ns11.xml", 1405, "db8718f72429caf857485107ef08d7d7176ae776e7c9852b1c7ded52d7512827") })
        { var source = Read(archive, member); Assert.Equal(length, source.Bytes.Length); Assert.Equal(sha, source.Sha256); Assert.Contains(catalog.GetProperty("Members").EnumerateArray(), m => string.Equals(Get(m, "Member"), member, StringComparison.Ordinal)); }
        byte[] raw = ReadBounded(Path.Combine(CorpusRepository.Root, "tools/XmlConformance/rules/xml11-original-pins.json"), FileLimit); Assert.Equal(PinsHash, Hash(raw));
        using var doc = JsonDocument.Parse(raw); Expect(doc.RootElement, "Schema", "stx-xml11-original-pins-v1");
        var pins = doc.RootElement.GetProperty("Cases").EnumerateArray().Select(p => p.Clone()).ToArray(); Assert.Equal(32, pins.Length); Assert.Equal(32, pins.Select(p => Get(p, "Id")).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(16, pins.Count(p => string.Equals(Get(p, "Group"), "always", StringComparison.Ordinal)));
        foreach (var pin in pins)
        {
            string id = Get(pin, "Id"), member = Get(pin, "Member"); var original = Assert.Single(originals, o => string.Equals(o.Id, id, StringComparison.Ordinal)); Expect(pin, "Attributes", original.Attributes); Assert.Equal(original.InputMember, member);
            var source = Read(archive, member); Expect(pin, "Length", source.Bytes.Length); Expect(pin, "Sha256", source.Sha256); Expect(pin, "PhysicalXml11", Declaration(source.Bytes));
            if (string.Equals(Get(pin, "Group"), "tokenized", StringComparison.Ordinal)) CheckTokenized(id, source.Bytes);
            if (string.Equals(id, "ibm-1-1-valid-P02-ibm02v03.xml", StringComparison.Ordinal)) { string text = Encoding.UTF8.GetString(source.Bytes); Assert.DoesNotContain("&data;", text, StringComparison.Ordinal); Assert.Contains("<root/>", text, StringComparison.Ordinal); }
        }
        var golden = Read(archive, "xmlconf/eduni/xml-1.1/out/054.xml"); Assert.Equal(37, golden.Bytes.Length); Assert.Equal("5d710d2abb208abdbdbfc46a7f38c8f6792701fc208cbefcdd9a81b29d4ce0fd", golden.Sha256);
        Assert.Equal("<?xml version=\"1.1\"?><foo>&#12;</foo>"u8.ToArray(), golden.Bytes);
        return new(originals, catalog, CanonicalCorpusAudit.Overlay(overlay), pins, archive);
    }

    internal static Source Read(MatrixArchiveVerification archive, string member)
    {
        var entry = archive.GetFile(member); Assert.InRange(entry.Length, 0, FileLimit); using var stream = entry.Open(); byte[] bytes = new byte[(int)entry.Length]; stream.ReadExactly(bytes); Assert.Equal(-1, stream.ReadByte()); return new(bytes, Hash(bytes));
    }

    internal static bool Declaration(byte[] data)
    {
        string text = data.AsSpan().StartsWith(new byte[] { 0xff, 0xfe }) ? Encoding.Unicode.GetString(data, 2, data.Length - 2) : data.AsSpan().StartsWith(new byte[] { 0xfe, 0xff }) ? Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2) : Encoding.UTF8.GetString(data, data.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0, data.Length - (data.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0));
        return Regex.IsMatch(text, "\\A<\\?xml\\s+version\\s*=\\s*(?<q>['\"])1\\.1\\k<q>(?:\\s+[^?]*)?\\?>", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(1));
    }

    // Finite source-only text/attribute checks over the two exact pinned IBM
    // originals. No DTD parsing or external identifiers are evaluated here.
    private static void CheckTokenized(string id, byte[] data)
    {
        string text = new UTF8Encoding(false, true).GetString(data); int endSubset = text.IndexOf("]>", StringComparison.Ordinal); Assert.True(endSubset >= 0); string root = text[(endSubset + 2)..].Trim();
        // Both exact pinned originals have a single explanatory comment
        // between the internal subset and the document element.
        Assert.StartsWith("<!--", root, StringComparison.Ordinal); int endComment = root.IndexOf("-->", StringComparison.Ordinal); Assert.True(endComment >= 4); root = root[(endComment + 3)..].Trim();
        if (id.Contains("P05", StringComparison.Ordinal))
        {
            Assert.StartsWith("<LegalName>", root, StringComparison.Ordinal); Assert.EndsWith("</LegalName>", root, StringComparison.Ordinal);
            string body = root["<LegalName>".Length..^"</LegalName>".Length]; Assert.DoesNotContain('<', body); Assert.DoesNotContain('>', body);
            Assert.Contains("attr0=\":\" attr00=\":\"", body, StringComparison.Ordinal); Assert.Contains("attr47=\"nullnullnull\u2040\"", body, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains("P047", id, StringComparison.Ordinal); Assert.StartsWith("<NMtokenName", root, StringComparison.Ordinal); Assert.EndsWith("/>", root, StringComparison.Ordinal);
            string body = root["<NMtokenName".Length..^2]; const string pattern = @"\s+(?<n>thistoken\d+)=""(?<v>[^""]*)""";
            var attributes = Regex.Matches(body, pattern, RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(1)); Assert.Empty(Regex.Replace(body, pattern, "", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(1)).Trim());
            string[] values = [":", "\u00c0", "\u00c1", "\u02fe", "\u00c0", "\u00c1", "\u02fe", "\u02ff", "\u0370", "\u0371", "\u037c", "\u037d", "\u037f", "\u0380", "\u1ffe", "\u1fff", "\u200c", "\u200d", "\u2070", "\u2071", "\u218e", "\u218f", "\u2c00", "\u2c01", "\u2fee", "\u2fef", "\u3001", "\u3002", "\ud7fe", "\ud7ff", "\uf900", "\uf901", "_", ".", "0", "\u00b7", "\u00c0", "\u037c"];
            Assert.Equal(values.Length, attributes.Count); for (int i = 0; i < values.Length; i++) { Assert.Equal("thistoken" + i.ToString(CultureInfo.InvariantCulture), attributes[i].Groups["n"].Value); Assert.Equal(values[i], attributes[i].Groups["v"].Value); }
        }
    }

    internal static JsonElement Verify(JsonElement report, Context context, int mask, bool live = true)
    {
        bool attributes = (mask & 1) != 0, models = (mask & 2) != 0, entities = (mask & 4) != 0;
        CheckPolicy(report, attributes, models, entities, live); Equal(context.Overlay, report.GetProperty("AppliedOverlay"));
        var provenance = report.GetProperty("Provenance"); Expect(provenance, "ArchiveSha256", CanonicalCorpusAudit.ArchiveHash); Expect(provenance, "MatchesPinnedArchive", true); Expect(provenance, "ExtractedCorpusVerified", false); Expect(provenance, "SelectedSnapshotVerified", true);
        var snapshot = provenance.GetProperty("SelectedSnapshot"); Expect(snapshot, "Verified", true); Expect(snapshot, "OverlayControlExcluded", true); Expect(snapshot, "ArchiveMemberPrefix", "xmlconf/"); Expect(snapshot, "ArchiveMembers", 3697);
        var sources = new Dictionary<string, Source>(StringComparer.Ordinal);
        foreach (var member in snapshot.GetProperty("Members").EnumerateArray())
        {
            string name = Get(member, "Member"); var source = Read(context.Archive, name); Expect(member, "Bytes", source.Bytes.Length); Expect(member, "Sha256", source.Sha256); Assert.True(sources.TryAdd(name, source));
        }
        Expect(snapshot, "Files", sources.Count); Expect(snapshot, "Bytes", sources.Values.Sum(s => (long)s.Bytes.Length)); Assert.Equal(227, sources.Count); Assert.Equal(717604, sources.Values.Sum(s => s.Bytes.Length));
        var consumed = context.Catalog.GetProperty("Members").EnumerateArray().Select(m => Get(m, "Member")).ToHashSet(StringComparer.Ordinal);
        Assert.True(consumed.IsSubsetOf(sources.Keys)); var matrix = report.GetProperty("Rows").EnumerateArray().ToArray(); Assert.Equal(Profiles, matrix.Select(r => Get(r.GetProperty("Profile"), "Id")), StringComparer.Ordinal); Expect(report.GetProperty("Baseline"), "ActualCases", 2585);
        var executed = new HashSet<int>(); var signature = new StringBuilder(); var summaries = new List<object>();
        foreach (var row in matrix)
        {
            var profile = row.GetProperty("Profile"); string id = Get(profile, "Id"); Expect(profile, "HistoricalBinarySupport", "unverified"); Expect(profile, "CompleteConformance", "unverified");
            if (id is "XML11-ed2" or "NS11-ed2") { Expect(profile, "Status", "experimental"); Expect(profile, "Availability", "experimental-bounded-subset"); Expect(profile, "ExecutionPolicy", "explicit-selection-bounded-xml11-subset"); Expect(profile, "ProcessingCombination", "XML11-ed2/NS11-ed2"); }
            else if (id is "XML11-ed1" or "NS11-ed1") { Expect(profile, "Status", "unsupported"); Expect(profile, "Availability", "unsupported-deferred"); Expect(profile, "ExecutionPolicy", "inventory-only"); Null(profile, "ProcessingCombination"); }
            var cases = row.GetProperty("Results").EnumerateArray().ToArray(); Assert.Equal(2585, cases.Length); Expect(row, "Total", cases.Length);
            var byId = cases.ToDictionary(c => Get(c, "Id"), StringComparer.Ordinal);
            var counts = cases.GroupBy(c => Get(c, "Status"), StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal); Equal(JsonSerializer.SerializeToElement(counts), row.GetProperty("Counts")); Assert.DoesNotContain("fail", counts.Keys, StringComparer.Ordinal); Assert.DoesNotContain("harness-error", counts.Keys, StringComparer.Ordinal);
            for (int i = 0; i < cases.Length; i++)
            {
                var test = cases[i]; var original = context.Originals[i]; Expect(test, "Ordinal", i + 1); Expect(test, "Id", original.Id); Expect(test, "Attributes", original.Attributes);
                string status = Get(test, "Status"); string? sha = test.GetProperty("InputSha256").GetString();
                if (status is "pass" or "fail" or "unverified" || sha is not null)
                {
                    string member = FourthMatrixAudit.Member(original); Assert.True(sources.TryGetValue(member, out var source), $"Executed input not bound to original member {member}");
                    Execution(test, id, source!); executed.Add(i + 1); consumed.Add(member);
                }
                signature.Append((i + 1).ToString(CultureInfo.InvariantCulture)).Append('\t').Append(original.Id).Append('\t').Append(status).Append('\t').Append(Get(test, "CoverageStatus")).Append('\t').Append(Get(test, "ExecutionStatus")).Append('\t').Append(sha).Append('\n');
            }
            foreach (var pin in context.Pins)
            {
                CheckPin(byId[Get(pin, "Id")], id, pin, mask, sources.GetValueOrDefault(Get(pin, "Member")));
            }
            if (id is "XML11-ed1" or "XML11-ed2") { Expect(byId["rmt-001"], "Status", "policy-excluded"); Null(byId["rmt-001"], "InputSha256"); Expect(byId["rmt-008"], "Status", "optional"); Null(byId["rmt-008"], "InputSha256"); }
            summaries.Add(new { Id = id, Counts = counts });
        }
        Assert.True(consumed.SetEquals(sources.Keys)); Expect(report, "Executions", executed.Count); Assert.Equal(204, executed.Count);
        string signatureHash = Hash(Encoding.UTF8.GetBytes(signature.ToString())); Assert.Equal(Signatures[mask], signatureHash);
        return JsonSerializer.SerializeToElement(new { Mask = mask, Attributes = attributes, Models = models, TextEntities = entities, Executions = executed.Count, SnapshotFiles = sources.Count, SnapshotBytes = sources.Values.Sum(s => s.Bytes.Length), HistoricalOutcomeSignature = signatureHash, Profiles = summaries });
    }

    internal static void CheckPin(JsonElement test, string profile, JsonElement pin, int mask, Source? source)
    {
        bool attributes = (mask & 1) != 0, models = (mask & 2) != 0, entities = (mask & 4) != 0;
        string testId = Get(pin, "Id"), group = Get(pin, "Group"), gate = Get(pin, "Gate"), sha = Get(pin, "Sha256");
        Expect(test, "Id", testId); Equal(pin.GetProperty("Attributes"), test.GetProperty("Attributes"));
        void Attempt(bool enabled, bool requireCoverage = true)
        {
            Expect(test, "Status", enabled ? "pass" : "policy-excluded"); Expect(test, "InputSha256", sha); if (requireCoverage) Expect(test, "CoverageStatus", "applicable");
            Assert.NotNull(source); Execution(test, profile, source);
        }
        if (string.Equals(group, "always", StringComparison.Ordinal))
        {
            bool ns = testId.Contains("ns11", StringComparison.Ordinal); bool matching = profile.StartsWith(ns ? "NS11" : "XML11", StringComparison.Ordinal);
            if (matching && profile.EndsWith("ed2", StringComparison.Ordinal)) Attempt(true); else Inventory(test, matching);
        }
        else if (string.Equals(profile, "XML11-ed2", StringComparison.Ordinal))
        {
            bool enabled = group switch { "tokenized" or "simple" => attributes, "models" => models, "subset-misc" => string.Equals(gate, "misc", StringComparison.Ordinal) || entities && (string.Equals(gate, "entities", StringComparison.Ordinal) || models), "text" => entities && (string.Equals(gate, "attributes", StringComparison.Ordinal) ? attributes : string.Equals(gate, "models", StringComparison.Ordinal) ? models : true), "physical" => false, _ => throw new InvalidOperationException(group) };
            Attempt(enabled, !string.Equals(group, "physical", StringComparison.Ordinal));
        }
        else if (group is "tokenized" or "simple" or "models" || string.Equals(testId, "rmt-054", StringComparison.Ordinal)) Inventory(test, string.Equals(profile, "XML11-ed1", StringComparison.Ordinal));
    }

    private static void Inventory(JsonElement test, bool matching) { Expect(test, "Status", matching ? "not-evaluated" : "not-applicable"); Expect(test, "CoverageStatus", matching ? "applicable" : "not-applicable"); Null(test, "InputSha256"); }

    // Old report generations describe historical component metadata only. The
    // actual current producer always requires the consolidated live file checks.
    internal static bool CheckIdentityPrefix(JsonElement report, bool live)
    {
        Expect(report, "Mode", "edition-matrix"); Expect(report, "Engine", "decoded-xml11"); Expect(report, "BehaviorSelection", "all-applicable"); Assert.Empty(report.GetProperty("SelectedCases").EnumerateArray()); Expect(report, "ManifestSha256", ManifestHash); Null(report, "HistoricalEditionAdjudication");
        string? generation = ReaderRoutingAudit.Matrix(report, "decoded-xml11", live); bool marked = generation is not null;
        bool consolidated = string.Equals(generation, "consolidated-core-reader-source-v2", StringComparison.Ordinal);
        var policy = report.GetProperty("DecodedPolicy"); bool owned = policy.TryGetProperty("ReaderContract", out _);
        if (owned) Expect(policy, "ReaderContract", "System.Text.Xml.CoreXmlReader");
        var identity = report.GetProperty("EngineIdentity");
        if (marked) Assert.True(owned);
        else
        {
            Expect(identity, "Engine", "decoded-xml11"); Expect(identity, "VerifiedSourceBinaryProvenance", false); Expect(identity.GetProperty("BuildAssertion"), "Status", "unverified-build-assertion");
            var components = identity.GetProperty("Components").EnumerateArray().ToArray();
            Assert.Equal(owned ? new[] { "decoded-xml11-experimental", "decoded-owned-reader-base", "System.Xml-support-not-production-parser" } : new[] { "decoded-xml11-experimental", "System.Xml-support-not-production-parser" }, components.Select(c => Get(c, "Role")), StringComparer.Ordinal);
            Assert.NotEqual("System.Text.Xml", Get(components[0], "Name"), StringComparer.Ordinal); if (owned) Expect(components[1], "Name", "System.Text.Xml");
            foreach (var component in components.Prepend(identity.GetProperty("Tool"))) { Assert.Matches("^[0-9a-f]{64}$", Get(component, "Sha256") ?? ""); Expect(component, "HashStatus", "observed-on-disk-file-not-verified-loaded-image"); }
        }
        return consolidated;
    }

    internal static void CheckPolicy(JsonElement report, bool attributes, bool models, bool entities, bool live = true)
    {
        bool consolidated = CheckIdentityPrefix(report, live);
        var axes = report.GetProperty("ProcessingAxes"); string dtd = models ? (attributes ? "element-content-models-and-simple-attribute-declarations" : "element-content-model-declarations") : (attributes ? "element-and-simple-attribute-declarations" : "element-declarations-only"); if (entities) dtd += "+bounded-internal-general-text-entities";
        Expect(axes, "Xml", "XML11-ed2"); Expect(axes, "Namespaces", "NS11-ed2"); Expect(axes, "PairingAuthority", "harness-choice-not-w3c-required"); Expect(axes, "NamespaceProcessing", "aware"); Expect(axes, "Validation", "nonvalidating"); Expect(axes, "Dtd", dtd); Expect(axes, "ExternalResolution", "denied"); Expect(axes, "Source", "retained-local-snapshot-bytes"); Expect(axes, "Transport", "original-byte-stream-bom-and-declaration"); Expect(axes, "CompleteProfile", false);
        var policy = report.GetProperty("DecodedPolicy"); Expect(policy, "Reader", consolidated ? "System.Text.Xml.Internal.Reader.CandidateXmlReader" : "System.Text.Xml.Experimental.Reader.CandidateXmlReader"); Expect(policy, "Input", "Unmodified snapshot bytes including BOM and encoding declaration"); Expect(policy, "Xml11SubsetMisc", true); Expect(policy, "AllowDtd", false); Expect(policy, "Resolver", "none"); Equal(report.GetProperty("CaseCharacters"), policy.GetProperty("DocumentCharacters"));
        Expect(policy, "EntityCharacters", 1024 * 1024); Expect(policy, "ElementDepth", 64); Expect(policy, "EntityDepth", 64); Expect(policy, "ContentModelDepth", 64); Expect(policy, "BufferSize", 4096); Expect(policy, "UnresolvedReferences", "unverified; never a normative syntax verdict");
        Optional("Xml11SimpleAttributes", attributes); Optional("Xml11TokenizedNames", attributes); Optional("Xml11ContentModels", models); Optional("Xml11TextEntities", entities);
        if (entities) Expect(policy, "TextEntityReplacementCharacterLimit", 1024); else Assert.False(policy.TryGetProperty("TextEntityReplacementCharacterLimit", out _));
        void Optional(string key, bool enabled) { if (enabled) Expect(policy, key, true); else Assert.False(policy.TryGetProperty(key, out _)); }
    }

    internal static void Execution(JsonElement row, string profile, Source source)
    {
        string status = Get(row, "Status"); var attrs = row.GetProperty("Attributes"); Assert.Contains(profile, new[] { "XML11-ed2", "NS11-ed2" }, StringComparer.Ordinal); string recommendation = Get(attrs, "RECOMMENDATION");
        Assert.Contains(recommendation, new[] { "XML1.1", "NS1.1", "XML1.0-errata2e" }, StringComparer.Ordinal); Expect(attrs, "VERSION", "1.1"); Assert.Equal(string.Equals(recommendation, "NS1.1", StringComparison.Ordinal) ? "NS11-ed2" : "XML11-ed2", profile);
        if (attrs.TryGetProperty("EDITION", out var edition)) { string[] values = edition.GetString()!.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries); Assert.NotEmpty(values); Assert.All(values, v => Assert.Contains(v, new[] { "1", "2", "3", "4", "5" }, StringComparer.Ordinal)); if (!string.Equals(recommendation, "NS1.1", StringComparison.Ordinal)) Assert.Contains("2", values, StringComparer.Ordinal); }
        if (attrs.TryGetProperty("ENTITIES", out _)) Expect(attrs, "ENTITIES", "none"); if (attrs.TryGetProperty("NAMESPACE", out _)) Expect(attrs, "NAMESPACE", "yes"); Assert.NotEqual("error", Get(attrs, "TYPE"), StringComparer.Ordinal); Expect(row, "InputSha256", source.Sha256);
        if (!string.Equals(status, "pass", StringComparison.Ordinal)) return;
        Assert.True(Declaration(source.Bytes)); string reason = Get(row, "Reason"); Assert.StartsWith("CandidateXmlReader; original bytes; encoding=", reason, StringComparison.Ordinal);
        if (Get(attrs, "TYPE") is "valid" or "invalid") Assert.EndsWith("Document consumed to EOF; syntax-only acceptance.", reason, StringComparison.Ordinal);
        else Assert.Contains(new[] { "; MalformedDocument:", "; MalformedSubset:", "; TruncatedToken:", "; RecursiveEntity:", "; InvalidEncoding:", "; Namespace-aware PI target NCName constraint ([4], §7): ColonInProcessingInstructionTarget:", "; Namespace-aware entity or notation declaration NCName constraint: ColonInDtdDeclarationName:", "; Namespace-aware NDATA notation Name NCName constraint ([76], Namespaces §7): ColonInNDataNotationName:", "; Namespace-aware NOTATION attribute list member NCName constraint ([58], Namespaces §7): ColonInNotationAttributeMember:", "; Namespace-aware EntityRef Name NCName constraint ([68], Namespaces §7): ColonInGeneralEntityReference:", "; Parsed Entity WFC (§4.1, #textent): UnparsedEntityReference:", "; No External Entity References WFC (§3.1, NoExternalRefs): ExternalParsedEntityInAttributeValue:", "; EntityBoundaryMismatch:", "; Entity Declared WFC (§4.1): MalformedSubset:" }, marker => reason.Contains(marker, StringComparison.Ordinal));
        foreach (string marker in new[] { "UnsupportedXml11Profile", "UnsupportedDtdProfile", "DtdProhibited", "ExternalResource", "No complete validated", "Failure before complete", "Unresolved entity reference", "unresolved entity references", "Unclassified XML failure", "MissingPriorParameterEntityBinding", "SystemIdentifierFragment", "UnparsedEntityInEntityValue", "InvalidXmlSpace" }) Assert.DoesNotContain(marker, reason, StringComparison.Ordinal);
    }
}

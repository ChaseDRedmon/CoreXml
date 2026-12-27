using System.Text.Json;
using System.Text.Json.Nodes;
using XmlConformance;
using static CoreXml.Tests.CorpusEditionAuditTests;
using static CoreXml.Tests.ProductionDtdCorpusAudit;
using static CoreXml.Tests.FourthMatrixAudit;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class FourthMatrixAuditContractTests
{
    [Test, Category("Corpus")]
    public void Fourth_original_metadata_and_archived_outcomes_preserve_generation_and_input_binding()
    {
        JsonNode Case(string kind = "valid", string outcome = "accepted-to-eof", string status = "pass", string type = "SyntheticException") => Node(new
        {
            Ordinal = 1, Id = "synthetic", Attributes = new { TYPE = kind }, InputSha256 = new string('a', 64), Status = status,
            ExecutionStatus = status switch { "pass" => "pass", "fail" => "mismatch", "policy-excluded" => "policy-excluded", _ => "indeterminate" }, CoverageStatus = "applicable", CoverageReason = "synthetic coverage", Reason = "synthetic observation",
            OriginalCoverageStatus = (string?)null, OriginalCoverageReason = (string?)null,
            ProductionEvaluation = new { Outcome = outcome, ExceptionType = outcome is "accepted-to-eof" or "incomplete" ? null : type, LineNumber = outcome is "accepted-to-eof" or "incomplete" ? (int?)null : 2, LinePosition = outcome is "accepted-to-eof" or "incomplete" ? (int?)null : 3, SourceUri = (string?)null }
        });
        foreach (var (kind, outcome, status) in new[] { ("valid", "accepted-to-eof", "pass"), ("invalid", "accepted-to-eof", "pass"), ("not-wf", "rejected", "pass"), ("not-wf", "accepted-to-eof", "fail"), ("valid", "rejected", "fail"), ("valid", "policy-excluded", "policy-excluded"), ("valid", "incomplete", "unverified") })
        {
            var row = Case(kind, outcome, status); ValidateOutcome(Element(row), null);
            row["Status"] = string.Equals(status, "pass", StringComparison.Ordinal) ? "fail" : "pass"; row["ExecutionStatus"] = string.Equals(status, "pass", StringComparison.Ordinal) ? "mismatch" : "pass"; Reject(() => ValidateOutcome(Element(row), null));
        }
        var absent = Case(); absent["InputSha256"] = null; absent["ProductionEvaluation"] = null; absent["ExecutionStatus"] = "not-run";
        Reject(() => ValidateOutcome(Element(absent), null)); absent["Status"] = "not-evaluated"; ValidateOutcome(Element(absent), null);
        var rejection = Case("valid", "rejected", "fail"); var changed = rejection.DeepClone(); changed["ProductionEvaluation"]!["LinePosition"] = 4;
        Compare([Element(rejection)], [Element(changed)]).ShouldBe(1); changed["ProductionEvaluation"]!["LinePosition"] = null; Reject(() => ValidateOutcome(Element(changed), null));
        var policy = Case(outcome: "policy-excluded", status: "policy-excluded"); changed = policy.DeepClone(); changed["Reason"] = "different policy observation";
        Compare([Element(policy)], [Element(changed)]).ShouldBe(1);
        var identity = Node(new { OwnedExceptionType = "CoreXml.XmlProcessingException", Engine = "production", Tool = new { Role = "XmlConformance" }, Components = new[] { new { Role = "production-public-candidate-reader" }, new { Role = "System.Xml-support-not-production-parser" } } });
        string? selected = ProcessingExceptionType(Element(identity)); var owned = Case("not-wf", "rejected", "pass", selected!); ValidateOutcome(Element(owned), selected);
        foreach (string wrong in new[] { "System.Xml.XmlException", "SyntheticException", "System.ArgumentException" })
        { changed = owned.DeepClone(); changed["ProductionEvaluation"]!["ExceptionType"] = wrong; Reject(() => ValidateOutcome(Element(changed), selected)); }
        changed = owned.DeepClone(); changed["ProductionEvaluation"]!["LineNumber"] = null; changed["ProductionEvaluation"]!["LinePosition"] = null; Reject(() => ValidateOutcome(Element(changed), selected));
        ValidateOutcome(Element(Case("not-wf", "rejected", "pass")), null);
        foreach (var (field, wrong) in new[] { ("OwnedExceptionType", "System.Xml.XmlException"), ("Engine", "native") })
        { changed = identity.DeepClone(); changed[field] = wrong; Reject(() => ProcessingExceptionType(Element(changed))); }
        changed = identity.DeepClone(); changed["Components"]![0]!["Role"] = "production-secure-wrapper"; Reject(() => ProcessingExceptionType(Element(changed)));

        var originals = new[] { "rmt-014", "rmt-016", "rmt-019", "other" }.Select(id => new CanonicalCorpusAudit.Original(id, new(StringComparer.Ordinal) { ["RECOMMENDATION"] = string.Equals(id, "other", StringComparison.Ordinal) ? "XML1.0-errata4e" : "XML1.1", ["VERSION"] = "1.0", ["EDITION"] = "1 2 3 4" }, null, null)).ToArray();
        VerifyExplicitProvenance(originals); Reject(() => VerifyExplicitProvenance(originals[1..])); originals[^1].Attributes["RECOMMENDATION"] = "XML1.1"; Reject(() => VerifyExplicitProvenance(originals));
        var attrs = new Dictionary<string, string>(StringComparer.Ordinal) { ["ID"] = "synthetic", ["TYPE"] = "valid", ["RECOMMENDATION"] = "XML1.0", ["EDITION"] = "1 2 3 4" }; var before = JsonSerializer.SerializeToElement(attrs);
        Cohort(attrs).ShouldBeTrue(); Classification("XML10-ed4", attrs, false).ShouldBe("unresolved"); Classification("XML10-ed4", attrs, true).ShouldBe("applicable"); Selectable(attrs).ShouldBeTrue(); Equal(before, JsonSerializer.SerializeToElement(attrs));
        attrs["VERSION"] = "1.0"; Cohort(attrs).ShouldBeFalse(); Classification("XML10-ed5", attrs, false).ShouldBe("not-applicable");
        var original = new CanonicalCorpusAudit.Original("hst-bh-001", new(StringComparer.Ordinal), "xmlconf/eduni/namespaces/misc/example.xml", null);
        Member(original).ShouldBe("xmlconf/eduni/misc/example.xml"); Member(original with { Id = "unrelated" }).ShouldBe(original.InputMember); Reject(() => Member(original with { InputMember = "xmlconf/unrelated/example.xml" }));
        original = new("synthetic", new(StringComparer.Ordinal), "xmlconf/original", null);
        var identities = new Dictionary<string, FileIdentity>(StringComparer.Ordinal) { ["xmlconf/original"] = new("xmlconf/original", 10, new string('a', 64)), ["xmlconf/other"] = new("xmlconf/other", 10, new string('b', 64)) };
        var attempt = Case(); BindInput(Element(attempt), original, identities).ShouldBe("xmlconf/original"); attempt["InputSha256"] = new string('b', 64); Reject(() => BindInput(Element(attempt), original, identities));
        attempt["InputSha256"] = new string('a', 64); identities.Remove("xmlconf/original"); Reject(() => BindInput(Element(attempt), original, identities));
        var provenance = new[] { "xmlconf/xmlconf.xml", "xmlconf/ibm/ibm_oasis_readme.txt", "xmlconf/xmltest/readme.html" };
        var members = provenance.Select(m => JsonSerializer.SerializeToElement(new { Member = m, Bytes = 0, Sha256 = new string('a', 64) })).ToArray();
        CheckCatalogMembers(members, provenance.ToHashSet(StringComparer.Ordinal)); Reject(() => CheckCatalogMembers(members, provenance.Append("xmlconf/catalog.dtd").ToHashSet(StringComparer.Ordinal)));
        Reject(() => Expect(JsonSerializer.SerializeToElement(new { Count = true }), "Count", 1));

        string? archived = Environment.GetEnvironmentVariable("STX_XML_TEST_FOURTH_REPORT_ROOT");
        if (archived is null) { global::NUnit.Framework.TestContext.Out.WriteLine("Fourth historical reports not supplied; synthetic metadata checks only, no historical execution authentication."); return; }
        Path.IsPathFullyQualified(archived).ShouldBeTrue("STX_XML_TEST_FOURTH_REPORT_ROOT must be absolute");
        string repository = CorpusRepository.Root, ordinaryPath = Path.Combine(archived, "fourth-ordinary.json"), cappedPath = Path.Combine(archived, "fourth-capped.json");
        string directory = Path.Combine(CorpusRepository.ReportRoot, "fourth-archived-" + Guid.NewGuid().ToString("N"));
        AuditPair(CorpusRepository.ArchivePath, ordinaryPath, cappedPath, Path.Combine(repository, "tools/XmlConformance/rules/registry.json"), CorpusRepository.CorpusRoot, Path.Combine(repository, "tools/XmlConformance/overlays/w3c-20130923-paths.json"), directory);
        global::NUnit.Framework.TestContext.Out.WriteLine($"Archived Fourth metadata verified; no historical execution authentication. Reports: {directory}");
    }

    internal static void CheckPreflight(string archive, string ordinary, string capped, string registry, string root, string overlay, string directory)
    {
        string controls = Path.Combine(directory, "preflight"); Directory.CreateDirectory(controls);
        string invalidArchive = Path.Combine(controls, "unbound-archive.bin"), missing = Path.Combine(controls, "absent-report.json"), rejected = Path.Combine(controls, "rejected-output");
        File.WriteAllBytes(invalidArchive, [1, 2, 3]);
        var error = ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => AuditPair(invalidArchive, missing, missing, missing, root, overlay, rejected));
        error.Message.ShouldBe("Supplied archive does not match the pinned SHA-256."); Directory.Exists(rejected).ShouldBeFalse();

        // Mutate only genuine report metadata. Valid input hashes from another
        // member cannot pass the archive binding, even if both reports claim it.
        using var ordinaryDoc = ReadReport(ordinary, CanonicalCorpusAudit.ReportLimit); using var cappedDoc = ReadReport(capped, CanonicalCorpusAudit.ReportLimit);
        var altered = Parse(ordinaryDoc.RootElement); var other = Parse(cappedDoc.RootElement);
        var attempted = altered["Rows"]![3]!["Results"]!.AsArray().Where(c => c!["InputSha256"] is not null).ToArray();
        string sha = (string)attempted[0]!["InputSha256"]!; var replacement = attempted.First(c => !string.Equals((string)c!["InputSha256"]!, sha, StringComparison.Ordinal))!["InputSha256"]!.DeepClone();
        int ordinal = (int)attempted[0]!["Ordinal"]!; attempted[0]!["InputSha256"] = replacement.DeepClone(); other["Rows"]![3]!["Results"]![ordinal - 1]!["InputSha256"] = replacement;
        string alteredOrdinary = Save("altered-ordinary.json", altered), alteredCapped = Save("altered-capped.json", other);
        Refuse(() => AuditPair(archive, alteredOrdinary, alteredCapped, registry, root, overlay, rejected));
        other = Parse(cappedDoc.RootElement); other["Rows"]![3]!["Results"]![ordinal - 1]!["Reason"] = "different metadata observation";
        string different = Save("different-capped.json", other);
        Refuse(() => AuditPair(archive, ordinary, different, registry, root, overlay, rejected));
        using var registryDoc = ReadReport(registry, CanonicalCorpusAudit.ReportLimit); var changedRegistry = Parse(registryDoc.RootElement);
        changedRegistry["Profiles"]!.AsArray().Single(p => string.Equals((string)p!["Id"]!, "XML10-ed4", StringComparison.Ordinal))!["Rules"]![0]!["Anchor"] = "different";
        string invalidRegistry = Save("wrong-registry.json", changedRegistry);
        Refuse(() => AuditPair(archive, ordinary, capped, invalidRegistry, root, overlay, rejected));
        string existing = Path.Combine(controls, "existing-output"); Directory.CreateDirectory(existing); string index = Path.Combine(existing, "fourth-rule-index.json"); byte[] original = [7, 8, 9]; File.WriteAllBytes(index, original);
        ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => AuditPair(archive, ordinary, capped, registry, root, overlay, existing));
        File.ReadAllBytes(index).ShouldBe(original); Directory.GetFiles(existing).ShouldBe(new[] { index });
        void Refuse(Action action) { Should.Throw<ShouldAssertException>(action); Directory.Exists(rejected).ShouldBeFalse(); }
        string Save(string name, JsonNode metadata) { string path = Path.Combine(controls, name); using var file = new FileStream(path, FileMode.CreateNew); JsonSerializer.Serialize(file, metadata); return path; }
    }

    internal static void CheckPositiveIndex(JsonElement ordinary, JsonElement capped, CanonicalCorpusAudit.Original[] originals, JsonElement catalog, IReadOnlyDictionary<string, FileIdentity> identities, JsonElement registry, JsonElement inputs, JsonElement index)
    {
        // Exact old source-era link families, forward and reverse. The pinned
        // full projection separately retains every rationale and raw citation.
        var profile = index.GetProperty("Profiles")[0]; var rules = profile.GetProperty("Rules").EnumerateArray().ToArray();
        var cases = profile.GetProperty("Cases").EnumerateArray().ToDictionary(c => c.GetProperty("Ordinal").GetInt32());
        cases.Keys.ShouldBe(new[] { 256, 261, 557, 567, 568, 571, 582, 1664, 1665, 1666, 1700, 1718, 1719, 1721, 1722, 1723, 1768, 1798, 1809, 1810, 1812 });
        rules.Length.ShouldBe(122); rules.Count(r => r.GetProperty("CuratedFixtureIds").GetArrayLength() != 0).ShouldBe(72);
        void Links(string key, string name, params int[] ordinals)
        {
            var rule = rules.Where(r => string.Equals(Get(r, "Kind"), "production", StringComparison.Ordinal) && string.Equals(Get(r, "Key"), key, StringComparison.Ordinal)).ShouldHaveSingleItem(); Expect(rule, "Name", name);
            Expect(rule, "CuratedFixtureIds", ordinals.Select(o => Get(cases[o], "Id")).ToArray());
            cases.Where(c => c.Value.GetProperty("CuratedFixtureEvidence").EnumerateArray().Any(e => string.Equals(Get(e, "Key"), key, StringComparison.Ordinal) && string.Equals(Get(e, "Name"), name, StringComparison.Ordinal))).Select(c => c.Key).ShouldBe(ordinals);
        }
        void Group(int[] ordinals, params (string Key, string Name)[] group) { foreach (var (key, name) in group) Links(key, name, ordinals); }
        Links("1", "document", 1664); Links("2", "Char", 1665); Links("3", "S", 1666);
        Group([1718, 1719, 1721, 1722, 1723], ("23", "XMLDecl"), ("24", "VersionInfo"), ("25", "Eq"), ("26", "VersionNum"));
        Group([1664], ("39", "element"), ("40", "STag"), ("41", "Attribute"), ("42", "ETag"), ("43", "content"), ("44", "EmptyElemTag"), ("14", "CharData"), ("15", "Comment"), ("32", "SDDecl"), ("49", "choice"), ("5", "Name"), ("84", "Letter"), ("85", "BaseChar"));
        Group([1664, 1665], ("16", "PI"), ("17", "PITarget"), ("80", "EncodingDecl"), ("81", "EncName"));
        Group([1700], ("18", "CDSect"), ("19", "CDStart"), ("20", "CData"), ("21", "CDEnd"));
        Group([1664, 1665, 1700], ("22", "prolog"), ("27", "Misc"), ("28", "doctypedecl"), ("28a", "DeclSep"), ("28b", "intSubset"), ("29", "markupdecl"));
        Group([256, 557, 1664], ("45", "elementdecl"), ("46", "contentspec"), ("47", "children"), ("48", "cp")); Links("50", "seq", 256, 557); Links("51", "Mixed", 557, 1664);
        Group([567, 568, 571, 1664], ("52", "AttlistDecl"), ("53", "AttDef"), ("54", "AttType"), ("60", "DefaultDecl")); Links("55", "StringType", 571, 1664); Links("56", "TokenizedType", 567); Group([568], ("57", "EnumeratedType"), ("58", "NotationType"), ("59", "Enumeration"));
        Group([256], ("9", "EntityValue"), ("68", "EntityRef"), ("70", "EntityDecl"), ("71", "GEDecl"), ("73", "EntityDef")); Links("10", "AttValue", 571, 1664); Links("66", "CharRef", 1798); Links("67", "Reference", 256, 1798);
        Group([1665], ("4", "NameChar"), ("88", "Digit")); Links("6", "Names", 1768); Group([261], ("7", "Nmtoken"), ("8", "Nmtokens")); Links("86", "Ideographic", 1809); Links("87", "CombiningChar", 1810); Links("89", "Extender", 1812);
        Group([568, 582], ("11", "SystemLiteral"), ("75", "ExternalID"), ("82", "NotationDecl")); Group([582], ("12", "PubidLiteral"), ("13", "PubidChar"), ("76", "NDataDecl"), ("83", "PublicID"));
        foreach (string key in new[] { "30", "31", "69", "72", "74", "77", "78" }) rules.Where(r => string.Equals(Get(r, "Kind"), "production", StringComparison.Ordinal) && string.Equals(Get(r, "Key"), key, StringComparison.Ordinal)).ShouldHaveSingleItem().GetProperty("CuratedFixtureIds").EnumerateArray().ShouldBeEmpty();
        string Rationale(int ordinal, string key) => Get(cases[ordinal].GetProperty("CuratedFixtureEvidence").EnumerateArray().Where(e => string.Equals(Get(e, "Key"), key, StringComparison.Ordinal)).ShouldHaveSingleItem(), "Rationale");
        foreach (var (ordinal, key, literal) in new (int, string, string)[] { (1665, "17", "NAME_09- ends at the tab"), (1700, "20", "angle brackets are literal text"), (1665, "27", "subset Comment and PI are not Misc"), (1664, "32", "double-quoted standalone=yes"), (256, "50", "singleton sequence"), (557, "51", "zero named repetitions"), (567, "56", "no token-value or entity-use"), (568, "58", "inert system identifiers"), (571, "60", "No default insertion or fixed-value enforcement"), (1798, "66", "four decimal and twenty hexadecimal"), (256, "73", "not ExternalID"), (1665, "4", "later samples are PI data"), (261, "8", "not an observed delivered value"), (1810, "87", "210 distinct non-ASCII"), (1812, "89", "16 distinct non-ASCII"), (582, "75", "not the PUBLIC ExternalID alternative"), (582, "76", "neither entity is referenced"), (1664, "80", "double-quoted utf-8"), (1665, "80", "double-quoted UTF-8") }) Rationale(ordinal, key).ShouldContain(literal,Shouldly.Case.Sensitive);
        foreach (int ordinal in new[] { 1664, 1665, 1700 }) { Rationale(ordinal, "28").ShouldContain("no ExternalID",Shouldly.Case.Sensitive); Rationale(ordinal, "28a").ShouldContain("not PEReference",Shouldly.Case.Sensitive); }
        string[] spacing = ["no whitespace before or after", "no whitespace before or after", "one ASCII space before and none after", "no whitespace before and one ASCII space after", "one ASCII space before and after"];
        foreach (var (ordinal, i) in new[] { 1718, 1719, 1721, 1722, 1723 }.Select((o, i) => (o, i))) { Rationale(ordinal, "24").ShouldContain((i == 1 ? "double" : "single") + "-quoted 1.0",Shouldly.Case.Sensitive); Rationale(ordinal, "25").ShouldContain(spacing[i],Shouldly.Case.Sensitive); }
        foreach (var (ordinal, item) in cases)
        {
            var a = ordinary.GetProperty("Rows")[3].GetProperty("Results")[ordinal - 1]; var b = capped.GetProperty("Rows")[3].GetProperty("Results")[ordinal - 1];
            Equal(a, item.GetProperty("OrdinaryObservation")); Equal(b, item.GetProperty("CappedObservation")); Equal(a.GetProperty("Attributes"), item.GetProperty("Attributes"));
            var citation = item.GetProperty("Citation"); citation.GetProperty("ExactRuleKeys").EnumerateArray().ShouldBeEmpty();
            Expect(citation, "Qualification", ordinal is 557 or 567 or 568 or 571 or 582 ? "historical-or-edition-unspecified" : "section-only");
            foreach (var link in item.GetProperty("CuratedFixtureEvidence").EnumerateArray()) { Expect(link, "Expectation", "production-satisfied"); Expect(link, "RequiresValidation", false); }
        }
        Expect(cases[557].GetProperty("Citation"), "ProductionKeys", new[] { "45", "46", "47", "51" });
        foreach (int ordinal in new[] { 557, 567, 568, 571, 582, 1809, 1810, 1812 }) cases[ordinal].GetProperty("Attributes").TryGetProperty("OUTPUT", out _).ShouldBeFalse();
        foreach (var (ordinal, cat, member) in new[] { (256, "xmlconf/xmltest/xmltest.xml", "xmlconf/xmltest/valid/sa/053.xml"), (261, "xmlconf/xmltest/xmltest.xml", "xmlconf/xmltest/valid/sa/058.xml"), (557, "xmlconf/oasis/oasis.xml", "xmlconf/oasis/p46pass1.xml"), (582, "xmlconf/oasis/oasis.xml", "xmlconf/oasis/p76pass1.xml"), (1798, "xmlconf/ibm/ibm_oasis_valid.xml", "xmlconf/ibm/valid/P66/ibm66v01.xml") }) { Expect(cases[ordinal], "Catalog", cat); Expect(cases[ordinal], "Member", member); }

        // The old direct index tests use only the finite selected rows. Reuse
        // the actual report values but mutate metadata, never the sources.
        JsonNode Compact(JsonElement report, string observation)
        {
            var compact = new JsonObject(); foreach (string field in new[] { "ProcessingAxes", "ProductionPolicy", "EngineIdentity", "HistoricalEditionAdjudication" }) compact[field] = Parse(report.GetProperty(field));
            compact["Rows"] = Node(new[] { new { Profile = new { Id = "XML10-ed4" }, Results = cases.Values.Select(c => c.GetProperty(observation)).ToArray() } }); return compact;
        }
        var first = Compact(ordinary, "OrdinaryObservation"); var second = Compact(capped, "CappedObservation");
        var before = CanonicalHash(JsonSerializer.SerializeToElement(originals)); Equal(index, PositiveIndex(Element(first), Element(second), originals, catalog, identities, registry, inputs));
        void RefuseObservation(bool shortRead, int ordinal, Action<JsonNode> mutate)
        {
            var changed = (shortRead ? second : first).DeepClone(); var rows = changed["Rows"]![0]!["Results"]!.AsArray(); var row = rows.Single(r => (int)r!["Ordinal"]! == ordinal)!; mutate(row);
            Reject(() => PositiveIndex(Element(shortRead ? first : changed), Element(shortRead ? changed : second), originals, catalog, identities, registry, inputs));
        }
        var badRegistry = Parse(registry); badRegistry["Profiles"]!.AsArray().Single(p => string.Equals((string?)p!["Id"], "XML10-ed4", StringComparison.Ordinal))!["Rules"]![0]!["Anchor"] = "other";
        Reject(() => PositiveIndex(Element(first), Element(second), originals, catalog, identities, Element(badRegistry), inputs));
        foreach (var (ordinal, wrong) in new[] { (1664, "other"), (256, "xmlconf/ibm/valid/sa/053.xml"), (1723, "other"), (1700, "other"), (568, "other"), (1798, "other"), (1768, "other"), (582, "other") })
        {
            var changed = (CanonicalCorpusAudit.Original[])originals.Clone(); changed[ordinal - 1] = changed[ordinal - 1] with { InputMember = wrong };
            Reject(() => PositiveIndex(Element(first), Element(second), changed, catalog, identities, registry, inputs));
        }
        foreach (var (ordinal, key) in new[] { (1664, "SECTIONS"), (557, "OUTPUT") })
        {
            var changed = (CanonicalCorpusAudit.Original[])originals.Clone(); var attrs = new Dictionary<string, string>(changed[ordinal - 1].Attributes, StringComparer.Ordinal) { [key] = "other" }; changed[ordinal - 1] = changed[ordinal - 1] with { Attributes = attrs };
            Reject(() => PositiveIndex(Element(first), Element(second), changed, catalog, identities, registry, inputs));
        }
        var missing = first.DeepClone(); var missingRows = missing["Rows"]![0]!["Results"]!.AsArray(); missingRows.Remove(missingRows.Single(r => (int)r!["Ordinal"]! == 1664));
        Reject(() => PositiveIndex(Element(missing), Element(second), originals, catalog, identities, registry, inputs));
        RefuseObservation(false, 1664, r => r["InputSha256"] = null); RefuseObservation(false, 1664, r => r["Status"] = "policy-excluded"); RefuseObservation(true, 1664, r => r["Reason"] = "other");
        foreach (int ordinal in new[] { 557, 1723, 1700, 571, 1798, 1810, 582 }) RefuseObservation(true, ordinal, r => r["InputSha256"] = null);
        Equal(index, PositiveIndex(Element(first), Element(second), originals, catalog, identities, registry, inputs)); CanonicalHash(JsonSerializer.SerializeToElement(originals)).ShouldBe(before);
        CheckPolicies(ordinary, capped);
    }

    private static void CheckPolicies(JsonElement ordinary, JsonElement capped)
    {
        foreach (var (value, shortRead) in new[] { (ordinary, false), (capped, true) })
        {
            var current = new JsonObject(); foreach (var p in value.EnumerateObject().Where(p => p.Name is not ("Rows" or "Provenance"))) current[p.Name] = Parse(p.Value);
            string before = current.ToJsonString(); CheckPolicy(Element(current), shortRead, live: false).ShouldNotBeNull(); current.ToJsonString().ShouldBe(before);
            var legacy = current.DeepClone(); legacy["RoutingContract"] = "historical-native-reader-source-v1"; CheckPolicy(Element(legacy), shortRead, live: false).ShouldNotBeNull();
            var archived = current.DeepClone(); archived.AsObject().Remove("RoutingContract"); archived.AsObject().Remove("EngineLabelSemantics"); archived.AsObject().Remove("EngineIdentity"); archived["ProductionPolicy"]!.AsObject().Remove("ReaderBackend"); archived["ProductionPolicy"]!["UseNativeReader"] = false;
            before = archived.ToJsonString(); CheckPolicy(Element(archived), shortRead, live: false).ShouldBeNull(); archived.ToJsonString().ShouldBe(before);
            foreach (string field in new[] { "ProcessingAxes", "ProductionPolicy" }) foreach (string key in archived[field]!.AsObject().Select(p => p.Key).ToArray())
            { var changed = archived.DeepClone(); changed[field]!.AsObject().Remove(key); Reject(() => CheckPolicy(Element(changed), shortRead, live: false)); }
            void Refuse(JsonNode source, Action<JsonNode> mutate) { var changed = source.DeepClone(); mutate(changed); Reject(() => CheckPolicy(Element(changed), shortRead, live: false)); }
            Refuse(archived, r => r["ProductionPolicy"]!["BufferSize"] = 8192); Refuse(archived, r => r["ProductionPolicy"]!["ReaderBackend"] = "owned-core-reader");
            foreach (var (old, backend) in new (bool, string?)[] { (false, null), (true, "owned-core-reader"), (true, null), (false, "nonshipping-historical-native-reader") }) Refuse(current, r =>
            { var policy = r["ProductionPolicy"]!.AsObject(); policy.Remove("ReaderBackend"); if (old) policy["UseNativeReader"] = false; if (backend is not null) policy["ReaderBackend"] = backend; });
            Refuse(current, r => r["EngineIdentity"]!["Engine"] = "native"); Refuse(current, r => r["EngineIdentity"]!["Components"]![0]!["Name"] = "production-public-candidate-reader");
            Refuse(current, r => r["EngineIdentity"]!["Components"]![0]!["Role"] = "production-public-event-reader"); Refuse(current, r => r["ProductionPolicy"]!["XmlEdition"] = "Fifth"); Refuse(current, r => r["ProductionPolicy"]!["ProcessingCombination"] = "XML10-ed5/NS10-ed3"); Refuse(current, r => r.AsObject().Remove("RoutingContract"));
        }
    }
    private static void Reject(Action action) { var error = TestRecord.Exception(action); (error is ShouldAssertException or KeyNotFoundException or InvalidOperationException).ShouldBeTrue(error?.ToString() ?? "Unexpected acceptance"); }
    private static JsonNode Node<T>(T value) => JsonSerializer.SerializeToNode(value)!;
    private static JsonNode Parse(JsonElement value) => JsonNode.Parse(value.GetRawText())!;
    private static JsonElement Element(JsonNode value) => JsonSerializer.SerializeToElement(value);
}

using System.Text.Json;
using Xunit;
using Xunit.Sdk;
using static SystemTextXml.Tests.CorpusEditionAuditTests;
using static SystemTextXml.Tests.ProductionDtdCorpusAudit;
using static SystemTextXml.Tests.RuleIndexCoverageAudit;
using static SystemTextXml.Tests.RuleIndexCuratedAudit;

namespace SystemTextXml.Tests;

// The old direct metadata controls, exercised through the same projector as
// actual and source-only evidence. No new parser input or verdict is created.
internal static class RuleIndexCuratedContractTests
{
    internal static void CheckControls(Dictionary<string, Pin> pins)
    {
        foreach (var pin in pins.Values)
        {
            var rules = pin.Links.ToHashSet(); var attrs = pin.Attributes;
            var observed = Case(pin, "pass", pin.Sha256, attrs); var baseline = Project(pins, observed, pin.Profile, rules);
            foreach (string status in new[] { "pass", "fail", "policy-excluded", "not-run" })
            foreach (bool hashed in new[] { false, true })
            {
                var test = Case(pin, status, hashed ? pin.Sha256 : null, attrs); string before = CanonicalHash(test);
                var evidence = Project(pins, test, pin.Profile, rules); Assert.Equal(pin.Links, evidence.Select(e => new Rule(Get(e, "Kind"), Get(e, "Key"))));
                Equal(JsonSerializer.SerializeToElement(hashed ? baseline : pin.Evidence), JsonSerializer.SerializeToElement(evidence)); Assert.Equal(before, CanonicalHash(test));
                foreach (var e in evidence)
                { Expect(e, "InputHashMatched", hashed); Assert.False(e.TryGetProperty("Status", out _)); Assert.False(e.TryGetProperty("Diagnostic", out _)); Assert.False(e.TryGetProperty("Adjudication", out _)); }
            }
            Reject(() => Project(pins, Case(pin, "pass", new string('0', 64), attrs), pin.Profile, rules), "input hash mismatch");
            foreach (var missing in rules)
            {
                var remaining = rules.Where(r => r != missing).ToHashSet();
                Reject(() => Project(pins, observed, pin.Profile, remaining), "rule missing");
            }
            if (attrs is not null)
            {
                var changed = new Dictionary<string, string>(attrs, StringComparer.Ordinal) { ["TYPE"] = "tampered" };
                Reject(() => Project(pins, Case(pin, "pass", pin.Sha256, changed), pin.Profile, rules), "catalog metadata mismatch");
                // Type remains pinned even with a null input: source relevance
                // does not authorize altered metadata. Wrong family is ignored.
                Reject(() => Project(pins, Case(pin, "not-run", null, changed), pin.Profile, rules), "catalog metadata mismatch");
                Assert.Empty(Project(pins, Case(pin, "not-run", null, changed), string.Equals(pin.Profile, "XML10-ed5", StringComparison.Ordinal) ? "NS10-ed3" : "XML10-ed5", rules));
            }
            else
            {
                var otherHash = pins.Values.First(p => p.Attributes is null && !string.Equals(p.Sha256, pin.Sha256, StringComparison.Ordinal)).Sha256;
                Reject(() => Project(pins, Case(pin, "pass", otherHash, attrs), pin.Profile, rules), "input hash mismatch");
                Assert.Empty(Project(pins, observed, "NS10-ed3", rules));
                Assert.Equal("tests/System.Text.Xml.Tests/CorpusTransportAgreementTests.cs", Get(Assert.Single(baseline), "SourceTest"));
            }
        }
        foreach (var (id, sha, key, expectation) in new[]
        {
            ("ibm-valid-P60-ibm60v02.xml", "c8f0eaa33995ef9e52d21e71189f11541f39b9689493bdc590488a517b5357e5", "RequiredAttr", "constraint-satisfied"),
            ("ibm-invalid-P60-ibm60i01.xml", "49ec141156e8cd5dd11374cb044d90412994bd9af3ffd1792045e60121e667fe", "RequiredAttr", "constraint-violated"),
            ("rmt-e2e-15e", "05482fd04cd5644212186a938e3fa058f87fbdb98fb1026f7c454b0876820b3b", "elementvalid", "constraint-satisfied"),
            ("rmt-e2e-15f", "2d257b9c68b70e2d0447b6a3890ed034b8036da9f86e7d2cef7f6884d57b0d1e", "elementvalid", "constraint-satisfied"),
            ("rmt-e2e-15g", "5f3a35757058984efb8d664c9d3a7d13c9fcb998d0f7968a9ea575d46bffafdc", "elementvalid", "constraint-violated"),
            ("rmt-e2e-15h", "a6fc844add6b6483a3108fde489e64f1f1475b69764b600a02ae81362cf32003", "elementvalid", "constraint-violated")
        })
        {
            var pin = pins[id]; Assert.Equal(sha, pin.Sha256); var rules = pin.Links.ToHashSet();
            foreach (string status in new[] { "pass", "fail", "not-run" })
            { var constraint = Assert.Single(Project(pins, Case(pin, status, string.Equals(status, "not-run", StringComparison.Ordinal) ? null : sha, pin.Attributes), "XML10-ed5", rules), e => string.Equals(Get(e, "Kind"), "VC", StringComparison.Ordinal) && string.Equals(Get(e, "Key"), key, StringComparison.Ordinal)); Expect(constraint, "Expectation", expectation); Expect(constraint, "RequiresValidation", true); }
        }
        foreach (string id in new[] { "ibm-not-wf-P68-ibm68n04.xml", "ibm-not-wf-P68-ibm68n05.xml", "ibm-not-wf-P68-ibm68n07.xml", "not-wf-sa-072", "not-wf-sa-073", "not-wf-sa-076", "not-wf-sa-077", "not-wf-sa-078", "not-wf-sa-180" })
        { Assert.True(pins[id].Named); Assert.Equal(new Rule("WFC", "wf-entdeclared"), pins[id].Links[0]); }
        foreach (var (id, suffix, category, sections, sha, expectation) in new[]
        {
            ("rmt-ns10-034", "034", "invalid", "NE05", "f8d035695aeba297ac17252602989eb2f3756b4364ee23d5e9715abf4da80719", "processor-must-not-treat-as-fatal-error"),
            ("ht-ns10-047", "047", "valid", "NE03", "9a4ca77085652c81087d1b05b279d23aa68e75e92b38cee53b458a717567d119", "constraint-satisfied"),
            ("ht-ns10-048", "048", "valid", "NE03", "6f5ef7f5b2dcf696d84749898c3e523cfd4f9e96fc8a1d95a73022ae56dd2986", "constraint-satisfied")
        })
        {
            var pin = pins[id]; Assert.Equal(sha, pin.Sha256);
            var attrs = new Dictionary<string, string>(StringComparer.Ordinal) { ["RECOMMENDATION"] = "NS1.0", ["SECTIONS"] = sections, ["URI"] = suffix + ".xml", ["ID"] = id, ["TYPE"] = category };
            foreach (string? digest in new[] { null, sha })
            { var e = Assert.Single(Project(pins, Case(pin, digest is null ? "not-run" : "pass", digest, attrs), "NS10-ed3", new HashSet<Rule> { new("NSC", "xmlReserved") })); Expect(e, "Member", "xmlconf/eduni/namespaces/1.0/" + suffix + ".xml"); Expect(e, "Catalog", "xmlconf/eduni/namespaces/1.0/rmt-ns10.xml"); Expect(e, "CatalogAttributes", attrs); Expect(e, "Expectation", expectation); Expect(e, "RequiresValidation", false); }
        }
        foreach (var (id, sha, keys) in new[]
        {
            ("id04", "dd0762f3dfc0be4c98368cdd5a5b3ad00b8bbfafe75ebd3238f9bdac9247527d", new[] { new Rule("VC", "id-default"), new Rule("VC", "elementvalid") }),
            ("id05", "64fd94120f0f5a1551a6f06ea2bcfdde543c2dcc35ef7383b04e93d5fc36165a", new[] { new Rule("VC", "id-default") }),
            ("id08", "3ab56a1a41817eda6dc7cd277b6c5961a1b46efb23e02281dae4ea1f6d81301a", new[] { new Rule("VC", "idref") }),
            ("id09", "dda7506ded4bb02835af6d8ea62a2536dda271f9af9212d3024f6b7f0a4f1c8f", new[] { new Rule("VC", "idref"), new Rule("production", "6") }),
            ("ibm-invalid-P60-ibm60i02.xml", "b97e39541df86a9492bf34816b889dd597549f630f6d860540f6e0a19adb8cb9", new[] { new Rule("VC", "FixedAttr"), new Rule("production", "60") })
        })
        {
            var pin = pins[id]; Assert.Equal(sha, pin.Sha256); Assert.Equal(keys, pin.Links); Assert.True(pin.Named); var rules = keys.ToHashSet();
            foreach (var e in Project(pins, Case(pin, "pass", sha, pin.Attributes), pin.Profile, rules))
            {
                string kind = Get(e, "Kind"), key = Get(e, "Key"); bool validation = string.Equals(kind, "VC", StringComparison.Ordinal) || string.Equals(id, "id09", StringComparison.Ordinal) && string.Equals(key, "6", StringComparison.Ordinal);
                Assert.Equal(validation, e.TryGetProperty("RequiresValidation", out var v) && v.GetBoolean());
                Expect(e, "Expectation", string.Equals(kind, "VC", StringComparison.Ordinal) ? "constraint-violated" : "production-satisfied"); Nonempty(e, "Rationale");
                if (string.Equals(kind, "production", StringComparison.Ordinal)) Expect(e, "Claim", validation ? "Reviewed fixture relevance only; nonvalidating observations cannot prove validity." : "Reviewed fixture relevance only; not general rule conformance or an execution verdict.");
            }
            foreach (var key in keys)
                Reject(() => Project(pins, Case(pin, "pass", sha, pin.Attributes), pin.Profile, rules.Where(r => r != key).Append(new Rule("WFC", key.Key)).ToHashSet()), "rule missing");
            foreach (var key in pin.Attributes!.Keys)
            { var altered = new Dictionary<string, string>(pin.Attributes, StringComparer.Ordinal) { [key] = pin.Attributes[key] + "-wrong" }; Reject(() => Project(pins, Case(pin, "pass", sha, altered), pin.Profile, rules), "catalog metadata mismatch"); }
        }
        var duplicate = pins["id04"];
        foreach (var links in new[] { new[] { duplicate.Links[0], duplicate.Links[0] }, new[] { duplicate.Links[0], duplicate.Links[1], duplicate.Links[1] } })
        {
            var changedPins = new Dictionary<string, Pin>(pins, StringComparer.Ordinal) { [duplicate.Id] = duplicate with { Links = links } };
            Reject(() => Project(changedPins, Case(duplicate, "pass", duplicate.Sha256, duplicate.Attributes), duplicate.Profile, duplicate.Links.ToHashSet()), "duplicate curated fixture rule");
        }
    }

    private static JsonElement Case(Pin pin, string status, string? sha, Dictionary<string, string>? attrs) => JsonSerializer.SerializeToElement(new { pin.Id, Status = status, InputSha256 = sha, Attributes = attrs });
    private static void Reject(Action action, string reason) => Assert.Contains(reason, Assert.ThrowsAny<XunitException>(action).Message, StringComparison.Ordinal);
}

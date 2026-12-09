using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using XmlConformance;
using static SystemTextXml.Tests.NativeDtdAuditContractTests;
using static SystemTextXml.Tests.NativeDtdCorpusAuditTests;
using static SystemTextXml.Tests.ProductionDtdCorpusAudit;

namespace SystemTextXml.Tests;

// Grouped migration of the old report-only falsifications. The already checked
// strict synthetic baseline is a private copy of the actual result, not an
// assertion of native success. Every mutation is metadata only.
internal static class NativeDtdMetadataMutations
{
    internal static int Check(JsonNode strict, DtdCasePin[] pins, JsonElement authentication)
    {
        var baseline = strict["Results"]!.AsArray();
        int rejected = 0;
        void Bad(Action<JsonNode> change)
        {
            var report = strict.DeepClone(); change(report);
            Reject(() => { var value = Element(report); CheckOriginals(value, pins, authentication, false); NativeDtdDerivedAudit.CheckControls(value, pins); });
            rejected++;
        }
        static JsonNode Row(JsonNode report, int i) => report["Results"]![i]!;
        static JsonNode Witness(JsonNode report, int i, string? route) => route switch
        {
            null => Row(report, i),
            "Syntax" or "Repaired" when i != 18 => Row(report, i)["Controls"]![route]!,
            "Omitted" => Row(report, i)["OmittedControl"]!["Observation"]!,
            _ => Row(report, i)["CompoundControls"]![route]!["Observation"]!
        };
        var actualForm = baseline[0]!["ThirdForm"]!;
        for (int i = 0; i < 32; i++)
        {
            int ordinal = i; var original = baseline[i]!;
            Bad(r => r["Results"]!.AsArray().RemoveAt(ordinal));
            Bad(r => r["Results"]!.AsArray().Add(Row(r, ordinal).DeepClone()));
            // Original, syntax and repair routes (or compound/omission routes)
            // are independent witnesses. Exercise the old shared field controls
            // on every applicable witness, not just the one named in a test.
            var routes = new List<string?> { null };
            if (original["Controls"] is JsonObject) { routes.Add("Syntax"); routes.Add("Repaired"); }
            if (i == 18) routes.AddRange(["Syntax", "DefaultOnly", "RootOnly", "Both"]);
            if (i == 19) routes.Add("Omitted");
            foreach (var route in routes)
            {
                var source = Witness(strict, i, route);
                void Field(string key, JsonNode? value) => Bad(r => Witness(r, ordinal, route)[key] = value?.DeepClone());
                Field("Id", "substituted"); Field("Expected", "not-wf"); Field("Expected", string.Equals(Text(source, "Expected"), "valid", StringComparison.Ordinal) ? "invalid" : "valid");
                Field("Status", "fail"); Field("Stage", "read-to-eof"); Field("Classification", "harness"); Field("Classification", "policy-resource"); Field("Eof", false);
                Field("Controls", new JsonObject()); Field("NonvalidatingOriginal", new JsonObject());
                if (i != 18 || route is not null) Field("CompoundControls", new JsonObject());
                if (i != 19 || route is not null) Field("OmittedControl", new JsonObject());
                if (i >= 17)
                {
                    Field("Rule", "wrong normative attribution"); Bad(r => Witness(r, ordinal, route).AsObject().Remove("Rule"));
                }
                int count = source["ValidityErrors"]!.GetValue<int>();
                // Counter agreement is not an oracle. Falsify both the claimed
                // count and its diagnostic array for every alternative 0..4.
                foreach (int alternative in new[] { 0, 1, 2, 3, 4, 9 }.Where(n => n != count))
                    Bad(r => { var w = Witness(r, ordinal, route); w["ValidityErrors"] = alternative;
                        w["Diagnostics"] = new JsonArray(Enumerable.Range(0, alternative).Select(_ => Node(new { Severity = "Error", Message = "falsified", Line = 1, Position = 1 })).ToArray()); });
                Field("ValidityErrors", true);
                Bad(r => Witness(r, ordinal, route)["Diagnostics"]!.AsArray().Add(new JsonObject { ["Severity"] = "Warning" }));
                if (count != 0)
                {
                    Field("Diagnostics", new JsonArray());
                    foreach (string severity in new[] { "Warning", "Fatal" }) Bad(r => Witness(r, ordinal, route)["Diagnostics"]![0]!["Severity"] = severity);
                    Bad(r => Witness(r, ordinal, route)["Diagnostics"]![0]!["Line"] = 0);
                    Bad(r => Witness(r, ordinal, route)["Diagnostics"]![0]!["Position"] = 0);
                }
                var requests = source["Requests"]!.AsArray();
                Field("Requests", new JsonArray(new JsonObject()));
                if (requests.Count != 0) Field("Requests", new JsonArray());
                if (requests.Count > 1) Field("Requests", new JsonArray(requests.Reverse().Select(n => n!.DeepClone()).ToArray()));
                for (int j = 0; j < requests.Count; j++)
                {
                    int index = j;
                    foreach (var (key, value) in new (string, JsonNode?)[]
                    {
                        ("Uri", "https://dtd-fixture-99.invalid/wrong.dtd"), ("Uri", Text(requests[j]!, "Uri").Replace("https:", "http:", StringComparison.Ordinal)),
                        ("Sha256", new string('0', 64)), ("Bytes", 0), ("Status", "rejected")
                    }) Bad(r => Witness(r, ordinal, route)["Requests"]![index]![key] = value?.DeepClone());
                    Bad(r => Witness(r, ordinal, route)["Requests"]!.AsArray().RemoveAt(index));
                    Bad(r => { var values = Witness(r, ordinal, route)["Requests"]!.AsArray(); values.Add(values[index]!.DeepClone()); });
                    if (i == 16)
                    {
                        string otherHash = string.Equals(route, "Repaired", StringComparison.Ordinal) ? pins[i].Dependencies[0].Sha256 : Text(original["Controls"]!, "RepairedSha256");
                        string otherStatus = string.Equals(route, "Repaired", StringComparison.Ordinal) ? "served-authenticated-bytes" : "served-derived-repair-bytes";
                        Bad(r => Witness(r, ordinal, route)["Requests"]![index]!["Sha256"] = otherHash);
                        Bad(r => Witness(r, ordinal, route)["Requests"]![index]!["Status"] = otherStatus);
                        Bad(r => Witness(r, ordinal, route)["Requests"]![index]!["Uri"] = $"https://dtd-fixture-16.invalid/{pins[16].Input.Path}");
                        Bad(r => Witness(r, ordinal, route)["Requests"]![index]!["Uri"] = $"https://dtd-fixture-15.invalid/{pins[16].Dependencies[0].Path}");
                    }
                }
                if (source["DefaultAttribute"] is JsonObject attribute)
                {
                    Field("DefaultAttribute", null);
                    foreach (var (key, value) in new (string, JsonNode?)[] { ("Name", "other"), ("Value", "other"), ("IsDefault", 1), ("IsDefault", !attribute["IsDefault"]!.GetValue<bool>()) })
                        Bad(r => Witness(r, ordinal, route)["DefaultAttribute"]![key] = value?.DeepClone());
                }
                else Field("DefaultAttribute", Node(new { Name = "a1", Value = "v1", IsDefault = true }));
                var form = source["ThirdForm"]!;
                Field("ThirdForm", new JsonObject());
                if (string.Equals(Text(form, "Classification"), "excluded", StringComparison.Ordinal))
                {
                    Field("ThirdForm", actualForm); Bad(r => Witness(r, ordinal, route)["ThirdForm"]!["Classification"] = "actual-third-form-utf8");
                }
                else
                {
                    Field("ThirdForm", baseline[7]!["ThirdForm"]);
                    foreach (var (key, value) in new (string, JsonNode?)[] { ("Classification", "historical-output"), ("Detail", "Compared to OUTPUT3."), ("Sha256", new string('0', 64)), ("Bytes", form["Bytes"]!.GetValue<int>() + 1) })
                        Bad(r => Witness(r, ordinal, route)["ThirdForm"]![key] = value?.DeepClone());
                    int length = form["Bytes"]!.GetValue<int>();
                    Bad(r => Witness(r, ordinal, route)["ThirdForm"]!["Bytes"] = JsonNode.Parse(length.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".0"));
                    // Every old literal wire falsification targets this pinned
                    // byte comparison. Use inert bytes with recomputed length
                    // and digest (including same length), not new XML payloads.
                    foreach (int size in new[] { length - 1, length, length + 1 })
                    {
                        byte[] marker = Enumerable.Repeat((byte)'x', size).ToArray();
                        Bad(r => { var f = Witness(r, ordinal, route)["ThirdForm"]!; f["Utf8Base64"] = Convert.ToBase64String(marker); f["Sha256"] = Hash(marker); f["Bytes"] = marker.Length; });
                    }
                }
            }
            if (original["Controls"] is JsonObject control)
            {
                Bad(r => Row(r, ordinal)["Controls"]!["Repair"] = "unrelated repair");
                Bad(r => Row(r, ordinal)["Controls"]!["RepairedMember"] = "ordinary-other-member");
                string hash = Text(control, "RepairedSha256");
                // Source-hash substitution and coherent alternate metadata for
                // the old single-repair counterexamples (no new XML variants).
                foreach (string alternate in new[] { new string('0', 64), pins[i].Input.Sha256, Hash("ordinary alternate repair bytes"u8.ToArray()), Text(baseline[3]!["Controls"]!, "RepairedSha256"), Text(baseline[4]!["Controls"]!, "RepairedSha256") }.Distinct(StringComparer.Ordinal).Where(h => !string.Equals(h, hash, StringComparison.Ordinal)))
                    Bad(r => { var c = Row(r, ordinal)["Controls"]!; c["RepairedSha256"] = alternate;
                        if (ordinal == 16) { c["Repaired"]!["Requests"]![0]!["Sha256"] = alternate; c["Repaired"]!["Requests"]![0]!["Bytes"] = 241; } });
                Bad(r => Row(r, ordinal)["Controls"]!["Syntax"] = control["Repaired"]!.DeepClone());
                Bad(r => Row(r, ordinal)["Controls"]!["Repaired"] = baseline[7]!.DeepClone());
                int other = i == 3 ? 4 : 3;
                Bad(r => Row(r, ordinal)["Controls"] = baseline[other]!["Controls"]!.DeepClone());
            }
            if (i != 18) Bad(r => Row(r, ordinal)["CompoundControls"] = baseline[18]!["CompoundControls"]!.DeepClone());
            if (i != 19) Bad(r => Row(r, ordinal)["OmittedControl"] = baseline[19]!["OmittedControl"]!.DeepClone());
        }
        Bad(r => r["Results"] = new JsonArray(baseline.Reverse().Select(n => n!.DeepClone()).ToArray()));
        Bad(r => { r["Results"]![11] = baseline[12]!.DeepClone(); r["Results"]![12] = baseline[11]!.DeepClone(); });
        Bad(r => Row(r, 11)["Requests"] = baseline[12]!["Requests"]!.DeepClone());
        Bad(r => Row(r, 7)["Controls"] = baseline[6]!["Controls"]!.DeepClone());
        Bad(r => r["Results"]![7] = baseline[6]!["Controls"]!["Repaired"]!.DeepClone());
        Bad(r => Row(r, 5)["Controls"] = baseline[6]!["Controls"]!.DeepClone());
        Bad(r => Row(r, 6)["Controls"] = baseline[5]!["Controls"]!.DeepClone());
        Bad(r => { var c = Row(r, 16)["Controls"]!; c["RepairedSha256"] = pins[16].Dependencies[0].Sha256;
            c["Repaired"]!["Requests"]![0]!["Sha256"] = pins[16].Dependencies[0].Sha256; });
        Bad(r => { var c = Row(r, 16)["Controls"]!; c["RepairedSha256"] = pins[16].Input.Sha256;
            c["Repaired"]!["Requests"]![0]!["Sha256"] = pins[16].Input.Sha256; c["Repaired"]!["Requests"]![0]!["Bytes"] = pins[16].Input.Length; });
        // P32 case-scoped dependency requests cannot be interchanged.
        for (int i = 13; i <= 15; i++)
        foreach (string? route in new string?[] { null, "Syntax", "Repaired" })
        {
            int ordinal = i;
            Bad(r => Witness(r, ordinal, route)["Requests"] = baseline[ordinal == 13 ? 14 : 13]!["Requests"]!.DeepClone());
        }
        // Compound/omission envelope shape and cross-cause identity.
        foreach (string route in new[] { "Syntax", "DefaultOnly", "RootOnly", "Both", "Omitted" })
        {
            JsonNode Proof(JsonNode report) => string.Equals(route, "Omitted", StringComparison.Ordinal) ? Row(report, 19)["OmittedControl"]! : Row(report, 18)["CompoundControls"]![route]!;
            Bad(r => Proof(r)["Sha256"] = new string('0', 64)); Bad(r => Proof(r)["Bytes"] = false); Bad(r => Proof(r)["Observation"] = new JsonObject());
        }
        Bad(r => Row(r, 18).AsObject().Remove("CompoundControls"));
        Bad(r => { var c = Row(r, 18)["CompoundControls"]!; var a = c["DefaultOnly"]!["Sha256"]!.DeepClone(); c["DefaultOnly"]!["Sha256"] = c["RootOnly"]!["Sha256"]!.DeepClone(); c["RootOnly"]!["Sha256"] = a; });
        Bad(r => { var a = Witness(r, 18, "DefaultOnly"); var b = Witness(r, 18, "RootOnly"); var original = a["Diagnostics"]!.DeepClone(); a["Diagnostics"] = b["Diagnostics"]!.DeepClone(); b["Diagnostics"] = original; });
        Bad(r => { var error = Witness(r, 18, "RootOnly")["Diagnostics"]![0]!; error["Position"] = error["Position"]!.GetValue<int>() + 1; });
        foreach (string[] messages in new[] { new[] { "Notation 'raw' is not declared.", "Notation 'raw' is not declared." }, new[] { "Notation 'raw' is not declared.", "Notation 'other' is not declared." }, new[] { "Notation 'raw' and 'ascii' are not declared.", "Notation is not declared." } })
            Bad(r => { for (int i = 0; i < 2; i++) Row(r, 21)["Diagnostics"]![i]!["Message"] = messages[i]; });
        return rejected;
    }

    private static string Text(JsonNode node, string name) => node[name]!.GetValue<string>();
}

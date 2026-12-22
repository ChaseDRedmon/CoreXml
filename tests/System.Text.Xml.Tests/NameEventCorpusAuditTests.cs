using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;
using XmlConformance;
using static SystemTextXml.Tests.CorpusEditionAuditTests;
using static SystemTextXml.Tests.ProductionDtdCorpusAudit;

namespace SystemTextXml.Tests;

[Collection("Selected diagnostics console")]
public sealed class NameEventCorpusAuditTests(ITestOutputHelper output)
{
    [CorpusFact, Trait("Category", "Corpus")]
    public void Legacy_name_event_profiles_preserve_exact_schema_wires_and_observational_rejections()
    {
        string repository = CorpusRepository.Root, archive = CorpusRepository.ArchivePath;
        string pins = Path.Combine(repository, "tools/XmlConformance/overlays/candidate-name-corpus-pins.json");
        var oracle = NameEventCorpusAudit.Authenticate(repository, archive, pins);
        string directory = Path.Combine(CorpusRepository.ReportRoot, "legacy-name-events-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        var profiles = NameEventCorpusAudit.LegacyProfiles; Assert.Equal(12, profiles.Length); Assert.Equal(12, profiles.Select(p => p.Schema).Distinct(StringComparer.Ordinal).Count());
        var receipts = new List<object>();
        foreach (var profile in profiles)
        {
            string path = Path.Combine(directory, profile.Schema + ".json");
            Assert.Equal(0, NameEventRoundtrip.Run(["--name-event-roundtrip", archive, pins, path, .. profile.Flags]));
            using var document = ReadReport(path, NameEventCorpusAudit.ReportLimit); var report = document.RootElement;
            NameEventCorpusAudit.Verify(report, oracle, profile.Schema);
            NameEventAuditContractTests.CheckCurrentReport(report, oracle);
            var rows = report.GetProperty("Results").EnumerateArray().ToArray();
            var counts = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
            void Count(string key, IEnumerable<JsonElement> observations) => counts.Add(key, observations.GroupBy(o => Get(o, "Classification"), StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal));
            foreach (string field in profile.Fields)
            {
                switch (field)
                {
                    case "DependencyPaths":
                        foreach (var route in rows[0].GetProperty(field).EnumerateObject()) Count(route.Name, rows.Select(r => r.GetProperty(field).GetProperty(route.Name)));
                        break;
                    case "MetadataPaths": Count(field, rows.SelectMany(r => r.GetProperty(field).EnumerateArray())); break;
                    case "MemberRoundtrip": Count(field, rows.SelectMany(r => r.GetProperty(field).EnumerateArray()).Select(o => o.GetProperty("Roundtrip"))); break;
                    default: Count(field, rows.Select(r => r.GetProperty(field))); break;
                }
            }
            if (profile.Fields.Contains("Utf8WriterRoundtrip")) Count("Utf8WriterNativeOutput", rows.Select(r => r.GetProperty("Utf8WriterRoundtrip").GetProperty("ProductionOutputReread")));
            receipts.Add(new { profile.Schema, CaseCount = rows.Length, Events = rows.Sum(r => r.GetProperty("SourceEvents").GetArrayLength()), Witnesses = rows.Sum(r => r.GetProperty("ObservedLocations").GetArrayLength()), WireBytes = rows.Sum(r => Convert.FromBase64String(Get(r, "OutputBase64")).Length), Counts = counts });
            void Refuse(int i, Action<JsonNode> mutate)
            {
                var changed = JsonNode.Parse(rows[i].GetRawText())!; mutate(changed);
                Assert.ThrowsAny<XunitException>(() => NameEventCorpusAudit.VerifyRow(JsonSerializer.SerializeToElement(changed), oracle[i], profile.Schema));
            }
            if (string.Equals(profile.Schema, "name-event-roundtrip-v1", StringComparison.Ordinal)) Refuse(0, r => r["RootMetadata"] = new JsonObject());
            if (string.Equals(profile.Schema, "name-event-roundtrip-v4", StringComparison.Ordinal)) Refuse(0, r => r["DependencyPaths"]!["LinqViaProductionReader"] = new JsonObject());
            if (string.Equals(profile.Schema, "name-event-roundtrip-scalar-v1", StringComparison.Ordinal)) Refuse(0, r => r["ScalarRoundtrip"]!["WireSha256"] = new string('0', 64));
            if (string.Equals(profile.Schema, "name-event-roundtrip-production-output-v2", StringComparison.Ordinal)) Refuse(0, r => r["ProductionOutputTextReader"]!["ReachedEof"] = true);
            if (profile.Fields.Contains("Utf8WriterRoundtrip"))
            {
                int different = Array.FindIndex(oracle, r => !string.Equals(Get(r, "WireSha256"), Get(r, "ShippingWireSha256"), StringComparison.Ordinal)); Assert.True(different >= 0);
                Refuse(different, r => r["Utf8WriterRoundtrip"]!["OutputSha256"] = Get(oracle[different], "WireSha256"));
                Refuse(different, r => r["Utf8WriterRoundtrip"]!["ProductionOutputReread"]!["OutputSha256"] = Get(oracle[different], "WireSha256"));
                if (profile.Fields.Contains("StreamWriterRoundtrip"))
                {
                    Refuse(different, r => r["StreamWriterRoundtrip"]!["Flushed"] = false);
                    Refuse(different, r => r["StreamWriterRoundtrip"]!["CompletedWriteBytes"] = oracle[different].GetProperty("WireLength").GetInt32());
                }
            }
        }
        using (var file = new FileStream(Path.Combine(directory, "summary.json"), FileMode.CreateNew)) JsonSerializer.Serialize(file, new { OracleSha256 = NameEventCorpusAudit.OracleHash, Profiles = receipts });
        output.WriteLine($"12 legacy name-event schemas, {313 * profiles.Length} original case reports, independent baseline and shipping wire identities. Reports: {directory}");
    }

    [CorpusFact, Trait("Category", "Corpus")]
    public void Public_name_events_originals_match_independent_literal_projection_and_native_controls()
    {
        string repository = CorpusRepository.Root, archive = CorpusRepository.ArchivePath;
        string pins = Path.Combine(repository, "tools/XmlConformance/overlays/candidate-name-corpus-pins.json");
        var oracle = NameEventCorpusAudit.Authenticate(repository, archive, pins);
        string directory = Path.Combine(CorpusRepository.ReportRoot, "name-events-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "public-name-events.json");
        Assert.Equal(0, NameEventRoundtrip.Run(["--name-event-roundtrip", archive, pins, path, "--public-name-evidence"]));
        using var report = ReadReport(path, NameEventCorpusAudit.ReportLimit);
        NameEventCorpusAudit.VerifyPublic(report.RootElement, oracle);
        NameEventAuditContractTests.CheckCurrentReport(report.RootElement, oracle);
        var rows = report.RootElement.GetProperty("Results").EnumerateArray().ToArray();
        var summary = new { Schema = NameEventCorpusAudit.PublicSchema, CaseCount = rows.Length, OracleSha256 = NameEventCorpusAudit.OracleHash,
            SourceEvents = rows.Sum(r => r.GetProperty("SourceEvents").GetArrayLength()), Witnesses = rows.Sum(r => r.GetProperty("ObservedLocations").GetArrayLength()),
            TypedScalars = rows.Length, TypedMembers = rows.Sum(r => r.GetProperty("MemberRoundtrip").GetArrayLength()),
            NativeOutput = Counts(rows.Select(r => r.GetProperty("NativeOutputReread"))),
            NativeWriter = Counts(rows.SelectMany(r => r.GetProperty("NativeNameControls").EnumerateArray()).Select(c => c.GetProperty("Writer"))),
            DependencyPaths = Routes(rows.Select(r => r.GetProperty("DependencyPaths"))),
            NativeDependencyPaths = Routes(rows.Select(r => r.GetProperty("DependencyPaths").GetProperty("NativeControls"))) };
        using (var file = new FileStream(Path.Combine(directory, "summary.json"), FileMode.CreateNew)) JsonSerializer.Serialize(file, summary);
        output.WriteLine($"313 authenticated public name-event originals, {summary.SourceEvents} literal events, {summary.Witnesses} non-native name witnesses, {summary.TypedMembers} member roundtrips; native controls remain observations only. Report: {path}");

        // Reject matching producer claims with a changed independent event or wire,
        // and retain the boundary between actual native failures and owned success.
        void Refuse(Action<JsonNode> mutate, int row = 0)
        {
            var copy = JsonNode.Parse(rows[row].GetRawText())!; mutate(copy);
            Assert.ThrowsAny<XunitException>(() => NameEventCorpusAudit.VerifyPublicRow(JsonSerializer.SerializeToElement(copy), oracle[row]));
        }
        Refuse(r => { r["SourceEvents"]![0]!["Value"] = "changed observation"; r["OutputEvents"] = r["SourceEvents"]!.DeepClone(); });
        Refuse(r => { r["OutputBase64"] = JsonNode.Parse(rows[1].GetProperty("OutputBase64").GetRawText()); r["OutputSha256"] = Get(rows[1], "OutputSha256"); });
        Refuse(r => r["ScalarRoundtrip"]!["ValueMatched"] = false);
        Refuse(r => r["ProductionOutputReread"]!["SuccessfulReads"] = 0);
        Refuse(r => r["DependencyPaths"]!["ProductionTextReader"]!["ReaderEOF"] = false);
        Refuse(r => { var control = r["NativeNameControls"]!.AsArray().First(c => (bool)c!["XmlConvertRejected"]!)!; control["XmlConvertRejected"] = false; });
        Refuse(r => r["Utf8WriterRoundtrip"] = new JsonObject());
        Refuse(r => r["NativeOutputReread"]!["SuccessfulReads"] = 4194304);
        int nativeRejected = Array.FindIndex(rows, r => string.Equals(Get(r.GetProperty("DependencyPaths").GetProperty("NativeControls").GetProperty("ProductionReader"), "Classification"), "rejected", StringComparison.Ordinal)); Assert.True(nativeRejected >= 0);
        Refuse(r => r["DependencyPaths"]!["NativeControls"]!["ProductionReader"]!["Exception"]!["Type"] = "System.Text.Xml.XmlProcessingException", nativeRejected);
        int bulk = Array.FindIndex(oracle, r => string.Equals(Get(r, "Cohort"), "dtd-element", StringComparison.Ordinal)); Assert.True(bulk >= 0);
        Refuse(r => { var members = r["MemberRoundtrip"]!.AsArray(); var original = members[0]!.DeepClone(); members[0] = members[1]!.DeepClone(); members[1] = original; }, bulk);
        int split = Enumerable.Range(1, oracle[0].GetProperty("Events").GetArrayLength() - 1).First(i => !oracle[0].GetProperty("CaptureBoundaries").EnumerateArray().Any(b => b.GetInt32() == i));
        Refuse(r => { var native = r["NativeOutputReread"]!; native["ObservedEventCount"] = split; native["ObservedEvents"] = JsonSerializer.SerializeToNode(oracle[0].GetProperty("Events").EnumerateArray().Take(split).ToArray()); });
        foreach (Action<JsonNode> mutate in new Action<JsonNode>[]
        {
            r => r["HistoricalReaderProvenance"]!["LegacyLogicalKeys"] = "misleading native identity",
            r => r["ReaderBackend"] = "owned-core-reader", r => r["EngineLabelSemantics"] = "unexpected routing"
        })
        {
            var header = new JsonObject(); foreach (var property in report.RootElement.EnumerateObject().Where(p => !string.Equals(p.Name, "Results", StringComparison.Ordinal))) header.Add(property.Name, JsonNode.Parse(property.Value.GetRawText()));
            mutate(header); Assert.ThrowsAny<XunitException>(() => NameEventCorpusAudit.CheckProvenance(JsonSerializer.SerializeToElement(header)));
        }
        static Dictionary<string, int> Counts(IEnumerable<JsonElement> observations) => observations.GroupBy(r => Get(r, "Classification"), StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        static Dictionary<string, Dictionary<string, int>> Routes(IEnumerable<JsonElement> routes) => routes.SelectMany(r => r.EnumerateObject().Where(p => !string.Equals(p.Name, "NativeControls", StringComparison.Ordinal)))
            .GroupBy(p => p.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => Counts(g.Select(p => p.Value)), StringComparer.Ordinal);
    }
}

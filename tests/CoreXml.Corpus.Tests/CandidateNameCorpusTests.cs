using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CoreXml.Internal.Reader;
using System.Xml;
using System.Xml.Linq;
using XmlConformance;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class CandidateNameCorpusTests
{
    private const string ManifestHash = "a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52";
    private const int ExpectedCases = 313;
    private static readonly JsonSerializerOptions s_indentedJson = new() { WriteIndented = true };

    [CorpusFact, Category("Corpus")]
    public void Fifth_edition_name_cases_match_without_policy_or_unsupported_passes()
    {
        string repository = CorpusRepository.Root;
        string root = CorpusRepository.CorpusRoot;
        string manifest = Path.Combine(root, "xmlconf.xml");
        File.Exists(manifest).ShouldBeTrue($"Missing corpus manifest: {manifest}");
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(manifest))).ToLowerInvariant().ShouldBe(ManifestHash);

        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, XmlResolver = new LocalCatalogResolver(root) };
        XDocument catalog;
        using (var reader = XmlReader.Create(manifest, settings)) catalog = XDocument.Load(reader);
        var all = Catalog.Validate(catalog);
        using var evidence = JsonDocument.Parse(File.ReadAllText(Path.Combine(repository, "tools/XmlConformance/overlays/conformance-step2-summary.json")));
        var chosenIds = evidence.RootElement.GetProperty("RemainingFailureIdsByTriageGroup").GetProperty("fifth-edition-names")
            .EnumerateArray().Select(x => x.GetString()!).ToArray();
        var ids = chosenIds.ToHashSet(StringComparer.Ordinal);
        chosenIds.Length.ShouldBe(ExpectedCases);
        ids.Count.ShouldBe(ExpectedCases);
        using var pinDocument = JsonDocument.Parse(File.ReadAllText(Path.Combine(repository, "tools/XmlConformance/overlays/candidate-name-corpus-pins.json")));
        var pins = pinDocument.RootElement.GetProperty("Cases").EnumerateArray().ToArray();
        pins.Length.ShouldBe(ExpectedCases);
        var pinsById = pins.ToDictionary(x => x.GetProperty("Id").GetString()!, StringComparer.Ordinal);
        ids.SetEquals(pinsById.Keys).ShouldBeTrue();
        var selected = all.Where(x => ids.Contains((string)x.Attribute("ID")!)).ToArray();
        selected.Length.ShouldBe(ExpectedCases);
        ids.SetEquals(selected.Select(x => (string)x.Attribute("ID")!)).ShouldBeTrue();
        selected.Select(x => (string)x.Attribute("ID")!).Distinct(StringComparer.Ordinal).Count().ShouldBe(ExpectedCases);

        var records = new List<CaseResult>();
        foreach (var test in selected)
        {
            string id = (string)test.Attribute("ID")!;
            string kind = (string)test.Attribute("TYPE")!;
            string? skip = Selection.SkipReason(kind, (string?)test.Attribute("RECOMMENDATION") ?? "",
                (string?)test.Attribute("VERSION") ?? "", (string?)test.Attribute("EDITION") ?? "",
                (string?)test.Attribute("NAMESPACE") ?? "", (string?)test.Attribute("ENTITIES") ?? "");
            skip.ShouldBeNull();
            (new[] { "valid", "invalid" }).Contains(kind, StringComparer.Ordinal).ShouldBeTrue();
            Uri baseUri = Catalog.ResolveBaseUri(manifest, test.AncestorsAndSelf().Reverse());
            string path = LocalCatalogResolver.CheckedPath(root, new Uri(baseUri, (string)test.Attribute("URI")!));
            var pin = pinsById[id];
            Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/').ShouldBe(pin.GetProperty("Path").GetString());
            byte[] bytes = File.ReadAllBytes(path);
            string sourceHash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            sourceHash.ShouldBe(pin.GetProperty("Sha256").GetString());
            // This selected corpus is BOM-free UTF8; reject any changed encoding rather than replace text.
            bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }).ShouldBeFalse();
            string text = new UTF8Encoding(false, true).GetString(bytes);
            foreach (int buffer in new[] { 1, 7, 64 })
            {
                string actual, reason = "", status = "";
                try
                {
                    using var candidate = new Utf16ConformanceXmlReader(new StringReader(text), allowDtd: true, bufferSize: buffer, historicalExperimentalSemantics: true);
                    while (candidate.Read()) { }
                    actual = "accept";
                }
                catch (ParserFailure e)
                {
                    actual = e.Code == ParserErrorCode.UnsupportedDtdProfile ? "not-run" :
                        e.Code is ParserErrorCode.DocumentLimit or ParserErrorCode.EntityLimit or ParserErrorCode.EntityNestingLimit
                        or ParserErrorCode.ElementNestingLimit or ParserErrorCode.ContentModelNestingLimit
                        or ParserErrorCode.ExternalResource or ParserErrorCode.DtdProhibited ? "policy/quota" : "reject";
                    status = e.Code == ParserErrorCode.UnsupportedDtdProfile ? "unsupported" : actual;
                    reason = e.Code + ": " + e.Message;
                }
                catch (Exception e) when (e is NotSupportedException or NotImplementedException or DecoderFallbackException)
                { actual = "unsupported"; reason = e.GetType().Name + ": " + e.Message; }
                // Nonvalidating profile accepts both 'valid' and validity-only 'invalid' documents.
                if (status.Length == 0) status = actual;
                records.Add(new CaseResult(id, buffer, kind, "accept", actual, status, reason, sourceHash));
            }
        }
        string reportDir = CorpusRepository.ReportRoot;
        Directory.CreateDirectory(reportDir);
        string reportPath = Path.Combine(reportDir, $"candidate-name-corpus-{DateTime.UtcNow:yyyyMMddTHHmmssfffZ}-{Guid.NewGuid():N}.json");
        using (var file = new FileStream(reportPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            JsonSerializer.Serialize(file, new { Profile = "Decoded BOM-free strict UTF8 XML5 name subset, nonvalidating; not a Stream/encoding or full corpus gate", Cases = ExpectedCases, Runs = records.Count, Results = records },
                s_indentedJson);
        global::NUnit.Framework.TestContext.Out.WriteLine("Candidate corpus report: " + reportPath);
        records.Count.ShouldBe(ExpectedCases * 3);
        records.ShouldAllMatch(record => (string.Equals(record.Expected, "accept", StringComparison.Ordinal) && string.Equals(record.Actual, "accept", StringComparison.Ordinal) && string.Equals(record.Status, "accept", StringComparison.Ordinal)).ShouldBeTrue(            record.Id + ": " + record.Actual + "/" + record.Status + " " + record.Reason));
    }

    private sealed record CaseResult(string Id, int Buffer, string CatalogType, string Expected, string Actual, string Status, string Reason, string SourceSha256);

}

// Corpus facts now use the shared pinned fixture, without discovery-time opt-in.
public sealed class CorpusFactAttribute : TestAttribute { }

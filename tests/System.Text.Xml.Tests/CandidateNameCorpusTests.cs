using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Xml.Internal.Reader;
using System.Xml;
using System.Xml.Linq;
using XmlConformance;
using Xunit;
using Xunit.Abstractions;

namespace SystemTextXml.Tests;

public sealed class CandidateNameCorpusTests(ITestOutputHelper output)
{
    private const string ManifestHash = "a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52";
    private const int ExpectedCases = 313;

    [CorpusFact]
    public void Fifth_edition_name_cases_match_without_policy_or_unsupported_passes()
    {
        string repository = CorpusRepository.Root;
        string root = Path.GetFullPath(Environment.GetEnvironmentVariable("STX_XML5_CORPUS_ROOT")!);
        string manifest = Path.Combine(root, "xmlconf.xml");
        Assert.True(File.Exists(manifest), $"Missing corpus manifest: {manifest}");
        Assert.Equal(ManifestHash, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(manifest))).ToLowerInvariant());

        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, XmlResolver = new LocalCatalogResolver(root) };
        XDocument catalog;
        using (var reader = XmlReader.Create(manifest, settings)) catalog = XDocument.Load(reader);
        var all = Catalog.Validate(catalog);
        using var evidence = JsonDocument.Parse(File.ReadAllText(Path.Combine(repository, "docs/evidence/conformance-step2-summary.json")));
        var chosenIds = evidence.RootElement.GetProperty("RemainingFailureIdsByTriageGroup").GetProperty("fifth-edition-names")
            .EnumerateArray().Select(x => x.GetString()!).ToArray();
        var ids = chosenIds.ToHashSet(StringComparer.Ordinal);
        Assert.Equal(ExpectedCases, chosenIds.Length);
        Assert.Equal(ExpectedCases, ids.Count);
        using var pinDocument = JsonDocument.Parse(File.ReadAllText(Path.Combine(repository, "docs/evidence/candidate-name-corpus-pins.json")));
        var pins = pinDocument.RootElement.GetProperty("Cases").EnumerateArray().ToArray();
        Assert.Equal(ExpectedCases, pins.Length);
        var pinsById = pins.ToDictionary(x => x.GetProperty("Id").GetString()!, StringComparer.Ordinal);
        Assert.True(ids.SetEquals(pinsById.Keys));
        var selected = all.Where(x => ids.Contains((string)x.Attribute("ID")!)).ToArray();
        Assert.Equal(ExpectedCases, selected.Length);
        Assert.True(ids.SetEquals(selected.Select(x => (string)x.Attribute("ID")!)));
        Assert.Equal(ExpectedCases, selected.Select(x => (string)x.Attribute("ID")!).Distinct(StringComparer.Ordinal).Count());

        var records = new List<CaseResult>();
        foreach (var test in selected)
        {
            string id = (string)test.Attribute("ID")!;
            string kind = (string)test.Attribute("TYPE")!;
            string? skip = Selection.SkipReason(kind, (string?)test.Attribute("RECOMMENDATION") ?? "",
                (string?)test.Attribute("VERSION") ?? "", (string?)test.Attribute("EDITION") ?? "",
                (string?)test.Attribute("NAMESPACE") ?? "", (string?)test.Attribute("ENTITIES") ?? "");
            Assert.Null(skip);
            Assert.Contains(kind, new[] { "valid", "invalid" });
            Uri baseUri = Catalog.ResolveBaseUri(manifest, test.AncestorsAndSelf().Reverse());
            string path = LocalCatalogResolver.CheckedPath(root, new Uri(baseUri, (string)test.Attribute("URI")!));
            var pin = pinsById[id];
            Assert.Equal(pin.GetProperty("Path").GetString(), Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/'));
            byte[] bytes = File.ReadAllBytes(path);
            string sourceHash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            Assert.Equal(pin.GetProperty("Sha256").GetString(), sourceHash);
            // This selected corpus is BOM-free UTF8; reject any changed encoding rather than replace text.
            Assert.False(bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }));
            string text = new UTF8Encoding(false, true).GetString(bytes);
            foreach (int buffer in new[] { 1, 7, 64 })
            {
                string actual, reason = "", status = "";
                try
                {
                    using var candidate = new CandidateXmlReader(new StringReader(text), allowDtd: true, bufferSize: buffer, historicalExperimentalSemantics: true);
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
                new JsonSerializerOptions { WriteIndented = true });
        output.WriteLine("Candidate corpus report: " + reportPath);
        Assert.Equal(ExpectedCases * 3, records.Count);
        Assert.All(records, record => Assert.True(record.Expected == "accept" && record.Actual == "accept" && record.Status == "accept",
            record.Id + ": " + record.Actual + "/" + record.Status + " " + record.Reason));
    }

    private sealed record CaseResult(string Id, int Buffer, string CatalogType, string Expected, string Actual, string Status, string Reason, string SourceSha256);

}

public sealed class CorpusFactAttribute : FactAttribute
{
    public CorpusFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("STX_XML5_CORPUS_ROOT")))
            Skip = "Set STX_XML5_CORPUS_ROOT to a local pinned XML corpus.";
    }
}

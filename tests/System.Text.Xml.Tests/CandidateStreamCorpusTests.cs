using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Xml.Experimental.Reader;
using System.Xml;
using System.Xml.Linq;
using XmlConformance;
using Xunit;
using Xunit.Abstractions;

namespace SystemTextXml.Tests;

public sealed class CandidateStreamCorpusTests(ITestOutputHelper output)
{
    private const string ManifestHash = "a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52";
    private const int RequiredIds = 2585;
    private const int MaxInputBytes = 16 * 1024 * 1024;
    private static readonly int[] Buffers = [1, 7, 64];

    [CorpusFact]
    public void Fifth_edition_stream_corpus_discovery_accounts_for_every_case_and_buffer()
    {
        string root = Path.GetFullPath(Environment.GetEnvironmentVariable("STX_XML5_CORPUS_ROOT")!);
        string manifest = Path.Combine(root, "xmlconf.xml");
        Assert.True(File.Exists(manifest), $"Missing corpus manifest: {manifest}");
        byte[] manifestBytes;
        using (var input = File.OpenRead(manifest))
            manifestBytes = ReadBoundedSnapshot(input, MaxInputBytes) ?? throw new InvalidDataException("Oversized catalog manifest.");
        string manifestHash = Hash(manifestBytes);
        Assert.Equal(ManifestHash, manifestHash);

        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Parse,
            XmlResolver = new LocalCatalogResolver(root),
            MaxCharactersInDocument = 32 * 1024 * 1024,
            MaxCharactersFromEntities = 16 * 1024 * 1024
        };
        XDocument catalog;
        using (var reader = XmlReader.Create(manifest, settings)) catalog = XDocument.Load(reader);
        var all = Catalog.Validate(catalog);
        var appliedOverlay = CatalogOverlay.Apply(catalog, manifest,
            Path.Combine(FindRepoRoot(), "tools/XmlConformance/overlays/w3c-20130923-paths.json"));
        var byId = all.ToDictionary(x => (string)x.Attribute("ID")!, StringComparer.Ordinal);
        Assert.Equal(RequiredIds, byId.Count);

        var records = new List<CaseResult>(RequiredIds * Buffers.Length);
        foreach (var test in byId.Values)
        {
            string id = (string)test.Attribute("ID")!;
            string kind = (string)test.Attribute("TYPE")!;
            string expected = kind switch { "valid" or "invalid" => "accept", "not-wf" => "reject", _ => "not-run" };
            string? skip = Selection.SkipReason(kind, (string?)test.Attribute("RECOMMENDATION") ?? "",
                (string?)test.Attribute("VERSION") ?? "", (string?)test.Attribute("EDITION") ?? "",
                (string?)test.Attribute("NAMESPACE") ?? "", (string?)test.Attribute("ENTITIES") ?? "");
            if (skip is not null)
            {
                records.AddRange(Buffers.Select(buffer => new CaseResult(id, buffer, kind, expected, "not-run", "catalog-skip", skip, null)));
                continue;
            }

            byte[] bytes;
            string hash;
            try
            {
                Uri baseUri = Catalog.ResolveBaseUri(manifest, test.AncestorsAndSelf().Reverse());
                string path = LocalCatalogResolver.CheckedPath(root, new Uri(baseUri, (string)test.Attribute("URI")!));
                using var input = File.OpenRead(path);
                var snapshot = ReadBoundedSnapshot(input, MaxInputBytes);
                if (snapshot is null)
                {
                    records.AddRange(Buffers.Select(buffer => new CaseResult(id, buffer, kind, expected, "not-run", "policy/quota", "physical input exceeds 16 MiB", null)));
                    continue;
                }
                bytes = snapshot;
                hash = Hash(bytes);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                records.AddRange(Buffers.Select(buffer => new CaseResult(id, buffer, kind, expected, "harness-error", "harness-error", e.GetType().Name + ": " + e.Message, null)));
                continue;
            }

            foreach (int buffer in Buffers)
            {
                try
                {
                    using var input = new MemoryStream(bytes, writable: false);
                    using var candidate = new CandidateXmlReader(input, true,
                        elementDepthLimit: 1024, bufferSize: buffer);
                    while (candidate.Read()) { }
                    records.Add(new(id, buffer, kind, expected, "accept", expected == "accept" ? "pass" : "mismatch", "", hash));
                }
                catch (ParserFailure e)
                {
                    string outcome = e.Code switch
                    {
                        ParserErrorCode.DocumentLimit or ParserErrorCode.EntityLimit or ParserErrorCode.EntityNestingLimit or
                        ParserErrorCode.ElementNestingLimit or ParserErrorCode.ContentModelNestingLimit or ParserErrorCode.ExternalResource or
                        ParserErrorCode.DtdProhibited or ParserErrorCode.LocationLimit or ParserErrorCode.UnsupportedDtdProfile => "not-run",
                        ParserErrorCode.UnsupportedEncoding => "not-run",
                        ParserErrorCode.MalformedSubset or ParserErrorCode.MalformedDocument or ParserErrorCode.TruncatedToken or
                        ParserErrorCode.InvalidEncoding or ParserErrorCode.RecursiveEntity => "reject",
                        _ => "unexpected-error"
                    };
                    string status = e.Code == ParserErrorCode.UnsupportedDtdProfile ? "unsupported" :
                        outcome == "not-run" && e.Code != ParserErrorCode.UnsupportedEncoding ? "policy/quota" :
                        outcome == "not-run" ? "unsupported" : outcome == "reject" ? (expected == "reject" ? "pass" : "mismatch") : "unexpected-error";
                    records.Add(new(id, buffer, kind, expected, outcome, status, e.Code + ": " + e.Message, hash));
                }
                catch (NotSupportedException e)
                { records.Add(new(id, buffer, kind, expected, "not-run", "unsupported", e.GetType().Name + ": " + e.Message, hash)); }
                catch (Exception e)
                { records.Add(new(id, buffer, kind, expected, "unexpected-error", "unexpected-error", e.GetType().Name + ": " + e.Message, hash)); }
            }
        }

        var counts = records.GroupBy(x => x.Status).ToDictionary(g => g.Key, g => g.Count());
        var reportPath = Path.Combine(FindRepoRoot(), "artifacts", $"candidate-stream-corpus-{DateTime.UtcNow:yyyyMMddTHHmmssfffZ}-{Guid.NewGuid():N}.json");
        Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);
        using (var file = new FileStream(reportPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            JsonSerializer.Serialize(file, new
            {
                Profile = "Bounded candidate stream discovery; nonvalidating and not a full parser conformance assertion",
                Manifest = manifest, ManifestSha256 = manifestHash, AppliedOverlay = appliedOverlay,
                Settings = new
                {
                    MaxInputBytes, Buffers,
                    Catalog = new { MaxCharactersInDocument = 32 * 1024 * 1024, MaxCharactersFromEntities = 16 * 1024 * 1024 },
                    Candidate = new { MaxCharactersInDocument = 16 * 1024 * 1024, MaxCharactersFromEntities = 1024 * 1024,
                        ElementDepthLimit = 1024, EntityDepthLimit = 64, ContentModelDepthLimit = 64 }
                },
                UniqueIds = byId.Count, Rows = records.Count, Counts = counts, Results = records
            }, new JsonSerializerOptions { WriteIndented = true });

        output.WriteLine("Candidate stream discovery report: " + reportPath);
        Assert.Equal(RequiredIds * Buffers.Length, records.Count);
        Assert.Equal(RequiredIds, records.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.DoesNotContain(records, x => x.Status is "harness-error" or "unexpected-error");
        foreach (var group in records.GroupBy(x => (x.Id, x.Buffer)))
            Assert.Single(group);
        foreach (var group in records.GroupBy(x => x.Id))
            Assert.Equal(3, group.Count());
        foreach (var group in records.GroupBy(x => x.Id))
            Assert.Single(group.Select(x => (x.Actual, x.Status)).Distinct());
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 1)]
    [InlineData(7, 6)]
    [InlineData(7, 7)]
    [InlineData(7, 8)]
    [InlineData(7, 20)]
    [InlineData(16, 1000)]
    public void Physical_snapshot_stops_at_one_excess_byte(int limit, int length)
    {
        byte[] bytes = Enumerable.Range(0, length).Select(x => (byte)x).ToArray();
        using var source = new MemoryStream(bytes);
        byte[]? snapshot = ReadBoundedSnapshot(source, limit);
        if (length <= limit) Assert.Equal(bytes, snapshot);
        else Assert.Null(snapshot);
        Assert.Equal(Math.Min(length, limit + 1), source.Position);
    }

    private static byte[]? ReadBoundedSnapshot(Stream input, int limit)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        using var snapshot = new MemoryStream();
        byte[] buffer = new byte[4096];
        while (true)
        {
            int request = (int)Math.Min(buffer.Length, (long)limit + 1 - snapshot.Length);
            int count = input.Read(buffer, 0, request);
            if (count == 0) return snapshot.ToArray();
            if (snapshot.Length + count > limit) return null;
            snapshot.Write(buffer, 0, count);
        }
    }

    private sealed record CaseResult(string Id, int Buffer, string CatalogType, string Expected, string Actual,
        string Status, string Reason, string? SourceSha256);

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static string FindRepoRoot()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "tools/XmlConformance/overlays/w3c-20130923-paths.json"))) return dir.FullName;
        throw new DirectoryNotFoundException("Repository overlay marker not found.");
    }
}

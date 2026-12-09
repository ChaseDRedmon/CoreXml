using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Xunit.Abstractions;
using XmlConformance;

namespace SystemTextXml.Tests;

[Collection("Selected diagnostics console")]
public sealed class CorpusRoundTripTests(ITestOutputHelper output)
{
    [CorpusFact, Trait("Category", "Corpus")]
    public void Production_internal_DTD_validity_originals() => ProductionDtdCorpusAudit.Run(output);

    [CorpusFact, Trait("Category", "Corpus")]
    public void Namespace_copy_originals_round_trip_through_stream_and_token_readers()
    {
        NamespaceCopyCorpusAudit.Authenticate(CorpusRepository.ArchivePath, CorpusRepository.CorpusRoot);
        string report = Report("namespace-copy");
        Assert.Equal(0, NamespaceCopy.Run(["--namespace-copy", CorpusRepository.CorpusRoot, report, "--public-reader", "--stream-output", "--sync-token-reread"]));
        using var document = ProductionDtdCorpusAudit.ReadReport(report, NamespaceCopyCorpusAudit.ReportLimit);
        var result = document.RootElement;
        NamespaceCopyCorpusAudit.Verify(result, publicReader: true, streamOutput: true, syncTokenReread: true);
        NamespaceCopyAuditContractTests.CheckArchived(result, publicReader: true, stream: true, sync: true);
        Assert.Equal("owned-core-reader", result.GetProperty("ReaderBackend").GetString());
        var rows = result.GetProperty("Results").EnumerateArray().ToArray();
        Assert.Equal(10, rows.Length);
        var signature = new StringBuilder();
        foreach (var row in rows)
        {
            var routes = row.GetProperty("Routes").EnumerateArray().ToArray();
            Assert.Equal(new[] { "stream", "nonseekable-short-read", "text-reader-strict-utf8" }, routes.Select(r => r.GetProperty("Route").GetString()), StringComparer.Ordinal);
            foreach (var route in routes)
            {
                Assert.True(route.GetProperty("Matched").GetBoolean());
                var stream = route.GetProperty("StreamOutput");
                Assert.True(stream.GetProperty("Matched").GetBoolean());
                Assert.True(stream.GetProperty("TokenReread").GetProperty("Matched").GetBoolean());
                Assert.True(stream.GetProperty("SyncTokenReread").GetProperty("Matched").GetBoolean());
                string wire = route.GetProperty("OutputBase64").GetString()!;
                string streamed = stream.GetProperty("OutputBase64").GetString()!;
                Assert.Equal(wire, streamed);
                Assert.Equal(Convert.FromBase64String(wire).Length, stream.GetProperty("DestinationLength").GetInt32());
                signature.Append(row.GetProperty("Id").GetString()).Append('\t')
                    .Append(row.GetProperty("InputSha256").GetString()).Append('\t')
                    .Append(route.GetProperty("Route").GetString()).Append('\t')
                    .Append(wire).Append('\t').Append(streamed).Append('\n');
            }
        }
        // Frozen exact wire signature of the 30 independently audited namespace-public-stream-sync rows.
        Assert.Equal("a2183a966284dfa78c5e0f620f8d2bb6cfdc317bfe20866c203b537e9e497822",
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(signature.ToString()))));
        output.WriteLine("10 original namespace documents, 30 complete copy routes including streaming and both token rereads.");
    }

    [CorpusFact, Trait("Category", "Corpus")]
    public void Namespace_copy_remaining_profiles_match_independent_root_oracle()
    {
        NamespaceCopyCorpusAudit.Authenticate(CorpusRepository.ArchivePath, CorpusRepository.CorpusRoot);
        foreach (bool publicReader in new[] { false, true })
        for (int variant = 0; variant < 3; variant++)
        {
            // The retained public-stream-sync fact already covers this profile.
            if (publicReader && variant == 2) continue;
            string report = Report($"namespace-copy-{(publicReader ? "public" : "historical")}-{variant}");
            string[] args = ["--namespace-copy", CorpusRepository.CorpusRoot, report];
            if (publicReader) args = [.. args, "--public-reader"];
            if (variant != 0) args = [.. args, "--stream-output"];
            if (variant == 2) args = [.. args, "--sync-token-reread"];
            Assert.Equal(0, NamespaceCopy.Run(args));
            using var document = ProductionDtdCorpusAudit.ReadReport(report, NamespaceCopyCorpusAudit.ReportLimit);
            NamespaceCopyCorpusAudit.Verify(document.RootElement, publicReader, streamOutput: variant != 0, syncTokenReread: variant == 2);
            NamespaceCopyAuditContractTests.CheckArchived(document.RootElement, publicReader, stream: variant != 0, sync: variant == 2);
            if (!publicReader && variant == 0)
            {
                // Agreement of claimed events is insufficient, and an existing
                // different valid root wire cannot be substituted for this case.
                var copy = JsonNode.Parse(document.RootElement.GetRawText())!;
                var route = copy["Results"]![0]!["Routes"]![0]!;
                route["SourceEvents"]![0]!["DefaultBinding"] = "different-report-binding";
                route["OutputEvents"] = route["SourceEvents"]!.DeepClone();
                Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => NamespaceCopyCorpusAudit.Verify(JsonSerializer.SerializeToElement(copy), false, false, false));
                copy = JsonNode.Parse(document.RootElement.GetRawText())!;
                copy["Results"]![0]!["Routes"]![0]!["OutputBase64"] = copy["Results"]![1]!["Routes"]![0]!["OutputBase64"]!.DeepClone();
                Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => NamespaceCopyCorpusAudit.Verify(JsonSerializer.SerializeToElement(copy), false, false, false));
                foreach (string? framework in new string?[] { null, "" })
                {
                    copy = JsonNode.Parse(document.RootElement.GetRawText())!;
                    copy["EngineIdentity"]!["Runtime"]!["Framework"] = framework;
                    Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => NamespaceCopyCorpusAudit.Verify(JsonSerializer.SerializeToElement(copy), false, false, false));
                }
            }
        }
        output.WriteLine("Five remaining namespace-copy profiles, 150 independently checked copy routes.");
    }

    private string Report(string label)
    {
        Directory.CreateDirectory(CorpusRepository.ReportRoot);
        string path = Path.Combine(CorpusRepository.ReportRoot, $"{label}-{Guid.NewGuid():N}.json");
        output.WriteLine($"Corpus report: {path}");
        return path;
    }
}

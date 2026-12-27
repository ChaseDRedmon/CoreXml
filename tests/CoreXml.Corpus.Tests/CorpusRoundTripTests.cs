using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using XmlConformance;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class CorpusRoundTripTests
{
    [CorpusFact, Category("Corpus")]
    public void Production_internal_DTD_validity_originals() => ProductionDtdCorpusAudit.Run();

    [CorpusFact, Category("Corpus")]
    public void Namespace_copy_originals_round_trip_through_stream_and_token_readers()
    {
        NamespaceCopyCorpusAudit.Authenticate(CorpusRepository.ArchivePath, CorpusRepository.CorpusRoot);
        string report = Report("namespace-copy");
        NamespaceCopy.Run(["--namespace-copy", CorpusRepository.CorpusRoot, report, "--public-reader", "--stream-output", "--sync-token-reread"]).ShouldBe(0);
        using var document = ProductionDtdCorpusAudit.ReadReport(report, NamespaceCopyCorpusAudit.ReportLimit);
        var result = document.RootElement;
        NamespaceCopyCorpusAudit.Verify(result, publicReader: true, streamOutput: true, syncTokenReread: true);
        NamespaceCopyAuditContractTests.CheckArchived(result, publicReader: true, stream: true, sync: true);
        result.GetProperty("ReaderBackend").GetString().ShouldBe("owned-core-reader");
        var rows = result.GetProperty("Results").EnumerateArray().ToArray();
        rows.Length.ShouldBe(10);
        var signature = new StringBuilder();
        foreach (var row in rows)
        {
            var routes = row.GetProperty("Routes").EnumerateArray().ToArray();
            (routes.Select(r => r.GetProperty("Route").GetString())).ToArray().ShouldBe((new[] { "stream", "nonseekable-short-read", "text-reader-strict-utf8" }).ToArray());
            foreach (var route in routes)
            {
                route.GetProperty("Matched").GetBoolean().ShouldBeTrue();
                var stream = route.GetProperty("StreamOutput");
                stream.GetProperty("Matched").GetBoolean().ShouldBeTrue();
                stream.GetProperty("TokenReread").GetProperty("Matched").GetBoolean().ShouldBeTrue();
                stream.GetProperty("SyncTokenReread").GetProperty("Matched").GetBoolean().ShouldBeTrue();
                string wire = route.GetProperty("OutputBase64").GetString()!;
                string streamed = stream.GetProperty("OutputBase64").GetString()!;
                streamed.ShouldBe(wire);
                stream.GetProperty("DestinationLength").GetInt32().ShouldBe(Convert.FromBase64String(wire).Length);
                signature.Append(row.GetProperty("Id").GetString()).Append('\t')
                    .Append(row.GetProperty("InputSha256").GetString()).Append('\t')
                    .Append(route.GetProperty("Route").GetString()).Append('\t')
                    .Append(wire).Append('\t').Append(streamed).Append('\n');
            }
        }
        // Frozen exact wire signature of the 30 independently audited namespace-public-stream-sync rows.
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(signature.ToString()))).ShouldBe("a2183a966284dfa78c5e0f620f8d2bb6cfdc317bfe20866c203b537e9e497822");
        global::NUnit.Framework.TestContext.Out.WriteLine("10 original namespace documents, 30 complete copy routes including streaming and both token rereads.");
    }

    [CorpusFact, Category("Corpus")]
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
            NamespaceCopy.Run(args).ShouldBe(0);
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
                Should.Throw<ShouldAssertException>(() => NamespaceCopyCorpusAudit.Verify(JsonSerializer.SerializeToElement(copy), false, false, false));
                copy = JsonNode.Parse(document.RootElement.GetRawText())!;
                copy["Results"]![0]!["Routes"]![0]!["OutputBase64"] = copy["Results"]![1]!["Routes"]![0]!["OutputBase64"]!.DeepClone();
                Should.Throw<ShouldAssertException>(() => NamespaceCopyCorpusAudit.Verify(JsonSerializer.SerializeToElement(copy), false, false, false));
                foreach (string? framework in new string?[] { null, "" })
                {
                    copy = JsonNode.Parse(document.RootElement.GetRawText())!;
                    copy["EngineIdentity"]!["Runtime"]!["Framework"] = framework;
                    Should.Throw<ShouldAssertException>(() => NamespaceCopyCorpusAudit.Verify(JsonSerializer.SerializeToElement(copy), false, false, false));
                }
            }
        }
        global::NUnit.Framework.TestContext.Out.WriteLine("Five remaining namespace-copy profiles, 150 independently checked copy routes.");
    }

    private string Report(string label)
    {
        Directory.CreateDirectory(CorpusRepository.ReportRoot);
        string path = Path.Combine(CorpusRepository.ReportRoot, $"{label}-{Guid.NewGuid():N}.json");
        global::NUnit.Framework.TestContext.Out.WriteLine($"Corpus report: {path}");
        return path;
    }
}

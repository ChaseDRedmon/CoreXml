using System.Text.Json;
using Xunit;
using Xunit.Abstractions;
using XmlConformance;
using static SystemTextXml.Tests.ProductionDtdCorpusAudit;

namespace SystemTextXml.Tests;

[Collection("Selected diagnostics console")]
public sealed class PublicDiagnosticCorpusTests(ITestOutputHelper output)
{
    private static readonly JsonSerializerOptions s_indentedJson = new() { WriteIndented = true };
    [CorpusFact, Trait("Category", "Corpus")]
    public void Public_original_diagnostics_are_consistent_without_normative_credit()
    {
        string directory = Path.Combine(CorpusRepository.ReportRoot, $"public-diagnostic-audit-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string manifest = Path.Combine(CorpusRepository.CorpusRoot, "xmlconf.xml");
        string ordinaryPath = Path.Combine(directory, "public-ordinary.json"), cappedPath = Path.Combine(directory, "public-capped.json");
        (var pins, _) = PublicDiagnosticCorpusAudit.Definitions();
        string[] selection = pins.Keys.Order(StringComparer.Ordinal).SelectMany(id => new[] { "--case", id }).ToArray();
        // Some historical observations remain unclassified. Exit 1 is the retained
        // producer outcome, not permission to treat the public comparison as syntax credit.
        Assert.Equal(1, SelectedDiagnostics.Run(["--diagnostics", manifest, ordinaryPath, "--canonical-overlay", "--public-candidate", .. selection]));
        Assert.Equal(1, SelectedDiagnostics.Run(["--diagnostics", manifest, cappedPath, "--canonical-overlay", "--public-candidate", "--transport-parity", .. selection]));
        using var ordinary = ReadReport(ordinaryPath, 67108864); using var capped = ReadReport(cappedPath, 67108864);
        var comparison = PublicDiagnosticCorpusAudit.Verify(ordinary.RootElement, capped.RootElement, CorpusRepository.ArchivePath, live: true);
        Expect(comparison, "Status", "report-consistency-only"); Expect(comparison, "Acceptance", "unverified");
        Expect(comparison, "NormativeAcceptance", "not-assessed-separate-gate"); Expect(comparison, "ExecutionAuthenticity", "unverified");
        Expect(comparison, "SourceBinaryProvenance", "unverified"); Expect(comparison, "OverlayHash", "report-assertion-only");
        var records = comparison.GetProperty("Results").EnumerateArray().ToArray();
        Assert.Equal(pins.Keys.Order(StringComparer.Ordinal), records.Select(r => r.GetProperty("Id").GetString()), StringComparer.Ordinal);
        // Retain actual report-only disposition, rather than silently promoting the
        // two unknown categories or requiring a fabricated passing producer exit.
        Assert.All(records, row => { Expect(row, "ObservationStatus", "unverified"); Expect(row, "OrdinaryBaselineRawAgreement", true); });
        Assert.Equal(14, records.Count(row => string.Equals(row.GetProperty("Capped").GetProperty("Gate").GetString(), "report-only-rule-corroborated", StringComparison.Ordinal)));
        Assert.Equal(2, records.Count(row => string.Equals(row.GetProperty("Capped").GetProperty("Gate").GetString(), "report-only-missing-rule-evidence", StringComparison.Ordinal)));
        foreach (var row in records)
            Assert.All(row.GetProperty("Capped").GetProperty("Transports").EnumerateArray(), route =>
            { Expect(route, "MatchesOutcomeLocation", true); Expect(route, "MatchesWording", true); });
        var record = comparison.EnumerateObject().ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal);
        record.Add("OrdinaryReportSha256", JsonSerializer.SerializeToElement(Hash(ReadBounded(ordinaryPath, 67108864))));
        record.Add("CappedReportSha256", JsonSerializer.SerializeToElement(Hash(ReadBounded(cappedPath, 67108864))));
        using var stream = new FileStream(Path.Combine(directory, "comparison.json"), FileMode.CreateNew, FileAccess.Write);
        JsonSerializer.Serialize(stream, record, s_indentedJson);
        output.WriteLine($"16 original public report-only observations and 32 capped routes; raw reports and comparison: {directory}");
    }
}

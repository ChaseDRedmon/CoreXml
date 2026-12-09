using System.Security.Cryptography;
using System.Text.Json;

namespace XmlConformance;

// These are retained-byte pins, not signatures or retrospective execution authentication.
internal static class HistoricalCatalogIdentity
{
    internal const string RawSha256 = "e9067604d2eb6277c66ec725108ec2a9c863a6f773271b408756bfc190094ee6";
    internal const string OverlaySha256 = "0054ebf2fd13167a980611c8646d4b26a88a611d5b1d4ca0c9247d0f37953beb";

    internal sealed record VerifiedBaseline(object Identity, JsonElement Report);

    internal static VerifiedBaseline Verify(string path, MatrixSnapshot snapshot,
        IReadOnlyList<Dictionary<string, string>> attributes, AppliedCatalogOverlay? overlay)
    {
        // Explicit CLI input only. Never follow Manifest or any other path in the report.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MatrixSnapshot.FileLimit) throw new InvalidDataException("Historical report exceeds byte limit.");
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new IOException("Historical report changed while snapshotting.");
        snapshot.Charge(bytes.Length);
        string hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        bool corrected = string.Equals(hash, OverlaySha256, StringComparison.Ordinal);
        if (!string.Equals(hash, RawSha256, StringComparison.Ordinal) && !corrected)
            throw new InvalidDataException("Historical report is not a named retained raw/overlay artifact.");
        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16 });
        var report = document.RootElement;
        if (corrected != (overlay is not null))
            throw new InvalidDataException("Historical raw/overlay scenario mismatch.");
        if (corrected)
        {
            var expected = report.GetProperty("AppliedOverlay");
            var actual = JsonSerializer.SerializeToElement(overlay);
            if (!JsonElement.DeepEquals(expected, actual))
                throw new InvalidDataException("Historical overlay metadata mismatch.");
        }
        var results = report.GetProperty("Results");
        if (results.GetArrayLength() != attributes.Count)
            throw new InvalidDataException("Historical case count mismatch.");
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        int ordinal = 0;
        foreach (var result in results.EnumerateArray())
        {
            var current = attributes[ordinal++];
            string id = result.GetProperty("Id").GetString()!;
            if (!ids.Add(id) || !current.TryGetValue("ID", out var currentId) || !string.Equals(currentId, id, StringComparison.Ordinal))
                throw new InvalidDataException("Historical ordered case ID mismatch at ordinal " + ordinal);
            var expected = result.GetProperty("Attributes");
            if (expected.EnumerateObject().Count() != current.Count
                || expected.EnumerateObject().Any(a => !current.TryGetValue(a.Name, out var value) || !string.Equals(value, a.Value.GetString(), StringComparison.Ordinal)))
                throw new InvalidDataException("Historical effective TEST attributes mismatch at ordinal " + ordinal);
            string status = result.GetProperty("Status").GetString()!;
            _ = result.GetProperty("Detail").GetString();
            counts[status] = counts.GetValueOrDefault(status) + 1;
        }
        var retainedCounts = report.GetProperty("Counts");
        if (retainedCounts.EnumerateObject().Count() != counts.Count
            || retainedCounts.EnumerateObject().Any(c => !counts.TryGetValue(c.Name, out int count) || count != c.Value.GetInt32()))
            throw new InvalidDataException("Historical outcome counts mismatch.");
        return new VerifiedBaseline(new
        {
            ReportSha256 = hash, RetainedArtifact = corrected ? "conformance-next-overlay.json" : "conformance-next-raw.json",
            Runtime = report.GetProperty("Runtime").GetString(), Profile = report.GetProperty("Profile").GetString(),
            Counts = counts, IdentityVerified = true, OrderedIdsVerified = true, EffectiveTestAttributesVerified = true,
            OutcomeMetadataPinned = true, PhysicalBaseUrisVerified = false, SyntaxResultsCompared = false,
            Detail = "Exact retained bytes and ordered effective TEST attributes only. Outcome metadata is pinned, not rerun or compared to matrix behavior. Physical bases, input bytes and whole-tree identity are not established; custody is not historical execution authentication."
        }, report.Clone());
    }
}

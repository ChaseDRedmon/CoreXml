using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Xml;
using System.Xml;
using XmlConformance;
using Xunit;

namespace SystemTextXml.Tests;

[Collection("Selected diagnostics console")]
public sealed class SelectedDiagnosticsCanonicalOverlayTests
{
    private const string ResourceName = "XmlConformance.overlays.w3c-20130923-paths.json";
    private const string OverlayHash = "c541968b9b80dbc2619cfc2daf6bb550b0d0fecfe7e11d9db136fe25f97df53f";
    private const string ManifestHash = "a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52";
    private const string Conflict = "XML encoding declaration contradicts the byte-order mark or signature.";

    [Fact]
    public void Canonical_overlay_is_the_actual_embedded_359_byte_resource()
    {
        byte[] bytes = ReadOverlay();
        Assert.Equal(359, bytes.Length);
        Assert.Equal(OverlayHash, Hash(bytes));
        using var document = JsonDocument.Parse(bytes);
        AssertOverlay(document.RootElement);
    }

    [CorpusFact]
    public void Canonical_overlay_reports_both_original_encoding_conflicts_without_copying_or_mutating_inputs()
    {
        string root = Path.GetFullPath(Environment.GetEnvironmentVariable("STX_XML5_CORPUS_ROOT")!);
        string manifest = Path.Combine(root, "xmlconf.xml");
        string[] originals = [manifest, Path.Combine(root, "eduni/misc/ht-bh.xml"),
            Path.Combine(root, "eduni/misc/007.xml"), Path.Combine(root, "eduni/misc/008.xml")];
        byte[][] before = originals.Select(File.ReadAllBytes).ToArray();
        Assert.Equal(ManifestHash, Hash(before[0]));
        Assert.Equal("ef18c32b7867c63ab08caf6e8fd6ce7cad08939378b3fc161443b6e34ae986c3", Hash(before[1]));
        string directory = Path.Combine(Path.GetTempPath(), "stx-canonical-diagnostics-" + Guid.NewGuid().ToString("N"));
        string report = Path.Combine(directory, "canonical-report.json");
        Directory.CreateDirectory(directory);
        try
        {
            Assert.Equal(0, SelectedDiagnostics.Run(["--diagnostics", manifest, report,
                "--canonical-overlay", "--public-candidate", "--transport-parity",
                "--case", "hst-lhs-008", "--case", "hst-lhs-007"]));
            using var document = JsonDocument.Parse(File.ReadAllBytes(report));
            var result = document.RootElement;
            Assert.Equal("selected-original-diagnostics-with-public-candidate", result.GetProperty("Mode").GetString());
            Assert.Equal(manifest, result.GetProperty("Manifest").GetString());
            Assert.Equal(ManifestHash, result.GetProperty("ManifestSha256").GetString());
            Assert.False(result.GetProperty("ExtractedCorpusVerified").GetBoolean());
            Assert.Equal(OverlayHash, result.GetProperty("OverlaySha256").GetString());
            AssertOverlay(result.GetProperty("Overlay"));
            using var embedded = JsonDocument.Parse(ReadOverlay());
            Assert.True(JsonElement.DeepEquals(embedded.RootElement, result.GetProperty("Overlay")));
            var rows = result.GetProperty("Results").EnumerateArray().ToArray();
            Assert.Equal(new[] { "hst-lhs-007", "hst-lhs-008" },
                rows.Select(row => row.GetProperty("Oracle").GetProperty("Id").GetString()).ToArray());
            AssertOriginal(rows[0], originals[2], before[2], "hst-lhs-007", "007.xml", 51,
                "0fcc1fc486096eda1651958a907dfaa8c10c9602ba2c0e506dd4db19853d68ce",
                "cca210e0893de76af4258a8e5d940985cd95e007a4ca9f15dfd2d6d73253d153", 33, 44);
            AssertOriginal(rows[1], originals[3], before[3], "hst-lhs-008", "008.xml", 86,
                "b79f9e33fed1756114406089b89d7dd77edd7d5e10512703c6d35cd1281f8783",
                "7789453dd3ec42363a55e640dae4e8cec8f4c1a5925b1cd1b5b5d9de5ff10084", 62, 39);
            Assert.Equal(new[] { report }, Directory.GetFiles(directory));
        }
        finally
        {
            File.Delete(report);
            Directory.Delete(directory);
            for (int i = 0; i < originals.Length; i++)
                Assert.Equal(before[i], File.ReadAllBytes(originals[i]));
        }
    }

    public static TheoryData<string[]> RefusedArguments => new()
    {
        new[] { "--canonical-overlay", "--canonical-overlay", "--case", "hst-lhs-007" },
        new[] { "--canonical-overlay", "--overlay", "overlay.json", "--case", "hst-lhs-007" },
        new[] { "--overlay", "overlay.json", "--canonical-overlay", "--case", "hst-lhs-007" },
        new[] { "--canonical-overlay", "ordinary-value", "--case", "hst-lhs-007" },
        new[] { "--canonical-overlay", "--case" },
        new[] { "--canonical-overlay", "--overlay" },
        new[] { "--canonical-overlay", "--public-candidate" }
    };

    [Theory]
    [MemberData(nameof(RefusedArguments))]
    public void Ordinary_invalid_option_shapes_refuse_before_missing_manifest_and_leave_outputs_untouched(string[] options)
    {
        string directory = Path.Combine(Path.GetTempPath(), "stx-canonical-arguments-" + Guid.NewGuid().ToString("N"));
        string manifest = Path.Combine(directory, "missing.xml");
        string absentReport = Path.Combine(directory, "new-report.json");
        string existingReport = Path.Combine(directory, "existing-report.json");
        byte[] sentinel = "existing report must stay untouched"u8.ToArray();
        Directory.CreateDirectory(directory);
        TextWriter previous = Console.Error;
        try
        {
            File.WriteAllBytes(existingReport, sentinel);
            foreach (string report in new[] { absentReport, existingReport })
            {
                using var error = new StringWriter();
                Console.SetError(error);
                Assert.Equal(2, SelectedDiagnostics.Run(["--diagnostics", manifest, report, .. options]));
                Assert.StartsWith("Selected diagnostics input/report error: --diagnostics <manifest>", error.ToString());
                Assert.Contains("--canonical-overlay", error.ToString());
                Assert.False(File.Exists(manifest));
                Assert.False(File.Exists(absentReport));
                Assert.Equal(sentinel, File.ReadAllBytes(existingReport));
            }
        }
        finally
        {
            Console.SetError(previous);
            File.Delete(absentReport);
            File.Delete(existingReport);
            Directory.Delete(directory);
        }
    }

    private static void AssertOriginal(JsonElement row, string path, byte[] bytes, string id, string file,
        int length, string hash, string attributesHash, int offset, int column)
    {
        Assert.Equal(length, bytes.Length);
        Assert.Equal(hash, Hash(bytes));
        Assert.Equal(path, row.GetProperty("InputPath").GetString());
        Assert.Equal(hash, row.GetProperty("InputSha256").GetString());
        var oracle = row.GetProperty("Oracle");
        Assert.Equal(id, oracle.GetProperty("Id").GetString());
        Assert.Equal("eduni/misc/" + file, oracle.GetProperty("RelativePath").GetString());
        Assert.Equal(length, oracle.GetProperty("Length").GetInt32());
        Assert.Equal(hash, oracle.GetProperty("Sha256").GetString());
        Assert.Equal(attributesHash, oracle.GetProperty("AttributesSha256").GetString());
        Assert.Equal("encoding-bom-conflict", oracle.GetProperty("Category").GetString());
        Assert.Equal(offset, oracle.GetProperty("Offset").GetInt32());
        Assert.Equal(10, oracle.GetProperty("SpanLength").GetInt32());
        var attributes = row.GetProperty("Attributes");
        Assert.Equal(id, attributes.GetProperty("ID").GetString());
        Assert.Equal(file, attributes.GetProperty("URI").GetString());
        Assert.Equal("not-wf", attributes.GetProperty("TYPE").GetString());
        Assert.Equal("4.3.3", attributes.GetProperty("SECTIONS").GetString());
        var observations = row.GetProperty("Observations").EnumerateArray().ToArray();
        Assert.Equal(2, observations.Length);
        Assert.All(observations, observation => Assert.Equal("normative-rejection-corroborated", observation.GetProperty("Outcome").GetString()));
        var legacyTransports = row.GetProperty("TransportParity").EnumerateArray().ToArray();
        Assert.Equal(4, legacyTransports.Length);
        Assert.All(legacyTransports, transport => Assert.True(transport.GetProperty("MatchesBaseline").GetBoolean()));
        var controls = row.GetProperty("DecodedControls").EnumerateArray().ToArray();
        Assert.Equal(2, controls.Length);
        Assert.All(controls, control => Assert.Equal("accepted-decoded-control", control.GetProperty("Outcome").GetString()));

        var candidate = row.GetProperty("PublicCandidate");
        Assert.Equal("report-only-rule-corroborated", candidate.GetProperty("Gate").GetString());
        Assert.Equal(new[] { "Fresh independent review and coordinator-authorized runtime qualification." },
            candidate.GetProperty("MissingEvidence").EnumerateArray().Select(value => value.GetString()).ToArray());
        var baseline = candidate.GetProperty("Observation");
        Assert.Equal("public-candidate-original-byte-stream-strict-utf8-utf16", baseline.GetProperty("Engine").GetString());
        Assert.Equal("rejected", baseline.GetProperty("Outcome").GetString());
        Assert.Equal(JsonValueKind.Null, baseline.GetProperty("PolicyReason").ValueKind);
        Assert.Equal("encoding-bom-conflict", baseline.GetProperty("Category").GetString());
        Assert.Equal("exact-owned-public-diagnostic: " + Conflict, baseline.GetProperty("DiagnosticBasis").GetString());
        var error = baseline.GetProperty("Error");
        AssertPublicError(error, typeof(XmlProcessingException).FullName!, column);
        AssertPublicError(error.GetProperty("Cause"), "System.Text.Xml.Internal.Reader.ParserFailure", column);
        Assert.Equal(JsonValueKind.Null, error.GetProperty("Cause").GetProperty("Cause").ValueKind);
        var transports = candidate.GetProperty("Transports").EnumerateArray().ToArray();
        Assert.Equal(new[] { 1, 7 }, transports.Select(transport => transport.GetProperty("MaxReadSize").GetInt32()).ToArray());
        Assert.All(transports, transport =>
        {
            Assert.InRange(transport.GetProperty("BytesDelivered").GetInt64(), 1L, (long)length);
            Assert.True(transport.GetProperty("ReadCalls").GetInt64() > 0);
            Assert.True(transport.GetProperty("MatchesOutcomeLocation").GetBoolean());
            Assert.True(transport.GetProperty("MatchesWording").GetBoolean());
            Assert.True(JsonElement.DeepEquals(baseline, transport.GetProperty("Observation")));
        });
    }

    private static void AssertPublicError(JsonElement error, string type, int column)
    {
        Assert.Equal(type, error.GetProperty("ExceptionType").GetString());
        Assert.Equal(new XmlProcessingException(null).HResult, error.GetProperty("HResult").GetInt32());
        Assert.Equal(1, error.GetProperty("Line").GetInt32());
        Assert.Equal(column, error.GetProperty("Column").GetInt32());
        Assert.Equal(JsonValueKind.Null, error.GetProperty("SourceUri").ValueKind);
        Assert.Equal(new XmlProcessingException(Conflict, null, 1, column).Message, error.GetProperty("Message").GetString());
    }

    private static void AssertOverlay(JsonElement overlay)
    {
        Assert.Equal(new[] { "FromBaseUri", "ManifestSha256", "Reason", "ToBaseUri" },
            overlay.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray());
        Assert.Equal(ManifestHash, overlay.GetProperty("ManifestSha256").GetString());
        Assert.Equal("eduni/namespaces/misc/", overlay.GetProperty("FromBaseUri").GetString());
        Assert.Equal("eduni/misc/", overlay.GetProperty("ToBaseUri").GetString());
        Assert.Equal("The 20130923 root catalog points its misc TESTCASES at eduni/namespaces/misc/, but the eduni-misc entity and all nine inputs reside in eduni/misc/. Change only xml:base in memory.",
            overlay.GetProperty("Reason").GetString());
    }

    private static byte[] ReadOverlay()
    {
        using var input = typeof(SelectedDiagnostics).Assembly.GetManifestResourceStream(ResourceName);
        Assert.NotNull(input);
        using var output = new MemoryStream();
        input.CopyTo(output);
        return output.ToArray();
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}

[CollectionDefinition("Selected diagnostics console", DisableParallelization = true)]
public sealed class SelectedDiagnosticsConsoleCollection;

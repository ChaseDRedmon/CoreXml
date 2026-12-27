using System.Security.Cryptography;
using System.Text.Json;
using CoreXml;
using System.Xml;
using XmlConformance;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class SelectedDiagnosticsCanonicalOverlayTests
{
    private const string ResourceName = "XmlConformance.overlays.w3c-20130923-paths.json";
    private const string OverlayHash = "c541968b9b80dbc2619cfc2daf6bb550b0d0fecfe7e11d9db136fe25f97df53f";
    private const string ManifestHash = "a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52";
    private const string Conflict = "XML encoding declaration contradicts the byte-order mark or signature.";

    [Test]
    public void Canonical_overlay_is_the_actual_embedded_359_byte_resource()
    {
        byte[] bytes = ReadOverlay();
        bytes.Length.ShouldBe(359);
        Hash(bytes).ShouldBe(OverlayHash);
        using var document = JsonDocument.Parse(bytes);
        AssertOverlay(document.RootElement);
    }

    [CorpusFact, Category("Corpus")]
    public void Canonical_overlay_reports_both_original_encoding_conflicts_without_copying_or_mutating_inputs()
    {
        string root = CorpusRepository.CorpusRoot;
        string manifest = Path.Combine(root, "xmlconf.xml");
        string[] originals = [manifest, Path.Combine(root, "eduni/misc/ht-bh.xml"),
            Path.Combine(root, "eduni/misc/007.xml"), Path.Combine(root, "eduni/misc/008.xml")];
        byte[][] before = originals.Select(File.ReadAllBytes).ToArray();
        Hash(before[0]).ShouldBe(ManifestHash);
        Hash(before[1]).ShouldBe("ef18c32b7867c63ab08caf6e8fd6ce7cad08939378b3fc161443b6e34ae986c3");
        string directory = Path.Combine(Path.GetTempPath(), "stx-canonical-diagnostics-" + Guid.NewGuid().ToString("N"));
        string report = Path.Combine(directory, "canonical-report.json");
        Directory.CreateDirectory(directory);
        try
        {
            SelectedDiagnostics.Run(["--diagnostics", manifest, report,
                "--canonical-overlay", "--public-candidate", "--transport-parity",
                "--case", "hst-lhs-008", "--case", "hst-lhs-007"]).ShouldBe(0);
            using var document = JsonDocument.Parse(File.ReadAllBytes(report));
            var result = document.RootElement;
            result.GetProperty("Mode").GetString().ShouldBe("selected-original-diagnostics-with-public-candidate");
            result.GetProperty("Manifest").GetString().ShouldBe(manifest);
            result.GetProperty("ManifestSha256").GetString().ShouldBe(ManifestHash);
            result.GetProperty("ExtractedCorpusVerified").GetBoolean().ShouldBeFalse();
            result.GetProperty("OverlaySha256").GetString().ShouldBe(OverlayHash);
            AssertOverlay(result.GetProperty("Overlay"));
            using var embedded = JsonDocument.Parse(ReadOverlay());
            JsonElement.DeepEquals(embedded.RootElement, result.GetProperty("Overlay")).ShouldBeTrue();
            var rows = result.GetProperty("Results").EnumerateArray().ToArray();
            rows.Select(row => row.GetProperty("Oracle").GetProperty("Id").GetString()).ToArray().ShouldBe(new[] { "hst-lhs-007", "hst-lhs-008" });
            AssertOriginal(rows[0], originals[2], before[2], "hst-lhs-007", "007.xml", 51,
                "0fcc1fc486096eda1651958a907dfaa8c10c9602ba2c0e506dd4db19853d68ce",
                "cca210e0893de76af4258a8e5d940985cd95e007a4ca9f15dfd2d6d73253d153", 33, 44);
            AssertOriginal(rows[1], originals[3], before[3], "hst-lhs-008", "008.xml", 86,
                "b79f9e33fed1756114406089b89d7dd77edd7d5e10512703c6d35cd1281f8783",
                "7789453dd3ec42363a55e640dae4e8cec8f4c1a5925b1cd1b5b5d9de5ff10084", 62, 39);
            Directory.GetFiles(directory).ShouldBe(new[] { report });
        }
        finally
        {
            File.Delete(report);
            Directory.Delete(directory);
            for (int i = 0; i < originals.Length; i++)
                File.ReadAllBytes(originals[i]).ShouldBe(before[i]);
        }
    }

    public static IEnumerable<TestCaseData> RefusedArguments =>
    [
        new((object)new[] { "--canonical-overlay", "--canonical-overlay", "--case", "hst-lhs-007" }),
        new((object)new[] { "--canonical-overlay", "--overlay", "overlay.json", "--case", "hst-lhs-007" }),
        new((object)new[] { "--overlay", "overlay.json", "--canonical-overlay", "--case", "hst-lhs-007" }),
        new((object)new[] { "--canonical-overlay", "ordinary-value", "--case", "hst-lhs-007" }),
        new((object)new[] { "--canonical-overlay", "--case" }),
        new((object)new[] { "--canonical-overlay", "--overlay" }),
        new((object)new[] { "--canonical-overlay", "--public-candidate" })
    ];
    [TestCaseSource(nameof(RefusedArguments))]
    public void Ordinary_invalid_option_shapes_refuse_before_missing_manifest_and_leave_outputs_untouched(string[] options)
    {
        string directory = Path.Combine(Path.GetTempPath(), "stx-canonical-arguments-" + Guid.NewGuid().ToString("N"));
        string manifest = Path.Combine(directory, "missing.xml");
        string absentReport = Path.Combine(directory, "new-report.json");
        string existingReport = Path.Combine(directory, "existing-report.json");
        byte[] sentinel = "existing report must stay untouched"u8.ToArray();
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllBytes(existingReport, sentinel);
            foreach (string report in new[] { absentReport, existingReport })
            {
                using var error = new StringWriter();
                SelectedDiagnostics.Run(["--diagnostics", manifest, report, .. options], error).ShouldBe(2);
                error.ToString().ShouldStartWith("Selected diagnostics input/report error: --diagnostics <manifest>",Shouldly.Case.Sensitive);
                error.ToString().ShouldContain("--canonical-overlay",Shouldly.Case.Sensitive);
                File.Exists(manifest).ShouldBeFalse();
                File.Exists(absentReport).ShouldBeFalse();
                File.ReadAllBytes(existingReport).ShouldBe(sentinel);
            }
        }
        finally
        {
            File.Delete(absentReport);
            File.Delete(existingReport);
            Directory.Delete(directory);
        }
    }

    private static void AssertOriginal(JsonElement row, string path, byte[] bytes, string id, string file,
        int length, string hash, string attributesHash, int offset, int column)
    {
        bytes.Length.ShouldBe(length);
        Hash(bytes).ShouldBe(hash);
        row.GetProperty("InputPath").GetString().ShouldBe(path);
        row.GetProperty("InputSha256").GetString().ShouldBe(hash);
        var oracle = row.GetProperty("Oracle");
        oracle.GetProperty("Id").GetString().ShouldBe(id);
        oracle.GetProperty("RelativePath").GetString().ShouldBe("eduni/misc/" + file);
        oracle.GetProperty("Length").GetInt32().ShouldBe(length);
        oracle.GetProperty("Sha256").GetString().ShouldBe(hash);
        oracle.GetProperty("AttributesSha256").GetString().ShouldBe(attributesHash);
        oracle.GetProperty("Category").GetString().ShouldBe("encoding-bom-conflict");
        oracle.GetProperty("Offset").GetInt32().ShouldBe(offset);
        oracle.GetProperty("SpanLength").GetInt32().ShouldBe(10);
        var attributes = row.GetProperty("Attributes");
        attributes.GetProperty("ID").GetString().ShouldBe(id);
        attributes.GetProperty("URI").GetString().ShouldBe(file);
        attributes.GetProperty("TYPE").GetString().ShouldBe("not-wf");
        attributes.GetProperty("SECTIONS").GetString().ShouldBe("4.3.3");
        var observations = row.GetProperty("Observations").EnumerateArray().ToArray();
        observations.Length.ShouldBe(2);
        observations.ShouldAllMatch(observation => observation.GetProperty("Outcome").GetString().ShouldBe("normative-rejection-corroborated"));
        var legacyTransports = row.GetProperty("TransportParity").EnumerateArray().ToArray();
        legacyTransports.Length.ShouldBe(4);
        legacyTransports.ShouldAllMatch(transport => transport.GetProperty("MatchesBaseline").GetBoolean().ShouldBeTrue());
        var controls = row.GetProperty("DecodedControls").EnumerateArray().ToArray();
        controls.Length.ShouldBe(2);
        controls.ShouldAllMatch(control => control.GetProperty("Outcome").GetString().ShouldBe("accepted-decoded-control"));

        var candidate = row.GetProperty("PublicCandidate");
        candidate.GetProperty("Gate").GetString().ShouldBe("report-only-rule-corroborated");
        candidate.GetProperty("MissingEvidence").EnumerateArray().Select(value => value.GetString()).ToArray().ShouldBe(new[] { "Fresh independent review and coordinator-authorized runtime qualification." });
        var baseline = candidate.GetProperty("Observation");
        baseline.GetProperty("Engine").GetString().ShouldBe("public-candidate-original-byte-stream-strict-utf8-utf16");
        baseline.GetProperty("Outcome").GetString().ShouldBe("rejected");
        baseline.GetProperty("PolicyReason").ValueKind.ShouldBe(JsonValueKind.Null);
        baseline.GetProperty("Category").GetString().ShouldBe("encoding-bom-conflict");
        baseline.GetProperty("DiagnosticBasis").GetString().ShouldBe("exact-owned-public-diagnostic: " + Conflict);
        var error = baseline.GetProperty("Error");
        AssertPublicError(error, typeof(XmlProcessingException).FullName!, column);
        AssertPublicError(error.GetProperty("Cause"), "CoreXml.Internal.Reader.ParserFailure", column);
        error.GetProperty("Cause").GetProperty("Cause").ValueKind.ShouldBe(JsonValueKind.Null);
        var transports = candidate.GetProperty("Transports").EnumerateArray().ToArray();
        transports.Select(transport => transport.GetProperty("MaxReadSize").GetInt32()).ToArray().ShouldBe(new[] { 1, 7 });
        transports.ShouldAllMatch(transport =>
        {
            transport.GetProperty("BytesDelivered").GetInt64().ShouldBeInRange(1L,(long)length);
            (transport.GetProperty("ReadCalls").GetInt64() > 0).ShouldBeTrue();
            transport.GetProperty("MatchesOutcomeLocation").GetBoolean().ShouldBeTrue();
            transport.GetProperty("MatchesWording").GetBoolean().ShouldBeTrue();
            JsonElement.DeepEquals(baseline, transport.GetProperty("Observation")).ShouldBeTrue();
        });
    }

    private static void AssertPublicError(JsonElement error, string type, int column)
    {
        error.GetProperty("ExceptionType").GetString().ShouldBe(type);
        error.GetProperty("HResult").GetInt32().ShouldBe(new XmlProcessingException(null).HResult);
        error.GetProperty("Line").GetInt32().ShouldBe(1);
        error.GetProperty("Column").GetInt32().ShouldBe(column);
        error.GetProperty("SourceUri").ValueKind.ShouldBe(JsonValueKind.Null);
        error.GetProperty("Message").GetString().ShouldBe(new XmlProcessingException(Conflict, null, 1, column).Message);
    }

    private static void AssertOverlay(JsonElement overlay)
    {
        overlay.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray().ShouldBe(new[] { "FromBaseUri", "ManifestSha256", "Reason", "ToBaseUri" });
        overlay.GetProperty("ManifestSha256").GetString().ShouldBe(ManifestHash);
        overlay.GetProperty("FromBaseUri").GetString().ShouldBe("eduni/namespaces/misc/");
        overlay.GetProperty("ToBaseUri").GetString().ShouldBe("eduni/misc/");
        overlay.GetProperty("Reason").GetString().ShouldBe("The 20130923 root catalog points its misc TESTCASES at eduni/namespaces/misc/, but the eduni-misc entity and all nine inputs reside in eduni/misc/. Change only xml:base in memory.");
    }

    private static byte[] ReadOverlay()
    {
        using var input = typeof(SelectedDiagnostics).Assembly.GetManifestResourceStream(ResourceName);
        input.ShouldNotBeNull();
        using var output = new MemoryStream();
        input.CopyTo(output);
        return output.ToArray();
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}

using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CoreXml;
using XmlConformance;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// Independent synthetic oracles from archived xmlconf/sun/cxml.html (5683 bytes), SHA-256:
// a75352767f0b5725b8586dff2939f795cb221ffa199398b17693e56e5d7bb8fc
// CanonXML2 ::= DTD2? CanonXML; CanonXML ::= Pi* element Pi*.
// Pi always has a space after Name, even with empty data. DTD2 precedes ALL PIs.
// These are not replacements for P29's original OUTPUT (which must remain unchanged).
public sealed class CanonicalSubsetPiTests
{
    [Test]
    public void Ordinary_reader_does_not_expose_subset_PIs_as_document_nodes()
    {
        using var input = new StringReader("<?before?><!DOCTYPE r [<?hidden?>]><r><?inside?></r><?after?>");
        using var reader = new CoreXml.Internal.Reader.StandardXmlReader(input, allowDtd: true, historicalExperimentalSemantics: true);
        var names = new List<string>();
        while (reader.Read())
            if (reader.NodeType == CoreXml.CoreXmlNodeType.ProcessingInstruction) names.Add(reader.Name);
        (names).ToArray().ShouldBe((new[] { "before", "inside", "after" }).ToArray());
    }

    public static IEnumerable<TestCaseData> SecondFormCases =>
    [
        new(
            "<?xml version='1.0'?><?before one?><?beforeEmpty?>"
                + "<!DOCTYPE r [<?subsetFirst α?><!ELEMENT r ANY><?subsetEmpty?>"
                + "<!-- <?comment fake?> --><!ENTITY unused '<?literal fake?>'>"
                + "<?subsetLast omega?>]><?after two?><r><?inside three?><x/><?insideEmpty?></r><?tail four?><?tailEmpty?>",
            "<?before one?><?beforeEmpty ?><?subsetFirst α?><?subsetEmpty ?><?subsetLast omega?>"
                + "<?after two?><r><?inside three?><x></x><?insideEmpty ?></r><?tail four?><?tailEmpty ?>"
        ),
        new(
            "<?xml version='1.0'?><?before one?><?beforeEmpty?>"
                + "<!DOCTYPE r [<?subsetFirst α?><!NOTATION z PUBLIC 'zeta'><?subsetEmpty?>"
                + "<!-- <?comment fake?> --><!ENTITY unused '<?literal fake?>'>"
                + "<!NOTATION a PUBLIC 'alpha'><?subsetLast omega?>]>"
                + "<?after two?><r><?inside three?><x/><?insideEmpty?></r><?tail four?><?tailEmpty?>",
            "<!DOCTYPE r [\n<!NOTATION a PUBLIC 'alpha'>\n<!NOTATION z PUBLIC 'zeta'>\n]>\n"
                + "<?before one?><?beforeEmpty ?><?subsetFirst α?><?subsetEmpty ?><?subsetLast omega?>"
                + "<?after two?><r><?inside three?><x></x><?insideEmpty ?></r><?tail four?><?tailEmpty ?>"
        )
    ];
    [TestCaseSource(nameof(SecondFormCases))]
    public void Literal_second_form_preserves_every_pi_in_order(string input, string expected)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(expected);
        Render(input, bytes.Length).ShouldBe(bytes);
        JsonElement row = RunCli(input, bytes, 0);
        row.GetProperty("Status").GetString().ShouldBe("pass");
        AssertIdentity(row.GetProperty("Actual"), bytes);
        row.GetProperty("FirstDifferingByte").ValueKind.ShouldBe(JsonValueKind.Null);
    }
    [TestCaseSource(nameof(SecondFormCases))]
    public void One_byte_short_budget_never_returns_partial_output(string input, string expected)
    {
        // α ensures this measures UTF-8 bytes, not UTF-16 characters.
        byte[]? actual = null;
        var error = ShouldlyTestExtensions.ShouldThrowExact<TargetInvocationException>(() =>
            actual = Render(input, Encoding.UTF8.GetByteCount(expected) - 1));
        actual.ShouldBeNull();
        error.InnerException.ShouldBeAssignableTo<IOException>();
        error.InnerException!.GetType().FullName.ShouldBe("XmlConformance.CanonicalResourceLimitException");
        error.InnerException.Message.ShouldBe("Canonical output byte limit.");
    }
    [TestCase("<?before ok?><!DOCTYPE r [<?subset ok?>")]
    [TestCase("<?before ok?><!DOCTYPE r [<?subset ok?><!NOTATION n PUBLIC 'n'>")]
    [TestCase("<?before ok?><!DOCTYPE r [<?subset ok?><?unfinished")]
    [TestCase("<?before ok?><!DOCTYPE r [<?subset ok?><!-- unfinished")]
    [TestCase("<?before ok?><!DOCTYPE r [<?subset ok?><!ENTITY e 'unfinished")]
    [TestCase("<?before ok?><!DOCTYPE r [<?subset ok?><!ELEMENT >]><r/>")]
    [TestCase("<?before ok?><!DOCTYPE r [<?subset ok?><?xml forbidden?>]><r/>")]
    public void Malformed_or_truncated_subset_exposes_no_canonical_output(string input)
    {
        byte[]? actual = null;
        var error = ShouldlyTestExtensions.ShouldThrowExact<TargetInvocationException>(() => actual = Render(input, 4096));
        error.InnerException.ShouldBeOfType<CoreXml.Internal.Reader.ParserFailure>();
        actual.ShouldBeNull();
        JsonElement row = RunCli(input, "unused"u8.ToArray(), 1);
        row.GetProperty("Status").GetString().ShouldBe("parse-error");
        row.GetProperty("Actual").ValueKind.ShouldBe(JsonValueKind.Null);
        row.GetProperty("FirstDifferingByte").ValueKind.ShouldBe(JsonValueKind.Null);
        string.IsNullOrWhiteSpace(row.GetProperty("Detail").GetString()).ShouldBeFalse();
    }

    private static byte[] Render(string input, int budget)
    {
        MethodInfo method = typeof(Catalog).Assembly.GetType("XmlConformance.CandidateCanonicalOutput", true)!
            .GetMethod("Render", BindingFlags.Public | BindingFlags.Static)!;
        return (byte[])method.Invoke(null,
            [new ReadOnlyMemory<byte>(Encoding.UTF8.GetBytes(input)), budget, true, "input.xml", null])!;
    }

    private static JsonElement RunCli(string input, byte[] expected, int exit)
    {
        string rawRoot = Path.Combine(Path.GetTempPath(), "stx-subset-pi-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rawRoot);
        XmlPathConfinementResult canonical = XmlPathConfinement.CanonicalizeRoot(rawRoot, XmlSymlinkRootPolicy.ResolveCanonical);
        string root = canonical.IsValid && canonical.CanonicalPath is not null ? canonical.CanonicalPath : rawRoot;
        string manifest = Path.Combine(root, "catalog.xml");
        string report = Path.Combine(root, "report.json");
        try
        {
            File.WriteAllBytes(Path.Combine(root, "input.xml"), Encoding.UTF8.GetBytes(input));
            File.WriteAllBytes(Path.Combine(root, "expected.bin"), expected);
            File.WriteAllText(manifest,
                "<TESTSUITE><TEST ID='subset-pi' TYPE='valid' URI='input.xml' OUTPUT='expected.bin'/></TESTSUITE>");
            string[] args = ["--canonical-dtd", manifest, report, "--case", "subset-pi", "OUTPUT"];
            ((int)typeof(Catalog).Assembly.EntryPoint!.Invoke(null, [args])!).ShouldBe(exit);
            using var document = JsonDocument.Parse(File.ReadAllBytes(report));
            AssertIdentity(document.RootElement.GetProperty("ManifestIdentity"), File.ReadAllBytes(manifest));
            var rows = document.RootElement.GetProperty("Results");
            rows.GetArrayLength().ShouldBe(1);
            JsonElement row = rows[0];
            row.GetProperty("Id").GetString().ShouldBe("subset-pi");
            row.GetProperty("Attribute").GetString().ShouldBe("OUTPUT");
            AssertIdentity(row.GetProperty("Input"), Encoding.UTF8.GetBytes(input));
            AssertIdentity(row.GetProperty("Expected"), expected);
            return row.Clone();
        }
        finally
        {
            foreach (string name in new[] { "input.xml", "expected.bin", "catalog.xml", "report.json" })
                File.Delete(Path.Combine(root, name));
            Directory.Delete(root);
        }
    }

    private static void AssertIdentity(JsonElement identity, byte[] bytes)
    {
        identity.GetProperty("Length").GetInt32().ShouldBe(bytes.Length);
        identity.GetProperty("Sha256").GetString().ShouldBe(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
    }
}

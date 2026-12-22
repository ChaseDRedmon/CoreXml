using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using CoreXml;
using XmlConformance;
using Xunit;

namespace CoreXml.Tests;

// Synthetic local controls only. Literals follow xmltest Second Form, not W3C C14N.
// Expected bytes are never obtained from the candidate or an XML writer.
public sealed class CanonicalComparisonTests
{
    [Theory]
    [InlineData("<r/>", "<r></r>")]
    [InlineData("<?xml version='1.0'?><!--before--><?empty?><r><![CDATA[<&\"]]><!--gone--></r><?tail data?>",
        "<?empty ?><r>&lt;&amp;&quot;</r><?tail data?>")]
    [InlineData("<p:r xmlns:z='urn:a' z:a='2' xmlns:p='urn:z' p:z='1' a='0'/>",
        "<p:r a=\"0\" p:z=\"1\" xmlns:p=\"urn:z\" xmlns:z=\"urn:a\" z:a=\"2\"></p:r>")]
    [InlineData("<r a='x\r\ny\tz&#9;&#10;&#13;&quot;&lt;&amp;&gt;'>x\r\ny\tz&#13;&#9;&gt;</r>",
        "<r a=\"x y z&#9;&#10;&#13;&quot;&lt;&amp;&gt;\">x&#10;y&#9;z&#13;&#9;&gt;</r>")]
    [InlineData("<r \U00010000='s' \uF900='b' aa='2' a='1'/>",
        "<r a=\"1\" aa=\"2\" \uF900=\"b\" \U00010000=\"s\"></r>")]
    public void Literal_second_form_goldens(string input, string expected)
    {
        using var files = new LocalCatalog(input, expected);
        var row = files.Run(0);
        AssertRow(row, input, expected, expected, "pass", null);
    }

    [Theory]
    [InlineData("<r></x>", 5)] // Equal prefix, then a changed byte.
    [InlineData("<r></r", 6)] // Expected EOF first.
    [InlineData("<r></r>!", 7)] // Actual EOF first; expected is deliberately not XML.
    [InlineData("", 0)]
    public void Raw_expected_bytes_and_first_difference_include_eof(string expected, int offset)
    {
        using var files = new LocalCatalog("<r/>", expected);
        AssertRow(files.Run(1), "<r/>", expected, "<r></r>", "mismatch", offset);
    }

    [Theory]
    [InlineData("<r><x></r>", "parse-error")]
    [InlineData("<r/><!--", "parse-error")] // No provisional output survives bad EOF.
    [InlineData("<!DOCTYP r><r/>", "parse-error")]
    [InlineData("<?xml version='1.1'?><r/>", "unsupported")]
    [InlineData("<?xml version='1.0' encoding='ISO-8859-1'?><r/>", "unsupported")]
    [InlineData("<!DOCTYPE r><r/>", "unsupported")]
    public void Syntax_errors_are_distinct_from_unsupported_profiles(string input, string status)
    {
        using var files = new LocalCatalog(input, "<r></r>");
        var row = files.Run(1);
        AssertFailure(row, status);
        Identity(row.GetProperty("Input"), Encoding.UTF8.GetBytes(input));
        Identity(row.GetProperty("Expected"), "<r></r>"u8.ToArray());
    }

    [Fact]
    public void Output3_is_not_evaluated_and_missing_output3_never_falls_back()
    {
        using var files = new LocalCatalog("<r/>", "<r></r>");
        AssertFailure(files.Run(1, "synthetic", "OUTPUT3"), "invalid-selection");
        files.Test.SetAttributeValue("OUTPUT3", "expected.bin");
        files.Save();
        var row = files.Run(1, "synthetic", "OUTPUT3");
        AssertFailure(row, "output3-not-evaluated");
        Identity(row.GetProperty("Expected"), "<r></r>"u8.ToArray());
    }

    [Theory]
    [InlineData("Synthetic")]
    [InlineData("missing")]
    public void Selection_is_exact(string id)
    {
        using var files = new LocalCatalog("<r/>", "<r></r>");
        AssertFailure(files.Run(1, id), "invalid-selection");
    }

    [Fact]
    public void Duplicate_catalog_ids_and_duplicate_selection_pairs_fail_closed()
    {
        using var files = new LocalCatalog("<r/>", "<r></r>");
        files.Document.Root!.Add(new XElement(files.Test));
        files.Save();
        AssertFailure(files.Run(1), "invalid-selection");
        Assert.Equal(2, files.Invoke("--case", "synthetic", "OUTPUT", "--case", "synthetic", "OUTPUT"));
        Assert.False(File.Exists(files.Report));
    }

    [Fact]
    public void Output_and_output3_are_distinct_explicit_selections()
    {
        using var files = new LocalCatalog("<r/>", "<r></r>");
        files.Test.SetAttributeValue("OUTPUT3", "expected.bin");
        files.Save();
        Assert.Equal(1, files.Invoke("--case", "synthetic", "OUTPUT", "--case", "synthetic", "OUTPUT3"));
        using var report = JsonDocument.Parse(File.ReadAllBytes(files.Report));
        var rows = report.RootElement.GetProperty("Results");
        Assert.Equal(2, rows.GetArrayLength());
        Assert.Equal("pass", rows[0].GetProperty("Status").GetString());
        AssertFailure(rows[1], "output3-not-evaluated");
    }

    [Theory]
    [InlineData("URI")]
    [InlineData("OUTPUT")]
    [InlineData("base")]
    public void Checked_paths_reject_escape_even_if_a_later_base_returns_inside(string target)
    {
        using var files = new LocalCatalog("<r/>", "<r></r>");
        if (string.Equals(target, "base", StringComparison.Ordinal))
        {
            files.Document.Root!.SetAttributeValue(XNamespace.Xml + "base", "../");
            files.Test.SetAttributeValue(XNamespace.Xml + "base", Path.GetFileName(files.Root) + "/");
        }
        else files.Test.SetAttributeValue(target, "../not-read.xml");
        files.Save();
        AssertFailure(files.Run(1), "invalid-input");
    }

    [Theory]
    [InlineData("OUTPUT", "")]
    [InlineData("OUTPUT", "missing.bin")]
    [InlineData("TYPE", "invalid")]
    [InlineData("NAMESPACE", "no")]
    public void Missing_output_and_ineligible_cases_do_not_pass(string attribute, string value)
    {
        using var files = new LocalCatalog("<r/>", "<r></r>");
        files.Test.SetAttributeValue(attribute, value);
        files.Save();
        string status = string.Equals(attribute, "OUTPUT"
, StringComparison.Ordinal) ? (value.Length == 0 ? "invalid-selection" : "invalid-input") : "unsupported";
        AssertFailure(files.Run(1), status);
    }

    [Fact]
    public void Tiny_attribute_boundary_is_resource_limit_not_syntax_failure()
    {
        string attributes = string.Concat(Enumerable.Range(0, 256).Select(i => $" a{i:D3}='x'"));
        string expectedAttributes = string.Concat(Enumerable.Range(0, 256).Select(i => $" a{i:D3}=\"x\""));
        // The oracle is a fixed independent grammar expansion, not candidate-generated bytes.
        string input = "<r" + attributes + "/>";
        string expected = "<r" + expectedAttributes + "></r>";
        using var good = new LocalCatalog(input, expected);
        AssertRow(good.Run(0), input, expected, expected, "pass", null);
        using var over = new LocalCatalog("<r" + attributes + " extra='x'/>", "unused");
        AssertFailure(over.Run(1), "resource-limit");
    }

    [Fact]
    public void Tiny_depth_boundary_is_resource_limit_not_syntax_failure()
    {
        string atLimit = string.Concat(Enumerable.Repeat("<r>", 64)) + string.Concat(Enumerable.Repeat("</r>", 64));
        using var good = new LocalCatalog(atLimit, atLimit);
        AssertRow(good.Run(0), atLimit, atLimit, atLimit, "pass", null);
        using var over = new LocalCatalog("<r>" + atLimit + "</r>", "unused");
        AssertFailure(over.Run(1), "resource-limit");
    }

    private static void AssertFailure(JsonElement row, string status)
    {
        Assert.Equal(status, row.GetProperty("Status").GetString());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("Actual").ValueKind);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("FirstDifferingByte").ValueKind);
        Assert.False(string.IsNullOrWhiteSpace(row.GetProperty("Detail").GetString()));
    }

    private static void AssertRow(JsonElement row, string input, string expected, string actual, string status, int? offset)
    {
        Assert.Equal("synthetic", row.GetProperty("Id").GetString());
        Assert.Equal("OUTPUT", row.GetProperty("Attribute").GetString());
        Assert.Equal(status, row.GetProperty("Status").GetString());
        Identity(row.GetProperty("Input"), Encoding.UTF8.GetBytes(input));
        Identity(row.GetProperty("Expected"), Encoding.UTF8.GetBytes(expected));
        Identity(row.GetProperty("Actual"), Encoding.UTF8.GetBytes(actual));
        var difference = row.GetProperty("FirstDifferingByte");
        if (offset is { } value) Assert.Equal(value, difference.GetInt32());
        else Assert.Equal(JsonValueKind.Null, difference.ValueKind);
    }

    private static void Identity(JsonElement identity, byte[] bytes)
    {
        Assert.Equal(bytes.Length, identity.GetProperty("Length").GetInt32());
        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), identity.GetProperty("Sha256").GetString());
    }

    private sealed class LocalCatalog : IDisposable
    {
        public string Root { get; }
        public string Manifest => Path.Combine(Root, "catalog.xml");
        public string Report => Path.Combine(Root, "report.json");
        public XDocument Document { get; }
        public XElement Test => Document.Descendants("TEST").First();

        public LocalCatalog(string input, string expected)
        {
            string rawRoot = Path.Combine(Path.GetTempPath(), "stx-synthetic-canonical-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(rawRoot);
            XmlPathConfinementResult canonical = XmlPathConfinement.CanonicalizeRoot(rawRoot, XmlSymlinkRootPolicy.ResolveCanonical);
            Root = canonical.IsValid && canonical.CanonicalPath is not null ? canonical.CanonicalPath : rawRoot;
            File.WriteAllBytes(Path.Combine(Root, "input.xml"), Encoding.UTF8.GetBytes(input));
            File.WriteAllBytes(Path.Combine(Root, "expected.bin"), Encoding.UTF8.GetBytes(expected));
            Document = XDocument.Parse("<TESTSUITE><TEST ID='synthetic' TYPE='valid' URI='input.xml' OUTPUT='expected.bin'/></TESTSUITE>");
            Save();
        }

        public void Save() => Document.Save(Manifest);

        public int Invoke(params string[] selection)
        {
            // Invoke the real CLI dispatch with --canonical, not the renderer in isolation.
            File.Delete(Report);
            string[] args = ["--canonical", Manifest, Report, .. selection];
            return (int)typeof(Catalog).Assembly.EntryPoint!.Invoke(null, [args])!;
        }

        public JsonElement Run(int exitCode, string id = "synthetic", string attribute = "OUTPUT")
        {
            Assert.Equal(exitCode, Invoke("--case", id, attribute));
            using var report = JsonDocument.Parse(File.ReadAllBytes(Report));
            Identity(report.RootElement.GetProperty("ManifestIdentity"), File.ReadAllBytes(Manifest));
            var rows = report.RootElement.GetProperty("Results");
            Assert.Equal(1, rows.GetArrayLength());
            return rows[0].Clone();
        }

        public void Dispose()
        {
            foreach (string name in new[] { "input.xml", "expected.bin", "catalog.xml", "report.json" })
                File.Delete(Path.Combine(Root, name));
            Directory.Delete(Root);
        }
    }
}

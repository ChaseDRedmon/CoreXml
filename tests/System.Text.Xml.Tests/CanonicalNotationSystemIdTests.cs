using System.Reflection;
using System.Text;
using XmlConformance;
using Xunit;

namespace SystemTextXml.Tests;

// Synthetic Second Form controls. All expected bytes are authored literals, not renderer output.
public sealed class CanonicalNotationSystemIdTests
{
    [Theory]
    [InlineData("image.gif", "<!DOCTYPE r [\n<!NOTATION n SYSTEM 'image.gif'>\n]>\n<?before data?><r></r>")]
    [InlineData("images/icons/image-1_~.gif", "<!DOCTYPE r [\n<!NOTATION n SYSTEM 'images/icons/image-1_~.gif'>\n]>\n<?before data?><r></r>")]
    [InlineData("http://example.invalid/", "<!DOCTYPE r [\n<!NOTATION n SYSTEM 'http://example.invalid/'>\n]>\n<?before data?><r></r>")]
    [InlineData("https://example.invalid/", "<!DOCTYPE r [\n<!NOTATION n SYSTEM 'https://example.invalid/'>\n]>\n<?before data?><r></r>")]
    public void Direct_paths_and_existing_remote_roots_preserve_whole_doctype_before_pi(
        string systemId, string expected)
    {
        Assert.Equal(Encoding.UTF8.GetBytes(expected), Render(Document(systemId)));
    }

    [Theory]
    [InlineData("input.xml", "input.xml")]
    [InlineData("INPUT.XML", "input.xml")]
    [InlineData("input.xml", "INPUT.XML")]
    public void Possible_self_reference_is_conservatively_rejected_ignoring_case(string systemId, string fileName)
    {
        Unsupported(Document(systemId), fileName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Relative_identifiers_require_document_file_name(string? fileName)
    {
        Unsupported(Document("image.gif"), fileName);
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("./image.gif")]
    [InlineData("../image.gif")]
    [InlineData("images/./image.gif")]
    [InlineData("images/../image.gif")]
    [InlineData("images//image.gif")]
    [InlineData("images/")]
    [InlineData("image.gif?query")]
    [InlineData("/image.gif")]
    [InlineData("//example.invalid/image.gif")]
    [InlineData("file:///image.gif")]
    [InlineData("file:image.gif")]
    [InlineData("C:/image.gif")]
    [InlineData("urn:image")]
    [InlineData("image%20one.gif")]
    [InlineData("image one.gif")]
    [InlineData("imagé.gif")]
    [InlineData("images\\image.gif")]
    [InlineData("http://example.invalid/image.gif")]
    [InlineData("https://example.invalid/?query")]
    public void Non_shortest_or_outside_profile_identifiers_are_unsupported(string systemId)
    {
        Unsupported(Document(systemId));
    }

    [Theory]
    [InlineData("image.gif#fragment")]
    [InlineData("https://example.invalid/#fragment")]
    public void Fragment_is_rejected_by_the_subset_reader_before_rendering(string systemId)
    {
        var error = Assert.Throws<TargetInvocationException>(() => Render(Document(systemId)));
        var failure = Assert.IsType<System.Text.Xml.Experimental.Reader.ParserFailure>(error.InnerException);
        Assert.Equal(System.Text.Xml.Experimental.Reader.ParserErrorCode.SystemIdentifierFragment, failure.Code);
    }

    [Fact]
    public void Parameter_entity_notation_remains_unsupported()
    {
        const string input = "<?before data?><!DOCTYPE r ["
            + "<!ENTITY % defs \"<!NOTATION n SYSTEM 'image.gif'>\">%defs;]><r/>";
        Unsupported(input);
    }

    [Fact]
    public void Exact_utf8_output_budget_succeeds_and_one_byte_less_is_resource_limit()
    {
        const string input = "<?before é?><!DOCTYPE r [<!NOTATION n SYSTEM 'images/image.gif'>]><r/>";
        const string expected = "<!DOCTYPE r [\n<!NOTATION n SYSTEM 'images/image.gif'>\n]>\n<?before é?><r></r>";
        byte[] expectedBytes = Encoding.UTF8.GetBytes(expected);
        Assert.Equal(expectedBytes, Render(input, maxOutputBytes: expectedBytes.Length));
        var error = Assert.Throws<TargetInvocationException>(() => Render(input, maxOutputBytes: expectedBytes.Length - 1));
        Assert.IsAssignableFrom<IOException>(error.InnerException);
        Assert.Equal("XmlConformance.CanonicalResourceLimitException", error.InnerException!.GetType().FullName);
        Assert.Equal("Canonical output byte limit.", error.InnerException.Message);
    }

    private static string Document(string systemId) =>
        "<?before data?><!DOCTYPE r [<!NOTATION n SYSTEM '" + systemId + "'>]><r/>";

    private static void Unsupported(string input, string? fileName = "input.xml")
    {
        var error = Assert.Throws<TargetInvocationException>(() => Render(input, fileName));
        Assert.IsType<NotSupportedException>(error.InnerException);
    }

    private static byte[] Render(string input, string? fileName = "input.xml", int maxOutputBytes = 4096)
    {
        // Exercise the actual internal renderer without widening its production visibility.
        MethodInfo method = typeof(Catalog).Assembly.GetType("XmlConformance.CandidateCanonicalOutput", throwOnError: true)!
            .GetMethod("Render", BindingFlags.Public | BindingFlags.Static)!;
        return (byte[])method.Invoke(null,
            [new ReadOnlyMemory<byte>(Encoding.UTF8.GetBytes(input)), maxOutputBytes, true, fileName, null])!;
    }
}
